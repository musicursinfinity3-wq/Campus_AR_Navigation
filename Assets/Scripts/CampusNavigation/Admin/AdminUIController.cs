using System;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using CampusNavigation.Data;
using CampusNavigation.Localization;
using CampusNavigation.Navigation;

namespace CampusNavigation.Admin
{
    public class AdminUIController : MonoBehaviour
    {
        [Header("Dependencies")]
        [SerializeField] private NodeRecorder recorder;
        [SerializeField] private Transform mapRoot;
        [SerializeField] private Transform arCameraTransform;

        [Header("UI Controls")]
[SerializeField] private Button clearMapButton;
        [SerializeField] private GameObject adminPanel;
        [SerializeField] private Button recordButton;
        [SerializeField] private TextMeshProUGUI recordButtonText;
        [SerializeField] private Button markDestinationButton;
        [SerializeField] private TMP_InputField destinationInputField;
        [SerializeField] private TextMeshProUGUI statsText;
        [SerializeField] private Button bypassDestinationButton;
        [SerializeField] private Button linkJunctionButton;
        [SerializeField] private Button joinPathButton;

        [Header("Map Editing (optional)")]
        [Tooltip("\"Edit Map\" button: shows the recorded dots on the ground (scan a QR sign first on the phone).")]
        [SerializeField] private Button editMapButton;

        [Tooltip("\"Undo Last Dot\" button: removes the newest dot while recording; its label becomes \"Resume\" after an undo.")]
        [SerializeField] private Button undoDotButton;

        private NodeEditor nodeEditor;

        [Header("Managed UI Panels")]
[SerializeField] private GameObject startPanel;
        [SerializeField] private GameObject scanPromptPanel;
        [SerializeField] private GameObject userNavPanel;
        [SerializeField] private UserNavigationUI userNavigationUI;

        [Header("Hidden Access")]
        [Tooltip("Top-right button shown only while the Admin panel is open (labelled \"Done\"; it closes Admin). " +
                 "Admin itself is opened by long-pressing the BSU logo and entering the PIN.")]
        [SerializeField] private Button adminDoneButton;

        [Tooltip("\"Lock\" button in the Admin sheet: closes Admin and requires the logo hold + PIN again.")]
        [SerializeField] private Button lockButton;

        private GameObject previousActivePanel;
        private string pendingStatusMessage;
        private float statusMessageTimer;
        private Camera cachedMainCamera;
        private Action<string> recordingErrorHandler;
        private bool applicationQuitting;

        /// <summary>True while the admin panel is on screen (used by user UI to avoid hijacking it).</summary>
        public bool IsAdminPanelActive => adminPanel != null && adminPanel.activeInHierarchy;

        // Authoring dialog state
private enum AdminDialogType { None, StartNodeSelection, EndNodeSelection, NodePicker, JoinPathConfirm, ClearMapConfirm }
        private AdminDialogType activeDialog = AdminDialogType.None;
        private CampusNode nearestNodeFound;
        private float nearestNodeDist;
        private Vector2 pickerScrollPos;
        private int restoreBackgroundFrame = -1;

        private void Awake()
{
            AutoAssignPanels();
        }

        private void Start()
        {
            AutoAssignPanels();
            cachedMainCamera = Camera.main;

            if (recorder == null)
recorder = NodeRecorder.Instance != null ? NodeRecorder.Instance : FindFirstObjectByType<NodeRecorder>();

            if (clearMapButton != null)
                clearMapButton.onClick.AddListener(OnClearMapClicked);
            if (recordButton != null)
                recordButton.onClick.AddListener(OnRecordButtonClicked);
            if (markDestinationButton != null)
                markDestinationButton.onClick.AddListener(OnMarkDestinationClicked);
            if (bypassDestinationButton != null)
                bypassDestinationButton.onClick.AddListener(OnBypassToDestinationClicked);
            if (linkJunctionButton != null)
                linkJunctionButton.onClick.AddListener(OnLinkJunctionClicked);
            if (joinPathButton != null)
                joinPathButton.onClick.AddListener(OnJoinPathClicked);
            if (lockButton != null)
                lockButton.onClick.AddListener(LockAdmin);
            if (editMapButton != null)
                editMapButton.onClick.AddListener(OnEditMapClicked);
            if (undoDotButton != null)
                undoDotButton.onClick.AddListener(OnUndoDotClicked);

            EnsureNodeEditor();
            if (nodeEditor != null)
                nodeEditor.OnEditModeExited += HandleEditModeExited;

            if (recorder != null)
            {
                recordingErrorHandler = HandleRecordingError;
                recorder.OnRecordingError += recordingErrorHandler;
                recorder.OnRecordingStateChanged += HandleRecordingStateChanged;
            }

            UpdateUI();
        }

        private void OnEnable()
        {
            // This component lives on the Admin panel: it is enabled exactly when Admin opens.
            // Show the top-right button as "Done", which closes Admin.
            SetDoneButtonVisible(true);
            SetDoneButtonLabel("Done");

            // Admin reopened (e.g. via the top-right "Admin" button) while Edit Map is open: close Edit Map
            if (nodeEditor != null && nodeEditor.IsEditing)
            {
                bool hadChanges = nodeEditor.HasUnsavedChanges;
                nodeEditor.ExitEditMode(); // unsaved edits are discarded
                if (hadChanges)
                    ShowTimedStatusMessage("<color=yellow>Edit Map closed: unsaved changes discarded.</color>", 3.0f);
            }
        }

