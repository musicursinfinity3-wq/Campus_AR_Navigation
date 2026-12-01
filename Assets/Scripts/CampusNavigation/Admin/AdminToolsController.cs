using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using CampusNavigation.Data;
using CampusNavigation.Localization;
using CampusNavigation.Navigation;
using CampusNavigation.Visualizer;
using UnityEngine;
using UnityEngine.UI;

namespace CampusNavigation.Admin
{
    /// <summary>
    /// On-site Admin tools, opened from the Admin panel (PIN): QR Sign Check, X-ray View, Walk Test Log,
    /// Fix Marker on Site and Arrow Height. Drawn with IMGUI as a card at the bottom of the screen while the
    /// camera stays visible; an invisible uGUI blocker under the card stops taps reaching the app UI behind it.
    /// Created on demand (no scene setup). All positions are MapRoot-local metres.
    /// </summary>
    public class AdminToolsController : MonoBehaviour
    {
        public enum Tool { None, SignCheck, XRay, WalkLog, FixMarker, ArrowHeight, MapEdit, Align, Share }

        public const string FixesFileName = "marker_fixes.json";

        private static AdminToolsController instance;

        /// <summary>The controller, created on first use.</summary>
        public static AdminToolsController Instance
        {
            get
            {
                if (instance == null)
                {
                    instance = FindFirstObjectByType<AdminToolsController>();
                    if (instance == null && Application.isPlaying)
                        instance = new GameObject("Admin Tools").AddComponent<AdminToolsController>();
                }
                return instance;
            }
        }

        public Tool ActiveTool { get; private set; } = Tool.None;
        public bool IsWalkLogRecording => walkWriter != null;

        private AdminUIController admin;
        private MapEditTool mapEditor;
        private Transform mapRoot;
        private Transform cam;

        // ------------------------------------------------------------------ lifecycle

        private void Awake()
        {
            if (instance != null && instance != this) { Destroy(gameObject); return; }
            instance = this;
        }

        private void OnDestroy()
        {
            if (instance == this) instance = null;
            StopWalkLog();
            QRAnchorRelocalizer.MeasureOnly = false;
            StopAlignScan();
            if (miniMap != null) Destroy(miniMap.gameObject);
            RestoreXRay();
            if (blockerCanvas != null) Destroy(blockerCanvas.gameObject);
            mapEditor?.Dispose();
            DestroyStyles();
        }

        private void OnApplicationPause(bool paused)
        {
            if (paused) walkWriter?.Flush();
        }

        private bool FindRefs()
        {
            if (mapRoot == null)
            {
                GameObject rootGo = GameObject.Find("MapRoot");
                if (rootGo != null) mapRoot = rootGo.transform;
            }
            if (cam == null && Camera.main != null) cam = Camera.main.transform;
            return mapRoot != null && cam != null;
        }

        /// <summary>Opens a tool (the Admin panel closes itself first).</summary>
        public void Open(Tool tool, AdminUIController adminController)
        {
            admin = adminController;
            if (ActiveTool == tool) return;
            CloseTool();
            FindRefs();
            ActiveTool = tool;
            measurement = null;
            switch (tool)
            {
                case Tool.XRay: SetXRay(true); break;
                case Tool.FixMarker: fixNode = null; fixPage = 0; break;
                case Tool.MapEdit: EnsureMapEditor().Open(); break;
                case Tool.Align: StartAlignScan(); break;
            }
        }

        private MapEditTool EnsureMapEditor()
        {
            if (mapEditor == null)
                mapEditor = new MapEditTool(
                    onClose: () =>
                    {
                        CloseTool();
                        if (admin != null) admin.ShowUserPanelAgain();
                    },
                    onAdmin: BackToAdmin,
                    setXRay: on => { if (on != xrayOn) SetXRay(on); }, // Map Editor AR mode shows the model like X-ray
                    host: this);
            return mapEditor;
        }

        /// <summary>Closes the open tool. A running walk log keeps recording (REC chip in the corner).</summary>
        public void CloseTool()
        {
            UndoUnsavedTurn();
            StopAlignScan();
            mismatchBuilding = null;
            pendingShare = null;
            if (xrayOn) SetXRay(false);
            if (ActiveTool == Tool.MapEdit) mapEditor?.Close();
            ActiveTool = Tool.None;
            fixNode = null;
            if (walkWriter == null) lastWalkSummary = null;
            QRAnchorRelocalizer.MeasureOnly = false;
        }

        /// <summary>Closes everything, including a running walk log (Lock Admin).</summary>
        public void CloseAll()
        {
            CloseTool();
            StopWalkLog();
        }

        private void BackToAdmin()
        {
            CloseTool();
            if (admin != null && !admin.IsAdminPanelActive) admin.ToggleAdminPanel();
        }

        private void Update()
        {
            if (walkWriter != null) UpdateWalkLog();
            if (ActiveTool == Tool.MapEdit) mapEditor?.Update();

            // Measure-only while a tool measures signs against the aligned map. Before the map is aligned, scans in
            // QR Sign Check and Fix Marker on Site align it the normal way (scan frame on screen).
            QRAnchorRelocalizer scanner = QRAnchorRelocalizer.Instance;
            bool aligned = scanner != null && scanner.IsRelocalized;
            bool needMeasure = aligned && !alignScan // "Scan QR to align" moves the map: never measure-only
                               && (ActiveTool == Tool.SignCheck
                                   || (ActiveTool == Tool.FixMarker && fixNode != null && fixNode.nodeType == NodeType.QRAnchor));
            if (ActiveTool != Tool.None && QRAnchorRelocalizer.MeasureOnly != needMeasure)
                QRAnchorRelocalizer.MeasureOnly = needMeasure;

            if (needMeasure && scanner != null
                && scanner.TryGetStableMeasurement(null, out string marker, out Vector3 pos, out float heading))
            {
                measurement = new Measurement { marker = marker, worldPos = pos, worldHeading = heading, time = Time.time };
            }

            if (xrayOn) UpdateXRayDots();
            UpdateMiniMap();
            UpdateBlocker();
        }

        // ------------------------------------------------------------------ shared helpers

        private struct Measurement
        {
            public string marker;
            public Vector3 worldPos;
            public float worldHeading;
            public float time;
        }

        private Measurement? measurement;

        private static CampusMapData Map => MapDataManager.Instance != null ? MapDataManager.Instance.CurrentMap : null;

        private static CampusNode FindSign(string imageName)
        {
            CampusMapData map = Map;
            if (map?.nodes == null || string.IsNullOrEmpty(imageName)) return null;
            return map.nodes.Find(n => n.nodeType == NodeType.QRAnchor && n.qrPayload == imageName);
        }

        private static string NodeLabel(string id)
        {
            CampusNode n = Map?.nodes?.Find(x => x.id == id);
            return n != null ? n.label : id;
        }

        private Vector3 UserLocal()
        {
            return mapRoot.InverseTransformPoint(cam.position);
        }

