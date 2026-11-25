using System.Collections.Generic;
using CampusNavigation.Admin;
using CampusNavigation.Data;
using CampusNavigation.Localization;
using CampusNavigation.Pathfinding;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
// UnityEngine also defines LocationInfo (GPS); this file means the directory entry.
using LocationInfo = CampusNavigation.Data.LocationInfo;

namespace CampusNavigation.Navigation
{
    public class UserNavigationUI : MonoBehaviour
    {
        [Header("Dependencies")]
        [SerializeField]
        private NavigationSessionManager sessionManager;

        [SerializeField]
        private AStarPathfinder pathfinder;

        [SerializeField]
        private QRAnchorRelocalizer relocalizer;

        [SerializeField]
        private Transform mapRoot;

        [Header("Workflow Panels")]
        [Tooltip("The welcome/intro screen (your unpacked StartPanel)")]
        [SerializeField]
        private GameObject startPanel;

        [Tooltip("The screen instructing user to point camera at the QR sign")]
        [SerializeField]
        private GameObject scanPromptPanel;

        [Tooltip("The destination dropdown + Go button panel")]
        [SerializeField]
        private GameObject searchPanel;

        [Tooltip("The walking navigation banner showing distance + Cancel")]
        [SerializeField]
        private GameObject activeNavPanel;

        [Header("Scan Prompt Controls")]
        [SerializeField]
        private Button cancelScanButton;

        [Header("Start Panel Controls")]
        [SerializeField]
        private Button beginButton;

        [SerializeField]
        private Button bypassButton;

        [Header("Search Controls")]
        [SerializeField]
        private TMP_Dropdown destinationDropdown;

        [SerializeField]
        private Button startNavButton;

        [SerializeField]
        private TextMeshProUGUI statusFeedbackText;

        [SerializeField]
        private TextMeshProUGUI anchorStatusText; // Shows e.g. "Anchored: Main Entrance ✓"

        [Header("Active Navigation Controls")]
        [SerializeField]
        private TextMeshProUGUI destinationNameText;

        [SerializeField]
        private TextMeshProUGUI distanceText;

        [SerializeField]
        private Button cancelNavButton;

        [Header("Location Info & Office Hours")]
        [SerializeField]
        private CampusLocationDatabase locationDatabase;

        [SerializeField]
        private GameObject officeHoursPanel;

        [SerializeField]
        private TextMeshProUGUI officeHoursText;

        [Header("Directory Search (Step 14) - leave empty to keep the dropdown")]
        [Tooltip("Search box. When this, Results Content and Result Item Template are assigned, the search list replaces the dropdown.")]
        [SerializeField]
        private TMP_InputField searchInputField;

        [Tooltip("Parent (e.g. a Horizontal Layout Group) that the category tabs are created under.")]
        [SerializeField]
        private Transform categoryTabContainer;

        [Tooltip("Inactive template tab button (with a TextMeshProUGUI child) inside the tab container.")]
        [SerializeField]
        private Button categoryTabTemplate;

        [Tooltip("ScrollRect Content (with a Vertical Layout Group) that result rows are created under.")]
        [SerializeField]
        private Transform resultsContent;

        [Tooltip("Inactive template result button inside Results Content. First TextMeshProUGUI child = office name, second (optional) = building/floor.")]
        [SerializeField]
        private Button resultItemTemplate;

        [Tooltip("Shown when no destination matches the search.")]
        [SerializeField]
        private TextMeshProUGUI noResultsText;

        [SerializeField]
        private Color tabSelectedColor = new Color32(0x00, 0x7A, 0xFF, 0xFF);

        [SerializeField]
        private Color tabSelectedTextColor = Color.white;

        [SerializeField]
        private Color tabNormalColor = new Color32(0xE5, 0xE5, 0xEA, 0xFF);

        [SerializeField]
        private Color tabNormalTextColor = new Color32(0x1C, 0x1C, 0x1E, 0xFF);

        [Header("Arrival Card (Step 14)")]
        [Tooltip("Panel shown on arrival. Leave empty to keep the plain 'You have arrived' message.")]
        [SerializeField]
        private GameObject arrivalPanel;

        [SerializeField]
        private TextMeshProUGUI arrivalTitleText;

        [SerializeField]
        private TextMeshProUGUI arrivalDetailText;

        [SerializeField]
        private Button arrivalCloseButton;

        // Tabs: All | Academic | Offices | Facilities ("All" is created separately)
        private static readonly DestinationTab[] TabCategories =
        {
            DestinationTab.Academic,
            DestinationTab.Offices,
            DestinationTab.Facilities
        };

        private readonly List<GameObject> spawnedResultRows = new List<GameObject>();
        private readonly List<Button> spawnedTabs = new List<Button>();
        private readonly List<DestinationTab?> spawnedTabCategories = new List<DestinationTab?>();
        private DestinationTab? selectedCategory; // null = All
        private string searchQuery = "";

        private bool UseDirectorySearch =>
            searchInputField != null && resultsContent != null && resultItemTemplate != null;

        private List<CampusNode> availableDestinations = new List<CampusNode>();

        /// <summary>
        /// One row of the destination list: a recorded landmark (building entrance) or an office from the
        /// Location Database that routes to its building's entrance landmark.
        /// </summary>
        private sealed class DestinationItem
        {
            public CampusNode Node;      // where the route ends (the entrance landmark)
            public string Name;          // what the visitor picked ("Registrar")
            public LocationInfo Info;    // its details (category, building, floor, room, hours), or null
            public bool IsOffice;        // true: an office inside the building, not the landmark itself
        }

        /// <summary>The destination picked last (kept after navigation stops, for arrival and resume).</summary>
        private DestinationItem currentItem;
        private readonly HashSet<LocationInfo> warnedUnlinkedEntries = new HashSet<LocationInfo>();

        // Scanner frame colours: white = no sign, orange = sign seen but not readable from here, green = hold still
        private static readonly Color FrameWarnColor = new Color32(0xFF, 0x9F, 0x0A, 0xFF);
        private static readonly Color FrameGoodColor = new Color32(0x34, 0xC7, 0x59, 0xFF);
        private UnityEngine.UI.Image[] scannerFrameCorners;
        private Color[] scannerFrameBaseColors;
        private RectTransform scannerFrameRect;
        private readonly Vector3[] frameWorldCorners = new Vector3[4];
        private TextMeshProUGUI cachedScanHintText;

        // Parts of the restyled navigation banner, found by name under activeNavPanel
        // (created by Tools > Campus Nav > 3. Restyle Visitor Screens). Null on the old banner.
        private GameObject navHoursChip;
        private TextMeshProUGUI navHoursLabel;
        private GameObject navPlaceChip;
        private TextMeshProUGUI navPlaceLabel;
        private RectTransform navProgressFill;
        private RectTransform navCard;
        private RectTransform navProgressTrack;
        private float navCardFullHeight;
        private Vector2 navTrackBasePos;
        private const float NavChipRowHeight = 76f; // chip row + gap; removed when there are no chips
        private readonly Vector3[] navBannerCorners = new Vector3[4];
        private bool HasChipBanner => navHoursChip != null || navPlaceChip != null;
        private string lastScanHint = "";

        // Step 15.1: AR tracking hint while navigating
        private const string TrackingHintMessage = "Move slowly and keep the camera pointed at the path.";
        private const float TrackingHintDelaySeconds = 1f;
        private float trackingProblemSince = -1f;

