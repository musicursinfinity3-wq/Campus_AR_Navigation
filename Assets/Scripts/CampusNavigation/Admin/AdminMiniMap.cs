using System.Collections.Generic;
using CampusNavigation.Localization;
using CampusNavigation.Navigation;
using UnityEngine;
using UnityEngine.UI;

namespace CampusNavigation.Admin
{
    /// <summary>
    /// Small heading-up map for the Admin tools (top right, toggled with the Map button on the tool cards).
    /// Draws the campus model as the phone uses it (buildings, walkways, paved and blocked areas, entrances and
    /// QR signs, the route while navigating) around you, turned so the way you face is up. If you stand against a
    /// real wall but your dot is inside or metres away from that building here, the model (or the sign you aligned
    /// with) is off there. A uGUI mesh in screen pixels on its own overlay canvas; AdminToolsController places it and
    /// handles taps. Created in code; no scene setup.
    /// </summary>
    public class AdminMiniMap : MonoBehaviour
    {
        /// <summary>Metres shown across the map.</summary>
        public float MetersAcross = 60f;

        /// <summary>Buildings marked as mismatched this session (tinted red). Keys from <see cref="Key"/>.</summary>
        public readonly HashSet<string> Flagged = new HashSet<string>();

        /// <summary>True when the map is aligned and the model is found: the map is drawn.</summary>
        public bool Ready { get; private set; }

        private static readonly Color Background = new Color(0.08f, 0.10f, 0.12f, 0.88f);
        private static readonly Color Border = new Color(1f, 1f, 1f, 0.85f);
        private static readonly Color BuildingFill = new Color(1f, 0.55f, 0.10f, 0.55f);
        private static readonly Color BuildingEdge = new Color(1f, 0.70f, 0.35f, 1f);
        private static readonly Color FlaggedFill = new Color(1f, 0.20f, 0.20f, 0.70f);
        private static readonly Color FlaggedEdge = new Color(1f, 0.45f, 0.45f, 1f);
        private static readonly Color PathColor = new Color(0.20f, 0.95f, 0.35f, 0.75f);
        private static readonly Color PavedColor = new Color(0.20f, 0.95f, 0.35f, 0.30f);
        private static readonly Color BlockedColor = new Color(1f, 0.20f, 0.85f, 0.35f);
        private static readonly Color RouteColor = new Color(0.15f, 0.60f, 1f, 1f);
        private static readonly Color EntranceColor = new Color(0.20f, 0.95f, 0.35f, 1f);
        private static readonly Color SignColor = new Color(0.25f, 0.55f, 1f, 1f);
        private static readonly Color MeColor = new Color(0.15f, 0.60f, 1f, 1f);

        private Canvas canvas;
        private RectTransform clip;
        private MapEditGraphic graphic;
        private List<MapShapeState> shapes;
        private float shapesTime = -100f;
        private Rect rectPx;            // on screen, pixels, bottom-left origin
        private Vector2 me, forward;    // CampusModel-local 2D (x = east, y = north)
        private float turn;             // degrees the map is turned so forward points up
        private float pxPerMetre = 5f;

        public static AdminMiniMap Create()
        {
            var go = new GameObject("Admin Mini Map");
            AdminMiniMap map = go.AddComponent<AdminMiniMap>();
            map.Build();
            return map;
        }

        private void Build()
        {
            canvas = gameObject.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 31980; // above the app's UI, under the Map Editor (31990); IMGUI draws on top

            var clipGo = new GameObject("Clip", typeof(RectTransform), typeof(RectMask2D));
            clipGo.transform.SetParent(transform, false);
            clip = (RectTransform)clipGo.transform;
            clip.anchorMin = clip.anchorMax = clip.pivot = Vector2.zero;

            var graphicGo = new GameObject("Map", typeof(RectTransform), typeof(CanvasRenderer));
            graphicGo.transform.SetParent(clip, false);
            graphic = graphicGo.AddComponent<MapEditGraphic>();
            RectTransform grt = graphic.rectTransform;
            grt.anchorMin = grt.anchorMax = grt.pivot = Vector2.zero;
            grt.anchoredPosition = Vector2.zero;
            graphic.raycastTarget = false;
            graphic.Populate = Fill;
            gameObject.SetActive(false);
        }