        private static string Folder(string sub)
        {
            string dir = Path.Combine(Application.persistentDataPath, sub);
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        private static string F(float v, string fmt = "F2") => v.ToString(fmt, Inv);

        private string statusLine;
        private float statusUntil;

        private void Status(string text, float seconds = 4f)
        {
            statusLine = text;
            statusUntil = Time.time + seconds;
        }

        // ------------------------------------------------------------------ 0. Scan QR to Align

        private bool alignScan;
        private Action<string> alignScanHandler;
        private Action alignScanDone;

        /// <summary>
        /// True while an Admin tool is scanning a QR sign to align the map ("Scan QR to Align", the X-ray View's
        /// Scan QR button, the Map Editor's Scan QR). The scan counts as deliberate, like the visitors' scan screen:
        /// it replaces the current alignment instead of being checked against it.
        /// </summary>
        public static bool AlignScanActive => instance != null && instance.alignScan;

        /// <summary>Starts scanning to align the map (scan frame on screen). onAligned runs once the map is aligned.</summary>
        internal void StartAlignScan(Action onAligned = null)
        {
            QRAnchorRelocalizer scanner = QRAnchorRelocalizer.Instance;
            if (scanner == null) { Status("The QR scanner isn't ready yet."); return; }
            StopAlignScan();
            alignScan = true;
            alignScanDone = onAligned;
            measurement = null;
            QRAnchorRelocalizer.MeasureOnly = false;
            scanner.ClearScanCooldowns(); // the sign you just used can be scanned again straight away
            alignScanHandler = id =>
            {
                Action done = alignScanDone;
                StopAlignScan();
                Status($"Map aligned with: {NodeLabel(id)}", 5f);
                done?.Invoke();
            };
            scanner.OnRelocalizedToAnchor += alignScanHandler;
        }

        internal void StopAlignScan()
        {
            if (alignScanHandler != null && QRAnchorRelocalizer.Instance != null)
                QRAnchorRelocalizer.Instance.OnRelocalizedToAnchor -= alignScanHandler;
            alignScanHandler = null;
            alignScanDone = null;
            alignScan = false;
        }

        /// <summary>Scan button and hints for a tool card (X-ray View).</summary>
        private void AlignScanControls()
        {
            QRAnchorRelocalizer scanner = QRAnchorRelocalizer.Instance;
            if (alignScan)
            {
                Hint(scanner != null && scanner.IsSignInView ? scanner.ScanHint : "Fit any QR sign inside the frame and hold still.");
                if (Button("Cancel scan")) StopAlignScan();
            }
            else if (Button("Scan QR to align", scanner == null || !scanner.IsRelocalized))
                StartAlignScan();
        }

        private void DrawAlign()
        {
            QRAnchorRelocalizer scanner = QRAnchorRelocalizer.Instance;
            if (scanner == null) { Text("The QR scanner isn't ready yet."); return; }
            if (alignScan)
            {
                Text("Fit any QR sign inside the frame and hold still. The map lines up with it.");
                Hint(scanner.IsSignInView ? scanner.ScanHint : "Point the camera at a QR sign.");
                if (Button("Cancel scan")) StopAlignScan();
                return;
            }
            Text(scanner.IsRelocalized
                ? $"Map aligned with: <b>{NodeLabel(scanner.ActiveAnchorId)}</b>"
                : "The map is not aligned yet.");
            if (scanner.IsRelocalized && NavigationSessionManager.Instance != null)
                Hint($"Walked {NavigationSessionManager.Instance.DistanceSinceScan:0} m since that scan.");
            if (Button(scanner.IsRelocalized ? "Scan again" : "Scan QR", true)) StartAlignScan();
        }

        // ------------------------------------------------------------------ Mini map (heading-up, top right)

        private const string MiniMapPref = "AdminMiniMapOn";
        private const string MismatchFileName = "building_mismatches.csv";
        private static readonly string[] MismatchNotes = { "Shifted", "Turned", "Wrong shape", "Not there" };

        private AdminMiniMap miniMap;
        private int miniMapPref = -1;
        private bool miniMapBig;
        private MapShapeState mismatchBuilding;
        private string mismatchNote = "";
        private GUIStyle miniMapLabelStyle;

        private bool MiniMapOn
        {
            get
            {
                if (miniMapPref < 0) miniMapPref = PlayerPrefs.GetInt(MiniMapPref, 1);
                return miniMapPref == 1;
            }
            set
            {
                miniMapPref = value ? 1 : 0;
                PlayerPrefs.SetInt(MiniMapPref, miniMapPref);
                PlayerPrefs.Save();
            }
        }

        private bool MiniMapShown => MiniMapOn && ActiveTool != Tool.None && ActiveTool != Tool.MapEdit;

        /// <summary>Top right, under the app's Admin button (GUI units). Small while scanning, so the frame stays clear.</summary>
        private Rect MiniMapRectGui(float sw, float safeTop)
        {
            float size = miniMapBig && !alignScan ? 600f : 320f;
            return new Rect(sw - 24f - size, safeTop + 140f, size, size);
        }

        private void UpdateMiniMap()
        {
            if (!MiniMapShown)
            {
                if (miniMap != null) miniMap.Hide();
                return;
            }
            if (miniMap == null) miniMap = AdminMiniMap.Create();
            float s = Scale;
            Rect g = MiniMapRectGui(Screen.width / s, (Screen.height - Screen.safeArea.yMax) / s);
            miniMap.Show(new Rect(g.x * s, Screen.height - g.yMax * s, g.width * s, g.height * s));
        }

        /// <summary>Size button, the "scan first" note, and taps on a building (opens the mismatch prompt).</summary>
        private void DrawMiniMapControls(float sw, float safeTop, float s)
        {
            if (!MiniMapShown || miniMap == null) return;
            Rect r = MiniMapRectGui(sw, safeTop);
            if (miniMapLabelStyle == null)
                miniMapLabelStyle = new GUIStyle(hintStyle) { alignment = TextAnchor.MiddleCenter, wordWrap = true };
            if (!miniMap.Ready)
                GUI.Label(new Rect(r.x + 16f, r.y + 16f, r.width - 32f, r.height - 32f), "Scan a QR code to show the map", miniMapLabelStyle);

            Rect sizeButton = new Rect(r.xMax - 84f, r.yMax - 84f, 72f, 72f);
            if (!alignScan && GUI.Button(sizeButton, miniMapBig ? "-" : "+", smallButtonStyle)) miniMapBig = !miniMapBig;

            Event e = Event.current;
            if (e.type == EventType.MouseUp && r.Contains(e.mousePosition) && !sizeButton.Contains(e.mousePosition))
            {
                Vector2 px = new Vector2(e.mousePosition.x * s, Screen.height - e.mousePosition.y * s);
                if (miniMap.TryPickBuilding(px, out MapShapeState building))
                {
                    mismatchBuilding = building;
                    mismatchNote = "";
                }
                e.Use();
            }
        }

        /// <summary>Card content after tapping a building on the mini map: mark it as not matching the real one.</summary>
        private void DrawMismatch()
        {
            MapShapeState b = mismatchBuilding;
            string name = string.IsNullOrEmpty(b.name) ? "Unnamed building" : b.name;
            bool inside = false;
            float d = miniMap != null ? miniMap.DistanceFromMe(b, out inside) : 0f;
            Text($"<b>{name}</b>" + (inside
                ? ": on the map you are <b>inside</b> it."
                : $": on the map you are <b>{F(d, "F1")} m</b> from its wall."));
            if (miniMap != null && miniMap.Flagged.Contains(AdminMiniMap.Key(b))) Hint("Already marked this session.");
            Hint("Mark it if the model doesn't match the real building here. What's wrong (optional)?");
            for (int row = 0; row < MismatchNotes.Length; row += 2)
            {
                GUILayout.BeginHorizontal();
                for (int i = row; i < Mathf.Min(row + 2, MismatchNotes.Length); i++)
                {
                    string note = MismatchNotes[i];
                    bool on = mismatchNote == note;
                    if (Button(on ? "[x] " + note : note, on)) mismatchNote = on ? "" : note;
                }
                GUILayout.EndHorizontal();
            }
            GUILayout.BeginHorizontal();
            if (Button("Cancel")) mismatchBuilding = null;
            if (Button("Mark mismatched", true)) SaveMismatch(b, name, d, inside);
            GUILayout.EndHorizontal();
        }

        private void SaveMismatch(MapShapeState b, string name, float distance, bool inside)
        {
            QRAnchorRelocalizer scanner = QRAnchorRelocalizer.Instance;
            Vector3 me = UserLocal();
            float walked = NavigationSessionManager.Instance != null ? NavigationSessionManager.Instance.DistanceSinceScan : 0f;
            string line = string.Join(",", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv), Csv(name),
                Csv(string.IsNullOrEmpty(b.osmId) ? "" : b.osmType + "/" + b.osmId),
                Csv(scanner != null && scanner.IsRelocalized ? NodeLabel(scanner.ActiveAnchorId) : ""),
                F(me.x), F(me.z), F(distance), inside ? "yes" : "no", Csv(mismatchNote), F(walked, "F0"));
            string path = Path.Combine(Folder("admin"), MismatchFileName);
            try
            {
                bool isNew = !File.Exists(path);
                File.AppendAllText(path, (isNew
                    ? "time,building,osm_id,aligned_with,your_x,your_z,distance_to_wall_m,inside_on_map,note,walked_since_scan_m\n"
                    : "") + line + "\n");
            }
            catch (Exception ex)
            {
                Status("Could not save: " + ex.Message);
                return;
            }
            if (miniMap != null) miniMap.Flagged.Add(AdminMiniMap.Key(b));
            WalkNote($"Mismatch {name}" + (string.IsNullOrEmpty(mismatchNote) ? "" : ": " + mismatchNote));
            Status($"Marked {name}. Saved to {path}", 6f);
            mismatchBuilding = null;
        }

        // ------------------------------------------------------------------ Share Map Edits (phone to phone)

        private EditShareBundle pendingShare;

        private void DrawShare()
        {
            if (pendingShare != null)
            {
                Text("Load these shared edits?");
                Text(EditSharing.Describe(pendingShare));
                Hint("They replace this phone's map, map edits and marker fixes. Yours are backed up first, so Undo last load can bring them back.");
                GUILayout.BeginHorizontal();
                if (Button("Cancel")) pendingShare = null;
                if (Button("Load", true))
                {
                    EditSharing.Load(pendingShare, out string loaded);
                    pendingShare = null;
                    Status(loaded, 10f);
                }
                GUILayout.EndHorizontal();
                return;
            }

            Text("Send this phone's map work to another phone, or load what another phone sent, so everyone starts from the same edits.");
            if (Button("Share my edits", true))
            {
                EditSharing.Share(out string shared);
                Status(shared, 12f);
            }
            if (EditSharing.PickerAvailable)
            {
                if (Button("Load shared edits…"))
                {
                    if (!EditSharing.PickFile(OnSharePicked, out string pickError)) Status(pickError, 6f);
                }
            }
            else Hint("Load shared edits needs the NativeFilePicker plugin in this build.");
            if (EditSharing.HasBackup && Button("Undo last load"))
            {
                EditSharing.UndoLastLoad(out string undone);
                Status(undone, 10f);
            }
            Hint("The file goes to Documents/" + LogExporter.ExportFolderName + "/share. Both phones need the same app version.");
        }

        private void OnSharePicked(string path)
        {
            if (string.IsNullOrEmpty(path)) return; // cancelled
            if (EditSharing.TryRead(path, out EditShareBundle bundle, out string error)) pendingShare = bundle;
            else Status(error, 8f);
        }

        // ------------------------------------------------------------------ 1. QR Sign Check

        private void DrawSignCheck()
        {
            QRAnchorRelocalizer scanner = QRAnchorRelocalizer.Instance;
            if (scanner == null || !scanner.IsRelocalized)
            {
                Text("First align the map: fit any QR sign in the frame and hold still. Then point at another sign to check it.");
                if (scanner != null && scanner.IsSignInView) Hint(scanner.ScanHint);
                return;
            }

            Text($"Map aligned with: <b>{NodeLabel(scanner.ActiveAnchorId)}</b>");
            Hint(scanner.IsSignInView ? scanner.ScanHint : "Point the camera at a QR sign and hold still.");

            if (!measurement.HasValue) return;
            Measurement m = measurement.Value;
            CampusNode node = FindSign(m.marker);
            if (node == null)
            {
                Text($"<color=#FF9F0A>'{m.marker}' is not a sign in the map.</color> Export the markers again in the Editor.");
                return;
            }

            CompareSign(node, m, out float horiz, out float height, out float yaw);
            string color = horiz < 0.5f && Mathf.Abs(yaw) < 5f ? "#34C759" : horiz < 1.5f && Mathf.Abs(yaw) < 10f ? "#FFD60A" : "#FF453A";
            string verdict = color == "#34C759" ? "Good" : color == "#FFD60A" ? "OK" : "Off";
            Text($"<b>{node.label}</b>  <color={color}><b>{verdict}</b></color>\n" +
                 $"Off by <b>{F(horiz)} m</b> sideways, <b>{F(height)} m</b> in height, <b>{F(yaw, "F1")}°</b> turn.");
            if (node.id == scanner.ActiveAnchorId)
                Hint("This is the sign the map was aligned with, so it always looks right. Check a different sign.");

            GUILayout.BeginHorizontal();
            if (Button("Realign to this sign", true))
            {
                scanner.ApplyMeasuredAlignment(m.worldPos, m.worldHeading, node);
                measurement = null;
                Status($"Map realigned to {node.label}.");
            }
            if (Button("Save to log"))
            {
                string line = string.Join(",", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv), Csv(node.label), node.id,
                    Csv(NodeLabel(scanner.ActiveAnchorId)), F(horiz), F(height), F(yaw, "F1"), verdict);
                string path = Path.Combine(Folder("admin"), "sign_checks.csv");
                bool isNew = !File.Exists(path);
                File.AppendAllText(path, (isNew ? "time,sign,sign_id,aligned_with,sideways_m,height_m,turn_deg,verdict\n" : "") + line + "\n");
                WalkNote($"Sign check {node.label}: {F(horiz)} m, {F(yaw, "F1")} deg");
                Status("Saved to " + path, 6f);
            }
            GUILayout.EndHorizontal();
        }