        private void OnDisable()
        {
            // Hiding the panel must not leave a modal dialog open (it pauses breadcrumb drops)
            // or a stale timed status message behind. (Status messages are timer-driven here, not a coroutine.)
            statusMessageTimer = 0f;
            pendingStatusMessage = null;
            activeDialog = AdminDialogType.None;
            if (recorder != null) recorder.IsDialogOpen = false;
            restoreBackgroundFrame = -1;
            SetBackgroundInteractable(true);

            // Admin closed (Done, bypass, or any other way).
            // While unlocked this session the button stays as an "Admin" toggle; otherwise it hides again.
            if (!applicationQuitting)
            {
                if (AdminAccessController.IsUnlocked)
                    SetDoneButtonLabel("Admin");
                else
                    SetDoneButtonVisible(false);
            }
        }

        /// <summary>
        /// "Lock" button: closes Admin, hides the top-right button and requires the logo hold + PIN again
        /// (e.g. before handing the phone to a visitor). Refused while recording.
        /// </summary>
        public void LockAdmin()
        {
            if (recorder != null && recorder.IsRecording)
            {
                ShowTimedStatusMessage("Stop recording before locking Admin", 3.0f);
                return;
            }

            AdminAccessController.Lock();
            if (adminPanel != null && adminPanel.activeSelf)
                ToggleAdminPanel(); // OnDisable then hides the button (no longer unlocked)
            else
                SetDoneButtonVisible(false);
        }

        private void OnApplicationQuit()
        {
            applicationQuitting = true;
        }

        private GameObject GetDoneButtonObject()
        {
            if (adminDoneButton != null)
                return adminDoneButton.gameObject;
            Transform parent = transform.parent;
            Transform found = parent != null ? parent.Find("Toggle Admin Button") : null;
            return found != null ? found.gameObject : null;
        }

        private void SetDoneButtonLabel(string label)
        {
            GameObject done = GetDoneButtonObject();
            TMP_Text text = done != null ? done.GetComponentInChildren<TMP_Text>(true) : null;
            if (text != null)
                text.text = label;
        }

        private void SetDoneButtonVisible(bool visible)
        {
            GameObject done = GetDoneButtonObject();
            if (done == null)
                return;

            done.SetActive(visible);
            if (visible)
                done.transform.SetAsLastSibling();
        }

        private void OnDestroy()
        {
            if (recorder != null)
            {
                if (recordingErrorHandler != null)
                    recorder.OnRecordingError -= recordingErrorHandler;
                recorder.OnRecordingStateChanged -= HandleRecordingStateChanged;
            }
            recordingErrorHandler = null;
            if (nodeEditor != null)
                nodeEditor.OnEditModeExited -= HandleEditModeExited;
            DestroyDialogTextures();
        }

        private void HandleRecordingError(string msg)
        {
            ShowTimedStatusMessage($"<color=red>Error: {msg}</color>", 4.0f);
            // A failed start/stop leaves recorder state unchanged: resync the button from the source of truth
            RefreshRecordButtonText();
        }

        private void HandleRecordingStateChanged()
        {
            UpdateUI();
        }

        private void RefreshRecordButtonText()
        {
            if (recordButtonText == null) return;
            bool recording = recorder != null && recorder.IsRecording;
            recordButtonText.text = recording ? "Stop & Save" : "Start Record";
        }

        private void AutoAssignPanels()
        {
            Transform root = transform.parent != null ? transform.parent : transform;
            if (startPanel == null)
            {
                var t = root.Find("StartPanel");
                if (t != null) startPanel = t.gameObject;
            }
            if (scanPromptPanel == null)
            {
                var t = root.Find("Scan Prompt Panel");
                if (t != null) scanPromptPanel = t.gameObject;
            }
            if (userNavPanel == null)
            {
                var t = root.Find("User Navigation Panel");
                if (t != null) userNavPanel = t.gameObject;
            }
            if (userNavigationUI == null)
            {
                userNavigationUI = FindFirstObjectByType<UserNavigationUI>();
            }
            if (adminPanel == null)
            {
                adminPanel = gameObject;
            }
        }

        private void Update()
        {
            if (restoreBackgroundFrame >= 0 && Time.frameCount > restoreBackgroundFrame && activeDialog == AdminDialogType.None)
            {
                restoreBackgroundFrame = -1;
                SetBackgroundInteractable(true);
            }

            // If a temporary status message is active, update timer and preserve it
            if (statusMessageTimer > 0)
            {
                statusMessageTimer -= Time.deltaTime;
                if (statsText != null)
                {
                    statsText.text = pendingStatusMessage;
                }
                return;
            }

            if (recorder != null && recorder.IsRecording && statsText != null)
            {
                if (recorder.IsBreadcrumbPaused)
                {
                    statsText.text = $"Nodes: {recorder.RecordedNodeCount} | Edges: {recorder.RecordedEdgeCount}\n" +
                                     "<color=yellow><b>Paused:</b></color> walk back to the yellow dot, then tap Resume.";
                }
                else
                {
                    statsText.text = $"Nodes: {recorder.RecordedNodeCount} | Edges: {recorder.RecordedEdgeCount}\n" +
                                     $"Next Breadcrumb: {recorder.DistanceToNextDrop:F1}m / {recorder.NodeDropInterval:F1}m";
                }

                // A QR sign in view: show the scanner's guidance so the admin knows when Record QR Anchor is accurate
                QRAnchorRelocalizer scanner = QRAnchorRelocalizer.Instance;
                if (scanner != null && scanner.IsSignInView)
                {
                    string color = scanner.ScanHint == QRAnchorRelocalizer.HINT_READY_TO_RECORD ? "#34C759"
                                 : scanner.IsScanQualityOk ? "#FFD60A" : "#FF9F0A";
                    statsText.text += $"\n<color={color}>QR: {scanner.ScanHint}</color>";
                }
            }
        }

