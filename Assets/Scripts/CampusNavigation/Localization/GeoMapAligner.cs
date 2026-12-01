using System;
using System.Collections;
using CampusNavigation.Admin;
using CampusNavigation.Data;
using CampusNavigation.Navigation;
using CampusNavigation.Visualizer;
using NianticSpatial.NSDK.AR.VPS2;
using NianticSpatial.NSDK.AR.XRSubsystems;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.XR.ARFoundation;
#if UNITY_ANDROID
using UnityEngine.Android;
#endif

namespace CampusNavigation.Localization
{
    /// <summary>
    /// Places the campus (MapRoot: model, routes, arrows) in the real world from the phone's geolocation.
    /// Positioning comes from Niantic Spatial SDK 4.x VPS2: GPS + compass + AR tracking, plus camera images sent to
    /// the cloud ("universal localization") for a better position and heading. No QR codes or markers.
    ///
    /// - First alignment (warm-up gate): waits until accuracy and heading are good and stay good for a few seconds.
    /// - Self-correction: afterwards MapRoot is moved slowly toward each newer estimate (capped speed, tiny changes
    ///   ignored), and corrections freeze while the signal is poor (AR tracking keeps the arrows in place).
    /// - Building occlusion only while the position is precise, so a few metres of error can't hide arrows that are
    ///   really on the walkway.
    /// - AR session reset (tracking lost, app resumed): alignment is cleared, navigation is interrupted and resumes
    ///   automatically after the next alignment.
    /// MapRoot metres follow the Editor importer: x = east, z = north, from the origin stored in campus_map.json.
    /// </summary>
    public class GeoMapAligner : MonoBehaviour
    {
        private const double MetresPerDegreeLat = 110540.0;          // same as OsmCampusImporter / GoogleEarthKml
        private const double MetresPerDegreeLonAtEquator = 111320.0;

        public static GeoMapAligner Instance { get; private set; }

        [Header("References")]
        [Tooltip("Parent of the campus model, routes and arrows. Found by name (MapRoot) if empty.")]
        [SerializeField] private Transform mapRoot;
        [Tooltip("The ARVps2Manager on the XR Origin. Found automatically if empty.")]
        [SerializeField] private ARVps2Manager vps2;

        [Header("First alignment (warm-up gate)")]
        [Tooltip("Horizontal accuracy (m) needed for the first alignment.")]
        [SerializeField] private float firstAlignMaxAccuracy = 5f;
        [Tooltip("Heading accuracy (degrees) needed for the first alignment.")]
        [SerializeField] private float firstAlignMaxHeadingError = 10f;
        [Tooltip("Both must hold this long (s) before aligning.")]
        [SerializeField] private float stableSeconds = 3f;
        [Tooltip("After this many seconds of waiting, accept the relaxed limits below (better than never starting).")]
        [SerializeField] private float relaxAfterSeconds = 45f;
        [SerializeField] private float relaxedMaxAccuracy = 8f;
        [SerializeField] private float relaxedMaxHeadingError = 20f;

        [Header("Self-correction")]
        [Tooltip("Corrections only use estimates at least this accurate (m). Worse = freeze (weak signal).")]
        [SerializeField] private float correctionMaxAccuracy = 8f;
        [SerializeField] private float correctionMaxHeadingError = 20f;
        [Tooltip("How often (s) a new target is computed.")]
        [SerializeField] private float correctionInterval = 1f;
        [Tooltip("Differences smaller than this are ignored (m / degrees), so arrows don't shimmer.")]
        [SerializeField] private float ignoreBelowMeters = 0.3f;
        [SerializeField] private float ignoreBelowDegrees = 1f;
        [Tooltip("Maximum correction speed: metres and degrees per second (slow = no visible jumps).")]
        [SerializeField] private float maxMoveMetersPerSecond = 0.5f;
        [SerializeField] private float maxTurnDegreesPerSecond = 2f;
        [Tooltip("Seconds of poor accuracy before the weak-signal note shows.")]
        [SerializeField] private float weakSignalNoteAfterSeconds = 30f;

        [Header("Ground height")]
        [Tooltip("MapRoot's ground (y = 0) is put this far below the camera. Arrow height is set separately by ArrowHeightProvider.")]
        [SerializeField] private float groundBelowCamera = 1.4f;

        [Header("Occlusion")]
        [Tooltip("Buildings hide arrows only while the horizontal accuracy is at least this good (m).")]
        [SerializeField] private float occlusionMaxAccuracy = 2f;