        // Chest-height reminders: after a QR scan, briefly at navigation start, and while navigating
        // when the phone points at the sky or straight down for a while
        private const string ChestHeightTip = "Keep your phone at chest height, camera facing ahead.";
        private const string PoseHintMessage = "Hold your phone at chest height so the arrows stay in place.";
        private const float StartTipSeconds = 4f;
        private const float PoseHintDelaySeconds = 3f;
        private const float PoseHintCooldownSeconds = 20f;
        private const float PointingUpLimit = 0.6f;      // camera forward.y above this: aimed at the sky (~37 deg up)
        private const float PointingDownLimit = -0.94f;  // below this: aimed almost straight down (~70 deg down)
        private float poseProblemSince = -1f;
        private float lastPoseHintHiddenAt = -999f;
        private string shownHint;                        // hint currently shown (status card or feedback text), or null

        // Status card at the top of the screen: one message at a time, each caller uses its own key
        private CampusNavigation.UI.StatusCard statusCard;
        private const string CardScan = "scan";       // live guidance on the scan screen
        private const string CardSelect = "select";   // "Scan successful!" while choosing a destination
        private const string CardTrack = "track";     // tracking / phone-pose warnings while navigating
        private const string CardInfo = "info";       // short-lived notes (navigation start, battery, arrival)
        private string timedFeedbackMessage;
        private float timedFeedbackExpiresAt = -1f;

        // Step 15.2: low-battery warning, once per app run
        private const float LowBatteryLevel = 0.15f;
        private static bool lowBatteryWarned;
        private AdminUIController adminController;

        private void Awake()
        {
            if (scanPromptPanel != null)
            {
                cachedScanHintText = scanPromptPanel.GetComponentInChildren<TextMeshProUGUI>();
            }
        }

        private void Start()
{
            EnsureStatusCard();
            HideOldHintPill();
            FindBannerParts();
            if (sessionManager == null)
                sessionManager = NavigationSessionManager.Instance;
            if (pathfinder == null)
                pathfinder = AStarPathfinder.Instance;
            if (relocalizer == null)
                relocalizer = QRAnchorRelocalizer.Instance;

            // Button listeners
            if (beginButton != null)
                beginButton.onClick.AddListener(OnBeginClicked);

            if (bypassButton != null)
                bypassButton.onClick.AddListener(ShowSearchPanel);

            if (startNavButton != null)
                startNavButton.onClick.AddListener(OnStartNavClicked);

            if (cancelNavButton != null)
                cancelNavButton.onClick.AddListener(OnCancelNavClicked);

            if (cancelScanButton != null)
                cancelScanButton.onClick.AddListener(OnCancelScanClicked);

            if (arrivalCloseButton != null)
                arrivalCloseButton.onClick.AddListener(HideArrivalCard);
            HideArrivalCard();

            SetupDirectorySearch();

            // Relocalization listener (when QR code is scanned)
            if (relocalizer != null)
            {
                relocalizer.OnAnchorScanAccepted += OnQRAnchorScanned; // every accepted scan, incl. the same sign again
                relocalizer.OnSuspiciousRelocalizationDetected += OnSuspiciousRelocalization;
                relocalizer.OnPendingRelocalizationResolved += OnSuspiciousRelocalizationResolved;
            }

            // Navigation events
            if (sessionManager != null)
            {
                sessionManager.OnNavigationFailed += ShowFeedbackMessage;
                sessionManager.OnDestinationReached += OnReachedDestination;
                sessionManager.OnNavigationEnded += HandleNavigationEnded;
                sessionManager.OnNavigationInterrupted += HandleNavigationInterrupted;
            }

            if (relocalizer != null)
            {
                relocalizer.OnScanHintChanged += UpdateScanHintUI;
                relocalizer.OnSessionReset += HandleSessionReset;

                // Sync the scan prompt text once with whatever hint is already active
                UpdateScanHintUI(relocalizer.ScanHint);
            }

            if (pathfinder != null)
{
                pathfinder.OnGraphInitialized += HandleGraphReady;
                if (
                    pathfinder.IsGraphReady
                    && MapDataManager.Instance != null
                    && MapDataManager.Instance.CurrentMap != null
                )
                {
                    HandleGraphReady();
                }
            }

            // Start on Phase 1: Welcome screen
            ShowStartPanel();
        }

        private void OnDestroy()
        {
            if (pathfinder != null)
                pathfinder.OnGraphInitialized -= HandleGraphReady;

            if (relocalizer != null)
            {
                relocalizer.OnAnchorScanAccepted -= OnQRAnchorScanned;
                relocalizer.OnSuspiciousRelocalizationDetected -= OnSuspiciousRelocalization;
                relocalizer.OnPendingRelocalizationResolved -= OnSuspiciousRelocalizationResolved;
                relocalizer.OnScanHintChanged -= UpdateScanHintUI;
                relocalizer.OnSessionReset -= HandleSessionReset;
            }

            if (sessionManager != null)
            {
                sessionManager.OnNavigationFailed -= ShowFeedbackMessage;
                sessionManager.OnDestinationReached -= OnReachedDestination;
                sessionManager.OnNavigationEnded -= HandleNavigationEnded;
                sessionManager.OnNavigationInterrupted -= HandleNavigationInterrupted;
            }

            if (searchInputField != null)
                searchInputField.onValueChanged.RemoveListener(OnSearchTextChanged);
        }

        /// <summary>
        /// Full AR session reset (re-init / app resume): return visitors to the welcome screen,
        /// unless an admin is currently working in the admin panel.
        /// </summary>
        private void HandleSessionReset()
        {
            if (adminController == null)
                adminController = FindFirstObjectByType<AdminUIController>();

            if (adminController != null && adminController.IsAdminPanelActive)
                return;

            // Navigation was interrupted by this reset: go straight to the scanner to resume
            if (sessionManager != null && sessionManager.HasInterruptedNavigation)
            {
                ShowScanPromptPanel();
                return;
            }

            ShowStartPanel();
        }

        /// <summary>
        /// Step 15.1: AR tracking was reset mid-route. The arrows are gone; ask for a QR scan and
        /// resume to the same destination afterwards (see OnQRAnchorScanned).
        /// </summary>
        private void HandleNavigationInterrupted(CampusNode destination)
        {
            HideTrackingHint();
            UpdateScanHintUI(lastScanHint); // add "AR tracking was lost ... continue to <destination>"
            if (IsAdminOpen())
                return;
            ShowScanPromptPanel();
        }

        /// <summary>Cancel on the scan screen also forgets a destination waiting to resume.</summary>
        private void OnCancelScanClicked()
        {
            if (sessionManager != null)
                sessionManager.ClearInterruptedNavigation();
            UpdateScanHintUI(lastScanHint);
            ShowStartPanel();
        }

        private void OnSuspiciousRelocalization(QRAnchorRelocalizer.PendingRelocalization pending)
        {
            ShowFeedbackMessage($"Large discrepancy detected for '{pending.anchorNode.label}' ({pending.horizontalDistanceDiscrepancy:F1}m, {pending.yawDiscrepancyDegrees:F1}°). Rescan or confirm via overlay.");
        }

        private void OnSuspiciousRelocalizationResolved()
        {
            if (statusFeedbackText != null && statusFeedbackText.text.Contains("Large discrepancy"))
            {
                statusFeedbackText.text = "";
            }
        }

