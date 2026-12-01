using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using CampusNavigation.Data;
using UnityEditor;
using UnityEngine;
using UnityEngine.Networking;
using LocationInfo = CampusNavigation.Data.LocationInfo; // not UnityEngine.LocationInfo (GPS)

namespace CampusNavigation.EditorTools
{
    /// <summary>
    /// "Download BSU Map Photos…" in the Campus Map Editor: downloads each destination's picture from the official BSU
    /// campus map (map.bsu.edu.ph) into Assets/Images/LocationPhotos, imports it as a Sprite and puts it in the Location
    /// Database's Entrance Photo slot (shown on the arrival card). Only empty slots are filled, so your own photos are
    /// never replaced: to use your own later, drag it into the slot. Destinations without a database entry get one with
    /// the name and photo only (no hours). Needs internet in the Editor only; the app stays offline.
    /// </summary>
    public static class BsuMapPhotoImporter
    {
        private const string BaseUrl = "https://map.bsu.edu.ph/content/images/2025/";
        private const string Folder = "Assets/Images/LocationPhotos";

        private class Photo
        {
            public string[] names; // first = name for a new database entry; any of them matches an existing entry
            public string file;    // picture on the BSU map
            public Photo(string file, params string[] names) { this.file = file; this.names = names; }
        }

        // Destination (Location Database name) -> picture on the BSU map
        private static readonly Photo[] Photos =
        {
            new Photo("library.png", "Library"), // the site's own map asks for "Library.png", which is missing
            new Photo("admin2.png", "Registrar"), // Office of the University Registrar is in Administration Building 2
            new Photo("medicalclinic.png", "Medical Clinic"), // the BSU map labels the two clinics the other way round; this one has the Medical Clinic sign
            new Photo("ca-f.png", "College of Agriculture (CA)"),
            new Photo("ce.png", "College of Engineering (CE)"),
            new Photo("cte.png", "College of Teacher Education (CTE)"),
            new Photo("ict.png", "Information and Communication Technology (ICT)"),
            new Photo("anthurium.png", "Anthurium Hall"),
            new Photo("coveredcourt.png", "Covered Court", "Open Gym"),
            new Photo("admin.png", "Administration Office"),
            new Photo("admin2.png", "Administration Building Annex"),
            new Photo("Animal-Science.png", "Animal Science Department"),
            new Photo("chet.png", "College of Home Economics and Technology (CHET)"),
            new Photo("chk.png", "College of Human Kinetics"),
            new Photo("CIS.png", "College of Information Sciences (CIS)"),
            new Photo("cns.png", "College of Natural Sciences (CNS) + College of Arts and Humanities (CAH)"),
            new Photo("cn.png", "College of Nursing (New Building)"),
            new Photo("css.png", "College of Social Sciences (CSS)"),
            new Photo("exe.png", "Guestel"),
            new Photo("gym.png", "Gymnasium"),
            new Photo("museum.png", "Historical Museum"),
            new Photo("ladiesdorm.png", "Ladies Dormitory"),
            new Photo("oss.png", "Office of Student Services (OSS)"),
            new Photo("dalmayen.png", "SLS Canteen (Dalmayen)"),
            new Photo("SLS-LabSchool.png", "Secondary Laboratory School (SLS)"),
        };