        /// <summary>Measured sign vs where the aligned map expects it (sideways and height in m, turn in degrees).</summary>
        private void CompareSign(CampusNode node, Measurement m, out float horiz, out float height, out float yaw)
        {
            Vector3 expected = mapRoot.TransformPoint(node.localPosition);
            Vector3 d = m.worldPos - expected;
            horiz = new Vector2(d.x, d.z).magnitude;
            height = d.y;
            float expectedHeading = mapRoot.eulerAngles.y + node.qrFacingEuler.y;
            yaw = Mathf.DeltaAngle(expectedHeading, m.worldHeading);
        }

        // ------------------------------------------------------------------ 2. X-ray View

        private struct SavedRenderer
        {
            public Renderer renderer;
            public bool enabled;
            public Material[] materials;
        }

        private readonly List<SavedRenderer> xraySaved = new List<SavedRenderer>();
        private readonly List<GameObject> xrayDots = new List<GameObject>();
        private readonly List<CampusNode> xrayDotNodes = new List<CampusNode>();
        private Material xrayBuildingMat, xrayPathMat, xrayBlockedMat, xrayGroundMat, entranceDotMaterial, signDotMaterial;
        private float xrayAlpha = 0.35f;
        private bool xrayShowDots = true;
        private bool xrayShowGround;
        private bool xrayShowLabels = true;

        // X-ray colours per part of the model (the see-through slider sets their alpha)
        private static readonly Color XRayBuildingColor = new Color(1f, 0.55f, 0.1f);
        private static readonly Color XRayPathColor = new Color(0.2f, 0.95f, 0.35f);
        private static readonly Color XRayBlockedColor = new Color(1f, 0.2f, 0.85f);
        private static readonly Color XRayGroundColor = new Color(0.3f, 0.8f, 1f);
        private const float XRayLabelMaxDistance = 60f;
        private const int XRayMaxLabels = 25;

        // Floating names: building names (MapRoot-local roof point) and the dots' names (follow their node)
        private struct XRayLabel
        {
            public string text;
            public Vector3 localPos;
            public CampusNode node;
            public Color color;
        }
        private readonly List<XRayLabel> xrayLabels = new List<XRayLabel>();

        private Material XRayMat(Shader shader, Color c)
        {
            return new Material(shader) { color = new Color(c.r, c.g, c.b, xrayAlpha) };
        }

        private void SetXRayAlpha(float a)
        {
            xrayAlpha = a;
            if (xrayBuildingMat != null) xrayBuildingMat.color = new Color(XRayBuildingColor.r, XRayBuildingColor.g, XRayBuildingColor.b, a);
            if (xrayPathMat != null) xrayPathMat.color = new Color(XRayPathColor.r, XRayPathColor.g, XRayPathColor.b, a);
            if (xrayBlockedMat != null) xrayBlockedMat.color = new Color(XRayBlockedColor.r, XRayBlockedColor.g, XRayBlockedColor.b, a);
            if (xrayGroundMat != null) xrayGroundMat.color = new Color(XRayGroundColor.r, XRayGroundColor.g, XRayGroundColor.b, a * 0.5f);
        }

        private void ApplyXRay()
        {
            RestoreXRay();
            if (!FindRefs()) return;
            Transform model = mapRoot.Find("CampusModel");
            if (model == null) { Status("No MapRoot/CampusModel in the scene."); return; }

            Shader shader = Shader.Find("Sprites/Default");
            if (shader == null) { Status("X-ray shader (Sprites/Default) is not in the build."); return; }
            if (xrayBuildingMat == null)
            {
                xrayBuildingMat = XRayMat(shader, XRayBuildingColor);
                xrayPathMat = XRayMat(shader, XRayPathColor);
                xrayBlockedMat = XRayMat(shader, XRayBlockedColor);
                xrayGroundMat = XRayMat(shader, XRayGroundColor);
            }
            SetXRayAlpha(xrayAlpha);

            // Parts of the imported model (see OsmCampusImporter): Imported/Buildings, Paths (walkways and paved
            // areas), Blocked (invisible blocks), BlockedMarks (flat red marks), CenterLanes, Ground
            Transform imported = model.Find("Imported");
            Transform buildings = imported != null ? imported.Find("Buildings") : null;
            Transform paths = imported != null ? imported.Find("Paths") : null;
            Transform blocked = imported != null ? imported.Find("Blocked") : null;
            Transform marks = imported != null ? imported.Find("BlockedMarks") : null;
            Transform lanes = imported != null ? imported.Find("CenterLanes") : null;
            Transform ground = imported != null ? imported.Find("Ground") : null;

            foreach (Renderer r in model.GetComponentsInChildren<Renderer>(true))
            {
                xraySaved.Add(new SavedRenderer { renderer = r, enabled = r.enabled, materials = r.sharedMaterials });
                Transform t = r.transform;
                Material mat;
                bool show = true;
                if (buildings != null && t.IsChildOf(buildings)) mat = xrayBuildingMat;
                else if (blocked != null && t.IsChildOf(blocked)) mat = xrayBlockedMat;
                else if (paths != null && t.IsChildOf(paths)) mat = xrayPathMat;
                else if ((marks != null && t.IsChildOf(marks)) || (lanes != null && t.IsChildOf(lanes))) { mat = xrayPathMat; show = false; }
                else if (ground != null && t.IsChildOf(ground)) { mat = xrayGroundMat; show = xrayShowGround; }
                else mat = xrayPathMat;

                Material[] mats = new Material[r.sharedMaterials.Length];
                for (int i = 0; i < mats.Length; i++) mats[i] = mat;
                r.sharedMaterials = mats;
                r.enabled = show;
            }
            if (buildings != null) MakeBuildingLabels(buildings);
            if (xrayShowDots) MakeDots(shader);
        }

        /// <summary>One name per building, above the roof of its largest block (unnamed buildings get none).</summary>
        private void MakeBuildingLabels(Transform buildings)
        {
            Dictionary<string, Renderer> largest = new Dictionary<string, Renderer>();
            foreach (CampusBuilding b in buildings.GetComponentsInChildren<CampusBuilding>(true))
            {
                if (string.IsNullOrEmpty(b.displayName)) continue;
                Renderer r = b.GetComponent<Renderer>();
                if (r == null) continue;
                float size = r.bounds.size.x * r.bounds.size.z;
                if (!largest.TryGetValue(b.displayName, out Renderer best) || size > best.bounds.size.x * best.bounds.size.z)
                    largest[b.displayName] = r;
            }
            foreach (KeyValuePair<string, Renderer> kv in largest)
            {
                Bounds bb = kv.Value.bounds;
                Vector3 roof = new Vector3(bb.center.x, bb.max.y + 0.5f, bb.center.z);
                xrayLabels.Add(new XRayLabel { text = kv.Key, localPos = mapRoot.InverseTransformPoint(roof), color = XRayBuildingColor });
            }
        }

        private void MakeDots(Shader shader)
        {
            CampusMapData map = Map;
            if (map?.nodes == null) return;
            if (entranceDotMaterial == null) entranceDotMaterial = new Material(shader) { color = new Color(0.2f, 0.9f, 0.3f, 0.9f) };
            if (signDotMaterial == null) signDotMaterial = new Material(shader) { color = new Color(0.2f, 0.5f, 1f, 0.9f) };
            foreach (CampusNode n in map.nodes)
            {
                bool sign = n.nodeType == NodeType.QRAnchor;
                if (!sign && n.nodeType != NodeType.Destination) continue;
                GameObject dot = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                Destroy(dot.GetComponent<Collider>());
                dot.name = "X-ray dot " + n.id;
                dot.transform.SetParent(mapRoot, false);
                dot.transform.localPosition = DotPosition(n);
                dot.transform.localScale = Vector3.one * 0.3f;
                dot.GetComponent<Renderer>().sharedMaterial = sign ? signDotMaterial : entranceDotMaterial;
                xrayDots.Add(dot);
                xrayDotNodes.Add(n);
                xrayLabels.Add(new XRayLabel
                {
                    text = sign ? n.label : n.label + " (entrance)",
                    node = n,
                    color = sign ? new Color(0.45f, 0.7f, 1f) : new Color(0.45f, 1f, 0.5f),
                });
            }
        }

        private static Vector3 DotPosition(CampusNode n)
        {
            return n.nodeType == NodeType.QRAnchor ? n.localPosition : n.localPosition + Vector3.up * 0.3f;
        }

        /// <summary>Keeps every dot on its node, so dots follow Fix Marker changes (Adjust, Save, Cancel) at once.</summary>
        private void UpdateXRayDots()
        {
            for (int i = 0; i < xrayDots.Count && i < xrayDotNodes.Count; i++)
                if (xrayDots[i] != null && xrayDotNodes[i] != null)
                    xrayDots[i].transform.localPosition = DotPosition(xrayDotNodes[i]);
        }

