#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using CampusNavigation.Localization;
using UnityEngine;

namespace CampusNavigation.Diagnostics
{
    /// <summary>
    /// Debug overlay for the Editor and Development builds (not compiled into release builds).
    /// A toggle bar at the top-left, below the status bar, shows or hides two panels:
    /// QR (QRAnchorRelocalizer telemetry) and Menu (QRDebugMenu).
    /// Visible panels stack in one column with one shared, readable style that scales with the screen,
    /// so they never overlap each other. Choices are remembered between runs. Created automatically.
    /// </summary>
    public class DebugOverlay : MonoBehaviour
    {
        // Index 1 was the GPS panel (GPS removed 2026-11-10); indices kept so saved toggle choices still match
        public enum Panel { QR = 0, Menu = 2 }

        // Sizes in 1080-wide reference pixels (scaled to the real screen width)
        private const float ReferenceWidth = 1080f;
        private const float Margin = 16f;
        private const float PanelWidth = 700f;
        private const float ToggleMinWidth = 140f;
        public const float ButtonHeight = 72f;
        private const string PrefsPrefix = "CampusNav.DebugOverlay.";

        private static DebugOverlay instance;

        private static GUIStyle panelStyle;
        private static GUIStyle titleStyle;
        private static GUIStyle textStyle;
        private static GUIStyle buttonStyle;
        private static GUIStyle toggleOnStyle;
        private static GUIStyle toggleOffStyle;
        private static GUIStyle toggleAlertStyle;
        private static Texture2D[] textures;

        private readonly bool[] visible = new bool[3];
        private int pendingToggle = -1;
        private global::QRDebugMenu debugMenu;
        private float nextMenuSearch;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            instance = null;
            panelStyle = null;
            textures = null;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Create()
        {
            if (instance != null)
                return;
            GameObject go = new GameObject("[Debug Overlay]");
            DontDestroyOnLoad(go);
            instance = go.AddComponent<DebugOverlay>();
        }

        // ------------------------------------------------------------------ Helpers for panel content

        /// <summary>Bold panel title.</summary>
        public static void Header(string text)
        {
            GUILayout.Label(text, titleStyle ?? GUI.skin.label);
        }

        /// <summary>One line of panel text (rich text allowed, wraps if long).</summary>
        public static void Line(string text)
        {
            GUILayout.Label(text, textStyle ?? GUI.skin.label);
        }

        /// <summary>Touch-sized button. Returns true when tapped.</summary>
        public static bool ActionButton(string text)
        {
            return GUILayout.Button(text, buttonStyle ?? GUI.skin.button, GUILayout.Height(ButtonHeight));
        }

        // ------------------------------------------------------------------ Lifecycle

        private void Awake()
        {
            if (instance != null && instance != this)
            {
                Destroy(gameObject);
                return;
            }
            instance = this;

            for (int i = 0; i < visible.Length; i++)
                visible[i] = PlayerPrefs.GetInt(PrefsPrefix + (Panel)i, 0) == 1;
        }

        private void OnDestroy()
        {
            if (instance != this)
                return;
            instance = null;
            if (textures != null)
            {
                foreach (Texture2D t in textures)
                {
                    if (t != null)
                        Destroy(t);
                }
            }
            textures = null;
            panelStyle = null;
        }

        private void OnGUI()
        {
            EnsureStyles();

            // Apply a toggle tapped in the previous pass (changing what is drawn mid-pass breaks IMGUI layout)
            if (Event.current.type == EventType.Layout && pendingToggle >= 0)
            {
                SetVisible(pendingToggle, !visible[pendingToggle]);
                pendingToggle = -1;
            }

            float scale = Mathf.Max(0.5f, Screen.width / ReferenceWidth);
            Matrix4x4 previousMatrix = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));

            // Top-left, below the status bar / notch
            Rect safe = Screen.safeArea;
            float left = safe.xMin / scale + Margin;
            float top = (Screen.height - safe.yMax) / scale + Margin;
            float width = Mathf.Min(PanelWidth, Screen.width / scale - left - Margin);
            float height = Mathf.Max(0f, Screen.height / scale - top - Margin);

            QRAnchorRelocalizer qr = QRAnchorRelocalizer.Instance;
            global::QRDebugMenu menu = FindMenu();

            bool qrAvailable = qr != null && qr.DebugPanelEnabled;
            bool qrAlert = qrAvailable && qr.NeedsDebugAttention;
            bool menuAvailable = menu != null && menu.DebugMenuEnabled;

            GUILayout.BeginArea(new Rect(left, top, width, height));

            GUILayout.BeginHorizontal();
            if (qrAvailable)
                Toggle(Panel.QR, "QR", qrAlert);
            if (menuAvailable)
                Toggle(Panel.Menu, "Menu", false);
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();

            // A suspicious re-scan needs Confirm/Dismiss: show the QR panel even if it is toggled off
            if (qrAvailable && (visible[(int)Panel.QR] || qrAlert))
                DrawPanel(qr.DrawDebugPanel);
            if (menuAvailable && visible[(int)Panel.Menu])
                DrawPanel(menu.DrawDebugPanel);

