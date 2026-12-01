using System.Collections.Generic;
using UnityEngine;

namespace CampusNavigation.Visualizer
{
    /// <summary>
    /// Draws the live route as arrows under MapRoot (MapRoot-local metres) plus a pin at the entrance.
    /// NavigationSessionManager hands it a new route (from the user to the entrance) a few times per second;
    /// arrows are laid out every frame from the user's position forward, spaced from the entrance backwards so
    /// they stay put while the route is updated, and reused instead of being destroyed and recreated.
    /// The route is updated every frame from the camera, and arrows are placed on it at once (no smoothing).
    /// With "Use Chevron Line" (default) the route is drawn instead as one continuous ribbon of chevrons on the
    /// ground, from the user's feet to the entrance; the chevrons are anchored to the entrance so they don't
    /// jump while the start of the line follows the camera, and scroll forward at Scroll Speed like a moving conveyor.
    /// </summary>
    public class ARRouteVisualizer : MonoBehaviour
    {
        public static ARRouteVisualizer Instance { get; private set; }

        [Header("Visualization Prefabs")]
        [Tooltip(
            "Prefab spawned along the path (e.g. arrow or chevron pointing forward). If null, a default primitive arrow is generated."
        )]
        [SerializeField]
        private GameObject arrowPrefab;

        [Tooltip("Prefab spawned at the final destination point.")]
        [SerializeField]
        private GameObject destinationPinPrefab;

        [Header("Path Settings")]
        [Tooltip("Distance in meters between arrows along the route.")]
        [SerializeField]
        private float arrowSpacing = 1.5f;

        [Tooltip("Size of each arrow (1 = the prefab's own size).")]
        [SerializeField]
        [Range(0.2f, 1.5f)]
        private float arrowScale = 0.6f;

        [Tooltip("Even spacing: arrows follow each other with the same gap as the chevrons inside one arrow, so the " +
                 "route looks like one steady line of chevrons. Uses Chevrons Per Arrow and Chevron Gap; ignores Arrow Spacing.")]
        [SerializeField]
        private bool evenSpacing = true;

        [Tooltip("How many chevrons one arrow prefab contains (New_Arrow has 3).")]
        [SerializeField]
        [Min(1)]
        private int chevronsPerArrow = 3;

        [Tooltip("Gap (m) between the chevrons inside the arrow prefab at Arrow Scale 1 (New_Arrow: 0.25 m).")]
        [SerializeField]
        [Min(0.05f)]
        private float chevronGap = 0.25f;

        [Tooltip("Arrows are shown from the user up to this distance (m) ahead along the route.")]
        [SerializeField]
        private float maxVisibleDistance = 15.0f;

        [Tooltip(
            "Offset in meters above the floor. The floor is the real floor ARCore detects under the phone, or the "
            + "model's ground (MapRoot y = 0) when none is detected, plus Admin > Arrow Height (see ArrowHeightProvider)."
        )]
        [SerializeField]
        private float groundYOffset = 0.02f;

        public enum RouteStyle
        {
            MovingArrows,   // the arrow prefab, spaced along the route and moving forward
            ChevronLine     // one continuous chevron ribbon from the user's feet, moving forward
        }

        [Header("Style")]
        [Tooltip("Moving Arrows = your arrow prefab moving forward along the route. Chevron Line = one continuous moving chevron line.")]
        [SerializeField]
        private RouteStyle style = RouteStyle.MovingArrows;

        [Tooltip("How fast the arrows / chevrons move forward along the route (m/s). 0 = still.")]
        [SerializeField]
        [Range(0f, 5f)]
        private float scrollSpeed = 1.2f;

        [Header("Chevron Line")]

        [Tooltip("Width of the chevron line (m).")]
        [SerializeField]
        [Range(0.2f, 1.5f)]
        private float lineWidth = 0.5f;

        [Tooltip("Length of one chevron along the route (m).")]
        [SerializeField]
        [Range(0.2f, 2f)]
        private float chevronLength = 0.45f;

        [Tooltip("Colour of the chevrons.")]
        [SerializeField]
        private Color lineColor = new Color(0.16f, 0.5f, 1f, 0.95f);

        [Tooltip("Longest part of the route drawn ahead of the user (m). The pin is always shown.")]
        [SerializeField]
        [Min(5f)]
        private float lineMaxLength = 200f;