        [Header("Debug")]
        [SerializeField] private bool verboseLogging = true;

        // ---- state for other scripts
        public Transform MapRoot => mapRoot;
        public bool IsAligned { get; private set; }
        public bool HasPosition { get; private set; }
        public double Latitude { get; private set; }
        public double Longitude { get; private set; }
        public float HorizontalAccuracy { get; private set; } = -1f;
        public float HeadingAccuracy { get; private set; } = -1f;
        public bool IsWeakSignal { get; private set; }
        public string StatusTitle { get; private set; } = "Finding your position…";
        public string StatusBody { get; private set; } = "Walk a few steps and slowly look around with the camera.";

        /// <summary>The map was aligned (first time after a start or reset), or AnnounceIfAligned was called.</summary>
        public event Action OnAligned;

        /// <summary>The AR session was reset (tracking lost, app resumed): the alignment is gone.</summary>
        public event Action OnSessionReset;

        private AdminUIController admin;
        private float nextAdminSearch;
        private XROrigin origin;
        private Camera cam;

        private float startTime;
        private float goodSince = -1f;
        private float poorSince = -1f;
        private float nextCorrection;
        private bool hasCorrectionTarget;
        private Vector3 correctionTargetPos;
        private Quaternion correctionTargetRot;
        private bool occlusionOn = true;
        private ARSessionState previousSessionState = ARSessionState.None;

        // Location permission: asked after the camera prompt (Android shows one prompt at a time), and GPS/NSDK are
        // (re)started only once it is granted.
        private bool locationAllowed;
        private bool locationDenied;
        private bool askingLocation;

        // ------------------------------------------------------------------ lifecycle

        private void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(this); return; }
            Instance = this;
        }

        private void Start()
        {
            startTime = Time.time;
            if (mapRoot == null)
            {
                GameObject rootGo = GameObject.Find("MapRoot");
                if (rootGo != null) mapRoot = rootGo.transform;
            }
            if (vps2 == null) vps2 = FindFirstObjectByType<ARVps2Manager>();
            origin = FindFirstObjectByType<XROrigin>();

            if (mapRoot == null) Debug.LogWarning("[GeoMapAligner] No MapRoot found.");
            if (vps2 == null) Debug.LogWarning("[GeoMapAligner] No ARVps2Manager in the scene: add AR Vps2 Manager to the XR Origin.");

            ARSession.stateChanged += OnARSessionStateChanged;
            StartCoroutine(LocationPermissionFlow());
        }

        // ------------------------------------------------------------------ location permission

        /// <summary>
        /// Waits for the camera prompt (ARCore asks for it at start) to be answered, then asks for location. If the
        /// permission was already given, GPS starts at once.
        /// </summary>
        private IEnumerator LocationPermissionFlow()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (Permission.HasUserAuthorizedPermission(Permission.FineLocation))
            {
                OnLocationGranted(false);
                yield break;
            }
            // Camera prompt first (up to 20 s), then a short pause so the two dialogs don't collide
            float waited = 0f;
            while (!Permission.HasUserAuthorizedPermission(Permission.Camera) && waited < 20f)
            {
                waited += Time.unscaledDeltaTime;
                yield return null;
            }
            yield return new WaitForSecondsRealtime(0.5f);
            AskForLocation();
#else
            OnLocationGranted(false);
            yield break;
#endif
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private void AskForLocation()
        {
            if (askingLocation || locationAllowed) return;
            if (Permission.HasUserAuthorizedPermission(Permission.FineLocation)) { OnLocationGranted(true); return; }
            askingLocation = true;
            var callbacks = new PermissionCallbacks();
            callbacks.PermissionGranted += _ => { askingLocation = false; OnLocationGranted(true); };
            callbacks.PermissionDenied += _ =>
            {
                askingLocation = false;
                locationDenied = true;
                if (verboseLogging) Debug.LogWarning("[GeoMapAligner] Location permission denied.");
            };
            Permission.RequestUserPermission(Permission.FineLocation, callbacks);
        }
