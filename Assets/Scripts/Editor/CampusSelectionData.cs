using System;
using System.IO;
using UnityEngine;

namespace CampusNavigation.EditorTools
{
    // The approved campus selection file (Assets/Data/MapSource/bsu_campus_selection.json), shared by the
    // OSM importer and the Path Editor. Every field has a safe default so older files still load.

    [Serializable] public class SelectionOrigin { public string name; public double lat; public double lon; }

    /// <summary>
    /// A building. customOutline (optional, model metres) replaces the OpenStreetMap shape when it has 3+ points;
    /// buildings drawn in the Path Editor have osmType "custom" and only a customOutline.
    /// </summary>
    [Serializable] public class SelectionBuilding { public string osmType; public string osmId; public string[] outerWayIds; public string name; public float height; public SelectionPoint[] customOutline; }

    /// <summary>A path from OpenStreetMap. hidden = left out of the model (kept in the file so it can be shown again).</summary>
    [Serializable] public class SelectionPath { public string osmId; public string kind; public float width; public string name; public bool hidden; }

    /// <summary>Model metres from the selection origin (x = east, z = north) = MapRoot-local.</summary>
    [Serializable] public class SelectionPoint { public float x; public float z; }

    [Serializable] public class SelectionExtraPath { public string name; public string kind; public float width; public SelectionPoint[] points; }

    [Serializable] public class SelectionExtraArea { public string name; public SelectionPoint[] points; }

    [Serializable]
    public class CampusSelection
    {
        public int version;
        public string source;
        public string note;
        public float defaultHeight;
        public string groundWestEdgeWayId;  // optional: ground stops at this way (moved west by the offset); empty = plain rectangle
        public float groundWestEdgeOffset;  // metres west of that way; 0 or missing = 1.5
        public SelectionBuilding[] buildings;
        public SelectionPath[] paths;
        public SelectionOrigin origin;
        public SelectionExtraPath[] extraPaths;   // walkways traced by hand (not in OpenStreetMap)
        public SelectionExtraArea[] extraAreas;   // paved areas traced by hand, built as flat walkable patches
        public SelectionExtraArea[] blockedAreas; // areas people can't walk through (trees, fences, construction)
        public SelectionPoint[] groundOutline;    // optional hand-drawn ground edge; empty = automatic ground. Anything fully outside is left out.

        public static CampusSelection Load(string assetPath, out string error)
        {
            error = null;
            string full = Path.GetFullPath(assetPath);
            if (!File.Exists(full)) { error = "Selection file not found: " + assetPath; return null; }
            try
            {
                CampusSelection sel = JsonUtility.FromJson<CampusSelection>(File.ReadAllText(full));
                if (sel == null) { error = "Selection file is empty."; return null; }
                sel.buildings ??= new SelectionBuilding[0];
                sel.paths ??= new SelectionPath[0];
                sel.extraPaths ??= new SelectionExtraPath[0];
                sel.extraAreas ??= new SelectionExtraArea[0];
                sel.blockedAreas ??= new SelectionExtraArea[0];
                sel.groundOutline ??= new SelectionPoint[0];
                return sel;
            }
            catch (Exception e)
            {
                error = "Could not read the selection file: " + e.Message;
                return null;
            }
        }

        /// <summary>Writes the file (backing up the previous version to MapBackups/ outside Assets).</summary>
        public void Save(string assetPath)
        {
            string full = Path.GetFullPath(assetPath);
            if (File.Exists(full))
            {
                string backupDir = Path.Combine(Directory.GetParent(Application.dataPath).FullName, "MapBackups");
                Directory.CreateDirectory(backupDir);
                File.Copy(full, Path.Combine(backupDir, $"bsu_campus_selection_{DateTime.Now:yyyyMMdd_HHmmss}.json"), true);
            }
            File.WriteAllText(full, JsonUtility.ToJson(this, true));
        }
    }
}