        [Tooltip("Optional material for the line. Leave empty to use a built-in unlit transparent one with a generated chevron texture.")]
        [SerializeField]
        private Material lineMaterial;

        [Header("References")]
        [SerializeField]
        private Transform arCameraTransform;

        [SerializeField]
        private Transform mapRoot;

        private readonly List<Vector3> route = new List<Vector3>();
        private readonly List<float> cumulative = new List<float>();
        private class Arrow
        {
            public GameObject go;
            public Vector3 baseScale;
            public Vector3 targetPos;
            public Quaternion targetRot;
            public bool wanted;     // still on the visible part of the route
        }

        // Arrows keyed by their slot counted from the entrance (k = 1 is the arrow nearest the entrance),
        // so the same arrow keeps the same place on the route.
        private readonly Dictionary<int, Arrow> arrows = new Dictionary<int, Arrow>();
        private readonly Stack<Arrow> spare = new Stack<Arrow>();
        private readonly List<int> removeKeys = new List<int>();
        private GameObject destinationPin;
        private float routeLength;

        private GameObject lineGo;
        private Mesh lineMesh;
        private Material lineMatInstance;
        private static Texture2D chevronTexture;
        private readonly List<Vector3> linePts = new List<Vector3>();
        private readonly List<float> lineAlong = new List<float>();
        private readonly List<Vector3> verts = new List<Vector3>();
        private readonly List<Vector2> uvs = new List<Vector2>();
        private readonly List<int> tris = new List<int>();

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }
            Instance = this;
        }

        private void Start()
        {
            if (mapRoot == null)
            {
                GameObject rootGo = GameObject.Find("MapRoot");
                if (rootGo != null)
                    mapRoot = rootGo.transform;
            }

            if (arCameraTransform == null && Camera.main != null)
            {
                arCameraTransform = Camera.main.transform;
            }

            _ = ArrowHeightProvider.Instance; // starts floor detection for the arrow height
        }

        private void Update()
        {
            if (route.Count < 2 || arCameraTransform == null)
                return;
            Draw();
        }

        private void Draw()
        {
            if (style == RouteStyle.ChevronLine)
            {
                HideArrows();
                BuildLine();
            }
            else
            {
                if (lineGo != null && lineGo.activeSelf) lineGo.SetActive(false);
                LayoutArrows();
            }
        }

        /// <summary>
        /// Shows a route from the user to the entrance (MapRoot-local points, at least 2). Call again whenever
        /// the route is updated; existing arrows and the pin are reused.
        /// </summary>
        public void DisplayPath(IReadOnlyList<Vector3> pathLocal)
        {
            if (pathLocal == null || pathLocal.Count < 2)
            {
                Debug.LogWarning("[ARRouteVisualizer] A route needs at least 2 points.");
                return;
            }

            route.Clear();
            cumulative.Clear();
            routeLength = 0f;
            float y = ArrowHeightProvider.RouteHeight + groundYOffset; // real floor (or model ground) + admin offset
            for (int i = 0; i < pathLocal.Count; i++)
            {
                Vector3 p = pathLocal[i];
                route.Add(new Vector3(p.x, y, p.z));
                if (i > 0) routeLength += Flat(route[i - 1], route[i]);
                cumulative.Add(routeLength);
            }

            Vector3 end = route[route.Count - 1];
            if (destinationPin == null) destinationPin = SpawnDestinationPin(end);
            else destinationPin.transform.localPosition = PinPosition(end);
            destinationPin.SetActive(true);

            if (arCameraTransform != null) Draw();
        }

        /// <summary>
        /// Clears all visual arrows and destination markers currently spawned.
        /// </summary>
        public void ClearActiveRoute()
        {
            foreach (Arrow arrow in arrows.Values)
                if (arrow.go != null) Destroy(arrow.go);
            arrows.Clear();
            foreach (Arrow arrow in spare)
                if (arrow.go != null) Destroy(arrow.go);
            spare.Clear();
            if (destinationPin != null)
                Destroy(destinationPin);
            destinationPin = null;
            if (lineGo != null)
                Destroy(lineGo);
            lineGo = null;
            if (lineMesh != null)
                Destroy(lineMesh);
            lineMesh = null;
            route.Clear();
            cumulative.Clear();
            routeLength = 0f;
        }

        /// <summary>
        /// Places arrows at fixed distances from the entrance (routeLength - k * spacing), only between
        /// the user's position and maxVisibleDistance ahead along the route.
        /// </summary>
        private void LayoutArrows()
        {
            Vector3 userLocal = mapRoot != null
                ? mapRoot.InverseTransformPoint(arCameraTransform.position)
                : arCameraTransform.position;
            float userAlong = ProjectOnRoute(new Vector2(userLocal.x, userLocal.z));

            float from = userAlong;
            float to = Mathf.Min(routeLength - 0.5f, userAlong + maxVisibleDistance);
            float spacing = evenSpacing
                ? Mathf.Max(0.1f, chevronsPerArrow * chevronGap * arrowScale)
                : Mathf.Max(0.3f, arrowSpacing);
            // Moving forward: every arrow advances toward the entrance and, after one spacing, takes the place
            // of the arrow ahead of it, so the motion loops seamlessly.
            float phase = Mathf.Repeat(Time.time * scrollSpeed, spacing);

            foreach (Arrow arrow in arrows.Values) arrow.wanted = false;

            if (to > from)
            {
                // Distances from the entrance, so arrows don't jump when the route start (the user) changes
                int kFirst = Mathf.Max(1, Mathf.CeilToInt((routeLength + phase - to) / spacing));
                for (int k = kFirst; ; k++)
                {
                    float along = routeLength - k * spacing + phase;
                    if (along < from) break;
                    SamplePoint(along, out Vector3 pos, out Vector3 dir);
                    Quaternion rot = ArrowRotation(dir);
                    if (!arrows.TryGetValue(k, out Arrow arrow))
                    {
                        arrow = TakeArrow();
                        arrow.go.transform.localPosition = pos;
                        arrow.go.transform.localRotation = rot;
                        arrows.Add(k, arrow);
                    }
                    arrow.targetPos = pos;
                    arrow.targetRot = rot;
                    arrow.wanted = true;
                }
            }

            // Move arrows straight to their spots; arrows no longer on the visible part are hidden at once
            removeKeys.Clear();
            foreach (KeyValuePair<int, Arrow> pair in arrows)
            {
                Arrow arrow = pair.Value;
                if (arrow.go == null) { removeKeys.Add(pair.Key); continue; }
                if (!arrow.wanted) { removeKeys.Add(pair.Key); continue; }
                Transform t = arrow.go.transform;
                t.localPosition = arrow.targetPos;
                t.localRotation = arrow.targetRot;
            }
            foreach (int key in removeKeys)
            {
                Arrow arrow = arrows[key];
                arrows.Remove(key);
                if (arrow.go != null)
                {
                    arrow.go.SetActive(false);
                    spare.Push(arrow);
                }
            }
        }

        private void HideArrows()
        {
            if (arrows.Count == 0) return;
            foreach (Arrow arrow in arrows.Values)
            {
                if (arrow.go == null) continue;
                arrow.go.SetActive(false);
                spare.Push(arrow);
            }
            arrows.Clear();
        }

        private Arrow TakeArrow()
        {
            Arrow arrow = null;
            while (spare.Count > 0 && (arrow == null || arrow.go == null)) arrow = spare.Pop();
            if (arrow == null || arrow.go == null)
            {
                GameObject go = SpawnArrow();
                arrow = new Arrow { go = go, baseScale = go.transform.localScale };
            }
            arrow.wanted = true;
            arrow.go.transform.localScale = arrow.baseScale * arrowScale;
            arrow.go.SetActive(true);
            return arrow;
        }

        // ------------------------------------------------------------------ chevron line

        /// <summary>
        /// Rebuilds the ribbon from the user's spot on the route to the entrance (or lineMaxLength ahead).
        /// V texture coordinates count from the entrance, so chevrons stay fixed on the ground.
        /// </summary>
        private void BuildLine()
        {
            Vector3 userLocal = mapRoot != null
                ? mapRoot.InverseTransformPoint(arCameraTransform.position)
                : arCameraTransform.position;
            float from = ProjectOnRoute(new Vector2(userLocal.x, userLocal.z));
            float to = Mathf.Min(routeLength, from + lineMaxLength);
            if (to - from < 0.05f)
            {
                if (lineGo != null) lineGo.SetActive(false);
                return;
            }

            linePts.Clear();
            lineAlong.Clear();
            SamplePoint(from, out Vector3 start, out _);
            linePts.Add(start);
            lineAlong.Add(from);
            for (int i = 1; i < route.Count - 1; i++)
            {
                if (cumulative[i] <= from + 0.01f) continue;
                if (cumulative[i] >= to - 0.01f) break;
                linePts.Add(route[i]);
                lineAlong.Add(cumulative[i]);
            }
            SamplePoint(to, out Vector3 end, out _);
            linePts.Add(end);
            lineAlong.Add(to);

            EnsureLineObject();
            verts.Clear();
            uvs.Clear();
            tris.Clear();
            float half = lineWidth * 0.5f;
            float len = Mathf.Max(0.05f, chevronLength);
            // Moving forward: shift the pattern toward the entrance over time (wrapped to keep precision)
            float scroll = Mathf.Repeat(Time.time * scrollSpeed, len);
            int n = linePts.Count;
            for (int i = 0; i < n; i++)
            {
                Vector2 dPrev = i > 0 ? Dir2(linePts[i - 1], linePts[i]) : Vector2.zero;
                Vector2 dNext = i < n - 1 ? Dir2(linePts[i], linePts[i + 1]) : Vector2.zero;
                Vector2 d = (dPrev + dNext).sqrMagnitude > 1e-6f ? (dPrev + dNext).normalized : (dNext.sqrMagnitude > 0f ? dNext : dPrev);
                Vector2 right = new Vector2(d.y, -d.x);
                float miter = 1f;
                if (dPrev.sqrMagnitude > 0f && dNext.sqrMagnitude > 0f)
                {
                    Vector2 rPrev = new Vector2(dPrev.y, -dPrev.x);
                    miter = Mathf.Clamp(1f / Mathf.Max(0.3f, Vector2.Dot(right, rPrev)), 1f, 2.5f);
                }
                Vector3 off = new Vector3(right.x, 0f, right.y) * (half * miter);
                Vector3 c = linePts[i];
                verts.Add(c - off);
                verts.Add(c + off);
                float v = (-(routeLength - lineAlong[i]) - scroll) / len;
                uvs.Add(new Vector2(0f, v));
                uvs.Add(new Vector2(1f, v));
                if (i > 0)
                {
                    int b = (i - 1) * 2;
                    tris.Add(b); tris.Add(b + 2); tris.Add(b + 3);
                    tris.Add(b); tris.Add(b + 3); tris.Add(b + 1);
                }
            }
            lineMesh.Clear();
            lineMesh.SetVertices(verts);
            lineMesh.SetUVs(0, uvs);
            lineMesh.SetTriangles(tris, 0);
            lineMesh.RecalculateBounds();
            if (!lineGo.activeSelf) lineGo.SetActive(true);
        }

        private static Vector2 Dir2(Vector3 a, Vector3 b)
        {
            Vector2 d = new Vector2(b.x - a.x, b.z - a.z);
            return d.sqrMagnitude > 1e-8f ? d.normalized : Vector2.zero;
        }

        private void EnsureLineObject()
        {
            if (lineGo != null) return;
            lineGo = new GameObject("AR_ChevronLine");
            lineGo.transform.SetParent(mapRoot != null ? mapRoot : transform, false);
            lineMesh = new Mesh { name = "ChevronLine" };
            lineMesh.MarkDynamic();
            lineGo.AddComponent<MeshFilter>().sharedMesh = lineMesh;
            MeshRenderer mr = lineGo.AddComponent<MeshRenderer>();
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            mr.sharedMaterial = GetLineMaterial();
        }

        private Material GetLineMaterial()
        {
            if (lineMatInstance != null) return lineMatInstance;
            if (lineMaterial != null)
            {
                lineMatInstance = new Material(lineMaterial);
            }
            else
            {
                // Sprites/Default is in Unity's "Always Included Shaders" by default: unlit, transparent, no culling
                Shader shader = Shader.Find("Sprites/Default");
                if (shader == null) shader = Shader.Find("Universal Render Pipeline/Unlit");
                lineMatInstance = new Material(shader);
                lineMatInstance.mainTexture = GetChevronTexture();
            }
            lineMatInstance.color = lineColor;
            return lineMatInstance;
        }

        /// <summary>A white "^" on transparent, pointing toward +V (forward along the route).</summary>
        private static Texture2D GetChevronTexture()
        {
            if (chevronTexture != null) return chevronTexture;
            const int size = 64;
            chevronTexture = new Texture2D(size, size, TextureFormat.RGBA32, true)
            {
                name = "ChevronTexture",
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Bilinear
            };
            Color32[] px = new Color32[size * size];
            const float apexY = 0.78f, slope = 0.95f, thickness = 0.2f, edge = 0.03f;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float u = (x + 0.5f) / size, v = (y + 0.5f) / size;
                    float dx = Mathf.Abs(u - 0.5f);
                    float armY = apexY - dx * slope;     // top edge of the chevron at this column
                    float below = armY - v;             // how far below the top edge
                    float a = 0f;
                    if (dx < 0.44f && below > -edge && below < thickness + edge)
                        a = Mathf.Clamp01(Mathf.Min(below + edge, thickness + edge - below) / edge)
                            * Mathf.Clamp01((0.44f - dx) / edge);
                    px[y * size + x] = new Color32(255, 255, 255, (byte)(a * 255f));
                }
            }
            chevronTexture.SetPixels32(px);
            chevronTexture.Apply(true, false);
            return chevronTexture;
        }

        /// <summary>Distance along the route (m) of the point closest to p.</summary>
        private float ProjectOnRoute(Vector2 p)
        {
            float best = float.PositiveInfinity, bestAlong = 0f;
            for (int i = 0; i < route.Count - 1; i++)
            {
                Vector2 a = new Vector2(route[i].x, route[i].z);
                Vector2 b = new Vector2(route[i + 1].x, route[i + 1].z);
                Vector2 ab = b - a;
                float t = ab.sqrMagnitude > 0f ? Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude) : 0f;
                float d = (p - (a + ab * t)).sqrMagnitude;
                if (d < best)
                {
                    best = d;
                    bestAlong = cumulative[i] + ab.magnitude * t;
                }
            }
            return bestAlong;
        }

        private void SamplePoint(float along, out Vector3 pos, out Vector3 dir)
        {
            int i = 0;
            while (i < route.Count - 2 && cumulative[i + 1] < along) i++;
            float segLen = cumulative[i + 1] - cumulative[i];
            float t = segLen > 0f ? Mathf.Clamp01((along - cumulative[i]) / segLen) : 0f;
            pos = Vector3.Lerp(route[i], route[i + 1], t);
            dir = route[i + 1] - route[i];
            dir.y = 0f;
        }

        private Quaternion ArrowRotation(Vector3 dir)
        {
            Quaternion look = dir.sqrMagnitude > 1e-6f ? Quaternion.LookRotation(dir.normalized, Vector3.up) : Quaternion.identity;
            return arrowPrefab != null ? look : look * Quaternion.Euler(90f, 0f, 0f);
        }

        private static float Flat(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x, dz = a.z - b.z;
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        private Vector3 PinPosition(Vector3 end) =>
            destinationPinPrefab != null ? end : end + Vector3.up * 0.8f;

        private GameObject SpawnArrow()
        {
            Transform parentTransform = mapRoot != null ? mapRoot : transform;

            if (arrowPrefab != null)
                return Instantiate(arrowPrefab, parentTransform);

            // Fallback primitive arrow if no prefab assigned (rotated in ArrowRotation)
            GameObject arrowFallback = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            arrowFallback.name = "AR_Arrow";
            arrowFallback.transform.SetParent(parentTransform, false);
            arrowFallback.transform.localScale = new Vector3(0.12f, 0.35f, 0.12f);

            Collider col = arrowFallback.GetComponent<Collider>();
            if (col != null)
                Destroy(col);

            return arrowFallback;
        }

        private GameObject SpawnDestinationPin(Vector3 localPos)
        {
            Transform parentTransform = mapRoot != null ? mapRoot : transform;

            if (destinationPinPrefab != null)
            {
                GameObject pin = Instantiate(destinationPinPrefab, parentTransform);
                pin.transform.localPosition = PinPosition(localPos);
                return pin;
            }

            // Fallback primitive pin
            GameObject pinFallback = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            pinFallback.name = "AR_DestinationPin";
            pinFallback.transform.SetParent(parentTransform, false);
            pinFallback.transform.localPosition = PinPosition(localPos);
            pinFallback.transform.localScale = new Vector3(0.4f, 0.4f, 0.4f);

            Collider col = pinFallback.GetComponent<Collider>();
            if (col != null)
                Destroy(col);

            return pinFallback;
        }
    }
}