        private void OnRecordButtonClicked()
        {
            if (recorder == null) return;

            if (!recorder.IsRecording)
            {
                // Find nearest node to suggest starting point
                FindNearestNodeForDialog();
                if (nearestNodeFound != null && nearestNodeDist < 10.0f)
                {
                    OpenDialog(AdminDialogType.StartNodeSelection);
                }
                else
                {
                    recorder.StartRecording();
                }
            }
            else
            {
                // Suggest an end link only to a point elsewhere on the map, never to the dots just recorded
                FindNearestNodeForDialog(excludeJustRecorded: true);
                if (nearestNodeFound != null && nearestNodeDist < 8.0f)
                {
                    OpenDialog(AdminDialogType.EndNodeSelection);
                }
                else
                {
                    recorder.StopAndSaveRecording(null, dropNodeAtCurrentPosition: true);
                }
            }
            UpdateUI();
        }

        private void OnJoinPathClicked()
        {
            if (recorder == null || !recorder.IsRecording) return;
            OpenDialog(AdminDialogType.JoinPathConfirm);
        }

        private void FindNearestNodeForDialog(bool excludeJustRecorded = false)
        {
            // Reset first so an early return can't leave a stale result from a previous call
            nearestNodeFound = null;
            nearestNodeDist = float.MaxValue;

            if (MapDataManager.Instance?.CurrentMap?.nodes == null) return;

            Transform cam = arCameraTransform != null ? arCameraTransform : (cachedMainCamera != null ? cachedMainCamera.transform : null);
            if (cam == null || mapRoot == null) return;

            Vector3 userLocalPos = mapRoot.InverseTransformPoint(cam.position);

            foreach (var node in MapDataManager.Instance.CurrentMap.nodes)
            {
                // QR anchors are side spurs: never suggest them as start/end of a walkway recording
                if (node.nodeType == NodeType.QRAnchor) continue;

                // Finish dialog: never the admin's recent dots (last 5 / within 3 hops), and dots from this
                // same recording only when the admin really walked a loop back to them
                if (excludeJustRecorded && recorder != null
                    && (recorder.IsRecentOrNearbyNode(node.id) || recorder.IsSessionNodeWithoutLoop(node, userLocalPos)))
                    continue;

                float d = Vector3.Distance(userLocalPos, node.localPosition);
                if (d < nearestNodeDist)
                {
                    nearestNodeDist = d;
                    nearestNodeFound = node;
                }
            }
        }

        private void OpenDialog(AdminDialogType type)
        {
            activeDialog = type;
            if (recorder != null) recorder.IsDialogOpen = (type != AdminDialogType.None);
            if (type == AdminDialogType.NodePicker) pickerScrollPos = Vector2.zero;

            if (type == AdminDialogType.None)
            {
                // Re-enable one frame later, so the finger lifting off a dialog button can't
                // also complete a tap on the Admin button underneath it
                restoreBackgroundFrame = Time.frameCount + 1;
            }
            else
            {
                restoreBackgroundFrame = -1;
                SetBackgroundInteractable(false);
            }
        }

        /// <summary>
        /// IMGUI dialogs don't block uGUI raycasts, so a tap on a dialog could also press the Admin button
        /// underneath it (e.g. Stop &amp; Save, Clear Map). Disable the Admin buttons while a dialog is open.
        /// </summary>
        private void SetBackgroundInteractable(bool interactable)
        {
            GameObject panel = adminPanel != null ? adminPanel : gameObject;
            CanvasGroup group = panel.GetComponent<CanvasGroup>();
            if (group == null)
            {
                if (interactable) return; // nothing was blocked
                group = panel.AddComponent<CanvasGroup>();
            }
            group.interactable = interactable;

            if (adminDoneButton != null)
                adminDoneButton.interactable = interactable;
        }

        // ---------- Admin dialogs (IMGUI) ----------

        private enum DialogButtonKind { Primary, Secondary, Destructive, Cancel }

        private struct DialogButton
        {
            public string label;
            public DialogButtonKind kind;
            public DialogButton(string label, DialogButtonKind kind) { this.label = label; this.kind = kind; }
        }

        // Layout (in reference pixels of a 1080-wide screen; scaled up on wider screens)
        private const float DIALOG_MAX_WIDTH = 960f;
        private const float DIALOG_SIDE_MARGIN = 40f;
        private const float DIALOG_PADDING = 48f;
        private const float DIALOG_BUTTON_HEIGHT = 112f;
        private const float DIALOG_BUTTON_GAP = 18f;
        private const int DIALOG_CARD_RADIUS = 36;
        private const int DIALOG_BUTTON_RADIUS = 24;
        private const float PICKER_DRAG_THRESHOLD = 20f;

