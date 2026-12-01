using System;
using System.Collections.Generic;
using System.Collections;
using CampusNavigation.Localization;
using CampusNavigation.Navigation;
using UnityEngine;
using UnityEngine.UI;

namespace CampusNavigation.Admin
{
    /// <summary>
    /// Admin > Map Editor: a full-screen top-down map of the campus model (buildings, paths, blocked areas,
    /// entrances and QR signs, and you after a QR scan). Four tabs choose what is edited:
    ///   Blocked areas and Buildings: move, turn, reshape, add, delete (buildings also height and name);
    ///   Paths: walkways (centre line + width) and paved areas: move, turn, reshape, add, delete, width;
    ///   Markers: move entrances and QR signs, turn QR signs (no add or delete: do that in the Unity Editor).
    /// The view can be panned, zoomed and turned (two fingers; the compass puts north back up).
    /// Save &amp; apply writes map_edits.json and rebuilds the routes on this phone (MapEdits); marker moves go straight
    /// into the phone's campus map and marker_fixes.json, like Fix Marker on Site.
    /// AR mode ("AR" button): the same editing on the camera view with the X-ray model; handles are drawn where the
    /// shapes are on the real ground, and a finger drag moves a corner to the ground spot under the finger.
    /// "Freeze" holds a still picture and camera pose, so a drag doesn't wobble as the hand moves the phone.
    /// The map is a uGUI mesh in screen pixels (origin bottom-left, same as touch input) under IMGUI bars and
    /// labels; driven by AdminToolsController. Map coordinates are CampusModel-local metres (x = east, y = north).
    /// </summary>
    public class MapEditTool
    {
        private readonly Action onClose;
        private readonly Action onAdmin;
        private readonly Action<bool> setXRay;
        private readonly MonoBehaviour host;

        public MapEditTool(Action onClose, Action onAdmin, Action<bool> setXRay, MonoBehaviour host)
        {
            this.onClose = onClose;
            this.onAdmin = onAdmin;
            this.setXRay = setXRay;
            this.host = host;
        }

        // ------------------------------------------------------------------ AR mode

        private bool arMode, frozen, capturing;
        private Texture2D frozenTexture;
        private Matrix4x4 arViewMatrix, arProjMatrix;
        private Vector2 arPixels;
        private const float NearW = 0.05f;
        private static readonly Vector2 Behind = new Vector2(float.NaN, float.NaN);
        private static bool Bad(Vector2 v) => float.IsNaN(v.x) || float.IsNaN(v.y);

        /// <summary>Live camera pose (not while frozen: the frozen picture keeps the pose it was taken with).</summary>
        private bool UpdateArMatrices()
        {
            if (frozen) return true;
            Camera cam = Camera.main;
            if (cam == null) return false;
            arViewMatrix = cam.worldToCameraMatrix;
            arProjMatrix = cam.projectionMatrix;
            arPixels = new Vector2(Screen.width, Screen.height);
            return true;
        }

        private Vector4 ArClip(Vector2 m)
        {
            Transform model = MapEdits.Model;
            Vector3 w = model != null ? model.TransformPoint(new Vector3(m.x, 0f, m.y)) : new Vector3(m.x, 0f, m.y);
            return arProjMatrix * (arViewMatrix * new Vector4(w.x, w.y, w.z, 1f));
        }

        private Vector2 ClipToScreen(Vector4 c) => new Vector2((c.x / c.w * 0.5f + 0.5f) * arPixels.x, (c.y / c.w * 0.5f + 0.5f) * arPixels.y);

        /// <summary>Map point on the ground -> screen pixel; Behind (NaN) when it's behind the camera.</summary>
        private Vector2 ArProject(Vector2 m)
        {
            Vector4 c = ArClip(m);
            return c.w < NearW ? Behind : ClipToScreen(c);
        }

        /// <summary>A ground segment on screen, cut where it passes behind the camera. False if all of it is behind.</summary>
        private bool ArSegment(Vector2 a, Vector2 b, out Vector2 sa, out Vector2 sb)
        {
            Vector4 ca = ArClip(a), cb = ArClip(b);
            sa = sb = Behind;
            if (ca.w < NearW && cb.w < NearW) return false;
            if (ca.w < NearW) ca = Vector4.Lerp(ca, cb, (NearW - ca.w) / (cb.w - ca.w));
            else if (cb.w < NearW) cb = Vector4.Lerp(cb, ca, (NearW - cb.w) / (ca.w - cb.w));
            sa = ClipToScreen(ca);
            sb = ClipToScreen(cb);
            return true;
        }

        /// <summary>Screen pixel -> the ground point under it (the model's ground plane). False if the ray misses the ground.</summary>
        private bool ArUnproject(Vector2 px, out Vector2 m)
        {
            m = Vector2.zero;
            Transform model = MapEdits.Model;
            if (model == null || arPixels.x <= 0f) return false;
            Matrix4x4 inv = (arProjMatrix * arViewMatrix).inverse;
            float nx = px.x / arPixels.x * 2f - 1f, ny = px.y / arPixels.y * 2f - 1f;
            Vector4 n4 = inv * new Vector4(nx, ny, -1f, 1f), f4 = inv * new Vector4(nx, ny, 1f, 1f);
            Vector3 near = (Vector3)n4 / n4.w, far = (Vector3)f4 / f4.w;
            Vector3 dir = far - near, up = model.up, origin = model.position;
            float denom = Vector3.Dot(dir, up);
            if (Mathf.Abs(denom) < 1e-6f) return false;
            float t = Vector3.Dot(origin - near, up) / denom;
            if (t < 0f) return false;
            Vector3 local = model.InverseTransformPoint(near + dir * t);
            m = new Vector2(local.x, local.z);
            return true;
        }

        private void ToggleAR()
        {
            if (!arMode)
            {
                if (!TryUser(out _, out _)) { StartScan(thenAR: true); return; } // scan first, then AR opens by itself
                arMode = true;
                setXRay?.Invoke(true);
                gesture = Gesture.None;
                UpdateArMatrices();
                Status("AR: point the phone at the ground. Tap a shape to edit it; Freeze holds the picture for exact dragging.", 6f);
            }
            else
            {
                SetFrozen(false);
                arMode = false;
                setXRay?.Invoke(false);
                gesture = Gesture.None;
            }
            ApplyCanvasMode();
        }

        // ------------------------------------------------------------------ Walks (phone path from walk logs)

        private bool walksOpen;
        private int walksPage;
        private const int WalksPerPage = 3;
        private readonly List<WalkLogData> shownWalks = new List<WalkLogData>();
        private readonly List<string> walkFiles = new List<string>();
        private readonly Dictionary<string, WalkLogData> walkCache = new Dictionary<string, WalkLogData>();
        private static readonly Color WalkOnRoute = new Color(0.30f, 0.95f, 0.40f, 1f);
        private static readonly Color WalkNear = new Color(1f, 0.85f, 0.15f, 1f);
        private static readonly Color WalkOff = new Color(1f, 0.30f, 0.25f, 1f);
        private static readonly Color WalkFree = new Color(0.75f, 0.80f, 0.90f, 1f);

        private void OpenWalks()
        {
            walkFiles.Clear();
            walkFiles.AddRange(WalkLogData.PhoneLogs());
            foreach (WalkLogData w in shownWalks)
                if (!walkFiles.Contains(w.FilePath)) walkFiles.Insert(0, w.FilePath); // ones added from a file
            walksPage = 0;
            walksOpen = true;
            selected = -1;
        }

        private WalkLogData CachedWalk(string path, out string error)
        {
            error = null;
            if (walkCache.TryGetValue(path, out WalkLogData w)) return w;
            w = WalkLogData.Load(path, out error);
            if (w != null) walkCache[path] = w;
            return w;
        }

        private void DrawWalksPanel()
        {
            GUILayout.Label("Tick a walk to see where the phone was: green on the arrow route, yellow 1–3 m off, red more, " +
                            "grey when not navigating. Tap a dot on the map to see what happened there.", hintStyle);
            if (walkFiles.Count == 0)
                GUILayout.Label("No walk logs on this phone yet. Record one with Admin > Walk Log.", textStyle);
            int pages = Mathf.Max(1, (walkFiles.Count + WalksPerPage - 1) / WalksPerPage);
            walksPage = Mathf.Clamp(walksPage, 0, pages - 1);
            for (int i = walksPage * WalksPerPage; i < Mathf.Min(walkFiles.Count, (walksPage + 1) * WalksPerPage); i++)
            {
                string path = walkFiles[i];
                WalkLogData w = CachedWalk(path, out string error);
                bool shown = w != null && shownWalks.Contains(w);
                string label = w != null ? (shown ? "[x] " : "[ ] ") + w.Title : System.IO.Path.GetFileName(path) + " (no positions)";
                if (GUILayout.Button(label, shown ? primaryStyle : buttonStyle, GUILayout.Height(84f), GUILayout.ExpandWidth(true)))
                {
                    if (w == null) Status(error, 4f);
                    else if (shown) shownWalks.Remove(w);
                    else { shownWalks.Add(w); FocusWalk(w); }
                }
            }
            GUILayout.BeginHorizontal();
            if (pages > 1)
            {
                if (Button("<") && walksPage > 0) walksPage--;
                GUILayout.Label($"{walksPage + 1}/{pages}", hintStyle, GUILayout.Width(110f));
                if (Button(">") && walksPage < pages - 1) walksPage++;
            }
            if (Button("Add from file…"))
            {
                if (!EditSharing.PickFile(OnWalkFilePicked, out string pickError)) Status(pickError, 5f);
            }
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (Button("Hide all")) shownWalks.Clear();
            if (Button("Done", true)) walksOpen = false;
            GUILayout.EndHorizontal();
        }

        private void OnWalkFilePicked(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            WalkLogData w = WalkLogData.Load(path, out string error);
            if (w == null) { Status(error, 5f); return; }
            walkCache[path] = w;
            if (!walkFiles.Contains(path)) walkFiles.Insert(0, path);
            if (!shownWalks.Contains(w)) shownWalks.Add(w);
            walksPage = 0;
            FocusWalk(w);
            Status("Added: " + w.Title, 4f);
        }