            GUILayout.EndArea();
            GUI.matrix = previousMatrix;
        }

        private void Toggle(Panel panel, string label, bool alert)
        {
            bool on = visible[(int)panel];
            GUIStyle style = alert && !on ? toggleAlertStyle : (on ? toggleOnStyle : toggleOffStyle);
            if (GUILayout.Button(alert ? label + " !" : label, style,
                    GUILayout.Height(ButtonHeight), GUILayout.MinWidth(ToggleMinWidth)))
            {
                pendingToggle = (int)panel;
            }
            GUILayout.Space(12f);
        }

        private static void DrawPanel(Action draw)
        {
            GUILayout.Space(12f);
            GUILayout.BeginVertical(panelStyle);
            draw();
            GUILayout.EndVertical();
        }

        private void SetVisible(int panel, bool value)
        {
            visible[panel] = value;
            PlayerPrefs.SetInt(PrefsPrefix + (Panel)panel, value ? 1 : 0);
            PlayerPrefs.Save();
        }

        private global::QRDebugMenu FindMenu()
        {
            if (debugMenu == null && Time.unscaledTime >= nextMenuSearch)
            {
                nextMenuSearch = Time.unscaledTime + 1f;
                debugMenu = FindFirstObjectByType<global::QRDebugMenu>();
            }
            return debugMenu;
        }

        // ------------------------------------------------------------------ Styles

        private static void EnsureStyles()
        {
            if (panelStyle != null && textures != null)
                return;

            Texture2D panelTex = MakeTex(new Color(0f, 0f, 0f, 0.78f));
            Texture2D buttonTex = MakeTex(new Color(1f, 1f, 1f, 0.16f));
            Texture2D buttonPressedTex = MakeTex(new Color(1f, 1f, 1f, 0.34f));
            Texture2D onTex = MakeTex(new Color(0.125f, 0.392f, 0.043f, 1f));   // BSU green #20640B
            Texture2D offTex = MakeTex(new Color(0f, 0f, 0f, 0.6f));
            Texture2D alertTex = MakeTex(new Color(0.85f, 0.45f, 0f, 0.95f));  // amber
            textures = new[] { panelTex, buttonTex, buttonPressedTex, onTex, offTex, alertTex };

            panelStyle = new GUIStyle(GUI.skin.box)
            {
                padding = new RectOffset(24, 24, 20, 20),
                margin = new RectOffset(0, 0, 0, 0),
                border = new RectOffset(0, 0, 0, 0)
            };
            SetBackground(panelStyle, panelTex, panelTex, Color.white);

            titleStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 28,
                fontStyle = FontStyle.Bold,
                richText = true,
                wordWrap = true,
                margin = new RectOffset(0, 0, 0, 8)
            };
            titleStyle.normal.textColor = Color.white;

            textStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 26,
                richText = true,
                wordWrap = true,
                margin = new RectOffset(0, 0, 2, 2)
            };
            textStyle.normal.textColor = new Color(1f, 1f, 1f, 0.92f);

            buttonStyle = new GUIStyle(GUI.skin.button)
            {
                fontSize = 26,
                richText = true,
                alignment = TextAnchor.MiddleCenter,
                border = new RectOffset(0, 0, 0, 0),
                margin = new RectOffset(0, 0, 6, 6)
            };
            SetBackground(buttonStyle, buttonTex, buttonPressedTex, Color.white);

            toggleOnStyle = PillStyle(onTex, Color.white);
            toggleOffStyle = PillStyle(offTex, new Color(1f, 1f, 1f, 0.8f));
            toggleAlertStyle = PillStyle(alertTex, Color.white);
        }

        private static GUIStyle PillStyle(Texture2D background, Color textColor)
        {
            GUIStyle style = new GUIStyle(GUI.skin.button)
            {
                fontSize = 26,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
                padding = new RectOffset(28, 28, 0, 0),
                border = new RectOffset(0, 0, 0, 0),
                margin = new RectOffset(0, 0, 0, 0)
            };
            SetBackground(style, background, background, textColor);
            return style;
        }

        private static void SetBackground(GUIStyle style, Texture2D normal, Texture2D pressed, Color textColor)
        {
            style.normal.background = normal;
            style.hover.background = normal;
            style.focused.background = normal;
            style.active.background = pressed;
            style.onNormal.background = normal;
            style.onHover.background = normal;
            style.onFocused.background = normal;
            style.onActive.background = pressed;
            style.normal.textColor = textColor;
            style.hover.textColor = textColor;
            style.focused.textColor = textColor;
            style.active.textColor = textColor;
            style.onNormal.textColor = textColor;
            style.onHover.textColor = textColor;
            style.onFocused.textColor = textColor;
            style.onActive.textColor = textColor;
        }

        private static Texture2D MakeTex(Color color)
        {
            Texture2D tex = new Texture2D(1, 1, TextureFormat.RGBA32, false)
            {
                hideFlags = HideFlags.HideAndDontSave,
                wrapMode = TextureWrapMode.Clamp
            };
            tex.SetPixel(0, 0, color);
            tex.Apply();
            return tex;
        }
    }
}
#endif