        private static readonly Color DialogCardColor = new Color32(0x1C, 0x1C, 0x1E, 0xFF);
        private static readonly Color DialogBackdropColor = new Color(0f, 0f, 0f, 0.6f);
        private static readonly Color DialogPrimaryColor = new Color32(0x2E, 0x7D, 0x32, 0xFF);
        private static readonly Color DialogPrimaryPressedColor = new Color32(0x1F, 0x5E, 0x22, 0xFF);
        private static readonly Color DialogSecondaryColor = new Color32(0x3A, 0x3A, 0x3C, 0xFF);
        private static readonly Color DialogSecondaryPressedColor = new Color32(0x2A, 0x2A, 0x2C, 0xFF);
        private static readonly Color DialogTitleColor = Color.white;
        private static readonly Color DialogMessageColor = new Color32(0xD1, 0xD1, 0xD6, 0xFF);
        private static readonly Color DialogHintColor = new Color32(0x98, 0x98, 0x9F, 0xFF);
        private static readonly Color DialogDestructiveTextColor = new Color32(0xFF, 0x45, 0x3A, 0xFF);

        private bool dialogStylesReady;
        private GUIStyle dialogCardStyle, dialogTitleStyle, dialogMessageStyle, dialogHintStyle;
        private GUIStyle dialogPrimaryStyle, dialogSecondaryStyle, dialogDestructiveStyle, dialogCancelStyle;
        private Texture2D backdropTex, cardTex, primaryTex, primaryPressedTex, secondaryTex, secondaryPressedTex;
        private bool pickerDragged;
        private Vector2 pickerDragStart;

        private void OnGUI()
        {
            if (activeDialog == AdminDialogType.None) return;

            EnsureDialogStyles();

            float scale = Mathf.Max(1f, Screen.width / 1080f);
            Matrix4x4 origMatrix = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));

            float sw = Screen.width / scale;
            float sh = Screen.height / scale;

            // Dim everything behind the dialog
            GUI.DrawTexture(new Rect(0f, 0f, sw, sh), backdropTex);

            switch (activeDialog)
            {
                case AdminDialogType.StartNodeSelection:
                {
                    string label = nearestNodeFound != null ? nearestNodeFound.label : "a point";
                    int clicked = DrawDialog(sw, sh,
                        "Start Recording",
                        $"'{label}' is {nearestNodeDist:F1} m away. Continue the path from this point?",
                        null,
                        new DialogButton("Yes, start from this point", DialogButtonKind.Primary),
                        new DialogButton("No, start a new point here", DialogButtonKind.Secondary),
                        new DialogButton("Choose another point…", DialogButtonKind.Secondary),
                        new DialogButton("Cancel", DialogButtonKind.Cancel));
                    if (clicked == 0 && nearestNodeFound != null)
                    {
                        recorder.StartRecording(nearestNodeFound.id);
                        OpenDialog(AdminDialogType.None);
                    }
                    else if (clicked == 1)
                    {
                        recorder.StartRecording();
                        OpenDialog(AdminDialogType.None);
                    }
                    else if (clicked == 2) OpenDialog(AdminDialogType.NodePicker);
                    else if (clicked == 3) OpenDialog(AdminDialogType.None);
                    break;
                }

                case AdminDialogType.EndNodeSelection:
                {
                    string label = nearestNodeFound != null ? nearestNodeFound.label : "a point";
                    int clicked = DrawDialog(sw, sh,
                        "Finish Recording",
                        $"'{label}' is {nearestNodeDist:F1} m away. Connect your path to it and finish?",
                        "Connect only if your path continues into that point on the ground (not across a wall, fence or another walkway).",
                        new DialogButton("Yes, connect and finish", DialogButtonKind.Primary),
                        new DialogButton("No, finish here", DialogButtonKind.Secondary),
                        new DialogButton("Keep recording", DialogButtonKind.Cancel));
                    if (clicked == 0 && nearestNodeFound != null)
                    {
                        recorder.StopAndSaveRecording(nearestNodeFound.id);
                        OpenDialog(AdminDialogType.None);
                    }
                    else if (clicked == 1)
                    {
                        recorder.StopAndSaveRecording(null, dropNodeAtCurrentPosition: true);
                        OpenDialog(AdminDialogType.None);
                    }
                    else if (clicked == 2) OpenDialog(AdminDialogType.None);
                    break;
                }

                case AdminDialogType.NodePicker:
                    DrawNodePicker(sw, sh);
                    break;

                case AdminDialogType.JoinPathConfirm:
                {
                    int clicked = DrawDialog(sw, sh,
                        "Join Existing Path",
                        "Split the nearest path segment here and connect your recording to it?",
                        null,
                        new DialogButton("Yes, join path", DialogButtonKind.Primary),
                        new DialogButton("Cancel", DialogButtonKind.Cancel));
                    if (clicked == 0)
                    {
                        if (recorder.SplitNearestEdge())
                        {
                            ShowTimedStatusMessage("<color=green>Path Joined Successfully!</color>", 3.0f);
                        }
                        else
                        {
                            ShowTimedStatusMessage("<color=yellow>No edge found nearby to join.</color>", 3.0f);
                        }
                        OpenDialog(AdminDialogType.None);
                    }
                    else if (clicked == 1) OpenDialog(AdminDialogType.None);
                    break;
                }

                case AdminDialogType.ClearMapConfirm:
                {
#if UNITY_EDITOR
                    const string clearMessage = "Editor: this deletes the recorded map AND empties the bundled map that goes into your APK " +
                                                "(StreamingAssets). A backup is saved to the MapBackups folder in your project.";
#else
                    const string clearMessage = "This deletes the map recorded on this phone and reloads the built-in campus map. This can't be undone.";
#endif
                    int clicked = DrawDialog(sw, sh,
                        "Clear Map?",
                        clearMessage,
                        null,
                        new DialogButton("Delete Recorded Map", DialogButtonKind.Destructive),
                        new DialogButton("Cancel", DialogButtonKind.Cancel));
                    if (clicked == 0)
                    {
                        OpenDialog(AdminDialogType.None);
                        ClearMapConfirmed();
                    }
                    else if (clicked == 1) OpenDialog(AdminDialogType.None);
                    break;
                }
            }

