using System;
using System.Collections.Generic;
using CampusNavigation.Data;
using CampusNavigation.Localization;
using CampusNavigation.Pathfinding;
using CampusNavigation.UI;
using CampusNavigation.Visualizer;
using UnityEngine;

namespace CampusNavigation.Navigation
{
    public class NavigationSessionManager : MonoBehaviour
    {
        /// <summary>Shown when a route is requested before any QR code scan.</summary>
        public const string NOT_SCANNED_ERROR = "Scan a campus QR code first to start navigation.";

        public static NavigationSessionManager Instance { get; private set; }

        [Header("References")]
        [SerializeField]
        private Transform arCameraTransform;

        [SerializeField]
        private ARRouteVisualizer visualizer;

        [SerializeField]
        private Transform mapRoot;

        [Header("Settings")]
        [Tooltip(
            "Maximum distance in meters between the user and the nearest walkable area of the campus model to begin navigation."
        )]
        [SerializeField]
        private float maxSnapRadius = 25.0f;

        [Tooltip("Keep following the same way while the user stays within this distance (m) of it; the line still starts at the camera.")]
        [SerializeField]
        [Min(0.5f)]
        private float rerouteDistance = 3f;

        [Tooltip("Switch to a different way only if it is at least this much (m) shorter, so two almost-equal ways don't flicker.")]
        [SerializeField]
        [Min(0f)]
        private float switchMargin = 1f;

        [Tooltip("How far (m) an entrance may be from the walkable area and still be routed to.")]
        [SerializeField]
        [Min(0.5f)]
        private float maxEntranceDistance = 5f;


        [Tooltip("For buildings with several entrances: how often (s) the other entrances are checked for a shorter way.")]
        [SerializeField]
        [Min(0.1f)]
        private float entranceCheckInterval = 0.5f;

        [Tooltip(
            "Distance in meters from the destination at which the user counts as arrived (the arrival card appears and navigation stops)."
        )]
        [SerializeField]
        [Min(0.5f)]
        private float arrivalRadius = 1.5f;

        public bool IsNavigating { get; private set; }

        /// <summary>
        /// True if the user is standing within the arrival radius of this node (ground distance in
        /// MapRoot-local space). Only meaningful once the map is aligned by a QR scan.
        /// </summary>
        public bool IsUserAt(CampusNode node)
        {
            if (node == null || arCameraTransform == null) return false;
            Vector3 userMapPos = mapRoot != null
                ? mapRoot.InverseTransformPoint(arCameraTransform.position)
                : arCameraTransform.position;
            // A building with several entrances counts as reached at any of them
            foreach (CampusNode entrance in EntrancesOf(node))
            {
                float dx = userMapPos.x - entrance.localPosition.x;
                float dz = userMapPos.z - entrance.localPosition.z;
                if (Mathf.Sqrt(dx * dx + dz * dz) <= arrivalRadius) return true;
            }
            return false;
        }