        /// <summary>Shows the map in this screen rectangle (pixels, bottom-left origin).</summary>
        public void Show(Rect screenRectPx)
        {
            if (!gameObject.activeSelf) gameObject.SetActive(true);
            if (rectPx == screenRectPx) return;
            rectPx = screenRectPx;
            clip.anchoredPosition = rectPx.position; // overlay canvas without a scaler: 1 unit = 1 pixel
            clip.sizeDelta = rectPx.size;
            graphic.rectTransform.sizeDelta = rectPx.size;
        }

        public void Hide()
        {
            if (gameObject.activeSelf) gameObject.SetActive(false);
        }

        /// <summary>Re-reads the shapes soon (after map edits are saved).</summary>
        public void RefreshShapes() => shapesTime = -100f;

        private void LateUpdate()
        {
            Ready = false;
            QRAnchorRelocalizer scanner = QRAnchorRelocalizer.Instance;
            Camera cam = Camera.main;
            if (scanner != null && scanner.IsRelocalized && cam != null)
            {
                if (shapes == null || Time.unscaledTime - shapesTime > 10f)
                {
                    shapes = MapEdits.GetCurrentShapes();
                    shapesTime = Time.unscaledTime;
                    triangles.Clear();
                }
                Transform model = MapEdits.Model;
                if (model != null)
                {
                    Vector3 p = model.InverseTransformPoint(cam.transform.position);
                    me = new Vector2(p.x, p.z);
                    Vector3 f = model.InverseTransformDirection(FacingDirection(cam.transform));
                    Vector2 f2 = new Vector2(f.x, f.z);
                    if (f2.sqrMagnitude > 1e-6f) forward = f2.normalized;
                    turn = 90f - Mathf.Atan2(forward.y, forward.x) * Mathf.Rad2Deg;
                    Ready = true;
                }
            }
            pxPerMetre = rectPx.width / Mathf.Max(10f, MetersAcross);
            graphic.SetVerticesDirty();
        }

        /// <summary>
        /// The way the user faces, in world space (2026-12-01). Held up, that is where the camera looks. Tilted more than
        /// 45° down (reading the screen, phone nearly flat), the camera's own direction is unreliable and flips behind
        /// you when the phone tips past flat, so the phone's top edge is used instead. At 45° both point the same way,
        /// so the switch does not jump.
        /// </summary>
        public static Vector3 FacingDirection(Transform cam)
        {
            return cam.forward.y < -0.7071f ? cam.up : cam.forward;
        }

        // ------------------------------------------------------------------ map <-> map-local pixels

        private Vector2 Centre => rectPx.size * 0.5f;

        private static Vector2 Rot(Vector2 v, float deg)
        {
            float r = deg * Mathf.Deg2Rad, c = Mathf.Cos(r), s = Mathf.Sin(r);
            return new Vector2(v.x * c - v.y * s, v.x * s + v.y * c);
        }

        private Vector2 ToPx(Vector2 m) => Centre + Rot(m - me, turn) * pxPerMetre;
        private Vector2 ToMap(Vector2 px) => me + Rot((px - Centre) / pxPerMetre, -turn);

        // ------------------------------------------------------------------ picking (admin taps)

        /// <summary>Stable key for a building (for the red tint).</summary>
        public static string Key(MapShapeState b)
        {
            if (!string.IsNullOrEmpty(b.osmId)) return b.osmType + "/" + b.osmId;
            Vector2 c = MapEdits.Centroid(b.points);
            return $"c{Mathf.RoundToInt(c.x)},{Mathf.RoundToInt(c.y)}";
        }

