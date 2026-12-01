using System;
using System.Collections;
using System.Collections.Generic;
using CampusNavigation.Data;
using CampusNavigation.Navigation;
using UnityEngine;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
using CampusNavigation.Diagnostics;
#endif

namespace CampusNavigation.Localization
{
    public class QRAnchorRelocalizer : MonoBehaviour
    {
        public static QRAnchorRelocalizer Instance { get; private set; }

        [Header("Scene References")]
        [Tooltip("The parent container transform for all navigation arrows and nodes.")]
        [SerializeField]
        private Transform mapRoot;

        [Tooltip("ARTrackedImageManager on XR Origin. If null, will search automatically.")]
        [SerializeField]
        private ARTrackedImageManager imageManager;

        [Tooltip("ARCamera transform. If null, Camera.main will be used.")]
        [SerializeField]
        private Transform arCameraTransform;

        [Header("Quality Gating")]
        [Tooltip("Minimum tracking confidence required to evaluate marker.")]
        [SerializeField]
        private TrackingState requiredTrackingState = TrackingState.Tracking;

        // Scan quality gates (2026-11-17: stricter, renamed so the new defaults replace old scene values)
        [Tooltip("Closest allowed distance between the phone and the sign, meters.")]
        [SerializeField]
        private float scanMinDistance = 0.3f;

        [Tooltip("Farthest allowed distance between the phone and the sign, meters.")]
        [SerializeField]
        private float scanMaxDistance = 1.0f;

        // 2026-11-27: renamed (was scanMaxAngleDegrees = 25) so the stricter default replaces the old scene value
        [Tooltip("Largest allowed angle from straight-on, degrees (angle between the sign's outward normal and the sign-to-phone direction). " +
                 "ARCore measures a sign's facing less accurately at steep angles, and that error turns the whole map.")]
        [SerializeField]
        private float scanMaxAngleFromStraight = 15.0f;

        [Tooltip("While a sign is in view, the phone must turn slower than this (degrees per second) for readings to count.")]
        [SerializeField]
        private float scanMaxTurnSpeedDegreesPerSecond = 30.0f;

        [Tooltip("When no on-screen scan frame is given (e.g. Admin), all four corners of the sign must be inside a centred square this wide (fraction of the screen width).")]
        [SerializeField]
        [Range(0.3f, 1f)]
        private float defaultFrameWidthFraction = 0.6f;

        [Tooltip("Extra room around the scan frame for the 'whole QR code inside the frame' check, as a fraction of the frame size on each side. " +
                 "The tracked image includes its white border and ARCore's corners can be a few pixels off, so a code that visibly fills the frame still passes. Raise to 0.15 if it still feels too strict.")]
        [SerializeField]
        [Range(0f, 0.3f)]
        private float frameTolerance = 0.10f;

        [Header("Relocalization Logic")]
        [Tooltip("Cooldown period in seconds before the same anchor can be re-scanned.")]
        [SerializeField]
        private float perAnchorCooldown = 12.0f;

        [Header("Multi-Frame Accumulation")]
        // 2026-11-27: rolling window (was a fixed 1.5 s / 15-reading hold that restarted on any bad frame).
        // Renamed so the shorter defaults replace the old scene values.
        [Tooltip("Length of the rolling window of readings, seconds. The sign snaps as soon as the readings in the last this-many seconds are steady.")]
        [SerializeField]
        private float scanWindowSeconds = 0.8f;

        [Tooltip("Minimum number of readings inside the rolling window.")]
        [SerializeField]
        private int scanWindowMinSamples = 10;

        [Tooltip("Largest allowed spread of the sign's direction readings, degrees.")]
        [SerializeField]
        private float scanMaxHeadingSpreadDegrees = 5.0f;

        [Tooltip("Largest allowed spread of the sign's position readings, meters.")]
        [SerializeField]
        private float scanMaxPositionSpreadMeters = 0.04f;

        [Header("Smoothing & Transition")]
        [Tooltip("Duration of smooth slerp/lerp transition on subsequent re-scans (seconds).")]
        [SerializeField]
        private float smoothLerpDuration = 0.5f;

        [Header("Re-Scan Discrepancy Gate")]
        [Tooltip(
            "Maximum allowable horizontal translation discrepancy between map's anchor pose and detected physical anchor."
        )]
        [SerializeField]
        private float maxAllowedPosDiscrepancy = 10.0f;

        [Tooltip("Maximum allowable yaw discrepancy in degrees.")]
        [SerializeField]
        private float maxAllowedYawDiscrepancy = 30.0f;

        [Tooltip(
            "If a blocked (suspicious) re-scan is not confirmed or dismissed within this many seconds, it is auto-dismissed so release builds (no debug overlay) cannot deadlock."
        )]
        [SerializeField]
        private float pendingCorrectionTimeoutSeconds = 10.0f;

        [Header("Debug & Telemetry")]
        [SerializeField]
        private bool showDebugOverlay = true;

        [SerializeField]
        private bool verboseLogging = true;

        public bool IsRelocalized { get; private set; }
        public string ActiveAnchorId { get; private set; }
        public bool HasPendingCorrection { get; private set; }
        public PendingRelocalization PendingCorrection { get; private set; }

        /// <summary>
        /// True while the user has the scan screen open on purpose (set every frame by the UI). Such a scan is a
        /// fresh start, so it is accepted without the re-scan discrepancy gate (which is only for passive scans of
        /// signs passed while already aligned, e.g. during navigation).
        /// </summary>
        public bool DeliberateScan { get; set; }

        public const string DEFAULT_SCAN_HINT = "Point the camera straight at the QR code from about an arm's length, and turn your phone slowly.";
        public const string HINT_MOVE_CLOSER = "Move closer to the QR code.";
        public const string HINT_STEP_BACK = "Step back a little from the QR code.";
        public const string HINT_FACE_STRAIGHT = "Face the QR code straight on.";
        public const string HINT_STEP_LEFT = "Step a little to your left to face the QR code straight on.";
        public const string HINT_STEP_RIGHT = "Step a little to your right to face the QR code straight on.";
        public const string HINT_LEVEL = "Hold your phone level with the QR code, facing it straight on.";
        public const string HINT_TURN_SLOWLY = "Turn your phone slowly and hold still.";
        public const string HINT_READY_TO_RECORD = "Sign measured. Hold still to keep it fresh.";
        public const string HINT_INTO_FRAME = "Move the QR code into the frame.";
        public const string HINT_CENTER_SIGN = "Centre the QR code on the screen.";
        public const string HINT_UNKNOWN_CODE = "Unknown QR code";
        public const string HINT_RERECORD = "This QR code needs to be re-recorded";

