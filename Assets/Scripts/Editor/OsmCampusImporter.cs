using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Xml;
using CampusNavigation.Data;
using CampusNavigation.Visualizer;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.AI;

namespace CampusNavigation.EditorTools
{
    /// <summary>
    /// Tools > Campus Nav > Import OSM Campus Model.
    /// Builds a simple 3D campus model under MapRoot from an OpenStreetMap export plus the approved
    /// selection file (which buildings and paths to keep, their names and heights):
    ///   MapRoot / CampusModel / Imported / Buildings  (solid blocks from the real outlines)
    ///                                    / Paths      (flat strips for roads, footpaths and steps)
    ///                                    / Ground     (one flat plane under everything)
    /// Coordinates are MapRoot-local metres: x = east, z = north, y = up, origin at the chosen lat/lon.
    /// Running it again replaces only CampusModel/Imported; anything else you add under CampusModel stays.
    /// Undo (Ctrl+Z) works. The scene is not saved automatically.
    /// Optionally adds the NavMesh Modifiers (Buildings = Not Walkable, Ground = Grass, Paths = Path)
    /// and bakes the NavMesh Surface on CampusModel right after the import.
    /// </summary>
    public class OsmCampusImporter : EditorWindow
    {
        // Blocked areas (flower beds, lawns you may not step on, fences): just above the agent's step height (0.3 m)
        // so the NavMesh treats them as an obstacle, but low, so they don't hide the arrows behind them.
        private const float BlockedHeight = 0.5f;
        private const string DefaultOsmPath = "Assets/Data/MapSource/BSU_map.osm";
        private const string DefaultSelectionPath = "Assets/Data/MapSource/bsu_campus_selection.json";
        private const string MeshAssetPath = "Assets/Data/MapSource/CampusModelMeshes.asset";
        private const string MaterialFolder = "Assets/Data/MapSource/Materials";
        private const string ModelName = "CampusModel";
        private const string ImportedName = "Imported";
        private const string OcclusionMaterialPath = "Assets/MobileARTemplateAssets/Materials/OcclusionMaterial.mat";

        // Metres per degree (same values as the preview maps made on 26 Nov 2026)
        private const double MetresPerDegreeLat = 110540.0;
        private const double MetresPerDegreeLonAtEquator = 111320.0;

        private string osmPath = DefaultOsmPath;
        private string selectionPath = DefaultSelectionPath;
        private Transform parent;
        private bool useSelectionOrigin = true;
        private double originLat = 16.4519961;
        private double originLon = 120.590634;
        private float defaultHeight = 4f;
        private float levelHeight = 3.5f;
        private bool importPaths = true;
        private bool importGround = true;
        private float groundMargin = 20f;
        private float pathLift = 0.02f;
        private bool addNavMeshModifiers = true;
        private bool addCenterLanes = false;   // off: lanes only add thin NavMesh triangles that bend routes
        private bool splitGrassPathAreas = false; // off: one walkable area, holes only for buildings and blocked areas
        private float centerLaneWidth = 0.8f;
        private bool bakeAfterImport = true;
        private Material buildingMaterial;
        private Material pathMaterial;
        private Material groundMaterial;
        private Material blockedMaterial;

        [MenuItem("Tools/Campus Nav/Import OSM Campus Model")]
        private static void Open()
        {
            OsmCampusImporter w = GetWindow<OsmCampusImporter>(true, "Import OSM Campus Model");
            w.minSize = new Vector2(420, 480);
            if (w.parent == null)
            {
                GameObject root = GameObject.Find("MapRoot");
                if (root != null) w.parent = root.transform;
            }
        }

        /// <summary>Imports with the window's default settings (parent = MapRoot). Used by the Path Editor.</summary>
        public static void RunWithDefaults()
        {
            OsmCampusImporter w = CreateInstance<OsmCampusImporter>();
            try
            {
                GameObject root = GameObject.Find("MapRoot");
                if (root == null) { EditorUtility.DisplayDialog("Import OSM", "No 'MapRoot' object in the open scene.", "OK"); return; }
                w.parent = root.transform;
                w.RunImport();
            }
            finally
            {
                DestroyImmediate(w);
            }
        }

        private void OnGUI()
        {
            EditorGUILayout.HelpBox(
                "Builds MapRoot/CampusModel/Imported from the OpenStreetMap export and the approved selection file. " +
                "Re-running replaces only 'Imported'. Map data (c) OpenStreetMap contributors.", MessageType.Info);

            osmPath = PathField("OSM file", osmPath, "osm");
            selectionPath = PathField("Selection file", selectionPath, "json");
            parent = (Transform)EditorGUILayout.ObjectField("Parent (MapRoot)", parent, typeof(Transform), true);

            EditorGUILayout.Space();
            useSelectionOrigin = EditorGUILayout.Toggle("Use selection file origin", useSelectionOrigin);
            using (new EditorGUI.DisabledScope(useSelectionOrigin))
            {
                originLat = EditorGUILayout.DoubleField("Origin latitude", originLat);
                originLon = EditorGUILayout.DoubleField("Origin longitude", originLon);
            }

            EditorGUILayout.Space();
            defaultHeight = Mathf.Max(0.5f, EditorGUILayout.FloatField("Default height (m)", defaultHeight));
            levelHeight = Mathf.Max(1f, EditorGUILayout.FloatField("Height per floor (m)", levelHeight));
            importPaths = EditorGUILayout.Toggle("Import paths", importPaths);
            importGround = EditorGUILayout.Toggle("Import ground", importGround);
            using (new EditorGUI.DisabledScope(!importGround))
                groundMargin = Mathf.Max(0f, EditorGUILayout.FloatField("Ground margin (m)", groundMargin));

            EditorGUILayout.Space();
            buildingMaterial = (Material)EditorGUILayout.ObjectField("Building material", buildingMaterial, typeof(Material), false);
            pathMaterial = (Material)EditorGUILayout.ObjectField("Path material", pathMaterial, typeof(Material), false);
            groundMaterial = (Material)EditorGUILayout.ObjectField("Ground material", groundMaterial, typeof(Material), false);
            EditorGUILayout.LabelField("Empty material slots get simple URP materials in " + MaterialFolder + ".", EditorStyles.miniLabel);

            EditorGUILayout.Space();
            addNavMeshModifiers = EditorGUILayout.Toggle("Add NavMesh modifiers", addNavMeshModifiers);
            bakeAfterImport = EditorGUILayout.Toggle("Bake NavMesh after import", bakeAfterImport);
            splitGrassPathAreas = EditorGUILayout.Toggle("Split Grass / Path areas", splitGrassPathAreas);
            addCenterLanes = EditorGUILayout.Toggle("Add centre lanes", addCenterLanes);
            if (addCenterLanes) centerLaneWidth = EditorGUILayout.Slider("Centre lane width (m)", centerLaneWidth, 0.4f, 2f);
            EditorGUILayout.LabelField("Leave both off for the straightest routes (fewer, bigger NavMesh triangles).", EditorStyles.miniLabel);
            EditorGUILayout.LabelField("Buildings and blocked areas = Not Walkable. Bakes the NavMesh Surface on " + ModelName + ".", EditorStyles.miniLabel);

            EditorGUILayout.Space();
            using (new EditorGUI.DisabledScope(parent == null))
            {
                if (GUILayout.Button("Import", GUILayout.Height(32)))
                    RunImport();
            }
            if (parent == null)
                EditorGUILayout.HelpBox("Pick the MapRoot object as the parent.", MessageType.Warning);
        }