        /// <summary>2D map: centre on the walk so it's on screen.</summary>
        private void FocusWalk(WalkLogData w)
        {
            if (arMode) return;
            Vector2 min = new Vector2(float.MaxValue, float.MaxValue), max = new Vector2(float.MinValue, float.MinValue);
            foreach (List<WalkLogData.Sample> piece in w.Pieces)
                foreach (WalkLogData.Sample p in piece) { min = Vector2.Min(min, p.pos); max = Vector2.Max(max, p.pos); }
            if (min.x > max.x) return;
            view = (min + max) * 0.5f;
        }

        private static Color WalkColor(float offRoute) =>
            float.IsNaN(offRoute) ? WalkFree : offRoute <= 1f ? WalkOnRoute : offRoute <= 3f ? WalkNear : WalkOff;

        private void DrawWalk(WalkLogData w)
        {
            float width = 5f * S;
            foreach (List<WalkLogData.Sample> piece in w.Pieces)
                for (int i = 1; i < piece.Count; i++)
                {
                    WalkLogData.Sample a = piece[i - 1], b = piece[i];
                    if (arMode)
                    {
                        if (ArSegment(a.pos, b.pos, out Vector2 sa, out Vector2 sb)) Line(sa, sb, width, WalkColor(b.offRoute));
                    }
                    else Line(ToScreen(a.pos), ToScreen(b.pos), width, WalkColor(b.offRoute));
                }
            foreach (WalkLogData.WalkEvent e in w.Events)
            {
                Vector2 p = ToScreen(e.pos);
                switch (e.kind)
                {
                    case WalkLogData.EventKind.Scan: Square(p, 12f * S, SignColor); break;
                    case WalkLogData.EventKind.Start: Dot(p, 12f * S, Color.white); break;
                    case WalkLogData.EventKind.Arrived: Dot(p, 16f * S, WalkOnRoute); break;
                    case WalkLogData.EventKind.ArrivedTapped: Dot(p, 16f * S, WalkOnRoute); Dot(p, 8f * S, Color.white); break;
                    case WalkLogData.EventKind.Reset: Dot(p, 12f * S, WalkOff); break;
                }
            }
        }

        private bool TryWalkEvent(Vector2 screenPos, out string text)
        {
            text = null;
            float best = HandlePx;
            foreach (WalkLogData w in shownWalks)
                foreach (WalkLogData.WalkEvent e in w.Events)
                {
                    Vector2 p = ToScreen(e.pos);
                    if (Bad(p)) continue;
                    float d = Vector2.Distance(p, screenPos);
                    if (d < best) { best = d; text = $"{e.clock}: {e.text}"; }
                }
            return text != null;
        }

        // ------------------------------------------------------------------ Scan QR (align the map from here)

        private bool scanning, arAfterScan;

        /// <summary>
        /// Scan QR: hides the map so the camera shows, with the scan frame (drawn by AdminToolsController). When the
        /// map aligns, it goes back to where you were, or into AR if you pressed AR before scanning.
        /// </summary>
        private void StartScan(bool thenAR)
        {
            AdminToolsController tools = AdminToolsController.Instance;
            if (tools == null) return;
            SetFrozen(false);
            gesture = Gesture.None;
            scanning = true;
            arAfterScan = thenAR;
            tools.StartAlignScan(() =>
            {
                scanning = false;
                ApplyCanvasMode();
                if (arAfterScan && !arMode) ToggleAR();
                else Status("Map aligned. Your edits now line up with this sign.", 4f);
            });
            ApplyCanvasMode();
        }

        private void StopScan()
        {
            if (!scanning) return;
            scanning = false;
            AdminToolsController.Instance?.StopAlignScan();
            ApplyCanvasMode();
        }

        private void ToggleFreeze()
        {
            if (frozen) { SetFrozen(false); return; }
            if (host != null && !capturing) host.StartCoroutine(CaptureFrozen());
        }

        /// <summary>One frame without the editor's drawings, then a screenshot of the camera view and its pose.</summary>
        private IEnumerator CaptureFrozen()
        {
            capturing = true;
            yield return null;
            yield return new WaitForEndOfFrame();
            if (!arMode) { capturing = false; yield break; }
            UpdateArMatrices();
            frozenTexture = ScreenCapture.CaptureScreenshotAsTexture();
            frozen = true;
            capturing = false;
            if (frozenImage != null)
            {
                frozenImage.texture = frozenTexture;
                frozenImage.gameObject.SetActive(true);
            }
            Status("Frozen: drag corners on the still picture. Tap Live to see the camera again.", 4f);
        }

        private void SetFrozen(bool on)
        {
            if (on) return;
            frozen = false;
            if (frozenImage != null) { frozenImage.texture = null; frozenImage.gameObject.SetActive(false); }
            if (frozenTexture != null) { UnityEngine.Object.Destroy(frozenTexture); frozenTexture = null; }
        }

        /// <summary>2D: dark background and the map; AR: only the overlay (camera, or the frozen picture, behind).</summary>
        private void ApplyCanvasMode()
        {
            bool cameraView = arMode || scanning;
            if (backgroundGraphic != null) backgroundGraphic.gameObject.SetActive(!cameraView);
            if (mapContainer != null) mapContainer.gameObject.SetActive(!cameraView);
            if (frozenImage != null && !frozen) frozenImage.gameObject.SetActive(false);
        }

        // Freeze / Live button at the top right of the map area (GUI units and screen pixels)
        private Rect FreezeRectGui(float sw, float top) => new Rect(sw - 32f - 260f, top + TopBarUnits + 20f, 260f, 96f);

        private bool OverFreezeButton(Vector2 px)
        {
            if (!arMode) return false;
            float s = S, top = (Screen.height - Screen.safeArea.yMax) / s;
            Rect r = FreezeRectGui(Screen.width / s, top);
            Vector2 gui = new Vector2(px.x / s, (Screen.height - px.y) / s);
            return r.Contains(gui);
        }

        // ------------------------------------------------------------------ state

        private enum Tab { Blocked, Buildings, Paths, Markers }

        private List<MapShapeState> shapes = new List<MapShapeState>();
        private readonly List<List<MapShapeState>> undo = new List<List<MapShapeState>>();
        private const int MaxUndo = 40;
        private Tab tab = Tab.Blocked;
        private int selected = -1;
        private bool dirty;
        private bool drawingNew;
        private MapShapeKind newKind;
        private readonly List<Vector2> newPoints = new List<Vector2>();

        // background geometry (model-local triangles, 3 points per triangle): only what the editor doesn't edit itself
        private readonly List<Vector2> buildingTris = new List<Vector2>();
        private readonly List<Vector2> pathTris = new List<Vector2>();

        // view: screen = centre + Rot((map - view) * zoom, viewAngle)
        private Vector2 view;
        private float zoom = 4f;          // pixels per metre
        private float viewAngle;          // degrees, counter-clockwise; 0 = north up
        private const float MinZoom = 0.4f, MaxZoom = 80f;

        private string status = "";
        private float statusUntil;
        private string confirmKey;     // two-tap confirm for destructive buttons
        private float confirmUntil;
        private bool wasRebuilding;

        // rename (phone keyboard, or a text field where there is none, e.g. the Editor)
        private TouchScreenKeyboard keyboard;
        private bool renamingInline;
        private string renameText = "";

        private GUIStyle titleStyle, textStyle, hintStyle, buttonStyle, primaryStyle, tabStyle, tabOnStyle, labelStyle, fieldStyle;
        private readonly List<Texture2D> textures = new List<Texture2D>();

        private bool HasSelection => selected >= 0 && selected < shapes.Count && !shapes[selected].deleted;
        private MapShapeState Selected => HasSelection ? shapes[selected] : null;

        private bool InTab(MapShapeState s)
        {
            switch (tab)
            {
                case Tab.Blocked: return s.kind == MapShapeKind.Blocked;
                case Tab.Buildings: return s.kind == MapShapeKind.Building;
                case Tab.Paths: return s.kind == MapShapeKind.Path || s.kind == MapShapeKind.Paved;
                default: return s.kind == MapShapeKind.Marker;
            }
        }

        // ------------------------------------------------------------------ open / close

        public void Open()
        {
            selected = -1;
            drawingNew = false;
            newPoints.Clear();
            undo.Clear();
            dirty = false;
            gesture = Gesture.None;
            pointerCountPrev = 0;
            keyboard = null;
            renamingInline = false;
            arMode = false;
            SetFrozen(false);
            if (!MapEdits.EnsureCaptured())
            {
                Status(MapEdits.LastMessage, 10f);
                shapes = new List<MapShapeState>();
                buildingTris.Clear(); pathTris.Clear();
                EnsureCanvas();
                BuildMapChunks();
                return;
            }
            shapes = MapEdits.GetCurrentShapes();
            CollectBackground();
            FitView();
            EnsureCanvas();
            BuildMapChunks();
            if (MapEdits.SkippedEdits > 0)
                Status($"{MapEdits.SkippedEdits} older phone edit(s) were skipped: they are already in this APK or the map changed. " +
                       "Reset phone edits clears them.", 10f);
        }

        public void Close()
        {
            StopScan();
            if (arMode) ToggleAR();
            HideCanvas();
            gesture = Gesture.None;
            keyboard = null;
            renamingInline = false;
            shapes = new List<MapShapeState>();
            undo.Clear();
            buildingTris.Clear(); pathTris.Clear();
        }

        public void Dispose()
        {
            DestroyCanvas();
            foreach (Texture2D t in textures) if (t != null) UnityEngine.Object.Destroy(t);
            textures.Clear();
        }

        private void CollectBackground()
        {
            buildingTris.Clear(); pathTris.Clear();
            Transform model = MapEdits.Model;
            if (model == null) return;
            Transform imported = model.Find("Imported");
            Transform buildings = imported != null ? imported.Find("Buildings") : null;
            Transform paths = imported != null ? imported.Find("Paths") : null;
            if (buildings != null) AddTriangles(model, buildings, buildingTris, true);
            if (paths != null) AddTriangles(model, paths, pathTris, false);
        }