        // On-screen scan frame (screen pixels, bottom-left origin), refreshed every frame by the scan screen
        private Rect scanFrameScreenRect;
        private float scanFrameRectTime = -1f;

        /// <summary>
        /// The scan screen calls this every frame with its frame's screen rectangle (pixels, bottom-left origin).
        /// A sign only counts when all four of its corners are inside. Without a recent call, a centred square is used.
        /// </summary>
        public void SetScanFrameScreenRect(Rect screenRect)
        {
            scanFrameScreenRect = screenRect;
            scanFrameRectTime = Time.time;
        }

        /// <summary>A sign is in view of the camera (within a few meters), whether or not it passes the quality gates.</summary>
        public bool IsSignInView { get; private set; }

        /// <summary>The sign in view passes distance, angle and steadiness checks (readings are being collected).</summary>
        public bool IsScanQualityOk { get; private set; }

        /// <summary>0..1 progress of the current hold; 1 when a stable reading is ready (Admin recording).</summary>
        public float ScanProgress => debugAccumProgress;

        /// <summary>
        /// While a sign is in view: the phone's sideways angle from straight-on, degrees. Positive = the user stands to
        /// the right of straight-on (should step left), negative = to the left. For the scan screen's angle meter.
        /// </summary>
        public float ScanSideAngle { get; private set; }

        /// <summary>While a sign is in view: the total angle from straight-on, degrees.</summary>
        public float ScanAngle { get; private set; }

        /// <summary>Largest angle from straight-on that still counts.</summary>
        public float ScanMaxAngle => scanMaxAngleFromStraight;


        // Search radius for "a sign is in view" guidance (larger than scanMaxDistance so "Move closer" can show)
        private const float SIGN_SEARCH_RADIUS = 3.0f;
        private const float MEASUREMENT_MAX_AGE_SECONDS = 2.0f;

        private struct StableMeasurement
        {
            public string markerName;
            public Vector3 worldPosition;
            public float worldHeading;
            public float time;
        }
        private StableMeasurement? lastMeasurement;
        private Quaternion lastCameraRotation;
        private bool hasLastCameraRotation;
        private float smoothedTurnSpeed;
        private bool wasMeasureOnly;

        /// <summary>
        /// While recording (scans don't move the map), the scanner still measures signs with the same quality
        /// gates. Returns the latest steady reading of the given sign (or any sign if markerName is empty),
        /// if it is younger than MEASUREMENT_MAX_AGE_SECONDS. Used by Record QR Anchor.
        /// </summary>
        public bool TryGetStableMeasurement(string markerName, out string measuredMarker, out Vector3 worldPosition, out float worldHeading)
        {
            measuredMarker = null;
            worldPosition = Vector3.zero;
            worldHeading = 0f;
            if (!lastMeasurement.HasValue) return false;

            StableMeasurement m = lastMeasurement.Value;
            if (Time.time - m.time > MEASUREMENT_MAX_AGE_SECONDS) return false;
            if (!string.IsNullOrEmpty(markerName) && m.markerName != markerName) return false;

            measuredMarker = m.markerName;
            worldPosition = m.worldPosition;
            worldHeading = m.worldHeading;
            return true;
        }

        private bool HasFreshMeasurementFor(string markerName) =>
            lastMeasurement.HasValue
            && lastMeasurement.Value.markerName == markerName
            && Time.time - lastMeasurement.Value.time <= MEASUREMENT_MAX_AGE_SECONDS;
        public string ScanHint { get; private set; } = DEFAULT_SCAN_HINT;
        public event Action<string> OnScanHintChanged;

        public event Action<string> OnRelocalizedToAnchor;

        /// <summary>Fires after every successful scan, including scanning the same sign again (arg: anchor node id).</summary>
        public event Action<string> OnAnchorScanAccepted;
        public event Action<PendingRelocalization> OnSuspiciousRelocalizationDetected;
        public event Action OnPendingRelocalizationResolved;

        /// <summary>
        /// Fired at the end of a full session reset (AR session re-init or app resume) so UI can return to its start state.
        /// </summary>
        public event Action OnSessionReset;

        // Multi-frame Accumulator State
        private class SampleBuffer
        {
            public string markerName;
            public CampusNode anchorNode;
            public List<Vector3> positions = new List<Vector3>();
            public List<float> headings = new List<float>();
            public List<float> times = new List<float>();
            public float firstSampleTime;
            public float lastSampleTime;
        }

        private SampleBuffer currentBuffer = null;

        // True while the rolling window is full but its readings are not steady enough yet (keeps progress below 100%)
        private bool windowUnsteady = false;
        private Coroutine activeLerpCoroutine = null;
        private ARTrackedImage currentObservedImage = null;
        
        private Dictionary<string, float> lastRelocalizedTimestamps = new Dictionary<string, float>();
        private ARSessionState previousARSessionState = ARSessionState.None;

        // Time.time when the current pending (blocked) correction was created
        private float pendingCorrectionStartTime = 0f;

        // Set per-frame when a visible marker is unusable (legacy anchor or no matching node)
        private string invalidMarkerHint = null;

        // Telemetry state for debug UI
private string debugMarkerName = "None";
        private float debugDistance = 0f;
        private float debugViewingAngle = 0f;
        private string debugTrackingState = "None";
        private float debugHeading = 0f;
        private Vector3 debugLastPosCorrection = Vector3.zero;
        private float debugLastYawCorrection = 0f;
        private float debugAccumProgress = 0f;
        private string debugStatusMessage = "Waiting for marker";

        public struct PendingRelocalization
        {
            public CampusNode anchorNode;
            public Vector3 targetPosition;
            public Quaternion targetRotation;
            public float horizontalDistanceDiscrepancy;
            public float yawDiscrepancyDegrees;
        }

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
            if (imageManager == null)
                imageManager = FindFirstObjectByType<ARTrackedImageManager>();