#endif

        /// <summary>
        /// Starts GPS and the compass. restartPositioning: the permission was given after NSDK started, so its
        /// positioning is restarted (it may not pick up a permission granted later).
        /// </summary>
        private void OnLocationGranted(bool restartPositioning)
        {
            if (locationAllowed) return;
            locationAllowed = true;
            locationDenied = false;
            Input.location.Start(1f, 0.5f);
            Input.compass.enabled = true;
            if (restartPositioning && vps2 != null && vps2.enabled)
            {
                vps2.enabled = false;
                vps2.enabled = true;
            }
            if (verboseLogging) Debug.Log($"[GeoMapAligner] Location allowed; GPS started{(restartPositioning ? ", VPS2 restarted" : "")}.");
        }

        private void OnDestroy()
        {
            ARSession.stateChanged -= OnARSessionStateChanged;
            if (Instance == this) Instance = null;
        }

        private void OnARSessionStateChanged(ARSessionStateChangedEventArgs args)
        {
            // Tracking restarted (e.g. app back from background): the AR coordinates changed, so the map is no
            // longer in the right place.
            if (previousSessionState == ARSessionState.SessionTracking && args.state == ARSessionState.SessionInitializing)
                PerformSessionReset("AR session SessionTracking -> SessionInitializing");

            if (args.state == ARSessionState.None || args.state == ARSessionState.Unsupported
                || args.state == ARSessionState.NeedsInstall || args.state == ARSessionState.CheckingAvailability)
                ResetAlignment();

            previousSessionState = args.state;
        }

        private void OnApplicationPause(bool paused)
        {
            if (paused) return;
            PerformSessionReset("Application resumed from background");
#if UNITY_ANDROID && !UNITY_EDITOR
            // Back from the system Settings: the person may have turned location on there
            if (!locationAllowed && Permission.HasUserAuthorizedPermission(Permission.FineLocation)) OnLocationGranted(true);
#endif
        }

        private void PerformSessionReset(string reason)
        {
            if (verboseLogging) Debug.Log($"[GeoMapAligner] Session reset: {reason}");
            ResetAlignment();
            // Remember the destination: navigation resumes after the next alignment
            NavigationSessionManager.Instance?.InterruptNavigation();
            OnSessionReset?.Invoke();
        }

        /// <summary>Forgets the alignment; the warm-up gate runs again.</summary>
        public void ResetAlignment()
        {
            IsAligned = false;
            hasCorrectionTarget = false;
            goodSince = -1f;
            startTime = Time.time;
        }

        /// <summary>
        /// Called when a screen that waits for the position opens: if the map is already aligned, raise OnAligned
        /// again so the screen moves on (same as a fresh alignment).
        /// </summary>
        public void AnnounceIfAligned()
        {
            if (IsAligned) OnAligned?.Invoke();
        }

        private void Update()
        {
            if (cam == null) cam = Camera.main;
            if (mapRoot == null || cam == null || vps2 == null) return;

            if (admin == null && Time.time >= nextAdminSearch)
            {
                admin = FindFirstObjectByType<AdminUIController>(FindObjectsInactive.Include);
                nextAdminSearch = Time.time + 5f;
            }
            bool adminOpen = admin != null && admin.IsAdminPanelActive;

            ReadGeolocation(out XRVps2Geolocation geo);

            if (!IsAligned) TryFirstAlignment(geo);
            else UpdateSelfCorrection(geo);

            ApplyCorrectionStep();
            UpdateOcclusion(adminOpen);
            UpdateStatusText();
        }

        // ------------------------------------------------------------------ reading VPS2

        private void ReadGeolocation(out XRVps2Geolocation geo)
        {
            HasPosition = vps2.TryGetDeviceGeolocation(out geo) && geo.TrackingState != Vps2TrackingState.Unavailable;
            HorizontalAccuracy = HasPosition ? geo.HorizontalAccuracy : -1f;
            HeadingAccuracy = HasPosition ? geo.HeadingAccuracy : -1f;
            if (HasPosition)
            {
                Latitude = geo.Geolocation.Latitude;
                Longitude = geo.Geolocation.Longitude;
            }
        }

        private static bool Within(float value, float limit) => value > 0f && value <= limit;

        // ------------------------------------------------------------------ first alignment

        private void TryFirstAlignment(XRVps2Geolocation geo)
        {
            bool relaxed = Time.time - startTime > relaxAfterSeconds;
            float maxAcc = relaxed ? relaxedMaxAccuracy : firstAlignMaxAccuracy;
            float maxHead = relaxed ? relaxedMaxHeadingError : firstAlignMaxHeadingError;

            bool good = HasPosition && Within(geo.HorizontalAccuracy, maxAcc) && Within(geo.HeadingAccuracy, maxHead);
            if (!good) { goodSince = -1f; return; }
            if (goodSince < 0f) goodSince = Time.time;
            if (Time.time - goodSince < stableSeconds) return;

            if (!TryComputeTarget(geo, out Vector3 pos, out Quaternion rot)) return;
            mapRoot.SetPositionAndRotation(pos, rot);
            IsAligned = true;
            goodSince = -1f;
            nextCorrection = Time.time + correctionInterval;
            if (verboseLogging)
                Debug.Log($"[GeoMapAligner] Map aligned: ±{geo.HorizontalAccuracy:F1} m, heading ±{geo.HeadingAccuracy:F0}° " +
                          $"({(relaxed ? "relaxed" : "normal")} limits). MapRoot {mapRoot.position}, yaw {mapRoot.eulerAngles.y:F1}°");
            OnAligned?.Invoke();
        }

        // ------------------------------------------------------------------ self-correction

        private void UpdateSelfCorrection(XRVps2Geolocation geo)
        {
            bool usable = HasPosition && Within(geo.HorizontalAccuracy, correctionMaxAccuracy)
                                      && Within(geo.HeadingAccuracy, correctionMaxHeadingError);
            if (!usable)
            {
                // Weak signal: freeze (AR tracking keeps the arrows in place meanwhile)
                hasCorrectionTarget = false;
                if (poorSince < 0f) poorSince = Time.time;
                IsWeakSignal = Time.time - poorSince > weakSignalNoteAfterSeconds;
                return;
            }
            poorSince = -1f;
            IsWeakSignal = false;

            if (Time.time < nextCorrection) return;
            nextCorrection = Time.time + correctionInterval;

            if (!TryComputeTarget(geo, out Vector3 pos, out Quaternion rot)) return;
            Vector3 d = pos - mapRoot.position; d.y = 0f;
            float yawDiff = Mathf.Abs(Mathf.DeltaAngle(mapRoot.eulerAngles.y, rot.eulerAngles.y));
            if (d.magnitude < ignoreBelowMeters && yawDiff < ignoreBelowDegrees) { hasCorrectionTarget = false; return; }

            correctionTargetPos = pos;
            correctionTargetRot = rot;
            hasCorrectionTarget = true;
        }

        /// <summary>Moves MapRoot a little each frame toward the latest target, at a capped speed.</summary>
        private void ApplyCorrectionStep()
        {
            if (!hasCorrectionTarget || !IsAligned) return;

            // Turn first, around the camera, so turning doesn't swing the map under the user
            Vector3 pivot = cam.transform.position; pivot.y = mapRoot.position.y;
            float yawStep = Mathf.DeltaAngle(mapRoot.eulerAngles.y, correctionTargetRot.eulerAngles.y);
            float maxTurn = maxTurnDegreesPerSecond * Time.deltaTime;
            yawStep = Mathf.Clamp(yawStep, -maxTurn, maxTurn);
            if (Mathf.Abs(yawStep) > 0.0001f)
                mapRoot.RotateAround(pivot, Vector3.up, yawStep);

            // Then move toward where MapRoot must be for the rotation reached so far (keeps the camera's spot on
            // the map the same as in the target alignment while the map is still turning)
            Vector3 cameraLocal = Quaternion.Inverse(correctionTargetRot) * (cam.transform.position - correctionTargetPos);
            Vector3 targetForCurrentRot = cam.transform.position - mapRoot.rotation * cameraLocal;
            targetForCurrentRot.y = correctionTargetPos.y;
            mapRoot.position = Vector3.MoveTowards(mapRoot.position, targetForCurrentRot, maxMoveMetersPerSecond * Time.deltaTime);

            bool done = (mapRoot.position - targetForCurrentRot).sqrMagnitude < 0.0004f
                        && Mathf.Abs(Mathf.DeltaAngle(mapRoot.eulerAngles.y, correctionTargetRot.eulerAngles.y)) < 0.05f;
            if (done) hasCorrectionTarget = false;
        }

        // ------------------------------------------------------------------ geometry

        /// <summary>MapRoot-local metres (x = east, z = north, y = 0) of a latitude/longitude, or false without a map origin.</summary>
        public static bool TryLatLonToLocal(double lat, double lon, out Vector3 local)
        {
            local = Vector3.zero;
            CampusMapData map = MapDataManager.Instance != null ? MapDataManager.Instance.CurrentMap : null;
            if (map == null || (map.originLatitude == 0 && map.originLongitude == 0)) return false;
            double mLon = Math.Cos(map.originLatitude * Math.PI / 180.0) * MetresPerDegreeLonAtEquator;
            local = new Vector3((float)((lon - map.originLongitude) * mLon), 0f,
                                (float)((lat - map.originLatitude) * MetresPerDegreeLat));
            return true;
        }

        /// <summary>Latitude/longitude of a MapRoot-local point (inverse of TryLatLonToLocal).</summary>
        public static bool TryLocalToLatLon(Vector3 local, out double lat, out double lon)
        {
            lat = lon = 0;
            CampusMapData map = MapDataManager.Instance != null ? MapDataManager.Instance.CurrentMap : null;
            if (map == null || (map.originLatitude == 0 && map.originLongitude == 0)) return false;
            double mLon = Math.Cos(map.originLatitude * Math.PI / 180.0) * MetresPerDegreeLonAtEquator;
            lat = map.originLatitude + local.z / MetresPerDegreeLat;
            lon = map.originLongitude + local.x / mLon;
            return true;
        }

        /// <summary>
        /// Where MapRoot must be so the phone's lat/lng (in map metres) sits under the camera and the map's +z points to
        /// geographic north. North is measured near the user (a point 10 m north of the phone), so heading errors don't
        /// grow with the distance to the campus origin.
        /// </summary>
        private bool TryComputeTarget(XRVps2Geolocation geo, out Vector3 pos, out Quaternion rot)
        {
            pos = default;
            rot = Quaternion.identity;
            if (!vps2.TryGetLatestLocalization(out XRVps2Localization loc)) return false;

            double lat = geo.Geolocation.Latitude, lon = geo.Geolocation.Longitude, alt = geo.Geolocation.Altitude;
            if (!TryLatLonToLocal(lat, lon, out Vector3 local)) return false;
            if (!vps2.TryGetPose(loc, lat, lon, alt, Quaternion.identity, out XRVps2Pose here)) return false;
            if (!vps2.TryGetPose(loc, lat + 10.0 / MetresPerDegreeLat, lon, alt, Quaternion.identity, out XRVps2Pose north)) return false;

            Vector3 dir = ToWorld(north.Pose.position) - ToWorld(here.Pose.position);
            dir.y = 0f;
            if (dir.magnitude < 5f) return false; // should be ~10 m; anything else means bad data
            rot = Quaternion.Euler(0f, Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg, 0f);

            Vector3 camPos = cam.transform.position;
            Vector3 ground = new Vector3(camPos.x, camPos.y - groundBelowCamera, camPos.z);
            pos = ground - rot * local;
            return true;
        }

        private Vector3 ToWorld(Vector3 sessionPos)
        {
            // VPS2 poses are in AR session space; the XR Origin turns them into world space
            return origin != null && origin.TrackablesParent != null
                ? origin.TrackablesParent.TransformPoint(sessionPos)
                : sessionPos;
        }

        // ------------------------------------------------------------------ occlusion + status

        private void UpdateOcclusion(bool adminOpen)
        {
            if (adminOpen) return; // Admin X-ray saves/restores the model state itself
            bool want = IsAligned && Within(HorizontalAccuracy, occlusionMaxAccuracy);
            if (want == occlusionOn) return;
            occlusionOn = want;
            CampusModelVisibility.SetBuildingOcclusion(want);
        }

        private void UpdateStatusText()
        {
            if (!locationAllowed)
            {
                StatusTitle = locationDenied ? "Location is off for this app" : "Allow location access";
                StatusBody = locationDenied
                    ? "Allow it in Settings → Apps → this app → Permissions → Location (precise on), then come back."
                    : "Tap Allow when your phone asks for your location. The app needs it to find where you are.";
            }
            else if (!HasPosition)
            {
                StatusTitle = "Finding your position…";
                StatusBody = "Go outdoors, turn on location and mobile data, then walk a few steps and slowly look around.";
            }
            else if (!IsAligned)
            {
                StatusTitle = goodSince > 0f
                    ? $"Almost ready… {Mathf.Min(Time.time - goodSince, stableSeconds):F0}/{stableSeconds:F0}s"
                    : "Finding your position…";
                StatusBody = $"Accuracy ±{HorizontalAccuracy:F0} m, direction ±{HeadingAccuracy:F0}°. " +
                             "Keep walking and point the camera at nearby buildings.";
            }
            else if (IsWeakSignal)
            {
                StatusTitle = "Weak signal";
                StatusBody = "Arrows may be less precise. Keep walking.";
            }
            else
            {
                StatusTitle = "Position found";
                StatusBody = $"Accuracy ±{HorizontalAccuracy:F0} m.";
            }
        }
    }
}