        private static string PathField(string label, string value, string ext)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                value = EditorGUILayout.TextField(label, value);
                if (GUILayout.Button("...", GUILayout.Width(28)))
                {
                    string picked = EditorUtility.OpenFilePanel(label, Path.GetDirectoryName(value) ?? "Assets", ext);
                    if (!string.IsNullOrEmpty(picked))
                    {
                        string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, "..")).Replace('\\', '/') + "/";
                        picked = picked.Replace('\\', '/');
                        value = picked.StartsWith(projectRoot) ? picked.Substring(projectRoot.Length) : picked;
                    }
                }
            }
            return value;
        }

        // ------------------------------------------------------------------ data

        // The selection file's classes are in CampusSelectionData.cs (shared with the Path Editor).

        private class OsmWay
        {
            public List<string> nodeIds = new List<string>();
            public Dictionary<string, string> tags = new Dictionary<string, string>();
        }

        // ------------------------------------------------------------------ import

        private void RunImport()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                EditorUtility.DisplayDialog("Import OSM", "Exit Play mode first: the model can't be rebuilt while the game is running.", "OK");
                return;
            }
            if (!File.Exists(osmPath)) { EditorUtility.DisplayDialog("Import OSM", "OSM file not found:\n" + osmPath, "OK"); return; }
            if (!File.Exists(selectionPath)) { EditorUtility.DisplayDialog("Import OSM", "Selection file not found:\n" + selectionPath, "OK"); return; }

            CampusSelection sel;
            try { sel = JsonUtility.FromJson<CampusSelection>(File.ReadAllText(selectionPath)); }
            catch (Exception e) { EditorUtility.DisplayDialog("Import OSM", "Could not read the selection file:\n" + e.Message, "OK"); return; }
            if (sel == null || sel.buildings == null) { EditorUtility.DisplayDialog("Import OSM", "The selection file has no buildings.", "OK"); return; }

            Dictionary<string, Vector2d> nodes;
            Dictionary<string, OsmWay> ways;
            try { ReadOsm(osmPath, out nodes, out ways); }
            catch (Exception e) { EditorUtility.DisplayDialog("Import OSM", "Could not read the OSM file:\n" + e.Message, "OK"); return; }

            double lat0 = originLat, lon0 = originLon;
            if (useSelectionOrigin && sel.origin != null && (sel.origin.lat != 0 || sel.origin.lon != 0))
            {
                lat0 = sel.origin.lat;
                lon0 = sel.origin.lon;
                originLat = lat0;
                originLon = lon0;
            }
            double metresPerDegreeLon = Math.Cos(lat0 * Math.PI / 180.0) * MetresPerDegreeLonAtEquator;
            Func<string, Vector2?> toLocal = id =>
            {
                if (!nodes.TryGetValue(id, out Vector2d ll)) return null;
                return new Vector2((float)((ll.lon - lon0) * metresPerDegreeLon), (float)((ll.lat - lat0) * MetresPerDegreeLat));
            };

            float fallbackHeight = sel.defaultHeight > 0f ? sel.defaultHeight : defaultHeight;

            // Optional hand-drawn ground outline (Path Editor): the ground follows it, and anything lying
            // completely outside it is left out of the model.
            List<Vector2> outline = Points(sel.groundOutline);
            if (outline.Count > 1 && (outline[0] - outline[outline.Count - 1]).sqrMagnitude < 0.0001f) outline.RemoveAt(outline.Count - 1);
            bool useOutline = outline.Count >= 3;
            List<string> problemsEarly = new List<string>();
            if (useOutline && SelfIntersects(outline))
            {
                problemsEarly.Add("the ground outline crosses itself; it was ignored (fix it in the Campus Map Editor)");
                useOutline = false;
            }
            if (useOutline && SignedArea(outline) > 0f) outline.Reverse(); // clockwise seen from above, so it faces up
            int trimmed = 0;
            EnsureMaterials();

            // Replace only CampusModel/Imported
            Transform model = parent.Find(ModelName);
            if (model == null)
            {
                GameObject m = new GameObject(ModelName);
                Undo.RegisterCreatedObjectUndo(m, "Import OSM Campus Model");
                m.transform.SetParent(parent, false);
                model = m.transform;
            }
            Transform old = model.Find(ImportedName);
            if (old != null) Undo.DestroyObjectImmediate(old.gameObject);

            GameObject imported = new GameObject(ImportedName);
            Undo.RegisterCreatedObjectUndo(imported, "Import OSM Campus Model");
            imported.transform.SetParent(model, false);

            // In the app the model is hidden; buildings stay as invisible occluders that hide arrows behind them
            CampusModelVisibility visibility = model.GetComponent<CampusModelVisibility>();
            if (visibility == null) visibility = Undo.AddComponent<CampusModelVisibility>(model.gameObject);
            Material occlusion = AssetDatabase.LoadAssetAtPath<Material>(OcclusionMaterialPath);
            if (occlusion == null)
                Debug.LogWarning("[OsmCampusImporter] " + OcclusionMaterialPath + " not found: buildings won't hide arrows in the app.");
            Undo.RecordObject(visibility, "Import OSM Campus Model");
            visibility.OcclusionMaterial = occlusion;
            EditorUtility.SetDirty(visibility);
            Transform buildingsRoot = NewChild(imported.transform, "Buildings");
            Transform pathsRoot = NewChild(imported.transform, "Paths");
            Transform lanesRoot = addCenterLanes && importPaths ? NewChild(imported.transform, "CenterLanes") : null;

            List<Mesh> meshes = new List<Mesh>();
            Vector2 min = new Vector2(float.MaxValue, float.MaxValue), max = new Vector2(float.MinValue, float.MinValue);
            int built = 0, skipped = 0;
            List<string> problems = new List<string>(problemsEarly);

            // ---- buildings
            foreach (SelectionBuilding b in sel.buildings)
            {
                if (b == null) continue;
                // A shape edited or drawn in the Path Editor replaces the OpenStreetMap shape (one block)
                List<Vector2> custom = CustomRing(b.customOutline);
                bool isCustom = custom != null;
                if (!isCustom && b.osmType == "custom") { skipped++; problems.Add($"drawn building '{b.name}' has fewer than 3 points"); continue; }
                string[] wayIds = isCustom ? new[] { b.osmId }
                    : (b.outerWayIds != null && b.outerWayIds.Length > 0) ? b.outerWayIds : new[] { b.osmId };
                for (int wi = 0; wi < wayIds.Length; wi++)
                {
                    OsmWay way = null;
                    List<Vector2> ring;
                    if (isCustom) ring = custom;
                    else
                    {
                        if (!ways.TryGetValue(wayIds[wi], out way)) { skipped++; problems.Add($"way {wayIds[wi]} ({b.name}) not in OSM file"); continue; }
                        ring = Ring(way, toLocal);
                    }
                    if (ring == null) { skipped++; problems.Add($"way {wayIds[wi]} ({b.name}) has too few points"); continue; }
                    if (useOutline && !Touches(outline, ring, true)) { trimmed++; continue; }

                    float h = b.height > 0f ? b.height : way != null ? HeightFromTags(way, fallbackHeight) : fallbackHeight;
                    Mesh mesh = BuildPrism(ring, h);
                    string label = string.IsNullOrEmpty(b.name) ? $"Building {b.osmId}" : b.name;
                    if (wayIds.Length > 1) label += $" ({wi + 1})";
                    mesh.name = "Bldg_" + b.osmId + (wayIds.Length > 1 ? "_" + (wi + 1) : "");
                    meshes.Add(mesh);

                    GameObject go = NewMeshObject(buildingsRoot, label, mesh, buildingMaterial);
                    CampusBuilding cb = go.AddComponent<CampusBuilding>();
                    cb.displayName = b.name ?? "";
                    cb.osmType = b.osmType ?? "way";
                    cb.osmId = b.osmId ?? "";
                    cb.height = h;
                    foreach (Vector2 p in ring) { min = Vector2.Min(min, p); max = Vector2.Max(max, p); }
                    built++;
                }
            }

            // ---- paths
            int pathsBuilt = 0;
            if (importPaths && sel.paths != null)
            {
                foreach (SelectionPath sp in sel.paths)
                {
                    if (sp == null || sp.hidden) continue;
                    if (!ways.TryGetValue(sp.osmId, out OsmWay way)) { problems.Add($"path {sp.osmId} not in OSM file"); continue; }
                    List<Vector2> line = new List<Vector2>();
                    foreach (string id in way.nodeIds)
                    {
                        Vector2? p = toLocal(id);
                        if (p.HasValue && (line.Count == 0 || (line[line.Count - 1] - p.Value).sqrMagnitude > 0.0001f)) line.Add(p.Value);
                    }
                    if (line.Count < 2) continue;
                    if (useOutline && !Touches(outline, line, false)) { trimmed++; continue; }
                    Mesh mesh = BuildStrip(line, Mathf.Max(0.5f, sp.width), pathLift);
                    mesh.name = "Path_" + sp.osmId;
                    meshes.Add(mesh);
                    string label = $"Path {sp.kind} {sp.osmId}" + (string.IsNullOrEmpty(sp.name) ? "" : $" ({sp.name})");
                    Tag(NewMeshObject(pathsRoot, label, mesh, pathMaterial), CampusPathInfo.PathSource.OsmPath, sp.osmId, -1, false);
                    if (lanesRoot != null && IsWalkway(sp.kind))
                        Tag(AddCenterLane(lanesRoot, line, sp.width, "Lane_" + sp.osmId, label, meshes), CampusPathInfo.PathSource.OsmPath, sp.osmId, -1, true);
                    foreach (Vector2 p in line) { min = Vector2.Min(min, p); max = Vector2.Max(max, p); }
                    pathsBuilt++;
                }
            }

            // ---- hand-traced walkways and paved areas (model metres, built under Paths)
            if (importPaths && sel.extraPaths != null)
            {
                for (int i = 0; i < sel.extraPaths.Length; i++)
                {
                    SelectionExtraPath ep = sel.extraPaths[i];
                    List<Vector2> line = Points(ep.points);
                    if (line.Count < 2) { problems.Add($"extra path {i + 1} ({ep.name}) has fewer than 2 points"); continue; }
                    if (useOutline && !Touches(outline, line, false)) { trimmed++; continue; }
                    float w = ep.width > 0f ? ep.width : 2f;
                    Mesh mesh = BuildStrip(line, Mathf.Max(0.5f, w), pathLift);
                    mesh.name = "ExtraPath_" + (i + 1);
                    meshes.Add(mesh);
                    string label = $"Path {(string.IsNullOrEmpty(ep.kind) ? "footway" : ep.kind)} extra {i + 1}" + (string.IsNullOrEmpty(ep.name) ? "" : $" ({ep.name})");
                    Tag(NewMeshObject(pathsRoot, label, mesh, pathMaterial), CampusPathInfo.PathSource.ExtraPath, "", i, false);
                    if (lanesRoot != null && IsWalkway(string.IsNullOrEmpty(ep.kind) ? "footway" : ep.kind))
                        Tag(AddCenterLane(lanesRoot, line, w, "Lane_Extra_" + (i + 1), label, meshes), CampusPathInfo.PathSource.ExtraPath, "", i, true);
                    foreach (Vector2 p in line) { min = Vector2.Min(min, p); max = Vector2.Max(max, p); }
                    pathsBuilt++;
                }
            }
            if (importPaths && sel.extraAreas != null)
            {
                for (int i = 0; i < sel.extraAreas.Length; i++)
                {
                    SelectionExtraArea ea = sel.extraAreas[i];
                    List<Vector2> ring = Points(ea.points);
                    if (ring.Count > 1 && (ring[0] - ring[ring.Count - 1]).sqrMagnitude < 0.0001f) ring.RemoveAt(ring.Count - 1);
                    if (ring.Count < 3) { problems.Add($"extra area {i + 1} ({ea.name}) has fewer than 3 points"); continue; }
                    if (useOutline && !Touches(outline, ring, true)) { trimmed++; continue; }
                    if (SignedArea(ring) > 0f) ring.Reverse(); // clockwise seen from above, so it faces up
                    Mesh mesh = BuildFlatPolygon(ring, pathLift);
                    mesh.name = "ExtraArea_" + (i + 1);
                    meshes.Add(mesh);
                    string label = $"Area extra {i + 1}" + (string.IsNullOrEmpty(ea.name) ? "" : $" ({ea.name})");
                    Tag(NewMeshObject(pathsRoot, label, mesh, pathMaterial), CampusPathInfo.PathSource.ExtraArea, "", i, false);
                    foreach (Vector2 p in ring) { min = Vector2.Min(min, p); max = Vector2.Max(max, p); }
                    pathsBuilt++;
                }
            }

            // ---- blocked areas (flower beds, fences, construction): not walkable, but flat to the eye.
            // Each one is an invisible 0.5 m block (under "Blocked", only there so the NavMesh goes around it; it
            // draws nothing and hides nothing) plus a flat red patch on the ground (under "BlockedMarks", ignored
            // by the NavMesh) that you see and click in the Scene view.
            Transform blockedRoot = null;
            if (sel.blockedAreas != null && sel.blockedAreas.Length > 0)
            {
                blockedRoot = NewChild(imported.transform, "Blocked");
                Transform marksRoot = NewChild(imported.transform, "BlockedMarks");
                global::Unity.AI.Navigation.NavMeshModifier ignore = marksRoot.gameObject.AddComponent<global::Unity.AI.Navigation.NavMeshModifier>();
                ignore.ignoreFromBuild = true;
                ignore.applyToChildren = true;
                Material invisible = LoadOrCreateInvisibleMaterial();
                for (int i = 0; i < sel.blockedAreas.Length; i++)
                {
                    SelectionExtraArea ba = sel.blockedAreas[i];
                    List<Vector2> ring = Points(ba.points);
                    if (ring.Count > 1 && (ring[0] - ring[ring.Count - 1]).sqrMagnitude < 0.0001f) ring.RemoveAt(ring.Count - 1);
                    if (ring.Count < 3) { problems.Add($"blocked area {i + 1} ({ba.name}) has fewer than 3 points"); continue; }
                    if (useOutline && !Touches(outline, ring, true)) { trimmed++; continue; }
                    if (SignedArea(ring) > 0f) ring.Reverse();
                    Mesh mesh = BuildPrism(ring, BlockedHeight);
                    mesh.name = "Blocked_" + (i + 1);
                    meshes.Add(mesh);
                    string label = $"Blocked {i + 1}" + (string.IsNullOrEmpty(ba.name) ? "" : $" ({ba.name})");
                    GameObject block = NewMeshObject(blockedRoot, label, mesh, invisible);
                    MeshRenderer br = block.GetComponent<MeshRenderer>();
                    if (br != null) br.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    Tag(block, CampusPathInfo.PathSource.BlockedArea, "", i, false);

                    Mesh flat = BuildFlatPolygon(ring, pathLift + 0.02f);
                    flat.name = "BlockedMark_" + (i + 1);
                    meshes.Add(flat);
                    Tag(NewMeshObject(marksRoot, label, flat, blockedMaterial), CampusPathInfo.PathSource.BlockedArea, "", i, false);
                }
            }

            // ---- ground
            GameObject groundGo = null;
            if (importGround && built > 0)
            {
                Vector2 a = min - Vector2.one * groundMargin, c = max + Vector2.one * groundMargin;
                Mesh g = null;
                if (useOutline)
                {
                    g = BuildFlatPolygon(outline, 0f);
                }
                else if (!string.IsNullOrEmpty(sel.groundWestEdgeWayId))
                {
                    if (ways.TryGetValue(sel.groundWestEdgeWayId, out OsmWay edgeWay))
                    {
                        float offset = sel.groundWestEdgeOffset > 0f ? sel.groundWestEdgeOffset : 1.5f;
                        g = BuildGroundWithWestEdge(edgeWay, toLocal, offset, a, c);
                        if (g == null) problems.Add($"ground west edge way {sel.groundWestEdgeWayId} has too few usable points; ground is a plain rectangle");
                    }
                    else problems.Add($"ground west edge way {sel.groundWestEdgeWayId} not in OSM file; ground is a plain rectangle");
                }
                if (g == null) g = BuildQuad(a, c);
                g.name = "Ground";
                meshes.Add(g);
                groundGo = NewMeshObject(imported.transform, "Ground", g, groundMaterial);
            }

            // ---- NavMesh modifiers (areas looked up by name in Navigation > Areas)
            if (addNavMeshModifiers)
            {
                EnsureCampusNavMeshAreas(problems);
                AddAreaModifier(buildingsRoot.gameObject, "Not Walkable", problems);
                if (splitGrassPathAreas)
                {
                    if (groundGo != null) AddAreaModifier(groundGo, "Grass", problems);
                    AddAreaModifier(pathsRoot.gameObject, "Path", problems);
                }
                if (lanesRoot != null) AddAreaModifier(lanesRoot.gameObject, "Path Center", problems);
                if (blockedRoot != null) AddAreaModifier(blockedRoot.gameObject, "Not Walkable", problems);
            }

            // Entrances and QR signs must stay on the ground, or routes can't reach them
            if (useOutline)
            {
                foreach (CampusModelMarker mk in parent.GetComponentsInChildren<CampusModelMarker>(true))
                {
                    Vector3 lp = parent.InverseTransformPoint(mk.transform.position);
                    if (!InsidePolygon(outline, new Vector2(lp.x, lp.z)))
                        problems.Add($"marker '{mk.name}' is outside the ground outline; routes can't reach it. Move the outline out past it.");
                }
            }

            SaveMeshes(meshes);
            EditorSceneManager.MarkSceneDirty(parent.gameObject.scene);
            Selection_SetActive(imported);

            string msg = $"Imported {built} building blocks and {pathsBuilt} paths under {parent.name}/{ModelName}/{ImportedName}.\n" +
                         $"Origin: {lat0:F7}, {lon0:F7}. Save the scene to keep it.";
            if (useOutline)
                msg += $"\nGround follows your drawn outline; {trimmed} item(s) completely outside it were left out.";
            if (skipped > 0 || problems.Count > 0)
            {
                msg += $"\n\n{problems.Count} problem(s), see the Console.";
                foreach (string pr in problems) Debug.LogWarning("[OsmCampusImporter] " + pr);
            }
            global::Unity.AI.Navigation.NavMeshSurface surface = null;
            if (bakeAfterImport)
            {
                surface = model.GetComponent<global::Unity.AI.Navigation.NavMeshSurface>();
                if (surface == null)
                {
                    msg += $"\n\nNo NavMesh Surface on {ModelName}, so nothing was baked. Add one (Humanoid, Current Object Hierarchy, Render Meshes) and import again.";
                    Debug.LogWarning($"[OsmCampusImporter] No NavMesh Surface on {ModelName}; NavMesh not baked.");
                }
                else msg += "\n\nThe NavMesh is baking now (progress bar at the bottom right). Save the scene when it finishes.";
            }

            Debug.Log("[OsmCampusImporter] " + msg.Replace("\n", " "));
            EditorUtility.DisplayDialog("Import OSM Campus Model", msg, "OK");

            if (surface != null)
                global::Unity.AI.Navigation.Editor.NavMeshAssetManager.instance.StartBakingSurfaces(new UnityEngine.Object[] { surface });
        }

        /// <summary>
        /// Paths meant for walking only. Vehicle roads (service, unclassified, residential, ...) get no centre lane,
        /// so routes are never pulled into the middle of a road.
        /// </summary>
        private static bool IsWalkway(string kind)
        {
            switch ((kind ?? "").Trim().ToLowerInvariant())
            {
                case "footway":
                case "path":
                case "pedestrian":
                case "steps":
                case "cycleway":
                case "corridor":
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// A narrow strip along the middle of a walkway (not a road), 1 cm above it. With the NavMesh area 'Path Center'
        /// (cheaper than 'Path', and a higher area number so it wins where they overlap) routes keep to the
        /// middle of walkways instead of hugging an edge.
        /// </summary>
        private GameObject AddCenterLane(Transform lanesRoot, List<Vector2> line, float pathWidth, string meshName, string label, List<Mesh> meshes)
        {
            float w = Mathf.Clamp(Mathf.Min(centerLaneWidth, pathWidth * 0.6f), 0.3f, 2f);
            Mesh lane = BuildStrip(line, w, pathLift + 0.01f);
            lane.name = meshName;
            meshes.Add(lane);
            return NewMeshObject(lanesRoot, "Lane - " + label, lane, pathMaterial);
        }

        /// <summary>Marks a built object with where it came from in the selection file (for the Path Editor).</summary>
        private static void Tag(GameObject go, CampusPathInfo.PathSource source, string osmId, int index, bool isCenterLane)
        {
            if (go == null) return;
            CampusPathInfo info = go.AddComponent<CampusPathInfo>();
            info.source = source;
            info.osmId = osmId ?? "";
            info.index = index;
            info.isCenterLane = isCenterLane;
        }

        /// <summary>
        /// Sets the campus NavMesh areas in Project Settings (Navigation > Areas):
        /// User 3 = Grass (cost 4), User 4 = Path (cost 2), User 5 = Path Center (cost 1).
        /// Path Center must be in a higher slot than Path so the centre lane wins where it lies on a walkway.
        /// </summary>
        private static void EnsureCampusNavMeshAreas(List<string> problems)
        {
            UnityEngine.Object[] objs = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/NavMeshAreas.asset");
            if (objs == null || objs.Length == 0 || objs[0] == null)
            {
                problems.Add("could not open ProjectSettings/NavMeshAreas.asset; set the areas by hand (Grass 4, Path 2, Path Center 1)");
                return;
            }
            SerializedObject so = new SerializedObject(objs[0]);
            SerializedProperty areas = so.FindProperty("areas");
            if (areas == null || !areas.isArray || areas.arraySize < 6)
            {
                problems.Add("unexpected NavMeshAreas format; set the areas by hand (Grass 4, Path 2, Path Center 1)");
                return;
            }
            // Pure shortest route (like the reference video): every walkable surface costs the same.
            // To prefer walkways again, raise Grass (e.g. 4) and Path (e.g. 2) above Path Center (1).
            SetArea(areas, 3, "Grass", 1f);
            SetArea(areas, 4, "Path", 1f);
            SetArea(areas, 5, "Path Center", 1f);
            if (so.ApplyModifiedPropertiesWithoutUndo())
            {
                EditorUtility.SetDirty(objs[0]);
                AssetDatabase.SaveAssets();
                Debug.Log("[OsmCampusImporter] NavMesh areas set: Grass = 1, Path = 1, Path Center = 1 (pure shortest route).");
            }
        }

        private static void SetArea(SerializedProperty areas, int index, string name, float cost)
        {
            SerializedProperty e = areas.GetArrayElementAtIndex(index);
            e.FindPropertyRelative("name").stringValue = name;
            e.FindPropertyRelative("cost").floatValue = cost;
        }

        /// <summary>Adds (or reuses) a NavMesh Modifier that overrides the area for this object and its children.</summary>
        private static void AddAreaModifier(GameObject go, string areaName, List<string> problems)
        {
            int area = NavMesh.GetAreaFromName(areaName);
            if (area < 0)
            {
                problems.Add($"NavMesh area '{areaName}' not found (Window > AI > Navigation > Areas); no modifier on {go.name}");
                return;
            }
            global::Unity.AI.Navigation.NavMeshModifier mod = go.GetComponent<global::Unity.AI.Navigation.NavMeshModifier>();
            if (mod == null) mod = go.AddComponent<global::Unity.AI.Navigation.NavMeshModifier>();
            mod.overrideArea = true;
            mod.area = area;
            mod.applyToChildren = true;
        }

        private static void Selection_SetActive(GameObject go)
        {
            UnityEditor.Selection.activeGameObject = go;
        }

        private struct Vector2d { public double lat, lon; public Vector2d(double la, double lo) { lat = la; lon = lo; } }

        private static void ReadOsm(string path, out Dictionary<string, Vector2d> nodes, out Dictionary<string, OsmWay> ways)
        {
            nodes = new Dictionary<string, Vector2d>();
            ways = new Dictionary<string, OsmWay>();
            XmlReaderSettings settings = new XmlReaderSettings { IgnoreComments = true, IgnoreWhitespace = true, DtdProcessing = DtdProcessing.Ignore };
            using (XmlReader r = XmlReader.Create(path, settings))
            {
                OsmWay current = null;
                while (r.Read())
                {
                    if (r.NodeType == XmlNodeType.Element)
                    {
                        switch (r.Name)
                        {
                            case "node":
                                nodes[r.GetAttribute("id")] = new Vector2d(
                                    double.Parse(r.GetAttribute("lat"), CultureInfo.InvariantCulture),
                                    double.Parse(r.GetAttribute("lon"), CultureInfo.InvariantCulture));
                                current = null;
                                break;
                            case "way":
                                current = new OsmWay();
                                ways[r.GetAttribute("id")] = current;
                                if (r.IsEmptyElement) current = null;
                                break;
                            case "nd":
                                current?.nodeIds.Add(r.GetAttribute("ref"));
                                break;
                            case "tag":
                                if (current != null) current.tags[r.GetAttribute("k")] = r.GetAttribute("v");
                                break;
                            case "relation":
                                current = null;
                                break;
                        }
                    }
                    else if (r.NodeType == XmlNodeType.EndElement && r.Name == "way")
                    {
                        current = null;
                    }
                }
            }
        }

        private float HeightFromTags(OsmWay way, float fallback)
        {
            if (way.tags.TryGetValue("height", out string hs) &&
                float.TryParse(hs.Replace("m", "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float hv) && hv > 0f)
                return hv;
            if (way.tags.TryGetValue("building:levels", out string ls) &&
                float.TryParse(ls, NumberStyles.Float, CultureInfo.InvariantCulture, out float lv) && lv > 0f)
                return lv * levelHeight;
            return fallback;
        }

        /// <summary>Closed outline in local metres, without the repeated last point, clockwise seen from above.</summary>
        /// <summary>Clockwise ring from a Path Editor shape, or null if it has fewer than 3 points.</summary>
        private static List<Vector2> CustomRing(SelectionPoint[] points)
        {
            List<Vector2> ring = Points(points);
            if (ring.Count > 1 && (ring[0] - ring[ring.Count - 1]).sqrMagnitude < 0.0001f) ring.RemoveAt(ring.Count - 1);
            if (ring.Count < 3) return null;
            if (SignedArea(ring) > 0f) ring.Reverse(); // make it clockwise (x = east, z = north)
            return ring;
        }

        private static List<Vector2> Ring(OsmWay way, Func<string, Vector2?> toLocal)
        {
            List<Vector2> ring = new List<Vector2>();
            foreach (string id in way.nodeIds)
            {
                Vector2? p = toLocal(id);
                if (!p.HasValue) continue;
                if (ring.Count == 0 || (ring[ring.Count - 1] - p.Value).sqrMagnitude > 0.0001f) ring.Add(p.Value);
            }
            if (ring.Count > 1 && (ring[0] - ring[ring.Count - 1]).sqrMagnitude < 0.0001f) ring.RemoveAt(ring.Count - 1);
            if (ring.Count < 3) return null;
            if (SignedArea(ring) > 0f) ring.Reverse(); // make it clockwise (x = east, z = north)
            return ring;
        }

        /// <summary>True if p is inside the polygon (even-odd rule).</summary>
        private static bool InsidePolygon(List<Vector2> poly, Vector2 p)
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

        private static bool SegmentsCross(Vector2 a, Vector2 b, Vector2 c, Vector2 d)
        {
            float d1 = Cross(c, d, a), d2 = Cross(c, d, b), d3 = Cross(a, b, c), d4 = Cross(a, b, d);
            return ((d1 > 0f && d2 < 0f) || (d1 < 0f && d2 > 0f)) && ((d3 > 0f && d4 < 0f) || (d3 < 0f && d4 > 0f));
        }

        /// <summary>
        /// True if any part of the shape is on the ground outline: a point inside it, or an edge crossing it.
        /// Shapes that are completely outside return false and are left out of the model.
        /// </summary>
        private static bool Touches(List<Vector2> outline, List<Vector2> pts, bool closed)
        {
            foreach (Vector2 p in pts) if (InsidePolygon(outline, p)) return true;
            int segs = closed ? pts.Count : pts.Count - 1;
            for (int i = 0; i < segs; i++)
            {
                Vector2 a = pts[i], b = pts[(i + 1) % pts.Count];
                for (int j = 0; j < outline.Count; j++)
                    if (SegmentsCross(a, b, outline[j], outline[(j + 1) % outline.Count])) return true;
            }
            // The outline may sit entirely inside a big shape
            return closed && pts.Count >= 3 && InsidePolygon(pts, outline[0]);
        }

        /// <summary>True if two non-neighbouring edges of the closed polygon cross.</summary>
        private static bool SelfIntersects(List<Vector2> poly)
        {
            int n = poly.Count;
            for (int i = 0; i < n; i++)
                for (int j = i + 1; j < n; j++)
                {
                    if (j == i + 1 || (i == 0 && j == n - 1)) continue;
                    if (SegmentsCross(poly[i], poly[(i + 1) % n], poly[j], poly[(j + 1) % n])) return true;
                }
            return false;
        }

        private static float SignedArea(List<Vector2> p)
        {
            float a = 0f;
            for (int i = 0; i < p.Count; i++)
            {
                Vector2 u = p[i], v = p[(i + 1) % p.Count];
                a += u.x * v.y - v.x * u.y;
            }
            return a * 0.5f;
        }

        // ------------------------------------------------------------------ meshes
        // Unity draws a triangle's front face when its vertices run clockwise as seen by the camera.
        // Outlines are clockwise seen from above (x = east, z = north), so roofs face up and walls face out.

        private static Mesh BuildPrism(List<Vector2> ring, float height)
        {
            List<Vector3> v = new List<Vector3>();
            List<int> t = new List<int>();

            // Roof
            List<int> roof = Triangulate(ring);
            foreach (Vector2 p in ring) v.Add(new Vector3(p.x, height, p.y));
            t.AddRange(roof);

            // Walls (separate vertices per wall for flat shading)
            for (int i = 0; i < ring.Count; i++)
            {
                Vector2 a = ring[i], b = ring[(i + 1) % ring.Count];
                int s = v.Count;
                v.Add(new Vector3(a.x, 0f, a.y));     // a bottom
                v.Add(new Vector3(a.x, height, a.y)); // a top
                v.Add(new Vector3(b.x, height, b.y)); // b top
                v.Add(new Vector3(b.x, 0f, b.y));     // b bottom
                t.Add(s); t.Add(s + 2); t.Add(s + 1);
                t.Add(s); t.Add(s + 3); t.Add(s + 2);
            }

            Mesh m = new Mesh();
            m.SetVertices(v);
            m.SetTriangles(t, 0);
            m.RecalculateNormals();
            m.RecalculateBounds();
            return m;
        }

        /// <summary>Ear clipping for a clockwise simple polygon; falls back to a fan if it gets stuck.</summary>
        private static List<int> Triangulate(List<Vector2> poly)
        {
            List<int> result = new List<int>();
            List<int> idx = new List<int>();
            for (int i = 0; i < poly.Count; i++) idx.Add(i);

            int guard = poly.Count * poly.Count + 10;
            while (idx.Count > 3 && guard-- > 0)
            {
                bool clipped = false;
                for (int i = 0; i < idx.Count; i++)
                {
                    int ia = idx[(i + idx.Count - 1) % idx.Count], ib = idx[i], ic = idx[(i + 1) % idx.Count];
                    Vector2 a = poly[ia], b = poly[ib], c = poly[ic];
                    if (Cross(a, b, c) >= 0f) continue; // reflex (or flat) corner for a clockwise polygon
                    bool inside = false;
                    for (int j = 0; j < idx.Count && !inside; j++)
                    {
                        int k = idx[j];
                        if (k == ia || k == ib || k == ic) continue;
                        inside = PointInTriangle(poly[k], a, b, c);
                    }
                    if (inside) continue;
                    result.Add(ia); result.Add(ib); result.Add(ic);
                    idx.RemoveAt(i);
                    clipped = true;
                    break;
                }
                if (!clipped) break;
            }
            if (idx.Count == 3)
            {
                result.Add(idx[0]); result.Add(idx[1]); result.Add(idx[2]);
            }
            else if (idx.Count > 3)
            {
                for (int i = 1; i < idx.Count - 1; i++) { result.Add(idx[0]); result.Add(idx[i]); result.Add(idx[i + 1]); }
            }
            return result;
        }

        private static float Cross(Vector2 a, Vector2 b, Vector2 c)
        {
            return (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x);
        }

        private static bool PointInTriangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
        {
            float d1 = Cross(a, b, p), d2 = Cross(b, c, p), d3 = Cross(c, a, p);
            bool hasNeg = d1 < 0f || d2 < 0f || d3 < 0f;
            bool hasPos = d1 > 0f || d2 > 0f || d3 > 0f;
            return !(hasNeg && hasPos);
        }

        /// <summary>Flat strip along a polyline, facing up, with mitred joints (limited to 2x width).</summary>
        private static Mesh BuildStrip(List<Vector2> line, float width, float y)
        {
            float half = width * 0.5f;
            List<Vector3> v = new List<Vector3>();
            List<int> t = new List<int>();
            for (int i = 0; i < line.Count; i++)
            {
                Vector2 dirIn = i > 0 ? (line[i] - line[i - 1]).normalized : Vector2.zero;
                Vector2 dirOut = i < line.Count - 1 ? (line[i + 1] - line[i]).normalized : Vector2.zero;
                Vector2 dir = (dirIn + dirOut);
                if (dir.sqrMagnitude < 1e-6f) dir = dirOut.sqrMagnitude > 0 ? dirOut : dirIn;
                dir.Normalize();
                Vector2 left = new Vector2(-dir.y, dir.x);
                float scale = 1f;
                Vector2 seg = dirOut.sqrMagnitude > 0 ? dirOut : dirIn;
                Vector2 segLeft = new Vector2(-seg.y, seg.x);
                float cos = Vector2.Dot(left, segLeft);
                if (cos > 0.5f) scale = 1f / cos;
                else scale = 2f;
                Vector2 l = line[i] + left * half * scale;
                Vector2 r = line[i] - left * half * scale;
                v.Add(new Vector3(l.x, y, l.y));
                v.Add(new Vector3(r.x, y, r.y));
                if (i > 0)
                {
                    int L0 = (i - 1) * 2, R0 = L0 + 1, L1 = i * 2, R1 = L1 + 1;
                    t.Add(L0); t.Add(L1); t.Add(R1);
                    t.Add(L0); t.Add(R1); t.Add(R0);
                }
            }
            Mesh m = new Mesh();
            m.SetVertices(v);
            m.SetTriangles(t, 0);
            m.RecalculateNormals();
            m.RecalculateBounds();
            return m;
        }

        /// <summary>
        /// Flat ground from <paramref name="min"/> to <paramref name="max"/> whose west side follows a way
        /// (for example the covered catwalk beside the highway) moved <paramref name="offset"/> metres west.
        /// Past the way's ends the edge runs straight to the ground's south and north sides.
        /// The way must run roughly north-south; points that turn back south are skipped.
        /// Returns null if fewer than two usable points are left.
        /// </summary>
        private static Mesh BuildGroundWithWestEdge(OsmWay way, Func<string, Vector2?> toLocal, float offset, Vector2 min, Vector2 max)
        {
            List<Vector2> line = new List<Vector2>();
            foreach (string id in way.nodeIds)
            {
                Vector2? p = toLocal(id);
                if (p.HasValue) line.Add(new Vector2(p.Value.x - offset, p.Value.y));
            }
            if (line.Count < 2) return null;
            if (line[0].y > line[line.Count - 1].y) line.Reverse(); // south to north

            List<Vector2> edge = new List<Vector2>();
            foreach (Vector2 p in line)
            {
                if (p.y <= min.y || p.y >= max.y) continue;
                if (edge.Count > 0 && p.y <= edge[edge.Count - 1].y + 0.01f) continue;
                edge.Add(new Vector2(Mathf.Clamp(p.x, min.x, max.x - 1f), p.y));
            }
            if (edge.Count < 2) return null;

            List<Vector2> outline = new List<Vector2> { new Vector2(edge[0].x, min.y) };
            outline.AddRange(edge);
            outline.Add(new Vector2(edge[edge.Count - 1].x, max.y));
            outline.Add(new Vector2(max.x, max.y));
            outline.Add(new Vector2(max.x, min.y));
            if (SignedArea(outline) > 0f) outline.Reverse(); // clockwise seen from above, so it faces up

            List<Vector3> v = new List<Vector3>();
            foreach (Vector2 p in outline) v.Add(new Vector3(p.x, 0f, p.y));
            Mesh m = new Mesh();
            m.SetVertices(v);
            m.SetTriangles(Triangulate(outline), 0);
            m.RecalculateNormals();
            m.RecalculateBounds();
            return m;
        }

        /// <summary>Hand-traced points as a polyline, skipping repeated points.</summary>
        private static List<Vector2> Points(SelectionPoint[] points)
        {
            List<Vector2> line = new List<Vector2>();
            if (points == null) return line;
            foreach (SelectionPoint sp in points)
            {
                if (sp == null) continue;
                Vector2 p = new Vector2(sp.x, sp.z);
                if (line.Count == 0 || (line[line.Count - 1] - p).sqrMagnitude > 0.0001f) line.Add(p);
            }
            return line;
        }

        /// <summary>Flat polygon facing up at height y. The outline must be clockwise seen from above.</summary>
        private static Mesh BuildFlatPolygon(List<Vector2> ring, float y)
        {
            List<Vector3> v = new List<Vector3>();
            foreach (Vector2 p in ring) v.Add(new Vector3(p.x, y, p.y));
            Mesh m = new Mesh();
            m.SetVertices(v);
            m.SetTriangles(Triangulate(ring), 0);
            m.RecalculateNormals();
            m.RecalculateBounds();
            return m;
        }

        private static Mesh BuildQuad(Vector2 min, Vector2 max)
        {
            Mesh m = new Mesh();
            m.SetVertices(new List<Vector3>
            {
                new Vector3(min.x, 0f, min.y), new Vector3(min.x, 0f, max.y),
                new Vector3(max.x, 0f, max.y), new Vector3(max.x, 0f, min.y)
            });
            m.SetTriangles(new List<int> { 0, 1, 2, 0, 2, 3 }, 0);
            m.RecalculateNormals();
            m.RecalculateBounds();
            return m;
        }

        // ------------------------------------------------------------------ scene and assets

        private static Transform NewChild(Transform parentT, string name)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parentT, false);
            return go.transform;
        }

        private static GameObject NewMeshObject(Transform parentT, string name, Mesh mesh, Material mat)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parentT, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = mat;
            return go;
        }

        /// <summary>Keeps the generated meshes in one asset file (replaced on every import) instead of inside the scene.</summary>
        private static void SaveMeshes(List<Mesh> meshes)
        {
            if (meshes.Count == 0) return;
            EnsureFolder(Path.GetDirectoryName(MeshAssetPath)?.Replace('\\', '/'));
            if (AssetDatabase.LoadMainAssetAtPath(MeshAssetPath) != null)
                AssetDatabase.DeleteAsset(MeshAssetPath);
            AssetDatabase.CreateAsset(meshes[0], MeshAssetPath);
            for (int i = 1; i < meshes.Count; i++)
                AssetDatabase.AddObjectToAsset(meshes[i], MeshAssetPath);
            AssetDatabase.SaveAssets();
        }

        private void EnsureMaterials()
        {
            if (buildingMaterial == null) buildingMaterial = LoadOrCreateMaterial("CampusBuilding", new Color(0.78f, 0.78f, 0.80f));
            if (pathMaterial == null) pathMaterial = LoadOrCreateMaterial("CampusPath", new Color(0.55f, 0.55f, 0.55f));
            if (groundMaterial == null) groundMaterial = LoadOrCreateMaterial("CampusGround", new Color(0.45f, 0.62f, 0.40f));
            if (blockedMaterial == null) blockedMaterial = LoadOrCreateMaterial("CampusBlocked", new Color(0.85f, 0.35f, 0.35f));
        }

        /// <summary>Draws nothing (fully transparent, no depth, no shadows); used for the NavMesh-only blocks.</summary>
        private static Material LoadOrCreateInvisibleMaterial()
        {
            string path = MaterialFolder + "/CampusBlockedInvisible.mat";
            Material m = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (m != null) return m;
            Shader sh = Shader.Find("Sprites/Default") ?? Shader.Find("Universal Render Pipeline/Unlit");
            m = new Material(sh) { name = "CampusBlockedInvisible" };
            m.color = new Color(1f, 0f, 0f, 0f);
            EnsureFolder(MaterialFolder);
            AssetDatabase.CreateAsset(m, path);
            return m;
        }

        private static Material LoadOrCreateMaterial(string name, Color color)
        {
            string path = MaterialFolder + "/" + name + ".mat";
            Material m = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (m != null) return m;
            Shader sh = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            m = new Material(sh) { name = name };
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", color);
            if (m.HasProperty("_Color")) m.SetColor("_Color", color);
            EnsureFolder(MaterialFolder);
            AssetDatabase.CreateAsset(m, path);
            return m;
        }

        private static void EnsureFolder(string folder)
        {
            if (string.IsNullOrEmpty(folder) || AssetDatabase.IsValidFolder(folder)) return;
            string parentFolder = Path.GetDirectoryName(folder)?.Replace('\\', '/');
            EnsureFolder(parentFolder);
            AssetDatabase.CreateFolder(parentFolder, Path.GetFileName(folder));
        }
    }
}