            if (mapRoot == null)
            {
                GameObject rootGo = GameObject.Find("MapRoot");
                if (rootGo != null)
                    mapRoot = rootGo.transform;
            }

            if (arCameraTransform == null && Camera.main != null)
                arCameraTransform = Camera.main.transform;

            if (imageManager != null)
            {
                imageManager.trackablesChanged.AddListener(OnTrackablesChanged);
            }
            else
            {
                Debug.LogWarning(
                    "[QRAnchorRelocalizer] No ARTrackedImageManager found. Add one to XR Origin."
                );
            }

            // Subscribe to ARSession state changes to reset relocalization on session reset / loss
            ARSession.stateChanged += OnARSessionStateChanged;

            // Startup Image Library Validation
            ValidateLibraryAndMap();

            if (MapDataManager.Instance != null)
            {
                MapDataManager.Instance.OnMapLoaded += HandleMapLoaded;
            }
        }

        private void HandleMapLoaded(CampusMapData _)
        {
            ValidateLibraryAndMap();
        }

        private void OnDestroy()
        {
            if (imageManager != null)
            {
                imageManager.trackablesChanged.RemoveListener(OnTrackablesChanged);
            }
            ARSession.stateChanged -= OnARSessionStateChanged;
            
            if (MapDataManager.Instance != null)
            {
                MapDataManager.Instance.OnMapLoaded -= HandleMapLoaded;
            }
        }

        private void OnARSessionStateChanged(ARSessionStateChangedEventArgs args)
        {
            if (verboseLogging)
            {
                Debug.Log($"[QRAnchorRelocalizer] ARSession state: {args.state} (previous: {previousARSessionState})");
            }

            // Reset logic specifically for SessionTracking -> SessionInitializing (e.g. app background/resume reset)
            if (previousARSessionState == ARSessionState.SessionTracking && args.state == ARSessionState.SessionInitializing)
            {
                PerformFullSessionReset("ARSession state transition SessionTracking -> SessionInitializing");
            }

            if (
                args.state == ARSessionState.None
                || args.state == ARSessionState.Unsupported
                || args.state == ARSessionState.NeedsInstall
                || args.state == ARSessionState.CheckingAvailability
            )
            {
                ResetRelocalization();
            }

            previousARSessionState = args.state;
        }

        private void OnApplicationPause(bool pauseStatus)
        {
            // On resume (pauseStatus == false), provide a fallback reset if session re-initialized
            if (!pauseStatus)
            {
                PerformFullSessionReset("Application resumed from background");
            }
        }

        private void PerformFullSessionReset(string reason)
        {
            if (verboseLogging)
            {
                Debug.Log($"[QRAnchorRelocalizer] Performing full session reset: {reason}");
            }
            ResetRelocalization();
            // Remember the destination so navigation can resume after the next QR scan (Step 15.1)
            NavigationSessionManager.Instance?.InterruptNavigation();
            lastRelocalizedTimestamps.Clear();
            OnSessionReset?.Invoke();
        }

        private void SetScanHint(string hint)
        {
            if (ScanHint != hint)
            {
                ScanHint = hint;
                OnScanHintChanged?.Invoke(ScanHint);
            }
        }

        private void ApplyDefaultScanHintIfIdle()
        {
            if (currentObservedImage == null)
            {
                SetScanHint(DEFAULT_SCAN_HINT);
                debugStatusMessage = DEFAULT_SCAN_HINT;
            }
        }

        /// <summary>
        /// Set by the Admin tools (QR Sign Check, Fix Marker on Site). While true, scans never move MapRoot:
        /// the scanner only measures signs with the same quality gates (read them with TryGetStableMeasurement).
        /// </summary>
        public static bool MeasureOnly { get; set; }

        private static bool IsRecordingInProgress => MeasureOnly;

        /// <summary>
        /// Admin "Realign to this sign": aligns MapRoot to a sign measured in measure-only mode
        /// (world position and heading from TryGetStableMeasurement). Skips the re-scan discrepancy gate,
        /// because the admin chose it. Turns measure-only mode off first; the tool turns it back on.
        /// </summary>
        public void ApplyMeasuredAlignment(Vector3 worldPosition, float worldHeading, CampusNode node)
        {
            if (node == null || mapRoot == null) return;
            MeasureOnly = false;
            float targetYaw = Mathf.DeltaAngle(node.qrFacingEuler.y, worldHeading);
            Quaternion targetRotation = Quaternion.Euler(0f, targetYaw, 0f);
            Vector3 targetPosition = worldPosition - (targetRotation * node.localPosition);
            ExecuteAlignment(targetPosition, targetRotation, node, isSmoothTransition: IsRelocalized);
        }

        private void Update()
        {
            invalidMarkerHint = null;
            UpdateCameraTurnSpeed();

            // Admin measure-only mode: scans never move the map, the scanner only measures signs
            bool measureOnly = IsRecordingInProgress;
            if (measureOnly != wasMeasureOnly)
            {
                // Switching modes: a partial reading must not carry over (e.g. snap right after recording stops)
                ResetAccumulator(measureOnly ? "Admin measure-only scanning started" : "Admin measure-only scanning stopped");
                lastMeasurement = null;
                wasMeasureOnly = measureOnly;
            }

            if (!measureOnly && HasPendingCorrection)
            {
                if (DeliberateScan)
                {
                    // The user opened the scan screen on purpose: forget the blocked passive scan, scan afresh
                    HasPendingCorrection = false;
                    OnPendingRelocalizationResolved?.Invoke();
                }
                else if (Time.time - pendingCorrectionStartTime >= pendingCorrectionTimeoutSeconds)
                {
                    // Auto-dismiss a blocked re-scan the user walked away from (keeps the current alignment)
                    Debug.LogWarning(
                        $"[QRAnchorRelocalizer] Pending correction timed out after {pendingCorrectionTimeoutSeconds:F0}s. Auto-dismissing."
                    );
                    DismissPendingRelocalization();
                }
                // Otherwise keep sampling: a second steady reading of the same sign confirms it
                // (see ApplyVerifiedRelocalization). Before, sampling stopped here and the screen froze.
            }

            // Sample all tracked images and find the best candidate per frame
            ProcessBestImageCandidate(measureOnly);

            if (currentObservedImage != null && currentBuffer != null)
            {
                // Timeout check: if samples haven't arrived within 0.4s, reset accumulator
                if (Time.time - currentBuffer.lastSampleTime > 0.4f)
                {
                    ResetAccumulator("Tracking sample timeout");
                }
                else
                {
                    TrimSamplesOutsideWindow();

                    float elapsed = Time.time - currentBuffer.firstSampleTime;
                    float progress = Mathf.Clamp01(elapsed / scanWindowSeconds);
                    if (windowUnsteady) progress = Mathf.Min(progress, 0.9f);
                    debugAccumProgress = progress;

                    if (elapsed >= scanWindowSeconds)
                    {
                        EvaluateAccumulatedBuffer(measureOnly);
                    }
                }
            }

            // Scan guidance: a visible-but-unusable sign gets a specific message (move closer, face it, ...)
            // that must not be overwritten by the default hint while that sign stays visible.
            if (invalidMarkerHint != null)
            {
                SetScanHint(invalidMarkerHint);
            }
            else if (measureOnly && currentBuffer != null && HasFreshMeasurementFor(currentBuffer.markerName))
            {
                debugAccumProgress = 1f;
                SetScanHint(HINT_READY_TO_RECORD);
            }
            else if (currentBuffer != null)
            {
                int percent = Mathf.FloorToInt(debugAccumProgress * 10f) * 10; // 10% steps: fewer text updates
                SetScanHint($"Hold still\u2026 {percent}%");
            }
            else
            {
                ApplyDefaultScanHintIfIdle();
            }
        }