        internal static void Run()
        {
            string[] guids = AssetDatabase.FindAssets("t:CampusLocationDatabase");
            CampusLocationDatabase db = guids.Length > 0
                ? AssetDatabase.LoadAssetAtPath<CampusLocationDatabase>(AssetDatabase.GUIDToAssetPath(guids[0]))
                : null;
            if (db == null)
            {
                EditorUtility.DisplayDialog("Download BSU Map Photos", "No Location Database asset found.", "OK");
                return;
            }

            // What will happen, before anything is downloaded
            var plan = new StringBuilder();
            int toFill = 0, toCreate = 0;
            foreach (Photo p in Photos)
            {
                LocationInfo loc = Find(db, p);
                if (loc == null) { toCreate++; plan.AppendLine($"+ {p.names[0]} (new entry)"); }
                else if (loc.entrancePhoto == null) { toFill++; plan.AppendLine($"  {loc.locationName}"); }
            }
            if (toFill + toCreate == 0)
            {
                EditorUtility.DisplayDialog("Download BSU Map Photos", "Every destination in the list already has an Entrance Photo.", "OK");
                return;
            }
            if (!EditorUtility.DisplayDialog("Download BSU Map Photos",
                    $"Pictures from map.bsu.edu.ph go into {Folder} and into these empty Entrance Photo slots " +
                    $"({toFill} existing, {toCreate} new entries with name and photo only):\n\n{plan}\nPhotos you already set are kept.",
                    "Download", "Cancel"))
                return;

            if (!AssetDatabase.IsValidFolder(Folder))
            {
                Directory.CreateDirectory(Folder);
                AssetDatabase.Refresh();
            }
            var downloaded = new Dictionary<string, Sprite>(StringComparer.OrdinalIgnoreCase);
            var failed = new List<string>();
            int filled = 0, created = 0;
            Undo.RecordObject(db, "BSU map photos");
            try
            {
                for (int i = 0; i < Photos.Length; i++)
                {
                    Photo p = Photos[i];
                    LocationInfo loc = Find(db, p);
                    if (loc != null && loc.entrancePhoto != null) continue;
                    if (EditorUtility.DisplayCancelableProgressBar("Download BSU Map Photos", p.names[0], (float)i / Photos.Length)) break;

                    if (!downloaded.TryGetValue(p.file, out Sprite sprite))
                    {
                        sprite = Download(p.file, out string error);
                        if (sprite == null) { failed.Add($"{p.names[0]}: {error}"); continue; }
                        downloaded[p.file] = sprite;
                    }

                    if (loc == null)
                    {
                        loc = new LocationInfo { locationName = p.names[0], openDays = "", officeHours = "" };
                        db.locations.Add(loc);
                        created++;
                    }
                    else filled++;
                    loc.entrancePhoto = sprite;
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
            EditorUtility.SetDirty(db);
            AssetDatabase.SaveAssets();

            string msg = $"Filled {filled} Entrance Photo slot(s) and added {created} new entr{(created == 1 ? "y" : "ies")}.";
            if (failed.Count > 0) msg += $"\n\nNot downloaded ({failed.Count}):\n" + string.Join("\n", failed);
            Debug.Log($"[BsuMapPhotoImporter] {msg.Replace("\n", " ")}");
            EditorUtility.DisplayDialog("Download BSU Map Photos", msg, "OK");
            Selection.activeObject = db;
        }

        private static LocationInfo Find(CampusLocationDatabase db, Photo p)
        {
            if (db.locations == null) return null;
            foreach (string name in p.names)
                foreach (LocationInfo loc in db.locations)
                    if (loc != null && string.Equals(loc.locationName?.Trim(), name, StringComparison.OrdinalIgnoreCase))
                        return loc;
            return null;
        }

        /// <summary>Downloads one picture (or reuses it if already in the folder) and imports it as a Sprite.</summary>
        private static Sprite Download(string file, out string error)
        {
            error = null;
            string path = $"{Folder}/{file}";
            if (!File.Exists(path))
            {
                using (UnityWebRequest req = UnityWebRequest.Get(BaseUrl + Uri.EscapeDataString(file)))
                {
                    req.timeout = 30;
                    UnityWebRequestAsyncOperation op = req.SendWebRequest();
                    while (!op.isDone) System.Threading.Thread.Sleep(20);
                    if (req.result != UnityWebRequest.Result.Success)
                    {
                        error = req.error;
                        return null;
                    }
                    File.WriteAllBytes(path, req.downloadHandler.data);
                }
                AssetDatabase.ImportAsset(path);
            }

            var importer = AssetImporter.GetAtPath(path) as TextureImporter;
            if (importer == null) { error = "not an image"; return null; }
            if (importer.textureType != TextureImporterType.Sprite)
            {
                importer.textureType = TextureImporterType.Sprite;
                importer.spriteImportMode = SpriteImportMode.Single;
                importer.mipmapEnabled = false;
                importer.maxTextureSize = 1024;
                importer.textureCompression = TextureImporterCompression.Compressed;
                importer.SaveAndReimport();
            }
            Sprite sprite = AssetDatabase.LoadAssetAtPath<Sprite>(path);
            if (sprite == null) error = "import failed";
            return sprite;
        }
    }
}
