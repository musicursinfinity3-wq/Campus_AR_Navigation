using System;
using System.Collections.Generic;
using CampusNavigation.Data;
using UnityEditor;
using UnityEngine;

namespace CampusNavigation.EditorTools
{
    /// <summary>
    /// Tools > Campus Nav > Campus Map Editor: fix the walkable map without hand-editing JSON, and place and export
    /// the entrance and QR sign markers (Markers section, see CampusModelMarkerTools).
    /// - Draw a new walkway, paved area or blocked area by clicking on the ground in the Scene view.
    /// - Select an imported path (or its centre lane) to change its width or type, hide it, or delete it.
    /// - Select a hand-drawn walkway / area to drag its points, or delete it.
    /// Changes go into Assets/Data/MapSource/bsu_campus_selection.json (backed up to MapBackups/ on each save),
    /// so every import keeps them. "Save & Import" rebuilds the model and bakes the NavMesh.
    /// </summary>
    public class CampusPathEditor : EditorWindow
    {
        private const string SelectionFile = "Assets/Data/MapSource/bsu_campus_selection.json";
        private static readonly string[] Kinds = { "footway", "path", "steps", "pedestrian", "service", "unclassified", "residential" };
        private static readonly string[] KindLabels =
        {
            "footway (walkway, gets a centre lane)", "path (walkway, gets a centre lane)", "steps (walkway, gets a centre lane)",
            "pedestrian (walkway, gets a centre lane)", "service (road, no centre lane)", "unclassified (road, no centre lane)",
            "residential (road, no centre lane)"
        };

        private enum DrawKind { None, Walkway, PavedArea, BlockedArea, GroundOutline, Building }
        private static readonly Color BuildingColor = new Color(0.85f, 0.85f, 1f);
        private static readonly Color OutlineColor = new Color(1f, 0.6f, 0.1f);

        private CampusSelection data;

        private string renameFrom = "Open Gym", renameTo = "Covered Court"; // Rename destination row
        private string loadError;
        private bool dirty;
        private Vector2 scroll;

        private DrawKind drawing = DrawKind.None;
        private readonly List<Vector2> draft = new List<Vector2>(); // MapRoot-local x, z
        private string draftName = "";
        private int draftKind;
        private float draftWidth = 2f;
        private bool editOutline;

        [MenuItem("Tools/Campus Nav/Campus Map Editor")]
        private static void Open()
        {
            CampusPathEditor w = GetWindow<CampusPathEditor>(false, "Campus Map Editor");
            w.minSize = new Vector2(360, 420);
        }

        private void OnEnable()
        {
            SceneView.duringSceneGui += OnSceneGUI;
            UnityEditor.Selection.selectionChanged += Repaint;
            Reload();
        }

        private void OnDisable()
        {
            SceneView.duringSceneGui -= OnSceneGUI;
            UnityEditor.Selection.selectionChanged -= Repaint;
        }

        private void Reload()
        {
            data = CampusSelection.Load(SelectionFile, out loadError);
            dirty = false;
            StopDrawing();
            SceneView.RepaintAll();
        }

        private static Transform MapRoot
        {
            get
            {
                GameObject go = GameObject.Find("MapRoot");
                return go != null ? go.transform : null;
            }
        }

        // ------------------------------------------------------------------ window

        private void OnGUI()
        {
            if (data == null)
            {
                EditorGUILayout.HelpBox(loadError ?? "Selection file not loaded.", MessageType.Error);
                if (GUILayout.Button("Reload")) Reload();
                // The marker tools don't use the selection file, so they stay available
                if (!EditorApplication.isPlayingOrWillChangePlaymode)
                {
                    EditorGUILayout.Space(8);
                    MarkersSection();
                }
                return;
            }

            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                EditorGUILayout.HelpBox("Exit Play mode to edit paths, areas, buildings and markers. Changes made in Play mode " +
                                        "are thrown away when Play mode ends.", MessageType.Warning);
                return;
            }

            scroll = EditorGUILayout.BeginScrollView(scroll);

            EditorGUILayout.HelpBox(
                "Changes are saved to the selection file, so every import keeps them. They show in the model after Save & Import.",
                MessageType.Info);