        /// <summary>Flat-projected triangles of the blocks the editor doesn't draw itself.
        /// Buildings: only the roof (all three corners above 0.2 m).</summary>
        private static void AddTriangles(Transform model, Transform root, List<Vector2> into, bool buildings)
        {
            foreach (MeshFilter mf in root.GetComponentsInChildren<MeshFilter>(false))
            {
                if (MapEdits.IsManaged(mf.gameObject)) continue;
                Mesh mesh = mf.sharedMesh;
                if (mesh == null || !mesh.isReadable) continue;
                Vector3[] v = mesh.vertices;
                int[] t = mesh.triangles;
                var local = new Vector3[v.Length];
                for (int i = 0; i < v.Length; i++) local[i] = model.InverseTransformPoint(mf.transform.TransformPoint(v[i]));
                for (int i = 0; i + 2 < t.Length; i += 3)
                {
                    Vector3 a = local[t[i]], b = local[t[i + 1]], c = local[t[i + 2]];
                    if (buildings && (a.y < 0.2f || b.y < 0.2f || c.y < 0.2f)) continue;
                    into.Add(new Vector2(a.x, a.z)); into.Add(new Vector2(b.x, b.z)); into.Add(new Vector2(c.x, c.z));
                }
            }
        }

        private void FitView()
        {
            bool any = false;
            Vector2 min = Vector2.zero, max = Vector2.zero;
            void Add(Vector2 p)
            {
                if (!any) { min = max = p; any = true; }
                else { min = Vector2.Min(min, p); max = Vector2.Max(max, p); }
            }
            foreach (Vector2 p in buildingTris) Add(p);
            foreach (MapShapeState s in shapes) foreach (Vector2 p in s.points) Add(p);
            viewAngle = 0f;
            if (!any) { view = Vector2.zero; zoom = 4f; return; }
            view = (min + max) * 0.5f;
            Vector2 size = Vector2.Max(max - min, Vector2.one * 10f);
            zoom = Mathf.Clamp(Mathf.Min(Screen.width / size.x, MapHeightPx() / size.y) * 0.9f, MinZoom, MaxZoom);
            if (TryUser(out Vector2 me, out _)) { view = me; zoom = Mathf.Max(zoom, 6f); }
        }

        // ------------------------------------------------------------------ coordinates

        private float S => Mathf.Max(1f, Screen.width / 1080f);
        private const float TopBarUnits = 330f, BottomBarUnits = 580f; // IMGUI units (1080-wide screen)
        private float TopBarPx => (Screen.height - Screen.safeArea.yMax) + TopBarUnits * S;
        private float BottomBarPx => Screen.safeArea.y + BottomBarUnits * S;
        private float MapHeightPx() => Mathf.Max(100f, Screen.height - TopBarPx - BottomBarPx);
        private Vector2 CentrePx => new Vector2(Screen.width * 0.5f, BottomBarPx + MapHeightPx() * 0.5f);
        private Vector2 CompassPx => new Vector2(Screen.width - 90f * S, Screen.height - TopBarPx - 90f * S);

        private static Vector2 Rot(Vector2 v, float degrees)
        {
            float r = degrees * Mathf.Deg2Rad, c = Mathf.Cos(r), s = Mathf.Sin(r);
            return new Vector2(v.x * c - v.y * s, v.x * s + v.y * c);
        }

        private Vector2 ToScreen(Vector2 m) => arMode ? ArProject(m) : CentrePx + Rot((m - view) * zoom, viewAngle);
        private Vector2 ToMap(Vector2 px) => view + Rot(px - CentrePx, -viewAngle) / zoom; // 2D only

        /// <summary>Screen pixel -> map point: the 2D map, or in AR the ground under the finger.</summary>
        private bool TryToMap(Vector2 px, out Vector2 m)
        {
            if (arMode) return ArUnproject(px, out m);
            m = ToMap(px);
            return true;
        }
        private bool InMapArea(Vector2 px) => px.y > BottomBarPx && px.y < Screen.height - TopBarPx;

        private static bool TryUser(out Vector2 pos, out Vector2 dir)
        {
            pos = dir = Vector2.zero;
            QRAnchorRelocalizer scanner = QRAnchorRelocalizer.Instance;
            Transform model = MapEdits.Model;
            Camera cam = Camera.main;
            if (scanner == null || !scanner.IsRelocalized || model == null || cam == null) return false;
            Vector3 p = model.InverseTransformPoint(cam.transform.position);
            Vector3 f = model.InverseTransformDirection(AdminMiniMap.FacingDirection(cam.transform));
            pos = new Vector2(p.x, p.z);
            dir = new Vector2(f.x, f.z);
            if (dir.sqrMagnitude < 0.0001f) dir = Vector2.up;
            dir.Normalize();
            return true;
        }

        // ------------------------------------------------------------------ input

        private enum Gesture { None, Pending, Pan, Pinch, DragCorner, DragShape, RotateShape, TurnSign, Ignored }

        private Gesture gesture;
        private int pointerCountPrev;
        private Vector2 downPos, lastPos;
        private float downTime;
        private bool moved;
        private int dragCorner;
        private Vector2 dragOffset;      // map offset between finger and grabbed point
        private bool undoPushedForDrag;
        private float pinchPrevDist, pinchPrevAngle;
        private Vector2 pinchPrevMid;
        private Vector2 rotatePivot;     // map
        private float rotateStartAngle;  // screen degrees of the finger around the pivot
        private List<Vector2> rotateStartPoints;
        private readonly List<Vector2> pointers = new List<Vector2>(2);

        private float HandlePx => 60f * S;
        private Vector2 RotateHandlePx(Vector2 centreScreen) => centreScreen + new Vector2(0f, 120f * S);
        private Vector2 SignHandlePx(MapShapeState s) => ToScreen(s.points[0]) + Rot(MapEdits.HeadingToMapDir(s.heading), viewAngle) * 110f * S;

        public void Update()
        {
            UpdateKeyboard();
            if (arMode) UpdateArMatrices();
            UpdateInput();
            UpdateCanvas();
        }

        private void UpdateKeyboard()
        {
            if (keyboard == null) return;
            if (keyboard.status == TouchScreenKeyboard.Status.Done) { ApplyRename(keyboard.text); keyboard = null; }
            else if (keyboard.status == TouchScreenKeyboard.Status.Canceled || keyboard.status == TouchScreenKeyboard.Status.LostFocus) keyboard = null;
        }

        private void UpdateInput()
        {
            if (wasRebuilding && !MapEdits.IsRebuilding) Status(MapEdits.LastMessage, 8f);
            wasRebuilding = MapEdits.IsRebuilding;
            if (scanning && !AdminToolsController.AlignScanActive) { scanning = false; ApplyCanvasMode(); } // stopped elsewhere
            if (keyboard != null || renamingInline || scanning) { gesture = Gesture.None; pointerCountPrev = 0; return; }

            ReadPointers();
            int count = pointers.Count;

#if UNITY_EDITOR || UNITY_STANDALONE
            if (Input.touchCount == 0)
            {
                Vector2 mouse = Input.mousePosition;
                float wheel = Input.mouseScrollDelta.y;
                if (!arMode && Mathf.Abs(wheel) > 0.01f && InMapArea(mouse))
                {
                    if (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift)) RotateViewAt(mouse, wheel * 5f); // Shift + wheel turns the map
                    else ZoomAt(mouse, Mathf.Pow(1.15f, wheel));
                }
            }
#endif

            if (count == 0)
            {
                if (pointerCountPrev == 1 && gesture == Gesture.Pending && !moved) Tap(lastPos);
                gesture = Gesture.None;
                pointerCountPrev = 0;
                return;
            }

            if (count >= 2 && arMode) { gesture = Gesture.Ignored; pointerCountPrev = count; return; } // AR: move the phone instead
            if (count >= 2)
            {
                Vector2 a = pointers[0], b = pointers[1];
                float dist = Vector2.Distance(a, b);
                float ang = Mathf.Atan2(b.y - a.y, b.x - a.x) * Mathf.Rad2Deg;
                Vector2 mid = (a + b) * 0.5f;
                if (gesture != Gesture.Pinch)
                {
                    if (gesture == Gesture.Ignored) { pointerCountPrev = count; return; }
                    gesture = Gesture.Pinch;
                }
                else
                {
                    Vector2 anchor = ToMap(pinchPrevMid);
                    if (pinchPrevDist > 1f && dist > 1f) zoom = Mathf.Clamp(zoom * dist / pinchPrevDist, MinZoom, MaxZoom);
                    viewAngle = Mathf.Repeat(viewAngle + Mathf.DeltaAngle(pinchPrevAngle, ang), 360f);
                    view = anchor - Rot(mid - CentrePx, -viewAngle) / zoom; // the map point under the fingers stays under them
                }
                pinchPrevDist = dist;
                pinchPrevAngle = ang;
                pinchPrevMid = mid;
                pointerCountPrev = count;
                return;
            }