        /// <summary>Names over the camera view: nearest first, at most XRayMaxLabels, within XRayLabelMaxDistance.</summary>
        private void DrawXRayLabels(float s)
        {
            if (!xrayOn || !xrayShowLabels || xrayLabels.Count == 0 || mapRoot == null) return;
            Camera c = Camera.main;
            if (c == null || xrayLabelStyle == null) return;

            List<KeyValuePair<float, int>> visible = new List<KeyValuePair<float, int>>();
            for (int i = 0; i < xrayLabels.Count; i++)
            {
                XRayLabel l = xrayLabels[i];
                Vector3 local = l.node != null ? DotPosition(l.node) + Vector3.up * 0.35f : l.localPos;
                Vector3 world = mapRoot.TransformPoint(local);
                float dist = Vector3.Distance(c.transform.position, world);
                if (dist > XRayLabelMaxDistance) continue;
                Vector3 p = c.WorldToScreenPoint(world);
                if (p.z < 0.3f || p.x < 0f || p.x > Screen.width || p.y < 0f || p.y > Screen.height) continue;
                visible.Add(new KeyValuePair<float, int>(dist, i));
            }
            visible.Sort((a, b) => a.Key.CompareTo(b.Key));

            int shown = 0;
            foreach (KeyValuePair<float, int> v in visible)
            {
                if (shown++ >= XRayMaxLabels) break;
                XRayLabel l = xrayLabels[v.Value];
                Vector3 local = l.node != null ? DotPosition(l.node) + Vector3.up * 0.35f : l.localPos;
                Vector3 p = c.WorldToScreenPoint(mapRoot.TransformPoint(local));
                string text = $"<color=#{ColorUtility.ToHtmlStringRGB(l.color)}>{l.text}</color>  <color=#AAAAAA>{v.Key:0} m</color>";
                GUIContent content = new GUIContent(text);
                Vector2 size = xrayLabelStyle.CalcSize(content);
                Rect r = new Rect(p.x / s - size.x * 0.5f, (Screen.height - p.y) / s - size.y, size.x, size.y);
                GUI.Label(r, content, xrayLabelStyle);
            }
        }

        private void RestoreXRay()
        {
            foreach (SavedRenderer s in xraySaved)
            {
                if (s.renderer == null) continue;
                s.renderer.sharedMaterials = s.materials;
                s.renderer.enabled = s.enabled;
            }
            xraySaved.Clear();
            foreach (GameObject d in xrayDots) if (d != null) Destroy(d);
            xrayDots.Clear();
            xrayDotNodes.Clear();
            xrayLabels.Clear();
        }

        private bool xrayOn;

        private void SetXRay(bool on)
        {
            if (on) ApplyXRay(); else RestoreXRay();
            xrayOn = on;
        }

        private void XRayAlphaSlider()
        {
            GUILayout.BeginHorizontal();
            Label($"See-through: {Mathf.RoundToInt(xrayAlpha * 100)}%", 0.45f);
            float a = GUILayout.HorizontalSlider(xrayAlpha, 0.1f, 0.8f, sliderStyle, sliderThumbStyle, GUILayout.Height(60f));
            GUILayout.EndHorizontal();
            if (!Mathf.Approximately(a, xrayAlpha)) SetXRayAlpha(a);
        }

        /// <summary>X-ray toggle (and its see-through slider while on), for tools that fix the map on site.</summary>
        private void XRayControls()
        {
            if (Button(xrayOn ? "X-ray: On (tap to hide)" : "X-ray: Off (tap to show the 3D model)"))
            {
                SetXRay(!xrayOn);
                GUIUtility.ExitGUI(); // the card's layout changes (slider shown/hidden): start a fresh GUI pass
            }
            if (xrayOn)
            {
                XRayAlphaSlider();
                XRayLabelsToggle();
            }
        }

        private void XRayLabelsToggle()
        {
            if (Button(xrayShowLabels ? "Hide names" : "Show names")) xrayShowLabels = !xrayShowLabels;
        }

        private void DrawXRay()
        {
            Text("The 3D model is shown see-through over the camera. Check that it lines up with the real campus. " +
                 "<color=#FF8C1A>Orange</color> = buildings, <color=#33F259>green</color> = walkways and paved areas, " +
                 "<color=#FF33D9>pink</color> = blocked areas, green dots = entrances, blue dots = QR signs.");
            if (!alignScan && (QRAnchorRelocalizer.Instance == null || !QRAnchorRelocalizer.Instance.IsRelocalized))
                Hint("The map is not aligned yet: scan a QR sign first, or the model is in the wrong place.");
            AlignScanControls();

            XRayAlphaSlider();

            if (Button(xrayShowDots ? "Hide entrance and sign dots" : "Show entrance and sign dots"))
            {
                xrayShowDots = !xrayShowDots;
                SetXRay(true);
            }
            XRayLabelsToggle();
            if (Button(xrayShowGround ? "Hide ground" : "Show ground"))
            {
                xrayShowGround = !xrayShowGround;
                SetXRay(true);
            }
        }

        // ------------------------------------------------------------------ 3. Walk Test Log

        private StreamWriter walkWriter;
        private string walkPath;
        private int walkRows;
        private float walkStart;
        private float nextWalkSample;
        private Action<string> relocalizedHandler;
        private Action<CampusNode> navStartedHandler;
        private Action arrivedHandler;
        private Action<string> navFailedHandler;
        private Action navEndedHandler;
        private Action<CampusNode> navInterruptedHandler;
        private Action sessionResetHandler;

        // Walk summary (shown when the log stops, and added to walk_summaries.csv)
        private const string SummaryFileName = "walk_summaries.csv";
        private float walkDistance;
        private Vector3 lastWalkPos;
        private bool hasLastWalkPos;
        private int routeSamples, within3Samples, walkScans, walkTrackingLosses, walkNotes;
        private float offRouteSum, offRouteMax;
        private string walkResult;
        private string walkDestination;
        private string lastWalkSummary;

        private static readonly string[] QuickNotes = { "Good", "Arrow wrong", "Bend", "Lost tracking", "Wrong place", "Flicker" };

