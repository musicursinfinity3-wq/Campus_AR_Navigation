using System.Collections.Generic;
using CampusNavigation.Navigation;
using CampusNavigation.Visualizer;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace CampusNavigation.UI
{
    /// <summary>
    /// Extra guidance while navigating (only while the Active Nav Panel is on screen):
    ///   - Turn hint bar at the bottom: "In 15 m, turn left", "Turn right now", "Entrance ahead, 8 m", with a
    ///     direction arrow and a Vibration On/Off button (saved on the phone).
    ///   - A short vibration when a turn is about 4 m away (and on arrival, see Vibrate).
    ///   - Off-screen arrow: when the route ahead is not on screen (phone pointed down or sideways), an arrow
    ///     at the screen edge points toward it.
    ///   - "I can see it" button just above the hint bar, once the destination is within SeeItDistance (route
    ///     distance): ends navigation as an arrival (the normal arrival card), for people who spot the building early.
    /// Built entirely in code (no scene setup).
    /// </summary>
    public class NavGuidanceOverlay : MonoBehaviour
    {
        // Canvas reference units (1080 x 1920)
        private const float BarHeight = 132f;
        private const float BarMaxWidth = 960f;
        private const float EdgeMargin = 24f;
        private const float ArrowSize = 120f;

        private const float MinTurnDegrees = 30f;      // smaller bends are "keep going"
        private const float SharpTurnDegrees = 60f;    // up to this: "keep left/right"
        private const float TurnNowDistance = 3f;      // "turn ... now" within this distance
        private const float VibrateDistance = 4f;      // vibrate once when a turn comes this close
        private const float SameCornerDistance = 3f;   // a re-planned route moves corners a little
        private const float LookAheadDistance = 4f;    // the off-screen arrow points at the route this far ahead
        private const float OffscreenDelay = 0.6f;     // seconds off screen before the edge arrow shows

        private const string VibrationKey = "nav_vibration";
        private const float SeeItDistance = 25f;       // "I can see it" shows within this route distance (m)
        private const float SeeItHeight = 120f;
        private const float SeeItGap = 24f;            // between the button and the hint bar

        private static readonly Color PanelColor = new Color32(0x1C, 0x1C, 0x1E, 0xD9);
        private static readonly Color AccentColor = new Color32(0x0A, 0x84, 0xFF, 0xFF);
        private static readonly Color ButtonColor = new Color32(0xFF, 0xFF, 0xFF, 0x26);
        private static readonly Color EdgeArrowColor = new Color32(0xFF, 0xD6, 0x0A, 0xFF);
        private static readonly Color SeeItColor = new Color32(0x2E, 0x7D, 0x32, 0xFF); // green, like the app's "arrived"

        /// <summary>Vibration on turns and arrival (saved on the phone; on by default).</summary>
        public static bool VibrationEnabled
        {
            get => PlayerPrefs.GetInt(VibrationKey, 1) == 1;
            set { PlayerPrefs.SetInt(VibrationKey, value ? 1 : 0); PlayerPrefs.Save(); }
        }

        /// <summary>One short vibration, if enabled (Android phone only).</summary>
        public static void Vibrate()
        {
            if (!VibrationEnabled) return;
#if UNITY_ANDROID && !UNITY_EDITOR
            Handheld.Vibrate();
#endif
        }

        private GameObject activeNavPanel;
        private Canvas canvas;
        private RectTransform bar;
        private CanvasGroup barGroup;
        private RectTransform seeIt;
        private TextMeshProUGUI hintText;
        private RectTransform turnIcon;
        private TextMeshProUGUI vibrationLabel;
        private RectTransform edgeArrow;
        private Image edgeArrowImage;
        private Rect lastSafeArea;
        private float offscreenSince = -1f;
        private Vector3 lastVibratedCorner;
        private bool hasVibratedCorner;
        private readonly List<Object> createdAssets = new List<Object>();

        /// <summary>Creates the overlay on the canvas; it shows itself only while activeNavPanel is on screen.</summary>
        public static NavGuidanceOverlay Create(Canvas targetCanvas, GameObject activeNavPanel, TMP_FontAsset font)
        {
            if (targetCanvas == null || activeNavPanel == null) return null;
            Canvas rootCanvas = targetCanvas.rootCanvas;
            GameObject go = new GameObject("Nav Guidance Overlay", typeof(RectTransform));
            go.transform.SetParent(rootCanvas.transform, false);
            RectTransform rt = (RectTransform)go.transform;
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = rt.offsetMax = Vector2.zero;
            NavGuidanceOverlay overlay = go.AddComponent<NavGuidanceOverlay>();
            overlay.activeNavPanel = activeNavPanel;
            overlay.Build(rootCanvas, font);
            return overlay;
        }

        private void OnDestroy()
        {
            foreach (Object asset in createdAssets)
                if (asset != null) Destroy(asset);
        }

        private void LateUpdate()
        {
            NavigationSessionManager session = NavigationSessionManager.Instance;
            bool visible = activeNavPanel != null && activeNavPanel.activeInHierarchy && session != null && session.IsNavigating;

            if (barGroup.interactable != visible)
            {
                barGroup.alpha = visible ? 1f : 0f;
                barGroup.interactable = visible;
                barGroup.blocksRaycasts = visible;
                if (visible) transform.SetAsLastSibling();
            }
            bool showSeeIt = visible && session.RemainingDistance > 0f && session.RemainingDistance <= SeeItDistance;
            if (seeIt != null && seeIt.gameObject.activeSelf != showSeeIt) seeIt.gameObject.SetActive(showSeeIt);
            if (!visible)
            {
                if (edgeArrow.gameObject.activeSelf) edgeArrow.gameObject.SetActive(false);
                offscreenSince = -1f;
                hasVibratedCorner = false;
                return;
            }

            if (Screen.safeArea != lastSafeArea) PlaceInSafeArea();
            UpdateTurnHint(session);
            UpdateEdgeArrow(session);
        }

        // ---------- Turn hint ----------

        private void UpdateTurnHint(NavigationSessionManager session)
        {
            string text;
            float iconAngle; // 0 = up (straight), +90 = left, -90 = right (UI rotation)
            if (session.TryGetNextTurn(MinTurnDegrees, out float distance, out float bend, out Vector3 corner))
            {
                bool right = bend > 0f;
                bool sharp = Mathf.Abs(bend) >= SharpTurnDegrees;
                string side = right ? "right" : "left";
                string action = Mathf.Abs(bend) >= 150f ? "turn around" : sharp ? $"turn {side}" : $"keep {side}";
                text = distance <= TurnNowDistance
                    ? Capitalize(action) + " now"
                    : $"In {FormatMeters(distance)}, {action}";
                iconAngle = Mathf.Abs(bend) >= 150f ? 180f : right ? (sharp ? -90f : -45f) : (sharp ? 90f : 45f);

                // Vibrate once as the turn comes close (the route is re-planned every frame, so compare corners)
                if (distance <= VibrateDistance)
                {
                    bool sameCorner = hasVibratedCorner && Vector3.Distance(corner, lastVibratedCorner) < SameCornerDistance;
                    if (!sameCorner)
                    {
                        Vibrate();
                        lastVibratedCorner = corner;
                        hasVibratedCorner = true;
                    }
                }
            }
            else
            {
                float remaining = session.RemainingDistance;
                text = remaining <= 15f
                    ? $"Entrance ahead, {FormatMeters(remaining)}"
                    : $"Go straight for {FormatMeters(remaining)}";
                iconAngle = 0f;
            }

            if (hintText.text != text) hintText.text = text;
            turnIcon.localEulerAngles = new Vector3(0f, 0f, iconAngle);
        }

        private static string Capitalize(string s) => string.IsNullOrEmpty(s) ? s : char.ToUpper(s[0]) + s.Substring(1);

        /// <summary>Whole metres up to 20 m, then rounded to 5 m (route lengths aren't more exact than that).</summary>
        private static string FormatMeters(float meters)
        {
            meters = Mathf.Max(0f, meters);
            int m = meters < 20f ? Mathf.Max(1, Mathf.RoundToInt(meters)) : Mathf.RoundToInt(meters / 5f) * 5;
            return m + " m";
        }

        private void OnVibrationClicked()
        {
            VibrationEnabled = !VibrationEnabled;
            UpdateVibrationLabel();
            Vibrate(); // a short buzz confirms "on"
        }

        private void UpdateVibrationLabel()
        {
            vibrationLabel.text = VibrationEnabled ? "Vibration\nOn" : "Vibration\nOff";
        }

        // ---------- Off-screen arrow ----------

        private void UpdateEdgeArrow(NavigationSessionManager session)
        {
            Camera cam = Camera.main;
            Transform mapRoot = GetMapRoot();
            IReadOnlyList<Vector3> route = session.CurrentRoute;
            if (cam == null || route == null || route.Count < 2)
            {
                edgeArrow.gameObject.SetActive(false);
                return;
            }

            Vector3 local = PointAlongRoute(route, LookAheadDistance);
            local.y = ArrowHeightProvider.RouteHeight;
            Vector3 world = mapRoot != null ? mapRoot.TransformPoint(local) : local;
            Vector3 sp = cam.WorldToScreenPoint(world);

            bool behind = sp.z < 0f;
            Rect safe = Screen.safeArea;
            bool onScreen = !behind && sp.x >= safe.xMin && sp.x <= safe.xMax && sp.y >= safe.yMin && sp.y <= safe.yMax;
            if (onScreen)
            {
                offscreenSince = -1f;
                if (edgeArrow.gameObject.activeSelf) edgeArrow.gameObject.SetActive(false);
                return;
            }
            if (offscreenSince < 0f) offscreenSince = Time.time;
            if (Time.time - offscreenSince < OffscreenDelay) return;

            // Direction from the screen centre toward the route point (behind the camera: mirrored)
            Vector2 centre = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
            Vector2 dir = new Vector2(sp.x, sp.y) - centre;
            if (behind) dir = -dir;
            if (dir.sqrMagnitude < 1f) dir = Vector2.down;
            dir.Normalize();

            // Where that direction meets the screen edge (inside the safe area, minus a margin)
            float scale = canvas != null && canvas.scaleFactor > 0f ? canvas.scaleFactor : 1f;
            float margin = (EdgeMargin + ArrowSize * 0.5f) * scale;
            float halfW = safe.width * 0.5f - margin, halfH = safe.height * 0.5f - margin;
            Vector2 safeCentre = safe.center;
            float tx = Mathf.Abs(dir.x) > 0.0001f ? halfW / Mathf.Abs(dir.x) : float.PositiveInfinity;
            float ty = Mathf.Abs(dir.y) > 0.0001f ? halfH / Mathf.Abs(dir.y) : float.PositiveInfinity;
            Vector2 edgePoint = safeCentre + dir * Mathf.Min(tx, ty);

            RectTransform parent = (RectTransform)transform;
            if (RectTransformUtility.ScreenPointToLocalPointInRectangle(parent, edgePoint,
                    canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null,
                    out Vector2 localPoint))
            {
                edgeArrow.anchoredPosition = localPoint;
            }
            edgeArrow.localEulerAngles = new Vector3(0f, 0f, Mathf.Atan2(dir.y, dir.x) * Mathf.Rad2Deg - 90f);
            if (!edgeArrow.gameObject.activeSelf) edgeArrow.gameObject.SetActive(true);
            // Gentle pulse so it is noticed
            float a = 0.75f + 0.25f * Mathf.Sin(Time.time * 6f);
            edgeArrowImage.color = new Color(EdgeArrowColor.r, EdgeArrowColor.g, EdgeArrowColor.b, a);
        }

        /// <summary>The point the given distance along the route from its start (MapRoot-local).</summary>
        private static Vector3 PointAlongRoute(IReadOnlyList<Vector3> route, float distance)
        {
            float left = distance;
            for (int i = 0; i < route.Count - 1; i++)
            {
                Vector3 a = route[i], b = route[i + 1];
                float len = Vector2.Distance(new Vector2(a.x, a.z), new Vector2(b.x, b.z));
                if (len >= left && len > 0.001f) return Vector3.Lerp(a, b, left / len);
                left -= len;
            }
            return route[route.Count - 1];
        }

        private Transform mapRootCache;

        private Transform GetMapRoot()
        {
            if (mapRootCache == null)
            {
                GameObject go = GameObject.Find("MapRoot");
                if (go != null) mapRootCache = go.transform;
            }
            return mapRootCache;
        }

        // ---------- Building ----------

        private void Build(Canvas rootCanvas, TMP_FontAsset font)
        {
            canvas = rootCanvas;

            // Turn hint bar (bottom centre)
            GameObject barGo = new GameObject("Turn Hint Bar", typeof(RectTransform));
            barGo.transform.SetParent(transform, false);
            bar = (RectTransform)barGo.transform;
            bar.anchorMin = bar.anchorMax = new Vector2(0.5f, 0f);
            bar.pivot = new Vector2(0.5f, 0f);
            bar.sizeDelta = new Vector2(BarMaxWidth, BarHeight);
            barGroup = barGo.AddComponent<CanvasGroup>();
            barGroup.alpha = 0f;
            barGroup.interactable = false;
            barGroup.blocksRaycasts = false;
            Image bg = barGo.AddComponent<Image>();
            bg.sprite = RoundedSprite(PanelColor, 40);
            bg.type = Image.Type.Sliced;
            bg.raycastTarget = true;

            // Direction icon (circle with an arrow) on the left
            GameObject circle = new GameObject("Turn Icon Bg", typeof(RectTransform), typeof(Image));
            circle.transform.SetParent(bar, false);
            RectTransform crt = (RectTransform)circle.transform;
            crt.anchorMin = crt.anchorMax = new Vector2(0f, 0.5f);
            crt.pivot = new Vector2(0f, 0.5f);
            crt.anchoredPosition = new Vector2(20f, 0f);
            crt.sizeDelta = new Vector2(96f, 96f);
            Image cImg = circle.GetComponent<Image>();
            cImg.sprite = RoundedSprite(AccentColor, 48);
            cImg.type = Image.Type.Sliced;
            cImg.raycastTarget = false;

            GameObject icon = new GameObject("Turn Icon", typeof(RectTransform), typeof(Image));
            icon.transform.SetParent(circle.transform, false);
            turnIcon = (RectTransform)icon.transform;
            turnIcon.anchorMin = turnIcon.anchorMax = new Vector2(0.5f, 0.5f);
            turnIcon.sizeDelta = new Vector2(56f, 56f);
            Image iImg = icon.GetComponent<Image>();
            iImg.sprite = ArrowSprite(Color.white, 64);
            iImg.raycastTarget = false;

            // Hint text in the middle
            GameObject textGo = new GameObject("Hint Text", typeof(RectTransform));
            textGo.transform.SetParent(bar, false);
            hintText = textGo.AddComponent<TextMeshProUGUI>();
            if (font != null) hintText.font = font;
            hintText.fontSize = 40f;
            AppFonts.SetWeight(hintText, true); // real Inter SemiBold, not fake bold
            hintText.color = Color.white;
            hintText.alignment = TextAlignmentOptions.MidlineLeft;
            hintText.textWrappingMode = TextWrappingModes.Normal;
            hintText.enableAutoSizing = true;
            hintText.fontSizeMin = 26f;
            hintText.fontSizeMax = 40f;
            hintText.raycastTarget = false;
            RectTransform trt = hintText.rectTransform;
            trt.anchorMin = new Vector2(0f, 0f);
            trt.anchorMax = new Vector2(1f, 1f);
            trt.offsetMin = new Vector2(136f, 10f);
            trt.offsetMax = new Vector2(-170f, -10f);

            // Vibration On/Off button on the right
            GameObject btn = new GameObject("Vibration Button", typeof(RectTransform), typeof(Image), typeof(Button));
            btn.transform.SetParent(bar, false);
            RectTransform brt = (RectTransform)btn.transform;
            brt.anchorMin = brt.anchorMax = new Vector2(1f, 0.5f);
            brt.pivot = new Vector2(1f, 0.5f);
            brt.anchoredPosition = new Vector2(-18f, 0f);
            brt.sizeDelta = new Vector2(140f, 96f);
            Image bImg = btn.GetComponent<Image>();
            bImg.sprite = RoundedSprite(ButtonColor, 24);
            bImg.type = Image.Type.Sliced;
            Button button = btn.GetComponent<Button>();
            button.targetGraphic = bImg;
            button.navigation = new UnityEngine.UI.Navigation { mode = UnityEngine.UI.Navigation.Mode.None };
            button.onClick.AddListener(OnVibrationClicked);
            GameObject lbl = new GameObject("Label", typeof(RectTransform));
            lbl.transform.SetParent(btn.transform, false);
            vibrationLabel = lbl.AddComponent<TextMeshProUGUI>();
            if (font != null) vibrationLabel.font = font;
            vibrationLabel.fontSize = 22f;
            vibrationLabel.color = Color.white;
            vibrationLabel.alignment = TextAlignmentOptions.Center;
            vibrationLabel.raycastTarget = false;
            RectTransform lrt = vibrationLabel.rectTransform;
            lrt.anchorMin = Vector2.zero;
            lrt.anchorMax = Vector2.one;
            lrt.offsetMin = lrt.offsetMax = Vector2.zero;
            UpdateVibrationLabel();

            // Edge arrow (hidden until the route is off screen)
            GameObject arrowGo = new GameObject("Off-screen Route Arrow", typeof(RectTransform), typeof(Image));
            arrowGo.transform.SetParent(transform, false);
            edgeArrow = (RectTransform)arrowGo.transform;
            edgeArrow.anchorMin = edgeArrow.anchorMax = new Vector2(0.5f, 0.5f);
            edgeArrow.sizeDelta = new Vector2(ArrowSize, ArrowSize);
            edgeArrowImage = arrowGo.GetComponent<Image>();
            edgeArrowImage.sprite = ArrowSprite(Color.white, 96);
            edgeArrowImage.color = EdgeArrowColor;
            edgeArrowImage.raycastTarget = false;
            arrowGo.SetActive(false);

            // "I can see it" (above the hint bar, hidden until the destination is close)
            GameObject see = new GameObject("I Can See It Button", typeof(RectTransform), typeof(Image), typeof(Button));
            see.transform.SetParent(transform, false);
            seeIt = (RectTransform)see.transform;
            seeIt.anchorMin = seeIt.anchorMax = new Vector2(0.5f, 0f);
            seeIt.pivot = new Vector2(0.5f, 0f);
            Image sImg = see.GetComponent<Image>();
            sImg.sprite = RoundedSprite(SeeItColor, 36);
            sImg.type = Image.Type.Sliced;
            Button seeButton = see.GetComponent<Button>();
            seeButton.targetGraphic = sImg;
            seeButton.navigation = new UnityEngine.UI.Navigation { mode = UnityEngine.UI.Navigation.Mode.None };
            seeButton.onClick.AddListener(OnSeeItClicked);
            GameObject seeLbl = new GameObject("Label", typeof(RectTransform));
            seeLbl.transform.SetParent(see.transform, false);
            TextMeshProUGUI seeText = seeLbl.AddComponent<TextMeshProUGUI>();
            if (font != null) seeText.font = font;
            seeText.text = "I can see it";
            seeText.fontSize = 44f;
            AppFonts.SetWeight(seeText, true);
            seeText.color = Color.white;
            seeText.alignment = TextAlignmentOptions.Center;
            seeText.raycastTarget = false;
            RectTransform slrt = seeText.rectTransform;
            slrt.anchorMin = Vector2.zero;
            slrt.anchorMax = Vector2.one;
            slrt.offsetMin = slrt.offsetMax = Vector2.zero;
            see.SetActive(false);

            // The overlay itself never blocks touches; only the bar does (while shown)
            PlaceInSafeArea();
        }

        /// <summary>The user sees the destination: finish now with the normal arrival card.</summary>
        private void OnSeeItClicked()
        {
            NavigationSessionManager session = NavigationSessionManager.Instance;
            if (session != null && session.IsNavigating) session.FinishNow();
        }

        private void PlaceInSafeArea()
        {
            lastSafeArea = Screen.safeArea;
            float scale = canvas != null && canvas.scaleFactor > 0f ? canvas.scaleFactor : 1f;
            float bottomInset = Screen.safeArea.y / scale;
            float canvasWidth = ((RectTransform)transform).rect.width;
            float width = canvasWidth > 0f ? Mathf.Min(BarMaxWidth, canvasWidth - 2f * EdgeMargin) : BarMaxWidth;
            bar.sizeDelta = new Vector2(width, BarHeight);
            bar.anchoredPosition = new Vector2(0f, bottomInset + 40f);
            if (seeIt != null)
            {
                seeIt.sizeDelta = new Vector2(width, SeeItHeight);
                seeIt.anchoredPosition = new Vector2(0f, bottomInset + 40f + BarHeight + SeeItGap);
            }
        }

        // ---------- Sprites ----------

        private Sprite RoundedSprite(Color color, int radius)
        {
            int size = radius * 2 + 2;
            Texture2D tex = NewTexture(size);
            Color[] pixels = new Color[size * size];
            for (int py = 0; py < size; py++)
            {
                for (int px = 0; px < size; px++)
                {
                    float cx = px < radius ? radius - 0.5f : (px >= size - radius ? size - radius - 0.5f : px + 0.5f);
                    float cy = py < radius ? radius - 0.5f : (py >= size - radius ? size - radius - 0.5f : py + 0.5f);
                    float d = Vector2.Distance(new Vector2(px + 0.5f, py + 0.5f), new Vector2(cx, cy));
                    float alpha = Mathf.Clamp01(radius - d + 0.5f);
                    pixels[py * size + px] = new Color(color.r, color.g, color.b, color.a * alpha);
                }
            }
            tex.SetPixels(pixels);
            tex.Apply();
            Sprite sprite = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f,
                0, SpriteMeshType.FullRect, new Vector4(radius, radius, radius, radius));
            sprite.hideFlags = HideFlags.HideAndDontSave;
            createdAssets.Add(sprite);
            return sprite;
        }

        /// <summary>An upward arrow (head + stem) drawn into a square texture.</summary>
        private Sprite ArrowSprite(Color color, int size)
        {
            Texture2D tex = NewTexture(size);
            Color[] pixels = new Color[size * size];
            float s = size;
            Vector2 tip = new Vector2(s * 0.5f, s * 0.95f);
            Vector2 left = new Vector2(s * 0.08f, s * 0.5f);
            Vector2 right = new Vector2(s * 0.92f, s * 0.5f);
            float stemHalf = s * 0.16f;
            for (int py = 0; py < size; py++)
            {
                for (int px = 0; px < size; px++)
                {
                    // 2x2 supersampling for smooth edges
                    float cover = 0f;
                    for (int sy = 0; sy < 2; sy++)
                        for (int sx = 0; sx < 2; sx++)
                        {
                            Vector2 p = new Vector2(px + 0.25f + sx * 0.5f, py + 0.25f + sy * 0.5f);
                            bool head = InTriangle(p, tip, left, right);
                            bool stem = p.y >= s * 0.06f && p.y <= s * 0.52f && Mathf.Abs(p.x - s * 0.5f) <= stemHalf;
                            if (head || stem) cover += 0.25f;
                        }
                    pixels[py * size + px] = new Color(color.r, color.g, color.b, color.a * cover);
                }
            }
            tex.SetPixels(pixels);
            tex.Apply();
            Sprite sprite = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f);
            sprite.hideFlags = HideFlags.HideAndDontSave;
            createdAssets.Add(sprite);
            return sprite;
        }

        private static bool InTriangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
        {
            float d1 = (p.x - b.x) * (a.y - b.y) - (a.x - b.x) * (p.y - b.y);
            float d2 = (p.x - c.x) * (b.y - c.y) - (b.x - c.x) * (p.y - c.y);
            float d3 = (p.x - a.x) * (c.y - a.y) - (c.x - a.x) * (p.y - a.y);
            bool neg = d1 < 0 || d2 < 0 || d3 < 0;
            bool pos = d1 > 0 || d2 > 0 || d3 > 0;
            return !(neg && pos);
        }

        private Texture2D NewTexture(int size)
        {
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.HideAndDontSave,
            };
            createdAssets.Add(tex);
            return tex;
        }
    }
}