        private void UpdateCameraTurnSpeed()
        {
            if (arCameraTransform == null && Camera.main != null)
                arCameraTransform = Camera.main.transform;
            if (arCameraTransform == null) return;

            Quaternion rotation = arCameraTransform.rotation;
            if (hasLastCameraRotation && Time.deltaTime > 0f)
            {
                float speed = Quaternion.Angle(lastCameraRotation, rotation) / Time.deltaTime;
                smoothedTurnSpeed = Mathf.Lerp(smoothedTurnSpeed, speed, 0.3f);
            }
            lastCameraRotation = rotation;
            hasLastCameraRotation = true;
        }

        /// <summary>
        /// True when all four corners of the sign (from its physical size in the reference image library)
        /// project inside the scan frame: the scan screen's frame if it reported one in the last 0.2 s,
        /// otherwise a centred square.
        /// </summary>
        private bool IsSignInsideFrame(ARTrackedImage img, out bool usingScreenFrame)
        {
            usingScreenFrame = scanFrameRectTime >= 0f && Time.time - scanFrameRectTime < 0.2f;

            Camera cam = arCameraTransform != null ? arCameraTransform.GetComponent<Camera>() : null;
            if (cam == null) cam = Camera.main;
            if (cam == null) return true; // can't check: don't block

            Rect frame;
            if (usingScreenFrame)
            {
                frame = scanFrameScreenRect;
            }
            else
            {
                float side = Screen.width * defaultFrameWidthFraction;
                frame = new Rect((Screen.width - side) * 0.5f, (Screen.height - side) * 0.5f, side, side);
            }

            // Grow the frame a little on every side (see frameTolerance)
            float padX = frame.width * frameTolerance;
            float padY = frame.height * frameTolerance;
            frame = new Rect(frame.x - padX, frame.y - padY, frame.width + padX * 2f, frame.height + padY * 2f);

            // ARTrackedImage: x = width axis, z (forward) = height axis, up = out of the image
            Vector2 size = img.size;
            Vector3 c = img.transform.position;
            Vector3 halfX = img.transform.right * (size.x * 0.5f);
            Vector3 halfZ = img.transform.forward * (size.y * 0.5f);
            Vector3[] corners = { c - halfX - halfZ, c + halfX - halfZ, c + halfX + halfZ, c - halfX + halfZ };

            foreach (Vector3 corner in corners)
            {
                Vector3 sp = cam.WorldToScreenPoint(corner);
                if (sp.z <= 0f || !frame.Contains(new Vector2(sp.x, sp.y)))
                    return false;
            }
            return true;
        }

        /// <summary>Returns a guidance message if the sign can't be read accurately from here, or null if it can.</summary>
        private string CheckScanQuality(ARTrackedImage img)
        {
            float dist = Vector3.Distance(arCameraTransform.position, img.transform.position);
            Vector3 markerToCam = (arCameraTransform.position - img.transform.position).normalized;
            float angle = Vector3.Angle(img.transform.up, markerToCam); // up points OUT of the image
            debugDistance = dist;
            debugViewingAngle = angle;

            // Sideways part of the angle, as the user sees it (standing in front of the sign, facing it)
            Vector3 normalFlat = Vector3.ProjectOnPlane(img.transform.up, Vector3.up);
            float side = 0f;
            if (normalFlat.sqrMagnitude > 0.0001f)
            {
                normalFlat.Normalize();
                Vector3 userRight = Vector3.Cross(Vector3.up, -normalFlat);
                Vector3 offset = arCameraTransform.position - img.transform.position;
                side = Mathf.Atan2(Vector3.Dot(offset, userRight), Mathf.Max(0.01f, Vector3.Dot(offset, normalFlat))) * Mathf.Rad2Deg;
            }
            ScanSideAngle = side;
            ScanAngle = angle;

            if (dist > scanMaxDistance) return HINT_MOVE_CLOSER;
            if (dist < scanMinDistance) return HINT_STEP_BACK;
            if (!IsSignInsideFrame(img, out bool usingScreenFrame))
                return usingScreenFrame ? HINT_INTO_FRAME : HINT_CENTER_SIGN;
            if (angle > scanMaxAngleFromStraight)
            {
                if (Mathf.Abs(side) >= angle * 0.6f) return side > 0f ? HINT_STEP_LEFT : HINT_STEP_RIGHT;
                return HINT_LEVEL;
            }
            if (smoothedTurnSpeed > scanMaxTurnSpeedDegreesPerSecond) return HINT_TURN_SLOWLY;
            return null;
        }

