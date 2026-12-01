using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace CampusNavigation.Admin
{
    /// <summary>
    /// Copies the Admin tool files (walk logs, walk summaries, sign checks, marker fixes, map edits) from the app's private
    /// folder to Documents/BSU Campus Nav, where the phone's Files app and a PC over USB can see them.
    /// Android 10+ uses MediaStore, so no storage permission or manifest change is needed. A file copied again
    /// replaces the earlier copy (only for copies made by this install of the app).
    /// In the Editor it copies to the PC's Documents folder.
    /// </summary>
    public static class LogExporter
    {
        public const string ExportFolderName = "BSU Campus Nav";

        /// <summary>Files to copy, relative to persistentDataPath.</summary>
        private static List<string> FilesToExport(string root)
        {
            var files = new List<string>();
            foreach (string sub in new[] { "walktests", "admin" })
            {
                string dir = Path.Combine(root, sub);
                if (!Directory.Exists(dir)) continue;
                foreach (string f in Directory.GetFiles(dir, "*.csv"))
                    files.Add(Path.Combine(sub, Path.GetFileName(f)));
            }
            if (File.Exists(Path.Combine(root, AdminToolsController.FixesFileName)))
                files.Add(AdminToolsController.FixesFileName);
            if (File.Exists(Path.Combine(root, MapEdits.FileName)))
                files.Add(MapEdits.FileName);
            return files;
        }

        /// <summary>Copies the files. Returns false if nothing could be copied; message says what happened.</summary>
        public static bool CopyToDocuments(out string message)
        {
            string root = Application.persistentDataPath;
            List<string> files = FilesToExport(root);
            if (files.Count == 0)
            {
                message = "No log files to copy yet.";
                return false;
            }

            int copied = 0, failed = 0;
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var version = new AndroidJavaClass("android.os.Build$VERSION"))
                {
                    if (version.GetStatic<int>("SDK_INT") < 29)
                    {
                        message = "Copying needs Android 10 or newer. The files are in: " + root;
                        return false;
                    }
                }
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                using (var resolver = activity.Call<AndroidJavaObject>("getContentResolver"))
                using (var filesClass = new AndroidJavaClass("android.provider.MediaStore$Files"))
                using (var collection = filesClass.CallStatic<AndroidJavaObject>("getContentUri", "external"))
                {
                    foreach (string rel in files)
                    {
                        if (CopyWithMediaStore(resolver, collection, root, rel)) copied++;
                        else failed++;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[LogExporter] Copy failed: " + ex.Message);
                message = "Copy failed: " + ex.Message;
                return false;
            }
#else
            string target = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), ExportFolderName);
            foreach (string rel in files)
            {
                try
                {
                    string dest = Path.Combine(target, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    File.Copy(Path.Combine(root, rel), dest, true);
                    copied++;
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[LogExporter] Could not copy {rel}: {ex.Message}");
                    failed++;
                }
            }
#endif
            message = $"Copied {copied} file(s) to Documents/{ExportFolderName}" + (failed > 0 ? $" ({failed} failed)" : "") + ".";
            Debug.Log("[LogExporter] " + message);
            return copied > 0;
        }

        /// <summary>
        /// Copies one file (relative to persistentDataPath) to Documents/BSU Campus Nav, keeping its subfolder.
        /// Used by Share Map Edits.
        /// </summary>
        public static bool SaveFileToDocuments(string relPath, out string message)
        {
            string root = Application.persistentDataPath;
            if (!File.Exists(Path.Combine(root, relPath))) { message = "File not found: " + relPath; return false; }
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var version = new AndroidJavaClass("android.os.Build$VERSION"))
                {
                    if (version.GetStatic<int>("SDK_INT") < 29)
                    {
                        message = "Saving to Documents needs Android 10 or newer. The file is in: " + Path.Combine(root, relPath);
                        return false;
                    }
                }
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                using (var resolver = activity.Call<AndroidJavaObject>("getContentResolver"))
                using (var filesClass = new AndroidJavaClass("android.provider.MediaStore$Files"))
                using (var collection = filesClass.CallStatic<AndroidJavaObject>("getContentUri", "external"))
                {
                    if (!CopyWithMediaStore(resolver, collection, root, relPath)) { message = "Android refused to save the file."; return false; }
                }
            }
            catch (Exception ex)
            {
                message = "Save failed: " + ex.Message;
                return false;
            }
#else
            try
            {
                string dest = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), ExportFolderName, relPath);
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                File.Copy(Path.Combine(root, relPath), dest, true);
            }
            catch (Exception ex)
            {
                message = "Save failed: " + ex.Message;
                return false;
            }
#endif
            message = "Saved to Documents/" + ExportFolderName + "/" + relPath.Replace('\\', '/');
            return true;
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private static bool CopyWithMediaStore(AndroidJavaObject resolver, AndroidJavaObject collection, string root, string rel)
        {
            string name = Path.GetFileName(rel);
            string sub = Path.GetDirectoryName(rel)?.Replace('\\', '/') ?? "";
            string relativePath = "Documents/" + ExportFolderName + "/" + (sub.Length > 0 ? sub + "/" : "");
            try
            {
                byte[] bytes = File.ReadAllBytes(Path.Combine(root, rel));

                // Remove our earlier copy so the file is replaced instead of saved as "name (1).csv"
                try
                {
                    resolver.Call<int>("delete", collection, "relative_path=? AND _display_name=?",
                        new[] { relativePath, name });
                }
                catch (Exception) { /* nothing to replace, or not ours */ }

                using (var values = new AndroidJavaObject("android.content.ContentValues"))
                {
                    values.Call("put", "_display_name", name);
                    values.Call("put", "mime_type", name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? "application/json" : "text/csv");
                    values.Call("put", "relative_path", relativePath);
                    using (var uri = resolver.Call<AndroidJavaObject>("insert", collection, values))
                    {
                        if (uri == null)
                        {
                            Debug.LogWarning($"[LogExporter] MediaStore refused {rel}");
                            return false;
                        }
                        using (var stream = resolver.Call<AndroidJavaObject>("openOutputStream", uri))
                        {
                            stream.Call("write", bytes);
                            stream.Call("flush");
                            stream.Call("close");
                        }
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[LogExporter] Could not copy {rel}: {ex.Message}");
                return false;
            }
        }
#endif
    }
}