        /// <summary>
        /// True when both nodes are the same destination: the same node, or two entrances (Destination nodes)
        /// of one building, which share the same label (case-insensitive).
        /// </summary>
        public static bool SameDestination(CampusNode a, CampusNode b)
        {
            if (a == null || b == null) return false;
            if (a == b || a.id == b.id) return true;
            return a.nodeType == NodeType.Destination && b.nodeType == NodeType.Destination
                && !string.IsNullOrWhiteSpace(a.label)
                && string.Equals(a.label.Trim(), b.label?.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>All entrances of node's building (Destination nodes with the same label); just node if it has none.</summary>
        public static List<CampusNode> EntrancesOf(CampusNode node)
        {
            List<CampusNode> result = new List<CampusNode>();
            if (node == null) return result;
            List<CampusNode> nodes = MapDataManager.Instance?.CurrentMap?.nodes;
            if (nodes != null)
                foreach (CampusNode n in nodes)
                    if (SameDestination(node, n)) result.Add(n);
            if (result.Count == 0) result.Add(node);
            return result;
        }
        public CampusNode CurrentDestination { get; private set; }
        public float RemainingDistance { get; private set; }

        /// <summary>True if the last arrival came from the "I can see it" button rather than reaching the entrance.</summary>
        public bool LastArrivalWasTapped { get; private set; }

        /// <summary>Ground distance (m) from the user to the entrance at the last arrival (tapped or automatic).</summary>
        public float LastArrivalDistance { get; private set; }

        /// <summary>
        /// Route length (m) when navigation to the current destination began, for the banner's progress bar.
        /// Kept across a rescan or resume to the same destination so the bar doesn't jump back to empty.
        /// </summary>
        public float TotalRouteDistance { get; private set; }

        /// <summary>
        /// Horizontal distance (m) from the user to the nearest walkable point of the campus model at the last
        /// route update. NaN when not navigating. Read-only telemetry; does not affect navigation.
        /// </summary>
        public float DistanceToRoute { get; private set; } = float.NaN;

        /// <summary>Kept for the telemetry CSV: the live route always starts at the user, so this is 0.</summary>
        public int RouteSegmentIndex => 0;

        /// <summary>The current route from the user to the entrance (MapRoot-local, y = 0). Empty when not navigating.</summary>
        public IReadOnlyList<Vector3> CurrentRoute => activeRoute;

        public event Action<CampusNode> OnNavigationStarted;
        public event Action OnNavigationEnded;
        public event Action OnDestinationReached;
        public event Action<string> OnNavigationFailed;

        /// <summary>
        /// Raised after navigation was stopped by an AR tracking reset (InterruptNavigation). The
        /// destination is remembered so navigation can resume after the next QR scan.
        /// </summary>
        public event Action<CampusNode> OnNavigationInterrupted;

        /// <summary>Destination remembered by InterruptNavigation; null when nothing is waiting to resume.</summary>
        public string InterruptedDestinationId { get; private set; }

        /// <summary>Label of the remembered destination (for UI text).</summary>
        public string InterruptedDestinationLabel { get; private set; }

        public bool HasInterruptedNavigation => !string.IsNullOrEmpty(InterruptedDestinationId);

        private const string ScreenAwakeKey = "navigation";

        private readonly List<Vector3> activeRoute = new List<Vector3>();
        private readonly List<Vector3> plannedRoute = new List<Vector3>();
        private readonly List<Vector3> keptRoute = new List<Vector3>();   // the way being followed (corners)
        private readonly List<Vector3> fromCamera = new List<Vector3>();  // keptRoute joined to the camera
        private readonly List<Vector3> otherRoute = new List<Vector3>();  // route to another entrance (for comparing)
        private readonly List<CampusNode> entrances = new List<CampusNode>(); // all entrances of the destination building
        private float nextReplanWarningTime;
        private float nextEntranceCheckTime;

        // ---- Distance walked since the last QR scan (for the "scan the next sign" reminder)

        /// <summary>
        /// Metres the phone has moved over the ground since the last accepted QR scan (or since tracking was
        /// reset). AR tracking drifts with distance walked, so the UI asks for a rescan after a while.
        /// </summary>
        public float DistanceSinceScan { get; private set; }

        private const float WalkSampleInterval = 0.5f;
        private QRAnchorRelocalizer walkRelocalizer;
        private Vector3 lastWalkPos;
        private bool hasWalkPos;
        private float nextWalkSample;

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }
            Instance = this;
        }

        private void OnDestroy()
        {
            if (walkRelocalizer != null)
            {
                walkRelocalizer.OnAnchorScanAccepted -= OnScanForWalkDistance;
                walkRelocalizer.OnSessionReset -= ResetDistanceSinceScan;
                walkRelocalizer = null;
            }
            if (Instance != this)
                return;
            Instance = null;
            ScreenAwake.Release(ScreenAwakeKey);
        }

