using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using CampusNavigation.Data;
using UnityEditor;
using UnityEngine;
using UnityEngine.XR.ARSubsystems;
using LocationInfo = CampusNavigation.Data.LocationInfo; // not UnityEngine.LocationInfo (GPS)

namespace CampusNavigation.EditorTools
{
    /// <summary>
    /// Markers section of Tools > Campus Nav > Campus Map Editor: place building entrances and wall-mounted QR signs in the 3D campus
    /// model, then export them to StreamingAssets/campus_map.json as Destination and QRAnchor nodes
    /// (MapRoot-local metres, QR heading = wall normal, anchorVersion 2). The QR scan code and the
    /// destination list read these nodes unchanged.
    /// </summary>
    public static class CampusModelMarkerTools
    {
        private const string MapRootName = "MapRoot";
        private const string ModelName = "CampusModel";
        private const string MarkersName = "Markers";
        private const string SelectionFile = "Assets/Data/MapSource/bsu_campus_selection.json"; // origin for latitude/longitude
        private const string ImageLibraryPath = "Assets/Settings/CampusImageLibrary.asset";
        private const string ModelMapVersion = "3.0.0"; // 3.x = destinations and QR signs placed in the 3D campus model
        private const float DefaultSignHeight = 1.5f;
        private const float WallGap = 0.02f;
        private const float EntranceMinWallDistance = 0.5f;
        private const float SameDoorDistance = 3f; // same-label entrances closer than this get a duplicate warning

        // ------------------------------------------------------------------ add markers

        internal static void AddEntrance() { AddMarker(CampusModelMarker.MarkerKind.Entrance); }

        internal static void AddQRSign() { AddMarker(CampusModelMarker.MarkerKind.QRSign); }

        private static void AddMarker(CampusModelMarker.MarkerKind kind)
        {
            Transform mapRoot = FindMapRoot();
            if (mapRoot == null) return;
            Transform markers = GetOrCreateMarkersRoot(mapRoot);
            if (markers == null) return;

            CampusBuilding building = Selection.activeGameObject != null
                ? Selection.activeGameObject.GetComponentInParent<CampusBuilding>()
                : null;

            Vector3 local = Vector3.zero;
            SceneView view = SceneView.lastActiveSceneView;
            if (view != null) local = mapRoot.InverseTransformPoint(view.pivot);
            local.y = kind == CampusModelMarker.MarkerKind.Entrance ? 0f : DefaultSignHeight;

            string baseName = kind == CampusModelMarker.MarkerKind.Entrance ? "Entrance" : "QR Sign";
            GameObject go = new GameObject(building != null ? $"{baseName} - {building.displayName}" : baseName);
            Undo.RegisterCreatedObjectUndo(go, "Add " + baseName);
            go.transform.SetParent(markers, false);
            go.transform.localPosition = markers.InverseTransformPoint(mapRoot.TransformPoint(local));
            CampusModelMarker m = go.AddComponent<CampusModelMarker>();
            m.kind = kind;
            if (building != null) m.label = building.displayName;
            Selection.activeGameObject = go;
            EditorGUIUtility.PingObject(go);
            Debug.Log($"[CampusModelMarkerTools] Added {baseName} at the Scene view centre. Move it into place" +
                      (kind == CampusModelMarker.MarkerKind.QRSign ? ", then use Snap QR Sign to Nearest Wall." : " (outside the door, on the ground)."));
        }

        // ------------------------------------------------------------------ snap to wall

        internal static void SnapToWall()
        {
            Transform mapRoot = FindMapRoot();
            if (mapRoot == null) return;
            List<List<Vector2>> rings = GetBuildingRings(mapRoot, out _);
            if (rings.Count == 0)
            {
                EditorUtility.DisplayDialog("Snap QR Sign", "No building blocks found under MapRoot/CampusModel. Import the campus model first.", "OK");
                return;
            }

            int snapped = 0;
            foreach (GameObject go in Selection.gameObjects)
            {
                CampusModelMarker m = go.GetComponent<CampusModelMarker>();
                if (m == null || m.kind != CampusModelMarker.MarkerKind.QRSign) continue;

                Vector3 local = mapRoot.InverseTransformPoint(m.transform.position);
                Vector2 p = new Vector2(local.x, local.z);
                if (!NearestWall(rings, p, out Vector2 onWall, out Vector2 outward)) continue;

                Vector2 placed = onWall + outward * WallGap;
                Undo.RecordObject(m.transform, "Snap QR Sign to Wall");
                m.transform.position = mapRoot.TransformPoint(new Vector3(placed.x, local.y, placed.y));
                m.transform.rotation = mapRoot.rotation * Quaternion.LookRotation(new Vector3(outward.x, 0f, outward.y), Vector3.up);
                snapped++;
            }
            if (snapped == 0)
                EditorUtility.DisplayDialog("Snap QR Sign", "Select one or more QR Sign markers first.", "OK");
            else
                Debug.Log($"[CampusModelMarkerTools] Snapped {snapped} QR sign(s) to the nearest wall, facing out. Height kept.");
        }

        // ------------------------------------------------------------------ QR image names

