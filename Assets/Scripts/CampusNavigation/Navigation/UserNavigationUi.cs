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

        private static readonly OfficeCategory[] TabCategories =
        {
            OfficeCategory.AdminOffice,
            OfficeCategory.College,
            OfficeCategory.StudentServices,
            OfficeCategory.Facility
        };

        private readonly List<GameObject> spawnedResultRows = new List<GameObject>();
        private readonly List<Button> spawnedTabs = new List<Button>();
        private readonly List<OfficeCategory?> spawnedTabCategories = new List<OfficeCategory?>();
        private OfficeCategory? selectedCategory; // null = All
        private string searchQuery = "";

        private bool UseDirectorySearch =>
            searchInputField != null && resultsContent != null && resultItemTemplate != null;

        private List<CampusNode> availableDestinations = new List<CampusNode>();
        private TextMeshProUGUI cachedScanHintText;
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
                cancelScanButton.onClick.AddListener(ShowStartPanel);

            if (arrivalCloseButton != null)
                arrivalCloseButton.onClick.AddListener(HideArrivalCard);
            HideArrivalCard();

            SetupDirectorySearch();

            // Relocalization listener (when QR code is scanned)
            if (relocalizer != null)
            {
                relocalizer.OnRelocalizedToAnchor += OnQRAnchorScanned;
                relocalizer.OnSuspiciousRelocalizationDetected += OnSuspiciousRelocalization;
                relocalizer.OnPendingRelocalizationResolved += OnSuspiciousRelocalizationResolved;
            }

            // Navigation events
            if (sessionManager != null)
            {
                sessionManager.OnNavigationFailed += ShowFeedbackMessage;
                sessionManager.OnDestinationReached += OnReachedDestination;
                sessionManager.OnNavigationEnded += HandleNavigationEnded;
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
                relocalizer.OnRelocalizedToAnchor -= OnQRAnchorScanned;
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
            // When navigation is canceled or finished, return to search if aligned, otherwise start
            if ((relocalizer != null && relocalizer.IsRelocalized) || 
                (GpsRelocalizer.Instance != null && GpsRelocalizer.Instance.HasPerformedInitialSnap))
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
            if (cachedScanHintText != null)
            {
                cachedScanHintText.text = hint;
            }
        }

        private void Update()
        {
            if (sessionManager != null && sessionManager.IsNavigating)
            {
                if (distanceText != null)
                {
                    distanceText.text = $"{sessionManager.RemainingDistance:F1} m";
                }
            }

            // Show "Approximate Alignment" notice ONLY when not precision relocalized
            if (anchorStatusText != null)
            {
                bool isPrecision = relocalizer != null && relocalizer.IsRelocalized;
                bool isCoarse = GpsRelocalizer.Instance != null && GpsRelocalizer.Instance.HasPerformedInitialSnap;
                
                if (!isPrecision)
                {
                    if (isCoarse)
                    {
                        anchorStatusText.text = "<color=yellow>! Approximate GPS Alignment</color>";
                    }
                    else
                    {
                        anchorStatusText.text = "Waiting for alignment...";
                    }
                }
            }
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
            // If already relocalized in this session, go straight to destination select
            if (relocalizer != null && relocalizer.IsRelocalized)
            {
                ShowSearchPanel();
            }
            else
            {
                // Prompt student to scan entrance QR code
                ShowScanPromptPanel();
            }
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
                anchorStatusText.text = $"✓ Location Verified: {label}";
            }

            // Do not interrupt active navigation with the search panel
            if (sessionManager != null && sessionManager.IsNavigating)
            {
                ShowFeedbackMessage($"Resynchronized to {label}");
                return;
            }

            // Move to Phase 3: Show destination selection
            ShowSearchPanel();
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
            if (chosenDest == null || sessionManager == null)
                return;

            bool success = sessionManager.StartNavigation(chosenDest.id);

            if (success)
            {
                ShowActiveNavPanel(
                    string.IsNullOrEmpty(chosenDest.label) ? chosenDest.id : chosenDest.label
                );
            }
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
            // CurrentDestination is still set here: this event fires before StopNavigation clears it.
            CampusNode destination = sessionManager != null ? sessionManager.CurrentDestination : null;

            // Don't clear status here, then set the arrival message after the panel switch.
            // (HandleNavigationEnded also calls ShowSearchPanelInternal(false) right after this event.)
            ShowSearchPanelInternal(false);
            ShowFeedbackMessage("You have arrived at your destination!");
            ShowArrivalCard(destination);
        }

        // ================= ARRIVAL CARD =================

        private void ShowArrivalCard(CampusNode destination)
        {
            if (arrivalPanel == null)
                return;

            LocationInfo info = LookupInfo(destination, null);
            string officeName = destination == null ? "your destination" : DisplayName(destination);

            bool hasBuilding = info != null && !string.IsNullOrWhiteSpace(info.building);

            if (arrivalTitleText != null)
            {
                arrivalTitleText.text = hasBuilding
                    ? $"You've reached the {info.building.Trim()} entrance"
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
                foreach (OfficeCategory category in TabCategories)
                    CreateTab(OfficeCategoryNames.Display(category), category);
                UpdateTabVisuals();
            }
        }

        private void CreateTab(string title, OfficeCategory? category)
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

        private void OnCategoryTabClicked(OfficeCategory? category)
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

            List<CampusNode> sorted = new List<CampusNode>(availableDestinations);
            sorted.Sort((a, b) => string.Compare(DisplayName(a), DisplayName(b), System.StringComparison.OrdinalIgnoreCase));

            foreach (CampusNode dest in sorted)
            {
                LocationInfo info = LookupInfo(dest, null);
                OfficeCategory category = info != null ? info.category : OfficeCategory.Unspecified;

                if (selectedCategory.HasValue && category != selectedCategory.Value)
                    continue;

                string haystack = (DisplayName(dest) + " "
                    + (info != null ? info.aliases + " " + info.building + " " + info.locationName : ""))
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

                CreateResultRow(dest, info);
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

        private void CreateResultRow(CampusNode dest, LocationInfo info)
        {
            Button row = Instantiate(resultItemTemplate, resultsContent);
            row.gameObject.name = $"Result_{dest.id}";
            row.gameObject.SetActive(true);

            string title = DisplayName(dest);
            string subtitle = FormatLocationLine(info);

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
                    : $"{title}\n<size=75%>{subtitle}</size>";
            }

            CampusNode captured = dest;
            row.onClick.AddListener(() => StartNavigationTo(captured));
            spawnedResultRows.Add(row.gameObject);
        }

        private static string DisplayName(CampusNode node)
        {
            return string.IsNullOrEmpty(node.label) ? node.id : node.label;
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
                destinationNameText.text = $"GOING TO: {destName}";

            UpdateOfficeHours(destName);
        }

        private void UpdateOfficeHours(string destName)
        {
            if (officeHoursPanel == null && officeHoursText == null) return;

            // Prefer the exact destination node (nodeId link), fall back to name matching
            CampusNode destNode = sessionManager != null ? sessionManager.CurrentDestination : null;
            LocationInfo info = LookupInfo(destNode, destName);

            if (info != null)
{
                if (officeHoursText != null)
                {
                    string details = $"<b>OFFICE HOURS:</b> {info.openDays} ({info.officeHours})";
                    if (!string.IsNullOrEmpty(info.additionalInfo))
                    {
                        details += $" | {info.additionalInfo}";
                    }

                    string locationLine = FormatLocationLine(info);
                    if (!string.IsNullOrEmpty(locationLine))
                    {
                        details = $"{locationLine}\n{details}";
                    }
                    officeHoursText.text = details;
                }
                if (officeHoursPanel != null)
                {
                    officeHoursPanel.SetActive(true);
                }
            }
            else
            {
                // Fallback if no specific database entry exists
                if (officeHoursText != null)
                {
                    officeHoursText.text = "<b>OFFICE HOURS:</b> Mon - Fri (8:00 AM - 5:00 PM)";
                }
                if (officeHoursPanel != null)
                {
                    officeHoursPanel.SetActive(true);
                }
            }
        }

        private void SetPanelState(bool startPanel, bool scanPrompt, bool search, bool activeNav)
        {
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

        private void ShowFeedbackMessage(string message)
        {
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
