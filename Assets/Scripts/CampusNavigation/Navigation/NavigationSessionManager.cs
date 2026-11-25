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
        private AStarPathfinder pathfinder;

        [SerializeField]
        private ARRouteVisualizer visualizer;

        [SerializeField]
        private Transform mapRoot;

        [Header("Settings")]
        [Tooltip(
            "Maximum allowed distance in meters between user and nearest node to begin navigation."
        )]
        [SerializeField]
        private float maxSnapRadius = 25.0f;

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
            float dx = userMapPos.x - node.localPosition.x;
            float dz = userMapPos.z - node.localPosition.z;
            return Mathf.Sqrt(dx * dx + dz * dz) <= arrivalRadius;
        }
        public CampusNode CurrentDestination { get; private set; }
        public float RemainingDistance { get; private set; }

        /// <summary>
        /// Route length (m) when navigation to the current destination began, for the banner's progress bar.
        /// Kept across a rescan or resume to the same destination so the bar doesn't jump back to empty.
        /// </summary>
        public float TotalRouteDistance { get; private set; }

        /// <summary>
        /// Horizontal distance (m) from the user to the nearest point on the active route,
        /// in MapRoot local space. NaN when not navigating. Read-only telemetry; does not affect navigation.
        /// </summary>
        public float DistanceToRoute { get; private set; } = float.NaN;

        /// <summary>Index of the route segment the user is currently on (0 when not navigating).</summary>
        public int RouteSegmentIndex => routeSegmentIndex;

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

        private List<CampusNode> activeRoute;
        private int routeSegmentIndex;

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
            if (Instance != this)
                return;
            Instance = null;
            ScreenAwake.Release(ScreenAwakeKey);
        }

        private void Start()
        {
            if (arCameraTransform == null && Camera.main != null)
                arCameraTransform = Camera.main.transform;

            if (pathfinder == null)
                pathfinder = AStarPathfinder.Instance;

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
            if (
                !IsNavigating
                || activeRoute == null
                || activeRoute.Count == 0
                || arCameraTransform == null
            )
                return;

            // Calculate distance in MapRoot local space
            Vector3 userMapPos =
                mapRoot != null
                    ? mapRoot.InverseTransformPoint(arCameraTransform.position)
                    : arCameraTransform.position;

            Vector3 destPos = CurrentDestination.localPosition;

            Vector2 userPos = new Vector2(userMapPos.x, userMapPos.z);
            float distanceToDestination = Vector2.Distance(userPos, new Vector2(destPos.x, destPos.z));

            if (activeRoute.Count < 2)
            {
                RemainingDistance = distanceToDestination;
                DistanceToRoute = distanceToDestination;
            }
            else
            {
                int bestSegmentIndex = routeSegmentIndex;
                Vector2 bestProjection = userPos;
                float closestDistanceSquared = float.PositiveInfinity;
                int lastCandidate = Mathf.Min(routeSegmentIndex + 2, activeRoute.Count - 2);

                for (int i = routeSegmentIndex; i <= lastCandidate; i++)
                {
                    Vector3 startPos = activeRoute[i].localPosition;
                    Vector3 endPos = activeRoute[i + 1].localPosition;
                    Vector2 start = new Vector2(startPos.x, startPos.z);
                    Vector2 end = new Vector2(endPos.x, endPos.z);
                    Vector2 segment = end - start;
                    float t = segment.sqrMagnitude > 0f
                        ? Mathf.Clamp01(Vector2.Dot(userPos - start, segment) / segment.sqrMagnitude)
                        : 0f;
                    Vector2 projection = start + t * segment;
                    float distanceSquared = (userPos - projection).sqrMagnitude;

                    if (distanceSquared < closestDistanceSquared)
                    {
                        closestDistanceSquared = distanceSquared;
                        bestSegmentIndex = i;
                        bestProjection = projection;
                    }
                }

                routeSegmentIndex = bestSegmentIndex;
                DistanceToRoute = Mathf.Sqrt(closestDistanceSquared);
                Vector3 segmentEnd = activeRoute[routeSegmentIndex + 1].localPosition;
                RemainingDistance = Mathf.Sqrt(closestDistanceSquared)
                    + Vector2.Distance(bestProjection, new Vector2(segmentEnd.x, segmentEnd.z));

                for (int i = routeSegmentIndex + 1; i < activeRoute.Count - 1; i++)
                {
                    Vector3 startPos = activeRoute[i].localPosition;
                    Vector3 endPos = activeRoute[i + 1].localPosition;
                    RemainingDistance += Vector2.Distance(
                        new Vector2(startPos.x, startPos.z), new Vector2(endPos.x, endPos.z));
                }
            }

            // Arrival check: within arrivalRadius of the final destination (adjustable in the Inspector)
            if (distanceToDestination <= arrivalRadius)
            {
                Debug.Log($"[NavigationSessionManager] Arrived at {CurrentDestination.label}!");
                OnDestinationReached?.Invoke();
                StopNavigation();
            }
        }

        /// <summary>
        /// Starts navigation to a specific destination node by ID.
        /// </summary>
        public bool StartNavigation(string destinationNodeId)
        {
            if (pathfinder == null)
                pathfinder = AStarPathfinder.Instance;
            if (visualizer == null)
                visualizer = ARRouteVisualizer.Instance;
            if (arCameraTransform == null && Camera.main != null)
                arCameraTransform = Camera.main.transform;

            if (pathfinder == null || visualizer == null || arCameraTransform == null)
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

            // Convert World Camera position to MapRoot Local position
            Vector3 userLocalPos =
                mapRoot != null
                    ? mapRoot.InverseTransformPoint(arCameraTransform.position)
                    : arCameraTransform.position;

            // 2. Find the closest node using the converted local position
            // Now pass the LOCAL position to the pathfinder
            CampusNode nearest = pathfinder.FindNearestNode(userLocalPos);
            if (nearest == null)
            {
                string error = "No campus paths found. Please record or load a campus map first.";
                Debug.LogWarning($"[NavigationSessionManager] {error}");
                OnNavigationFailed?.Invoke(error);
                return false;
            }

            // 3. Distance check in unified local space
            float distToStart = Vector2.Distance(
                new Vector2(userLocalPos.x, userLocalPos.z),
                new Vector2(nearest.localPosition.x, nearest.localPosition.z));
            if (distToStart > maxSnapRadius)
            {
                string error =
                    $"You are {distToStart:F0}m away from the nearest campus path. Please walk towards the campus entrance or scan a directory QR code.";
                Debug.LogWarning($"[NavigationSessionManager] {error}");
                OnNavigationFailed?.Invoke(error);
                return false;
            }

            // 2. Compute shortest route via A*
            activeRoute = pathfinder.FindPath(nearest.id, destinationNodeId);
            routeSegmentIndex = 0;
            if (activeRoute == null || activeRoute.Count == 0)
            {
                string error = $"No connected path found to destination.";
                Debug.LogWarning($"[NavigationSessionManager] {error}");
                OnNavigationFailed?.Invoke(error);
                return false;
            }

            // Route length from the user along the path, for the progress bar
            CampusNode routeEnd = activeRoute[activeRoute.Count - 1];
            bool sameTrip = (IsNavigating && CurrentDestination != null && CurrentDestination.id == routeEnd.id)
                || InterruptedDestinationId == routeEnd.id;
            float routeLength = Vector2.Distance(
                new Vector2(userLocalPos.x, userLocalPos.z),
                new Vector2(activeRoute[0].localPosition.x, activeRoute[0].localPosition.z));
            for (int i = 0; i < activeRoute.Count - 1; i++)
            {
                Vector3 a = activeRoute[i].localPosition;
                Vector3 b = activeRoute[i + 1].localPosition;
                routeLength += Vector2.Distance(new Vector2(a.x, a.z), new Vector2(b.x, b.z));
            }
            TotalRouteDistance = sameTrip && TotalRouteDistance > 0f
                ? Mathf.Max(TotalRouteDistance, routeLength)
                : routeLength;
            RemainingDistance = routeLength;

            CurrentDestination = routeEnd;
            IsNavigating = true;
            ClearInterruptedNavigation();
            ScreenAwake.Acquire(ScreenAwakeKey);

            // 3. Display 3D arrows in AR
            visualizer.DisplayRoute(activeRoute);

            Debug.Log(
                $"[NavigationSessionManager] Navigation started to '{CurrentDestination.label}'. Waypoints: {activeRoute.Count}"
            );
            OnNavigationStarted?.Invoke(CurrentDestination);
            return true;
        }

        /// <summary>
        /// Cancels current navigation and clears AR arrows.
        /// </summary>
        public void StopNavigation()
        {
            routeSegmentIndex = 0;
            DistanceToRoute = float.NaN;
            if (!IsNavigating)
                return;

            IsNavigating = false;
            CurrentDestination = null;
            activeRoute = null;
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
