using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace CampusNavigation.UI
{
    /// <summary>
    /// A light card at the top of the screen (inside the safe area) with an icon, a bold title and a short,
    /// friendly message. Used for visitor feedback: scan guidance, scan success/failure, navigation warnings.
    /// One card at a time; each message has a key so a caller only hides its own message.
    /// Built entirely in code (no scene setup); icons are drawn into textures at runtime.
    /// </summary>
    public class StatusCard : MonoBehaviour
    {
        public enum Kind { Success, Warning, Error, Info, Progress }

        // Layout in canvas reference units (1080 x 1920 reference resolution)
        private const float Margin = 32f;
        // Development builds show the grey "QR" debug button in the top-left corner: sit below it
        private const float DevBuildTopOffset = 72f;
        private const float Padding = 28f;
        private const float IconSize = 100f;
        private const float TitleSize = 42f;
        private const float MessageSize = 36f;
        private const int CardRadius = 28;
        private const float FadeSeconds = 0.15f;

        private static readonly Color CardColor = Color.white;
        private static readonly Color BorderColor = new Color32(0xD8, 0xDC, 0xE2, 0xFF);
        private static readonly Color TitleColor = new Color32(0x1C, 0x1C, 0x1E, 0xFF);
        private static readonly Color MessageColor = new Color32(0x48, 0x48, 0x4A, 0xFF);
        private static readonly Color SuccessColor = new Color32(0x34, 0xC7, 0x59, 0xFF);
        private static readonly Color WarningColor = new Color32(0xFF, 0x9F, 0x0A, 0xFF);
        private static readonly Color ErrorColor = new Color32(0xFF, 0x45, 0x3A, 0xFF);
        private static readonly Color InfoColor = new Color32(0x0A, 0x84, 0xFF, 0xFF);

        private RectTransform root;
        private CanvasGroup group;
        private Image icon;
        private TextMeshProUGUI titleText;
        private TextMeshProUGUI messageText;
        private Canvas canvas;

        private string currentKey;
        private float hideAt = -1f;      // < 0: stays until hidden
        private float targetAlpha;
        private Rect lastSafeArea;
        private float minTop;            // canvas units from the screen top; 0 = no limit

        private readonly List<Object> createdAssets = new List<Object>();
        private readonly Dictionary<Kind, Sprite> iconSprites = new Dictionary<Kind, Sprite>();

        /// <summary>Key of the message on screen, or null.</summary>
        public string CurrentKey => targetAlpha > 0f ? currentKey : null;

        /// <summary>Creates the card on the given canvas (on top of everything else on it).</summary>
        public static StatusCard Create(Canvas targetCanvas, TMP_FontAsset font)
        {
            if (targetCanvas == null) return null;
            Canvas rootCanvas = targetCanvas.rootCanvas;
            var go = new GameObject("StatusCard", typeof(RectTransform));
            go.transform.SetParent(rootCanvas.transform, false);
            var card = go.AddComponent<StatusCard>();
            card.Build(rootCanvas, font);
            return card;
        }

        /// <summary>
        /// Shows a message. seconds &gt; 0 hides it after that time; 0 keeps it until Hide(key).
        /// Calling again with the same content just keeps it (and refreshes the timer).
        /// </summary>
        public void Show(string key, Kind kind, string title, string message, float seconds = 0f)
        {
            currentKey = key;
            icon.sprite = GetIcon(kind);
            if (titleText.text != title) titleText.text = title;
            string body = message ?? "";
            if (messageText.text != body) messageText.text = body;
            messageText.gameObject.SetActive(body.Length > 0);
            hideAt = seconds > 0f ? Time.unscaledTime + seconds : -1f;
            targetAlpha = 1f;
            root.SetAsLastSibling();
        }

        /// <summary>Hides the card if it is showing this key's message.</summary>
        public void Hide(string key)
        {
            if (currentKey == key)
                HideAll();
        }

        public void HideAll()
        {
            targetAlpha = 0f;
            hideAt = -1f;
        }

        private void Update()
        {
            if (hideAt > 0f && Time.unscaledTime >= hideAt)
                HideAll();

            if (group.alpha != targetAlpha)
                group.alpha = Mathf.MoveTowards(group.alpha, targetAlpha, Time.unscaledDeltaTime / FadeSeconds);

            if (Screen.safeArea != lastSafeArea)
                PlaceInSafeArea();
        }

        private void OnDestroy()
        {
            foreach (Object asset in createdAssets)
                if (asset != null) Destroy(asset);
        }

        // ---------- Building ----------

        private void Build(Canvas rootCanvas, TMP_FontAsset font)
        {
            canvas = rootCanvas;
            root = (RectTransform)transform;
            root.anchorMin = new Vector2(0f, 1f);
            root.anchorMax = new Vector2(1f, 1f);
            root.pivot = new Vector2(0.5f, 1f);

            group = gameObject.AddComponent<CanvasGroup>();
            group.alpha = 0f;
            group.blocksRaycasts = false; // never blocks taps on the screen below
            group.interactable = false;

            // Thin border, then the white card on top of it
            Image border = gameObject.AddComponent<Image>();
            border.sprite = MakeRoundedSprite(BorderColor, CardRadius);
            border.type = Image.Type.Sliced;
            border.raycastTarget = false;

            var layout = gameObject.AddComponent<HorizontalLayoutGroup>();
            layout.padding = new RectOffset(3, 3, 3, 3);
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = true;
            var fitter = gameObject.AddComponent<ContentSizeFitter>();
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            var inner = new GameObject("Card", typeof(RectTransform));
            inner.transform.SetParent(root, false);
            Image bg = inner.AddComponent<Image>();
            bg.sprite = MakeRoundedSprite(CardColor, CardRadius - 2);
            bg.type = Image.Type.Sliced;
            bg.raycastTarget = false;

            var row = inner.AddComponent<HorizontalLayoutGroup>();
            int pad = Mathf.RoundToInt(Padding);
            row.padding = new RectOffset(pad, pad, pad, pad);
            row.spacing = 24f;
            row.childAlignment = TextAnchor.MiddleLeft;
            row.childControlWidth = true;
            row.childControlHeight = true;
            row.childForceExpandWidth = false;
            row.childForceExpandHeight = false;

            var iconGo = new GameObject("Icon", typeof(RectTransform));
            iconGo.transform.SetParent(inner.transform, false);
            icon = iconGo.AddComponent<Image>();
            icon.raycastTarget = false;
            icon.preserveAspect = true;
            var iconLayout = iconGo.AddComponent<LayoutElement>();
            iconLayout.minWidth = iconLayout.preferredWidth = IconSize;
            iconLayout.minHeight = iconLayout.preferredHeight = IconSize;

            var column = new GameObject("Text", typeof(RectTransform));
            column.transform.SetParent(inner.transform, false);
            var columnLayout = column.AddComponent<VerticalLayoutGroup>();
            columnLayout.spacing = 6f;
            columnLayout.childAlignment = TextAnchor.MiddleLeft;
            columnLayout.childControlWidth = true;
            columnLayout.childControlHeight = true;
            columnLayout.childForceExpandWidth = true;
            columnLayout.childForceExpandHeight = false;
            column.AddComponent<LayoutElement>().flexibleWidth = 1f;

            titleText = MakeText(column.transform, "Title", font, TitleSize, FontStyles.Bold, TitleColor);
            messageText = MakeText(column.transform, "Message", font, MessageSize, FontStyles.Normal, MessageColor);

            PlaceInSafeArea();
        }

        private static TextMeshProUGUI MakeText(Transform parent, string name, TMP_FontAsset font, float size, FontStyles style, Color color)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var text = go.AddComponent<TextMeshProUGUI>();
            if (font != null) text.font = font;
            text.fontSize = size;
            text.fontStyle = style;
            text.color = color;
            text.textWrappingMode = TextWrappingModes.Normal;
            text.alignment = TextAlignmentOptions.MidlineLeft;
            text.raycastTarget = false;
            text.richText = true;
            return text;
        }

        /// <summary>
        /// Keeps the card's top edge at least this far below the screen top (canvas units), e.g. under the
        /// navigation banner. 0 = normal position.
        /// </summary>
        public void SetMinTop(float canvasUnitsFromTop)
        {
            if (Mathf.Abs(canvasUnitsFromTop - minTop) < 0.5f) return;
            minTop = canvasUnitsFromTop;
            if (root != null) PlaceInSafeArea();
        }

        /// <summary>Keeps the card below the notch/status bar, with side margins.</summary>
        private void PlaceInSafeArea()
        {
            lastSafeArea = Screen.safeArea;
            float scale = canvas != null && canvas.scaleFactor > 0f ? canvas.scaleFactor : 1f;
            float topInset = (Screen.height - Screen.safeArea.yMax) / scale;
            float leftInset = Screen.safeArea.xMin / scale;
            float rightInset = (Screen.width - Screen.safeArea.xMax) / scale;

            root.offsetMin = new Vector2(Margin + leftInset, root.offsetMin.y);
            root.offsetMax = new Vector2(-(Margin + rightInset), root.offsetMax.y);
            float devOffset = Debug.isDebugBuild ? DevBuildTopOffset : 0f;
            float top = Mathf.Max(topInset + Margin + devOffset, minTop);
            root.anchoredPosition = new Vector2(root.anchoredPosition.x, -top);
        }

        // ---------- Procedural sprites ----------

        private Sprite GetIcon(Kind kind)
        {
            if (iconSprites.TryGetValue(kind, out Sprite cached) && cached != null)
                return cached;

            Color circle;
            switch (kind)
            {
                case Kind.Success: circle = SuccessColor; break;
                case Kind.Warning: circle = WarningColor; break;
                case Kind.Error: circle = ErrorColor; break;
                case Kind.Progress: circle = SuccessColor; break;
                default: circle = InfoColor; break;
            }

            const int size = 128;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.HideAndDontSave,
            };

            // Glyph strokes in pixel coordinates (y up), drawn white on the coloured circle
            var segments = new List<(Vector2 a, Vector2 b)>();
            var dots = new List<Vector2>();
            float stroke = 7f;
            switch (kind)
            {
                case Kind.Success:
                    segments.Add((new Vector2(36, 64), new Vector2(56, 44)));
                    segments.Add((new Vector2(56, 44), new Vector2(93, 82)));
                    break;
                case Kind.Error:
                    segments.Add((new Vector2(44, 44), new Vector2(84, 84)));
                    segments.Add((new Vector2(84, 44), new Vector2(44, 84)));
                    break;
                case Kind.Warning:
                    segments.Add((new Vector2(64, 92), new Vector2(64, 56)));
                    dots.Add(new Vector2(64, 36));
                    break;
                case Kind.Info:
                    segments.Add((new Vector2(64, 76), new Vector2(64, 36)));
                    dots.Add(new Vector2(64, 93));
                    break;
                case Kind.Progress:
                    // Scanner frame: four corner brackets
                    stroke = 5.5f;
                    float lo = 38f, hi = 90f, len = 16f;
                    segments.Add((new Vector2(lo, hi), new Vector2(lo + len, hi)));
                    segments.Add((new Vector2(lo, hi), new Vector2(lo, hi - len)));
                    segments.Add((new Vector2(hi, hi), new Vector2(hi - len, hi)));
                    segments.Add((new Vector2(hi, hi), new Vector2(hi, hi - len)));
                    segments.Add((new Vector2(lo, lo), new Vector2(lo + len, lo)));
                    segments.Add((new Vector2(lo, lo), new Vector2(lo, lo + len)));
                    segments.Add((new Vector2(hi, lo), new Vector2(hi - len, lo)));
                    segments.Add((new Vector2(hi, lo), new Vector2(hi, lo + len)));
                    break;
            }

            var pixels = new Color[size * size];
            Vector2 center = new Vector2(size * 0.5f, size * 0.5f);
            float radius = size * 0.5f - 1f;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    Vector2 p = new Vector2(x + 0.5f, y + 0.5f);
                    float circleAlpha = Mathf.Clamp01(radius - Vector2.Distance(p, center) + 0.5f);

                    float glyph = 0f;
                    foreach (var s in segments)
                        glyph = Mathf.Max(glyph, Mathf.Clamp01(stroke * 0.5f - DistanceToSegment(p, s.a, s.b) + 0.5f));
                    foreach (var d in dots)
                        glyph = Mathf.Max(glyph, Mathf.Clamp01(5f - Vector2.Distance(p, d) + 0.5f));

                    Color c = Color.Lerp(circle, Color.white, glyph);
                    c.a = circleAlpha;
                    pixels[y * size + x] = c;
                }
            }
            tex.SetPixels(pixels);
            tex.Apply();

            Sprite sprite = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f);
            sprite.hideFlags = HideFlags.HideAndDontSave;
            createdAssets.Add(tex);
            createdAssets.Add(sprite);
            iconSprites[kind] = sprite;
            return sprite;
        }

        private static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / Mathf.Max(ab.sqrMagnitude, 1e-4f));
            return Vector2.Distance(p, a + ab * t);
        }

        /// <summary>Rounded rectangle for 9-slice (Image.Type.Sliced).</summary>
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