            GUI.matrix = origMatrix;
        }

        /// <summary>
        /// Draws a centered card (title, message, optional hint, stacked buttons) sized to its content.
        /// Returns the index of the button tapped this event, or -1.
        /// </summary>
        private int DrawDialog(float sw, float sh, string title, string message, string hint, params DialogButton[] buttons)
        {
            float cardW = Mathf.Min(sw - 2f * DIALOG_SIDE_MARGIN, DIALOG_MAX_WIDTH);
            float innerW = cardW - 2f * DIALOG_PADDING;

            GUIContent titleContent = new GUIContent(title);
            GUIContent messageContent = new GUIContent(message);
            GUIContent hintContent = string.IsNullOrEmpty(hint) ? null : new GUIContent(hint);

            float titleH = dialogTitleStyle.CalcHeight(titleContent, innerW);
            float messageH = dialogMessageStyle.CalcHeight(messageContent, innerW);
            float hintH = hintContent != null ? dialogHintStyle.CalcHeight(hintContent, innerW) : 0f;
            float buttonsH = buttons.Length * DIALOG_BUTTON_HEIGHT + Mathf.Max(0, buttons.Length - 1) * DIALOG_BUTTON_GAP;

            float cardH = DIALOG_PADDING + titleH + 20f + messageH
                          + (hintContent != null ? 14f + hintH : 0f)
                          + 40f + buttonsH + DIALOG_PADDING;
            cardH = Mathf.Min(cardH, sh - 2f * DIALOG_SIDE_MARGIN);

            Rect card = new Rect((sw - cardW) * 0.5f, (sh - cardH) * 0.5f, cardW, cardH);
            GUI.Box(card, GUIContent.none, dialogCardStyle);

            float x = card.x + DIALOG_PADDING;
            float y = card.y + DIALOG_PADDING;

            GUI.Label(new Rect(x, y, innerW, titleH), titleContent, dialogTitleStyle);
            y += titleH + 20f;
            GUI.Label(new Rect(x, y, innerW, messageH), messageContent, dialogMessageStyle);
            y += messageH;
            if (hintContent != null)
            {
                y += 14f;
                GUI.Label(new Rect(x, y, innerW, hintH), hintContent, dialogHintStyle);
                y += hintH;
            }
            y += 40f;

            int clicked = -1;
            for (int i = 0; i < buttons.Length; i++)
            {
                Rect r = new Rect(x, y, innerW, DIALOG_BUTTON_HEIGHT);
                if (GUI.Button(r, buttons[i].label, StyleFor(buttons[i].kind)))
                    clicked = i;
                y += DIALOG_BUTTON_HEIGHT + DIALOG_BUTTON_GAP;
            }
            return clicked;
        }

        /// <summary>
        /// Start-point picker: a tall card with a touch-scrollable list of walkway nodes and a Back button.
        /// A drag never counts as a tap, so scrolling can't pick a node by accident.
        /// </summary>
        private void DrawNodePicker(float sw, float sh)
        {
            float cardW = Mathf.Min(sw - 2f * DIALOG_SIDE_MARGIN, DIALOG_MAX_WIDTH);
            float cardH = Mathf.Min(sh * 0.72f, sh - 2f * DIALOG_SIDE_MARGIN);
            float innerW = cardW - 2f * DIALOG_PADDING;
            Rect card = new Rect((sw - cardW) * 0.5f, (sh - cardH) * 0.5f, cardW, cardH);
            GUI.Box(card, GUIContent.none, dialogCardStyle);

            float x = card.x + DIALOG_PADDING;
            float y = card.y + DIALOG_PADDING;

            GUIContent titleContent = new GUIContent("Choose Start Point");
            float titleH = dialogTitleStyle.CalcHeight(titleContent, innerW);
            GUI.Label(new Rect(x, y, innerW, titleH), titleContent, dialogTitleStyle);
            y += titleH + 28f;

            float backY = card.yMax - DIALOG_PADDING - DIALOG_BUTTON_HEIGHT;
            Rect listRect = new Rect(x, y, innerW, Mathf.Max(0f, backY - 24f - y));

            var nodes = MapDataManager.Instance?.CurrentMap?.nodes;
            int count = 0;
            if (nodes != null)
                foreach (var n in nodes)
                    if (n.nodeType != NodeType.QRAnchor) count++;

            float rowH = DIALOG_BUTTON_HEIGHT + DIALOG_BUTTON_GAP;
            float contentH = count * rowH;
            float maxScroll = Mathf.Max(0f, contentH - listRect.height);

            // Touch drag scrolling (IMGUI scroll views have no touch drag of their own)
            Event e = Event.current;
            if (e.type == EventType.MouseDown && listRect.Contains(e.mousePosition))
            {
                pickerDragged = false;
                pickerDragStart = e.mousePosition;
            }
            else if (e.type == EventType.MouseDrag && listRect.Contains(e.mousePosition))
            {
                if (!pickerDragged && Vector2.Distance(e.mousePosition, pickerDragStart) > PICKER_DRAG_THRESHOLD)
                    pickerDragged = true;
                if (pickerDragged)
                {
                    pickerScrollPos.y = Mathf.Clamp(pickerScrollPos.y - e.delta.y, 0f, maxScroll);
                    e.Use();
                }
            }
            pickerScrollPos.y = Mathf.Clamp(pickerScrollPos.y, 0f, maxScroll);

            pickerScrollPos = GUI.BeginScrollView(listRect, pickerScrollPos,
                new Rect(0f, 0f, innerW, Mathf.Max(contentH, listRect.height)),
                false, false, GUIStyle.none, GUIStyle.none);

            string pickedId = null;
            if (nodes != null)
            {
                float rowY = 0f;
                foreach (var node in nodes)
                {
                    // QR anchors are side spurs and cannot be a recording start point
                    if (node.nodeType == NodeType.QRAnchor) continue;

                    if (GUI.Button(new Rect(0f, rowY, innerW, DIALOG_BUTTON_HEIGHT), $"{node.label}  ({node.id})", dialogSecondaryStyle)
                        && !pickerDragged)
                    {
                        pickedId = node.id;
                    }
                    rowY += rowH;
                }
            }
            GUI.EndScrollView();

            if (pickedId != null)
            {
                recorder.StartRecording(pickedId);
                OpenDialog(AdminDialogType.None);
                return;
            }

            if (GUI.Button(new Rect(x, backY, innerW, DIALOG_BUTTON_HEIGHT), "Back", dialogCancelStyle))
                OpenDialog(AdminDialogType.StartNodeSelection);
        }

        private GUIStyle StyleFor(DialogButtonKind kind)
        {
            switch (kind)
            {
                case DialogButtonKind.Primary: return dialogPrimaryStyle;
                case DialogButtonKind.Destructive: return dialogDestructiveStyle;
                case DialogButtonKind.Cancel: return dialogCancelStyle;
                default: return dialogSecondaryStyle;
            }
        }

        private void EnsureDialogStyles()
        {
            if (dialogStylesReady && cardTex != null) return;

            backdropTex = MakeSolidTexture(DialogBackdropColor);
            cardTex = MakeRoundedTexture(DialogCardColor, DIALOG_CARD_RADIUS);
            primaryTex = MakeRoundedTexture(DialogPrimaryColor, DIALOG_BUTTON_RADIUS);
            primaryPressedTex = MakeRoundedTexture(DialogPrimaryPressedColor, DIALOG_BUTTON_RADIUS);
            secondaryTex = MakeRoundedTexture(DialogSecondaryColor, DIALOG_BUTTON_RADIUS);
            secondaryPressedTex = MakeRoundedTexture(DialogSecondaryPressedColor, DIALOG_BUTTON_RADIUS);

            dialogCardStyle = new GUIStyle
            {
                border = new RectOffset(DIALOG_CARD_RADIUS, DIALOG_CARD_RADIUS, DIALOG_CARD_RADIUS, DIALOG_CARD_RADIUS),
            };
            dialogCardStyle.normal.background = cardTex;

            dialogTitleStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 46, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, wordWrap = true,
            };
            dialogTitleStyle.normal.textColor = DialogTitleColor;

            dialogMessageStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 34, alignment = TextAnchor.MiddleCenter, wordWrap = true, richText = false,
            };
            dialogMessageStyle.normal.textColor = DialogMessageColor;

            dialogHintStyle = new GUIStyle(dialogMessageStyle) { fontSize = 28 };
            dialogHintStyle.normal.textColor = DialogHintColor;

            dialogPrimaryStyle = MakeButtonStyle(primaryTex, primaryPressedTex, Color.white, FontStyle.Bold);
            dialogSecondaryStyle = MakeButtonStyle(secondaryTex, secondaryPressedTex, Color.white, FontStyle.Normal);
            dialogDestructiveStyle = MakeButtonStyle(secondaryTex, secondaryPressedTex, DialogDestructiveTextColor, FontStyle.Bold);
            dialogCancelStyle = MakeButtonStyle(null, secondaryPressedTex, DialogMessageColor, FontStyle.Normal);

            dialogStylesReady = true;
        }

        private static GUIStyle MakeButtonStyle(Texture2D normal, Texture2D pressed, Color textColor, FontStyle fontStyle)
        {
            GUIStyle style = new GUIStyle
            {
                fontSize = 36,
                fontStyle = fontStyle,
                alignment = TextAnchor.MiddleCenter,
                wordWrap = false,
                clipping = TextClipping.Clip,
                padding = new RectOffset(24, 24, 0, 0),
                border = new RectOffset(DIALOG_BUTTON_RADIUS, DIALOG_BUTTON_RADIUS, DIALOG_BUTTON_RADIUS, DIALOG_BUTTON_RADIUS),
            };
            style.normal.background = normal;
            style.hover.background = normal;
            style.focused.background = normal;
            style.active.background = pressed;
            style.normal.textColor = style.hover.textColor = style.focused.textColor = style.active.textColor = textColor;
            return style;
        }

        private static Texture2D MakeSolidTexture(Color color)
        {
            Texture2D tex = new Texture2D(1, 1, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            tex.SetPixel(0, 0, color);
            tex.Apply();
            return tex;
        }

        /// <summary>Rounded-rectangle texture for 9-slice drawing (GUIStyle.border = radius).</summary>
        private static Texture2D MakeRoundedTexture(Color color, int radius)
        {
            int size = radius * 2 + 2;
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.HideAndDontSave,
            };
            Color[] pixels = new Color[size * size];
            for (int py = 0; py < size; py++)
            {
                for (int px = 0; px < size; px++)
                {
                    // Distance from the nearest corner-circle centre (only matters inside the corner squares)
                    float cx = px < radius ? radius - 0.5f : (px >= size - radius ? size - radius - 0.5f : px + 0.5f);
                    float cy = py < radius ? radius - 0.5f : (py >= size - radius ? size - radius - 0.5f : py + 0.5f);
                    float d = Vector2.Distance(new Vector2(px + 0.5f, py + 0.5f), new Vector2(cx, cy));
                    float alpha = Mathf.Clamp01(radius - d + 0.5f);
                    pixels[py * size + px] = new Color(color.r, color.g, color.b, color.a * alpha);
                }
            }
            tex.SetPixels(pixels);
            tex.Apply();
            return tex;
        }

        private void DestroyDialogTextures()
        {
            Texture2D[] textures = { backdropTex, cardTex, primaryTex, primaryPressedTex, secondaryTex, secondaryPressedTex };
            foreach (var tex in textures)
            {
                if (tex != null) Destroy(tex);
            }
            dialogStylesReady = false;
        }

        private void OnMarkDestinationClicked()
        {
            if (recorder == null || !recorder.IsRecording || recorder.IsDialogOpen) return;

            string destName = destinationInputField != null && !string.IsNullOrEmpty(destinationInputField.text)
                ? destinationInputField.text
                : "Office/Facility";

            recorder.MarkDestination(destName);

            if (destinationInputField != null)
                destinationInputField.text = "";
        }

        public void OnLinkJunctionClicked()
        {
            if (recorder == null || !recorder.IsRecording) return;

            if (recorder.LinkToNearestJunction(out string connectedId, out float dist))
            {
                ShowTimedStatusMessage($"<color=green>Linked to {connectedId} ({dist:F1}m)!</color>", 3.0f);
            }
            else
            {
                ShowTimedStatusMessage("<color=yellow>No nearby node found within link radius.</color>", 3.0f);
            }
        }

        public void RecordQRAnchorForCurrentSession()
        {
            if (recorder == null || !recorder.IsRecording) return;
            recorder.RecordQRAnchor(null, "QR Anchor");
        }

        private void ShowTimedStatusMessage(string message, float duration)
        {
            // Panel hidden: Update() is not running, so a timer would never expire. Just show the text.
            if (!isActiveAndEnabled)
            {
                if (statsText != null)
                {
                    statsText.text = message;
                }
                return;
            }

            pendingStatusMessage = message;
            statusMessageTimer = duration;
            if (statsText != null)
            {
                statsText.text = message;
            }
        }

        private void UpdateUI()
        {
            bool recording = recorder != null && recorder.IsRecording;
            RefreshRecordButtonText();
            if (markDestinationButton != null)
                markDestinationButton.interactable = recording;
            if (destinationInputField != null)
                destinationInputField.interactable = recording;
            if (linkJunctionButton != null)
                linkJunctionButton.interactable = recording;

            if (undoDotButton != null)
            {
                bool paused = recording && recorder.IsBreadcrumbPaused;
                undoDotButton.interactable = recording;
                TextMeshProUGUI undoLabel = undoDotButton.GetComponentInChildren<TextMeshProUGUI>(true);
                if (undoLabel != null)
                    undoLabel.text = paused ? "Resume" : "Undo Last Dot";
            }
            if (editMapButton != null)
                editMapButton.interactable = !recording;
        }

        private void EnsureNodeEditor()
        {
            if (nodeEditor != null) return;
            nodeEditor = NodeEditor.Instance != null ? NodeEditor.Instance : FindFirstObjectByType<NodeEditor>();
            if (nodeEditor == null && recorder != null)
            {
                // No scene setup needed: live next to NodeRecorder
                nodeEditor = recorder.gameObject.AddComponent<NodeEditor>();
            }
        }

        private void OnUndoDotClicked()
        {
            if (recorder == null || !recorder.IsRecording || recorder.IsDialogOpen) return;

            if (recorder.IsBreadcrumbPaused)
            {
                recorder.ResumeBreadcrumbs();
                ShowTimedStatusMessage("<color=green>Recording resumed.</color>", 2.0f);
            }
            else if (recorder.UndoLastNode())
            {
                ShowTimedStatusMessage("<color=yellow>Last dot removed.</color> Walk back to the yellow dot, then tap Resume.", 4.0f);
            }
            UpdateUI();
        }

        private void OnEditMapClicked()
        {
            if (recorder != null && recorder.IsRecording)
            {
                ShowTimedStatusMessage("Stop recording before opening Edit Map.", 3.0f);
                return;
            }

            CampusMapData map = MapDataManager.Instance != null ? MapDataManager.Instance.CurrentMap : null;
            if (map == null || map.nodes == null || map.nodes.Count == 0)
            {
                ShowTimedStatusMessage("No recorded map to show yet.", 3.0f);
                return;
            }

#if !UNITY_EDITOR
            // Dots are drawn where the map is aligned: without a QR scan they would be in the wrong place
            if (QRAnchorRelocalizer.Instance == null || !QRAnchorRelocalizer.Instance.IsRelocalized)
            {
                ShowTimedStatusMessage("Scan a campus QR code first, then tap Edit Map.", 3.0f);
                return;
            }
#endif

            EnsureNodeEditor();
            if (nodeEditor == null || !nodeEditor.EnterEditMode())
            {
                ShowTimedStatusMessage("Couldn't open Edit Map.", 3.0f);
                return;
            }

            // Hide the Admin sheet so the camera view is clear; it reopens when Edit Map closes
            if (adminPanel != null)
                adminPanel.SetActive(false);
        }

        private void HandleEditModeExited()
        {
            AutoAssignPanels();
            if (adminPanel != null && !adminPanel.activeSelf)
            {
                adminPanel.SetActive(true);
                adminPanel.transform.SetAsLastSibling();
            }
        }

        public void ToggleAdminPanel()
        {
            AutoAssignPanels();

            if (adminPanel == null) return;

            bool willOpen = !adminPanel.activeSelf;

            if (willOpen)
            {
                // Remember which panel was open before opening admin
                if (startPanel != null && startPanel.activeSelf) previousActivePanel = startPanel;
                else if (scanPromptPanel != null && scanPromptPanel.activeSelf) previousActivePanel = scanPromptPanel;
                else if (userNavPanel != null && userNavPanel.activeSelf) previousActivePanel = userNavPanel;

                // Hide ALL other panels so ONLY Admin Panel is visible
                if (startPanel != null) startPanel.SetActive(false);
                if (scanPromptPanel != null) scanPromptPanel.SetActive(false);
                if (userNavPanel != null) userNavPanel.SetActive(false);

                // Show only Admin Panel on top
                adminPanel.SetActive(true);
                adminPanel.transform.SetAsLastSibling();

                // Keep Toggle Admin Button on top of Admin Panel
                Transform toggleBtn = adminPanel.transform.parent != null ? adminPanel.transform.parent.Find("Toggle Admin Button") : null;
                if (toggleBtn != null) toggleBtn.SetAsLastSibling();
            }
            else
            {
                adminPanel.SetActive(false);

                // Restore previously active panel, or default to startPanel
                if (previousActivePanel != null)
                {
                    previousActivePanel.SetActive(true);
                }
                else if (startPanel != null)
                {
                    startPanel.SetActive(true);
                }
            }
        }

        public void OnBypassToDestinationClicked()
        {
            AutoAssignPanels();

            // Close Admin Panel
            if (adminPanel != null)
                adminPanel.SetActive(false);

            // Hide other panels
            if (startPanel != null) startPanel.SetActive(false);
            if (scanPromptPanel != null) scanPromptPanel.SetActive(false);

            // Activate Destination (Search) Panel
            if (userNavigationUI != null)
            {
                userNavigationUI.ShowSearchPanel();
            }
            else if (userNavPanel != null)
            {
                userNavPanel.SetActive(true);
                var search = userNavPanel.transform.Find("Search Panel");
                if (search != null) search.gameObject.SetActive(true);
                var activeNav = userNavPanel.transform.Find("Active Nav Panel");
                if (activeNav != null) activeNav.gameObject.SetActive(false);
            }
        }

        private void OnClearMapClicked()
        {
            if (recorder != null && recorder.IsRecording)
            {
                ShowTimedStatusMessage("Stop recording before clearing the map", 3.0f);
                return;
            }
            // Destructive: ask first (dialog drawn in OnGUI, ClearMapConfirm)
            OpenDialog(AdminDialogType.ClearMapConfirm);
        }

        private void ClearMapConfirmed()
        {
            // Recording could have been started while the dialog was open
            if (recorder != null && recorder.IsRecording)
            {
                ShowTimedStatusMessage("Stop recording before clearing the map", 3.0f);
                return;
            }
            if (MapDataManager.Instance != null)
            {
                MapDataManager.Instance.DeleteSavedMap();
#if UNITY_EDITOR
                ShowTimedStatusMessage("Map cleared. Backup saved in MapBackups.", 3.0f);
#else
                ShowTimedStatusMessage("Map cleared. Bundled map reloaded.", 3.0f);
#endif
            }
        }
}
}