        private void HandleNavigationEnded()
        {
            // Never pull a visitor panel up over the Admin sheet
            if (IsAdminOpen())
                return;

            HideTrackingHint();

            // Interrupted by an AR tracking reset: HandleNavigationInterrupted opens the scanner
            if (sessionManager != null && sessionManager.HasInterruptedNavigation)
                return;

            // When navigation is canceled or finished, return to search if aligned, otherwise start
            if (relocalizer != null && relocalizer.IsRelocalized)
            {
                // Keep any status message (e.g. "You have arrived") set just before navigation ended
                ShowSearchPanelInternal(false);
            }
            else
            {
                ShowStartPanel();
            }
        }

        private void UpdateScanHintUI(string hint)
        {
            lastScanHint = hint ?? "";
            if (cachedScanHintText == null)
                return;

            // While a destination is waiting to resume, explain why the scanner is open
            if (sessionManager != null && sessionManager.HasInterruptedNavigation)
            {
                cachedScanHintText.text =
                    $"AR tracking was lost. Scan a nearby QR code to continue to {ResumeLabel()}."
                    + (string.IsNullOrEmpty(lastScanHint) ? "" : $"\n<size=85%>{lastScanHint}</size>");
            }
            else
            {
                cachedScanHintText.text = lastScanHint;
            }
        }

        /// <summary>
        /// Step 15.1: while navigating, show a short hint when ARCore reports a tracking problem
        /// (too much motion, too few features, too little light) for more than a second, or when the
        /// phone points at the sky or straight down for more than a few seconds (chest-height reminder,
        /// at most once every PoseHintCooldownSeconds). Tracking problems take priority.
        /// A full tracking loss is handled by the session reset instead (navigation is interrupted).
        /// </summary>
        private void UpdateTrackingHint()
        {
            var reason = UnityEngine.XR.ARFoundation.ARSession.notTrackingReason;
            bool trackingProblem =
                UnityEngine.XR.ARFoundation.ARSession.state == UnityEngine.XR.ARFoundation.ARSessionState.SessionTracking
                && (reason == UnityEngine.XR.ARSubsystems.NotTrackingReason.ExcessiveMotion
                    || reason == UnityEngine.XR.ARSubsystems.NotTrackingReason.InsufficientFeatures
                    || reason == UnityEngine.XR.ARSubsystems.NotTrackingReason.InsufficientLight);
            bool badPose = IsPhonePoorlyHeld();

            string wanted = null;

            if (trackingProblem)
            {
                if (trackingProblemSince < 0f) trackingProblemSince = Time.time;
                if (Time.time - trackingProblemSince >= TrackingHintDelaySeconds)
                    wanted = TrackingHintMessage;
            }
            else
            {
                trackingProblemSince = -1f;
            }

            if (badPose)
            {
                if (poseProblemSince < 0f) poseProblemSince = Time.time;
                bool offCooldown = shownHint == PoseHintMessage
                                   || Time.time - lastPoseHintHiddenAt >= PoseHintCooldownSeconds;
                if (wanted == null && offCooldown && Time.time - poseProblemSince >= PoseHintDelaySeconds)
                    wanted = PoseHintMessage;
            }
            else
            {
                poseProblemSince = -1f;
            }

            if (wanted == shownHint)
                return;

            ClearShownHint();
            if (wanted != null)
            {
                if (wanted == TrackingHintMessage)
                    ShowCard(CardTrack, CampusNavigation.UI.StatusCard.Kind.Warning, "Please move slowly",
                        "Keep the camera pointed at the path.", 0f, wanted);
                else
                    ShowCard(CardTrack, CampusNavigation.UI.StatusCard.Kind.Warning, "Hold your phone up",
                        "Please keep the device at chest height so the arrows stay in place.", 0f, wanted);
                shownHint = wanted;
            }
        }

        /// <summary>True when the camera points at the sky or almost straight down.</summary>
        private static bool IsPhonePoorlyHeld()
        {
            Camera cam = Camera.main;
            if (cam == null) return false;
            float y = cam.transform.forward.y;
            return y > PointingUpLimit || y < PointingDownLimit;
        }

        private void ClearShownHint()
        {
            if (shownHint == null)
                return;
            if (statusFeedbackText != null && statusFeedbackText.text == shownHint)
                statusFeedbackText.text = "";
            statusCard?.Hide(CardTrack);
            if (shownHint == PoseHintMessage)
                lastPoseHintHiddenAt = Time.time;
            shownHint = null;
        }

        private void HideTrackingHint()
        {
            trackingProblemSince = -1f;
            poseProblemSince = -1f;
            ClearShownHint();
        }

        /// <summary>
        /// Colours the corner brackets of the scan screen's "Scanner Frame" by scan quality, so the user can
        /// see when the sign is framed well: white (no sign), orange (move/face/turn as the hint says),
        /// green (good: hold still until it snaps).
        /// </summary>
        private void UpdateScannerFrame()
        {
            if (scanPromptPanel == null || !scanPromptPanel.activeInHierarchy || relocalizer == null)
                return;

            if (scannerFrameCorners == null)
            {
                Transform frame = scanPromptPanel.transform.Find("Scanner Frame");
                scannerFrameRect = frame as RectTransform;
                if (frame == null)
                {
                    scannerFrameCorners = new UnityEngine.UI.Image[0];
                    return;
                }
                var corners = new List<UnityEngine.UI.Image>();
                foreach (Transform child in frame)
                {
                    if (child.name == "Scanning Line") continue;
                    var img = child.GetComponent<UnityEngine.UI.Image>();
                    if (img != null) corners.Add(img);
                }
                scannerFrameCorners = corners.ToArray();
                scannerFrameBaseColors = new Color[scannerFrameCorners.Length];
                for (int i = 0; i < scannerFrameCorners.Length; i++)
                    scannerFrameBaseColors[i] = scannerFrameCorners[i].color;
            }

            // Tell the scanner where the frame is on screen: a sign only counts when it is fully inside
            if (scannerFrameRect != null)
            {
                scannerFrameRect.GetWorldCorners(frameWorldCorners);
                Canvas canvas = scannerFrameRect.GetComponentInParent<Canvas>();
                Camera uiCamera = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
                Vector2 min = new Vector2(float.MaxValue, float.MaxValue);
                Vector2 max = new Vector2(float.MinValue, float.MinValue);
                foreach (Vector3 wc in frameWorldCorners)
                {
                    Vector2 sp = RectTransformUtility.WorldToScreenPoint(uiCamera, wc);
                    min = Vector2.Min(min, sp);
                    max = Vector2.Max(max, sp);
                }
                relocalizer.SetScanFrameScreenRect(Rect.MinMaxRect(min.x, min.y, max.x, max.y));
            }

            for (int i = 0; i < scannerFrameCorners.Length; i++)
            {
                Color target = !relocalizer.IsSignInView ? scannerFrameBaseColors[i]
                    : relocalizer.IsScanQualityOk ? FrameGoodColor
                    : FrameWarnColor;
                if (scannerFrameCorners[i].color != target)
                    scannerFrameCorners[i].color = target;
            }
        }

        /// <summary>Shows a message in the feedback line and clears it after the given time (if still shown).</summary>
        private void ShowTimedFeedback(string message, float seconds)
        {
            ShowFeedbackMessage(message);
            timedFeedbackMessage = message;
            timedFeedbackExpiresAt = Time.time + seconds;
        }