            using (new EditorGUILayout.HorizontalScope())
            {
                // Always clickable: saves any changes, then rebuilds the model (same as the Import OSM window's defaults)
                if (GUILayout.Button("Save & Import", GUILayout.Height(28))) SaveAndImport();
                using (new EditorGUI.DisabledScope(!dirty))
                {
                    if (GUILayout.Button("Save only", GUILayout.Height(28))) Save();
                }
                if (GUILayout.Button(dirty ? "Discard changes" : "Reload", GUILayout.Height(28)))
                {
                    if (!dirty || EditorUtility.DisplayDialog("Campus Map Editor", "Discard the unsaved changes?", "Discard", "Keep"))
                        Reload();
                }
            }
            if (dirty) EditorGUILayout.LabelField("Unsaved changes", EditorStyles.boldLabel);
            if (GUILayout.Button(new GUIContent("Import Map Edits from Phone…",
                    "Reads map_edits.json saved by Admin > Map Editor on the phone (blocked areas). Click Save & Import after.")))
            {
                // After this GUI pass: the file picker and dialogs would break the window's layout
                EditorApplication.delayCall += () =>
                {
                    if (PhoneMapEditImporter.Apply(data)) MarkDirty();
                };
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(new GUIContent("Export to Google Earth (KML)…",
                        "Saves buildings, walkways, paved and blocked areas and the scene's markers as a KML in real coordinates, " +
                        "to open and edit in Google Earth or My Maps.")))
                    EditorApplication.delayCall += () => GoogleEarthKml.Export(data);
                if (GUILayout.Button(new GUIContent("Import from Google Earth (KML)…",
                        "Reads a KML edited in Google Earth and makes its positions the model's (shows the changes first). " +
                        "Then Save & Import, Export Markers and save the scene.")))
                    EditorApplication.delayCall += () => { if (GoogleEarthKml.Import(data)) MarkDirty(); };
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(new GUIContent("Remove 'BSU' from Names…",
                        "Takes the leading BSU off building names, marker labels and Location Database names so they all match. " +
                        "Then Save & Import, Export Markers and save the scene.")))
                    EditorApplication.delayCall += () => { if (CampusModelMarkerTools.RemoveBsuFromNames(data)) MarkDirty(); };
                if (GUILayout.Button(new GUIContent("Add Missing Entrance Markers…",
                        "Adds an entrance marker for each named building without one, on the wall nearest a walkway. Check each door after.")))
                    EditorApplication.delayCall += CampusModelMarkerTools.AddMissingEntrances;
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField("Rename destination", GUILayout.Width(120f));
                renameFrom = EditorGUILayout.TextField(renameFrom);
                EditorGUILayout.LabelField("->", GUILayout.Width(18f));
                renameTo = EditorGUILayout.TextField(renameTo);
                if (GUILayout.Button(new GUIContent("Rename…",
                        "Renames a building, its entrance markers and its Location Database entry. Then Save & Import, Export Markers and save the scene."),
                        GUILayout.Width(80f)))
                {
                    string from = renameFrom, to = renameTo;
                    EditorApplication.delayCall += () => { if (CampusModelMarkerTools.RenameDestination(data, from, to)) MarkDirty(); };
                }
            }
            if (GUILayout.Button(new GUIContent("Download BSU Map Photos…",
                    "Downloads each destination's picture from map.bsu.edu.ph into Assets/Images/LocationPhotos and puts it in the " +
                    "Location Database's empty Entrance Photo slots (shown on the arrival card). Needs internet in the Editor only.")))
                EditorApplication.delayCall += BsuMapPhotoImporter.Run;

            EditorGUILayout.Space(8);
            DrawNewSection();
            EditorGUILayout.Space(8);
            GroundOutlineSection();
            EditorGUILayout.Space(8);
            SelectedSection();
            EditorGUILayout.Space(8);
            MarkersSection();

            EditorGUILayout.EndScrollView();
        }

        /// <summary>Entrance and QR sign markers (was the Tools > Campus Nav > Markers menu).</summary>
        private static void MarkersSection()
        {
            EditorGUILayout.LabelField("Markers (entrances and QR signs)", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(
                "After adding or moving markers: save the scene, then Export Markers to Campus Map so the next APK has them.",
                MessageType.None);

            // Each tool may open a dialog: run it after this GUI pass so the window's layout stays valid
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Add Entrance Marker")) Run(CampusModelMarkerTools.AddEntrance);
                if (GUILayout.Button("Add QR Sign Marker")) Run(CampusModelMarkerTools.AddQRSign);
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(new GUIContent("Snap QR Sign to Nearest Wall", "Moves the selected QR sign markers onto the nearest building wall of the model, facing out.")))
                    Run(CampusModelMarkerTools.SnapToWall);
                if (GUILayout.Button(new GUIContent("Assign QR Images", "Gives every QR sign without a QR image the next unused BSU_QR image.")))
                    Run(CampusModelMarkerTools.AssignQRImages);
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(new GUIContent("Import Marker Fixes from Phone", "Reads marker_fixes.json saved by Admin > Fix Marker on the phone.")))
                    Run(CampusModelMarkerTools.ImportMarkerFixes);
                if (GUILayout.Button("Export Markers to Campus Map", GUILayout.Height(24)))
                    Run(CampusModelMarkerTools.Export);
            }
        }

        private static void Run(Action tool)
        {
            EditorApplication.delayCall += () => tool();
        }

        private void DrawNewSection()
        {
            EditorGUILayout.LabelField("Draw new", EditorStyles.boldLabel);
            if (drawing == DrawKind.None)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("Walkway")) StartDrawing(DrawKind.Walkway);
                    if (GUILayout.Button("Paved area")) StartDrawing(DrawKind.PavedArea);
                    if (GUILayout.Button("Blocked area")) StartDrawing(DrawKind.BlockedArea);
                    if (GUILayout.Button("Building")) StartDrawing(DrawKind.Building);
                }
                EditorGUILayout.LabelField("Blocked area = trees, fences or construction that people can't walk through.", EditorStyles.miniLabel);
                return;
            }

            int needed = drawing == DrawKind.Walkway ? 2 : 3;
            EditorGUILayout.HelpBox(
                $"Drawing a {Describe(drawing)}. Click on the ground in the Scene view to add points " +
                $"({draft.Count} so far, at least {needed}). Backspace removes the last point, Enter finishes, Esc cancels.",
                MessageType.None);
            if (drawing != DrawKind.GroundOutline) draftName = EditorGUILayout.TextField("Name", draftName);
            if (drawing == DrawKind.Walkway)
            {
                draftKind = EditorGUILayout.Popup("Type", draftKind, KindLabels);
                draftWidth = Mathf.Max(0.5f, EditorGUILayout.FloatField("Width (m)", draftWidth));
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(draft.Count < needed))
                {
                    if (GUILayout.Button("Finish")) FinishDrawing();
                }
                if (GUILayout.Button("Remove last point") && draft.Count > 0) { draft.RemoveAt(draft.Count - 1); SceneView.RepaintAll(); }
                if (GUILayout.Button("Cancel")) StopDrawing();
            }
        }

        private void GroundOutlineSection()
        {
            EditorGUILayout.LabelField("Ground outline (cut off land)", EditorStyles.boldLabel);
            int n = data.groundOutline?.Length ?? 0;
            if (n < 3)
            {
                EditorGUILayout.LabelField("The ground is automatic now. Draw your own edge to cut off land you don't want: " +
                                           "the ground stops at the edge, and anything completely outside it disappears from the model.",
                                           EditorStyles.wordWrappedMiniLabel);
                using (new EditorGUI.DisabledScope(drawing != DrawKind.None))
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("Start from current ground")) StartFromCurrentGround();
                    if (GUILayout.Button("Draw new outline")) StartDrawing(DrawKind.GroundOutline);
                }
                return;
            }

            EditorGUILayout.LabelField($"Your outline: {n} points (orange line in the Scene view).");
            EditorGUI.BeginChangeCheck();
            editOutline = EditorGUILayout.ToggleLeft("Edit the outline in the Scene view", editOutline);
            if (EditorGUI.EndChangeCheck()) SceneView.RepaintAll();
            if (editOutline)
                EditorGUILayout.LabelField("Drag a yellow point to move it. Click an orange square to add a point there. " +
                                           "Hold Ctrl and click a (red) point to remove it.", EditorStyles.wordWrappedMiniLabel);
            using (new EditorGUI.DisabledScope(drawing != DrawKind.None))
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Redraw outline")) StartDrawing(DrawKind.GroundOutline);
                if (GUILayout.Button("Use automatic ground")
                    && EditorUtility.DisplayDialog("Campus Map Editor", "Remove your ground outline and go back to the automatic ground?", "Remove", "Cancel"))
                {
                    data.groundOutline = new SelectionPoint[0];
                    editOutline = false;
                    MarkDirty();
                }
            }
        }

        /// <summary>Copies the imported ground's edge (MapRoot/CampusModel/Imported/Ground) as editable points.</summary>
        private void StartFromCurrentGround()
        {
            Transform root = MapRoot;
            Transform ground = root != null ? root.Find("CampusModel/Imported/Ground") : null;
            MeshFilter mf = ground != null ? ground.GetComponent<MeshFilter>() : null;
            if (mf == null || mf.sharedMesh == null || mf.sharedMesh.vertexCount < 3)
            {
                EditorUtility.DisplayDialog("Campus Map Editor", "No imported ground found (MapRoot/CampusModel/Imported/Ground). Import the model first, or use Draw new outline.", "OK");
                return;
            }
            Vector3[] v = mf.sharedMesh.vertices; // the ground mesh's vertices are its outline, in order
            SelectionPoint[] pts = new SelectionPoint[v.Length];
            for (int i = 0; i < v.Length; i++)
            {
                Vector3 local = root.InverseTransformPoint(ground.TransformPoint(v[i]));
                pts[i] = new SelectionPoint { x = (float)Math.Round(local.x, 2), z = (float)Math.Round(local.z, 2) };
            }
            data.groundOutline = pts;
            editOutline = true;
            MarkDirty();
        }

        private void SelectedSection()
        {
            EditorGUILayout.LabelField("Selected", EditorStyles.boldLabel);
            GameObject go = UnityEditor.Selection.activeGameObject;
            CampusBuilding building = go != null ? go.GetComponent<CampusBuilding>() : null;
            if (building != null)
            {
                BuildingGUI(building);
                return;
            }
            CampusPathInfo info = go != null ? go.GetComponent<CampusPathInfo>() : null;
            if (info == null)
            {
                EditorGUILayout.LabelField("Click a building, path, centre lane, paved area or blocked area in the Scene view or Hierarchy.", EditorStyles.wordWrappedMiniLabel);
                return;
            }

            switch (info.source)
            {
                case CampusPathInfo.PathSource.OsmPath:
                    OsmPathGUI(info);
                    break;
                case CampusPathInfo.PathSource.ExtraPath:
                    if (!ValidIndex(data.extraPaths, info.index)) { StaleGUI(); return; }
                    ExtraPathGUI(info.index);
                    break;
                case CampusPathInfo.PathSource.ExtraArea:
                    if (!ValidIndex(data.extraAreas, info.index)) { StaleGUI(); return; }
                    AreaGUI(ref data.extraAreas, info.index, "paved area");
                    break;
                case CampusPathInfo.PathSource.BlockedArea:
                    if (!ValidIndex(data.blockedAreas, info.index)) { StaleGUI(); return; }
                    AreaGUI(ref data.blockedAreas, info.index, "blocked area");
                    EditorGUILayout.LabelField("Click a red square in the middle of an edge to add a point there. " +
                                               "Hold Ctrl and click a point to remove it.", EditorStyles.wordWrappedMiniLabel);
                    break;
            }
        }

        /// <summary>
        /// A building block: rename it or delete it from the selection file, so the change survives every import
        /// (deleting it only in the Hierarchy is undone by the next import).
        /// </summary>
        private void BuildingGUI(CampusBuilding building)
        {
            int i = data.buildings == null ? -1 : Array.FindIndex(data.buildings, b => b != null && b.osmId == building.osmId);
            if (i < 0) { StaleGUI(); return; }
            SelectionBuilding sb = data.buildings[i];
            int parts = sb.outerWayIds != null && sb.outerWayIds.Length > 1 ? sb.outerWayIds.Length : 1;
            EditorGUILayout.LabelField($"Building (OpenStreetMap {sb.osmType} {sb.osmId}" + (parts > 1 ? $", {parts} blocks" : "") + ")");

            EditorGUI.BeginChangeCheck();
            string name = EditorGUILayout.TextField("Name", sb.name ?? "");
            float height = EditorGUILayout.FloatField(new GUIContent("Height (m)", "0 = from OpenStreetMap, or the default height"), sb.height);
            if (EditorGUI.EndChangeCheck())
            {
                sb.name = name.Trim();
                sb.height = Mathf.Max(0f, height);
                MarkDirty();
            }
            EditorGUILayout.LabelField("Only for you in the Editor: buildings are invisible in the app (they only hide arrows behind them). " +
                                       "Destinations come from the Entrance markers.", EditorStyles.wordWrappedMiniLabel);

            // Shape
            bool custom = sb.osmType == "custom";
            bool shaped = sb.customOutline != null && sb.customOutline.Length >= 3;
            if (!shaped)
            {
                if (GUILayout.Button("Edit shape")) StartEditingShape(sb, building, parts);
                EditorGUILayout.LabelField("To move or reshape this building, click Edit shape first.", EditorStyles.miniLabel);
            }
            else
            {
                EditorGUILayout.LabelField($"Shape: {sb.customOutline.Length} corners (light outline in the Scene view). Drag a yellow corner to move it, " +
                                           "click a square in the middle of a wall to add a corner, hold Ctrl and click a corner to remove it.",
                                           EditorStyles.wordWrappedMiniLabel);
                MoveGUI(sb.customOutline);
                if (!custom && GUILayout.Button("Reset shape to OpenStreetMap")) { sb.customOutline = new SelectionPoint[0]; MarkDirty(); }
            }

            if (GUILayout.Button("Delete building")
                && EditorUtility.DisplayDialog("Campus Map Editor",
                    $"Delete '{(string.IsNullOrEmpty(sb.name) ? "Building " + sb.osmId : sb.name)}'" + (parts > 1 ? $" (all {parts} blocks)" : "") +
                    " from the model? It stays deleted after every import.", "Delete", "Cancel"))
            {
                data.buildings = RemoveAt(data.buildings, i);
                UnityEditor.Selection.activeGameObject = null;
                MarkDirty();
            }
        }

        /// <summary>
        /// Copies the selected block's footprint (the roof corners of its mesh) into the building's customOutline,
        /// so its corners can be dragged. A building made of several blocks becomes this one block.
        /// </summary>
        private void StartEditingShape(SelectionBuilding sb, CampusBuilding block, int parts)
        {
            Transform root = MapRoot;
            MeshFilter mf = block.GetComponent<MeshFilter>();
            Mesh mesh = mf != null ? mf.sharedMesh : null;
            // The importer's prism has n roof corners first, then 4 vertices per wall: 5n vertices in all
            if (root == null || mesh == null || mesh.vertexCount < 15 || mesh.vertexCount % 5 != 0)
            {
                EditorUtility.DisplayDialog("Campus Map Editor", "Can't read this building's shape. Re-import the model, then try again.", "OK");
                return;
            }
            if (parts > 1 && !EditorUtility.DisplayDialog("Campus Map Editor",
                    $"This building has {parts} blocks. Editing its shape keeps only the block you selected; the others are removed. Continue?",
                    "Continue", "Cancel"))
                return;

            Vector3[] v = mesh.vertices;
            int n = mesh.vertexCount / 5;
            SelectionPoint[] pts = new SelectionPoint[n];
            for (int i = 0; i < n; i++)
            {
                Vector3 local = root.InverseTransformPoint(block.transform.TransformPoint(v[i]));
                pts[i] = new SelectionPoint { x = (float)Math.Round(local.x, 2), z = (float)Math.Round(local.z, 2) };
            }
            sb.customOutline = pts;
            MarkDirty();
        }

        private string NextCustomBuildingId()
        {
            int max = 0;
            if (data.buildings != null)
                foreach (SelectionBuilding b in data.buildings)
                    if (b?.osmId != null && b.osmId.StartsWith("custom_") && int.TryParse(b.osmId.Substring(7), out int k)) max = Mathf.Max(max, k);
            return "custom_" + (max + 1);
        }

        private void OsmPathGUI(CampusPathInfo info)
        {
            int i = Array.FindIndex(data.paths, p => p != null && p.osmId == info.osmId);
            if (i < 0) { StaleGUI(); return; }
            SelectionPath sp = data.paths[i];
            EditorGUILayout.LabelField("OpenStreetMap path " + sp.osmId + (info.isCenterLane ? " (you clicked its centre lane)" : ""));

            EditorGUI.BeginChangeCheck();
            sp.name = EditorGUILayout.TextField("Name", sp.name ?? "");
            sp.kind = Kinds[KindPopup(sp.kind)];
            sp.width = Mathf.Max(0.5f, EditorGUILayout.FloatField("Width (m)", sp.width));
            sp.hidden = EditorGUILayout.Toggle(new GUIContent("Hidden", "Left out of the model; untick to bring it back."), sp.hidden);
            if (EditorGUI.EndChangeCheck()) MarkDirty();

            if (GUILayout.Button("Delete this path from the file"))
            {
                if (EditorUtility.DisplayDialog("Campus Map Editor", $"Delete OpenStreetMap path {sp.osmId} from the selection file?\n\nTip: 'Hidden' does the same but can be undone easily.", "Delete", "Cancel"))
                {
                    data.paths = RemoveAt(data.paths, i);
                    MarkDirty();
                }
            }
        }

        private void ExtraPathGUI(int i)
        {
            SelectionExtraPath ep = data.extraPaths[i];
            EditorGUILayout.LabelField($"Hand-drawn walkway {i + 1} ({(ep.points?.Length ?? 0)} points)");
            EditorGUI.BeginChangeCheck();
            ep.name = EditorGUILayout.TextField("Name", ep.name ?? "");
            ep.kind = Kinds[KindPopup(string.IsNullOrEmpty(ep.kind) ? "footway" : ep.kind)];
            ep.width = Mathf.Max(0.5f, EditorGUILayout.FloatField("Width (m)", ep.width > 0f ? ep.width : 2f));
            if (EditorGUI.EndChangeCheck()) MarkDirty();

            EditorGUILayout.LabelField("Drag the yellow points in the Scene view to reshape it.", EditorStyles.miniLabel);
            MoveGUI(ep.points);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Add point at end")) { ep.points = ExtendEnd(ep.points); MarkDirty(); }
                using (new EditorGUI.DisabledScope((ep.points?.Length ?? 0) <= 2))
                {
                    if (GUILayout.Button("Remove last point")) { ep.points = RemoveAt(ep.points, ep.points.Length - 1); MarkDirty(); }
                }
            }
            if (GUILayout.Button("Delete this walkway"))
            {
                if (EditorUtility.DisplayDialog("Campus Map Editor", $"Delete hand-drawn walkway '{ep.name}'?", "Delete", "Cancel"))
                {
                    data.extraPaths = RemoveAt(data.extraPaths, i);
                    MarkDirty();
                }
            }
        }

        private void AreaGUI(ref SelectionExtraArea[] list, int i, string what)
        {
            SelectionExtraArea a = list[i];
            EditorGUILayout.LabelField($"Hand-drawn {what} {i + 1} ({(a.points?.Length ?? 0)} points)");
            EditorGUI.BeginChangeCheck();
            a.name = EditorGUILayout.TextField("Name", a.name ?? "");
            if (EditorGUI.EndChangeCheck()) MarkDirty();
            EditorGUILayout.LabelField("Drag the yellow points in the Scene view to reshape it.", EditorStyles.miniLabel);
            MoveGUI(a.points);
            if (GUILayout.Button("Delete this " + what))
            {
                if (EditorUtility.DisplayDialog("Campus Map Editor", $"Delete {what} '{a.name}'?", "Delete", "Cancel"))
                {
                    list = RemoveAt(list, i);
                    MarkDirty();
                }
            }
        }

        private static void StaleGUI()
        {
            EditorGUILayout.HelpBox("This object no longer matches the selection file (something was deleted). Click Save & Import to rebuild the model, then select it again.", MessageType.Warning);
        }

        private int KindPopup(string kind)
        {
            int k = Array.IndexOf(Kinds, (kind ?? "").Trim().ToLowerInvariant());
            if (k < 0) k = 0;
            return EditorGUILayout.Popup("Type", k, KindLabels);
        }

        // ------------------------------------------------------------------ scene view

        private void OnSceneGUI(SceneView view)
        {
            if (data == null || EditorApplication.isPlayingOrWillChangePlaymode) return;
            Transform root = MapRoot;
            if (root == null) return;

            CampusPathInfo info = UnityEditor.Selection.activeGameObject != null
                ? UnityEditor.Selection.activeGameObject.GetComponent<CampusPathInfo>()
                : null;

            // Outlines of all hand-drawn items
            for (int i = 0; i < data.extraPaths.Length; i++)
                DrawLine(root, data.extraPaths[i].points, false, new Color(0.2f, 0.8f, 1f));
            for (int i = 0; i < data.extraAreas.Length; i++)
                DrawLine(root, data.extraAreas[i].points, true, new Color(0.3f, 1f, 0.4f));
            for (int i = 0; i < data.blockedAreas.Length; i++)
                DrawLine(root, data.blockedAreas[i].points, true, new Color(1f, 0.3f, 0.3f));
            if (data.buildings != null)
                foreach (SelectionBuilding b in data.buildings)
                    if (b?.customOutline != null && b.customOutline.Length >= 3) DrawLine(root, b.customOutline, true, BuildingColor);
            bool hasOutline = data.groundOutline != null && data.groundOutline.Length >= 3;
            if (hasOutline) DrawLine(root, data.groundOutline, true, OutlineColor);

            // Corner handles on the selected building's edited shape
            CampusBuilding selBuilding = UnityEditor.Selection.activeGameObject != null
                ? UnityEditor.Selection.activeGameObject.GetComponent<CampusBuilding>() : null;
            if (drawing == DrawKind.None && selBuilding != null && data.buildings != null)
            {
                SelectionBuilding sb = Array.Find(data.buildings, b => b != null && b.osmId == selBuilding.osmId);
                if (sb?.customOutline != null && sb.customOutline.Length >= 3)
                {
                    MoveHandle(root, sb.customOutline);
                    sb.customOutline = ShapeHandles(root, sb.customOutline, 3, BuildingColor);
                }
            }
            if (hasOutline && editOutline && drawing == DrawKind.None) OutlineHandles(root);

            // Point handles on the selected hand-drawn item
            if (drawing == DrawKind.None && info != null)
            {
                SelectionPoint[] pts = null;
                if (info.source == CampusPathInfo.PathSource.ExtraPath && ValidIndex(data.extraPaths, info.index)) pts = data.extraPaths[info.index].points;
                else if (info.source == CampusPathInfo.PathSource.ExtraArea && ValidIndex(data.extraAreas, info.index)) pts = data.extraAreas[info.index].points;
                else if (info.source == CampusPathInfo.PathSource.BlockedArea && ValidIndex(data.blockedAreas, info.index))
                {
                    // Blocked areas can also get or lose points (squares to add, Ctrl+click to remove)
                    SelectionExtraArea ba = data.blockedAreas[info.index];
                    MoveHandle(root, ba.points);
                    ba.points = ShapeHandles(root, ba.points, 3, new Color(1f, 0.3f, 0.3f));
                }
                if (pts != null)
                {
                    MoveHandle(root, pts);
                    PointHandles(root, pts);
                }
            }

            if (drawing != DrawKind.None) DrawingInput(root);
        }

        // ---- Moving a whole shape

        private static readonly Color MoveHandleColor = new Color(0.2f, 0.85f, 1f);
        private float moveStep = 0.1f;
        private static readonly float[] MoveSteps = { 0.05f, 0.1f, 0.5f, 1f };
        private static readonly string[] MoveStepLabels = { "5 cm", "10 cm", "50 cm", "1 m" };

        private static Vector3 Centre(SelectionPoint[] pts)
        {
            Vector3 c = Vector3.zero;
            int n = 0;
            foreach (SelectionPoint p in pts)
            {
                if (p == null) continue;
                c += new Vector3(p.x, 0f, p.z);
                n++;
            }
            return n > 0 ? c / n : Vector3.zero;
        }

        private void MoveBy(SelectionPoint[] pts, float dx, float dz)
        {
            if (pts == null) return;
            foreach (SelectionPoint p in pts)
            {
                if (p == null) continue;
                p.x = (float)Math.Round(p.x + dx, 2);
                p.z = (float)Math.Round(p.z + dz, 2);
            }
            MarkDirty();
            SceneView.RepaintAll();
        }

        /// <summary>
        /// Blue square in the middle of the selected shape: drag it to move the whole shape along the ground.
        /// </summary>
        private void MoveHandle(Transform root, SelectionPoint[] pts)
        {
            if (pts == null || pts.Length == 0) return;
            Vector3 centreLocal = Centre(pts);
            Vector3 world = root.TransformPoint(new Vector3(centreLocal.x, 0.05f, centreLocal.z));
            float size = HandleUtility.GetHandleSize(world) * 0.15f;
            Handles.color = MoveHandleColor;
            // Outline for looks; the grab area is a solid cube (RectangleHandleCap only reacts near its edges,
            // so clicking inside the square did nothing)
            if (Event.current.type == EventType.Repaint)
                Handles.RectangleHandleCap(0, world, Quaternion.LookRotation(root.up, root.forward), size * 1.4f, EventType.Repaint);
            EditorGUI.BeginChangeCheck();
            Vector3 moved = Handles.Slider2D(world, root.up, root.right, root.forward, size, Handles.CubeHandleCap, Vector2.zero);
            if (EditorGUI.EndChangeCheck())
            {
                Vector3 local = root.InverseTransformPoint(moved);
                MoveBy(pts, local.x - centreLocal.x, local.z - centreLocal.z);
            }
            Handles.Label(world + root.right * size * 1.2f, "Move");
        }

        /// <summary>Move buttons for the selected shape (North = +z, East = +x in the model).</summary>
        private void MoveGUI(SelectionPoint[] pts)
        {
            if (pts == null || pts.Length == 0) return;
            EditorGUILayout.LabelField("Move the whole shape: drag the blue Move square in the Scene view, or use the buttons.",
                EditorStyles.wordWrappedMiniLabel);
            int stepIndex = Mathf.Max(0, Array.IndexOf(MoveSteps, moveStep));
            moveStep = MoveSteps[EditorGUILayout.Popup("Step", stepIndex, MoveStepLabels)];
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("◄ West")) MoveBy(pts, -moveStep, 0f);
                if (GUILayout.Button("▲ North")) MoveBy(pts, 0f, moveStep);
                if (GUILayout.Button("▼ South")) MoveBy(pts, 0f, -moveStep);
                if (GUILayout.Button("East ►")) MoveBy(pts, moveStep, 0f);
            }
        }

        private void PointHandles(Transform root, SelectionPoint[] pts)
        {
            Handles.color = Color.yellow;
            for (int i = 0; i < pts.Length; i++)
            {
                if (pts[i] == null) continue;
                Vector3 world = root.TransformPoint(new Vector3(pts[i].x, 0.05f, pts[i].z));
                float size = HandleUtility.GetHandleSize(world) * 0.08f;
                EditorGUI.BeginChangeCheck();
                Vector3 moved = Handles.Slider2D(world, root.up, root.right, root.forward, size, Handles.SphereHandleCap, Vector2.zero);
                if (EditorGUI.EndChangeCheck())
                {
                    Vector3 local = root.InverseTransformPoint(moved);
                    pts[i].x = (float)Math.Round(local.x, 2);
                    pts[i].z = (float)Math.Round(local.z, 2);
                    MarkDirty();
                }
            }
        }

        /// <summary>Ground outline editing: drag points, click a midpoint square to add one, Ctrl+click a point to remove it.</summary>
        private void OutlineHandles(Transform root)
        {
            data.groundOutline = ShapeHandles(root, data.groundOutline, 3, OutlineColor);
        }

        /// <summary>
        /// Point editing for a closed shape: drag a yellow point to move it, click a square in the middle of an
        /// edge to add a point there, hold Ctrl and click a (red) point to remove it. Returns the new point array.
        /// </summary>
        private SelectionPoint[] ShapeHandles(Transform root, SelectionPoint[] pts, int minPoints, Color addColor)
        {
            if (pts == null || pts.Length == 0) return pts;
            Event e = Event.current;
            if (e.type == EventType.MouseMove
                || ((e.type == EventType.KeyDown || e.type == EventType.KeyUp) && (e.keyCode == KeyCode.LeftControl || e.keyCode == KeyCode.RightControl)))
                SceneView.RepaintAll(); // so the red "remove" points appear as soon as Ctrl is held

            if (e.control)
            {
                Handles.color = Color.red;
                for (int i = 0; i < pts.Length; i++)
                {
                    if (pts[i] == null) continue;
                    Vector3 world = root.TransformPoint(new Vector3(pts[i].x, 0.05f, pts[i].z));
                    float size = HandleUtility.GetHandleSize(world) * 0.08f;
                    if (Handles.Button(world, Quaternion.identity, size, size, Handles.SphereHandleCap))
                    {
                        if (pts.Length > minPoints) { MarkDirty(); return RemoveAt(pts, i); }
                        Debug.LogWarning($"[CampusPathEditor] This shape needs at least {minPoints} points.");
                        return pts;
                    }
                }
                return pts;
            }

            PointHandles(root, pts);
            Handles.color = addColor;
            for (int i = 0; i < pts.Length; i++)
            {
                SelectionPoint a = pts[i], b = pts[(i + 1) % pts.Length];
                if (a == null || b == null) continue;
                Vector3 mid = root.TransformPoint(new Vector3((a.x + b.x) * 0.5f, 0.05f, (a.z + b.z) * 0.5f));
                float size = HandleUtility.GetHandleSize(mid) * 0.05f;
                if (Handles.Button(mid, Quaternion.identity, size, size, Handles.CubeHandleCap))
                {
                    List<SelectionPoint> l = new List<SelectionPoint>(pts);
                    l.Insert(i + 1, new SelectionPoint
                    {
                        x = (float)Math.Round((a.x + b.x) * 0.5f, 2),
                        z = (float)Math.Round((a.z + b.z) * 0.5f, 2)
                    });
                    MarkDirty();
                    return l.ToArray();
                }
            }
            return pts;
        }

        private void DrawingInput(Transform root)
        {
            int id = GUIUtility.GetControlID(FocusType.Passive);
            HandleUtility.AddDefaultControl(id);
            Event e = Event.current;

            if (e.type == EventType.MouseDown && e.button == 0 && !e.alt)
            {
                Ray ray = HandleUtility.GUIPointToWorldRay(e.mousePosition);
                Plane ground = new Plane(root.up, root.position);
                if (ground.Raycast(ray, out float d))
                {
                    Vector3 local = root.InverseTransformPoint(ray.GetPoint(d));
                    draft.Add(new Vector2((float)Math.Round(local.x, 2), (float)Math.Round(local.z, 2)));
                    Repaint();
                }
                e.Use();
            }
            else if (e.type == EventType.KeyDown)
            {
                if (e.keyCode == KeyCode.Backspace && draft.Count > 0) { draft.RemoveAt(draft.Count - 1); Repaint(); e.Use(); }
                else if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter)
                {
                    if (draft.Count >= (drawing == DrawKind.Walkway ? 2 : 3)) FinishDrawing();
                    e.Use();
                }
                else if (e.keyCode == KeyCode.Escape) { StopDrawing(); Repaint(); e.Use(); }
            }

            // Preview
            Color c = drawing == DrawKind.Walkway ? new Color(0.2f, 0.8f, 1f) : drawing == DrawKind.PavedArea ? new Color(0.3f, 1f, 0.4f)
                : drawing == DrawKind.GroundOutline ? OutlineColor : drawing == DrawKind.Building ? BuildingColor : new Color(1f, 0.3f, 0.3f);
            Handles.color = c;
            for (int i = 0; i < draft.Count; i++)
            {
                Vector3 p = root.TransformPoint(new Vector3(draft[i].x, 0.05f, draft[i].y));
                Handles.SphereHandleCap(0, p, Quaternion.identity, HandleUtility.GetHandleSize(p) * 0.08f, EventType.Repaint);
                if (i > 0) Handles.DrawAAPolyLine(4f, root.TransformPoint(new Vector3(draft[i - 1].x, 0.05f, draft[i - 1].y)), p);
            }
            if (drawing != DrawKind.Walkway && draft.Count >= 3)
                Handles.DrawAAPolyLine(2f, root.TransformPoint(new Vector3(draft[draft.Count - 1].x, 0.05f, draft[draft.Count - 1].y)),
                    root.TransformPoint(new Vector3(draft[0].x, 0.05f, draft[0].y)));
            if (e.type == EventType.MouseMove) SceneView.RepaintAll();
        }

        private static void DrawLine(Transform root, SelectionPoint[] pts, bool closed, Color color)
        {
            if (pts == null || pts.Length < 2) return;
            List<Vector3> w = new List<Vector3>();
            foreach (SelectionPoint p in pts) if (p != null) w.Add(root.TransformPoint(new Vector3(p.x, 0.05f, p.z)));
            if (closed && w.Count > 2) w.Add(w[0]);
            Handles.color = color;
            Handles.DrawAAPolyLine(3f, w.ToArray());
        }

        // ------------------------------------------------------------------ actions

        private void StartDrawing(DrawKind kind)
        {
            drawing = kind;
            draft.Clear();
            draftName = "";
            draftKind = 0;
            draftWidth = 2f;
            SceneView.lastActiveSceneView?.Focus();
            SceneView.RepaintAll();
        }

        private void StopDrawing()
        {
            drawing = DrawKind.None;
            draft.Clear();
            SceneView.RepaintAll();
        }

        private void FinishDrawing()
        {
            SelectionPoint[] pts = new SelectionPoint[draft.Count];
            for (int i = 0; i < draft.Count; i++) pts[i] = new SelectionPoint { x = draft[i].x, z = draft[i].y };
            string name = string.IsNullOrWhiteSpace(draftName) ? Describe(drawing) : draftName.Trim();

            switch (drawing)
            {
                case DrawKind.Walkway:
                    data.extraPaths = Append(data.extraPaths, new SelectionExtraPath { name = name, kind = Kinds[draftKind], width = draftWidth, points = pts });
                    break;
                case DrawKind.PavedArea:
                    data.extraAreas = Append(data.extraAreas, new SelectionExtraArea { name = name, points = pts });
                    break;
                case DrawKind.BlockedArea:
                    data.blockedAreas = Append(data.blockedAreas, new SelectionExtraArea { name = name, points = pts });
                    break;
                case DrawKind.GroundOutline:
                    data.groundOutline = pts;
                    editOutline = true;
                    break;
                case DrawKind.Building:
                    data.buildings = Append(data.buildings, new SelectionBuilding
                    {
                        osmType = "custom",
                        osmId = NextCustomBuildingId(),
                        outerWayIds = new string[0],
                        name = string.IsNullOrWhiteSpace(draftName) ? "" : draftName.Trim(),
                        height = 0f,
                        customOutline = pts,
                    });
                    break;
            }
            Debug.Log($"[CampusPathEditor] Added {Describe(drawing)} '{name}' with {pts.Length} points. Click Save & Import to build it.");
            StopDrawing();
            MarkDirty();
        }

        private void Save()
        {
            data.Save(SelectionFile);
            AssetDatabase.Refresh();
            dirty = false;
            Debug.Log("[CampusPathEditor] Saved " + SelectionFile + " (previous version backed up to MapBackups/).");
        }

        private void SaveAndImport()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) return;
            if (dirty) Save(); // nothing changed: no save (and no extra backup), just rebuild
            UnityEditor.Selection.activeGameObject = null;
            // Import after this OnGUI pass: rebuilding the scene in the middle of the window's layout breaks it
            EditorApplication.delayCall += () =>
            {
                OsmCampusImporter.RunWithDefaults();
                Reload();
                Repaint();
            };
        }

        private void MarkDirty()
        {
            dirty = true;
            Repaint();
            SceneView.RepaintAll();
        }

        // ------------------------------------------------------------------ helpers

        private static string Describe(DrawKind k) =>
            k == DrawKind.Walkway ? "walkway" : k == DrawKind.PavedArea ? "paved area" : k == DrawKind.BlockedArea ? "blocked area"
            : k == DrawKind.GroundOutline ? "ground outline" : k == DrawKind.Building ? "building" : "";

        private static bool ValidIndex<T>(T[] arr, int i) => arr != null && i >= 0 && i < arr.Length && arr[i] != null;

        private static T[] Append<T>(T[] arr, T item)
        {
            List<T> l = arr != null ? new List<T>(arr) : new List<T>();
            l.Add(item);
            return l.ToArray();
        }

        private static T[] RemoveAt<T>(T[] arr, int i)
        {
            List<T> l = new List<T>(arr);
            l.RemoveAt(i);
            return l.ToArray();
        }

        private static SelectionPoint[] ExtendEnd(SelectionPoint[] pts)
        {
            if (pts == null || pts.Length == 0) return new[] { new SelectionPoint() };
            SelectionPoint last = pts[pts.Length - 1];
            Vector2 dir = Vector2.right;
            if (pts.Length >= 2)
            {
                SelectionPoint prev = pts[pts.Length - 2];
                Vector2 d = new Vector2(last.x - prev.x, last.z - prev.z);
                if (d.sqrMagnitude > 1e-4f) dir = d.normalized;
            }
            return Append(pts, new SelectionPoint { x = last.x + dir.x * 3f, z = last.z + dir.y * 3f });
        }
    }
}
