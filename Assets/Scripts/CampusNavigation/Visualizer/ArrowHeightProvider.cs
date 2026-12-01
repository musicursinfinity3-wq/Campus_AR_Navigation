using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;

namespace CampusNavigation.Visualizer
{
    /// <summary>
    /// Height of the route arrows (MapRoot-local y), from the camera plus ARCore's floor:
    ///   1. Expected floor = the phone's height minus a typical holding height (Phone Hold Height, ~1.35 m).
    ///      This follows the user onto platforms, ramps and stairs at once, and needs no detection.
    ///   2. A floor ARCore detects straight below the phone is used instead, but only if it is within Floor
    ///      Tolerance of the expected floor, so tables, bags and ledges under the phone are ignored.
    ///   3. No such floor: the expected floor from the camera is used (followed slowly, and not while the phone
    ///      points far down or is being lowered, so the arrows don't drop when the user looks at the screen).
    /// The user's slider offset (Admin > Arrow Height, and the slider while navigating) is added on top, so it
    /// also corrects for people who hold the phone higher or lower. The 3D model's ground is not used: the model is
    /// flat while the campus has slopes. Created on demand (no scene setup); finds the AR Plane Manager itself and
    /// adds an AR Raycast Manager next to it if there is none.
    /// </summary>
    public class ArrowHeightProvider : MonoBehaviour
    {
        private const string OffsetPrefKey = "CampusNav.ArrowHeightOffset";
        public const float MaxUserOffset = 0.5f;

        [Tooltip("Typical height of the phone above the floor while walking and looking at the screen (m).")]
        [SerializeField] private float phoneHoldHeight = 1.35f;

        [Tooltip("A detected floor is used only if it is within this distance (m) of the floor expected from the phone's height.")]
        [SerializeField] private float floorTolerance = 0.4f;

        [Tooltip("Seconds without a matching detected floor before the arrows use the camera estimate.")]
        [SerializeField] private float floorHoldSeconds = 1.5f;

        [Tooltip("Fastest the camera estimate may follow a change in height (m per second). Stairs and ramps are slower than this; " +
                 "quickly lowering the phone is faster, so it is mostly ignored.")]
        [SerializeField] private float cameraFollowSpeed = 0.5f;

        [Tooltip("The camera estimate is not updated while the phone points down more steeply than this (degrees below level), " +
                 "e.g. when the user lowers it to read the screen.")]
        [SerializeField] private float maxDownwardTilt = 55f;

        [Tooltip("How quickly the arrows follow a height change (higher = faster).")]
        [SerializeField] private float smoothing = 4f;

        private static ArrowHeightProvider instance;
        private static float? cachedOffset;

        private Transform mapRoot;
        private Transform cam;
        private ARRaycastManager raycaster;
        private ARPlaneManager planeManager;
        private readonly List<ARRaycastHit> hits = new List<ARRaycastHit>();
        private float current;            // smoothed floor height (MapRoot-local y), without the user offset
        private float cameraFloor;        // floor estimated from the phone's height (followed slowly)
        private bool cameraFloorReady;
        private float lastFloorY;
        private float lastFloorTime = -999f;
        private bool started;
        private bool warnedNoPlanes;
        private Vector3 lastRootPos;
        private Quaternion lastRootRot;

        /// <summary>The provider, created on first use.</summary>
        public static ArrowHeightProvider Instance
        {
            get
            {
                if (instance == null)
                {
                    instance = FindFirstObjectByType<ArrowHeightProvider>();
                    if (instance == null && Application.isPlaying)
                        instance = new GameObject("Arrow Height Provider").AddComponent<ArrowHeightProvider>();
                }
                return instance;
            }
        }

        /// <summary>Height (MapRoot-local y) to put the arrows at: floor + the user's offset.</summary>
        public static float RouteHeight => (instance != null ? instance.current : 0f) + UserOffset;

        /// <summary>Manual offset in metres (−0.5 to +0.5), saved on the phone.</summary>
        public static float UserOffset
        {
            get
            {
                if (!cachedOffset.HasValue) cachedOffset = PlayerPrefs.GetFloat(OffsetPrefKey, 0f);
                return cachedOffset.Value;
            }
            set
            {
                cachedOffset = Mathf.Clamp(value, -MaxUserOffset, MaxUserOffset);
                PlayerPrefs.SetFloat(OffsetPrefKey, cachedOffset.Value);
                PlayerPrefs.Save();
            }
        }

