using System;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using CampusNavigation.Data;
using CampusNavigation.Localization;
using CampusNavigation.Navigation;

namespace CampusNavigation.Admin
{
    /// <summary>
    /// Admin panel (opened by holding the BSU logo and entering the PIN; see AdminAccessController).
    /// The old on-site recording (NodeRecorder / NodeEditor) is gone: the campus map now comes from the 3D model
    /// and the markers exported in the Editor. The panel lists the on-site tools (AdminToolsController):
    /// QR Sign Check, X-ray View, Walk Test Log, Fix Marker on Site and Arrow Height. Their buttons are made at
    /// runtime from a button already in the panel, and the old recording controls are hidden, so no scene
    /// changes are needed. Also: Bypass Destination (testing), Undo Phone Fixes, Lock and the Done button.
    /// </summary>
    public class AdminUIController : MonoBehaviour
    {
        [Header("Dependencies")]
        [SerializeField] private Transform mapRoot;
        [SerializeField] private Transform arCameraTransform;

        [Header("UI Controls")]
        [Tooltip("Now \"Undo Phone Fixes\": deletes the map saved on this phone (Fix Marker on Site) and reloads the built-in map.")]
        [SerializeField] private Button clearMapButton;
        [SerializeField] private GameObject adminPanel;
        [SerializeField] private TextMeshProUGUI statsText;
        [SerializeField] private Button bypassDestinationButton;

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

        // Old recording controls in the Admin panel: hidden at runtime (delete them from the scene when convenient)
        private static readonly string[] LegacyControlNames =
        {
            "Destination Input", "Record Button", "Row Mark", "Row Link",
            "Mark Destination Button", "Record QR Anchor Button", "Link Junction Button", "Join Path Button",
            "Edit Map Button", "Undo Last Dot Button",
        };

        private static readonly (string label, AdminToolsController.Tool tool)[] ToolButtons =
        {
            ("Scan QR to Align", AdminToolsController.Tool.Align),
            ("Share Map Edits", AdminToolsController.Tool.Share),
            ("QR Sign Check", AdminToolsController.Tool.SignCheck),
            ("X-ray View", AdminToolsController.Tool.XRay),
            ("Walk Test Log", AdminToolsController.Tool.WalkLog),
            ("Fix Marker on Site", AdminToolsController.Tool.FixMarker),
            // ("Arrow Height", AdminToolsController.Tool.ArrowHeight), // hidden for now; the tool still exists
            ("Map Editor", AdminToolsController.Tool.MapEdit),
        };

        private GameObject previousActivePanel;
        private string pendingStatusMessage;
        private float statusMessageTimer;
        private bool applicationQuitting;
        private bool toolButtonsBuilt;

        /// <summary>True while the admin panel is on screen (used by user UI to avoid hijacking it).</summary>
        public bool IsAdminPanelActive => adminPanel != null && adminPanel.activeInHierarchy;

        private enum AdminDialogType { None, ClearMapConfirm }
        private AdminDialogType activeDialog = AdminDialogType.None;
        private int restoreBackgroundFrame = -1;

        private void Awake()
        {
            AutoAssignPanels();
        }

        private void Start()
        {
            AutoAssignPanels();

            if (clearMapButton != null)
            {
                clearMapButton.onClick.AddListener(OnClearMapClicked);
                SetButtonLabel(clearMapButton.gameObject, "Undo Phone Fixes");
            }
            if (bypassDestinationButton != null)
                bypassDestinationButton.onClick.AddListener(OnBypassToDestinationClicked);
            if (lockButton != null)
                lockButton.onClick.AddListener(LockAdmin);

            BuildToolButtons();
            ShowDefaultStatus();
        }

        private void OnEnable()
        {
            // This component lives on the Admin panel: it is enabled exactly when Admin opens.
            // Show the top-right button as "Done", which closes Admin.
            SetDoneButtonVisible(true);
            SetDoneButtonLabel("Done");

            // Admin reopened while a tool card is open: close the tool (a walk log keeps recording)
            if (AdminToolsController.Instance != null && AdminToolsController.Instance.ActiveTool != AdminToolsController.Tool.None)
                AdminToolsController.Instance.CloseTool();

            BuildToolButtons();
            ShowDefaultStatus();
        }