        private void ProcessBestImageCandidate(bool measureOnly)
        {
            IsSignInView = false;
            IsScanQualityOk = false;
            if (imageManager == null || arCameraTransform == null) return;

            // Nearest tracked sign within a few meters (wider than the scan gates, so the user can be guided)
            ARTrackedImage bestImage = null;
            float minDistance = float.MaxValue;

            foreach (var img in imageManager.trackables)
            {
                if (img.trackingState != requiredTrackingState) continue;

                float dist = Vector3.Distance(arCameraTransform.position, img.transform.position);
                if (dist > SIGN_SEARCH_RADIUS || dist < 0.05f) continue;

                // Cooldown check (key is marker payload or trackable name); not used while only measuring
                if (!measureOnly)
                {
                    string cooldownKey = img.referenceImage.name;
                    if (lastRelocalizedTimestamps.TryGetValue(cooldownKey, out float lastTime)
                        && Time.time < lastTime + perAnchorCooldown)
                        continue;
                }

                // Hysteresis: keep the current sign unless another is 0.5 m closer
                float selectionDist = dist;
                if (currentObservedImage != null && img.trackableId == currentObservedImage.trackableId)
                    selectionDist -= 0.5f;

                if (selectionDist < minDistance)
                {
                    minDistance = selectionDist;
                    bestImage = img;
                }
            }

            if (bestImage == null)
            {
                if (currentObservedImage != null)
                    ResetAccumulator("No valid candidates in view");
                return;
            }

            IsSignInView = true;

            if (currentObservedImage != null && currentObservedImage.trackableId != bestImage.trackableId)
                ResetAccumulator($"Switched to best candidate: {bestImage.referenceImage.name}");

            string problem = CheckScanQuality(bestImage);
            if (problem != null)
            {
                // Pause, don't erase: this frame's reading is skipped. Readings already collected are kept;
                // if the problem lasts longer than the 0.4 s sample timeout in Update, the scan restarts.
                invalidMarkerHint = problem;
                return;
            }

            IsScanQualityOk = true;
            ProcessTrackedImageSample(bestImage, measureOnly);
        }

        private void OnTrackablesChanged(ARTrackablesChangedEventArgs<ARTrackedImage> eventArgs)
        {
            // Per-frame Update processing replaces added/updated triggers to avoid double-sampling.
            
            foreach (var img in eventArgs.removed)
            {
                if (currentObservedImage != null && currentObservedImage.trackableId == img.Key)
                {
                    ResetAccumulator("Tracked image removed from session");
                }
            }
        }

        /// <summary>
        /// Public entrypoint used by simulation / testing tools to align MapRoot directly.
        /// </summary>
        public void RelocalizeMapRoot(Transform physicalAnchor, CampusNode recordedNode)
        {
            if (physicalAnchor == null || recordedNode == null || mapRoot == null)
                return;

            float physicalHeading = CampusMapData.ComputeMarkerHeading(physicalAnchor, null, out _);
            ApplyVerifiedRelocalization(physicalAnchor.position, physicalHeading, recordedNode);
        }

        public void SetMapRootForTesting(Transform root)
        {
            mapRoot = root;
        }

        private void ProcessTrackedImageSample(ARTrackedImage trackedImage, bool measureOnly = false)
        {
            if (arCameraTransform == null && Camera.main != null)
                arCameraTransform = Camera.main.transform;

            string markerName = trackedImage.referenceImage.name;
            debugMarkerName = markerName;
            debugTrackingState = trackedImage.trackingState.ToString();

            // 1. Tracking State Gate
            if (trackedImage.trackingState != requiredTrackingState)
            {
                if (currentObservedImage == trackedImage)
                    ResetAccumulator($"Tracking state degraded to {trackedImage.trackingState}");
                return;
            }

            // 2. Distance Gate
            float distance =
                arCameraTransform != null
                    ? Vector3.Distance(arCameraTransform.position, trackedImage.transform.position)
                    : 0f;
            debugDistance = distance;

            if (distance > scanMaxDistance || distance < scanMinDistance)
            {
                // Skip this reading only (same pause rule as the scan quality check)
                return;
            }

            // 3. Viewing Angle Gate: marker-to-camera direction vs outward normal
            Vector3 outwardNormal = trackedImage.transform.up; // In ARTrackedImage, up points OUT of marker
            Vector3 markerToCam =
                arCameraTransform != null
                    ? (arCameraTransform.position - trackedImage.transform.position).normalized
                    : Vector3.forward;

            float angleToCam = Vector3.Angle(outwardNormal, markerToCam);
            debugViewingAngle = angleToCam;

            if (angleToCam > scanMaxAngleFromStraight)
            {
                // Skip this reading only (same pause rule as the scan quality check)
                return;
            }

            // 4. Node Lookup & Anchor Version Check (skipped while only measuring: the sign may not be recorded yet)
            CampusNode anchorNode = FindAnchorNode(markerName);
            if (measureOnly)
            {
                // fall through to accumulation without an anchor node
            }
            else if (anchorNode == null)
            {
                debugStatusMessage = $"Marker '{markerName}' has no matching QRAnchor node in map.";
                invalidMarkerHint = HINT_UNKNOWN_CODE;
                return;
            }

            else if (anchorNode.anchorVersion < CampusMapData.CURRENT_ANCHOR_VERSION)
            {
                debugStatusMessage =
                    $"Anchor '{anchorNode.label}' uses legacy v{anchorNode.anchorVersion} convention. Re-record required!";
                invalidMarkerHint = HINT_RERECORD;
                return;
            }

            // 5. Accumulate sample
            float worldHeading = CampusMapData.ComputeMarkerHeading(
                trackedImage.transform,
                null,
                out bool isFlat
            );
            debugHeading = worldHeading;

            if (isFlat)
            {
                Debug.LogWarning(
                    $"[QRAnchorRelocalizer] Tracked image '{markerName}' normal is near vertical (flat marker)."
                );
            }

            if (currentBuffer == null || currentBuffer.markerName != markerName)
            {
                currentBuffer = new SampleBuffer
                {
                    markerName = markerName,
                    anchorNode = anchorNode,
                    firstSampleTime = Time.time,
                    lastSampleTime = Time.time,
                };
                currentObservedImage = trackedImage;
            }

            currentBuffer.positions.Add(trackedImage.transform.position);
            currentBuffer.headings.Add(worldHeading);
            currentBuffer.times.Add(Time.time);
            currentBuffer.lastSampleTime = Time.time;
        }