        /// <summary>
        /// Step 15.2: warn once per app run when navigation starts on a low battery that is not charging.
        /// batteryLevel is -1 when the platform can't report it (e.g. some Editors); no warning then.
        /// </summary>
        private void WarnIfLowBattery()
        {
            if (lowBatteryWarned)
                return;

            float level = SystemInfo.batteryLevel;
            BatteryStatus status = SystemInfo.batteryStatus;
            if (level < 0f || level >= LowBatteryLevel)
                return;
            if (status == BatteryStatus.Charging || status == BatteryStatus.Full)
                return;

            lowBatteryWarned = true;
            int percent = Mathf.RoundToInt(level * 100f);
            ShowCard(CardInfo, CampusNavigation.UI.StatusCard.Kind.Warning, "Battery is low",
                $"{percent}% left. AR navigation uses a lot of power.", 5f,
                $"Battery low ({percent}%). AR navigation uses a lot of power.");
        }

        private void Update()
        {
            UpdateScannerFrame();

            if (statusCard != null)
            {
                if (IsAdminOpen())
                    statusCard.HideAll(); // Admin has its own status box
                else
                    UpdateScanCard();
                statusCard.SetMinTop(NavBannerBottomFromTop());
            }

            if (timedFeedbackExpiresAt > 0f && Time.time >= timedFeedbackExpiresAt)
            {
                if (statusFeedbackText != null && statusFeedbackText.text == timedFeedbackMessage)
                    statusFeedbackText.text = "";
                timedFeedbackExpiresAt = -1f;
                timedFeedbackMessage = null;
            }

            if (sessionManager != null && sessionManager.IsNavigating)
            {
                if (distanceText != null)
                {
                    distanceText.text = FormatDistance(sessionManager.RemainingDistance);
                }
                UpdateRouteProgress();
                UpdateTrackingHint();
            }

            // Before a QR scan, tell visitors how to start: navigation on the phone requires a QR sign scan.
            // (After a scan, OnQRAnchorScanned shows "Location Verified: ...".)
            if (anchorStatusText != null)
            {
                bool isPrecision = relocalizer != null && relocalizer.IsRelocalized;
                if (!isPrecision)
                {
                    anchorStatusText.text = "<color=#7A4700>Scan a QR code first to start navigation</color>";
                }
            }
}

        /// <summary>
        /// Remaining distance only: "120 m" or "1.2 km". (No walking-time estimate: walking speeds vary,
        /// so the estimate is left out by design; see the manuscript's delimitations.)
        /// </summary>
        private static string FormatDistance(float meters)
        {
            meters = Mathf.Max(0f, meters);
            return meters < 1000f
                ? $"{Mathf.RoundToInt(meters)} m"
                : $"{(meters / 1000f).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} km";
        }

        // ================= FLOW CONTROLLERS =================
        /// <summary>
        /// Used in Editor to simulate having scanned the nearest QR anchor/node at the current camera position.
        /// This ensures the map aligns to the user's current intent instead of just snapping the origin.
        /// </summary>
        public void SimulateScanAtCurrentLocation()
        {
            Transform cam = Camera.main != null ? Camera.main.transform : null;
            if (
                cam == null
                || MapDataManager.Instance == null
                || MapDataManager.Instance.CurrentMap == null
            )
            {
                Debug.LogWarning(
                    "[UserNavigationUI] Cannot simulate: Map not loaded or Camera missing."
                );
                return;
            }

            // Find MapRoot if not assigned
            if (mapRoot == null)
            {
                GameObject go = GameObject.Find("MapRoot");
                if (go != null)
                    mapRoot = go.transform;
            }

            if (mapRoot == null)
            {
                Debug.LogError(
                    "[UserNavigationUI] MapRoot not found. Please assign it in the Inspector."
                );
                return;
            }

            // 1. Find the nearest node in the map to use as our "Simulated QR Anchor"
            // We use the camera's current local position relative to the map's current placement
            CampusNode anchorNode = null;
            if (pathfinder != null)
            {
                Vector3 localCamPos = mapRoot.InverseTransformPoint(cam.position);
                anchorNode = pathfinder.FindNearestNode(localCamPos);
            }

            // Fallback to the first node if none found
            if (anchorNode == null && MapDataManager.Instance.CurrentMap.nodes.Count > 0)
            {
                anchorNode = MapDataManager.Instance.CurrentMap.nodes[0];
            }

            if (anchorNode != null)
            {
                // 2. Relocalize MapRoot so that anchorNode.localPosition coincides with cam.position
                // Rotation (Yaw only)
                float recordedYaw = anchorNode.qrFacingEuler.y;
                float currentYaw = cam.eulerAngles.y;
                float deltaYaw = currentYaw - recordedYaw;

                mapRoot.rotation = Quaternion.Euler(0f, deltaYaw, 0f);

                // Translation
                Vector3 rotatedLocalPos = mapRoot.rotation * anchorNode.localPosition;
                mapRoot.position = cam.position - rotatedLocalPos;

                Debug.Log(
                    $"[UserNavigationUI] Simulated Scan: Aligned map to node '{anchorNode.label}' ({anchorNode.id}) at camera position."
                );
            }

            ShowSearchPanel();
        }

        /// <summary>
        /// Phase 1: Student taps "Begin" on the welcome screen.
        /// </summary>
        private void OnBeginClicked()
        {
            // The button says "Scan QR Code": always open the scanner, even if the map was aligned earlier
            // (e.g. by a sign seen while recording). A fresh scan also resets any drift.
            ShowScanPromptPanel();
        }

        /// <summary>
        /// Phase 2: Called automatically when the physical QR code is detected by ARCore.
        /// </summary>
        private void OnQRAnchorScanned(string anchorNodeId)
        {
            CampusNode anchorNode = MapDataManager.Instance?.CurrentMap?.nodes.Find(n => n.id == anchorNodeId);
            string label = anchorNode != null ? anchorNode.label : "QR Anchor";

            Debug.Log($"[UserNavigationUI] QR Anchor verified: {label}.");

#if UNITY_ANDROID && !UNITY_EDITOR
            Handheld.Vibrate();
#endif

            if (anchorStatusText != null)
            {
                // Visitors lower the phone right after a scan to pick a destination: remind them how to hold it
                anchorStatusText.text = $"✓ Location Verified: {label}";
            }

            // Recording a QR anchor in Admin also triggers this event: stay in Admin, don't open the search sheet
            if (IsAdminOpen())
                return;

            // Do not interrupt active navigation with the search panel
            if (sessionManager != null && sessionManager.IsNavigating)
            {
                ShowCard(CardInfo, CampusNavigation.UI.StatusCard.Kind.Success, "Back on track!",
                    $"Your position was updated at {label}.", 3f, $"Resynchronized to {label}");
                return;
            }

            // Step 15.1: navigation was interrupted by an AR tracking reset; resume to the same destination
            if (sessionManager != null && sessionManager.HasInterruptedNavigation)
            {
                string resumeId = sessionManager.InterruptedDestinationId;
                CampusNode resumeDest = MapDataManager.Instance?.CurrentMap?.nodes.Find(n => n.id == resumeId);
                // Resume to the same office the visitor picked (not just its building entrance)
                DestinationItem resumeItem = resumeDest == null ? null
                    : currentItem != null && currentItem.Node != null && currentItem.Node.id == resumeId
                        ? currentItem
                        : ItemForNode(resumeDest);
                if (resumeItem != null && TryStartNavigationTo(resumeItem))
                    return; // StartNavigation cleared the remembered destination

                // Destination no longer in the map, or no route from here: show the destination list
                sessionManager.ClearInterruptedNavigation();
                UpdateScanHintUI(lastScanHint);
                ShowSearchPanelInternal(false);
                return;
            }

            // Only the scan screen moves on to the destination list (that's where the visitor asked to scan)
            if (scanPromptPanel != null && scanPromptPanel.activeInHierarchy)
            {
                ShowSearchPanel();
                // Stays while the destination list is open (hidden by SetPanelState when it closes)
                ShowCard(CardSelect, CampusNavigation.UI.StatusCard.Kind.Success, "Scan successful!",
                    "Please keep the device steady while selecting a destination.", 0f, null);
            }
        }