        /// <summary>
        /// Gives every QR sign marker that has no QR image name the next unused "BSU_QR_xx" image from
        /// CampusImageLibrary (in number order; signs taken in label order). Signs that already have one keep it.
        /// </summary>
        internal static void AssignQRImages()
        {
            Transform mapRoot = FindMapRoot();
            if (mapRoot == null) return;
            HashSet<string> library = LoadLibraryNames(out bool found);
            if (!found) { EditorUtility.DisplayDialog("Assign QR Images", "Could not load " + ImageLibraryPath + ".", "OK"); return; }

            List<CampusModelMarker> signs = new List<CampusModelMarker>();
            HashSet<string> used = new HashSet<string>();
            foreach (CampusModelMarker m in mapRoot.GetComponentsInChildren<CampusModelMarker>(true))
            {
                if (m.kind != CampusModelMarker.MarkerKind.QRSign) continue;
                string img = (m.qrImageName ?? "").Trim();
                if (img.Length > 0) used.Add(img);
                else signs.Add(m);
            }
            if (signs.Count == 0) { EditorUtility.DisplayDialog("Assign QR Images", "Every QR sign already has a QR image.", "OK"); return; }
            signs.Sort((a, b) => string.Compare((a.label ?? a.name).Trim(), (b.label ?? b.name).Trim(), StringComparison.OrdinalIgnoreCase));

            List<string> free = new List<string>();
            foreach (string n in library)
                if (n.StartsWith("BSU_QR_", StringComparison.OrdinalIgnoreCase) && !used.Contains(n)) free.Add(n);
            free.Sort(StringComparer.OrdinalIgnoreCase);

            StringBuilder report = new StringBuilder();
            int assigned = 0;
            foreach (CampusModelMarker m in signs)
            {
                if (assigned >= free.Count) break;
                Undo.RecordObject(m, "Assign QR Images");
                m.qrImageName = free[assigned];
                EditorUtility.SetDirty(m);
                report.AppendLine($"{free[assigned]}  ->  {(string.IsNullOrWhiteSpace(m.label) ? m.name : m.label.Trim())}");
                assigned++;
            }
            if (assigned > 0)
                UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(mapRoot.gameObject.scene);

            string msg = assigned > 0 ? "Assigned:\n\n" + report : "Nothing assigned.";
            if (assigned < signs.Count)
                msg += $"\n\n{signs.Count - assigned} sign(s) still have no image: the library has no more free BSU_QR_ images. Add images to CampusImageLibrary.";
            msg += "\n\nPrint each image and post it at its sign. Then save the scene and run Export Markers to Campus Map.";
            Debug.Log("[CampusModelMarkerTools] " + msg.Replace("\n", " "));
            EditorUtility.DisplayDialog("Assign QR Images", msg, "OK");
        }

        // ------------------------------------------------------------------ marker fixes from the phone

        [Serializable]
        private class MarkerFix
        {
            public string nodeId;
            public string label;
            public string kind;
            public Vector3 localPosition;
            public float heading;
            public string time;
        }

        [Serializable]
        private class MarkerFixFile
        {
            public int version;
            public List<MarkerFix> fixes;
        }

        /// <summary>
        /// Reads marker_fixes.json written on the phone by Admin > Fix Marker on Site and moves the matching
        /// markers (by node ID) in the open scene: entrances to the new spot (height kept), QR signs to the
        /// measured position and facing. Run Export Markers to Campus Map afterwards so the next APK has them.
        /// Copy the file from the phone (Android/data/[package]/files/marker_fixes.json) first.
        /// </summary>
        internal static void ImportMarkerFixes()
        {
            Transform mapRoot = FindMapRoot();
            if (mapRoot == null) return;

            string path = EditorUtility.OpenFilePanel("Import Marker Fixes (marker_fixes.json from the phone)",
                Application.persistentDataPath, "json");
            if (string.IsNullOrEmpty(path)) return;

            MarkerFixFile file;
            try { file = JsonUtility.FromJson<MarkerFixFile>(File.ReadAllText(path)); }
            catch (Exception ex)
            {
                EditorUtility.DisplayDialog("Import Marker Fixes", "Could not read the file:\n" + ex.Message, "OK");
                return;
            }
            if (file?.fixes == null || file.fixes.Count == 0)
            {
                EditorUtility.DisplayDialog("Import Marker Fixes", "The file has no fixes.", "OK");
                return;
            }

            Dictionary<string, CampusModelMarker> byId = new Dictionary<string, CampusModelMarker>();
            foreach (CampusModelMarker m in mapRoot.GetComponentsInChildren<CampusModelMarker>(true))
                if (!string.IsNullOrWhiteSpace(m.nodeId) && !byId.ContainsKey(m.nodeId.Trim())) byId.Add(m.nodeId.Trim(), m);

            List<string> done = new List<string>();
            List<string> missing = new List<string>();
            foreach (MarkerFix fix in file.fixes)
            {
                if (fix == null || string.IsNullOrEmpty(fix.nodeId)) continue;
                if (!byId.TryGetValue(fix.nodeId, out CampusModelMarker m))
                {
                    missing.Add($"{fix.label} ({fix.nodeId})");
                    continue;
                }
                Undo.RecordObject(m.transform, "Import Marker Fixes");
                Vector3 oldPos = m.transform.position;
                if (m.kind == CampusModelMarker.MarkerKind.Entrance)
                {
                    // Entrances are exported at ground level: keep the marker's own height
                    Vector3 local = mapRoot.InverseTransformPoint(m.transform.position);
                    m.transform.position = mapRoot.TransformPoint(new Vector3(fix.localPosition.x, local.y, fix.localPosition.z));
                }
                else
                {
                    m.transform.position = mapRoot.TransformPoint(fix.localPosition);
                    m.transform.rotation = mapRoot.rotation * Quaternion.Euler(0f, fix.heading, 0f); // forward = outward
                }
                done.Add($"{m.label} moved {Vector3.Distance(oldPos, m.transform.position):F2} m");
            }
            if (done.Count > 0) UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(mapRoot.gameObject.scene);

            string msg = (done.Count > 0 ? $"Moved {done.Count} marker(s):\n" + Join(done, 15) : "No markers moved.")
                         + (missing.Count > 0 ? $"\n\nNot found in the scene (node ID changed or marker deleted):\n" + Join(missing, 10) : "")
                         + "\n\nSave the scene, then run Export Markers to Campus Map.";
            Debug.Log("[CampusModelMarkerTools] Import Marker Fixes: " + msg.Replace("\n", " "));
            EditorUtility.DisplayDialog("Import Marker Fixes", msg, "OK");
        }