        /// <summary>Drops readings older than the rolling window, so a shaky start doesn't spoil the scan.</summary>
        private void TrimSamplesOutsideWindow()
        {
            if (currentBuffer == null) return;
            float oldest = Time.time - scanWindowSeconds;
            int remove = 0;
            while (remove < currentBuffer.times.Count && currentBuffer.times[remove] < oldest)
                remove++;
            if (remove == 0) return;
            currentBuffer.positions.RemoveRange(0, remove);
            currentBuffer.headings.RemoveRange(0, remove);
            currentBuffer.times.RemoveRange(0, remove);
        }

        private void EvaluateAccumulatedBuffer(bool measureOnly = false)
        {
            if (currentBuffer == null)
                return;

            // Rolling window: a failed check keeps the readings and waits for the window to roll on
            if (currentBuffer.positions.Count < scanWindowMinSamples)
            {
                windowUnsteady = true;
                debugStatusMessage = $"Waiting for readings ({currentBuffer.positions.Count}/{scanWindowMinSamples})";
                return;
            }

            // Compute average position
            Vector3 avgPos = Vector3.zero;
            foreach (var p in currentBuffer.positions)
                avgPos += p;
            avgPos /= currentBuffer.positions.Count;

            // Position steadiness: every reading must be close to the average
            float maxPosSpread = 0f;
            foreach (var p in currentBuffer.positions)
                maxPosSpread = Mathf.Max(maxPosSpread, Vector3.Distance(p, avgPos));
            if (maxPosSpread > scanMaxPositionSpreadMeters)
            {
                windowUnsteady = true;
                debugStatusMessage = $"Position spread too high ({maxPosSpread * 100f:F1} cm > {scanMaxPositionSpreadMeters * 100f:F1} cm)";
                return;
            }

            // Compute circular mean and circular variance of headings
            float sumSin = 0f;
            float sumCos = 0f;
            foreach (var h in currentBuffer.headings)
            {
                float rad = h * Mathf.Deg2Rad;
                sumSin += Mathf.Sin(rad);
                sumCos += Mathf.Cos(rad);
            }

            int n = currentBuffer.headings.Count;
            float r = Mathf.Sqrt(sumSin * sumSin + sumCos * sumCos) / n;
            float meanHeading = Mathf.Atan2(sumSin, sumCos) * Mathf.Rad2Deg;

            // Circular spread approximation: sqrt(2 * (1 - R)) in radians converted to degrees
            float circularSpreadDegrees = Mathf.Sqrt(Mathf.Max(0f, 2f * (1f - r))) * Mathf.Rad2Deg;

            if (circularSpreadDegrees > scanMaxHeadingSpreadDegrees)
            {
                windowUnsteady = true;
                debugStatusMessage = $"Heading variance too high ({circularSpreadDegrees:F1}° > {scanMaxHeadingSpreadDegrees}°)";
                return;
            }

            windowUnsteady = false;

            if (measureOnly)
            {
                // Recording: store the steady reading for Record QR Anchor; never move the map
                lastMeasurement = new StableMeasurement
                {
                    markerName = currentBuffer.markerName,
                    worldPosition = avgPos,
                    worldHeading = meanHeading,
                    time = Time.time,
                };
                // Keep measuring the same sign so the reading stays fresh
                currentBuffer = new SampleBuffer
                {
                    markerName = lastMeasurement.Value.markerName,
                    firstSampleTime = Time.time,
                    lastSampleTime = Time.time,
                };
                debugAccumProgress = 1f;
                return;
            }

            // Pose candidate is verified!
            CampusNode node = currentBuffer.anchorNode;
            ApplyVerifiedRelocalization(avgPos, meanHeading, node);

            // Buffer successfully processed
            currentBuffer = null;
            currentObservedImage = null;
            debugAccumProgress = 0f;
        }

        private void ApplyVerifiedRelocalization(
            Vector3 physicalMarkerWorldPos,
            float physicalMarkerWorldHeading,
            CampusNode recordedNode
        )
        {
            if (mapRoot == null)
            {
                Debug.LogError(
                    "[QRAnchorRelocalizer] MapRoot is null. Cannot apply relocalization."
                );
                return;
            }

            // Heading math: deltaYaw is the rotation around Vector3.up required so recordedNode's local heading matches physical world heading
            // physicalHeading = mapRootYaw + recordedLocalHeading => targetMapRootYaw = physicalHeading - recordedLocalHeading
            float recordedLocalHeading = recordedNode.qrFacingEuler.y;
            float targetMapRootYaw = Mathf.DeltaAngle(
                recordedLocalHeading,
                physicalMarkerWorldHeading
            );
            Quaternion targetRotation = Quaternion.Euler(0f, targetMapRootYaw, 0f);

            // Translation math:
            // physicalMarkerWorldPos = targetMapRootPosition + (targetRotation * recordedNode.localPosition)
            // => targetMapRootPosition = physicalMarkerWorldPos - (targetRotation * recordedNode.localPosition)
            Vector3 targetPosition =
                physicalMarkerWorldPos - (targetRotation * recordedNode.localPosition);

            // Discrepancy Gate (only on passive re-scans when already relocalized; a scan made on purpose on the
            // scan screen is a fresh start)
            if (IsRelocalized && !DeliberateScan)
            {
                // Discrepancy metric: compare where MapRoot currently places this anchor vs where it was physically detected
                Vector3 currentMappedAnchorPos = mapRoot.TransformPoint(recordedNode.localPosition);
                Vector3 horizontalDelta = Vector3.ProjectOnPlane(
                    currentMappedAnchorPos - physicalMarkerWorldPos,
                    Vector3.up
                );
                float horizontalDistDiscrepancy = horizontalDelta.magnitude;

                float currentMapRootYaw = mapRoot.eulerAngles.y;
                float yawDiscrepancy = Mathf.Abs(
                    Mathf.DeltaAngle(currentMapRootYaw, targetMapRootYaw)
                );

                if (
                    horizontalDistDiscrepancy > maxAllowedPosDiscrepancy
                    || yawDiscrepancy > maxAllowedYawDiscrepancy
                )
                {
                    // The user kept pointing at the same blocked sign for a second steady reading: accept it
                    if (HasPendingCorrection && PendingCorrection.anchorNode == recordedNode)
                    {
                        Debug.Log(
                            $"[QRAnchorRelocalizer] Blocked re-scan of '{recordedNode.label}' confirmed by a second steady reading."
                        );
                        ExecuteAlignment(targetPosition, targetRotation, recordedNode, isSmoothTransition: true);
                        return;
                    }

                    Debug.LogWarning(
                        $"<color=yellow>[QRAnchorRelocalizer] SUSPICIOUS RE-SCAN BLOCKED:</color> Anchor '{recordedNode.label}'\n"
                            + $"Horizontal error: {horizontalDistDiscrepancy:F2}m (Limit: {maxAllowedPosDiscrepancy}m)\n"
                            + $"Yaw error: {yawDiscrepancy:F1}° (Limit: {maxAllowedYawDiscrepancy}°)\n"
                            + $"Map teleportation prevented. Waiting for confirmation or re-scan."
                    );

                    HasPendingCorrection = true;
                    pendingCorrectionStartTime = Time.time;
                    PendingCorrection = new PendingRelocalization
                    {
                        anchorNode = recordedNode,
                        targetPosition = targetPosition,
                        targetRotation = targetRotation,
                        horizontalDistanceDiscrepancy = horizontalDistDiscrepancy,
                        yawDiscrepancyDegrees = yawDiscrepancy,
                    };

                    OnSuspiciousRelocalizationDetected?.Invoke(PendingCorrection);
                    debugStatusMessage =
                        $"Re-scan blocked: err={horizontalDistDiscrepancy:F1}m, {yawDiscrepancy:F1}°. Confirmation required.";
                    return;
                }
            }

            // Apply correction
            ExecuteAlignment(
                targetPosition,
                targetRotation,
                recordedNode,
                isSmoothTransition: IsRelocalized
            );
        }