        /// <summary>True while the Admin panel is on screen: background events must not switch visitor panels.</summary>
        private bool IsAdminOpen()
        {
            if (adminController == null)
                adminController = FindFirstObjectByType<AdminUIController>(FindObjectsInactive.Include);
            return adminController != null && adminController.IsAdminPanelActive;
        }

        /// <summary>
        /// Phase 3: Student selects a building and taps "Go".
        /// </summary>
        private void OnStartNavClicked()
        {
            if (
                availableDestinations.Count == 0
                || destinationDropdown == null
                || sessionManager == null
            )
                return;

            int selectedIndex = destinationDropdown.value;
            if (selectedIndex < 0 || selectedIndex >= availableDestinations.Count)
                return;

            StartNavigationTo(availableDestinations[selectedIndex]);
        }

        /// <summary>
        /// Shared by the dropdown Go button and the directory result rows.
        /// </summary>
        private void StartNavigationTo(CampusNode chosenDest)
        {
            TryStartNavigationTo(chosenDest);
        }

        private void StartNavigationTo(DestinationItem item)
        {
            TryStartNavigationTo(item);
        }

        private bool TryStartNavigationTo(CampusNode chosenDest)
        {
            return chosenDest != null && TryStartNavigationTo(ItemForNode(chosenDest));
        }

        private bool TryStartNavigationTo(DestinationItem item)
        {
            if (item == null || item.Node == null || sessionManager == null)
                return false;

            // The route always ends at the landmark (for an office: its building's entrance)
            bool success = sessionManager.StartNavigation(item.Node.id);

            if (success)
            {
                currentItem = item;
                UpdateScanHintUI(lastScanHint); // drop the "AR tracking was lost" text
                ShowActiveNavPanel(item.Name);
                if (statusCard != null)
                    statusCard.Show(CardInfo, CampusNavigation.UI.StatusCard.Kind.Info, "Let's go!",
                        "Please keep the device at chest height and follow the arrows.", StartTipSeconds);
                else
                    ShowTimedFeedback(ChestHeightTip, StartTipSeconds);
                WarnIfLowBattery(); // a low-battery warning replaces the tip (more important)
            }
            return success;
        }

        /// <summary>
        /// Phase 4: Student cancels active navigation.
        /// </summary>
        private void OnCancelNavClicked()
        {
            if (sessionManager != null)
            {
                sessionManager.StopNavigation();
            }
            ShowSearchPanelInternal(true);
        }

        private void OnReachedDestination()
        {
            if (IsAdminOpen())
                return;

            // CurrentDestination is still set here: this event fires before StopNavigation clears it.
            DestinationItem destination = ActiveItem();

            // Don't clear status here, then set the arrival message after the panel switch.
            // (HandleNavigationEnded also calls ShowSearchPanelInternal(false) right after this event.)
            ShowSearchPanelInternal(false);
            ShowCard(CardInfo, CampusNavigation.UI.StatusCard.Kind.Success, "You've arrived!",
                destination != null ? destination.Name : "", 5f, "You have arrived at your destination!");
            ShowArrivalCard(destination);
        }

        // ================= ARRIVAL CARD =================

        private void ShowArrivalCard(DestinationItem destination)
        {
            if (arrivalPanel == null)
                return;

            LocationInfo info = destination?.Info;
            string officeName = destination == null ? "your destination" : destination.Name;

            // Building whose entrance was reached: the entry's Building, else (for an office) the entrance landmark's name
            string building = info != null && !string.IsNullOrWhiteSpace(info.building)
                ? info.building.Trim()
                : destination != null && destination.IsOffice ? DisplayName(destination.Node) : null;

            if (arrivalTitleText != null)
            {
                arrivalTitleText.text = building != null
                    ? $"You've reached the {building} entrance"
                    : "You've arrived!";
            }

            if (arrivalDetailText != null)
            {
                List<string> lines = new List<string> { $"<b>{officeName}</b>" };

                if (info != null)
                {
                    List<string> where = new List<string>();
                    if (!string.IsNullOrWhiteSpace(info.floor))
                        where.Add(info.FloorDisplay);
                    if (!string.IsNullOrWhiteSpace(info.room))
                        where.Add(info.room.Trim());
                    if (where.Count > 0)
                        lines.Add(string.Join(", ", where));

                    if (!string.IsNullOrWhiteSpace(info.officeHours))
                        lines.Add($"Open {info.openDays} ({info.officeHours})");
                    if (!string.IsNullOrWhiteSpace(info.additionalInfo))
                        lines.Add(info.additionalInfo.Trim());
                }

                arrivalDetailText.text = string.Join("\n", lines);
            }

            arrivalPanel.SetActive(true);
            arrivalPanel.transform.SetAsLastSibling();
        }

        public void HideArrivalCard()
        {
            if (arrivalPanel != null)
                arrivalPanel.SetActive(false);
        }

        // ================= DIRECTORY SEARCH =================

        private LocationInfo LookupInfo(CampusNode node, string fallbackName)
        {
            if (locationDatabase == null)
                return null;
            if (node != null)
                return locationDatabase.GetLocationInfo(node);
            return locationDatabase.GetLocationInfo(fallbackName);
        }

        /// <summary>"Administration Building · 2nd floor · Room 201" (missing parts skipped).</summary>
        private static string FormatLocationLine(LocationInfo info)
        {
            if (info == null)
                return "";
            List<string> parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(info.building))
                parts.Add(info.building.Trim());
            if (!string.IsNullOrWhiteSpace(info.floor))
                parts.Add(info.FloorDisplay);
            if (!string.IsNullOrWhiteSpace(info.room))
                parts.Add(info.room.Trim());
            return string.Join(" · ", parts);
        }

        private void SetupDirectorySearch()
        {
            if (!UseDirectorySearch)
                return;

            // The search list replaces the dropdown + Go button
            if (destinationDropdown != null)
                destinationDropdown.gameObject.SetActive(false);
            if (startNavButton != null)
                startNavButton.gameObject.SetActive(false);

            resultItemTemplate.gameObject.SetActive(false);
            if (noResultsText != null)
                noResultsText.gameObject.SetActive(false);

            searchInputField.onValueChanged.AddListener(OnSearchTextChanged);

            if (categoryTabContainer != null && categoryTabTemplate != null)
            {
                categoryTabTemplate.gameObject.SetActive(false);
                CreateTab("All", null);
                foreach (DestinationTab category in TabCategories)
                    CreateTab(OfficeCategoryNames.Display(category), category);
                UpdateTabVisuals();
            }
        }

        private void CreateTab(string title, DestinationTab? category)
        {
            Button tab = Instantiate(categoryTabTemplate, categoryTabContainer);
            tab.gameObject.name = $"Tab_{title}";
            tab.gameObject.SetActive(true);

            TextMeshProUGUI label = tab.GetComponentInChildren<TextMeshProUGUI>(true);
            if (label != null)
                label.text = title;

            tab.onClick.AddListener(() => OnCategoryTabClicked(category));
            spawnedTabs.Add(tab);
            spawnedTabCategories.Add(category);
        }