        // ------------------------------------------------------------------ export

        internal static void Export()
        {
            Transform mapRoot = FindMapRoot();
            if (mapRoot == null) return;

            CampusModelMarker[] all = UnityEngine.Object.FindObjectsByType<CampusModelMarker>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
            List<CampusModelMarker> markers = new List<CampusModelMarker>();
            List<string> errors = new List<string>();
            List<string> warnings = new List<string>();

            foreach (CampusModelMarker m in all)
            {
                if (!m.transform.IsChildOf(mapRoot)) { errors.Add($"'{m.name}' is not under {MapRootName}."); continue; }
                markers.Add(m);
            }
            markers.Sort((a, b) => string.CompareOrdinal(GetPath(a.transform), GetPath(b.transform)));

            int entrances = 0, signs = 0;
            // Entrances sharing a label are one building with several doors (navigation picks the closest)
            Dictionary<string, List<Vector2>> doorsByLabel = new Dictionary<string, List<Vector2>>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> images = new HashSet<string>();
            HashSet<string> libraryNames = LoadLibraryNames(out bool libraryFound);
            if (!libraryFound) warnings.Add($"Could not load {ImageLibraryPath}; QR image names were not checked.");
            List<List<Vector2>> rings = GetBuildingRings(mapRoot, out _);

            foreach (CampusModelMarker m in markers)
            {
                Vector3 local = mapRoot.InverseTransformPoint(m.transform.position);
                Vector2 p = new Vector2(local.x, local.z);
                string who = $"'{m.name}'";
                if (string.IsNullOrWhiteSpace(m.label)) errors.Add($"{who} has no label.");

                if (m.kind == CampusModelMarker.MarkerKind.Entrance)
                {
                    entrances++;
                    if (!string.IsNullOrWhiteSpace(m.label))
                    {
                        string key = m.label.Trim();
                        if (!doorsByLabel.TryGetValue(key, out List<Vector2> doors))
                            doorsByLabel[key] = doors = new List<Vector2>();
                        foreach (Vector2 other in doors)
                            if (Vector2.Distance(other, p) < SameDoorDistance)
                                warnings.Add($"{who} is {Vector2.Distance(other, p):F1} m from another entrance labelled '{key}'. Is it a duplicate?");
                        doors.Add(p);
                    }
                    if (InsideAny(rings, p)) errors.Add($"{who} is inside a building. Move it outside the door.");
                    else if (NearestWall(rings, p, out Vector2 w, out _) && Vector2.Distance(w, p) < EntranceMinWallDistance)
                        warnings.Add($"{who} is {Vector2.Distance(w, p):F2} m from a wall; keep entrances at least {EntranceMinWallDistance} m out so the route can reach them.");
                    if (Mathf.Abs(local.y) > 0.3f) warnings.Add($"{who} is {local.y:F2} m above the ground; it will be exported at ground level.");
                }
                else
                {
                    signs++;
                    string img = (m.qrImageName ?? "").Trim();
                    if (img.Length == 0) errors.Add($"{who} has no QR image name.");
                    else
                    {
                        if (!images.Add(img)) errors.Add($"QR image '{img}' is used by more than one sign.");
                        if (libraryFound && !libraryNames.Contains(img)) errors.Add($"QR image '{img}' ({who}) is not in CampusImageLibrary.");
                    }
                    Vector3 fwd = mapRoot.InverseTransformDirection(m.transform.forward);
                    Vector2 f = new Vector2(fwd.x, fwd.z);
                    if (f.sqrMagnitude < 0.01f) errors.Add($"{who} faces straight up or down; its blue arrow must point out of the wall.");
                    else if (InsideAny(rings, p + f.normalized * 0.3f)) errors.Add($"{who} faces into a building. Use Snap QR Sign to Nearest Wall.");
                    if (local.y < 0.5f || local.y > 3f) warnings.Add($"{who} is {local.y:F2} m high. Set it to the real centre height of the mounted sign.");
                }
            }

            foreach (KeyValuePair<string, List<Vector2>> kv in doorsByLabel)
                if (kv.Value.Count > 1)
                    Debug.Log($"[CampusModelMarkerTools] '{kv.Key}' has {kv.Value.Count} entrances; the app routes to the closest one.");

            if (markers.Count == 0) errors.Add("No markers found. Add entrances and QR signs first (Campus Map Editor > Markers).");
            if (signs == 0 && markers.Count > 0) warnings.Add("No QR signs: the model cannot be aligned on the phone without at least one.");

            if (errors.Count > 0)
            {
                foreach (string e in errors) Debug.LogError("[CampusModelMarkerTools] " + e);
                EditorUtility.DisplayDialog("Export Markers", $"Nothing was exported. Fix {errors.Count} problem(s) (also in the Console):\n\n" + Join(errors, 8), "OK");
                return;
            }

            string streamingPath = Path.Combine(Application.streamingAssetsPath, MapDataManager.MAP_FILE_NAME);
            string summary = $"Write {entrances} entrance(s) and {signs} QR sign(s) to StreamingAssets/{MapDataManager.MAP_FILE_NAME}?\n\n" +
                             "This replaces the whole map (the old recorded walkways and anchors are dropped). " +
                             "The current file is backed up to MapBackups/ first.";
            if (warnings.Count > 0) summary += $"\n\n{warnings.Count} warning(s):\n" + Join(warnings, 6);
            if (!EditorUtility.DisplayDialog("Export Markers", summary, "Export", "Cancel")) return;

            // Back up the current bundled map (outside Assets, so it never ships in the APK)
            string backupPath = null;
            if (File.Exists(streamingPath))
            {
                string backupDir = Path.Combine(Directory.GetParent(Application.dataPath).FullName, "MapBackups");
                Directory.CreateDirectory(backupDir);
                backupPath = Path.Combine(backupDir, $"campus_map_{DateTime.Now:yyyyMMdd_HHmmss}_before_model_export.json");
                File.Copy(streamingPath, backupPath, true);
            }

            CampusMapData map = new CampusMapData
            {
                mapVersion = ModelMapVersion,
                campusName = "Benguet State University",
                savedTimestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            };
            // Real-world coordinates of each marker, for people (manuscript tables, Google Earth, GPS checks):
            // the model's grid in latitude/longitude, from the selection file's origin and the OSM importer's
            // projection. The app itself still places everything in metres (localPosition).
            CampusSelection selection = CampusSelection.Load(SelectionFile, out _);
            bool hasOrigin = selection?.origin != null && (selection.origin.lat != 0 || selection.origin.lon != 0);
            double lat0 = hasOrigin ? selection.origin.lat : 0, lon0 = hasOrigin ? selection.origin.lon : 0;
            double metresPerDegreeLon = Math.Cos(lat0 * Math.PI / 180.0) * 111320.0;
            if (hasOrigin)
            {
                map.originLatitude = lat0;
                map.originLongitude = lon0;
            }
            HashSet<string> ids = new HashSet<string>();
            foreach (CampusModelMarker m in markers)
            {
                Vector3 local = mapRoot.InverseTransformPoint(m.transform.position);
                bool isEntrance = m.kind == CampusModelMarker.MarkerKind.Entrance;
                string id = (m.nodeId ?? "").Trim();
                if (id.Length == 0 || ids.Contains(id))
                {
                    id = UniqueId(isEntrance ? "entrance_" + Slug(m.label) : "qr_" + Slug(m.qrImageName), ids);
                    Undo.RecordObject(m, "Export Markers");
                    m.nodeId = id;
                    EditorUtility.SetDirty(m);
                }
                ids.Add(id);

                CampusNode node = new CampusNode { id = id, label = m.label.Trim() };
                if (isEntrance)
                {
                    node.nodeType = NodeType.Destination;
                    node.localPosition = new Vector3(local.x, 0f, local.z);
                }
                else
                {
                    Vector3 fwd = mapRoot.InverseTransformDirection(m.transform.forward);
                    Vector3 flat = new Vector3(fwd.x, 0f, fwd.z).normalized;
                    node.nodeType = NodeType.QRAnchor;
                    node.localPosition = local;
                    node.qrPayload = m.qrImageName.Trim();
                    node.qrFacingEuler = new Vector3(0f, Vector3.SignedAngle(Vector3.forward, flat, Vector3.up), 0f);
                    node.anchorVersion = CampusMapData.CURRENT_ANCHOR_VERSION;
                }
                if (hasOrigin)
                {
                    node.latitude = Math.Round(lat0 + local.z / 110540.0, 8);           // same constants as OsmCampusImporter
                    node.longitude = Math.Round(lon0 + local.x / metresPerDegreeLon, 8);
                }
                map.nodes.Add(node);
            }

            Directory.CreateDirectory(Application.streamingAssetsPath);
            File.WriteAllText(streamingPath, JsonUtility.ToJson(map, true));
            AssetDatabase.Refresh();
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(mapRoot.gameObject.scene);

            string done = $"Exported {entrances} entrance(s) and {signs} QR sign(s) to {streamingPath} (map version {ModelMapVersion})." +
                          (backupPath != null ? $"\nOld map backed up to {backupPath}." : "") +
                          (hasOrigin ? "\nLatitude/longitude filled in for every marker." : "\nNo origin in the selection file: latitude/longitude left at 0.") +
                          "\nSave the scene so the marker IDs are kept.";
            Debug.Log("[CampusModelMarkerTools] " + done.Replace("\n", " "));
            EditorUtility.DisplayDialog("Export Markers", done, "OK");
        }

