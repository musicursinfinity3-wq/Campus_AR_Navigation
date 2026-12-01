using System;
using System.IO;
using System.Text;
using CampusNavigation.Data;
using CampusNavigation.Localization;
using UnityEngine;

namespace CampusNavigation.Admin
{
    /// <summary>One file holding a phone's map work, sent from phone to phone ("Share Map Edits" in Admin).</summary>
    [Serializable]
    public class EditShareBundle
    {
        public int bundleVersion = 1;
        public string from;          // phone model that made it
        public string createdAt;     // local time, yyyy-MM-dd HH:mm
        public string appVersion;    // Application.version of the app that made it
        public string campusMap;     // persistentDataPath/campus_map.json (moved entrances), "" = none
        public string mapEdits;      // persistentDataPath/map_edits.json (Map Editor), "" = none
        public string markerFixes;   // persistentDataPath/marker_fixes.json (Fix Marker on Site record), "" = none
    }

    /// <summary>
    /// Phone-to-phone sharing of map work, so a group starts from the same edits without a PC rebuild.
    /// Share: packs campus_map.json, map_edits.json and marker_fixes.json into one .json in Documents/BSU Campus Nav/share
    /// (send it by Messenger, Drive, USB...). Load: picks that file with Android's file picker (NativeFilePicker
    /// plugin, in Packages), backs up this phone's files, replaces them
    /// with the shared ones (replace, not merge), reloads the map and the edits, and re-aligns the map from GPS/VPS.
    /// "Undo last load" puts the backup back. Offline.
    /// </summary>
    public static class EditSharing
    {
        private const string ShareFolder = "share";
        private const string BackupFolder = "edit_backups";

        private static string Root => Application.persistentDataPath;
        private static string MapPath => Path.Combine(Root, MapDataManager.MAP_FILE_NAME);
        private static string EditsPath => MapEdits.FilePath;
        private static string FixesPath => Path.Combine(Root, AdminToolsController.FixesFileName);

        // ------------------------------------------------------------------ share

        /// <summary>Writes the bundle and copies it to Documents/BSU Campus Nav/share.</summary>
        public static bool Share(out string message)
        {
            var bundle = new EditShareBundle
            {
                from = SystemInfo.deviceModel,
                createdAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
                appVersion = Application.version,
                campusMap = ReadOrEmpty(MapPath),
                mapEdits = ReadOrEmpty(EditsPath),
                markerFixes = ReadOrEmpty(FixesPath),
            };
            if (bundle.campusMap.Length == 0 && bundle.mapEdits.Length == 0 && bundle.markerFixes.Length == 0)
            {
                message = "Nothing to share: this phone has no recorded map, map edits or marker fixes.";
                return false;
            }

            string name = $"BSU map edits - {Safe(SystemInfo.deviceModel)} - {DateTime.Now:yyyy-MM-dd HHmm}.json";
            string rel = Path.Combine(ShareFolder, name);
            try
            {
                Directory.CreateDirectory(Path.Combine(Root, ShareFolder));
                File.WriteAllText(Path.Combine(Root, rel), JsonUtility.ToJson(bundle));
            }
            catch (Exception ex)
            {
                message = "Could not write the share file: " + ex.Message;
                return false;
            }
            if (!LogExporter.SaveFileToDocuments(rel, out string copyMessage))
            {
                message = copyMessage;
                return false;
            }
            message = $"Saved \"{name}\" in Documents/{LogExporter.ExportFolderName}/{ShareFolder}. Send it to the other phone, " +
                      "then use Load shared edits there.";
            return true;
        }

        // ------------------------------------------------------------------ pick + read

        /// <summary>True if a file picker is available (the Editor's file window, or NativeFilePicker on the phone).</summary>
        public static bool PickerAvailable => true;