        private void OnCategoryTabClicked(DestinationTab? category)
        {
            selectedCategory = category;
            UpdateTabVisuals();
            RefreshResults();
        }

        private void UpdateTabVisuals()
        {
            for (int i = 0; i < spawnedTabs.Count; i++)
            {
                Button tab = spawnedTabs[i];
                if (tab == null)
                    continue;
                bool selected = spawnedTabCategories[i] == selectedCategory;

                if (tab.targetGraphic != null)
                    tab.targetGraphic.color = selected ? tabSelectedColor : tabNormalColor;

                TextMeshProUGUI label = tab.GetComponentInChildren<TextMeshProUGUI>(true);
                if (label != null)
                {
                    label.color = selected ? tabSelectedTextColor : tabNormalTextColor;
                    label.fontStyle = selected ? FontStyles.Bold : FontStyles.Normal;
                }
            }
        }

        private void OnSearchTextChanged(string text)
        {
            searchQuery = text ?? "";
            RefreshResults();
        }

        /// <summary>
        /// Rebuilds the result rows from availableDestinations using the current search text and category tab.
        /// Every search word must appear in the office name, aliases or building (case-insensitive).
        /// </summary>
        private void RefreshResults()
        {
            if (!UseDirectorySearch)
                return;

            foreach (GameObject row in spawnedResultRows)
            {
                if (row != null)
                    Destroy(row);
            }
            spawnedResultRows.Clear();

            string[] words = searchQuery
                .ToLowerInvariant()
                .Split(new[] { ' ', '\t', ',' }, System.StringSplitOptions.RemoveEmptyEntries);

            List<DestinationItem> sorted = BuildDestinationItems();
            sorted.Sort((a, b) =>
            {
                // A landmark the user is standing at goes first, labelled "You are here"
                bool aHere = IsUserAtDestination(a.Node);
                bool bHere = IsUserAtDestination(b.Node);
                if (aHere != bHere) return aHere ? -1 : 1;
                return string.Compare(a.Name, b.Name, System.StringComparison.OrdinalIgnoreCase);
            });

            foreach (DestinationItem item in sorted)
            {
                LocationInfo info = item.Info;
                OfficeCategory category = info != null ? info.category : OfficeCategory.Unspecified;

                // Stored categories are grouped into tabs (e.g. Admin Office + Student Services -> Offices)
                if (selectedCategory.HasValue && OfficeCategoryNames.TabOf(category) != selectedCategory.Value)
                    continue;

                // An office is also found by its building's (entrance landmark's) name
                string haystack = (item.Name + " "
                    + (info != null ? info.aliases + " " + info.building + " " + info.locationName : "") + " "
                    + (item.IsOffice ? DisplayName(item.Node) : ""))
                    .ToLowerInvariant();

                bool matches = true;
                foreach (string word in words)
                {
                    if (!haystack.Contains(word))
                    {
                        matches = false;
                        break;
                    }
                }
                if (!matches)
                    continue;

                CreateResultRow(item);
            }

            if (noResultsText != null)
            {
                bool empty = spawnedResultRows.Count == 0;
                noResultsText.gameObject.SetActive(empty);
                if (empty)
                {
                    noResultsText.text = availableDestinations.Count == 0
                        ? "No destinations recorded yet"
                        : "No matching offices";
                }
            }
        }

        private void CreateResultRow(DestinationItem item)
        {
            CampusNode dest = item.Node;
            LocationInfo info = item.Info;
            Button row = Instantiate(resultItemTemplate, resultsContent);
            row.gameObject.name = $"Result_{dest.id}_{item.Name}";
            row.gameObject.SetActive(true);

            string title = item.Name;
            string subtitle = FormatLocationLine(info);
            // An office with no Building filled in: show which entrance it routes to
            if (item.IsOffice && (info == null || string.IsNullOrWhiteSpace(info.building)))
                subtitle = string.IsNullOrEmpty(subtitle) ? DisplayName(dest) : $"{DisplayName(dest)} \u00B7 {subtitle}";
            if (IsUserAtDestination(dest))
                title += "  <size=85%><color=#34C759>\u2022 You are here</color></size>";

            TextMeshProUGUI[] texts = row.GetComponentsInChildren<TextMeshProUGUI>(true);
            if (texts.Length >= 2)
            {
                texts[0].text = title;
                texts[1].text = subtitle;
                texts[1].gameObject.SetActive(!string.IsNullOrEmpty(subtitle));
            }
            else if (texts.Length == 1)
            {
                texts[0].text = string.IsNullOrEmpty(subtitle)
                    ? title
                    : $"{title}\n<size=85%>{subtitle}</size>";
            }

            DestinationItem captured = item;
            row.onClick.AddListener(() => StartNavigationTo(captured));
            spawnedResultRows.Add(row.gameObject);
        }

        /// <summary>
        /// True when the map is lined up by a QR scan and the user stands within the arrival radius of
        /// this landmark. Evaluated when the list is built (panel shown, search text or tab changed).
        /// </summary>
        private bool IsUserAtDestination(CampusNode dest)
        {
            return relocalizer != null && relocalizer.IsRelocalized
                && sessionManager != null && sessionManager.IsUserAt(dest);
        }

        private static string DisplayName(CampusNode node)
        {
            return string.IsNullOrEmpty(node.label) ? node.id : node.label;
        }

        private DestinationItem ItemForNode(CampusNode node)
        {
            return new DestinationItem { Node = node, Name = DisplayName(node), Info = LookupInfo(node, null), IsOffice = false };
        }

        /// <summary>
        /// The destination being navigated to: the picked item when it matches the session's destination,
        /// otherwise the session's landmark itself. Null when not navigating.
        /// </summary>
        private DestinationItem ActiveItem()
        {
            CampusNode node = sessionManager != null ? sessionManager.CurrentDestination : null;
            if (node == null) return null;
            if (currentItem != null && currentItem.Node != null && currentItem.Node.id == node.id)
                return currentItem;
            return ItemForNode(node);
        }

        /// <summary>Name shown while a destination waits to resume after a tracking loss.</summary>
        private string ResumeLabel()
        {
            if (sessionManager == null) return "";
            string id = sessionManager.InterruptedDestinationId;
            if (currentItem != null && currentItem.Node != null && currentItem.Node.id == id)
                return currentItem.Name;
            return sessionManager.InterruptedDestinationLabel;
        }

        /// <summary>
        /// Destination rows: one per recorded landmark (with its own or name-matched details), plus one per
        /// Location Database office linked to an entrance landmark (Node ID or Entrance Landmark). An office
        /// entry named like its landmark is that landmark's own entry and shows on the landmark's row.
        /// </summary>
        private List<DestinationItem> BuildDestinationItems()
        {
            List<DestinationItem> items = new List<DestinationItem>();
            foreach (CampusNode node in availableDestinations)
                items.Add(ItemForNode(node));

            if (locationDatabase == null)
                return items;

            foreach (LocationInfo loc in locationDatabase.OfficeEntries())
            {
                CampusNode entrance = availableDestinations.Find(n => loc.IsLinkedTo(n));
                if (entrance == null)
                {
                    if (warnedUnlinkedEntries.Add(loc))
                    {
                        string link = !string.IsNullOrWhiteSpace(loc.nodeId)
                            ? $"Node ID '{loc.nodeId.Trim()}'"
                            : $"Entrance Landmark '{loc.entranceLandmark.Trim()}'";
                        Debug.LogWarning($"[UserNavigationUI] Location '{loc.locationName}' is not in the destination list: " +
                                         $"its {link} doesn't match any recorded landmark. Check the spelling in the Location Database.");
                    }
                    continue;
                }
                if (CampusLocationDatabase.IsLandmarkOwnEntry(loc, entrance))
                    continue; // shown on the landmark's own row

                items.Add(new DestinationItem { Node = entrance, Name = loc.locationName.Trim(), Info = loc, IsOffice = true });
            }
            return items;
        }