        // ------------------------------------------------------------------ remove "BSU" from names

        private static readonly Regex BsuPrefix = new Regex(@"^(\s*(?:QR Sign\s*-\s*)?)(?:BSU|Benguet State University)[\s\-:]+(?=\S)",
            RegexOptions.IgnoreCase);

        /// <summary>"BSU Open Gym" -> "Open Gym", "QR Sign - BSU Library" -> "QR Sign - Library",
        /// "Benguet State University Administration Office" -> "Administration Office". Other names unchanged.</summary>
        internal static string WithoutBsu(string name)
        {
            return string.IsNullOrEmpty(name) ? name : BsuPrefix.Replace(name, "$1");
        }

        /// <summary>
        /// Takes the leading "BSU" / "Benguet State University" off every name so they all match: building names in
        /// the selection data (the Campus Map Editor's, saved with Save &amp; Import), marker labels and object names in
        /// the scene, and the Location Database's names and entrance links. Node IDs are kept. Returns true if the
        /// selection data changed. Shows the full list and asks first.
        /// </summary>
        internal static bool RemoveBsuFromNames(CampusSelection data)
        {
            var report = new StringBuilder();
            var buildingRenames = new List<SelectionBuilding>();
            if (data?.buildings != null)
                foreach (SelectionBuilding b in data.buildings)
                    if (b != null && WithoutBsu(b.name) != b.name) { buildingRenames.Add(b); report.AppendLine($"Building: {b.name}  ->  {WithoutBsu(b.name)}"); }

            var markerRenames = new List<CampusModelMarker>();
            foreach (CampusModelMarker m in UnityEngine.Object.FindObjectsByType<CampusModelMarker>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                if (WithoutBsu(m.label) != m.label) { markerRenames.Add(m); report.AppendLine($"Marker: {m.label}  ->  {WithoutBsu(m.label)}"); }

            CampusLocationDatabase db = null;
            string[] guids = AssetDatabase.FindAssets("t:CampusLocationDatabase");
            if (guids.Length > 0) db = AssetDatabase.LoadAssetAtPath<CampusLocationDatabase>(AssetDatabase.GUIDToAssetPath(guids[0]));
            var locRenames = new List<LocationInfo>();
            if (db?.locations != null)
                foreach (LocationInfo loc in db.locations)
                    if (loc != null && (WithoutBsu(loc.locationName) != loc.locationName || WithoutBsu(loc.entranceLandmark) != loc.entranceLandmark
                                        || WithoutBsu(loc.building) != loc.building))
                    {
                        locRenames.Add(loc);
                        report.AppendLine($"Location: {loc.locationName}  ->  {WithoutBsu(loc.locationName)}");
                    }

            int count = buildingRenames.Count + markerRenames.Count + locRenames.Count;
            if (count == 0)
            {
                EditorUtility.DisplayDialog("Remove 'BSU' from Names", "No names start with \"BSU\" any more.", "OK");
                return false;
            }
            if (!EditorUtility.DisplayDialog("Remove 'BSU' from Names",
                    $"{count} name(s) will change:\n\n{report}\nMarker node IDs stay the same.", "Rename", "Cancel"))
                return false;

            foreach (SelectionBuilding b in buildingRenames) b.name = WithoutBsu(b.name);

            Undo.SetCurrentGroupName("Remove BSU from names");
            foreach (CampusModelMarker m in markerRenames)
            {
                Undo.RecordObject(m, "Rename marker");
                Undo.RecordObject(m.gameObject, "Rename marker");
                string oldLabel = m.label;
                m.label = WithoutBsu(m.label);
                if (!string.IsNullOrEmpty(oldLabel) && m.gameObject.name.Contains(oldLabel))
                    m.gameObject.name = m.gameObject.name.Replace(oldLabel, m.label);
                EditorUtility.SetDirty(m);
            }
            if (markerRenames.Count > 0)
                UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(markerRenames[0].gameObject.scene);

            if (db != null && locRenames.Count > 0)
            {
                Undo.RecordObject(db, "Rename locations");
                foreach (LocationInfo loc in locRenames)
                {
                    loc.locationName = WithoutBsu(loc.locationName);
                    loc.entranceLandmark = WithoutBsu(loc.entranceLandmark);
                    loc.building = WithoutBsu(loc.building);
                }
                EditorUtility.SetDirty(db);
                AssetDatabase.SaveAssets();
            }

            string next = "Done. Next: Save & Import (building names), then Export Markers (map labels), then save the scene.";
            Debug.Log($"[CampusModelMarkerTools] Removed BSU from {count} name(s). {next}");
            EditorUtility.DisplayDialog("Remove 'BSU' from Names", next, "OK");
            return buildingRenames.Count > 0;
        }

        /// <summary>
        /// Renames one destination everywhere (exact name, case ignored): building names in the selection data, entrance
        /// marker labels and object names in the scene, and the Location Database's names and entrance links. Node IDs are
        /// kept. Returns true if the selection data changed. Shows the list and asks first.
        /// </summary>
        internal static bool RenameDestination(CampusSelection data, string from, string to)
        {
            from = from?.Trim();
            to = to?.Trim();
            if (string.IsNullOrEmpty(from) || string.IsNullOrEmpty(to) || string.Equals(from, to, StringComparison.Ordinal))
            {
                EditorUtility.DisplayDialog("Rename Destination", "Type the current name and a different new name.", "OK");
                return false;
            }
            bool Same(string s) => string.Equals(s?.Trim(), from, StringComparison.OrdinalIgnoreCase);

            var report = new StringBuilder();
            var buildings = new List<SelectionBuilding>();
            if (data?.buildings != null)
                foreach (SelectionBuilding b in data.buildings)
                    if (b != null && Same(b.name)) { buildings.Add(b); report.AppendLine($"Building: {b.name}"); }

            var markers = new List<CampusModelMarker>();
            foreach (CampusModelMarker m in UnityEngine.Object.FindObjectsByType<CampusModelMarker>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                if (Same(m.label)) { markers.Add(m); report.AppendLine($"Marker: {m.gameObject.name}"); }

            CampusLocationDatabase db = null;
            string[] guids = AssetDatabase.FindAssets("t:CampusLocationDatabase");
            if (guids.Length > 0) db = AssetDatabase.LoadAssetAtPath<CampusLocationDatabase>(AssetDatabase.GUIDToAssetPath(guids[0]));
            var locations = new List<LocationInfo>();
            if (db?.locations != null)
                foreach (LocationInfo loc in db.locations)
                    if (loc != null && (Same(loc.locationName) || Same(loc.entranceLandmark) || Same(loc.building)))
                    {
                        locations.Add(loc);
                        report.AppendLine($"Location: {loc.locationName}");
                    }

            int count = buildings.Count + markers.Count + locations.Count;
            if (count == 0)
            {
                EditorUtility.DisplayDialog("Rename Destination", $"Nothing is named \"{from}\".", "OK");
                return false;
            }
            if (!EditorUtility.DisplayDialog("Rename Destination",
                    $"\"{from}\" -> \"{to}\" in {count} place(s):\n\n{report}\nMarker node IDs stay the same.", "Rename", "Cancel"))
                return false;

            foreach (SelectionBuilding b in buildings) b.name = to;

            Undo.SetCurrentGroupName("Rename destination");
            foreach (CampusModelMarker m in markers)
            {
                Undo.RecordObject(m, "Rename marker");
                Undo.RecordObject(m.gameObject, "Rename marker");
                string oldLabel = m.label;
                m.label = to;
                if (!string.IsNullOrEmpty(oldLabel) && m.gameObject.name.Contains(oldLabel))
                    m.gameObject.name = m.gameObject.name.Replace(oldLabel, to);
                EditorUtility.SetDirty(m);
            }
            if (markers.Count > 0)
                UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(markers[0].gameObject.scene);

            if (db != null && locations.Count > 0)
            {
                Undo.RecordObject(db, "Rename locations");
                foreach (LocationInfo loc in locations)
                {
                    if (Same(loc.locationName)) loc.locationName = to;
                    if (Same(loc.entranceLandmark)) loc.entranceLandmark = to;
                    if (Same(loc.building)) loc.building = to;
                }
                EditorUtility.SetDirty(db);
                AssetDatabase.SaveAssets();
            }

            string next = "Done. Next: Save & Import (building names), then Export Markers (map labels), then save the scene.";
            Debug.Log($"[CampusModelMarkerTools] Renamed \"{from}\" to \"{to}\" in {count} place(s). {next}");
            EditorUtility.DisplayDialog("Rename Destination", next, "OK");
            return buildings.Count > 0;
        }

        // ------------------------------------------------------------------ add missing entrances

        private const float HasEntranceDistance = 6f;  // an entrance this close to a building's walls counts as its own
        private const float EntranceOffset = 1f;       // new entrances: this far outside the wall

        /// <summary>
        /// Adds an entrance marker for every named building that has none: on the wall closest to a walkway,
        /// 1 m outside it, labelled with the building's name. A best guess at the door: check each one.
        /// </summary>
        internal static void AddMissingEntrances()
        {
            Transform mapRoot = FindMapRoot();
            if (mapRoot == null) return;
            Transform markersRoot = GetOrCreateMarkersRoot(mapRoot);
            if (markersRoot == null) return;

            // Buildings by name (several blocks can share one name)
            var buildings = new Dictionary<string, List<List<Vector2>>>(StringComparer.OrdinalIgnoreCase);
            var allRings = new List<List<Vector2>>();
            foreach (CampusBuilding b in mapRoot.GetComponentsInChildren<CampusBuilding>(false))
            {
                List<Vector2> ring = RingOf(mapRoot, b);
                if (ring == null) continue;
                allRings.Add(ring);
                string name = (b.displayName ?? "").Trim();
                if (name.Length == 0) continue;
                if (!buildings.TryGetValue(name, out List<List<Vector2>> list)) buildings[name] = list = new List<List<Vector2>>();
                list.Add(ring);
            }

            var entrances = new List<Vector2>();
            foreach (CampusModelMarker m in markersRoot.GetComponentsInChildren<CampusModelMarker>(true))
                if (m.kind == CampusModelMarker.MarkerKind.Entrance)
                {
                    Vector3 l = mapRoot.InverseTransformPoint(m.transform.position);
                    entrances.Add(new Vector2(l.x, l.z));
                }

            var pathPoints = new List<Vector2>();
            Transform paths = mapRoot.Find(ModelName + "/Imported/Paths");
            if (paths != null)
                foreach (MeshFilter mf in paths.GetComponentsInChildren<MeshFilter>(false))
                {
                    if (mf.sharedMesh == null || !mf.sharedMesh.isReadable) continue;
                    foreach (Vector3 v in mf.sharedMesh.vertices)
                    {
                        Vector3 l = mapRoot.InverseTransformPoint(mf.transform.TransformPoint(v));
                        pathPoints.Add(new Vector2(l.x, l.z));
                    }
                }

            var plan = new List<(string name, Vector2 pos)>();
            var skipped = new List<string>();
            foreach (KeyValuePair<string, List<List<Vector2>>> kv in buildings)
            {
                bool has = false;
                foreach (Vector2 e in entrances)
                    foreach (List<Vector2> ring in kv.Value)
                        if (PointInPolygon(e, ring) || DistanceToRing(e, ring) <= HasEntranceDistance) has = true;
                if (has) { skipped.Add(kv.Key); continue; }
                if (BestDoorSpot(kv.Value, allRings, pathPoints, out Vector2 spot)) plan.Add((kv.Key, spot));
            }
            plan.Sort((a, b) => string.Compare(a.name, b.name, StringComparison.OrdinalIgnoreCase));

            if (plan.Count == 0)
            {
                EditorUtility.DisplayDialog("Add Missing Entrance Markers", "Every named building already has an entrance marker.", "OK");
                return;
            }
            var sb = new StringBuilder();
            foreach (var p in plan) sb.AppendLine("• " + p.name);
            if (!EditorUtility.DisplayDialog("Add Missing Entrance Markers",
                    $"Add {plan.Count} entrance marker(s), each on the wall nearest a walkway, 1 m outside:\n\n{sb}\n" +
                    $"({skipped.Count} building(s) already have one.) These are guesses: check each door in the Scene view.",
                    "Add", "Cancel"))
                return;

            Undo.SetCurrentGroupName("Add missing entrance markers");
            int group = Undo.GetCurrentGroup();
            GameObject last = null;
            foreach (var (name, pos) in plan)
            {
                var go = new GameObject("Entrance - " + name);
                Undo.RegisterCreatedObjectUndo(go, "Add entrance");
                go.transform.SetParent(markersRoot, false);
                go.transform.localPosition = markersRoot.InverseTransformPoint(mapRoot.TransformPoint(new Vector3(pos.x, 0f, pos.y)));
                CampusModelMarker m = go.AddComponent<CampusModelMarker>();
                m.kind = CampusModelMarker.MarkerKind.Entrance;
                m.label = name;
                last = go;
            }
            Undo.CollapseUndoOperations(group);
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(markersRoot.gameObject.scene);
            if (last != null) { Selection.activeGameObject = last; EditorGUIUtility.PingObject(last); }
            string next = $"Added {plan.Count} entrance marker(s) under {ModelName}/{MarkersName}. Move any that aren't at the real door, then Export Markers and save the scene.";
            Debug.Log("[CampusModelMarkerTools] " + next);
            EditorUtility.DisplayDialog("Add Missing Entrance Markers", next, "OK");
        }

        /// <summary>One building block's outline (MapRoot-local xz), or null if it isn't a plain imported block.</summary>
        private static List<Vector2> RingOf(Transform mapRoot, CampusBuilding b)
        {
            MeshFilter mf = b.GetComponent<MeshFilter>();
            Mesh mesh = mf != null ? mf.sharedMesh : null;
            if (mesh == null || mesh.vertexCount < 15 || mesh.vertexCount % 5 != 0) return null;
            Vector3[] v = mesh.vertices;
            int n = mesh.vertexCount / 5;
            var ring = new List<Vector2>(n);
            for (int i = 0; i < n; i++)
            {
                Vector3 l = mapRoot.InverseTransformPoint(b.transform.TransformPoint(v[i]));
                ring.Add(new Vector2(l.x, l.z));
            }
            return ring;
        }

        private static float DistanceToRing(Vector2 p, List<Vector2> ring)
        {
            float best = float.MaxValue;
            for (int i = 0; i < ring.Count; i++)
            {
                Vector2 a = ring[i], b = ring[(i + 1) % ring.Count], ab = b - a;
                float t = ab.sqrMagnitude > 1e-6f ? Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude) : 0f;
                best = Mathf.Min(best, Vector2.Distance(p, a + ab * t));
            }
            return best;
        }

        /// <summary>
        /// Samples every wall of the building each metre and picks the spot whose outside point is closest to a
        /// walkway and not inside any building. No walkways: the middle of the longest wall.
        /// </summary>
        private static bool BestDoorSpot(List<List<Vector2>> rings, List<List<Vector2>> allRings, List<Vector2> pathPoints, out Vector2 spot)
        {
            spot = Vector2.zero;
            float best = float.MaxValue;
            bool found = false;
            float longest = 0f;
            Vector2 fallback = Vector2.zero;
            foreach (List<Vector2> ring in rings)
                for (int i = 0; i < ring.Count; i++)
                {
                    Vector2 a = ring[i], b = ring[(i + 1) % ring.Count], ab = b - a;
                    float len = ab.magnitude;
                    if (len < 0.5f) continue;
                    Vector2 dir = ab / len, normal = new Vector2(-dir.y, dir.x);
                    if (PointInPolygon((a + b) * 0.5f + normal * 0.05f, ring)) normal = -normal; // point outward
                    if (len > longest)
                    {
                        Vector2 mid = (a + b) * 0.5f + normal * EntranceOffset;
                        if (!InsideAny(allRings, mid)) { longest = len; fallback = mid; }
                    }
                    if (pathPoints.Count == 0) continue;
                    int steps = Mathf.Max(1, Mathf.FloorToInt(len));
                    for (int s = 0; s <= steps; s++)
                    {
                        Vector2 p = a + dir * (len * s / steps) + normal * EntranceOffset;
                        if (InsideAny(allRings, p)) continue;
                        float d = float.MaxValue;
                        foreach (Vector2 q in pathPoints)
                        {
                            float dd = (q - p).sqrMagnitude;
                            if (dd < d) d = dd;
                        }
                        if (d < best) { best = d; spot = p; found = true; }
                    }
                }
            if (!found && longest > 0f) { spot = fallback; found = true; }
            return found;
        }

        // ------------------------------------------------------------------ helpers

        private static Transform FindMapRoot()
        {
            GameObject root = GameObject.Find(MapRootName);
            if (root == null)
                EditorUtility.DisplayDialog("Campus Markers", $"No '{MapRootName}' object in the open scene.", "OK");
            return root != null ? root.transform : null;
        }

        private static Transform GetOrCreateMarkersRoot(Transform mapRoot)
        {
            Transform model = mapRoot.Find(ModelName);
            if (model == null)
            {
                EditorUtility.DisplayDialog("Campus Markers", $"No {MapRootName}/{ModelName}. Import the campus model first.", "OK");
                return null;
            }
            Transform markers = model.Find(MarkersName);
            if (markers != null) return markers;
            GameObject go = new GameObject(MarkersName);
            Undo.RegisterCreatedObjectUndo(go, "Add Markers Root");
            go.transform.SetParent(model, false);
            return go.transform;
        }

        /// <summary>
        /// Building outlines in MapRoot-local xz, read back from the imported blocks: the importer puts the
        /// roof outline first (n vertices) and then 4 wall vertices per edge, so vertexCount = 5n.
        /// </summary>
        private static List<List<Vector2>> GetBuildingRings(Transform mapRoot, out int skipped)
        {
            List<List<Vector2>> rings = new List<List<Vector2>>();
            skipped = 0;
            foreach (CampusBuilding b in mapRoot.GetComponentsInChildren<CampusBuilding>(false))
            {
                MeshFilter mf = b.GetComponent<MeshFilter>();
                Mesh mesh = mf != null ? mf.sharedMesh : null;
                if (mesh == null || mesh.vertexCount < 15 || mesh.vertexCount % 5 != 0) { skipped++; continue; }
                Vector3[] v = mesh.vertices;
                int n = mesh.vertexCount / 5;
                List<Vector2> ring = new List<Vector2>(n);
                for (int i = 0; i < n; i++)
                {
                    Vector3 l = mapRoot.InverseTransformPoint(b.transform.TransformPoint(v[i]));
                    ring.Add(new Vector2(l.x, l.z));
                }
                rings.Add(ring);
            }
            return rings;
        }

        private static bool NearestWall(List<List<Vector2>> rings, Vector2 p, out Vector2 onWall, out Vector2 outward)
        {
            onWall = p; outward = Vector2.up;
            float best = float.MaxValue;
            List<Vector2> bestRing = null;
            Vector2 bestDir = Vector2.zero;
            foreach (List<Vector2> ring in rings)
            {
                for (int i = 0; i < ring.Count; i++)
                {
                    Vector2 a = ring[i], b = ring[(i + 1) % ring.Count];
                    Vector2 ab = b - a;
                    float len2 = ab.sqrMagnitude;
                    if (len2 < 1e-6f) continue;
                    float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / len2);
                    Vector2 q = a + ab * t;
                    float d = (p - q).sqrMagnitude;
                    if (d < best) { best = d; onWall = q; bestRing = ring; bestDir = ab.normalized; }
                }
            }
            if (bestRing == null) return false;
            Vector2 n1 = new Vector2(-bestDir.y, bestDir.x);
            outward = PointInPolygon(onWall + n1 * 0.05f, bestRing) ? -n1 : n1;
            return true;
        }