            Vector2 pos = pointers[0];
            if (pointerCountPrev == 0)
            {
                downPos = lastPos = pos;
                downTime = Time.unscaledTime;
                moved = false;
                undoPushedForDrag = false;
                gesture = InMapArea(pos) && !OverFreezeButton(pos) ? BeginTouch(pos) : Gesture.Ignored;
            }
            else if (pointerCountPrev >= 2)
            {
                gesture = Gesture.Ignored; // lifted one finger of a pinch: wait until all are up
            }
            else
            {
                if (!moved && Vector2.Distance(pos, downPos) > 20f * S) moved = true;
                switch (gesture)
                {
                    case Gesture.Pending:
                        if (moved) gesture = arMode ? Gesture.Ignored : Gesture.Pan; // AR: the view follows the phone
                        break;
                    case Gesture.Pan:
                        view -= Rot(pos - lastPos, -viewAngle) / zoom;
                        break;
                    case Gesture.DragCorner:
                        if (!HasSelection) break;
                        if (moved)
                        {
                            if (TryToMap(pos, out Vector2 onGround))
                            {
                                if (!undoPushedForDrag) { PushUndo(); undoPushedForDrag = true; }
                                Selected.points[dragCorner] = onGround + dragOffset;
                                dirty = true;
                            }
                        }
                        else if (Time.unscaledTime - downTime > 0.7f && Selected.kind != MapShapeKind.Marker)
                        {
                            DeleteCorner(dragCorner);
                            gesture = Gesture.Ignored;
                        }
                        break;
                    case Gesture.DragShape:
                        if (!HasSelection || !moved) break;
                        Vector2 d;
                        if (arMode)
                        {
                            if (!TryToMap(pos, out Vector2 now) || !TryToMap(lastPos, out Vector2 before)) break;
                            d = now - before;
                        }
                        else d = Rot(pos - lastPos, -viewAngle) / zoom;
                        if (!undoPushedForDrag) { PushUndo(); undoPushedForDrag = true; }
                        List<Vector2> pts = Selected.points;
                        for (int i = 0; i < pts.Count; i++) pts[i] += d;
                        dirty = true;
                        break;
                    case Gesture.RotateShape:
                        if (!HasSelection || !moved) break;
                        if (!undoPushedForDrag) { PushUndo(); undoPushedForDrag = true; }
                        if (!FingerAngle(pos, rotatePivot, out float fingerNow)) break;
                        float deg = Mathf.DeltaAngle(rotateStartAngle, fingerNow);
                        // A turn on screen is the same turn on the map (the view only rotates and scales)
                        List<Vector2> sp = Selected.points;
                        for (int i = 0; i < sp.Count && i < rotateStartPoints.Count; i++)
                            sp[i] = rotatePivot + Rot(rotateStartPoints[i] - rotatePivot, deg);
                        dirty = true;
                        Status($"Turned {deg:+0;-0;0}°", 1f);
                        break;
                    case Gesture.TurnSign:
                        if (!HasSelection || !moved) break;
                        if (!undoPushedForDrag) { PushUndo(); undoPushedForDrag = true; }
                        Vector2 mapDir;
                        if (arMode)
                        {
                            if (!TryToMap(pos, out Vector2 aim)) break;
                            mapDir = (aim - Selected.points[0]) * 100f; // metres -> enough length for the check below
                        }
                        else mapDir = Rot(pos - ToScreen(Selected.points[0]), -viewAngle);
                        if (mapDir.sqrMagnitude > 1f) Selected.heading = MapEdits.MapDirToHeading(mapDir);
                        dirty = true;
                        Status($"Sign faces {Compass(Selected.heading)}", 1f);
                        break;
                }
            }
            lastPos = pos;
            pointerCountPrev = count;
        }

        /// <summary>Angle of the finger around a map point: on screen in 2D (same turn as the map), on the ground in AR (no perspective skew).</summary>
        private bool FingerAngle(Vector2 pos, Vector2 pivot, out float degrees)
        {
            degrees = 0f;
            Vector2 v;
            if (arMode)
            {
                if (!TryToMap(pos, out Vector2 g)) return false;
                v = g - pivot;
            }
            else
            {
                Vector2 c = ToScreen(pivot);
                v = pos - c;
            }
            if (v.sqrMagnitude < 1e-6f) return false;
            degrees = Mathf.Atan2(v.y, v.x) * Mathf.Rad2Deg;
            return true;
        }

        private static string Compass(float yaw)
        {
            string[] names = { "north", "north-east", "east", "south-east", "south", "south-west", "west", "north-west" };
            return names[Mathf.RoundToInt(Mathf.Repeat(yaw, 360f) / 45f) % 8] + $" ({Mathf.Repeat(yaw, 360f):0}°)";
        }

        private void ReadPointers()
        {
            pointers.Clear();
            for (int i = 0; i < Input.touchCount && pointers.Count < 2; i++)
            {
                Touch t = Input.GetTouch(i);
                if (t.phase != TouchPhase.Ended && t.phase != TouchPhase.Canceled) pointers.Add(t.position);
            }
#if UNITY_EDITOR || UNITY_STANDALONE
            if (Input.touchCount == 0 && Input.GetMouseButton(0)) pointers.Add(Input.mousePosition);
#endif
        }

        private Gesture BeginTouch(Vector2 pos)
        {
            // the compass puts north back up
            if (!arMode && Vector2.Distance(pos, CompassPx) < HandlePx)
            {
                viewAngle = 0f;
                return Gesture.Ignored;
            }
            MapShapeState sel = Selected;
            if (drawingNew || sel == null || sel.locked) return Gesture.Pending;
            List<Vector2> pts = sel.points;

            if (sel.kind == MapShapeKind.Marker)
            {
                if (sel.isSign && Vector2.Distance(SignHandlePx(sel), pos) < HandlePx) return Gesture.TurnSign;
                if (Vector2.Distance(ToScreen(pts[0]), pos) < HandlePx && TryToMap(pos, out Vector2 under))
                {
                    dragCorner = 0;
                    dragOffset = pts[0] - under;
                    return Gesture.DragCorner;
                }
                return Gesture.Pending;
            }

            // 1. a corner of the selected shape
            int best = -1;
            float bestD = HandlePx;
            for (int i = 0; i < pts.Count; i++)
            {
                float d = Vector2.Distance(ToScreen(pts[i]), pos);
                if (d < bestD) { bestD = d; best = i; }
            }
            if (best >= 0 && TryToMap(pos, out Vector2 underCorner))
            {
                dragCorner = best;
                dragOffset = pts[best] - underCorner;
                return Gesture.DragCorner;
            }

            // 2. a "+" on an edge: add a corner there and drag it (walkways: only between their points)
            int edges = sel.IsLine ? pts.Count - 1 : pts.Count;
            for (int i = 0; i < edges; i++)
            {
                Vector2 mid = (pts[i] + pts[(i + 1) % pts.Count]) * 0.5f;
                if (Vector2.Distance(ToScreen(mid), pos) < HandlePx * 0.8f && TryToMap(pos, out Vector2 underMid))
                {
                    PushUndo();
                    undoPushedForDrag = true;
                    Selected.points.Insert(i + 1, mid);
                    dirty = true;
                    dragCorner = i + 1;
                    dragOffset = mid - underMid;
                    Status("Point added. Drag it into place.", 3f);
                    return Gesture.DragCorner;
                }
            }

            Vector2 centre = MapEdits.Centroid(pts);
            Vector2 centreScreen = ToScreen(centre);
            if (Bad(centreScreen)) return Gesture.Pending;

            // 3. the turn handle above the move dot
            if (Vector2.Distance(RotateHandlePx(centreScreen), pos) < HandlePx)
            {
                rotatePivot = centre;
                if (!FingerAngle(pos, centre, out rotateStartAngle)) return Gesture.Pending;
                rotateStartPoints = new List<Vector2>(pts);
                return Gesture.RotateShape;
            }

            // 4. the move dot in the middle
            if (Vector2.Distance(centreScreen, pos) < HandlePx) return Gesture.DragShape;
            return Gesture.Pending;
        }

        private void Tap(Vector2 pos)
        {
            if (!InMapArea(pos)) return;
            if (!TryToMap(pos, out Vector2 m)) return;
            if (drawingNew)
            {
                newPoints.Add(m);
                return;
            }
            if (TryWalkEvent(pos, out string eventText)) { Status(eventText, 6f); return; }
            int hit = -1;
            if (tab == Tab.Markers)
            {
                float best = HandlePx;
                for (int i = 0; i < shapes.Count; i++)
                {
                    MapShapeState s = shapes[i];
                    if (s.kind != MapShapeKind.Marker || s.points.Count == 0) continue;
                    float d = Vector2.Distance(ToScreen(s.points[0]), pos);
                    if (d < best) { best = d; hit = i; }
                }
                selected = hit;
                return;
            }

            // Smallest shape of this tab under the finger (shapes can overlap); walkways: the nearest centre line in reach
            float hitArea = float.MaxValue;
            for (int i = 0; i < shapes.Count; i++)
            {
                MapShapeState s = shapes[i];
                if (!InTab(s) || s.deleted || s.IsLine || s.points.Count < 3) continue;
                if (!MapEdits.PointInPolygon(m, s.points)) continue;
                float a = Mathf.Abs(MapEdits.SignedArea(s.points));
                if (a < hitArea) { hitArea = a; hit = i; }
            }
            float bestLine = float.MaxValue;
            for (int i = 0; i < shapes.Count; i++)
            {
                MapShapeState s = shapes[i];
                if (!InTab(s) || s.deleted || s.points.Count < 2) continue;
                float reach = s.IsLine ? Mathf.Max(HandlePx * 0.5f, s.width * zoom * 0.5f) : HandlePx * 0.6f;
                int edges = s.IsLine ? s.points.Count - 1 : s.points.Count;
                for (int k = 0; k < edges; k++)
                {
                    float d = DistanceToSegment(pos, ToScreen(s.points[k]), ToScreen(s.points[(k + 1) % s.points.Count]));
                    // walkways win over a paved area under them; outlines only count when nothing contains the tap
                    if (d < reach && d < bestLine && (s.IsLine || hit < 0)) { bestLine = d; hit = i; }
                }
            }
            selected = hit;
        }

        private void ZoomAt(Vector2 px, float factor)
        {
            Vector2 anchor = ToMap(px);
            zoom = Mathf.Clamp(zoom * factor, MinZoom, MaxZoom);
            view = anchor - Rot(px - CentrePx, -viewAngle) / zoom;
        }

        private void RotateViewAt(Vector2 px, float degrees)
        {
            Vector2 anchor = ToMap(px);
            viewAngle = Mathf.Repeat(viewAngle + degrees, 360f);
            view = anchor - Rot(px - CentrePx, -viewAngle) / zoom;
        }