        private void OnScanForWalkDistance(string anchorNodeId) => ResetDistanceSinceScan();

        /// <summary>Starts counting the distance walked from zero (called on every accepted QR scan and tracking reset).</summary>
        public void ResetDistanceSinceScan()
        {
            DistanceSinceScan = 0f;
            hasWalkPos = false;
        }

        /// <summary>Adds the phone's movement over the ground, sampled twice a second, while the map is aligned.</summary>
        private void UpdateDistanceSinceScan()
        {
            if (walkRelocalizer == null && QRAnchorRelocalizer.Instance != null)
            {
                walkRelocalizer = QRAnchorRelocalizer.Instance;
                walkRelocalizer.OnAnchorScanAccepted += OnScanForWalkDistance;
                walkRelocalizer.OnSessionReset += ResetDistanceSinceScan;
            }
            if (Time.time < nextWalkSample || arCameraTransform == null) return;
            nextWalkSample = Time.time + WalkSampleInterval;

            if (walkRelocalizer == null || !walkRelocalizer.IsRelocalized)
            {
                hasWalkPos = false;
                return;
            }
            Vector3 p = arCameraTransform.position;
            p.y = 0f;
            if (hasWalkPos)
            {
                float d = Vector3.Distance(p, lastWalkPos);
                if (d > 0.05f && d < 10f) DistanceSinceScan += d; // ignore jitter and tracking jumps
            }
            lastWalkPos = p;
            hasWalkPos = true;
        }

        // ---- Route queries for the UI (turn hints, next sign)