        private static bool InsideAny(List<List<Vector2>> rings, Vector2 p)
        {
            foreach (List<Vector2> r in rings) if (PointInPolygon(p, r)) return true;
            return false;
        }

        private static bool PointInPolygon(Vector2 p, List<Vector2> poly)
        {
            bool inside = false;
            for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
            {
                Vector2 a = poly[i], b = poly[j];
                if ((a.y > p.y) != (b.y > p.y) && p.x < (b.x - a.x) * (p.y - a.y) / (b.y - a.y) + a.x)
                    inside = !inside;
            }
            return inside;
        }

        private static HashSet<string> LoadLibraryNames(out bool found)
        {
            HashSet<string> names = new HashSet<string>();
            XRReferenceImageLibrary lib = AssetDatabase.LoadAssetAtPath<XRReferenceImageLibrary>(ImageLibraryPath);
            found = lib != null;
            if (lib != null) for (int i = 0; i < lib.count; i++) names.Add(lib[i].name);
            return names;
        }

        private static string Slug(string s)
        {
            StringBuilder sb = new StringBuilder();
            foreach (char c in (s ?? "").ToLowerInvariant())
            {
                if (char.IsLetterOrDigit(c)) sb.Append(c);
                else if (sb.Length > 0 && sb[sb.Length - 1] != '_') sb.Append('_');
            }
            string r = sb.ToString().Trim('_');
            if (r.Length > 40) r = r.Substring(0, 40).TrimEnd('_');
            return r.Length > 0 ? r : "marker";
        }

        private static string UniqueId(string baseId, HashSet<string> used)
        {
            if (!used.Contains(baseId)) return baseId;
            for (int i = 2; ; i++) if (!used.Contains(baseId + "_" + i)) return baseId + "_" + i;
        }

        private static string GetPath(Transform t)
        {
            return t.parent == null ? t.name : GetPath(t.parent) + "/" + t.name;
        }

        private static string Join(List<string> lines, int max)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < lines.Count && i < max; i++) sb.Append("• ").Append(lines[i]).Append('\n');
            if (lines.Count > max) sb.Append($"…and {lines.Count - max} more.");
            return sb.ToString().TrimEnd();
        }
    }
}