        // ================= UI STATE SWITCHERS =================

        public void ShowStartPanel()
        {
            HideArrivalCard();
            SetPanelState(startPanel: true, scanPrompt: false, search: false, activeNav: false);
        }

        public void ShowScanPromptPanel()
        {
            HideArrivalCard();
            // A scan made on purpose must never be ignored by the 12 s per-sign cooldown
            if (relocalizer != null)
                relocalizer.ClearScanCooldowns();
            SetPanelState(startPanel: false, scanPrompt: true, search: false, activeNav: false);
        }

        // Parameterless overload kept (not a default argument) so it still binds to UnityAction
        // listeners such as bypassButton.onClick and to external callers.
        public void ShowSearchPanel()
        {
            if (sessionManager != null && sessionManager.IsNavigating) return;
            ShowSearchPanelInternal(true);
        }

        public void ShowSearchPanel(bool clearStatus)
        {
            ShowSearchPanelInternal(clearStatus);
        }

        private void ShowSearchPanelInternal(bool clearStatus)
        {
            SetPanelState(startPanel: false, scanPrompt: false, search: true, activeNav: false);
            if (clearStatus && statusFeedbackText != null)
                statusFeedbackText.text = "";
            if (MapDataManager.Instance != null && MapDataManager.Instance.CurrentMap != null)
            {
                PopulateDestinations(MapDataManager.Instance.CurrentMap);
            }
        }

        public void ShowActiveNavPanel(string destName)
        {
            HideArrivalCard();
            SetPanelState(startPanel: false, scanPrompt: false, search: false, activeNav: true);
            if (destinationNameText != null)
                destinationNameText.text = HasChipBanner ? $"to {destName}" : $"To {destName}";
            if (navProgressFill != null)
                navProgressFill.anchorMax = new Vector2(0f, 1f);

            UpdateOfficeHours(destName);
        }

        private void UpdateOfficeHours(string destName)
        {
            // Details of the picked destination (an office's own entry, or the landmark's)
            DestinationItem item = ActiveItem();
            LocationInfo info = item != null ? item.Info : LookupInfo(null, destName);

            // Only real data is shown: no made-up default hours when the destination has no entry
            string hoursLine = "";
            if (info != null && !string.IsNullOrWhiteSpace(info.officeHours))
            {
                hoursLine = string.IsNullOrWhiteSpace(info.openDays)
                    ? info.officeHours.Trim()
                    : $"{info.openDays.Trim()}, {info.officeHours.Trim()}";
            }
            string placeLine = FormatLocationLine(info);

            if (HasChipBanner)
            {
                SetChip(navHoursChip, navHoursLabel, hoursLine);
                SetChip(navPlaceChip, navPlaceLabel, placeLine);
                FitBannerToChips(!string.IsNullOrWhiteSpace(hoursLine) || !string.IsNullOrWhiteSpace(placeLine));
                if (officeHoursPanel != null && officeHoursPanel != activeNavPanel)
                    officeHoursPanel.SetActive(false);
                else if (officeHoursText != null)
                    officeHoursText.text = "";
                return;
            }

            // Old banner (Restyle Visitor Screens not run yet): one text block
            if (officeHoursPanel == null && officeHoursText == null) return;

            List<string> lines = new List<string>();
            if (!string.IsNullOrEmpty(placeLine))
                lines.Add(placeLine);
            if (!string.IsNullOrEmpty(hoursLine))
            {
                string details = $"<b>OFFICE HOURS:</b> {hoursLine}";
                if (!string.IsNullOrEmpty(info.additionalInfo))
                    details += $" | {info.additionalInfo}";
                lines.Add(details);
            }

            if (officeHoursText != null)
                officeHoursText.text = string.Join("\n", lines);
            if (officeHoursPanel != null && officeHoursPanel != activeNavPanel)
                officeHoursPanel.SetActive(lines.Count > 0);
        }

        private static void SetChip(GameObject chip, TextMeshProUGUI label, string text)
        {
            if (chip == null) return;
            bool show = !string.IsNullOrWhiteSpace(text);
            chip.SetActive(show);
            if (label != null)
                label.text = show ? text : "";
        }

        /// <summary>Finds the chips and progress bar that Restyle Visitor Screens adds to the banner.</summary>
        private void FindBannerParts()
        {
            if (activeNavPanel == null) return;
            Transform t = activeNavPanel.transform;

            Transform hours = t.Find("Info Row/Hours Chip");
            if (hours != null)
            {
                navHoursChip = hours.gameObject;
                Transform l = hours.Find("Label");
                navHoursLabel = l != null ? l.GetComponent<TextMeshProUGUI>() : null;
            }

            Transform place = t.Find("Info Row/Place Chip");
            if (place != null)
            {
                navPlaceChip = place.gameObject;
                Transform l = place.Find("Label");
                navPlaceLabel = l != null ? l.GetComponent<TextMeshProUGUI>() : null;
            }

            Transform fill = t.Find("Progress Track/Progress Fill");
            navProgressFill = fill != null ? (RectTransform)fill : null;

            navCard = t as RectTransform;
            navCardFullHeight = navCard != null ? navCard.sizeDelta.y : 0f;
            Transform track = t.Find("Progress Track");
            navProgressTrack = track != null ? (RectTransform)track : null;
            if (navProgressTrack != null)
                navTrackBasePos = navProgressTrack.anchoredPosition;
        }

        /// <summary>
        /// Without any info chips the card loses the chip row and the progress bar moves up under the
        /// destination line. The pin and End button are centred on the card, so they follow.
        /// </summary>
        private void FitBannerToChips(bool hasChips)
        {
            if (navCard == null || navCardFullHeight <= NavChipRowHeight) return;
            float cut = hasChips ? 0f : NavChipRowHeight;
            navCard.sizeDelta = new Vector2(navCard.sizeDelta.x, navCardFullHeight - cut);
            if (navProgressTrack != null)
                navProgressTrack.anchoredPosition = navTrackBasePos + new Vector2(0f, cut);
        }

        /// <summary>Fills the banner's progress bar: share of the route already walked.</summary>
        private void UpdateRouteProgress()
        {
            if (navProgressFill == null || sessionManager == null) return;
            float total = sessionManager.TotalRouteDistance;
            float done = total > 0.1f ? Mathf.Clamp01(1f - sessionManager.RemainingDistance / total) : 0f;
            navProgressFill.anchorMax = new Vector2(done, 1f);
        }

        /// <summary>
        /// While the navigation banner is on screen: how far its bottom edge is from the screen top (canvas
        /// units) plus a small gap, so status cards ("Let's go!", "Please move slowly") appear under it.
        /// 0 when the banner is hidden.
        /// </summary>
        private float NavBannerBottomFromTop()
        {
            if (activeNavPanel == null || !activeNavPanel.activeInHierarchy) return 0f;
            RectTransform rt = activeNavPanel.transform as RectTransform;
            Canvas canvas = rt != null ? rt.GetComponentInParent<Canvas>() : null;
            if (canvas == null) return 0f;
            Canvas root = canvas.rootCanvas;
            Camera cam = root.renderMode == RenderMode.ScreenSpaceOverlay ? null : root.worldCamera;
            rt.GetWorldCorners(navBannerCorners);
            Vector2 bottom = RectTransformUtility.WorldToScreenPoint(cam, navBannerCorners[0]); // bottom-left
            float scale = root.scaleFactor > 0f ? root.scaleFactor : 1f;
            return (Screen.height - bottom.y) / scale + 16f;
        }