        private void StartWalkLog()
        {
            if (walkWriter != null) return;
            FindRefs();
            walkPath = Path.Combine(Folder("walktests"), $"walk_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
            try
            {
                walkWriter = new StreamWriter(walkPath, false, new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                walkWriter = null;
                Status("Could not start the log: " + ex.Message);
                return;
            }
            walkWriter.WriteLine("time_s,clock,row,note,x,z,y,relocalized,aligned_with,navigating,destination,remaining_m,off_route_m,arrow_height_m,ar_floor");
            walkRows = 0;
            walkStart = Time.time;
            nextWalkSample = 0f;
            ResetWalkSummary();

            if (QRAnchorRelocalizer.Instance != null)
            {
                relocalizedHandler = id =>
                {
                    walkScans++;
                    hasLastWalkPos = false; // the map moves on a scan: don't count that jump as walking
                    WalkRow("EVENT", "Map aligned with " + NodeLabel(id));
                };
                sessionResetHandler = () =>
                {
                    walkTrackingLosses++;
                    hasLastWalkPos = false;
                    WalkRow("EVENT", "AR tracking reset (tracking lost or app resumed)");
                };
                QRAnchorRelocalizer.Instance.OnRelocalizedToAnchor += relocalizedHandler;
                QRAnchorRelocalizer.Instance.OnSessionReset += sessionResetHandler;
            }
            NavigationSessionManager nav = NavigationSessionManager.Instance;
            if (nav != null)
            {
                if (nav.IsNavigating && nav.CurrentDestination != null) walkDestination = nav.CurrentDestination.label;
                navStartedHandler = n =>
                {
                    walkResult = null;
                    walkDestination = n != null ? n.label : "?";
                    WalkRow("EVENT", "Navigation started to " + walkDestination);
                };
                arrivedHandler = () =>
                {
                    NavigationSessionManager n = NavigationSessionManager.Instance;
                    walkResult = n != null && n.LastArrivalWasTapped
                        ? $"Arrived (tapped {n.LastArrivalDistance.ToString("F1", Inv)} m from entrance)" // no comma: it's a CSV field
                        : "Arrived";
                    WalkRow("EVENT", walkResult);
                };
                navFailedHandler = msg => { walkResult = "Navigation failed"; WalkRow("EVENT", "Navigation failed: " + msg); };
                // Ended also fires after Arrived and before Interrupted, so it only fills an empty result.
                navEndedHandler = () => { if (string.IsNullOrEmpty(walkResult)) walkResult = "Navigation cancelled"; };
                navInterruptedHandler = n => walkResult = "Navigation interrupted (tracking reset)";
                nav.OnNavigationStarted += navStartedHandler;
                nav.OnDestinationReached += arrivedHandler;
                nav.OnNavigationFailed += navFailedHandler;
                nav.OnNavigationEnded += navEndedHandler;
                nav.OnNavigationInterrupted += navInterruptedHandler;
            }
            WalkRow("EVENT", "Log started");
        }

        private void StopWalkLog()
        {
            if (walkWriter == null) return;
            WriteWalkSummary();
            WalkRow("EVENT", "Log stopped");
            QRAnchorRelocalizer scanner = QRAnchorRelocalizer.Instance;
            if (scanner != null)
            {
                if (relocalizedHandler != null) scanner.OnRelocalizedToAnchor -= relocalizedHandler;
                if (sessionResetHandler != null) scanner.OnSessionReset -= sessionResetHandler;
            }
            NavigationSessionManager nav = NavigationSessionManager.Instance;
            if (nav != null)
            {
                if (navStartedHandler != null) nav.OnNavigationStarted -= navStartedHandler;
                if (arrivedHandler != null) nav.OnDestinationReached -= arrivedHandler;
                if (navFailedHandler != null) nav.OnNavigationFailed -= navFailedHandler;
                if (navEndedHandler != null) nav.OnNavigationEnded -= navEndedHandler;
                if (navInterruptedHandler != null) nav.OnNavigationInterrupted -= navInterruptedHandler;
            }
            relocalizedHandler = null; navStartedHandler = null; arrivedHandler = null; navFailedHandler = null;
            navEndedHandler = null; navInterruptedHandler = null; sessionResetHandler = null;
            try { walkWriter.Flush(); walkWriter.Dispose(); } catch (Exception) { /* file already closed */ }
            walkWriter = null;
            Debug.Log($"[AdminTools] Walk test log saved: {walkPath} ({walkRows} rows)");
        }

        private void ResetWalkSummary()
        {
            walkDistance = 0f; hasLastWalkPos = false;
            routeSamples = 0; within3Samples = 0; walkScans = 0; walkTrackingLosses = 0; walkNotes = 0;
            offRouteSum = 0f; offRouteMax = 0f;
            walkResult = null; walkDestination = null; lastWalkSummary = null;
        }

        /// <summary>Adds one 1-second sample to the summary: distance walked and distance from the route.</summary>
        private void AddSummarySample()
        {
            if (mapRoot != null && cam != null)
            {
                Vector3 p = UserLocal();
                p.y = 0f;
                if (hasLastWalkPos)
                {
                    float step = Vector3.Distance(p, lastWalkPos);
                    if (step < 5f) walkDistance += step; // bigger steps in 1 s are map or tracking jumps, not walking
                }
                lastWalkPos = p;
                hasLastWalkPos = true;
            }
            NavigationSessionManager nav = NavigationSessionManager.Instance;
            if (nav != null && nav.IsNavigating && !float.IsNaN(nav.DistanceToRoute))
            {
                float off = nav.DistanceToRoute;
                routeSamples++;
                offRouteSum += off;
                if (off > offRouteMax) offRouteMax = off;
                if (off <= 3f) within3Samples++;
            }
        }

        /// <summary>Builds the summary, writes it as the last EVENT of this log and adds a row to walk_summaries.csv.</summary>
        private void WriteWalkSummary()
        {
            NavigationSessionManager nav = NavigationSessionManager.Instance;
            string result = walkResult;
            if (string.IsNullOrEmpty(result))
                result = nav != null && nav.IsNavigating ? "Stopped while navigating"
                    : string.IsNullOrEmpty(walkDestination) ? "Stopped (no navigation)" : "Stopped";
            float seconds = Time.time - walkStart;
            float avg = routeSamples > 0 ? offRouteSum / routeSamples : 0f;
            float within = routeSamples > 0 ? 100f * within3Samples / routeSamples : 0f;

            string dest = string.IsNullOrEmpty(walkDestination) ? "" : $" ({walkDestination})";
            string route = routeSamples > 0
                ? $"Off route: avg {F(avg, "F1")} m, max {F(offRouteMax, "F1")} m, {F(within, "F0")}% within 3 m"
                : "Off route: no navigation samples";
            lastWalkSummary = $"Result: {result}{dest}\n" +
                              $"Time {TimeSpan.FromSeconds(seconds):mm\\:ss}  ·  walked {F(walkDistance, "F0")} m\n" +
                              route + "\n" +
                              $"Scans {walkScans}  ·  tracking resets {walkTrackingLosses}  ·  notes {walkNotes}";
            WalkRow("EVENT", "Summary: " + lastWalkSummary.Replace("\n", " | "));

            try
            {
                string path = Path.Combine(Folder("walktests"), SummaryFileName);
                bool isNew = !File.Exists(path);
                string line = string.Join(",",
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv), Csv(Path.GetFileName(walkPath)), Csv(result),
                    Csv(walkDestination ?? ""), F(seconds, "F0"), F(walkDistance, "F1"), routeSamples.ToString(Inv),
                    routeSamples > 0 ? F(avg) : "", routeSamples > 0 ? F(offRouteMax) : "",
                    routeSamples > 0 ? F(within, "F1") : "",
                    walkScans.ToString(Inv), walkTrackingLosses.ToString(Inv), walkNotes.ToString(Inv));
                File.AppendAllText(path, (isNew
                    ? "time,log_file,result,destination,duration_s,walked_m,route_samples,avg_off_route_m,max_off_route_m,within_3m_pct,scans,tracking_resets,notes\n"
                    : "") + line + "\n");
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[AdminTools] Walk summary write failed: " + ex.Message);
            }
        }

        private void UpdateWalkLog()
        {
            if (Time.time < nextWalkSample) return;
            nextWalkSample = Time.time + 1f;
            WalkRow("SAMPLE", "");
            AddSummarySample();
            if (walkRows % 10 == 0) walkWriter?.Flush();
        }

        private void WalkNote(string note)
        {
            if (walkWriter == null) return;
            walkNotes++;
            WalkRow("NOTE", note);
        }

        private void WalkRow(string row, string note)
        {
            if (walkWriter == null) return;
            FindRefs();
            Vector3 p = mapRoot != null && cam != null ? UserLocal() : Vector3.zero;
            QRAnchorRelocalizer scanner = QRAnchorRelocalizer.Instance;
            NavigationSessionManager nav = NavigationSessionManager.Instance;
            ArrowHeightProvider height = ArrowHeightProvider.Instance;
            bool navigating = nav != null && nav.IsNavigating;
            string line = string.Join(",",
                F(Time.time - walkStart, "F1"), DateTime.Now.ToString("HH:mm:ss", Inv), row, Csv(note),
                F(p.x), F(p.z), F(p.y),
                scanner != null && scanner.IsRelocalized ? "1" : "0",
                Csv(scanner != null ? scanner.ActiveAnchorId : ""),
                navigating ? "1" : "0",
                Csv(navigating && nav.CurrentDestination != null ? nav.CurrentDestination.label : ""),
                navigating ? F(nav.RemainingDistance, "F1") : "",
                navigating && !float.IsNaN(nav.DistanceToRoute) ? F(nav.DistanceToRoute) : "",
                F(ArrowHeightProvider.RouteHeight),
                height != null && height.HasArFloor ? "1" : "0");
            try
            {
                walkWriter.WriteLine(line);
                walkRows++;
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[AdminTools] Walk log write failed: " + ex.Message);
            }
        }

        private static string Csv(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.IndexOfAny(new[] { ',', '"', '\n' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        }

        private void DrawWalkLog()
        {
            if (walkWriter == null)
            {
                if (lastWalkSummary != null)
                {
                    Label("Last walk:", 1f);
                    Text(lastWalkSummary);
                }
                else
                {
                    Text("Records where you walk, the route and the distance left every second, plus your notes. " +
                         "Keeps recording when you close this tool (REC in the corner).");
                }
                if (Button("Start log", true)) StartWalkLog();
                if (Button("Copy logs to Documents"))
                {
                    LogExporter.CopyToDocuments(out string message);
                    Status(message, 8f);
                }
                return;
            }

            Text($"<color=#FF453A>●</color> Recording  {TimeSpan.FromSeconds(Time.time - walkStart):mm\\:ss}  ·  {walkRows} rows");
            Hint(walkPath);
            Label("Tap a note where it happens:", 1f);
            for (int i = 0; i < QuickNotes.Length; i += 3)
            {
                GUILayout.BeginHorizontal();
                for (int j = i; j < Mathf.Min(i + 3, QuickNotes.Length); j++)
                    if (Button(QuickNotes[j])) { WalkNote(QuickNotes[j]); Status("Note added: " + QuickNotes[j], 2f); }
                GUILayout.EndHorizontal();
            }
            if (Button("Stop and save log", true))
            {
                string path = walkPath;
                StopWalkLog();
                Status("Saved: " + path, 8f);
            }
        }

        // ------------------------------------------------------------------ 4. Fix Marker on Site

        private CampusNode fixNode;
        private int fixPage;
        private const int FixPerPage = 5;

        [Serializable]
        private class MarkerFix
        {
            public string nodeId;
            public string label;
            public string kind;            // "Entrance" or "QRSign"
            public Vector3 localPosition;  // MapRoot-local metres
            public float heading;          // QR sign: outward normal yaw in MapRoot space (degrees)
            public string time;
        }

        [Serializable]
        private class MarkerFixFile
        {
            public int version = 1;
            public List<MarkerFix> fixes = new List<MarkerFix>();
        }

        private void DrawFixMarker()
        {
            QRAnchorRelocalizer scanner = QRAnchorRelocalizer.Instance;
            XRayControls();
            if (scanner == null || !scanner.IsRelocalized)
            {
                Text("First align the map: fit a QR sign in the frame and hold still.");
                if (scanner != null && scanner.IsSignInView) Hint(scanner.ScanHint);
                return;
            }
            CampusMapData map = Map;
            if (map?.nodes == null) { Text("No map loaded."); return; }

            if (fixNode == null)
            {
                List<CampusNode> items = map.nodes.FindAll(n => n.nodeType == NodeType.Destination || n.nodeType == NodeType.QRAnchor);
                Text("Pick the entrance or sign to fix:");
                int pages = Mathf.Max(1, (items.Count + FixPerPage - 1) / FixPerPage);
                fixPage = Mathf.Clamp(fixPage, 0, pages - 1);
                for (int i = fixPage * FixPerPage; i < Mathf.Min(items.Count, (fixPage + 1) * FixPerPage); i++)
                {
                    CampusNode n = items[i];
                    string kind = n.nodeType == NodeType.QRAnchor ? "Sign" : "Entrance";
                    if (Button($"{kind}: {n.label}"))
                    {
                        fixNode = n;
                        measurement = null;
                    }
                }
                if (pages > 1)
                {
                    GUILayout.BeginHorizontal();
                    if (Button("< Prev") && fixPage > 0) fixPage--;
                    Label($"{fixPage + 1} / {pages}", 0.3f, TextAnchor.MiddleCenter);
                    if (Button("Next >") && fixPage < pages - 1) fixPage++;
                    GUILayout.EndHorizontal();
                }
                return;
            }

            if (fixNode.nodeType == NodeType.Destination) DrawFixEntrance();
            else DrawFixSign(scanner);

            if (Button("Pick another")) { UndoUnsavedTurn(); fixNode = null; measurement = null; QRAnchorRelocalizer.MeasureOnly = false; }
        }

        private void DrawFixEntrance()
        {
            Vector3 user = UserLocal();
            float dist = new Vector2(user.x - fixNode.localPosition.x, user.z - fixNode.localPosition.z).magnitude;
            Text($"<b>Entrance: {fixNode.label}</b>\nStand right in front of the real door (about half a metre out), then tap Set here.\n" +
                 $"You are {F(dist, "F1")} m from where the map has it now.");
            if (Button("Set here", true))
            {
                Vector3 old = fixNode.localPosition;
                fixNode.localPosition = new Vector3(user.x, 0f, user.z);
                SaveFix(fixNode, "Entrance", old);
            }
        }

        private void DrawFixSign(QRAnchorRelocalizer scanner)
        {
            if (scanner.ActiveAnchorId == fixNode.id)
            {
                DrawTurnSign();
                return;
            }
            Text($"<b>Sign: {fixNode.label}</b> ({fixNode.qrPayload})\nPoint the camera at this sign and hold still.");
            Hint($"Aligned with: {NodeLabel(scanner.ActiveAnchorId)}. " + (scanner.IsSignInView ? scanner.ScanHint : ""));

            if (!measurement.HasValue || measurement.Value.marker != fixNode.qrPayload) return;
            Measurement m = measurement.Value;
            CompareSign(fixNode, m, out float horiz, out float height, out float yaw);
            Text($"Measured: the map has it <b>{F(horiz)} m</b> sideways, <b>{F(height)} m</b> in height and <b>{F(yaw, "F1")}°</b> off.");
            if (Button("Save measured position", true))
            {
                Vector3 old = fixNode.localPosition;
                fixNode.localPosition = mapRoot.InverseTransformPoint(m.worldPos);
                fixNode.qrFacingEuler = new Vector3(0f, Mathf.DeltaAngle(mapRoot.eulerAngles.y, m.worldHeading), 0f);
                fixNode.anchorVersion = CampusMapData.CURRENT_ANCHOR_VERSION;
                measurement = null;
                SaveFix(fixNode, "QRSign", old);
            }
        }

        // Adjust sign: the sign the map is aligned with is turned / shifted in small steps; the map moves with it
        private CampusNode turnNode;
        private bool adjustChanged;
        private float turnTotal;
        private Vector3 shiftTotal;             // map shift in world metres (x/z sideways, y height), for the display
        private float shiftStep = 0.05f;
        // Snapshot when adjusting started (or after the last Save), for Cancel
        private Vector3 snapNodePos, snapNodeFacing, snapRootPos;
        private Quaternion snapRootRot;

        /// <summary>
        /// The map is aligned with this sign: turn and shift the map in small steps until the X-ray model and the
        /// arrows line up with the real place. Each step changes the sign's saved position / facing the opposite
        /// way (the real sign doesn't move, so the map moving means the sign's place in the model changes).
        /// Save keeps it (phone + marker_fixes.json); Cancel puts everything back.
        /// </summary>
        private void DrawTurnSign()
        {
            if (turnNode != fixNode) BeginAdjust(fixNode);
            Text($"<b>Adjust sign: {fixNode.label}</b> ({fixNode.qrPayload})\n" +
                 "The map is aligned with this sign. Turn X-ray on (and/or start a navigation) and move the map until the " +
                 "model and arrows line up with the real buildings and walkway, then Save.");
            Text($"Turned <b>{(turnTotal >= 0f ? "+" : "")}{F(turnTotal, "F0")}°</b> · shifted <b>{F(new Vector2(shiftTotal.x, shiftTotal.z).magnitude * 100f, "F0")} cm</b>" +
                 $" · height <b>{(shiftTotal.y >= 0f ? "+" : "")}{F(shiftTotal.y * 100f, "F0")} cm</b>");

            Label("Turn the map:", 1f);
            GUILayout.BeginHorizontal();
            if (Button("Left 5°")) TurnSign(-5f);
            if (Button("Left 1°")) TurnSign(-1f);
            if (Button("Right 1°")) TurnSign(1f);
            if (Button("Right 5°")) TurnSign(5f);
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            Label("Move the map:", 0.55f);
            if (Button(shiftStep < 0.1f ? "Step: 5 cm" : "Step: 20 cm")) shiftStep = shiftStep < 0.1f ? 0.2f : 0.05f;
            GUILayout.EndHorizontal();
            // Directions as you see them: away = in the direction you're facing
            Vector3 fwd = cam != null ? Vector3.ProjectOnPlane(cam.forward, Vector3.up) : Vector3.forward;
            if (fwd.sqrMagnitude < 0.0001f) fwd = Vector3.forward;
            fwd.Normalize();
            Vector3 right = Vector3.Cross(Vector3.up, fwd);
            GUILayout.BeginHorizontal();
            if (Button("◄ Left")) ShiftMap(-right * shiftStep);
            if (Button("▲ Away")) ShiftMap(fwd * shiftStep);
            if (Button("▼ Closer")) ShiftMap(-fwd * shiftStep);
            if (Button("Right ►")) ShiftMap(right * shiftStep);
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (Button("Up")) ShiftMap(Vector3.up * shiftStep);
            if (Button("Down")) ShiftMap(Vector3.down * shiftStep);
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            using (new GUIDisabled(!adjustChanged))
            {
                if (Button("Cancel")) { RestoreAdjustSnapshot(); Status("Changes undone."); }
                if (Button("Save", true))
                {
                    SaveFix(fixNode, "QRSign", snapNodePos);
                    Status($"{fixNode.label} saved (turned {F(turnTotal, "F0")}°, shifted " +
                           $"{F(new Vector2(shiftTotal.x, shiftTotal.z).magnitude * 100f, "F0")} cm, height {F(shiftTotal.y * 100f, "F0")} cm).", 8f);
                    BeginAdjust(fixNode); // the saved state is the new starting point
                }
            }
            GUILayout.EndHorizontal();
        }

        private void BeginAdjust(CampusNode node)
        {
            turnNode = node;
            adjustChanged = false;
            turnTotal = 0f;
            shiftTotal = Vector3.zero;
            if (node == null || mapRoot == null) return;
            snapNodePos = node.localPosition;
            snapNodeFacing = node.qrFacingEuler;
            snapRootPos = mapRoot.position;
            snapRootRot = mapRoot.rotation;
        }

        private void RestoreAdjustSnapshot()
        {
            if (turnNode == null || mapRoot == null) return;
            turnNode.localPosition = snapNodePos;
            turnNode.qrFacingEuler = snapNodeFacing;
            mapRoot.SetPositionAndRotation(snapRootPos, snapRootRot);
            adjustChanged = false;
            turnTotal = 0f;
            shiftTotal = Vector3.zero;
        }

        /// <summary>Leaving Adjust sign without Save puts the map and the sign back.</summary>
        private void UndoUnsavedTurn()
        {
            if (adjustChanged) RestoreAdjustSnapshot();
            turnNode = null;
            adjustChanged = false;
            turnTotal = 0f;
            shiftTotal = Vector3.zero;
        }

        private void TurnSign(float degrees)
        {
            if (fixNode == null || mapRoot == null || Mathf.Approximately(degrees, 0f)) return;
            // Turn the map around the (real) sign. Map +d (clockwise from above) = the sign's facing in the model -d.
            Vector3 signWorld = mapRoot.TransformPoint(fixNode.localPosition);
            mapRoot.RotateAround(signWorld, Vector3.up, degrees);
            fixNode.qrFacingEuler = new Vector3(0f, Mathf.DeltaAngle(0f, fixNode.qrFacingEuler.y - degrees), 0f);
            turnTotal += degrees;
            adjustChanged = true;
        }

        /// <summary>
        /// Moves the map by worldDelta; the sign's place in the model moves the opposite way, so the model sign stays
        /// on the real sign (exactly what a new scan with the changed position would do).
        /// </summary>
        private void ShiftMap(Vector3 worldDelta)
        {
            if (fixNode == null || mapRoot == null) return;
            Vector3 localDelta = mapRoot.InverseTransformVector(worldDelta);
            mapRoot.position += worldDelta;
            fixNode.localPosition -= localDelta;
            shiftTotal += worldDelta;
            adjustChanged = true;
        }

        private readonly struct GUIDisabled : IDisposable
        {
            private readonly bool was;
            public GUIDisabled(bool disabled) { was = GUI.enabled; GUI.enabled = !disabled && was; }
            public void Dispose() { GUI.enabled = was; }
        }

        /// <summary>Saves the changed node in the phone's map and in marker_fixes.json (for Import Marker Fixes in the Editor).</summary>
        private void SaveFix(CampusNode node, string kind, Vector3 oldPosition)
        {
            bool savedMap = MapDataManager.Instance != null && MapDataManager.Instance.SaveMapSilently(Map);
            if (!WriteMarkerFix(node, kind, out string error))
            {
                Status(error, 8f);
                return;
            }

            float moved = Vector3.Distance(oldPosition, node.localPosition);
            WalkNote($"Fixed {node.label}: moved {F(moved)} m");
            Status($"{node.label} moved {F(moved)} m. " + (savedMap ? "Saved on this phone" : "Phone map NOT saved") +
                   $" and in {FixesFileName}. Import it in the Editor (Markers > Import Marker Fixes).", 10f);
            Debug.Log($"[AdminTools] Fixed {node.id} ({kind}) -> {node.localPosition}, heading {node.qrFacingEuler.y:F1}. File: {Path.Combine(Application.persistentDataPath, FixesFileName)}");
        }

        /// <summary>
        /// Adds (or replaces) one marker in marker_fixes.json, the file the Editor's Import Marker Fixes from Phone
        /// reads. Used by Fix Marker on Site and the Map Editor. kind: "Entrance" or "QRSign".
        /// </summary>
        internal static bool WriteMarkerFix(CampusNode node, string kind, out string error)
        {
            error = null;
            string path = Path.Combine(Application.persistentDataPath, FixesFileName);
            try
            {
                MarkerFixFile file = File.Exists(path) ? JsonUtility.FromJson<MarkerFixFile>(File.ReadAllText(path)) : null;
                if (file == null) file = new MarkerFixFile();
                if (file.fixes == null) file.fixes = new List<MarkerFix>();
                file.fixes.RemoveAll(f => f.nodeId == node.id);
                file.fixes.Add(new MarkerFix
                {
                    nodeId = node.id,
                    label = node.label,
                    kind = kind,
                    localPosition = node.localPosition,
                    heading = node.qrFacingEuler.y,
                    time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv),
                });
                File.WriteAllText(path, JsonUtility.ToJson(file, true));
                return true;
            }
            catch (Exception ex)
            {
                error = "Could not write " + FixesFileName + ": " + ex.Message;
                return false;
            }
        }

        // ------------------------------------------------------------------ 5. Arrow Height

        private void DrawArrowHeight()
        {
            ArrowHeightProvider h = ArrowHeightProvider.Instance;
            string floor = h == null ? "not running"
                : !h.PlaneDetectionAvailable ? "<color=#FF9F0A>plane detection is off</color>: using the camera height"
                : h.HasArFloor ? $"<color=#34C759>found</color> ({F(h.LastFloorY - (h.CameraFloorEstimate))} m from the camera estimate)"
                : "not found near the expected floor: using the camera height";
            Text($"Real floor (ARCore): {floor}\nExtra height: <b>{F(ArrowHeightProvider.UserOffset)} m</b>  ·  " +
                 $"arrows at {F(ArrowHeightProvider.RouteHeight)} m (model ground = 0)");
            Hint("Start a navigation to see the arrows while you adjust. The extra height is saved on this phone.");

            float v = GUILayout.HorizontalSlider(ArrowHeightProvider.UserOffset, -ArrowHeightProvider.MaxUserOffset,
                ArrowHeightProvider.MaxUserOffset, sliderStyle, sliderThumbStyle, GUILayout.Height(60f));
            if (!Mathf.Approximately(v, ArrowHeightProvider.UserOffset)) ArrowHeightProvider.UserOffset = Mathf.Round(v * 100f) / 100f;

            GUILayout.BeginHorizontal();
            if (Button("− 5 cm")) ArrowHeightProvider.UserOffset -= 0.05f;
            if (Button("Reset")) ArrowHeightProvider.UserOffset = 0f;
            if (Button("+ 5 cm")) ArrowHeightProvider.UserOffset += 0.05f;
            GUILayout.EndHorizontal();
        }

        // ------------------------------------------------------------------ IMGUI card

        private Rect cardRectPx;    // card in screen pixels (top-left origin), for the input blocker
        private Rect chipRectPx;

        private float Scale => Mathf.Max(1f, Screen.width / 1080f);

        private static string Title(Tool t)
        {
            switch (t)
            {
                case Tool.SignCheck: return "QR Sign Check";
                case Tool.XRay: return "X-ray View";
                case Tool.WalkLog: return "Walk Test Log";
                case Tool.FixMarker: return "Fix Marker on Site";
                case Tool.ArrowHeight: return "Arrow Height";
                case Tool.MapEdit: return "Map Editor";
                case Tool.Align: return "Scan QR to Align";
                case Tool.Share: return "Share Map Edits";
                default: return "";
            }
        }

        private void OnGUI()
        {
            cardRectPx = Rect.zero;
            chipRectPx = Rect.zero;
            if (ActiveTool == Tool.None && walkWriter == null) return;
            EnsureStyles();

            float s = Scale;
            Matrix4x4 old = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(s, s, 1f));
            float sw = Screen.width / s, sh = Screen.height / s;
            Rect safe = Screen.safeArea;
            float safeTop = (Screen.height - safe.yMax) / s; // IMGUI y is from the top
            float bottomInset = safe.y / s;

            if (ActiveTool == Tool.None)
            {
                // Walk log still recording: small chip, tap to open the log
                Rect chip = new Rect(24f, safeTop + 140f, 240f, 80f);
                chipRectPx = Scale01(chip, s);
                if (GUI.Button(chip, "<color=#FF453A>●</color> REC log", buttonStyle)) Open(Tool.WalkLog, admin);
                GUI.matrix = old;
                return;
            }

            if (ActiveTool == Tool.MapEdit)
            {
                // Full-screen map: block every tap from reaching the app behind it
                GUI.matrix = old;
                cardRectPx = new Rect(0f, 0f, Screen.width, Screen.height);
                EnsureMapEditor().OnGUI();
                if (alignScan)
                {
                    // The Map Editor's Scan QR: same frame, over the camera view
                    GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(s, s, 1f));
                    DrawScanFrame(sw, safeTop, Rect.zero, s);
                    GUI.matrix = old;
                }
                return;
            }

            float w = Mathf.Min(sw - 32f, 1000f);
            float maxH = sh * 0.55f;
            Rect area = new Rect((sw - w) * 0.5f, sh - bottomInset - 16f - lastCardHeight, w, lastCardHeight);
            if (lastCardHeight <= 0f) area = new Rect((sw - w) * 0.5f, sh - bottomInset - 16f - maxH, w, maxH);
            cardRectPx = Scale01(area, s);
            DrawXRayLabels(s);
            if (ActiveTool == Tool.SignCheck || ActiveTool == Tool.FixMarker || alignScan) DrawScanFrame(sw, safeTop, area, s);
            DrawMiniMapControls(sw, safeTop, s);
            GUI.Box(area, GUIContent.none, cardStyle);

            GUILayout.BeginArea(new Rect(area.x + 32f, area.y + 28f, area.width - 64f, maxH));
            GUILayout.BeginVertical();

            GUILayout.BeginHorizontal();
            GUILayout.Label(Title(ActiveTool), titleStyle);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button(MiniMapOn ? "Map: on" : "Map: off", smallButtonStyle, GUILayout.Width(190f), GUILayout.Height(80f)))
            {
                MiniMapOn = !MiniMapOn;
                if (!MiniMapOn) mismatchBuilding = null;
            }
            if (GUILayout.Button("Admin", smallButtonStyle, GUILayout.Width(180f), GUILayout.Height(80f))) { BackToAdmin(); EndCard(old); return; }
            if (GUILayout.Button("Close", smallButtonStyle, GUILayout.Width(180f), GUILayout.Height(80f)))
            {
                CloseTool();
                if (admin != null) admin.ShowUserPanelAgain(); // the app's screens were hidden while the card was open
                EndCard(old);
                return;
            }
            GUILayout.EndHorizontal();
            GUILayout.Space(12f);

