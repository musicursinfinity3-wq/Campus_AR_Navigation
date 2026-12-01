using System.Collections.Generic;
using CampusNavigation.Visualizer;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace CampusNavigation.UI
{
    /// <summary>
    /// Arrow height slider for visitors, shown on the right edge of the screen while navigating (only while the
    /// Active Nav Panel is on screen). Drag up to raise the arrows, down to lower them (−0.5 to +0.5 m in 5 cm
    /// steps); Reset puts it back to 0. Writes ArrowHeightProvider.UserOffset (saved on the phone), the same value
    /// as Admin > Arrow Height. Built entirely in code (no scene setup).
    /// </summary>
    public class ArrowHeightControl : MonoBehaviour
    {
        // Canvas reference units (1080 x 1920)
        private const float Width = 76f;
        private const float Height = 380f;
        private const float EdgeMargin = 16f;
        private const int Radius = 38;
        private const float Step = 0.05f;

        private static readonly Color PanelColor = new Color32(0x1C, 0x1C, 0x1E, 0x80);
        private static readonly Color TrackColor = new Color32(0xFF, 0xFF, 0xFF, 0x55);
        private static readonly Color HandleColor = Color.white;
        private static readonly Color TextColor = Color.white;
        private static readonly Color ButtonColor = new Color32(0xFF, 0xFF, 0xFF, 0x26);

        private GameObject activeNavPanel;
        private Canvas canvas;
        private RectTransform root;
        private CanvasGroup group;
        private Slider slider;
        private TextMeshProUGUI valueText;
        private Rect lastSafeArea;
        private readonly List<Object> createdAssets = new List<Object>();

        /// <summary>Creates the control on the canvas; it shows itself only while activeNavPanel is on screen.</summary>
        public static ArrowHeightControl Create(Canvas targetCanvas, GameObject activeNavPanel, TMP_FontAsset font)
        {
            if (targetCanvas == null || activeNavPanel == null) return null;
            Canvas rootCanvas = targetCanvas.rootCanvas;
            GameObject go = new GameObject("Arrow Height Control", typeof(RectTransform));
            go.transform.SetParent(rootCanvas.transform, false);
            ArrowHeightControl control = go.AddComponent<ArrowHeightControl>();
            control.activeNavPanel = activeNavPanel;
            control.Build(rootCanvas, font);
            _ = ArrowHeightProvider.Instance; // make sure the height provider is running
            return control;
        }

        private void LateUpdate()
        {
            bool visible = activeNavPanel != null && activeNavPanel.activeInHierarchy;
            if (group.interactable != visible)
            {
                group.alpha = visible ? 1f : 0f;
                group.interactable = visible;
                group.blocksRaycasts = visible;
                if (visible) root.SetAsLastSibling();
            }
            if (!visible) return;

            // Follow changes made elsewhere (Admin > Arrow Height)
            float offset = ArrowHeightProvider.UserOffset;
            if (Mathf.Abs(slider.value - offset) > 0.001f) slider.SetValueWithoutNotify(offset);
            UpdateValueText(offset);

            if (Screen.safeArea != lastSafeArea) PlaceInSafeArea();
        }

        private void OnDestroy()
        {
            foreach (Object asset in createdAssets)
                if (asset != null) Destroy(asset);
        }

        private void OnSliderChanged(float value)
        {
            float snapped = Mathf.Round(value / Step) * Step;
            ArrowHeightProvider.UserOffset = snapped;
            slider.SetValueWithoutNotify(snapped);
            UpdateValueText(snapped);
        }

        private void OnReset()
        {
            ArrowHeightProvider.UserOffset = 0f;
            slider.SetValueWithoutNotify(0f);
            UpdateValueText(0f);
        }

        private void UpdateValueText(float offset)
        {
            int cm = Mathf.RoundToInt(offset * 100f);
            string text = cm == 0 ? "0" : (cm > 0 ? "+" : "-") + Mathf.Abs(cm);
            if (valueText.text != text) valueText.text = text;
        }

        // ---------- Building ----------

        private void Build(Canvas rootCanvas, TMP_FontAsset font)
        {
            canvas = rootCanvas;
            root = (RectTransform)transform;
            root.anchorMin = root.anchorMax = new Vector2(1f, 0.5f);
            root.pivot = new Vector2(1f, 0.5f);
            root.sizeDelta = new Vector2(Width, Height);

            group = gameObject.AddComponent<CanvasGroup>();
            group.alpha = 0f;
            group.interactable = false;
            group.blocksRaycasts = false;

            Image bg = gameObject.AddComponent<Image>();
            bg.sprite = MakeRoundedSprite(PanelColor, Radius);
            bg.type = Image.Type.Sliced;
            bg.raycastTarget = true; // taps on the pill don't reach the camera view behind it

            // Value at the top (cm)
            valueText = Text(transform, "Value", "0", 22f, FontStyles.Bold, font, new Vector2(0f, -14f), 28f);

            // Vertical slider in the middle
            GameObject sliderGo = new GameObject("Slider", typeof(RectTransform));
            sliderGo.transform.SetParent(transform, false);
            RectTransform srt = (RectTransform)sliderGo.transform;
            srt.anchorMin = new Vector2(0.5f, 0f);
            srt.anchorMax = new Vector2(0.5f, 1f);
            srt.pivot = new Vector2(0.5f, 0.5f);
            srt.offsetMin = new Vector2(-34f, 70f);   // bottom: above the Reset button
            srt.offsetMax = new Vector2(34f, -46f);   // top: below the value text
            // Invisible touch area: the thin track and small handle alone would be hard to hit with a thumb
            Image touchArea = sliderGo.AddComponent<Image>();
            touchArea.color = new Color(0f, 0f, 0f, 0f);
            touchArea.raycastTarget = true;

            GameObject track = new GameObject("Track", typeof(RectTransform), typeof(Image));
            track.transform.SetParent(sliderGo.transform, false);
            RectTransform trt = (RectTransform)track.transform;
            trt.anchorMin = new Vector2(0.5f, 0f);
            trt.anchorMax = new Vector2(0.5f, 1f);
            trt.sizeDelta = new Vector2(6f, 0f);
            Image trackImg = track.GetComponent<Image>();
            trackImg.sprite = MakeRoundedSprite(TrackColor, 3);
            trackImg.type = Image.Type.Sliced;
            trackImg.raycastTarget = true;

            // Centre mark (0)
            GameObject mark = new GameObject("Zero", typeof(RectTransform), typeof(Image));
            mark.transform.SetParent(sliderGo.transform, false);
            RectTransform mrt = (RectTransform)mark.transform;
            mrt.anchorMin = mrt.anchorMax = new Vector2(0.5f, 0.5f);
            mrt.sizeDelta = new Vector2(24f, 3f);
            Image markImg = mark.GetComponent<Image>();
            markImg.color = TrackColor;
            markImg.raycastTarget = false;

            GameObject area = new GameObject("Handle Area", typeof(RectTransform));
            area.transform.SetParent(sliderGo.transform, false);
            RectTransform art = (RectTransform)area.transform;
            art.anchorMin = Vector2.zero;
            art.anchorMax = Vector2.one;
            art.offsetMin = new Vector2(0f, 22f);
            art.offsetMax = new Vector2(0f, -22f);

            GameObject handle = new GameObject("Handle", typeof(RectTransform), typeof(Image));
            handle.transform.SetParent(area.transform, false);
            RectTransform hrt = (RectTransform)handle.transform;
            hrt.sizeDelta = new Vector2(44f, 44f);
            Image handleImg = handle.GetComponent<Image>();
            handleImg.sprite = MakeRoundedSprite(HandleColor, 22);
            handleImg.type = Image.Type.Sliced;

            slider = sliderGo.AddComponent<Slider>();
            slider.direction = Slider.Direction.BottomToTop;
            slider.minValue = -ArrowHeightProvider.MaxUserOffset;
            slider.maxValue = ArrowHeightProvider.MaxUserOffset;
            slider.wholeNumbers = false;
            slider.handleRect = hrt;
            slider.targetGraphic = handleImg;
            slider.transition = Selectable.Transition.None;
            slider.navigation = new UnityEngine.UI.Navigation { mode = UnityEngine.UI.Navigation.Mode.None };
            slider.SetValueWithoutNotify(ArrowHeightProvider.UserOffset);
            slider.onValueChanged.AddListener(OnSliderChanged);

            // Reset button at the bottom
            GameObject reset = new GameObject("Reset", typeof(RectTransform), typeof(Image), typeof(Button));
            reset.transform.SetParent(transform, false);
            RectTransform rrt = (RectTransform)reset.transform;
            rrt.anchorMin = rrt.anchorMax = new Vector2(0.5f, 0f);
            rrt.pivot = new Vector2(0.5f, 0f);
            rrt.anchoredPosition = new Vector2(0f, 10f);
            rrt.sizeDelta = new Vector2(Width - 12f, 52f);
            Image resetImg = reset.GetComponent<Image>();
            resetImg.sprite = MakeRoundedSprite(ButtonColor, 18);
            resetImg.type = Image.Type.Sliced;
            Button resetButton = reset.GetComponent<Button>();
            resetButton.targetGraphic = resetImg;
            resetButton.navigation = new UnityEngine.UI.Navigation { mode = UnityEngine.UI.Navigation.Mode.None };
            resetButton.onClick.AddListener(OnReset);
            TextMeshProUGUI resetLabel = Text(reset.transform, "Label", "Reset", 18f, FontStyles.Normal, font, Vector2.zero, 52f);
            RectTransform lrt = resetLabel.rectTransform;
            lrt.anchorMin = Vector2.zero;
            lrt.anchorMax = Vector2.one;
            lrt.pivot = new Vector2(0.5f, 0.5f);
            lrt.offsetMin = lrt.offsetMax = Vector2.zero;

            UpdateValueText(ArrowHeightProvider.UserOffset);
            PlaceInSafeArea();
        }

        private TextMeshProUGUI Text(Transform parent, string name, string text, float size, FontStyles style,
            TMP_FontAsset font, Vector2 topOffset, float height)
        {
            GameObject go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            TextMeshProUGUI t = go.AddComponent<TextMeshProUGUI>();
            if (font != null) t.font = font;
            t.text = text;
            t.fontSize = size;
            AppFonts.Apply(t, style); // Bold -> real Inter SemiBold, not fake bold
            t.color = TextColor;
            t.alignment = TextAlignmentOptions.Center;
            t.raycastTarget = false;
            t.textWrappingMode = TextWrappingModes.NoWrap;
            RectTransform rt = t.rectTransform;
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(1f, 1f);
            rt.pivot = new Vector2(0.5f, 1f);
            rt.anchoredPosition = topOffset;
            rt.sizeDelta = new Vector2(0f, height);
            return t;
        }

        /// <summary>Right edge of the safe area (notches, rounded corners), vertically centred.</summary>
        private void PlaceInSafeArea()
        {
            lastSafeArea = Screen.safeArea;
            float scale = canvas != null && canvas.scaleFactor > 0f ? canvas.scaleFactor : 1f;
            float rightInset = (Screen.width - Screen.safeArea.xMax) / scale;
            root.anchoredPosition = new Vector2(-(EdgeMargin + rightInset), 0f);
        }

        private Sprite MakeRoundedSprite(Color color, int radius)
        {
            int size = radius * 2 + 2;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.HideAndDontSave,
            };
            var pixels = new Color[size * size];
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
            createdAssets.Add(tex);
            createdAssets.Add(sprite);
            return sprite;
        }
    }
}