        /// <summary>The building under a tap (screen pixels, bottom-left origin), or the nearest one within 4 m.</summary>
        public bool TryPickBuilding(Vector2 screenPx, out MapShapeState building)
        {
            building = null;
            if (!Ready || shapes == null || !rectPx.Contains(screenPx)) return false;
            Vector2 m = ToMap(screenPx - rectPx.position);
            float best = 4f;
            foreach (MapShapeState s in shapes)
            {
                if (s.kind != MapShapeKind.Building || s.deleted || s.points.Count < 3) continue;
                if (MapEdits.PointInPolygon(m, s.points)) { building = s; return true; }
                float d = DistanceToRing(m, s.points);
                if (d < best) { best = d; building = s; }
            }
            return building != null;
        }

        /// <summary>Distance from you to a building's outline on the map (m); inside = you're inside it on the map.</summary>
        public float DistanceFromMe(MapShapeState b, out bool inside)
        {
            inside = MapEdits.PointInPolygon(me, b.points);
            return DistanceToRing(me, b.points);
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

        // ------------------------------------------------------------------ drawing

        private VertexHelper vh;
        private const int VertexLimit = 60000;

        private void Fill(VertexHelper helper)
        {
            vh = helper;
            Vector2 size = rectPx.size;
            Quad(Vector2.zero, new Vector2(size.x, 0f), size, new Vector2(0f, size.y), Background);

            if (Ready && shapes != null)
            {
                float reach = MetersAcross * 0.75f; // corner of the square, plus a margin
                float reach2 = reach * reach;

                foreach (MapShapeState s in shapes)
                {
                    if (s.deleted || !Near(s.points, reach2)) continue;
                    if (s.kind == MapShapeKind.Blocked && s.points.Count >= 3) FillPolygon(s.points, BlockedColor);
                    else if (s.kind == MapShapeKind.Paved && s.points.Count >= 3) FillPolygon(s.points, PavedColor);
                    else if (s.kind == MapShapeKind.Path && s.points.Count >= 2)
                        Polyline(s.points, Mathf.Max(2f, s.width * pxPerMetre), PathColor, false);
                }
                foreach (MapShapeState s in shapes)
                {
                    if (s.kind != MapShapeKind.Building || s.deleted || s.points.Count < 3 || !Near(s.points, reach2)) continue;
                    bool flagged = Flagged.Contains(Key(s));
                    FillPolygon(s.points, flagged ? FlaggedFill : BuildingFill);
                    Polyline(s.points, 2f, flagged ? FlaggedEdge : BuildingEdge, true);
                }

                // Route while navigating (MapRoot-local -> model 2D)
                NavigationSessionManager nav = NavigationSessionManager.Instance;
                if (nav != null && nav.IsNavigating && nav.CurrentRoute != null && nav.CurrentRoute.Count >= 2)
                {
                    var route = new List<Vector2>(nav.CurrentRoute.Count);
                    foreach (Vector3 p in nav.CurrentRoute) route.Add(MapEdits.RootToModel2D(p));
                    Polyline(route, 5f, RouteColor, false);
                }

                foreach (MapShapeState s in shapes)
                    if (s.kind == MapShapeKind.Marker && s.points.Count > 0 && (s.points[0] - me).sqrMagnitude < reach2)
                        Dot(ToPx(s.points[0]), 6f, s.isSign ? SignColor : EntranceColor);

                // You: facing cone, then the dot
                Vector2 c = Centre;
                Tri(c, c + new Vector2(-26f, 52f), c + new Vector2(26f, 52f), new Color(MeColor.r, MeColor.g, MeColor.b, 0.35f));
                Dot(c, 11f, Color.white);
                Dot(c, 8f, MeColor);
            }

            // Border
            const float b = 3f;
            Quad(Vector2.zero, new Vector2(size.x, 0f), new Vector2(size.x, b), new Vector2(0f, b), Border);
            Quad(new Vector2(0f, size.y - b), new Vector2(size.x, size.y - b), size, new Vector2(0f, size.y), Border);
            Quad(Vector2.zero, new Vector2(b, 0f), new Vector2(b, size.y), new Vector2(0f, size.y), Border);
            Quad(new Vector2(size.x - b, 0f), new Vector2(size.x, 0f), size, new Vector2(size.x - b, size.y), Border);
        }

        private bool Near(List<Vector2> pts, float reach2)
        {
            foreach (Vector2 p in pts)
                if ((p - me).sqrMagnitude < reach2) return true;
            // A big shape around you with all corners far away (a long walkway, a large area)
            Vector2 min = pts[0], max = pts[0];
            foreach (Vector2 p in pts) { min = Vector2.Min(min, p); max = Vector2.Max(max, p); }
            float r = Mathf.Sqrt(reach2);
            return me.x > min.x - r && me.x < max.x + r && me.y > min.y - r && me.y < max.y + r;
        }

        // Triangles per shape, made once per shape refresh (the Map Editor's way: clockwise ring, then triangulate)
        private readonly Dictionary<List<Vector2>, (List<Vector2> ring, List<int> tris)> triangles =
            new Dictionary<List<Vector2>, (List<Vector2>, List<int>)>();

        private void FillPolygon(List<Vector2> pts, Color color)
        {
            if (!triangles.TryGetValue(pts, out var t))
            {
                List<Vector2> cw = MapEdits.Clockwise(pts);
                t = (cw, MapEdits.Triangulate(cw));
                triangles[pts] = t;
            }
            for (int i = 0; i + 2 < t.tris.Count; i += 3)
                Tri(ToPx(t.ring[t.tris[i]]), ToPx(t.ring[t.tris[i + 1]]), ToPx(t.ring[t.tris[i + 2]]), color);
        }

        private void Polyline(List<Vector2> pts, float width, Color color, bool closed)
        {
            int n = closed ? pts.Count : pts.Count - 1;
            for (int i = 0; i < n; i++) Line(ToPx(pts[i]), ToPx(pts[(i + 1) % pts.Count]), width, color);
        }

        private void Line(Vector2 a, Vector2 b, float width, Color color)
        {
            Vector2 d = b - a;
            if (d.sqrMagnitude < 0.01f) return;
            Vector2 n = new Vector2(-d.y, d.x).normalized * (width * 0.5f);
            Quad(a + n, b + n, b - n, a - n, color);
        }

        private void Dot(Vector2 c, float r, Color color)
        {
            const int seg = 12;
            for (int i = 0; i < seg; i++)
            {
                float a0 = i * Mathf.PI * 2f / seg, a1 = (i + 1) * Mathf.PI * 2f / seg;
                Tri(c, c + new Vector2(Mathf.Cos(a0), Mathf.Sin(a0)) * r, c + new Vector2(Mathf.Cos(a1), Mathf.Sin(a1)) * r, color);
            }
        }

        private void Tri(Vector2 a, Vector2 b, Vector2 c, Color color)
        {
            if (vh.currentVertCount + 3 > VertexLimit) return;
            int i = vh.currentVertCount;
            vh.AddVert(a, color, Vector4.zero);
            vh.AddVert(b, color, Vector4.zero);
            vh.AddVert(c, color, Vector4.zero);
            vh.AddTriangle(i, i + 1, i + 2);
        }

        private void Quad(Vector2 a, Vector2 b, Vector2 c, Vector2 d, Color color)
        {
            if (vh.currentVertCount + 4 > VertexLimit) return;
            int i = vh.currentVertCount;
            vh.AddVert(a, color, Vector4.zero);
            vh.AddVert(b, color, Vector4.zero);
            vh.AddVert(c, color, Vector4.zero);
            vh.AddVert(d, color, Vector4.zero);
            vh.AddTriangle(i, i + 1, i + 2);
            vh.AddTriangle(i, i + 2, i + 3);
        }
    }
}