        private void ExecuteAlignment(
            Vector3 targetPos,
            Quaternion targetRot,
            CampusNode recordedNode,
            bool isSmoothTransition
        )
        {
            // Safety net for paths that bypass Update (pending-correction confirm, testing tools)
            if (IsRecordingInProgress)
            {
                Debug.LogWarning($"[QRAnchorRelocalizer] Ignored alignment to '{recordedNode?.label}' while recording is in progress.");
                return;
            }

            // Cancel any ongoing smooth interpolation before starting a new one
            if (activeLerpCoroutine != null)
            {
                StopCoroutine(activeLerpCoroutine);
                activeLerpCoroutine = null;
            }

            debugLastPosCorrection = targetPos - mapRoot.position;
            debugLastYawCorrection = Mathf.DeltaAngle(
                mapRoot.eulerAngles.y,
                targetRot.eulerAngles.y
            );

            if (!isSmoothTransition || smoothLerpDuration <= 0.05f)
            {
                // Instant snap (first scan of session or smooth disabled)
                mapRoot.position = targetPos;
                mapRoot.rotation = targetRot;
                FinalizeAlignment(recordedNode);
            }
            else
            {
                // Smooth interpolation for re-scans to prevent jarring visual jump
                activeLerpCoroutine = StartCoroutine(
                    SmoothAlignmentCoroutine(targetPos, targetRot, recordedNode)
                );
            }
        }

        private IEnumerator SmoothAlignmentCoroutine(
            Vector3 targetPos,
            Quaternion targetRot,
            CampusNode recordedNode
        )
        {
            Vector3 startPos = mapRoot.position;
            Quaternion startRot = mapRoot.rotation;
            float elapsed = 0f;

            while (elapsed < smoothLerpDuration)
            {
                elapsed += Time.deltaTime;
                float t = Mathf.SmoothStep(0f, 1f, elapsed / smoothLerpDuration);
                mapRoot.position = Vector3.Lerp(startPos, targetPos, t);
                mapRoot.rotation = Quaternion.Slerp(startRot, targetRot, t);
                yield return null;
            }

            mapRoot.position = targetPos;
            mapRoot.rotation = targetRot;
            activeLerpCoroutine = null;
            FinalizeAlignment(recordedNode);
        }

        private void FinalizeAlignment(CampusNode recordedNode)
        {
            bool isNewAnchor = !IsRelocalized || ActiveAnchorId != recordedNode.id;
            
            IsRelocalized = true;
            ActiveAnchorId = recordedNode.id;
            HasPendingCorrection = false;
            
            // Set cooldown for this anchor (fallback to node.id if qrPayload is null/empty e.g. debug simulated scans)
            string cooldownKey = string.IsNullOrEmpty(recordedNode.qrPayload) ? recordedNode.id : recordedNode.qrPayload;
            lastRelocalizedTimestamps[cooldownKey] = Time.time;

            string hint = $"Aligned to '{recordedNode.label}'";
            SetScanHint(hint);
            debugStatusMessage = hint;
            Debug.Log(
                $"<color=green>[QRAnchorRelocalizer] SUCCESS:</color> Map aligned to '{recordedNode.label}' ({recordedNode.id}). MapRoot Pos={mapRoot.position}, Yaw={mapRoot.eulerAngles.y:F1}°"
            );
            
            if (isNewAnchor)
            {
                OnRelocalizedToAnchor?.Invoke(recordedNode.id);
            }
            OnAnchorScanAccepted?.Invoke(recordedNode.id);
            
            OnPendingRelocalizationResolved?.Invoke();
        }

        /// <summary>
        /// Manually confirm and execute a suspicious re-scan that was gated.
        /// </summary>
        public void ConfirmPendingRelocalization()
        {
            if (!HasPendingCorrection)
                return;

            Debug.Log(
                $"[QRAnchorRelocalizer] User confirmed pending re-scan correction for '{PendingCorrection.anchorNode.label}'."
            );
            ExecuteAlignment(
                PendingCorrection.targetPosition,
                PendingCorrection.targetRotation,
                PendingCorrection.anchorNode,
                isSmoothTransition: true
            );
        }

        /// <summary>
        /// Dismiss a suspicious re-scan and retain current map alignment.
        /// </summary>
        public void DismissPendingRelocalization()
        {
            if (HasPendingCorrection && PendingCorrection.anchorNode != null)
            {
                // Set cooldown even on dismissal to prevent immediate re-triggering of the same suspicious scan
                string cooldownKey = string.IsNullOrEmpty(PendingCorrection.anchorNode.qrPayload)
                    ? PendingCorrection.anchorNode.id
                    : PendingCorrection.anchorNode.qrPayload;
                lastRelocalizedTimestamps[cooldownKey] = Time.time;
            }

            HasPendingCorrection = false;
            string hint = "Pending correction dismissed by user.";
            SetScanHint(hint);
            debugStatusMessage = hint;
            Debug.Log("[QRAnchorRelocalizer] Pending re-scan dismissed.");
            OnPendingRelocalizationResolved?.Invoke();
        }