        /// <summary>Opens the file picker. onPicked gets the file's path (a readable copy), or null if cancelled.</summary>
        public static bool PickFile(Action<string> onPicked, out string error)
        {
            error = null;
#if UNITY_EDITOR
            string start = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), LogExporter.ExportFolderName);
            string path = UnityEditor.EditorUtility.OpenFilePanel("Load shared edits", Directory.Exists(start) ? start : "", "json");
            onPicked?.Invoke(string.IsNullOrEmpty(path) ? null : path);
            return true;
#else
            try
            {
                // NativeFilePicker plugin (Packages: com.yasirkula.nativefilepicker). Any type: chat apps often save
                // .json as text/plain or octet-stream.
                NativeFilePicker.PickFile(path => onPicked?.Invoke(string.IsNullOrEmpty(path) ? null : path), "*/*");
                return true;
            }
            catch (Exception ex)
            {
                error = "Could not open the file picker: " + ex.Message;
                return false;
            }
#endif
        }

        /// <summary>Reads a picked file. False (with a reason) if it isn't a shared-edits file.</summary>
        public static bool TryRead(string path, out EditShareBundle bundle, out string error)
        {
            bundle = null;
            error = null;
            try
            {
                bundle = JsonUtility.FromJson<EditShareBundle>(File.ReadAllText(path));
            }
            catch (Exception ex)
            {
                error = "Could not read the file: " + ex.Message;
                return false;
            }
            if (bundle == null || bundle.bundleVersion < 1 || (string.IsNullOrEmpty(bundle.campusMap)
                && string.IsNullOrEmpty(bundle.mapEdits) && string.IsNullOrEmpty(bundle.markerFixes)))
            {
                error = "That isn't a shared map edits file (made with Share my edits).";
                bundle = null;
                return false;
            }
            bundle.campusMap ??= "";
            bundle.mapEdits ??= "";
            bundle.markerFixes ??= "";
            return true;
        }

        /// <summary>What's inside, for the confirm card.</summary>
        public static string Describe(EditShareBundle b)
        {
            var sb = new StringBuilder();
            sb.Append($"From <b>{b.from}</b>, {b.createdAt}");
            if (!string.IsNullOrEmpty(b.appVersion) && b.appVersion != Application.version)
                sb.Append($"\n<color=#FF9F0A>Made with app version {b.appVersion}, this phone has {Application.version}: some map edits may not fit.</color>");

            CampusMapData map = null;
            try { if (b.campusMap.Length > 0) map = JsonUtility.FromJson<CampusMapData>(b.campusMap); } catch (Exception) { }
            if (map != null && map.nodes != null)
            {
                int entrances = map.nodes.FindAll(n => n.nodeType == NodeType.Destination).Count;
                sb.Append($"\nPhone map: {entrances} entrance(s)");
            }
            else sb.Append("\nPhone map: none (uses the map built into the app)");

            MapEditFile edits = null;
            try { if (b.mapEdits.Length > 0) edits = JsonUtility.FromJson<MapEditFile>(b.mapEdits); } catch (Exception) { }
            int buildings = edits?.buildings?.Count ?? 0, areas = edits?.blockedAreas?.Count ?? 0, paths = edits?.paths?.Count ?? 0;
            sb.Append(buildings + areas + paths > 0
                ? $"\nMap Editor: {buildings} building, {areas} blocked area and {paths} path edit(s)"
                : "\nMap Editor: no edits");

            int fixes = 0;
            for (int i = b.markerFixes.IndexOf("\"nodeId\"", StringComparison.Ordinal); i >= 0;
                 i = b.markerFixes.IndexOf("\"nodeId\"", i + 8, StringComparison.Ordinal))
                fixes++;
            sb.Append(fixes > 0 ? $"\nMarker fixes: {fixes}" : "\nMarker fixes: none");
            return sb.ToString();
        }

        // ------------------------------------------------------------------ load + undo

        /// <summary>
        /// Backs up this phone's files, replaces them with the bundle's, reloads the map and the Map Editor edits, and
        /// clears the map alignment (it aligns again from GPS/VPS).
        /// </summary>
        public static bool Load(EditShareBundle b, out string message)
        {
            string backup = Backup(out string backupError);
            if (backup == null)
            {
                message = "Nothing was changed: could not back up this phone's files (" + backupError + ").";
                return false;
            }
            try
            {
                string map = b.campusMap;
                if (map.Length > 0)
                {
                    // Saved "now", so the map built into the app doesn't win over it on the next start
                    CampusMapData parsed = JsonUtility.FromJson<CampusMapData>(map);
                    if (parsed != null)
                    {
                        parsed.savedTimestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                        map = JsonUtility.ToJson(parsed, true);
                    }
                }
                WriteOrDelete(MapPath, map);
                WriteOrDelete(EditsPath, b.mapEdits);
                WriteOrDelete(FixesPath, b.markerFixes);
            }
            catch (Exception ex)
            {
                RestoreFrom(backup, out _);
                message = "Load failed, your files were put back: " + ex.Message;
                return false;
            }
            message = Reload() + " The map lines up again from GPS/VPS in a few seconds.";
            Debug.Log($"[EditSharing] Loaded shared edits from {b.from} ({b.createdAt}). Backup: {backup}");
            return true;
        }

        /// <summary>True if there is a backup from an earlier load.</summary>
        public static bool HasBackup => LatestBackup() != null;

        /// <summary>Puts back the files from before the last load.</summary>
        public static bool UndoLastLoad(out string message)
        {
            string latest = LatestBackup();
            if (latest == null) { message = "No earlier load to undo."; return false; }
            if (!RestoreFrom(latest, out string error)) { message = "Undo failed: " + error; return false; }
            try { Directory.Delete(latest, true); } catch (Exception) { /* keep it; harmless */ }
            message = "Your own edits are back. " + Reload() + " The map lines up again from GPS/VPS in a few seconds.";
            return true;
        }

        private static string Reload()
        {
            GeoMapAligner.Instance?.ResetAlignment();
            MapDataManager.Instance?.LoadMap();
            int applied = MapEdits.ReloadFromFile();
            return applied > 0
                ? $"Map reloaded; {applied} map edit(s) applied" + (MapEdits.SkippedEdits > 0 ? $", {MapEdits.SkippedEdits} didn't fit this app's map." : ".")
                : "Map reloaded.";
        }

        private static string Backup(out string error)
        {
            error = null;
            try
            {
                string dir = Path.Combine(Root, BackupFolder, DateTime.Now.ToString("yyyyMMdd_HHmmss"));
                Directory.CreateDirectory(dir);
                foreach (string f in new[] { MapPath, EditsPath, FixesPath })
                {
                    if (File.Exists(f)) File.Copy(f, Path.Combine(dir, Path.GetFileName(f)), true);
                    else File.WriteAllText(Path.Combine(dir, Path.GetFileName(f) + ".none"), ""); // "didn't exist" marker
                }
                return dir;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return null;
            }
        }

        private static bool RestoreFrom(string dir, out string error)
        {
            error = null;
            try
            {
                foreach (string f in new[] { MapPath, EditsPath, FixesPath })
                {
                    string saved = Path.Combine(dir, Path.GetFileName(f));
                    if (File.Exists(saved)) File.Copy(saved, f, true);
                    else if (File.Exists(saved + ".none") && File.Exists(f)) File.Delete(f);
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static string LatestBackup()
        {
            string dir = Path.Combine(Root, BackupFolder);
            if (!Directory.Exists(dir)) return null;
            string[] all = Directory.GetDirectories(dir);
            if (all.Length == 0) return null;
            Array.Sort(all, StringComparer.Ordinal); // names are timestamps
            return all[all.Length - 1];
        }

        // ------------------------------------------------------------------ helpers

        private static string ReadOrEmpty(string path)
        {
            try { return File.Exists(path) ? File.ReadAllText(path) : ""; }
            catch (Exception) { return ""; }
        }

        private static void WriteOrDelete(string path, string text)
        {
            if (string.IsNullOrEmpty(text)) { if (File.Exists(path)) File.Delete(path); }
            else File.WriteAllText(path, text);
        }

        private static string Safe(string s)
        {
            if (string.IsNullOrEmpty(s)) return "phone";
            foreach (char c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '-');
            return s.Trim();
        }
    }
}