        private void SetPanelState(bool startPanel, bool scanPrompt, bool search, bool activeNav)
        {
            if (!search)
                statusCard?.Hide(CardSelect);
            if (this.startPanel != null)
                this.startPanel.SetActive(startPanel);
            if (this.scanPromptPanel != null)
                this.scanPromptPanel.SetActive(scanPrompt);
            if (this.searchPanel != null)
            {
                Transform parent = this.searchPanel.transform.parent;
                if (parent != null)
                {
                    parent.gameObject.SetActive(search || activeNav);
                }
                this.searchPanel.SetActive(search);
            }
            if (this.activeNavPanel != null)
                this.activeNavPanel.SetActive(activeNav);
        }

        public void PopulateDestinations(CampusMapData mapData)
        {
            if (UseDirectorySearch)
            {
                if (pathfinder == null)
                    return;
                availableDestinations = pathfinder.GetAllDestinations();
                RefreshResults();
                return;
            }

            if (destinationDropdown == null || pathfinder == null)
                return;

            availableDestinations = pathfinder.GetAllDestinations();
            destinationDropdown.ClearOptions();

            List<string> options = new List<string>();
            if (availableDestinations.Count == 0)
            {
                options.Add("No destinations recorded yet");
                destinationDropdown.interactable = false;
                if (startNavButton != null)
                    startNavButton.interactable = false;
            }
            else
            {
                foreach (var dest in availableDestinations)
                {
                    options.Add(string.IsNullOrEmpty(dest.label) ? dest.id : dest.label);
                }
                destinationDropdown.interactable = true;
                if (startNavButton != null)
                    startNavButton.interactable = true;
            }

            destinationDropdown.AddOptions(options);
        }

        // ================= STATUS CARD =================

        private void EnsureStatusCard()
        {
            if (statusCard != null)
                return;
            Component anchor = scanPromptPanel != null ? (Component)scanPromptPanel.transform
                : statusFeedbackText != null ? statusFeedbackText : null;
            Canvas canvas = anchor != null ? anchor.GetComponentInParent<Canvas>(true) : null;
            if (canvas == null)
                return;
            TMP_FontAsset font = cachedScanHintText != null ? cachedScanHintText.font
                : statusFeedbackText != null ? statusFeedbackText.font : null;
            statusCard = CampusNavigation.UI.StatusCard.Create(canvas, font);
        }

        /// <summary>Shows a status card message, or the old feedback line if there is no card.</summary>
        private void ShowCard(string key, CampusNavigation.UI.StatusCard.Kind kind, string title, string message,
            float seconds, string fallbackText)
        {
            if (statusCard != null)
                statusCard.Show(key, kind, title, message, seconds);
            else if (fallbackText != null)
                ShowFeedbackMessage(fallbackText);
        }

        /// <summary>
        /// While the scan screen is open, turns the scanner's live hint into a friendly status card:
        /// orange "Almost there!" (closer / step back / fit in frame / turn slowly), green "Scanning… %",
        /// red "Scan unsuccessful :(" (bad angle, unknown or outdated QR code), or the lost-place note
        /// when navigation is waiting to resume.
        /// </summary>
        private void UpdateScanCard()
        {
            bool scanning = scanPromptPanel != null && scanPromptPanel.activeInHierarchy && relocalizer != null;
            if (!scanning)
            {
                statusCard.Hide(CardScan);
                return;
            }

            var warn = CampusNavigation.UI.StatusCard.Kind.Warning;
            var fail = CampusNavigation.UI.StatusCard.Kind.Error;
            string hint = relocalizer.ScanHint ?? "";

            if (hint == QRAnchorRelocalizer.HINT_MOVE_CLOSER)
                statusCard.Show(CardScan, warn, "Almost there!", "Please move a little closer to the QR code.");
            else if (hint == QRAnchorRelocalizer.HINT_STEP_BACK)
                statusCard.Show(CardScan, warn, "Almost there!", "Please step back a little from the QR code.");
            else if (hint == QRAnchorRelocalizer.HINT_INTO_FRAME || hint == QRAnchorRelocalizer.HINT_CENTER_SIGN)
                statusCard.Show(CardScan, warn, "Almost there!", "Please fit the whole QR code inside the frame.");
            else if (hint == QRAnchorRelocalizer.HINT_TURN_SLOWLY)
                statusCard.Show(CardScan, warn, "Almost there!", "Please turn your phone slowly and hold it steady.");
            else if (hint == QRAnchorRelocalizer.HINT_FACE_STRAIGHT)
                statusCard.Show(CardScan, fail, "Scan unsuccessful :(",
                    "Keep the phone at a 90\u00B0 angle to the wall when scanning the QR code.");
            else if (hint == QRAnchorRelocalizer.HINT_UNKNOWN_CODE)
                statusCard.Show(CardScan, fail, "Scan unsuccessful :(", "This QR code isn't part of the campus map yet.");
            else if (hint == QRAnchorRelocalizer.HINT_RERECORD)
                statusCard.Show(CardScan, fail, "Scan unsuccessful :(",
                    "This QR code needs to be set up again. Please try another one.");
            else if (hint.StartsWith("Hold still"))
            {
                int percent = Mathf.FloorToInt(relocalizer.ScanProgress * 10f) * 10;
                statusCard.Show(CardScan, CampusNavigation.UI.StatusCard.Kind.Progress,
                    $"Scanning\u2026 {percent}%", "Please keep the device steady.");
            }
            else if (sessionManager != null && sessionManager.HasInterruptedNavigation)
                statusCard.Show(CardScan, fail, "Oops, we lost your place :(",
                    $"Please scan any campus QR code to continue to {ResumeLabel()}.");
            else
                statusCard.Show(CardScan, CampusNavigation.UI.StatusCard.Kind.Info, "Scan a QR code",
                    "Hold your phone about an arm's length away and fit the QR code inside the frame.");
        }

        /// <summary>
        /// The status card now carries every scan message, so the old white hint pill on the scan screen
        /// is hidden (it sat under the card). The pill stays in the scene and is still used if there is no card.
        /// </summary>
        private void HideOldHintPill()
        {
            if (statusCard == null || cachedScanHintText == null || scanPromptPanel == null)
                return;
            Transform pill = cachedScanHintText.transform.parent;
            if (pill != null && pill != scanPromptPanel.transform)
                pill.gameObject.SetActive(false);
            else
                cachedScanHintText.gameObject.SetActive(false);
        }

        private void ShowFeedbackMessage(string message)
        {
            // The "Scan a QR code first" reminder is already showing above the list: don't repeat it below.
            if (message == NavigationSessionManager.NOT_SCANNED_ERROR
                && anchorStatusText != null && anchorStatusText.gameObject.activeInHierarchy)
            {
                if (statusFeedbackText != null) statusFeedbackText.text = "";
                return;
            }

            if (statusFeedbackText != null)
                statusFeedbackText.text = message;
        }

        private void HandleGraphReady()
        {
            if (MapDataManager.Instance != null)
            {
                PopulateDestinations(MapDataManager.Instance.CurrentMap);
            }
        }
    }
}