        /// <summary>True while a detected floor near the expected height was seen recently (arrows use it).</summary>
        public bool HasArFloor => Time.time - lastFloorTime < floorHoldSeconds;

        /// <summary>Last accepted detected floor (MapRoot-local y), for the Admin display.</summary>
        public float LastFloorY => lastFloorY;

        /// <summary>Floor estimated from the phone's height (MapRoot-local y), for the Admin display.</summary>
        public float CameraFloorEstimate => cameraFloor;

        /// <summary>False when the scene has no AR Plane Manager, or it is turned off.</summary>
        public bool PlaneDetectionAvailable => planeManager != null && planeManager.enabled && raycaster != null;

        private void Awake()
        {
            if (instance != null && instance != this) { Destroy(this); return; }
            instance = this;
        }

        private void OnDestroy()
        {
            if (instance == this) instance = null;
        }

        private void Start()
        {
            GameObject rootGo = GameObject.Find("MapRoot");
            if (rootGo != null) mapRoot = rootGo.transform;
            if (Camera.main != null) cam = Camera.main.transform;

            planeManager = FindFirstObjectByType<ARPlaneManager>(FindObjectsInactive.Include);
            if (planeManager != null)
            {
                raycaster = planeManager.GetComponent<ARRaycastManager>();
                if (raycaster == null) raycaster = FindFirstObjectByType<ARRaycastManager>();
                if (raycaster == null)
                {
                    raycaster = planeManager.gameObject.AddComponent<ARRaycastManager>();
                    Debug.Log("[ArrowHeightProvider] Added an AR Raycast Manager next to the AR Plane Manager.");
                }
            }
        }

        private void Update()
        {
            if (cam == null && Camera.main != null) cam = Camera.main.transform;
            if (mapRoot == null || cam == null) return;

            // 1. Floor expected from the phone's height. Followed at a limited speed, and frozen while the phone
            //    points far down (being lowered or looked at), so the arrows don't drop with the phone.
            // The map was just moved (QR scan, Turn sign): start the camera estimate afresh instead of slowly
            if (mapRoot.position != lastRootPos || mapRoot.rotation != lastRootRot)
            {
                lastRootPos = mapRoot.position;
                lastRootRot = mapRoot.rotation;
                cameraFloorReady = false;
                started = false;
                lastFloorTime = -999f;
            }

            float expected = mapRoot.InverseTransformPoint(cam.position).y - phoneHoldHeight;
            float downTilt = -Mathf.Asin(Mathf.Clamp(cam.forward.y, -1f, 1f)) * Mathf.Rad2Deg; // + = pointing down
            if (!cameraFloorReady)
            {
                cameraFloor = expected;
                cameraFloorReady = true;
            }
            else if (downTilt <= maxDownwardTilt)
            {
                cameraFloor = Mathf.MoveTowards(cameraFloor, expected, cameraFollowSpeed * Time.deltaTime);
            }

            // 2. A detected floor straight below the phone, near the expected floor (tables, bags, ledges ignored)
            if (PlaneDetectionAvailable)
            {
                if (raycaster.Raycast(new Ray(cam.position, Vector3.down), hits, TrackableType.PlaneWithinPolygon))
                {
                    // Of the surfaces near the expected floor, take the LOWEST: the floor is under bags, benches and
                    // ledges, never on top of them
                    bool found = false;
                    float lowest = float.MaxValue;
                    foreach (ARRaycastHit hit in hits)
                    {
                        if (Vector3.Dot(hit.pose.up, Vector3.up) < 0.9f) continue; // floors only
                        float localY = mapRoot.InverseTransformPoint(hit.pose.position).y;
                        if (Mathf.Abs(localY - cameraFloor) > floorTolerance) continue;
                        if (localY < lowest) { lowest = localY; found = true; }
                    }
                    if (found)
                    {
                        lastFloorY = lowest;
                        lastFloorTime = Time.time;
                    }
                }
            }
            else if (!warnedNoPlanes)
            {
                warnedNoPlanes = true;
                Debug.LogWarning("[ArrowHeightProvider] No enabled AR Plane Manager: arrows use the camera height only. " +
                                 "Turn on AR Plane Manager (Detection Mode: Horizontal) on XR Origin (AR Rig).");
            }

            // 3. Detected floor if recent, otherwise the camera estimate
            float target = HasArFloor ? lastFloorY : cameraFloor;
            if (!started)
            {
                current = target;
                started = true;
            }
            else
            {
                current = Mathf.Lerp(current, target, 1f - Mathf.Exp(-smoothing * Time.deltaTime));
            }
        }
    }
}