        private void OnDisable()
        {
            // Hiding the panel must not leave a modal dialog open or a stale timed status message behind
            statusMessageTimer = 0f;
            pendingStatusMessage = null;
            activeDialog = AdminDialogType.None;
            restoreBackgroundFrame = -1;
            SetBackgroundInteractable(true);

            // Admin closed (Done, a tool, bypass, or any other way).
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
        /// "Lock" button: closes Admin and any tool (a running walk log is saved), hides the top-right button and
        /// requires the logo hold + PIN again (e.g. before handing the phone to a visitor).
        /// </summary>
        public void LockAdmin()
        {
            if (AdminToolsController.Instance != null) AdminToolsController.Instance.CloseAll();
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
            DestroyDialogTextures();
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

        // ---------- Tool buttons (made at runtime) ----------

        /// <summary>
        /// Hides the old recording controls and adds one button per tool under the Stats card, copied from a
        /// button already in the panel (Record Button, else Bypass Destination, else Lock) so they match its look.
        /// </summary>
        private void BuildToolButtons()
        {
            if (toolButtonsBuilt) return;
            GameObject panel = adminPanel != null ? adminPanel : gameObject;
            Transform content = panel.transform.Find("Safe/Content");
            if (content == null) content = statsText != null ? statsText.transform.parent?.parent : null;
            if (content == null)
            {
                Debug.LogWarning("[AdminUIController] Could not find the Admin panel's Safe/Content: tool buttons not added.");
                return;
            }

            Transform template = FindDeep(content, "Record Button");
            if (template == null && bypassDestinationButton != null) template = bypassDestinationButton.transform;
            if (template == null && lockButton != null) template = lockButton.transform;
            if (template == null || template.GetComponent<Button>() == null)
            {
                Debug.LogWarning("[AdminUIController] No button to copy for the tool buttons.");
                return;
            }

            int index = 0;
            Transform statsCard = statsText != null ? statsText.transform.parent : null;
            if (statsCard != null && statsCard.parent == content) index = statsCard.GetSiblingIndex() + 1;

            foreach (var (label, tool) in ToolButtons)
            {
                GameObject go = Instantiate(template.gameObject, content);
                go.name = "Tool - " + label;
                go.SetActive(true);
                go.transform.SetSiblingIndex(index++);
                Button button = go.GetComponent<Button>();
                button.onClick = new Button.ButtonClickedEvent(); // drop listeners copied from the template
                button.interactable = true;
                AdminToolsController.Tool chosen = tool;
                button.onClick.AddListener(() => OpenTool(chosen));
                SetButtonLabel(go, label);
            }

            foreach (string name in LegacyControlNames)
            {
                Transform t = FindDeep(content, name);
                if (t != null) t.gameObject.SetActive(false);
            }
            toolButtonsBuilt = true;
        }

        /// <summary>
        /// Opens a tool card. Only the Admin panel closes: the app's own screens (Start, Scan, Navigation) stay hidden
        /// so the camera view is clear for the tool. Close on the card brings the previous screen back
        /// (ShowUserPanelAgain); the card's Admin button reopens this panel.
        /// </summary>
        private void OpenTool(AdminToolsController.Tool tool)
        {
            AutoAssignPanels();
            if (adminPanel != null && adminPanel.activeSelf) adminPanel.SetActive(false);
            AdminToolsController.Instance.Open(tool, this);
        }

        /// <summary>A tool card was closed: show the screen that was open before Admin (or the Start screen).</summary>
        public void ShowUserPanelAgain()
        {
            AutoAssignPanels();
            if (adminPanel != null && adminPanel.activeSelf) return; // Admin is open again: leave it
            if (previousActivePanel != null) previousActivePanel.SetActive(true);
            else if (startPanel != null) startPanel.SetActive(true);
        }

        private static void SetButtonLabel(GameObject button, string label)
        {
            TMP_Text text = button.GetComponentInChildren<TMP_Text>(true);
            if (text != null) text.text = label;
            else
            {
                Text legacy = button.GetComponentInChildren<Text>(true);
                if (legacy != null) legacy.text = label;
            }
        }

        private static Transform FindDeep(Transform parent, string name)
        {
            foreach (Transform child in parent)
            {
                if (child.name == name) return child;
                Transform found = FindDeep(child, name);
                if (found != null) return found;
            }
            return null;
        }

        private void ShowDefaultStatus()
        {
            if (statsText == null || statusMessageTimer > 0f) return;
            CampusMapData map = MapDataManager.Instance != null ? MapDataManager.Instance.CurrentMap : null;
            int entrances = 0, signs = 0;
            if (map?.nodes != null)
                foreach (CampusNode n in map.nodes)
                {
                    if (n.nodeType == NodeType.Destination) entrances++;
                    else if (n.nodeType == NodeType.QRAnchor) signs++;
                }
            QRAnchorRelocalizer scanner = QRAnchorRelocalizer.Instance;
            string aligned = scanner != null && scanner.IsRelocalized ? "<color=#34C759>Map aligned</color>" : "<color=#FF9F0A>Map not aligned: scan a sign</color>";
            bool walkLog = AdminToolsController.Instance != null && AdminToolsController.Instance.IsWalkLogRecording;
            statsText.text = $"{entrances} entrances · {signs} QR signs · {aligned}" + (walkLog ? "\n<color=#FF453A>●</color> Walk log recording" : "");
        }

        private void Update()
        {
            if (restoreBackgroundFrame >= 0 && Time.frameCount > restoreBackgroundFrame && activeDialog == AdminDialogType.None)
            {
                restoreBackgroundFrame = -1;
                SetBackgroundInteractable(true);
            }

            // A temporary status message: count down, then go back to the map summary
            if (statusMessageTimer > 0)
            {
                statusMessageTimer -= Time.deltaTime;
                if (statsText != null) statsText.text = pendingStatusMessage;
                if (statusMessageTimer <= 0f) ShowDefaultStatus();
            }
        }

        private void OpenDialog(AdminDialogType type)
        {
            activeDialog = type;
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

            if (activeDialog == AdminDialogType.ClearMapConfirm)
            {
                int clicked = DrawDialog(sw, sh,
                    "Undo Phone Fixes?",
                    "This deletes the map saved on this phone (marker fixes from Fix Marker on Site) and reloads the " +
                    "campus map built into the app. marker_fixes.json is kept.",
                    null,
                    new DialogButton("Undo Phone Fixes", DialogButtonKind.Destructive),
                    new DialogButton("Cancel", DialogButtonKind.Cancel));
                if (clicked == 0)
                {
                    OpenDialog(AdminDialogType.None);
                    ClearMapConfirmed();
                }
                else if (clicked == 1) OpenDialog(AdminDialogType.None);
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

        private void ShowTimedStatusMessage(string message, float duration)
        {
            // Panel hidden: Update() is not running, so a timer would never expire. Just show the text.
            if (!isActiveAndEnabled)
            {
                if (statsText != null) statsText.text = message;
                return;
            }

            pendingStatusMessage = message;
            statusMessageTimer = duration;
            if (statsText != null) statsText.text = message;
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

        /// <summary>Old "Record QR Anchor" button target (still linked in the scene). Recording is gone: does nothing.</summary>
        public void RecordQRAnchorForCurrentSession() { }

        private void OnClearMapClicked()
        {
            // Destructive: ask first (dialog drawn in OnGUI, ClearMapConfirm)
            OpenDialog(AdminDialogType.ClearMapConfirm);
        }

        /// <summary>
        /// Deletes only the map saved on this phone (persistentDataPath) and reloads. Unlike
        /// MapDataManager.DeleteSavedMap this never empties the bundled map in the Editor: that map now comes
        /// from Export Markers to Campus Map.
        /// </summary>
        private void ClearMapConfirmed()
        {
            if (MapDataManager.Instance == null) return;
            try
            {
                string path = System.IO.Path.Combine(Application.persistentDataPath, MapDataManager.MAP_FILE_NAME);
                if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
                MapDataManager.Instance.LoadMap();
                ShowTimedStatusMessage("Phone fixes undone. Built-in map reloaded. Scan a sign again.", 4.0f);
            }
            catch (Exception ex)
            {
                ShowTimedStatusMessage($"<color=red>Could not undo: {ex.Message}</color>", 4.0f);
            }
        }
    }
}