        /// <summary>
        /// Lets the next scan of any sign through immediately. Used when the user opens the scan screen on purpose;
        /// the per-anchor cooldown still prevents repeated snapping while a sign stays in view during navigation.
        /// </summary>
        public void ClearScanCooldowns()
        {
            lastRelocalizedTimestamps.Clear();
        }

        public void ResetRelocalization()
        {
            if (activeLerpCoroutine != null)
            {
                StopCoroutine(activeLerpCoroutine);
                activeLerpCoroutine = null;
            }
            IsRelocalized = false;
            ActiveAnchorId = null;
            HasPendingCorrection = false;
            lastRelocalizedTimestamps.Clear();
            ResetAccumulator("Full reset");
            Debug.Log("[QRAnchorRelocalizer] Relocalization state fully reset.");
        }

        private void ResetAccumulator(string reason)
        {
            if (currentBuffer != null && verboseLogging)
            {
                Debug.Log($"[QRAnchorRelocalizer] Reset accumulator: {reason}");
            }
            currentBuffer = null;
            currentObservedImage = null;
            debugAccumProgress = 0f;
            windowUnsteady = false;
        }

        private CampusNode FindAnchorNode(string qrPayload)
        {
            if (MapDataManager.Instance == null || MapDataManager.Instance.CurrentMap == null)
                return null;

            var nodes = MapDataManager.Instance.CurrentMap.nodes;
            return nodes.Find(n => n.nodeType == NodeType.QRAnchor && n.qrPayload == qrPayload);
        }

        /// <summary>
        /// Verifies bidirectional pairing between CampusImageLibrary and map QRAnchor nodes.
        /// </summary>
        public void ValidateLibraryAndMap()
        {
            if (imageManager == null)
                return;

            XRReferenceImageLibrary library =
                imageManager.referenceLibrary as XRReferenceImageLibrary;
            if (library == null)
            {
                Debug.LogWarning(
                    "[QRAnchorRelocalizer] ARTrackedImageManager has no XRReferenceImageLibrary assigned."
                );
                return;
            }

            var map = MapDataManager.Instance != null ? MapDataManager.Instance.CurrentMap : null;
            if (map == null || map.nodes == null)
                return;

            // 1. Check each QRAnchor node exists in image library
            foreach (var node in map.nodes)
            {
                if (node.nodeType == NodeType.QRAnchor)
                {
                    bool foundInLibrary = false;
                    for (int i = 0; i < library.count; i++)
                    {
                        if (library[i].name == node.qrPayload)
                        {
                            foundInLibrary = true;
                            break;
                        }
                    }

                    if (!foundInLibrary)
                    {
                        Debug.LogWarning(
                            $"<color=orange>[QRAnchorRelocalizer] VALIDATION MISMATCH:</color> Map QRAnchor '{node.label}' (payload '{node.qrPayload}') has NO matching entry in CampusImageLibrary!"
                        );
                    }
                }
            }

            // 2. Check each library entry is mapped to a node
            for (int i = 0; i < library.count; i++)
            {
                string libImgName = library[i].name;
                bool foundInMap = map.nodes.Exists(n =>
                    n.nodeType == NodeType.QRAnchor && n.qrPayload == libImgName
                );
                if (!foundInMap && verboseLogging)
                {
                    Debug.Log(
                        $"[QRAnchorRelocalizer] Notice: Library image '{libImgName}' is currently unused in the active map."
                    );
                }
            }

            // Check legacy anchors
            CampusMapData.ValidateMapAnchors(map, out _);
        }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
        /// <summary>True when the QR debug panel is allowed (Inspector: Show Debug Overlay).</summary>
        public bool DebugPanelEnabled => showDebugOverlay;

        /// <summary>True while a suspicious re-scan waits for Confirm/Dismiss; the overlay then shows this panel.</summary>
        public bool NeedsDebugAttention => HasPendingCorrection;

        /// <summary>QR debug panel content, drawn by Diagnostics.DebugOverlay ("QR" button).</summary>
        public void DrawDebugPanel()
        {
            DebugOverlay.Header("QR Anchor Relocalizer");
            DebugOverlay.Line($"Marker: {debugMarkerName} ({debugTrackingState})");
            DebugOverlay.Line($"Distance: {debugDistance:F2} m (allowed {scanMinDistance:F1}-{scanMaxDistance:F1} m)");
            DebugOverlay.Line($"Angle: {debugViewingAngle:F1}\u00B0 / {scanMaxAngleFromStraight:F1}\u00B0 | Turn: {smoothedTurnSpeed:F0}\u00B0/s");
            DebugOverlay.Line($"Heading: {debugHeading:F1}\u00B0 | Accum: {(debugAccumProgress * 100f):F0}%");
            DebugOverlay.Line($"Status: {debugStatusMessage}");
            DebugOverlay.Line($"Map relocalized: {(IsRelocalized ? $"YES ({ActiveAnchorId})" : "NO")}");
            DebugOverlay.Line($"Last correction: \u0394Pos={debugLastPosCorrection.magnitude:F2} m, \u0394Yaw={debugLastYawCorrection:F1}\u00B0");

            if (HasPendingCorrection)
            {
                GUILayout.Space(8f);
                Color previousColor = GUI.color;
                GUI.color = Color.yellow;
                DebugOverlay.Line("<b>SUSPICIOUS RE-SCAN DETECTED</b>");
                DebugOverlay.Line($"Dist error: {PendingCorrection.horizontalDistanceDiscrepancy:F2} m | Yaw error: {PendingCorrection.yawDiscrepancyDegrees:F1}\u00B0");
                GUI.color = previousColor;

                GUILayout.BeginHorizontal();
                if (DebugOverlay.ActionButton("Confirm Overwrite"))
                {
                    ConfirmPendingRelocalization();
                }
                if (DebugOverlay.ActionButton("Dismiss"))
                {
                    DismissPendingRelocalization();
                }
                GUILayout.EndHorizontal();
            }
        }
#endif
    }
}