        /// <summary>
        /// The next corner on the current route where the way bends by at least minTurnDegrees.
        /// distance = metres along the route from the user to that corner; angle = signed bend in degrees
        /// (positive = right, negative = left). False when there is no such corner before the entrance.
        /// </summary>
        public bool TryGetNextTurn(float minTurnDegrees, out float distance, out float angle, out Vector3 corner)
        {
            distance = 0f;
            angle = 0f;
            corner = Vector3.zero;
            if (!IsNavigating || activeRoute.Count < 3) return false;

            float along = 0f;
            for (int i = 1; i < activeRoute.Count - 1; i++)
            {
                Vector3 a = activeRoute[i - 1], b = activeRoute[i], c = activeRoute[i + 1];
                Vector3 inDir = new Vector3(b.x - a.x, 0f, b.z - a.z);
                Vector3 outDir = new Vector3(c.x - b.x, 0f, c.z - b.z);
                along += inDir.magnitude;
                if (inDir.sqrMagnitude < 0.01f || outDir.sqrMagnitude < 0.01f) continue;
                float bend = Vector3.SignedAngle(inDir, outDir, Vector3.up); // + = clockwise from above = right
                if (Mathf.Abs(bend) >= minTurnDegrees)
                {
                    distance = along;
                    angle = bend;
                    corner = b;
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// The first QR sign along the rest of the route: within maxOffRoute metres of the route and at least
        /// minAhead metres along it. alongRoute = metres along the route to where the sign is passed.
        /// </summary>
        public bool TryGetSignAhead(float maxOffRoute, float minAhead, out CampusNode sign, out float alongRoute)
        {
            sign = null;
            alongRoute = 0f;
            List<CampusNode> nodes = MapDataManager.Instance?.CurrentMap?.nodes;
            if (!IsNavigating || nodes == null || activeRoute.Count < 2) return false;

            float best = float.PositiveInfinity;
            foreach (CampusNode n in nodes)
            {
                if (n.nodeType != NodeType.QRAnchor) continue;
                Vector2 p = new Vector2(n.localPosition.x, n.localPosition.z);
                float along = 0f, bestOff = float.PositiveInfinity, bestAlong = 0f;
                for (int i = 0; i < activeRoute.Count - 1; i++)
                {
                    Vector2 a = new Vector2(activeRoute[i].x, activeRoute[i].z);
                    Vector2 b = new Vector2(activeRoute[i + 1].x, activeRoute[i + 1].z);
                    Vector2 ab = b - a;
                    float len = ab.magnitude;
                    float t = len > 0.001f ? Mathf.Clamp01(Vector2.Dot(p - a, ab) / (len * len)) : 0f;
                    float off = Vector2.Distance(p, a + ab * t);
                    if (off < bestOff) { bestOff = off; bestAlong = along + len * t; }
                    along += len;
                }
                if (bestOff <= maxOffRoute && bestAlong >= minAhead && bestAlong < best)
                {
                    best = bestAlong;
                    sign = n;
                    alongRoute = bestAlong;
                }
            }
            return sign != null;
        }

        /// <summary>The QR sign closest to the user (straight-line distance over the ground), or null.</summary>
        public CampusNode NearestSign(out float distance)
        {
            distance = float.PositiveInfinity;
            List<CampusNode> nodes = MapDataManager.Instance?.CurrentMap?.nodes;
            if (nodes == null || arCameraTransform == null) return null;
            Vector3 user = mapRoot != null ? mapRoot.InverseTransformPoint(arCameraTransform.position) : arCameraTransform.position;
            CampusNode nearest = null;
            foreach (CampusNode n in nodes)
            {
                if (n.nodeType != NodeType.QRAnchor) continue;
                float d = Vector2.Distance(new Vector2(user.x, user.z), new Vector2(n.localPosition.x, n.localPosition.z));
                if (d < distance) { distance = d; nearest = n; }
            }
            return nearest;
        }

        /// <summary>
        /// "I can see it": the user spotted the destination before reaching the arrival radius. Ends navigation as
        /// an arrival at the nearest entrance of the building (same events as a normal arrival, so the arrival card
        /// shows), and records it as tapped.
        /// </summary>
        public void FinishNow()
        {
            if (!IsNavigating || CurrentDestination == null) return;
            Vector3 userMapPos = arCameraTransform == null ? Vector3.zero
                : mapRoot != null ? mapRoot.InverseTransformPoint(arCameraTransform.position) : arCameraTransform.position;
            CampusNode nearest = CurrentDestination;
            float best = float.MaxValue;
            foreach (CampusNode entrance in entrances)
            {
                float d = Vector2.Distance(new Vector2(userMapPos.x, userMapPos.z),
                    new Vector2(entrance.localPosition.x, entrance.localPosition.z));
                if (d < best) { best = d; nearest = entrance; }
            }
            if (best == float.MaxValue)
                best = Vector2.Distance(new Vector2(userMapPos.x, userMapPos.z),
                    new Vector2(nearest.localPosition.x, nearest.localPosition.z));
            CurrentDestination = nearest;
            LastArrivalWasTapped = true;
            LastArrivalDistance = best;
            Debug.Log($"[NavigationSessionManager] Finished by the user at {best:F1} m from {CurrentDestination.label}.");
            OnDestinationReached?.Invoke();
            StopNavigation();
        }

        private void Start()
        {
            if (arCameraTransform == null && Camera.main != null)
                arCameraTransform = Camera.main.transform;

            if (visualizer == null)
                visualizer = ARRouteVisualizer.Instance;

            if (mapRoot == null)
            {
                GameObject rootGo = GameObject.Find("MapRoot");
                if (rootGo != null)
                    mapRoot = rootGo.transform;
            }
        }

        private void Update()
        {
            UpdateDistanceSinceScan();

            if (!IsNavigating || CurrentDestination == null || arCameraTransform == null)
                return;

            Vector3 userMapPos =
                mapRoot != null
                    ? mapRoot.InverseTransformPoint(arCameraTransform.position)
                    : arCameraTransform.position;
            // Arrival check: within arrivalRadius of any entrance of the building (adjustable in the Inspector)
            CampusNode arrivedAt = null;
            float arrivedDistance = 0f;
            foreach (CampusNode entrance in entrances)
            {
                float d = Vector2.Distance(new Vector2(userMapPos.x, userMapPos.z),
                    new Vector2(entrance.localPosition.x, entrance.localPosition.z));
                if (d <= arrivalRadius) { arrivedAt = entrance; arrivedDistance = d; break; }
            }
            if (arrivedAt != null)
            {
                CurrentDestination = arrivedAt;
                LastArrivalWasTapped = false;
                LastArrivalDistance = arrivedDistance;
                Debug.Log($"[NavigationSessionManager] Arrived at {CurrentDestination.label}!");
                OnDestinationReached?.Invoke();
                StopNavigation();
                return;
            }

            // Several entrances: now and then, check whether another entrance is clearly shorter and switch to it
            if (entrances.Count > 1 && Time.time >= nextEntranceCheckTime)
            {
                nextEntranceCheckTime = Time.time + entranceCheckInterval;
                CheckOtherEntrances(userMapPos);
            }
            Vector3 destPos = CurrentDestination.localPosition;

            // Live route: planned every frame from where the user stands. To stop two almost-equal ways from
            // flickering, the way already being followed is kept (joined straight to the camera) unless the user
            // left it, the straight join is blocked, or the new way is clearly shorter.
            if (NavMeshRoutePlanner.TryPlan(mapRoot, userMapPos, destPos, maxSnapRadius, maxEntranceDistance,
                    plannedRoute, out float length, out float offMesh, out string error))
            {
                bool useNew = keptRoute.Count < 2;
                float keptLength = 0f;
                if (!useNew)
                {
                    BuildFromCamera(userMapPos, out float offRoute, out keptLength);
                    useNew = offRoute > rerouteDistance
                        || length + switchMargin < keptLength
                        || (fromCamera.Count >= 2 && !NavMeshRoutePlanner.HasLineOfSight(mapRoot, fromCamera[0], fromCamera[1]));
                }

                if (useNew)
                {
                    keptRoute.Clear();
                    keptRoute.AddRange(plannedRoute);
                    activeRoute.Clear();
                    activeRoute.AddRange(plannedRoute);
                    RemainingDistance = length;
                }
                else
                {
                    activeRoute.Clear();
                    activeRoute.AddRange(fromCamera);
                    RemainingDistance = keptLength;
                }
                DistanceToRoute = offMesh;
                if (visualizer != null) visualizer.DisplayPath(activeRoute);
            }
            else if (Time.time >= nextReplanWarningTime)
            {
                // Keep showing the last good route; the user may just be briefly off the map
                nextReplanWarningTime = Time.time + 5f;
                Debug.LogWarning($"[NavigationSessionManager] Route update failed, keeping the last route: {error}");
            }
        }

        /// <summary>
        /// Plans to every other entrance of the building. Switches CurrentDestination to one whose way is
        /// shorter than the current remaining distance by more than switchMargin (so two doors don't flicker).
        /// </summary>
        private void CheckOtherEntrances(Vector3 userMapPos)
        {
            CampusNode best = null;
            float bestLength = RemainingDistance - switchMargin;
            foreach (CampusNode entrance in entrances)
            {
                if (entrance == CurrentDestination) continue;
                if (!NavMeshRoutePlanner.TryPlan(mapRoot, userMapPos, entrance.localPosition, maxSnapRadius,
                        maxEntranceDistance, otherRoute, out float length, out _, out _))
                    continue;
                if (length < bestLength) { bestLength = length; best = entrance; }
            }
            if (best == null) return;

            Debug.Log($"[NavigationSessionManager] Switching to a closer entrance of '{best.label}' ({best.id}, {bestLength:F0} m).");
            CurrentDestination = best;
            keptRoute.Clear(); // the per-frame update picks up the new way right away
        }

        /// <summary>
        /// fromCamera = the camera's ground point + the kept way's corners still ahead of the user.
        /// offRoute = how far the user is from the kept way; length = length of fromCamera.
        /// </summary>
        private void BuildFromCamera(Vector3 userLocal, out float offRoute, out float length)
        {
            Vector2 p = new Vector2(userLocal.x, userLocal.z);
            float best = float.PositiveInfinity;
            int bestSeg = 0;
            for (int i = 0; i < keptRoute.Count - 1; i++)
            {
                Vector2 a = new Vector2(keptRoute[i].x, keptRoute[i].z);
                Vector2 b = new Vector2(keptRoute[i + 1].x, keptRoute[i + 1].z);
                Vector2 ab = b - a;
                float t = ab.sqrMagnitude > 0f ? Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude) : 0f;
                float d = (p - (a + ab * t)).sqrMagnitude;
                if (d < best) { best = d; bestSeg = i; }
            }
            offRoute = Mathf.Sqrt(best);

            fromCamera.Clear();
            fromCamera.Add(new Vector3(userLocal.x, 0f, userLocal.z));
            for (int i = bestSeg + 1; i < keptRoute.Count; i++) fromCamera.Add(keptRoute[i]);
            if (fromCamera.Count < 2) fromCamera.Add(keptRoute[keptRoute.Count - 1]);

            // From the camera, go straight to the farthest corner that can be reached in a straight line,
            // so the kept way never keeps a bend that is no longer needed from where the user stands now.
            if (fromCamera.Count > 2)
            {
                int far = fromCamera.Count - 1;
                while (far > 1 && !NavMeshRoutePlanner.HasLineOfSight(mapRoot, fromCamera[0], fromCamera[far])) far--;
                if (far > 1) fromCamera.RemoveRange(1, far - 1);
            }

            length = 0f;
            for (int i = 0; i < fromCamera.Count - 1; i++)
                length += Vector2.Distance(new Vector2(fromCamera[i].x, fromCamera[i].z), new Vector2(fromCamera[i + 1].x, fromCamera[i + 1].z));
        }

        /// <summary>
        /// Starts navigation to a specific destination node by ID.
        /// </summary>
        public bool StartNavigation(string destinationNodeId)
        {
            if (visualizer == null)
                visualizer = ARRouteVisualizer.Instance;
            if (arCameraTransform == null && Camera.main != null)
                arCameraTransform = Camera.main.transform;

            if (visualizer == null || arCameraTransform == null)
            {
                string error = "Missing navigation components.";
                Debug.LogError($"[NavigationSessionManager] {error}");
                OnNavigationFailed?.Invoke(error);
                return false;
            }

            // AR navigation requires a QR sign scan (precise position + heading), on the phone and in the
            // Editor (use the QR Debug Menu's Simulate Scan there). There is no GPS or compass fallback.
            bool isRelocalized = QRAnchorRelocalizer.Instance != null && QRAnchorRelocalizer.Instance.IsRelocalized;

            if (!isRelocalized)
            {
                const string error = NOT_SCANNED_ERROR;
                Debug.LogWarning($"[NavigationSessionManager] {error}");
                OnNavigationFailed?.Invoke(error);
                return false;
            }

            CampusNode destination = MapDataManager.Instance?.CurrentMap?.nodes?.Find(n => n.id == destinationNodeId);
            if (destination == null)
            {
                string error = "This destination is not in the campus map.";
                Debug.LogWarning($"[NavigationSessionManager] {error} (id '{destinationNodeId}')");
                OnNavigationFailed?.Invoke(error);
                return false;
            }

            // Convert World Camera position to MapRoot Local position
            Vector3 userLocalPos =
                mapRoot != null
                    ? mapRoot.InverseTransformPoint(arCameraTransform.position)
                    : arCameraTransform.position;

            // A building may have several entrances (same label): route to the one with the shortest way
            List<CampusNode> group = EntrancesOf(destination);
            CampusNode chosen = null;
            float routeLength = float.PositiveInfinity, offMesh = 0f;
            string planError = null;
            foreach (CampusNode entrance in group)
            {
                if (!NavMeshRoutePlanner.TryPlan(mapRoot, userLocalPos, entrance.localPosition, maxSnapRadius,
                        maxEntranceDistance, otherRoute, out float len, out float off, out string err))
                {
                    if (planError == null) planError = err;
                    continue;
                }
                if (len < routeLength)
                {
                    routeLength = len; offMesh = off; chosen = entrance;
                    plannedRoute.Clear();
                    plannedRoute.AddRange(otherRoute);
                }
            }
            if (chosen == null)
            {
                Debug.LogWarning($"[NavigationSessionManager] {planError}");
                OnNavigationFailed?.Invoke(planError);
                return false;
            }

            // Route length from the user along the path, for the progress bar
            CampusNode interrupted = string.IsNullOrEmpty(InterruptedDestinationId) ? null
                : MapDataManager.Instance?.CurrentMap?.nodes?.Find(n => n.id == InterruptedDestinationId);
            bool sameTrip = (IsNavigating && SameDestination(CurrentDestination, destination))
                || SameDestination(interrupted, destination);
            TotalRouteDistance = sameTrip && TotalRouteDistance > 0f
                ? Mathf.Max(TotalRouteDistance, routeLength)
                : routeLength;
            RemainingDistance = routeLength;
            DistanceToRoute = offMesh;
            activeRoute.Clear();
            activeRoute.AddRange(plannedRoute);
            keptRoute.Clear();
            keptRoute.AddRange(plannedRoute);

            entrances.Clear();
            entrances.AddRange(group);
            nextEntranceCheckTime = Time.time + entranceCheckInterval;
            CurrentDestination = chosen;
            IsNavigating = true;
            ClearInterruptedNavigation();
            ScreenAwake.Acquire(ScreenAwakeKey);

            // 3D arrows from the user to the entrance
            visualizer.DisplayPath(activeRoute);

            Debug.Log(
                $"[NavigationSessionManager] Navigation started to '{CurrentDestination.label}'. Route {routeLength:F0} m, {activeRoute.Count} points."
            );
            OnNavigationStarted?.Invoke(CurrentDestination);
            return true;
        }

        /// <summary>
        /// Cancels current navigation and clears AR arrows.
        /// </summary>
        public void StopNavigation()
        {
            DistanceToRoute = float.NaN;
            if (!IsNavigating)
                return;

            IsNavigating = false;
            CurrentDestination = null;
            activeRoute.Clear();
            keptRoute.Clear();
            entrances.Clear();
            ScreenAwake.Release(ScreenAwakeKey);

            if (visualizer != null)
            {
                visualizer.ClearActiveRoute();
            }

            Debug.Log("[NavigationSessionManager] Navigation stopped.");
            OnNavigationEnded?.Invoke();
        }

        /// <summary>
        /// Stops navigation because AR tracking was reset (tracking lost, or the app returned from the
        /// background). The map alignment is no longer valid, so the arrows are cleared, but the
        /// destination is remembered so the UI can resume after the next QR scan.
        /// When not navigating, this just clears any stale state (same as StopNavigation).
        /// </summary>
        public void InterruptNavigation()
        {
            if (!IsNavigating || CurrentDestination == null)
            {
                StopNavigation();
                return;
            }

            CampusNode destination = CurrentDestination;
            InterruptedDestinationId = destination.id;
            InterruptedDestinationLabel = string.IsNullOrEmpty(destination.label) ? destination.id : destination.label;

            Debug.Log($"[NavigationSessionManager] Navigation interrupted (AR tracking reset). Will resume to '{InterruptedDestinationLabel}' after a QR scan.");
            StopNavigation();
            OnNavigationInterrupted?.Invoke(destination);
        }

        /// <summary>Forgets the destination remembered by InterruptNavigation.</summary>
        public void ClearInterruptedNavigation()
        {
            InterruptedDestinationId = null;
            InterruptedDestinationLabel = null;
        }
    }
}