            if (!FindRefs()) Text("Waiting for the AR camera and MapRoot…");
            else if (mismatchBuilding != null) DrawMismatch();
            else switch (ActiveTool)
            {
                case Tool.SignCheck: DrawSignCheck(); break;
                case Tool.XRay: DrawXRay(); break;
                case Tool.WalkLog: DrawWalkLog(); break;
                case Tool.FixMarker: DrawFixMarker(); break;
                case Tool.ArrowHeight: DrawArrowHeight(); break;
                case Tool.Align: DrawAlign(); break;
                case Tool.Share: DrawShare(); break;
            }

            if (!string.IsNullOrEmpty(statusLine) && Time.time < statusUntil)
            {
                GUILayout.Space(8f);
                GUILayout.Label(statusLine, hintStyle);
            }

            GUILayout.EndVertical();
            if (Event.current.type == EventType.Repaint)
            {
                Rect last = GUILayoutUtility.GetLastRect();
                lastCardHeight = Mathf.Min(maxH + 56f, last.yMax + 56f);
            }
            GUILayout.EndArea();
            GUI.matrix = old;
        }

        private float lastCardHeight;

        private static readonly Color FrameIdle = Color.white;
        private static readonly Color FrameWarn = new Color32(0xFF, 0x9F, 0x0A, 0xFF);
        private static readonly Color FrameGood = new Color32(0x34, 0xC7, 0x59, 0xFF);

        /// <summary>
        /// Scan frame for the Admin tools that measure signs (QR Sign Check, Fix Marker on Site), like the visitors'
        /// scan screen: corner brackets in the space above the card, coloured white (no sign) / orange (adjust) /
        /// green (good), and an angle meter under it. Its screen rectangle is handed to the scanner every frame, so
        /// a sign only counts when it is fully inside the frame you see.
        /// </summary>
        private void DrawScanFrame(float sw, float safeTop, Rect card, float s)
        {
            QRAnchorRelocalizer scanner = QRAnchorRelocalizer.Instance;
            if (scanner == null) return;

            // The visitors' scan frame, same size and place (fallback if it's missing: 600 of 1080 wide, centred), so it
            // doesn't jump when the card below grows or shrinks. The card is drawn on top if it ever reaches it.
            Rect frame;
            if (TryVisitorFrame(out Rect visitorPx))
            {
                // Exactly the visitors' frame (same size and place on every screen)
                frame = new Rect(visitorPx.x / s, (Screen.height - visitorPx.yMax) / s, visitorPx.width / s, visitorPx.height / s);
            }
            else
            {
                float sh = Screen.height / s;
                float size = sw * (600f / 1080f);
                float y = Mathf.Max(safeTop + 200f, (sh - size) * 0.5f); // never under the top-right Admin button
                frame = new Rect((sw - size) * 0.5f, y, size, size);
            }

            // Hand the frame to the scanner (screen pixels, bottom-left origin)
            scanner.SetScanFrameScreenRect(new Rect(frame.x * s, Screen.height - frame.yMax * s, frame.width * s, frame.height * s));

            Color c = !scanner.IsSignInView ? FrameIdle : scanner.IsScanQualityOk ? FrameGood : FrameWarn;
            Color oldColor = GUI.color;
            GUI.color = c;
            const float len = 70f, thick = 10f;
            Texture2D tex = Texture2D.whiteTexture;
            // Top-left, top-right, bottom-left, bottom-right brackets
            GUI.DrawTexture(new Rect(frame.x, frame.y, len, thick), tex);
            GUI.DrawTexture(new Rect(frame.x, frame.y, thick, len), tex);
            GUI.DrawTexture(new Rect(frame.xMax - len, frame.y, len, thick), tex);
            GUI.DrawTexture(new Rect(frame.xMax - thick, frame.y, thick, len), tex);
            GUI.DrawTexture(new Rect(frame.x, frame.yMax - thick, len, thick), tex);
            GUI.DrawTexture(new Rect(frame.x, frame.yMax - len, thick, len), tex);
            GUI.DrawTexture(new Rect(frame.xMax - len, frame.yMax - thick, len, thick), tex);
            GUI.DrawTexture(new Rect(frame.xMax - thick, frame.yMax - len, thick, len), tex);

            // Angle meter: dot on the side you stand on, green zone = straight enough
            if (scanner.IsSignInView)
            {
                const float range = 45f, barW = 420f;
                float barY = frame.yMax + 40f;
                Rect bar = new Rect((sw - barW) * 0.5f, barY, barW, 10f);
                GUI.color = new Color(1f, 1f, 1f, 0.45f);
                GUI.DrawTexture(bar, tex);
                float zoneW = barW * Mathf.Max(1f, scanner.ScanMaxAngle) / range;
                GUI.color = new Color(FrameGood.r, FrameGood.g, FrameGood.b, 0.8f);
                GUI.DrawTexture(new Rect(sw * 0.5f - zoneW * 0.5f, barY - 3f, zoneW, 16f), tex);
                float x = Mathf.Clamp(scanner.ScanSideAngle / range, -1f, 1f) * barW * 0.5f;
                GUI.color = scanner.ScanAngle <= scanner.ScanMaxAngle ? FrameGood : FrameWarn;
                GUI.DrawTexture(new Rect(sw * 0.5f + x - 17f, barY - 12f, 34f, 34f), tex);
            }
            GUI.color = oldColor;
        }

        private RectTransform visitorFrame;
        private readonly Vector3[] visitorCorners = new Vector3[4];

        /// <summary>
        /// The visitors' scan frame ("Scanner Frame" on the Scan Prompt Panel) in screen pixels, bottom-left origin.
        /// It works while that panel is hidden: its layout stays, only the drawing stops.
        /// </summary>
        private bool TryVisitorFrame(out Rect screenRect)
        {
            screenRect = default;
            if (visitorFrame == null)
            {
                foreach (RectTransform rt in Resources.FindObjectsOfTypeAll<RectTransform>())
                    if (rt.name == "Scanner Frame" && rt.gameObject.scene.IsValid() && rt.parent != null && rt.parent.name == "Scan Prompt Panel")
                    {
                        visitorFrame = rt;
                        break;
                    }
                if (visitorFrame == null) return false;
            }
            Canvas canvas = visitorFrame.GetComponentInParent<Canvas>(true);
            if (canvas == null) return false;
            Camera uiCamera = canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
            visitorFrame.GetWorldCorners(visitorCorners);
            Vector2 min = new Vector2(float.MaxValue, float.MaxValue), max = new Vector2(float.MinValue, float.MinValue);
            foreach (Vector3 wc in visitorCorners)
            {
                Vector2 sp = RectTransformUtility.WorldToScreenPoint(uiCamera, wc);
                min = Vector2.Min(min, sp);
                max = Vector2.Max(max, sp);
            }
            screenRect = Rect.MinMaxRect(min.x, min.y, max.x, max.y);
            return screenRect.width > 10f && screenRect.height > 10f;
        }

        private void EndCard(Matrix4x4 old)
        {
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();
            GUILayout.EndArea();
            GUI.matrix = old;
            GUIUtility.ExitGUI();
        }

        private static Rect Scale01(Rect r, float s) => new Rect(r.x * s, r.y * s, r.width * s, r.height * s);

        private void Text(string t) => GUILayout.Label(t, textStyle);
        private void Hint(string t) => GUILayout.Label(t, hintStyle);

        private void Label(string t, float widthFraction, TextAnchor align = TextAnchor.MiddleLeft)
        {
            GUIStyle st = new GUIStyle(textStyle) { alignment = align };
            GUILayout.Label(t, st, widthFraction < 1f ? GUILayout.Width(900f * widthFraction) : GUILayout.ExpandWidth(true));
        }

        private bool Button(string label, bool primary = false)
        {
            return GUILayout.Button(label, primary ? primaryButtonStyle : buttonStyle, GUILayout.Height(96f), GUILayout.ExpandWidth(true));
        }

        // ------------------------------------------------------------------ styles

        private GUIStyle cardStyle, titleStyle, textStyle, hintStyle, buttonStyle, primaryButtonStyle, smallButtonStyle, xrayLabelStyle;
        private GUIStyle sliderStyle, sliderThumbStyle;
        private readonly List<Texture2D> textures = new List<Texture2D>();

        private void EnsureStyles()
        {
            if (cardStyle != null && textures.Count > 0 && textures[0] != null) return;
            DestroyStyles();

            Texture2D card = Rounded(new Color32(0x1C, 0x1C, 0x1E, 0xF2), 36);
            Texture2D btn = Rounded(new Color32(0x3A, 0x3A, 0x3C, 0xFF), 24);
            Texture2D btnDown = Rounded(new Color32(0x2A, 0x2A, 0x2C, 0xFF), 24);
            Texture2D prim = Rounded(new Color32(0x2E, 0x7D, 0x32, 0xFF), 24);
            Texture2D primDown = Rounded(new Color32(0x1F, 0x5E, 0x22, 0xFF), 24);
            Texture2D track = Rounded(new Color32(0x48, 0x48, 0x4A, 0xFF), 8);
            Texture2D thumb = Rounded(Color.white, 24);

            cardStyle = new GUIStyle { border = new RectOffset(36, 36, 36, 36) };
            cardStyle.normal.background = card;

            titleStyle = new GUIStyle(GUI.skin.label) { fontSize = 44, fontStyle = FontStyle.Bold, richText = true };
            titleStyle.normal.textColor = Color.white;
            textStyle = new GUIStyle(GUI.skin.label) { fontSize = 34, wordWrap = true, richText = true };
            textStyle.normal.textColor = new Color32(0xE5, 0xE5, 0xEA, 0xFF);
            hintStyle = new GUIStyle(textStyle) { fontSize = 28 };
            hintStyle.normal.textColor = new Color32(0x98, 0x98, 0x9F, 0xFF);

            buttonStyle = ButtonStyle(btn, btnDown, FontStyle.Normal);
            primaryButtonStyle = ButtonStyle(prim, primDown, FontStyle.Bold);
            smallButtonStyle = ButtonStyle(btn, btnDown, FontStyle.Normal);
            smallButtonStyle.fontSize = 30;

            sliderStyle = new GUIStyle { border = new RectOffset(8, 8, 8, 8), fixedHeight = 16f, margin = new RectOffset(8, 8, 30, 30) };
            sliderStyle.normal.background = track;
            sliderThumbStyle = new GUIStyle { border = new RectOffset(24, 24, 24, 24), fixedWidth = 56f, fixedHeight = 56f, margin = new RectOffset(0, 0, -20, 0) };
            sliderThumbStyle.normal.background = thumb;
            sliderThumbStyle.active.background = thumb;

            Texture2D labelBg = Rounded(new Color32(0x00, 0x00, 0x00, 0xB4), 12);
            xrayLabelStyle = new GUIStyle
            {
                fontSize = 26,
                fontStyle = FontStyle.Bold,
                richText = true,
                alignment = TextAnchor.MiddleCenter,
                padding = new RectOffset(14, 14, 6, 6),
                border = new RectOffset(12, 12, 12, 12),
            };
            xrayLabelStyle.normal.background = labelBg;
            xrayLabelStyle.normal.textColor = Color.white;
        }

        private GUIStyle ButtonStyle(Texture2D normal, Texture2D pressed, FontStyle fontStyle)
        {
            GUIStyle st = new GUIStyle
            {
                fontSize = 34,
                fontStyle = fontStyle,
                alignment = TextAnchor.MiddleCenter,
                richText = true,
                clipping = TextClipping.Clip,
                padding = new RectOffset(20, 20, 0, 0),
                margin = new RectOffset(8, 8, 8, 8),
                border = new RectOffset(24, 24, 24, 24),
            };
            st.normal.background = st.hover.background = st.focused.background = normal;
            st.active.background = pressed;
            st.normal.textColor = st.hover.textColor = st.focused.textColor = st.active.textColor = Color.white;
            return st;
        }

        private Texture2D Rounded(Color color, int radius)
        {
            int size = radius * 2 + 2;
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave,
            };
            Color[] px = new Color[size * size];
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float cx = x < radius ? radius - 0.5f : (x >= size - radius ? size - radius - 0.5f : x + 0.5f);
                float cy = y < radius ? radius - 0.5f : (y >= size - radius ? size - radius - 0.5f : y + 0.5f);
                float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(cx, cy));
                px[y * size + x] = new Color(color.r, color.g, color.b, color.a * Mathf.Clamp01(radius - d + 0.5f));
            }
            tex.SetPixels(px);
            tex.Apply();
            textures.Add(tex);
            return tex;
        }

        private void DestroyStyles()
        {
            foreach (Texture2D t in textures) if (t != null) Destroy(t);
            textures.Clear();
            cardStyle = null;
        }

        // ------------------------------------------------------------------ input blocker

        private Canvas blockerCanvas;
        private RectTransform cardBlocker, chipBlocker;

        /// <summary>
        /// IMGUI doesn't stop uGUI from receiving the same tap, so an invisible uGUI image is kept under the
        /// card (and the REC chip): taps there don't press app buttons behind the card.
        /// </summary>
        private void UpdateBlocker()
        {
            bool needed = cardRectPx.width > 0f || chipRectPx.width > 0f;
            if (!needed)
            {
                if (blockerCanvas != null && blockerCanvas.gameObject.activeSelf) blockerCanvas.gameObject.SetActive(false);
                return;
            }
            if (blockerCanvas == null)
            {
                GameObject go = new GameObject("Admin Tools Input Blocker", typeof(Canvas), typeof(GraphicRaycaster));
                blockerCanvas = go.GetComponent<Canvas>();
                blockerCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
                blockerCanvas.sortingOrder = 32000;
                cardBlocker = MakeBlocker(go.transform, "Card");
                chipBlocker = MakeBlocker(go.transform, "Chip");
            }
            if (!blockerCanvas.gameObject.activeSelf) blockerCanvas.gameObject.SetActive(true);
            Place(cardBlocker, cardRectPx);
            Place(chipBlocker, chipRectPx);
        }

        private static RectTransform MakeBlocker(Transform parent, string name)
        {
            GameObject go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            Image img = go.GetComponent<Image>();
            img.color = new Color(0f, 0f, 0f, 0f);
            img.raycastTarget = true;
            RectTransform rt = (RectTransform)go.transform;
            rt.anchorMin = rt.anchorMax = rt.pivot = Vector2.zero;
            return rt;
        }

        private static void Place(RectTransform rt, Rect topLeftPx)
        {
            if (rt == null) return;
            bool on = topLeftPx.width > 0f;
            if (rt.gameObject.activeSelf != on) rt.gameObject.SetActive(on);
            if (!on) return;
            // Overlay canvas without a scaler: 1 unit = 1 pixel, origin bottom-left
            rt.anchoredPosition = new Vector2(topLeftPx.x, Screen.height - topLeftPx.yMax);
            rt.sizeDelta = topLeftPx.size;
        }
    }
}
