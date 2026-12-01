using System.Collections.Generic;
using CampusNavigation.Admin;
using CampusNavigation.Data;
using CampusNavigation.Localization;
using TMPro;
using UnityEngine;
using UnityEngine.Serialization;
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
        private GeoMapAligner aligner;

        [SerializeField]
        private Transform mapRoot;

        [Header("Workflow Panels")]
        [Tooltip("The welcome/intro screen (your unpacked StartPanel)")]
        [SerializeField]
        private GameObject startPanel;

        [Tooltip("Shown while the app finds the user's position (GPS + camera, Niantic VPS2)")]
        [SerializeField]
        [FormerlySerializedAs("scanPromptPanel")]
        private GameObject positioningPanel;

        [Tooltip("The destination dropdown + Go button panel")]
        [SerializeField]
        private GameObject searchPanel;

        [Tooltip("The walking navigation banner showing distance + Cancel")]
        [SerializeField]
        private GameObject activeNavPanel;

        [Header("Positioning Screen Controls")]
        [SerializeField]
        [FormerlySerializedAs("cancelScanButton")]
        private Button cancelPositioningButton;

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

        private List<CampusNode> availableDestinations = new List<CampusNode>(); // one per building (first entrance)
        private List<CampusNode> allEntrances = new List<CampusNode>();          // every entrance node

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
        private TextMeshProUGUI positioningText; // the old text line on the positioning screen (hidden: the status card says it)

        // Step 15.1: AR tracking hint while navigating
        private const string TrackingHintMessage = "Move slowly and keep the camera pointed at the path.";
        private const float TrackingHintDelaySeconds = 1f;
        private float trackingProblemSince = -1f;

        // Chest-height reminders: briefly at navigation start, and while navigating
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
        private const string CardPosition = "position"; // finding-your-position status on the positioning screen
        private const string CardSelect = "select";   // "Position found!" while choosing a destination
        private const string CardTrack = "track";     // tracking / phone-pose warnings while navigating
        private const string CardInfo = "info";       // short-lived notes (navigation start, battery, arrival)
        private string timedFeedbackMessage;
        private float timedFeedbackExpiresAt = -1f;

        private CampusNavigation.UI.NavGuidanceOverlay navGuidance;

        // Step 15.2: low-battery warning, once per app run
        private const float LowBatteryLevel = 0.15f;
        private static bool lowBatteryWarned;
        private AdminUIController adminController;

        private void Awake()
        {
            if (positioningPanel != null)
            {
                positioningText = positioningPanel.GetComponentInChildren<TextMeshProUGUI>();
            }
        }

        private void Start()
{
            EnsureStatusCard();
            HideOldPositioningText();
            FindBannerParts();
            if (sessionManager == null)
                sessionManager = NavigationSessionManager.Instance;
            if (aligner == null)
                aligner = GeoMapAligner.Instance;

            // Button listeners
            if (beginButton != null)
                beginButton.onClick.AddListener(OnBeginClicked);

            if (bypassButton != null)
                bypassButton.onClick.AddListener(ShowSearchPanel);

            if (startNavButton != null)
                startNavButton.onClick.AddListener(OnStartNavClicked);

            if (cancelNavButton != null)
                cancelNavButton.onClick.AddListener(OnCancelNavClicked);

            if (cancelPositioningButton != null)
                cancelPositioningButton.onClick.AddListener(OnCancelPositioningClicked);

            if (arrivalCloseButton != null)
                arrivalCloseButton.onClick.AddListener(HideArrivalCard);
            HideArrivalCard();

            SetupDirectorySearch();

            // The map was placed from the phone's position (GPS + camera)
            if (aligner != null)
            {
                aligner.OnAligned += OnMapAligned;
                aligner.OnSessionReset += HandleSessionReset;
            }

            // Navigation events
            if (sessionManager != null)
            {
                sessionManager.OnNavigationFailed += ShowFeedbackMessage;
                sessionManager.OnDestinationReached += OnReachedDestination;
                sessionManager.OnNavigationEnded += HandleNavigationEnded;
                sessionManager.OnNavigationInterrupted += HandleNavigationInterrupted;
            }

            if (MapDataManager.Instance != null)
            {
                MapDataManager.Instance.OnMapLoaded += HandleMapLoaded;
                if (MapDataManager.Instance.CurrentMap != null)
                    HandleMapLoaded(MapDataManager.Instance.CurrentMap);
            }

            // Start on Phase 1: Welcome screen
            ShowStartPanel();
        }

        private void OnDestroy()
        {
            if (MapDataManager.Instance != null)
                MapDataManager.Instance.OnMapLoaded -= HandleMapLoaded;

            if (aligner != null)
            {
                aligner.OnAligned -= OnMapAligned;
                aligner.OnSessionReset -= HandleSessionReset;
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

            // Navigation was interrupted by this reset: show the positioning screen; it resumes by itself
            if (sessionManager != null && sessionManager.HasInterruptedNavigation)
            {
                ShowPositioningPanel();
                return;
            }

            ShowStartPanel();
        }

        /// <summary>
        /// Step 15.1: AR tracking was reset mid-route. The arrows are gone; the positioning screen shows while the
        /// position is found again, then navigation resumes to the same destination (see OnMapAligned).
        /// </summary>
        private void HandleNavigationInterrupted(CampusNode destination)
        {
            HideTrackingHint();
            if (IsAdminOpen())
                return;
            ShowPositioningPanel();
        }

        /// <summary>Cancel on the positioning screen also forgets a destination waiting to resume.</summary>
        private void OnCancelPositioningClicked()
        {
            if (sessionManager != null)
                sessionManager.ClearInterruptedNavigation();
            ShowStartPanel();
        }

        private void HandleNavigationEnded()
        {
            bool arrived = arrivalPending;
            arrivalPending = false;

            // Never pull a visitor panel up over the Admin sheet
            if (IsAdminOpen())
                return;

            HideTrackingHint();

            // Interrupted by an AR tracking reset: HandleNavigationInterrupted opens the positioning panel
            if (sessionManager != null && sessionManager.HasInterruptedNavigation)
                return;

            // Arrived: show the arrival over the Start screen; the next trip finds the position again
            if (arrived)
            {
                ShowArrivalAndRealign();
                return;
            }

            // When navigation is canceled or finished, return to search if aligned, otherwise start
            if (aligner != null && aligner.IsAligned)
            {
                // Keep any status message (e.g. "You have arrived") set just before navigation ended
                ShowSearchPanelInternal(false);
            }
            else
            {
                ShowStartPanel();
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
            if (statusCard != null)
            {
                if (IsAdminOpen())
                    statusCard.HideAll(); // Admin has its own status box
                else
                    UpdatePositioningCard();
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
                UpdateWeakSignalNote();
            }

            // Before the position is found, tell visitors how to help it (after: OnMapAligned shows "Position found")
            if (anchorStatusText != null && (aligner == null || !aligner.IsAligned))
                anchorStatusText.text = "<color=#7A4700>Finding your position\u2026 walk a few steps and look around</color>";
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
        /// Phase 1: Student taps "Start" on the welcome screen: the positioning screen opens (it moves on to the
        /// destination list as soon as the position is found, or right away if it already is).
        /// </summary>
        private void OnBeginClicked()
        {
            ShowPositioningPanel();
        }

        /// <summary>
        /// Phase 2: the map was placed from the phone's position (GPS + camera). Resumes an interrupted navigation,
        /// or moves the positioning screen on to the destination list.
        /// </summary>
        private void OnMapAligned()
        {
            Debug.Log("[UserNavigationUI] Position found: map aligned.");

#if UNITY_ANDROID && !UNITY_EDITOR
            Handheld.Vibrate();
#endif

            if (anchorStatusText != null)
                anchorStatusText.text = "\u2713 Position found";

            // Admin is open: stay there, don't open the destination list
            if (IsAdminOpen())
                return;

            // Already navigating: nothing to switch
            if (sessionManager != null && sessionManager.IsNavigating)
                return;

            // Step 15.1: navigation was interrupted by an AR tracking reset; resume to the same destination
            if (sessionManager != null && sessionManager.HasInterruptedNavigation)
            {
                string resumeId = sessionManager.InterruptedDestinationId;
                CampusNode resumeDest = MapDataManager.Instance?.CurrentMap?.nodes.Find(n => n.id == resumeId);
                // Resume to the same office the visitor picked (not just its building entrance)
                DestinationItem resumeItem = resumeDest == null ? null
                    : currentItem != null && NavigationSessionManager.SameDestination(currentItem.Node, resumeDest)
                        ? currentItem
                        : ItemForNode(resumeDest);
                if (resumeItem != null && TryStartNavigationTo(resumeItem))
                    return; // StartNavigation cleared the remembered destination

                // Destination no longer in the map, or no route from here: show the destination list
                sessionManager.ClearInterruptedNavigation();
                ShowSearchPanelInternal(false);
                return;
            }

            // Only the positioning screen moves on to the destination list (that's where the visitor is waiting)
            if (positioningPanel != null && positioningPanel.activeInHierarchy)
            {
                ShowSearchPanel();
                // Stays while the destination list is open (hidden by SetPanelState when it closes)
                ShowCard(CardSelect, CampusNavigation.UI.StatusCard.Kind.Success, "Position found!",
                    "Please keep the device steady while selecting a destination.", 0f, null);
            }
        }

        /// <summary>True while the Admin panel is on screen: background events must not switch visitor panels.</summary>
        private bool IsAdminOpen()
        {
            if (adminController == null)
                adminController = FindFirstObjectByType<AdminUIController>(FindObjectsInactive.Include);
            if (adminController != null && adminController.IsAdminPanelActive) return true;
            // An Admin tool card (e.g. Fix Marker on Site) is open: don't pop visitor screens over it
            AdminToolsController tools = FindFirstObjectByType<AdminToolsController>();
            return tools != null && tools.ActiveTool != AdminToolsController.Tool.None;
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
            // StopNavigation runs right after this event and raises OnNavigationEnded, where the arrival is shown.
            arrivedDestination = ActiveItem();
            arrivalPending = true;
            CampusNavigation.UI.NavGuidanceOverlay.Vibrate();
        }

        private DestinationItem arrivedDestination;
        private bool arrivalPending;

        /// <summary>
        /// After arriving: people lower the phone and go about their business, so AR tracking is likely to drift or
        /// be lost. The map alignment is dropped and the app returns to the Start screen, so the next trip starts
        /// by finding the position again. The arrival card and "You've arrived!" are shown over the Start screen.
        /// </summary>
        private void ShowArrivalAndRealign()
        {
            DestinationItem destination = arrivedDestination;
            arrivedDestination = null;
            if (aligner != null) aligner.ResetAlignment();
            ShowStartPanel();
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

            LayoutArrivalCard(info != null ? info.entrancePhoto : null);
            arrivalPanel.SetActive(true);
            arrivalPanel.transform.SetAsLastSibling();
        }

        // Arrival card layout: the card's parts are stacked from the top (Badge, Title, [photo], Detail, Separator,
        // OK Button) and the card grows to fit, so long details and the entrance photo never overlap the button.
        private RectTransform arrivalCardRect, arrivalTitleRect, arrivalDetailRect, arrivalSeparatorRect, arrivalOkRect;
        private UnityEngine.UI.Image arrivalPhoto;
        private bool arrivalLayoutRead;
        private float arrivalGapAfterTitle, arrivalGapAfterDetail, arrivalGapAfterSeparator, arrivalBottomPad, arrivalDetailMinHeight;

        private static float TopOf(RectTransform rt) => -rt.anchoredPosition.y - rt.rect.height * (1f - rt.pivot.y);

        private static void PlaceAtTop(RectTransform rt, float top, float height)
        {
            rt.sizeDelta = new Vector2(rt.sizeDelta.x, height);
            rt.anchoredPosition = new Vector2(rt.anchoredPosition.x, -(top + height * (1f - rt.pivot.y)));
        }

        /// <summary>
        /// Finds the card's parts (Card/Title, Detail, Separator, OK Button, all anchored to the card's top) and
        /// remembers the gaps between them. False when the card isn't built that way: then it is left as it is.
        /// </summary>
        private bool ReadArrivalLayout()
        {
            if (arrivalLayoutRead) return arrivalCardRect != null;
            arrivalLayoutRead = true;
            Transform card = arrivalPanel.transform.Find("Card");
            if (card == null && arrivalPanel.transform.Find("Title") != null) card = arrivalPanel.transform;
            if (card == null) return false;
            RectTransform c = card as RectTransform;
            RectTransform title = card.Find("Title") as RectTransform;
            RectTransform detail = card.Find("Detail") as RectTransform;
            RectTransform sep = card.Find("Separator") as RectTransform;
            RectTransform ok = card.Find("OK Button") as RectTransform;
            if (c == null || title == null || detail == null || sep == null || ok == null) return false;
            foreach (RectTransform rt in new[] { title, detail, sep, ok })
                if (!Mathf.Approximately(rt.anchorMin.y, 1f) || !Mathf.Approximately(rt.anchorMax.y, 1f)) return false;
            if (!Mathf.Approximately(c.anchorMin.y, c.anchorMax.y)) return false; // card height must be its sizeDelta

            arrivalGapAfterTitle = TopOf(detail) - (TopOf(title) + title.rect.height);
            arrivalGapAfterDetail = TopOf(sep) - (TopOf(detail) + detail.rect.height);
            arrivalGapAfterSeparator = TopOf(ok) - (TopOf(sep) + sep.rect.height);
            arrivalBottomPad = c.rect.height - (TopOf(ok) + ok.rect.height);
            arrivalDetailMinHeight = detail.rect.height;
            arrivalCardRect = c;
            arrivalTitleRect = title;
            arrivalDetailRect = detail;
            arrivalSeparatorRect = sep;
            arrivalOkRect = ok;
            return true;
        }

        private void LayoutArrivalCard(Sprite photo)
        {
            if (arrivalPanel == null || !ReadArrivalLayout()) return;

            // Card with a Vertical Layout Group (it places its children itself): the photo goes in the stack under the
            // destination name, with a set height; the Content Size Fitter grows the card.
            var stack = arrivalCardRect.GetComponent<UnityEngine.UI.VerticalLayoutGroup>();
            if (stack != null && stack.enabled)
            {
                if (photo == null)
                {
                    if (arrivalPhoto != null) arrivalPhoto.gameObject.SetActive(false);
                    return;
                }
                if (arrivalPhoto == null)
                {
                    GameObject go = new GameObject("Entrance Photo", typeof(RectTransform), typeof(UnityEngine.UI.Image),
                        typeof(UnityEngine.UI.LayoutElement));
                    go.transform.SetParent(arrivalCardRect, false);
                    arrivalPhoto = go.GetComponent<UnityEngine.UI.Image>();
                    arrivalPhoto.preserveAspect = true;
                    arrivalPhoto.raycastTarget = false;
                }
                arrivalPhoto.transform.SetSiblingIndex(arrivalDetailRect.GetSiblingIndex() + 1);
                float innerWidth = arrivalCardRect.rect.width - stack.padding.left - stack.padding.right;
                float photoAspect = photo.rect.width > 0f ? photo.rect.height / photo.rect.width : 0.6f;
                var element = arrivalPhoto.GetComponent<UnityEngine.UI.LayoutElement>();
                if (element == null) element = arrivalPhoto.gameObject.AddComponent<UnityEngine.UI.LayoutElement>();
                element.preferredHeight = Mathf.Clamp(innerWidth * photoAspect, 200f, 460f);
                arrivalPhoto.sprite = photo;
                arrivalPhoto.gameObject.SetActive(true);
                UnityEngine.UI.LayoutRebuilder.ForceRebuildLayoutImmediate(arrivalCardRect);
                return;
            }

            float width = arrivalTitleRect.rect.width;
            float cursor = TopOf(arrivalTitleRect) + arrivalTitleRect.rect.height + Mathf.Max(12f, arrivalGapAfterTitle);

            // Entrance photo under the title (only when the destination has one)
            if (photo != null)
            {
                if (arrivalPhoto == null)
                {
                    GameObject go = new GameObject("Entrance Photo", typeof(RectTransform), typeof(UnityEngine.UI.Image));
                    go.transform.SetParent(arrivalCardRect, false);
                    RectTransform prt = (RectTransform)go.transform;
                    prt.anchorMin = arrivalTitleRect.anchorMin;
                    prt.anchorMax = arrivalTitleRect.anchorMax;
                    prt.pivot = arrivalTitleRect.pivot;
                    arrivalPhoto = go.GetComponent<UnityEngine.UI.Image>();
                    arrivalPhoto.preserveAspect = true;
                    arrivalPhoto.raycastTarget = false;
                }
                RectTransform pr = arrivalPhoto.rectTransform;
                pr.sizeDelta = new Vector2(arrivalTitleRect.sizeDelta.x, pr.sizeDelta.y);
                pr.anchoredPosition = new Vector2(arrivalTitleRect.anchoredPosition.x, pr.anchoredPosition.y);
                float aspect = photo.rect.width > 0f ? photo.rect.height / photo.rect.width : 0.6f;
                float h = Mathf.Clamp(width * aspect, 200f, 460f);
                arrivalPhoto.sprite = photo;
                arrivalPhoto.gameObject.SetActive(true);
                PlaceAtTop(pr, cursor, h);
                cursor += h + Mathf.Max(12f, arrivalGapAfterTitle);
            }
            else if (arrivalPhoto != null)
            {
                arrivalPhoto.gameObject.SetActive(false);
            }

            // Details: as tall as their text
            float detailHeight = arrivalDetailMinHeight;
            if (arrivalDetailText != null)
                detailHeight = Mathf.Max(arrivalDetailMinHeight,
                    arrivalDetailText.GetPreferredValues(arrivalDetailText.text, arrivalDetailRect.rect.width, 0f).y + 4f);
            PlaceAtTop(arrivalDetailRect, cursor, detailHeight);
            cursor += detailHeight + arrivalGapAfterDetail;

            PlaceAtTop(arrivalSeparatorRect, cursor, arrivalSeparatorRect.rect.height);
            cursor += arrivalSeparatorRect.rect.height + arrivalGapAfterSeparator;

            PlaceAtTop(arrivalOkRect, cursor, arrivalOkRect.rect.height);
            cursor += arrivalOkRect.rect.height + arrivalBottomPad;

            arrivalCardRect.sizeDelta = new Vector2(arrivalCardRect.sizeDelta.x, cursor);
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
            ApplyDestinationListLook();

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
                {
                    tab.targetGraphic.color = selected ? tabSelectedColor : tabNormalColor;
                    if (UseDirectorySearch && tab.targetGraphic is Image tabImage)
                        SetBordered(tabImage, selected ? tabSelectedColor : LineColor, selected ? tabSelectedColor : tabNormalColor);
                }

                TextMeshProUGUI label = tab.GetComponentInChildren<TextMeshProUGUI>(true);
                if (label != null)
                {
                    label.color = selected ? tabSelectedTextColor : tabNormalTextColor;
                    SetWeight(label, selected);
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

            hereRow = null;
            List<DestinationItem> sorted = BuildDestinationItems();
            hereNode = FindHereNode(sorted);
            sorted.Sort((a, b) =>
            {
                // The building the user is at goes first, labelled "You are here"
                bool aHere = IsHere(a);
                bool bHere = IsHere(b);
                if (aHere != bHere) return aHere ? -1 : 1;
                // Once the position is known: nearest first (unless the visitor picked A-Z)
                if (listSort == ListSort.Nearest && TryDistanceTo(a.Node, out float da) && TryDistanceTo(b.Node, out float db)
                    && Mathf.Abs(da - db) > 0.5f)
                    return da.CompareTo(db);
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
                string haystack = (item.Name + " " + item.Node.label + " "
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
            if (spawnedResultRows.Count > 0) AddSortPill(); // not on an empty list (keeps "No matching offices" working)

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
            bool here = IsHere(item);
            RowKind kind = KindOf(item);
            if (here)
                subtitle = "<color=#1B7A35>You are here</color>";
            else
            {
                string kindName = KindName(kind, item);
                subtitle = string.IsNullOrEmpty(subtitle) ? kindName
                    : string.IsNullOrEmpty(kindName) ? subtitle : $"{kindName} \u00B7 {subtitle}";
            }

            TextMeshProUGUI[] texts = row.GetComponentsInChildren<TextMeshProUGUI>(true);
            // Show the whole name: wrap onto more lines instead of cutting it off with "...", and let the row grow
            // (the template's Layout Element keeps its 124 minimum height)
            foreach (TextMeshProUGUI t in texts)
            {
                t.textWrappingMode = TextWrappingModes.Normal;
                t.overflowMode = TextOverflowModes.Overflow;
            }
            LayoutElement rowLayout = row.GetComponent<LayoutElement>();
            if (rowLayout != null) rowLayout.preferredHeight = -1f;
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

            DecorateRow(row, texts, here ? RowKind.Here : kind, here, dest);

            DestinationItem captured = item;
            row.onClick.AddListener(() => StartNavigationTo(captured));
            spawnedResultRows.Add(row.gameObject);
        }

        // ================= DESTINATION LIST: ICONS, DISTANCE, SORT =================
        // Each row gets a category tile on the left (icons from Resources/NavIcons, Lucide, ISC license) and,
        // once the position is known, the straight-line distance on the right. "You are here" rows are tinted green.

        private enum RowKind { College, Office, Facility, Building, Here }
        private enum ListSort { Nearest, AZ }

        private ListSort listSort = ListSort.Nearest;
        private static Sprite tileSprite;
        private static readonly Dictionary<RowKind, Sprite> iconSprites = new Dictionary<RowKind, Sprite>();

        // Design B (390 px mock) x 2.8 = this UI's 1080-wide units
        private const float TileSize = 112f, TileGap = 34f, RowLeftPadding = 39f, RowVerticalPadding = 34f, DistanceWidth = 170f;
        private const float SortPillWidth = 250f, SortPillHeight = 84f;
        private static readonly Color TextDark = new Color32(0x16, 0x18, 0x1A, 0xFF);
        private static readonly Color TextGrey = new Color32(0x5D, 0x63, 0x68, 0xFF);
        private static readonly Color Green = new Color32(0x1F, 0x6B, 0x2A, 0xFF);
        private static readonly Color LineColor = new Color32(0xDD, 0xE0, 0xDC, 0xFF);

        private static RowKind KindOf(DestinationItem item)
        {
            OfficeCategory c = item.Info != null ? item.Info.category : OfficeCategory.Unspecified;
            switch (c)
            {
                case OfficeCategory.College: return RowKind.College;
                case OfficeCategory.AdminOffice:
                case OfficeCategory.StudentServices: return RowKind.Office;
                case OfficeCategory.Facility: return RowKind.Facility;
            }
            // No category in the Location Database: a "College of ..." landmark is still a college
            return item.Name != null && item.Name.StartsWith("College", System.StringComparison.OrdinalIgnoreCase)
                ? RowKind.College : RowKind.Building;
        }

        private static string KindName(RowKind kind, DestinationItem item)
        {
            if (item.Info != null && item.Info.category == OfficeCategory.StudentServices) return "Student services";
            switch (kind)
            {
                case RowKind.College: return "College";
                case RowKind.Office: return "Office";
                case RowKind.Facility: return "Facility";
                default: return item.IsOffice ? "" : "Building";
            }
        }

        private static void KindColors(RowKind kind, out Color tile, out Color icon)
        {
            switch (kind)
            {
                case RowKind.College: tile = new Color32(0xE6, 0xEE, 0xF8, 0xFF); icon = new Color32(0x2D, 0x5F, 0xA0, 0xFF); break;
                case RowKind.Facility: tile = new Color32(0xF6, 0xEC, 0xDD, 0xFF); icon = new Color32(0x9A, 0x5B, 0x12, 0xFF); break;
                case RowKind.Here: tile = new Color32(0xDC, 0xEF, 0xDF, 0xFF); icon = new Color32(0x1B, 0x7A, 0x35, 0xFF); break;
                default: tile = new Color32(0xEC, 0xEE, 0xF0, 0xFF); icon = new Color32(0x4A, 0x51, 0x57, 0xFF); break;
            }
        }

        private static Sprite IconFor(RowKind kind)
        {
            if (iconSprites.TryGetValue(kind, out Sprite cached) && cached != null) return cached;
            string file = kind == RowKind.College ? "icon_college" : kind == RowKind.Office ? "icon_office"
                : kind == RowKind.Facility ? "icon_facility" : kind == RowKind.Here ? "icon_here" : "icon_building";
            Texture2D tex = Resources.Load<Texture2D>("NavIcons/" + file);
            Sprite sprite = tex != null ? Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f), 100f) : null;
            iconSprites[kind] = sprite;
            if (tex == null) Debug.LogWarning($"[UserNavigationUI] Icon Resources/NavIcons/{file}.png not found: the tile shows a letter instead.");
            return sprite;
        }

        /// <summary>White rounded square (9-sliced), tinted per category.</summary>
        private static Sprite TileSprite()
        {
            if (tileSprite != null) return tileSprite;
            const int size = 64, radius = 18;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
            var px = new Color32[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float cx = Mathf.Clamp(x + 0.5f, radius, size - radius), cy = Mathf.Clamp(y + 0.5f, radius, size - radius);
                    float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(cx, cy));
                    byte a = (byte)(Mathf.Clamp01(radius - d + 0.5f) * 255f);
                    px[y * size + x] = new Color32(255, 255, 255, a);
                }
            tex.SetPixels32(px);
            tex.Apply();
            tileSprite = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect,
                new Vector4(radius + 2, radius + 2, radius + 2, radius + 2));
            return tileSprite;
        }

        private void DecorateRow(Button row, TextMeshProUGUI[] texts, RowKind kind, bool here, CampusNode dest)
        {
            KindColors(kind, out Color tileColor, out Color iconColor);
            TextMeshProUGUI font = texts.Length > 0 ? texts[texts.Length > 1 ? 1 : 0] : null;
            if (texts.Length >= 2)
            {
                texts[0].fontSize = 45f; SetWeight(texts[0], true); texts[0].color = TextDark;
                texts[1].fontSize = 36f; SetWeight(texts[1], here); texts[1].color = TextGrey;
            }
            Transform separator = row.transform.Find("Separator");
            if (separator != null && separator.TryGetComponent(out Image sepImage)) sepImage.color = new Color32(0xEC, 0xEE, 0xEB, 0xFF);

            // Tile on the left, outside the row's layout (the row's left padding makes room for it)
            var tileGo = new GameObject("Icon Tile", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            tileGo.transform.SetParent(row.transform, false);
            tileGo.GetComponent<LayoutElement>().ignoreLayout = true;
            var tileRt = (RectTransform)tileGo.transform;
            tileRt.anchorMin = tileRt.anchorMax = tileRt.pivot = new Vector2(0f, 0.5f);
            tileRt.anchoredPosition = new Vector2(RowLeftPadding, 0f);
            tileRt.sizeDelta = new Vector2(TileSize, TileSize);
            Image tile = tileGo.GetComponent<Image>();
            tile.sprite = TileSprite();
            tile.type = Image.Type.Sliced;
            tile.color = tileColor;
            tile.raycastTarget = false;

            Sprite icon = IconFor(kind);
            if (icon != null)
            {
                var iconGo = new GameObject("Icon", typeof(RectTransform), typeof(Image));
                iconGo.transform.SetParent(tileRt, false);
                var iconRt = (RectTransform)iconGo.transform;
                iconRt.anchorMin = iconRt.anchorMax = iconRt.pivot = new Vector2(0.5f, 0.5f);
                iconRt.sizeDelta = new Vector2(TileSize * 0.55f, TileSize * 0.55f);
                Image img = iconGo.GetComponent<Image>();
                img.sprite = icon;
                img.preserveAspect = true;
                img.color = iconColor;
                img.raycastTarget = false;
            }
            else if (font != null)
            {
                TextMeshProUGUI letter = NewRowText(tileRt, font, kind.ToString().Substring(0, 1), 40f, iconColor, TextAlignmentOptions.Center);
                SetWeight(letter, true);
                ((RectTransform)letter.transform).sizeDelta = new Vector2(TileSize, TileSize);
            }

            // Distance on the right, in place of the chevron (once the position is known)
            int rightPadding = -1;
            if (!here && font != null && TryDistanceTo(dest, out float meters))
            {
                Transform chevron = row.transform.Find("Chevron");
                if (chevron != null) chevron.gameObject.SetActive(false);
                TextMeshProUGUI dist = NewRowText(row.transform, font, FormatListDistance(meters), 36f, TextGrey, TextAlignmentOptions.MidlineRight);
                SetWeight(dist, true);
                var rt = (RectTransform)dist.transform;
                rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(1f, 0.5f);
                rt.anchoredPosition = new Vector2(-RowLeftPadding, 0f);
                rt.sizeDelta = new Vector2(DistanceWidth, 60f);
                rightPadding = Mathf.RoundToInt(RowLeftPadding + DistanceWidth + 16f);
            }

            VerticalLayoutGroup layout = row.GetComponent<VerticalLayoutGroup>();
            if (layout != null)
            {
                RectOffset p = layout.padding;
                if (here && CanSortByDistance()) rightPadding = Mathf.RoundToInt(RowLeftPadding + SortPillWidth + 16f); // room for the sort pill
                layout.padding = new RectOffset(Mathf.RoundToInt(RowLeftPadding + TileSize + TileGap),
                    rightPadding >= 0 ? rightPadding : p.right, Mathf.RoundToInt(RowVerticalPadding), Mathf.RoundToInt(RowVerticalPadding));
            }

            if (row.targetGraphic != null)
                row.targetGraphic.color = here ? (Color)new Color32(0xF1, 0xF8, 0xF2, 0xFF) : Color.white;
            if (here)
            {
                Transform chevron = row.transform.Find("Chevron");
                if (chevron != null) chevron.gameObject.SetActive(false);
                hereRow = row;
            }
        }

        private Button hereRow; // the "You are here" row of the last list build (the sort pill goes beside it)

        private bool CanSortByDistance() => aligner != null && aligner.IsAligned;

        /// <summary>
        /// "Nearest ⌄" / "A–Z ⌄" pill: on the right of the "You are here" row, or, with no such row, on a thin strip
        /// above the list. Tapping it switches the order. Only once the position is known (nearest needs it).
        /// </summary>
        private void AddSortPill()
        {
            if (!CanSortByDistance() || resultsContent == null) return;
            Transform parent;
            if (hereRow != null) parent = hereRow.transform;
            else
            {
                var strip = new GameObject("Sort Strip", typeof(RectTransform), typeof(LayoutElement));
                strip.transform.SetParent(resultsContent, false);
                strip.transform.SetSiblingIndex(0);
                LayoutElement le = strip.GetComponent<LayoutElement>();
                le.minHeight = le.preferredHeight = SortPillHeight + 24f;
                spawnedResultRows.Add(strip);
                parent = strip.transform;
            }

            var go = new GameObject("Sort Pill", typeof(RectTransform), typeof(Image), typeof(Button), typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            go.GetComponent<LayoutElement>().ignoreLayout = true;
            var rt = (RectTransform)go.transform;
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(1f, 0.5f);
            rt.anchoredPosition = new Vector2(-RowLeftPadding, 0f);
            rt.sizeDelta = new Vector2(SortPillWidth, SortPillHeight);
            Image bg = go.GetComponent<Image>();
            bg.sprite = TileSprite();
            bg.type = Image.Type.Sliced;
            bg.color = new Color32(0xE3, 0xF1, 0xE5, 0xFF);

            TextMeshProUGUI like = resultItemTemplate != null ? resultItemTemplate.GetComponentInChildren<TextMeshProUGUI>(true) : null;
            if (like != null)
            {
                TextMeshProUGUI label = NewRowText(go.transform, like, listSort == ListSort.Nearest ? "Nearest" : "A\u2013Z", 36f, Green, TextAlignmentOptions.MidlineRight);
                SetWeight(label, true);
                var lrt = (RectTransform)label.transform;
                lrt.anchorMin = new Vector2(0f, 0f); lrt.anchorMax = new Vector2(1f, 1f);
                lrt.offsetMin = new Vector2(16f, 0f); lrt.offsetMax = new Vector2(-70f, 0f);
            }
            Sprite chevronIcon = LoadIcon("icon_chevron_down");
            if (chevronIcon != null)
            {
                var ic = new GameObject("Chevron Down", typeof(RectTransform), typeof(Image));
                ic.transform.SetParent(go.transform, false);
                var irt = (RectTransform)ic.transform;
                irt.anchorMin = irt.anchorMax = irt.pivot = new Vector2(1f, 0.5f);
                irt.anchoredPosition = new Vector2(-24f, 0f);
                irt.sizeDelta = new Vector2(40f, 40f);
                Image img = ic.GetComponent<Image>();
                img.sprite = chevronIcon;
                img.color = Green;
                img.raycastTarget = false;
            }

            go.GetComponent<Button>().onClick.AddListener(() =>
            {
                listSort = listSort == ListSort.Nearest ? ListSort.AZ : ListSort.Nearest;
                RefreshResults();
            });
        }

        private static readonly Dictionary<string, Sprite> loadedIcons = new Dictionary<string, Sprite>();

        private static Sprite LoadIcon(string file)
        {
            if (loadedIcons.TryGetValue(file, out Sprite s) && s != null) return s;
            Texture2D tex = Resources.Load<Texture2D>("NavIcons/" + file);
            s = tex != null ? Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f), 100f) : null;
            loadedIcons[file] = s;
            return s;
        }

        /// <summary>
        /// Design B for the destination sheet (set up once, from code, on the scene's objects under Sheet Content):
        /// "Choose a destination" heading, no status chip, white bordered search box, green/white chips,
        /// a rounded white list card and a green "Update my position" link above a thin line.
        /// </summary>
        private void ApplyDestinationListLook()
        {
            Transform sheet = searchInputField != null ? searchInputField.transform.parent : null;
            if (sheet == null) return;

            Transform title = sheet.Find("Panel Title");
            if (title != null && title.TryGetComponent(out TextMeshProUGUI titleText))
            {
                title.gameObject.SetActive(true);
                titleText.text = "Choose a destination";
                titleText.fontSize = 62f;
                SetWeight(titleText, true);
                titleText.color = TextDark;
                titleText.overflowMode = TextOverflowModes.Overflow;
                titleText.textWrappingMode = TextWrappingModes.NoWrap;
                if (title.TryGetComponent(out LayoutElement titleLayout)) titleLayout.minHeight = titleLayout.preferredHeight = 84f;
            }
            SetActiveChild(sheet, "Panel Subtitle", false);
            SetActiveChild(sheet, "Status Chip", false); // "You are here" in the list says it now

            Transform search = sheet.Find("Search Field");
            if (search != null)
            {
                if (search.TryGetComponent(out Image box)) SetBordered(box, LineColor, Color.white);
                if (search.TryGetComponent(out LayoutElement le)) le.minHeight = le.preferredHeight = 128f;
            }
            Transform chips = sheet.Find("Category Scroller");
            if (chips != null && chips.TryGetComponent(out LayoutElement chipsLayout)) chipsLayout.minHeight = chipsLayout.preferredHeight = 96f;
            tabSelectedColor = Green;
            tabSelectedTextColor = Color.white;
            tabNormalColor = Color.white;
            tabNormalTextColor = TextDark;

            Transform viewport = sheet.Find("Results/Viewport");
            if (viewport != null && viewport.TryGetComponent(out Image card))
            {
                card.sprite = TileSprite();
                card.type = Image.Type.Sliced;
                card.color = Color.white;
            }

            Transform rescan = sheet.Find("Rescan Button");
            if (rescan != null)
            {
                TextMeshProUGUI t = rescan.GetComponentInChildren<TextMeshProUGUI>(true);
                if (t != null) { t.text = "Update my position"; t.fontSize = 42f; SetWeight(t, true); t.color = Green; }
                var line = new GameObject("Top Line", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
                line.transform.SetParent(rescan, false);
                line.GetComponent<LayoutElement>().ignoreLayout = true;
                var lrt = (RectTransform)line.transform;
                lrt.anchorMin = new Vector2(0f, 1f); lrt.anchorMax = new Vector2(1f, 1f); lrt.pivot = new Vector2(0.5f, 1f);
                lrt.offsetMin = new Vector2(0f, -3f); lrt.offsetMax = Vector2.zero;
                Image li = line.GetComponent<Image>();
                li.color = new Color32(0xE3, 0xE6, 0xE2, 0xFF);
                li.raycastTarget = false;
            }

            // The sheet behind it all: light warm grey, so the white search box, chips and list card stand out
            for (Transform t = sheet.parent; t != null && t != sheet.root; t = t.parent)
            {
                if (t.TryGetComponent(out Image bg) && bg.color.a > 0.9f && bg.color.grayscale > 0.9f)
                {
                    bg.color = new Color32(0xF4, 0xF5, 0xF3, 0xFF);
                    break;
                }
            }
        }

        private static void SetActiveChild(Transform parent, string name, bool on)
        {
            Transform t = parent.Find(name);
            if (t != null) t.gameObject.SetActive(on);
        }

        /// <summary>Real Inter SemiBold (or Regular) instead of TextMeshPro's fake bold (see AppFonts).</summary>
        private static void SetWeight(TextMeshProUGUI t, bool semiBold) => CampusNavigation.UI.AppFonts.SetWeight(t, semiBold);

        private const float BorderWidth = 3f;

        /// <summary>
        /// Even border on a rounded image: the image itself takes the border colour, and a "Fill" child with the
        /// same sprite, inset by BorderWidth on every side and drawn first (behind the image's own children),
        /// takes the fill colour.
        /// </summary>
        private static void SetBordered(Image image, Color border, Color fill)
        {
            image.color = border;
            Transform fillT = image.transform.Find("Fill");
            Image fillImage;
            if (fillT == null)
            {
                var go = new GameObject("Fill", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
                go.transform.SetParent(image.transform, false);
                go.transform.SetAsFirstSibling();
                go.GetComponent<LayoutElement>().ignoreLayout = true;
                var rt = (RectTransform)go.transform;
                rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
                rt.offsetMin = new Vector2(BorderWidth, BorderWidth); rt.offsetMax = new Vector2(-BorderWidth, -BorderWidth);
                fillImage = go.GetComponent<Image>();
                fillImage.sprite = image.sprite;
                fillImage.type = image.type;
                fillImage.pixelsPerUnitMultiplier = image.pixelsPerUnitMultiplier;
                fillImage.raycastTarget = false;
            }
            else fillImage = fillT.GetComponent<Image>();
            fillImage.color = fill;
        }

        private static TextMeshProUGUI NewRowText(Transform parent, TextMeshProUGUI like, string text, float size, Color color, TextAlignmentOptions align)
        {
            var go = new GameObject("Text", typeof(RectTransform), typeof(TextMeshProUGUI), typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            go.GetComponent<LayoutElement>().ignoreLayout = true;
            TextMeshProUGUI t = go.GetComponent<TextMeshProUGUI>();
            t.font = like.font;
            t.fontSize = size;
            t.color = color;
            t.alignment = align;
            t.textWrappingMode = TextWrappingModes.NoWrap;
            t.raycastTarget = false;
            t.text = text;
            return t;
        }

        /// <summary>Straight-line distance (m) from the user to a destination: only once the map is aligned.</summary>
        private bool TryDistanceTo(CampusNode node, out float meters)
        {
            meters = 0f;
            Camera cam = Camera.main;
            if (node == null || cam == null || aligner == null || !aligner.IsAligned) return false;
            if (mapRoot == null)
            {
                GameObject root = GameObject.Find("MapRoot");
                if (root == null) return false;
                mapRoot = root.transform;
            }
            Vector3 me = mapRoot.InverseTransformPoint(cam.transform.position);
            meters = Vector2.Distance(new Vector2(me.x, me.z), new Vector2(node.localPosition.x, node.localPosition.z));
            return true;
        }

        /// <summary>"≈ 80 m", "≈ 350 m", "≈ 1.2 km" (straight line, so rounded).</summary>
        private static string FormatListDistance(float m)
        {
            if (m >= 1000f) return $"\u2248 {m / 1000f:0.0} km";
            float step = m < 100f ? 5f : 10f;
            return $"\u2248 {Mathf.Max(step, Mathf.Round(m / step) * step):0} m";
        }


        /// <summary>
        /// True when the map is aligned and the user stands within the arrival radius of
        /// this landmark. Evaluated when the list is built (panel shown, search text or tab changed).
        /// </summary>
        private bool IsUserAtDestination(CampusNode dest)
        {
            return aligner != null && aligner.IsAligned
                && sessionManager != null && sessionManager.IsUserAt(dest);
        }

        /// <summary>The nearest building within this distance (m) is "You are here", even when you're not standing
        /// in its doorway.</summary>
        private const float HereRadius = 30f;

        private CampusNode hereNode; // the "You are here" building of the current list (null = none)

        private bool IsHere(DestinationItem item) => !item.IsOffice && hereNode != null && item.Node == hereNode;

        private CampusNode FindHereNode(List<DestinationItem> items)
        {
            if (aligner == null || !aligner.IsAligned) return null;
            CampusNode best = null;
            float bestDistance = HereRadius;
            foreach (DestinationItem item in items)
            {
                if (item.IsOffice) continue;
                if (IsUserAtDestination(item.Node)) return item.Node;
                if (TryDistanceTo(item.Node, out float d) && d <= bestDistance) { bestDistance = d; best = item.Node; }
            }
            return best;
        }

        private static string DisplayName(CampusNode node)
        {
            return WithoutBsuPrefix(string.IsNullOrEmpty(node.label) ? node.id : node.label);
        }

        private static readonly System.Text.RegularExpressions.Regex BsuPrefix =
            new System.Text.RegularExpressions.Regex(@"^\s*BSU[\s\-\u2013\u2014:,]+(?=\S)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        /// <summary>"BSU Administration Building" -> "Administration Building" (names shown to visitors; search still finds "BSU").</summary>
        private static string WithoutBsuPrefix(string name)
        {
            return string.IsNullOrEmpty(name) ? name : BsuPrefix.Replace(name, "");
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
            if (currentItem != null && NavigationSessionManager.SameDestination(currentItem.Node, node))
                return currentItem;
            return ItemForNode(node);
        }

        /// <summary>Name shown while a destination waits to resume after a tracking loss.</summary>
        private string ResumeLabel()
        {
            if (sessionManager == null) return "";
            string id = sessionManager.InterruptedDestinationId;
            CampusNode waiting = MapDataManager.Instance?.CurrentMap?.nodes?.Find(n => n.id == id);
            if (currentItem != null && NavigationSessionManager.SameDestination(currentItem.Node, waiting))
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
                // Search every entrance: an office's Node ID may point to any door of its building
                CampusNode entrance = allEntrances.Find(n => loc.IsLinkedTo(n));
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

                items.Add(new DestinationItem { Node = entrance, Name = WithoutBsuPrefix(loc.locationName.Trim()), Info = loc, IsOffice = true });
            }
            return items;
        }

        // ================= UI STATE SWITCHERS =================

        public void ShowStartPanel()
        {
            HideArrivalCard();
            SetPanelState(startPanel: true, positioning: false, search: false, activeNav: false);
        }

        /// <summary>
        /// "Finding your position" screen (Start button, "Update my position", tracking loss). Moves on to the
        /// destination list as soon as the map is aligned; if it already is, right away.
        /// </summary>
        public void ShowPositioningPanel()
        {
            HideArrivalCard();
            SetPanelState(startPanel: false, positioning: true, search: false, activeNav: false);
            if (aligner != null) aligner.AnnounceIfAligned();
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
            SetPanelState(startPanel: false, positioning: false, search: true, activeNav: false);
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
            SetPanelState(startPanel: false, positioning: false, search: false, activeNav: true);
            EnsureArrowHeightControl();
            EnsureNavGuidance();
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

        private void SetPanelState(bool startPanel, bool positioning, bool search, bool activeNav)
        {
            if (!search)
                statusCard?.Hide(CardSelect);
            if (this.startPanel != null)
                this.startPanel.SetActive(startPanel);
            if (this.positioningPanel != null)
                this.positioningPanel.SetActive(positioning);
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
                allEntrances = GetAllEntrances(mapData);
                availableDestinations = GetAllDestinations(mapData);
                RefreshResults();
                return;
            }

            if (destinationDropdown == null)
                return;

            allEntrances = GetAllEntrances(mapData);
            availableDestinations = GetAllDestinations(mapData);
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
                    options.Add(DisplayName(dest));
                }
                destinationDropdown.interactable = true;
                if (startNavButton != null)
                    startNavButton.interactable = true;
            }

            destinationDropdown.AddOptions(options);
        }

        // ================= STATUS CARD =================

        private CampusNavigation.UI.ArrowHeightControl arrowHeightControl;

        /// <summary>
        /// Arrow height slider on the right edge (visitors can raise or lower the arrows). Created once; it shows
        /// itself only while the Active Nav Panel is on screen.
        /// </summary>
        private void EnsureArrowHeightControl()
        {
            if (arrowHeightControl != null || activeNavPanel == null)
                return;
            Canvas canvas = activeNavPanel.GetComponentInParent<Canvas>(true);
            TMP_FontAsset font = destinationNameText != null ? destinationNameText.font
                : statusFeedbackText != null ? statusFeedbackText.font : null;
            arrowHeightControl = CampusNavigation.UI.ArrowHeightControl.Create(canvas, activeNavPanel, font);
        }

        /// <summary>Turn hints, vibration and the off-screen route arrow (shown only while navigating).</summary>
        private void EnsureNavGuidance()
        {
            if (navGuidance != null || activeNavPanel == null)
                return;
            Canvas canvas = activeNavPanel.GetComponentInParent<Canvas>(true);
            TMP_FontAsset font = destinationNameText != null ? destinationNameText.font
                : statusFeedbackText != null ? statusFeedbackText.font : null;
            navGuidance = CampusNavigation.UI.NavGuidanceOverlay.Create(canvas, activeNavPanel, font);
        }

        private const string CardWeak = "weak";

        /// <summary>While navigating: a note when the position signal has been weak for a while (arrows may be less precise).</summary>
        private void UpdateWeakSignalNote()
        {
            bool weak = aligner != null && aligner.IsWeakSignal && !IsAdminOpen();
            if (statusCard == null) return;
            if (weak)
                statusCard.Show(CardWeak, CampusNavigation.UI.StatusCard.Kind.Warning, aligner.StatusTitle, aligner.StatusBody, 0f);
            else
                statusCard.Hide(CardWeak);
        }

        private void EnsureStatusCard()
        {
            if (statusCard != null)
                return;
            Component anchor = positioningPanel != null ? (Component)positioningPanel.transform
                : statusFeedbackText != null ? statusFeedbackText : null;
            Canvas canvas = anchor != null ? anchor.GetComponentInParent<Canvas>(true) : null;
            if (canvas == null)
                return;
            TMP_FontAsset font = positioningText != null ? positioningText.font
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
        /// While the positioning screen is open, shows the position status from GeoMapAligner ("Finding your
        /// position…", accuracy, "Almost ready…"), or the lost-place note when navigation is waiting to resume.
        /// </summary>
        private void UpdatePositioningCard()
        {
            bool open = positioningPanel != null && positioningPanel.activeInHierarchy && aligner != null;
            if (!open)
            {
                statusCard.Hide(CardPosition);
                return;
            }

            bool resuming = sessionManager != null && sessionManager.HasInterruptedNavigation;
            statusCard.Show(CardPosition,
                resuming ? CampusNavigation.UI.StatusCard.Kind.Error : CampusNavigation.UI.StatusCard.Kind.Info,
                resuming ? "Oops, we lost your place :(" : aligner.StatusTitle,
                resuming ? $"{aligner.StatusBody} Navigation to {ResumeLabel()} continues automatically." : aligner.StatusBody);
        }

        /// <summary>
        /// The status card carries every positioning message, so the old text line on the positioning screen is
        /// hidden (it sat under the card). It stays in the scene and is still used if there is no card.
        /// </summary>
        private void HideOldPositioningText()
        {
            if (statusCard == null || positioningText == null || positioningPanel == null)
                return;
            Transform pill = positioningText.transform.parent;
            if (pill != null && pill != positioningPanel.transform)
                pill.gameObject.SetActive(false);
            else
                positioningText.gameObject.SetActive(false);
        }

        private void ShowFeedbackMessage(string message)
        {
            // The "Finding your position" reminder is already showing above the list: don't repeat it below.
            if (message == NavigationSessionManager.NOT_ALIGNED_ERROR
                && anchorStatusText != null && anchorStatusText.gameObject.activeInHierarchy)
            {
                if (statusFeedbackText != null) statusFeedbackText.text = "";
                return;
            }

            if (statusFeedbackText != null)
                statusFeedbackText.text = message;
        }

        private void HandleMapLoaded(CampusMapData mapData)
        {
            PopulateDestinations(mapData);
        }

        /// <summary>All entrance (Destination) nodes of the map, in map order.</summary>
        private static List<CampusNode> GetAllEntrances(CampusMapData mapData)
        {
            List<CampusNode> entrances = new List<CampusNode>();
            if (mapData?.nodes == null) return entrances;
            foreach (CampusNode node in mapData.nodes)
                if (node.nodeType == NodeType.Destination) entrances.Add(node);
            return entrances;
        }

        /// <summary>
        /// One destination per building, in map order: entrances sharing a label are one building, listed once
        /// (navigation then picks the closest of its entrances).
        /// </summary>
        private static List<CampusNode> GetAllDestinations(CampusMapData mapData)
        {
            List<CampusNode> destinations = new List<CampusNode>();
            foreach (CampusNode node in GetAllEntrances(mapData))
                if (!destinations.Exists(d => NavigationSessionManager.SameDestination(d, node)))
                    destinations.Add(node);
            return destinations;
        }
    }
}