        private static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            float t = ab.sqrMagnitude > 0.0001f ? Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude) : 0f;
            return Vector2.Distance(p, a + ab * t);
        }

        // ------------------------------------------------------------------ edits

        private void PushUndo()
        {
            var snap = new List<MapShapeState>(shapes.Count);
            foreach (MapShapeState s in shapes) snap.Add(s.Clone());
            undo.Add(snap);
            if (undo.Count > MaxUndo) undo.RemoveAt(0);
        }

        private void Undo()
        {
            if (undo.Count == 0) { Status("Nothing to undo.", 2f); return; }
            shapes = undo[undo.Count - 1];
            undo.RemoveAt(undo.Count - 1);
            if (!HasSelection) selected = -1;
            dirty = true;
        }

        private void DeleteCorner(int corner)
        {
            if (!HasSelection) return;
            MapShapeState s = Selected;
            if (s.points.Count <= s.MinPoints)
            {
                Status(s.IsLine ? "A walkway needs at least 2 points. Use Delete instead." : "A shape needs at least 3 corners. Use Delete instead.", 3f);
                return;
            }
            PushUndo();
            Selected.points.RemoveAt(corner);
            dirty = true;
            Status("Point removed.", 2f);
        }

        private void DeleteSelected()
        {
            if (!HasSelection || Selected.kind == MapShapeKind.Marker) return;
            PushUndo();
            Selected.deleted = true;
            selected = -1;
            dirty = true;
            Status("Deleted (Undo brings it back).", 3f);
        }

        private void StartNew(MapShapeKind kind)
        {
            drawingNew = true;
            newKind = kind;
            newPoints.Clear();
            selected = -1;
        }

        private void FinishNew()
        {
            int min = newKind == MapShapeKind.Path ? 2 : 3;
            if (newPoints.Count < min) { Status($"Tap at least {min} points.", 3f); return; }
            PushUndo();
            var s = new MapShapeState { kind = newKind, index = -1, isNew = true, name = "", points = new List<Vector2>(newPoints) };
            switch (newKind)
            {
                case MapShapeKind.Building: s.osmType = "custom"; s.height = MapEdits.DefaultBuildingHeight; break;
                case MapShapeKind.Path: s.pathSource = "extra"; s.pathKind = "footway"; s.width = MapEdits.DefaultPathWidth; break;
                case MapShapeKind.Paved: s.pathSource = "area"; break;
            }
            shapes.Add(s);
            selected = shapes.Count - 1;
            drawingNew = false;
            newPoints.Clear();
            dirty = true;
            Status(newKind == MapShapeKind.Building ? "New building added. Set its height and name below." : "Added.", 3f);
        }

        private void ChangeHeight(float delta)
        {
            if (!HasSelection) return;
            PushUndo();
            Selected.height = Mathf.Clamp(Mathf.Round((Selected.height + delta) * 2f) / 2f, 2f, 60f);
            dirty = true;
        }

        private void ChangeWidth(float delta)
        {
            if (!HasSelection) return;
            PushUndo();
            Selected.width = Mathf.Clamp(Mathf.Round((Selected.width + delta) * 2f) / 2f, 0.5f, 20f);
            dirty = true;
        }

        private void StartRename()
        {
            if (!HasSelection) return;
            renameText = Selected.name ?? "";
            if (TouchScreenKeyboard.isSupported)
                keyboard = TouchScreenKeyboard.Open(renameText, TouchScreenKeyboardType.Default, false, false, false, false, "Building name", 60);
            else
                renamingInline = true;
        }

        private void ApplyRename(string text)
        {
            renamingInline = false;
            if (!HasSelection) return;
            string name = (text ?? "").Trim();
            if (name == (Selected.name ?? "")) return;
            PushUndo();
            Selected.name = name;
            dirty = true;
            Status(name.Length > 0 ? "Renamed to " + name : "Name removed.", 3f);
        }

        private void FaceMyWay()
        {
            if (!TryUser(out Vector2 me, out Vector2 dir)) { Status("Scan a QR sign first so the map knows where you are.", 3f); return; }
            // turn the view so the direction you face points up the screen
            viewAngle = Mathf.Repeat(90f - Mathf.Atan2(dir.y, dir.x) * Mathf.Rad2Deg, 360f);
            view = me;
            zoom = Mathf.Max(zoom, 6f);
        }

        private void SwitchTab(Tab t)
        {
            if (tab == t) return;
            tab = t;
            selected = -1;
            drawingNew = false;
            newPoints.Clear();
            renamingInline = false;
            keyboard = null;
        }

        private void SaveAndApply()
        {
            if (MapEdits.IsRebuilding) { Status("Still rebuilding the routes. Wait a moment.", 3f); return; }
            int markers = MapEdits.SaveMarkers(shapes, out string markerError);
            int n = MapEdits.SaveAndApply(shapes, out string error);
            if (error != null || markerError != null) { Status(error ?? markerError, 8f); if (error != null) return; }
            shapes = MapEdits.GetCurrentShapes();
            selected = -1; // the list is rebuilt from the saved file, so positions can change
            undo.Clear();
            dirty = false;
            string m = markers > 0 ? $" {markers} marker(s) saved to the phone's map and marker_fixes.json." : "";
            if (markerError == null)
                Status((n == 0 ? "No map shape changes: routes use the APK's map." : $"Saved {n} shape change(s). Rebuilding routes…") + m, 8f);
        }

        private void ResetPhoneEdits()
        {
            MapEdits.ResetToApk();
            shapes = MapEdits.GetCurrentShapes();
            selected = -1;
            undo.Clear();
            dirty = false;
            Status(MapEdits.LastMessage + " (Marker moves stay: undo those with Fix Marker on Site or the Editor.)", 8f);
        }

        private bool Confirm(string key, string label, out string shown)
        {
            bool armed = confirmKey == key && Time.unscaledTime < confirmUntil;
            shown = armed ? "Tap again: " + label : label;
            return armed;
        }

        private void Arm(string key)
        {
            confirmKey = key;
            confirmUntil = Time.unscaledTime + 3f;
        }

        private void Status(string text, float seconds)
        {
            status = text;
            statusUntil = Time.unscaledTime + seconds;
        }

        // ------------------------------------------------------------------ drawing

        public void OnGUI()
        {
            if (capturing) return;
            EnsureStyles();
            DrawLabels();
            DrawBars();
        }

        private static readonly Color Background = new Color(0.07f, 0.08f, 0.10f, 1f);
        private static readonly Color BackgroundBuilding = new Color(0.36f, 0.37f, 0.41f, 1f); // blocks the editor can't change
        private static readonly Color BuildingColor = new Color(0.50f, 0.52f, 0.58f, 1f);
        private static readonly Color BuildingLine = new Color(0.82f, 0.84f, 0.90f, 1f);
        private static readonly Color LockedBuilding = new Color(0.40f, 0.41f, 0.46f, 1f);
        private static readonly Color PathColor = new Color(0.22f, 0.45f, 0.28f, 1f);
        private static readonly Color PathLine = new Color(0.50f, 0.95f, 0.60f, 1f);
        private static readonly Color BlockedFill = new Color(0.90f, 0.20f, 0.75f, 0.40f);
        private static readonly Color BlockedLine = new Color(1f, 0.40f, 0.90f, 1f);
        private static readonly Color DimLine = new Color(1f, 1f, 1f, 0.18f);
        private static readonly Color SelectedLine = Color.white;
        private static readonly Color CornerColor = Color.white;
        private static readonly Color PlusColor = new Color(0.30f, 0.85f, 1f, 1f);
        private static readonly Color MoveColor = new Color(1f, 0.62f, 0.04f, 1f);
        private static readonly Color TurnColor = new Color(0.45f, 0.95f, 0.45f, 1f);
        private static readonly Color SignColor = new Color(0.35f, 0.6f, 1f, 1f);
        private static readonly Color EntranceColor = new Color(0.35f, 1f, 0.45f, 1f);
        private static readonly Color UserColor = new Color(0.1f, 0.65f, 1f, 1f);
        private static readonly Color NewColor = new Color(1f, 0.85f, 0.2f, 1f);
        private static readonly Color NorthColor = new Color(1f, 0.27f, 0.23f, 1f);
        private static readonly Color BarColor = new Color(0.05f, 0.06f, 0.08f, 0.96f);

        // ---- uGUI canvas: background colour, the static map (in metres, moved, turned and scaled by mapContainer),
        //      then the overlay (editable shapes, handles, markers, compass, bars) rebuilt every frame in screen
        //      pixels. uGUI's screen space has its origin bottom-left on every device, the same as touch input.

        private const int TrianglesPerChunk = 21000; // 63000 vertices: under uGUI's 65000 per mesh
        private GameObject canvasGo;
        private RectTransform rootRect, mapContainer;
        private MapEditGraphic backgroundGraphic, overlayGraphic;
        private RawImage frozenImage; // AR Freeze: the still camera picture, under the overlay
        private readonly List<MapEditGraphic> mapChunks = new List<MapEditGraphic>();
        private VertexHelper vh; // the mesh being filled

        private void EnsureCanvas()
        {
            if (canvasGo == null)
            {
                canvasGo = new GameObject("Map Editor Canvas", typeof(Canvas));
                Canvas canvas = canvasGo.GetComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                canvas.sortingOrder = 31990; // under the Admin tools input blocker (32000); IMGUI bars draw on top
                rootRect = NewRect("Root", canvasGo.transform);
                backgroundGraphic = NewGraphic("Background", rootRect, vhx =>
                {
                    vh = vhx;
                    Quad(new Vector2(0, 0), new Vector2(0, Screen.height), new Vector2(Screen.width, Screen.height), new Vector2(Screen.width, 0), Background);
                });
                mapContainer = NewRect("Map", rootRect);
                RectTransform frozenRt = NewRect("Frozen Picture", rootRect);
                frozenImage = frozenRt.gameObject.AddComponent<RawImage>();
                frozenImage.raycastTarget = false;
                frozenRt.gameObject.SetActive(false);
                overlayGraphic = NewGraphic("Overlay", rootRect, vhx => { vh = vhx; FillOverlay(); });
            }
            canvasGo.SetActive(true);
        }

        private void BuildMapChunks()
        {
            foreach (MapEditGraphic g in mapChunks) if (g != null) UnityEngine.Object.Destroy(g.gameObject);
            mapChunks.Clear();
            int total = (pathTris.Count + buildingTris.Count) / 3;
            for (int start = 0; start < total; start += TrianglesPerChunk)
            {
                int first = start, last = Mathf.Min(total, start + TrianglesPerChunk);
                mapChunks.Add(NewGraphic("Map part", mapContainer, vhx =>
                {
                    vh = vhx;
                    for (int t = first; t < last; t++)
                    {
                        int i = t * 3;
                        bool path = i < pathTris.Count;
                        List<Vector2> src = path ? pathTris : buildingTris;
                        int k = path ? i : i - pathTris.Count;
                        TriRaw(src[k], src[k + 1], src[k + 2], path ? PathColor : BackgroundBuilding); // metres
                    }
                }));
            }
        }

        private void HideCanvas()
        {
            if (canvasGo != null) canvasGo.SetActive(false);
        }

        private void DestroyCanvas()
        {
            if (canvasGo != null) UnityEngine.Object.Destroy(canvasGo);
            canvasGo = null;
            mapChunks.Clear();
        }

        /// <summary>Every frame: map position, turn and zoom, screen size, and the overlay mesh.</summary>
        private void UpdateCanvas()
        {
            if (canvasGo == null || !canvasGo.activeSelf) return;
            Vector2 screen = new Vector2(Screen.width, Screen.height);
            if (rootRect.sizeDelta != screen)
            {
                rootRect.sizeDelta = screen;
                backgroundGraphic.SetVerticesDirty();
                if (frozenImage != null) frozenImage.rectTransform.sizeDelta = screen;
            }
            // screen = centre + Rot((m - view) * zoom, angle) = position + Rot(zoom * m, angle)
            mapContainer.anchoredPosition = CentrePx - Rot(view * zoom, viewAngle);
            mapContainer.localRotation = Quaternion.Euler(0f, 0f, viewAngle);
            mapContainer.localScale = new Vector3(zoom, zoom, 1f);
            overlayGraphic.SetVerticesDirty();
        }

        private static RectTransform NewRect(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = rt.anchorMax = rt.pivot = Vector2.zero; // local (0,0) = screen bottom-left, 1 unit = 1 pixel
            rt.anchoredPosition = Vector2.zero;
            rt.sizeDelta = new Vector2(Screen.width, Screen.height);
            return rt;
        }

        private static MapEditGraphic NewGraphic(string name, Transform parent, Action<VertexHelper> populate)
        {
            RectTransform rt = NewRect(name, parent);
            rt.gameObject.AddComponent<CanvasRenderer>(); // draws the mesh (uGUI's own Image adds one the same way)
            MapEditGraphic g = rt.gameObject.AddComponent<MapEditGraphic>();
            g.raycastTarget = false;
            g.Populate = populate;
            g.SetVerticesDirty();
            return g;
        }

        private void FillOverlay()
        {
            if (capturing || scanning) return; // Freeze: one clean frame for the picture; Scan QR: clear camera view
            float line = 3f * S;

            // paths, then buildings, then blocked areas on top
            foreach (MapShapeState s in shapes)
            {
                if (s.deleted) continue;
                if (s.kind == MapShapeKind.Paved && s.points.Count >= 3) Fill(s.points, ArFade(PathColor));
                else if (s.kind == MapShapeKind.Path && s.points.Count >= 2)
                    Outline(s.points, arMode ? PathLine : PathColor, arMode ? 4f * S : Mathf.Max(3f * S, s.width * zoom), false);
            }
            foreach (MapShapeState s in shapes)
                if (s.kind == MapShapeKind.Building && !s.deleted && s.points.Count >= 3)
                    Fill(s.points, ArFade(s.locked ? LockedBuilding : BuildingColor));
            foreach (MapShapeState s in shapes)
                if (s.kind == MapShapeKind.Blocked && !s.deleted && s.points.Count >= 3)
                    Fill(s.points, BlockedFill);

            // outlines: the tab being edited stands out, the others are faint
            for (int i = 0; i < shapes.Count; i++)
            {
                MapShapeState s = shapes[i];
                if (s.deleted || i == selected || s.kind == MapShapeKind.Marker) continue;
                bool mine = InTab(s);
                Color c = !mine ? DimLine
                    : s.kind == MapShapeKind.Building ? BuildingLine
                    : s.kind == MapShapeKind.Blocked ? BlockedLine : PathLine;
                Outline(s.points, c, mine ? line : line * 0.6f, !s.IsLine);
            }

            // walks: where the phone was (Walks button), under the markers
            foreach (WalkLogData w in shownWalks) DrawWalk(w);

            // markers: bigger in the Markers tab; QR signs show which way they face
            bool markerTab = tab == Tab.Markers;
            foreach (MapShapeState s in shapes)
            {
                if (s.kind != MapShapeKind.Marker || s.points.Count == 0) continue;
                Vector2 p = ToScreen(s.points[0]);
                float r = (markerTab ? 14f : 9f) * S;
                if (s.isSign)
                {
                    if (markerTab) Line(p, p + Rot(MapEdits.HeadingToMapDir(s.heading), viewAngle) * 40f * S, 4f * S, SignColor);
                    Square(p, r, SignColor);
                }
                else Dot(p, r, EntranceColor);
            }

            MapShapeState sel = Selected;
            if (sel != null && sel.kind == MapShapeKind.Marker)
            {
                Vector2 p = ToScreen(sel.points[0]);
                Dot(p, 30f * S, MoveColor);
                Dot(p, 22f * S, Background);
                if (sel.isSign) Square(p, 14f * S, SignColor); else Dot(p, 14f * S, EntranceColor);
                if (sel.isSign)
                {
                    Vector2 h = SignHandlePx(sel);
                    Line(p, h, 4f * S, TurnColor);
                    Dot(h, 22f * S, TurnColor);
                    Dot(h, 9f * S, Background);
                }
            }
            else if (sel != null)
            {
                List<Vector2> pts = sel.points;
                bool closed = !sel.IsLine;
                Outline(pts, sel.locked ? MoveColor : SelectedLine, line * 1.6f, closed);
                if (!sel.locked)
                {
                    int edges = closed ? pts.Count : pts.Count - 1;
                    for (int i = 0; i < edges; i++)
                    {
                        Vector2 mid = ToScreen((pts[i] + pts[(i + 1) % pts.Count]) * 0.5f);
                        Dot(mid, 13f * S, PlusColor);
                        Line(mid - new Vector2(8f * S, 0), mid + new Vector2(8f * S, 0), 3f * S, Background);
                        Line(mid - new Vector2(0, 8f * S), mid + new Vector2(0, 8f * S), 3f * S, Background);
                    }
                    for (int i = 0; i < pts.Count; i++)
                    {
                        Vector2 c = ToScreen(pts[i]);
                        Dot(c, 17f * S, Background);
                        Dot(c, 13f * S, gesture == Gesture.DragCorner && dragCorner == i ? MoveColor : CornerColor);
                    }
                    Vector2 centre = ToScreen(MapEdits.Centroid(pts));
                    Vector2 turn = RotateHandlePx(centre);
                    Line(centre, turn, 3f * S, TurnColor);
                    Dot(turn, 22f * S, TurnColor);
                    Dot(turn, 9f * S, Background);
                    Dot(centre, 20f * S, MoveColor);
                    Dot(centre, 8f * S, Background);
                }
            }

            if (drawingNew && newPoints.Count > 0)
            {
                Outline(newPoints, NewColor, line * 1.4f, newKind != MapShapeKind.Path && newPoints.Count >= 3);
                foreach (Vector2 p in newPoints) Dot(ToScreen(p), 12f * S, NewColor);
            }

            if (!arMode && TryUser(out Vector2 me, out Vector2 dir))
            {
                Vector2 c = ToScreen(me);
                Vector2 d = Rot(dir, viewAngle);
                Vector2 side = new Vector2(-d.y, d.x);
                TriRaw(c + d * 40f * S, c + side * 14f * S, c - side * 14f * S, UserColor);
                Dot(c, 18f * S, Color.white);
                Dot(c, 13f * S, UserColor);
            }

            // compass: red tip points north; tap it to put north back up (2D only)
            Vector2 cp = arMode ? Behind : CompassPx;
            Dot(cp, 46f * S, BarColor);
            Vector2 n = Rot(Vector2.up, viewAngle), nSide = new Vector2(-n.y, n.x);
            if (!arMode) TriRaw(cp + n * 34f * S, cp + nSide * 11f * S, cp - nSide * 11f * S, NorthColor);
            if (!arMode) TriRaw(cp - n * 34f * S, cp - nSide * 11f * S, cp + nSide * 11f * S, new Color(0.85f, 0.87f, 0.9f, 1f));

            // bar backgrounds over the map
            float bottom = BottomBarPx, top = Screen.height - TopBarPx;
            Quad(new Vector2(0, 0), new Vector2(0, bottom), new Vector2(Screen.width, bottom), new Vector2(Screen.width, 0), BarColor);
            Quad(new Vector2(0, top), new Vector2(0, Screen.height), new Vector2(Screen.width, Screen.height), new Vector2(Screen.width, top), BarColor);
        }

        // ---- mesh helpers (vh = the mesh being filled; positions in the graphic's local units)

        /// <summary>In AR, fills are see-through so the camera view shows.</summary>
        private Color ArFade(Color c) => arMode ? new Color(c.r, c.g, c.b, c.a * 0.35f) : c;

        private void Fill(List<Vector2> pts, Color color)
        {
            List<Vector2> cw = MapEdits.Clockwise(pts);
            List<int> t = MapEdits.Triangulate(cw);
            for (int i = 0; i + 2 < t.Count; i += 3) TriRaw(ToScreen(cw[t[i]]), ToScreen(cw[t[i + 1]]), ToScreen(cw[t[i + 2]]), color);
        }

        // uGUI allows 65000 vertices per mesh: map content stops at ContentVertexLimit so the bars still fit
        private const int ContentVertexLimit = 62000, MeshVertexLimit = 64990;

        private static bool OffScreen(float minX, float minY, float maxX, float maxY, float margin) =>
            maxX < -margin || minX > Screen.width + margin || maxY < -margin || minY > Screen.height + margin;

        private void TriRaw(Vector2 a, Vector2 b, Vector2 c, Color color)
        {
            if (vh.currentVertCount + 3 > ContentVertexLimit || Bad(a) || Bad(b) || Bad(c)) return;
            if (OffScreen(Mathf.Min(a.x, Mathf.Min(b.x, c.x)), Mathf.Min(a.y, Mathf.Min(b.y, c.y)),
                          Mathf.Max(a.x, Mathf.Max(b.x, c.x)), Mathf.Max(a.y, Mathf.Max(b.y, c.y)), 0f)) return;
            int s = vh.currentVertCount;
            vh.AddVert(a, color, Vector4.zero);
            vh.AddVert(b, color, Vector4.zero);
            vh.AddVert(c, color, Vector4.zero);
            vh.AddTriangle(s, s + 1, s + 2);
        }

        private void Quad(Vector2 a, Vector2 b, Vector2 c, Vector2 d, Color color)
        {
            if (vh.currentVertCount + 4 > MeshVertexLimit) return;
            int s = vh.currentVertCount;
            vh.AddVert(a, color, Vector4.zero);
            vh.AddVert(b, color, Vector4.zero);
            vh.AddVert(c, color, Vector4.zero);
            vh.AddVert(d, color, Vector4.zero);
            vh.AddTriangle(s, s + 1, s + 2);
            vh.AddTriangle(s, s + 2, s + 3);
        }

        private void Outline(List<Vector2> pts, Color color, float width, bool closed)
        {
            if (arMode)
            {
                // Each edge cut where it goes behind the camera
                int edges = closed ? pts.Count : pts.Count - 1;
                for (int i = 0; i < edges; i++)
                    if (ArSegment(pts[i], pts[(i + 1) % pts.Count], out Vector2 sa, out Vector2 sb)) Line(sa, sb, width, color);
                return;
            }
            int n = closed ? pts.Count : pts.Count - 1;
            for (int i = 0; i < n; i++) Line(ToScreen(pts[i]), ToScreen(pts[(i + 1) % pts.Count]), width, color);
            // round joints on thick open lines (walkways), so bends don't show gaps
            if (!closed && width > 6f) for (int i = 1; i < pts.Count - 1; i++) Dot(ToScreen(pts[i]), width * 0.5f, color);
        }

        /// <summary>Thick line in screen pixels.</summary>
        private void Line(Vector2 a, Vector2 b, float width, Color color)
        {
            Vector2 d = b - a;
            if (Bad(a) || Bad(b) || d.sqrMagnitude < 0.01f || vh.currentVertCount + 4 > ContentVertexLimit) return;
            if (OffScreen(Mathf.Min(a.x, b.x), Mathf.Min(a.y, b.y), Mathf.Max(a.x, b.x), Mathf.Max(a.y, b.y), width)) return;
            Vector2 n = new Vector2(-d.y, d.x).normalized * (width * 0.5f);
            Quad(a - n, a + n, b + n, b - n, color);
        }

        /// <summary>Round dot in screen pixels (12-sided).</summary>
        private void Dot(Vector2 c, float r, Color color)
        {
            const int seg = 12;
            if (Bad(c) || vh.currentVertCount + seg + 1 > ContentVertexLimit || OffScreen(c.x, c.y, c.x, c.y, r)) return;
            int s = vh.currentVertCount;
            vh.AddVert(c, color, Vector4.zero);
            for (int i = 0; i < seg; i++)
            {
                float a = i * Mathf.PI * 2f / seg;
                vh.AddVert(c + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * r, color, Vector4.zero);
            }
            for (int i = 0; i < seg; i++) vh.AddTriangle(s, s + 1 + i, s + 1 + (i + 1) % seg);
        }

        private void Square(Vector2 c, float r, Color color)
        {
            if (Bad(c)) return;
            Quad(c + new Vector2(-r, -r), c + new Vector2(-r, r), c + new Vector2(r, r), c + new Vector2(r, -r), color);
        }

        /// <summary>Names in the tab being edited, when zoomed in enough.</summary>
        private void DrawLabels()
        {
            if (!arMode && zoom < 2.5f) return;
            for (int i = 0; i < shapes.Count; i++)
            {
                MapShapeState s = shapes[i];
                if (!InTab(s) || s.deleted || s.points.Count == 0) continue;
                bool unnamed = string.IsNullOrEmpty(s.name);
                if ((s.kind == MapShapeKind.Building || s.kind == MapShapeKind.Path || s.kind == MapShapeKind.Paved) && unnamed && i != selected) continue;
                Vector2 c = s.kind == MapShapeKind.Path ? ToScreen(s.points[s.points.Count / 2]) : ToScreen(MapEdits.Centroid(s.points));
                if (Bad(c) || !InMapArea(c)) continue;
                Vector2 gui = new Vector2(c.x, Screen.height - c.y);
                float below = i == selected ? 34f : 16f;
                GUI.Label(new Rect(gui.x - 220f * S, gui.y + below * S, 440f * S, 50f * S), Title(s), labelStyle);
            }
        }

        private static string Title(MapShapeState s)
        {
            switch (s.kind)
            {
                case MapShapeKind.Building:
                {
                    string n = string.IsNullOrEmpty(s.name) ? "Unnamed building" : s.name;
                    return s.isNew ? n + " (new)" : n;
                }
                case MapShapeKind.Path:
                {
                    string n = s.isNew ? "New walkway" : s.pathSource == "osm" ? $"Walkway {s.osmId}" : $"Walkway extra {s.index + 1}";
                    return string.IsNullOrEmpty(s.name) ? n : $"{s.name} ({n})";
                }
                case MapShapeKind.Paved:
                {
                    string n = s.isNew ? "New paved area" : $"Paved area {s.index + 1}";
                    return string.IsNullOrEmpty(s.name) ? n : $"{n} ({s.name})";
                }
                case MapShapeKind.Marker:
                    return s.isSign ? s.name : s.name + " (entrance)";
                default:
                {
                    string t = s.isNew ? "New area" : $"Blocked {s.index + 1}";
                    return string.IsNullOrEmpty(s.name) ? t : $"{t} ({s.name})";
                }
            }
        }

        private void DrawBars()
        {
            float s = S;
            Matrix4x4 old = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(s, s, 1f));
            float sw = Screen.width / s, sh = Screen.height / s;
            float top = (Screen.height - Screen.safeArea.yMax) / s;
            float bottomInset = Screen.safeArea.y / s;

            // ---- top bar: title, Admin / Close, tabs, status line
            GUILayout.BeginArea(new Rect(32f, top + 16f, sw - 64f, TopBarUnits - 20f));
            GUILayout.BeginHorizontal();
            GUILayout.Label(arMode ? "Map Editor (AR)" : "Map Editor", titleStyle);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button(arMode ? "2D map" : "AR", arMode ? primaryStyle : buttonStyle, GUILayout.Width(170f), GUILayout.Height(80f))) ToggleAR();
            if (GUILayout.Button("Admin", buttonStyle, GUILayout.Width(180f), GUILayout.Height(80f)) && LeaveCheck())
            {
                GUILayout.EndHorizontal(); GUILayout.EndArea(); GUI.matrix = old;
                onAdmin?.Invoke();
                GUIUtility.ExitGUI();
            }
            Confirm("close", "Close", out string closeLabel);
            if (GUILayout.Button(dirty ? closeLabel : "Close", buttonStyle, GUILayout.Width(dirty ? 330f : 180f), GUILayout.Height(80f)) && LeaveCheck())
            {
                GUILayout.EndHorizontal(); GUILayout.EndArea(); GUI.matrix = old;
                onClose?.Invoke();
                GUIUtility.ExitGUI();
            }
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            TabButton("Blocked", Tab.Blocked);
            TabButton("Buildings", Tab.Buildings);
            TabButton("Paths", Tab.Paths);
            TabButton("Markers", Tab.Markers);
            GUILayout.EndHorizontal();

            string info;
            if (MapEdits.IsRebuilding) info = $"Rebuilding routes on this phone… {MapEdits.RebuildProgress * 100f:F0}%";
            else if (!string.IsNullOrEmpty(status) && Time.unscaledTime < statusUntil) info = status;
            else if (arMode && NavigationSessionManager.Instance != null && NavigationSessionManager.Instance.DistanceSinceScan > 30f)
                info = $"Walked {NavigationSessionManager.Instance.DistanceSinceScan:0} m since the last scan: scan a nearby QR sign for accurate edits.";
            else if (dirty) info = "Unsaved changes. Save & apply to use them.";
            else info = MapEdits.RoutesUseEdits ? "Routes use your phone edits." : "Routes use this APK's map.";
            if (scanning)
            {
                QRAnchorRelocalizer scanner = QRAnchorRelocalizer.Instance;
                info = scanner != null && scanner.IsSignInView ? scanner.ScanHint : "Fit any QR sign inside the frame and hold still.";
            }
            GUILayout.BeginHorizontal();
            GUILayout.Label(info, hintStyle, GUILayout.MaxWidth(sw - 64f - 270f));
            GUILayout.FlexibleSpace();
            if (GUILayout.Button(scanning ? "Cancel scan" : "Scan QR", scanning ? buttonStyle : primaryStyle,
                    GUILayout.Width(250f), GUILayout.Height(72f)))
            {
                if (scanning) StopScan();
                else StartScan(thenAR: false);
            }
            GUILayout.EndHorizontal();
            GUILayout.EndArea();

            // ---- bottom bar
            Rect bar = new Rect(0, sh - bottomInset - BottomBarUnits, sw, BottomBarUnits + bottomInset);
            GUILayout.BeginArea(new Rect(32f, bar.y + 12f, sw - 64f, BottomBarUnits - 16f));
            MapShapeState sel = Selected;

            if (walksOpen)
            {
                DrawWalksPanel();
            }
            else if (scanning)
            {
                GUILayout.Label("Scanning a QR sign to line the map up with where you stand. Editing waits until it's done.", textStyle);
                if (Button("Cancel scan")) StopScan();
            }
            else if (renamingInline && sel != null)
            {
                GUILayout.Label("Building name:", textStyle);
                renameText = GUILayout.TextField(renameText ?? "", 60, fieldStyle, GUILayout.Height(90f));
                GUILayout.BeginHorizontal();
                if (Button("Cancel")) renamingInline = false;
                if (Button("OK", true)) ApplyRename(renameText);
                GUILayout.EndHorizontal();
            }
            else if (drawingNew)
            {
                string what = newKind == MapShapeKind.Building ? "building: tap its corners"
                    : newKind == MapShapeKind.Path ? "walkway: tap points along its middle"
                    : newKind == MapShapeKind.Paved ? "paved area: tap its corners" : "blocked area: tap its corners";
                GUILayout.Label($"New {what} ({newPoints.Count} so far).", textStyle);
                GUILayout.BeginHorizontal();
                if (Button("Undo point") && newPoints.Count > 0) newPoints.RemoveAt(newPoints.Count - 1);
                if (Button("Cancel")) { drawingNew = false; newPoints.Clear(); }
                if (Button("Done", true)) FinishNew();
                GUILayout.EndHorizontal();
            }
            else if (sel != null && sel.kind == MapShapeKind.Marker)
            {
                GUILayout.Label($"{Title(sel)}" + (sel.isSign ? $" · faces {Compass(sel.heading)}" : ""), textStyle);
                GUILayout.Label(sel.isSign
                    ? "Drag the sign to move it; drag the green dot to set which way it faces. Fix Marker on Site is more exact."
                    : "Drag the entrance to move it.", hintStyle);
                GUILayout.BeginHorizontal();
                if (Button("Undo")) Undo();
                if (Button("Deselect")) selected = -1;
                GUILayout.EndHorizontal();
            }
            else if (sel != null && sel.locked)
            {
                GUILayout.Label(Title(sel), textStyle);
                GUILayout.Label("This building is made of several blocks. Edit it in the Unity Editor (Campus Map Editor).", hintStyle);
                GUILayout.BeginHorizontal();
                if (Button("Deselect")) selected = -1;
                GUILayout.EndHorizontal();
            }
            else if (sel != null)
            {
                string extra = sel.kind == MapShapeKind.Building ? $" · {sel.height:0.#} m high"
                    : sel.kind == MapShapeKind.Path ? $" · {sel.width:0.#} m wide" : "";
                GUILayout.Label($"{Title(sel)} · {sel.points.Count} {(sel.IsLine ? "points" : "corners")}{extra}", textStyle);
                GUILayout.Label(sel.kind == MapShapeKind.Path && sel.pathSource == "osm"
                    ? "OpenStreetMap walkway: a new shape replaces it with your own walkway when imported in the Editor."
                    : "Drag points or the orange dot. The green dot turns it. + adds a point; hold a point to remove it.", hintStyle);
                GUILayout.BeginHorizontal();
                bool armed = Confirm("delete", "Delete", out string delLabel);
                if (Button(delLabel)) { if (armed) { confirmKey = null; DeleteSelected(); } else Arm("delete"); }
                if (Button("Undo")) Undo();
                if (Button("Deselect")) selected = -1;
                GUILayout.EndHorizontal();
                if (sel.kind == MapShapeKind.Building && HasSelection)
                {
                    GUILayout.BeginHorizontal();
                    if (Button("Lower")) ChangeHeight(-1f);
                    if (Button("Higher")) ChangeHeight(1f);
                    if (Button("Rename")) StartRename();
                    GUILayout.EndHorizontal();
                }
                else if (sel.kind == MapShapeKind.Path && HasSelection)
                {
                    GUILayout.BeginHorizontal();
                    if (Button("Narrower")) ChangeWidth(-0.5f);
                    if (Button("Wider")) ChangeWidth(0.5f);
                    GUILayout.EndHorizontal();
                }
            }
            else
            {
                GUILayout.Label(tab == Tab.Markers
                    ? "Tap an entrance (green) or QR sign (blue) to move it. Two fingers: zoom and turn the map."
                    : "Tap a shape to edit it. Two fingers: zoom and turn the map. Tap the compass for north up.", hintStyle);
                GUILayout.BeginHorizontal();
                switch (tab)
                {
                    case Tab.Blocked: if (Button("New area")) StartNew(MapShapeKind.Blocked); break;
                    case Tab.Buildings: if (Button("New building")) StartNew(MapShapeKind.Building); break;
                    case Tab.Paths:
                        if (Button("New walkway")) StartNew(MapShapeKind.Path);
                        if (Button("New paved area")) StartNew(MapShapeKind.Paved);
                        break;
                }
                if (Button("Undo")) Undo();
                if (Button(shownWalks.Count > 0 ? $"Walks ({shownWalks.Count})" : "Walks")) OpenWalks();
                GUILayout.EndHorizontal();
                if (!arMode) GUILayout.BeginHorizontal();
                if (arMode)
                {
                    GUILayout.Label("Point at the ground. Freeze holds the picture so corners don't wobble while you drag.", hintStyle);
                }
                else if (Button("Center on me"))
                {
                    if (TryUser(out Vector2 me, out _)) { view = me; zoom = Mathf.Max(zoom, 6f); }
                    else Status("Scan a QR sign first so the map knows where you are.", 3f);
                }
                if (!arMode && Button("Face my way")) FaceMyWay();
                if (!arMode) GUILayout.EndHorizontal();
            }

            GUILayout.FlexibleSpace();
            if (!walksOpen) // the walks list uses this room
            {
                GUILayout.BeginHorizontal();
                using (new GUIEnabled(!MapEdits.IsRebuilding))
                {
                    if (Button("Save & apply", true)) SaveAndApply();
                    bool armed = Confirm("reset", "Reset phone edits", out string resetLabel);
                    if (Button(resetLabel)) { if (armed) { confirmKey = null; ResetPhoneEdits(); } else Arm("reset"); }
                }
                GUILayout.EndHorizontal();
            }
            GUILayout.EndArea();

            // AR: Freeze / Live at the top right of the camera view
            if (arMode && !scanning && GUI.Button(FreezeRectGui(sw, top), frozen ? "Live" : "Freeze", frozen ? primaryStyle : buttonStyle))
                ToggleFreeze();
            GUI.matrix = old;
        }

        private void TabButton(string label, Tab t)
        {
            if (GUILayout.Button(label, tab == t ? tabOnStyle : tabStyle, GUILayout.Height(90f))) SwitchTab(t);
        }

        /// <summary>Leaving with unsaved changes needs a second tap (on Close or Admin).</summary>
        private bool LeaveCheck()
        {
            if (!dirty) return true;
            if (Confirm("close", "Close", out _)) { confirmKey = null; return true; }
            Arm("close");
            Status("Unsaved changes will be lost: tap again to leave, or Save & apply first.", 3f);
            return false;
        }

        private bool Button(string label, bool primary = false)
        {
            return GUILayout.Button(label, primary ? primaryStyle : buttonStyle, GUILayout.Height(96f), GUILayout.ExpandWidth(true));
        }

        private readonly struct GUIEnabled : IDisposable
        {
            private readonly bool was;
            public GUIEnabled(bool on) { was = GUI.enabled; GUI.enabled = on; }
            public void Dispose() { GUI.enabled = was; }
        }

        private void EnsureStyles()
        {
            if (titleStyle != null) return;
            titleStyle = new GUIStyle(GUI.skin.label) { fontSize = 52, fontStyle = FontStyle.Bold, normal = { textColor = Color.white } };
            textStyle = new GUIStyle(GUI.skin.label) { fontSize = 38, wordWrap = true, richText = true, normal = { textColor = Color.white } };
            hintStyle = new GUIStyle(textStyle) { fontSize = 32, normal = { textColor = new Color(0.8f, 0.82f, 0.86f) } };
            labelStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = Mathf.RoundToInt(26 * S), alignment = TextAnchor.UpperCenter, normal = { textColor = new Color(1f, 0.9f, 0.97f) }
            };
            buttonStyle = MakeButton(new Color(0.22f, 0.24f, 0.28f), new Color(0.32f, 0.34f, 0.40f));
            primaryStyle = MakeButton(new Color(0.04f, 0.47f, 1f), new Color(0.2f, 0.58f, 1f));
            tabStyle = MakeButton(new Color(0.14f, 0.15f, 0.18f), new Color(0.24f, 0.26f, 0.30f));
            tabOnStyle = MakeButton(new Color(0.42f, 0.24f, 0.62f), new Color(0.50f, 0.30f, 0.70f));
            fieldStyle = new GUIStyle(GUI.skin.textField) { fontSize = 40, normal = { textColor = Color.white } };
            fieldStyle.normal.background = Tex(new Color(0.16f, 0.17f, 0.20f));
            fieldStyle.focused.background = Tex(new Color(0.20f, 0.22f, 0.26f));
            fieldStyle.focused.textColor = Color.white;
            fieldStyle.padding = new RectOffset(20, 20, 16, 16);
        }

        private GUIStyle MakeButton(Color normal, Color active)
        {
            var st = new GUIStyle(GUI.skin.button) { fontSize = 36, fontStyle = FontStyle.Bold, wordWrap = true };
            st.normal.background = Tex(normal);
            st.hover.background = st.normal.background;
            st.active.background = Tex(active);
            st.normal.textColor = st.hover.textColor = st.active.textColor = Color.white;
            st.margin = new RectOffset(8, 8, 8, 8);
            return st;
        }

        private Texture2D Tex(Color c)
        {
            var t = new Texture2D(1, 1) { hideFlags = HideFlags.HideAndDontSave };
            t.SetPixel(0, 0, c);
            t.Apply();
            textures.Add(t);
            return t;
        }
    }
}
