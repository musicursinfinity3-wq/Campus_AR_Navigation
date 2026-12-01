using System.Collections.Generic;
using CampusNavigation.Data;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace CampusNavigation.UI
{
    /// <summary>
    /// "Where are the QR signs?" on the scan screen: a button above Cancel opens a sheet listing every QR sign in
    /// the map with where it is posted (text from Location Database > Signs; signs without an entry show their map
    /// label only). Built entirely in code (no scene setup).
    /// </summary>
    public class SignListSheet : MonoBehaviour
    {
        // Canvas reference units (1080 x 1920)
        private const float ButtonWidth = 560f;
        private const float ButtonHeight = 88f;
        private const float SheetMargin = 40f;

        private static readonly Color DimColor = new Color32(0x00, 0x00, 0x00, 0x99);
        private static readonly Color SheetColor = new Color32(0xF2, 0xF2, 0xF7, 0xFF);
        private static readonly Color RowColor = Color.white;
        private static readonly Color TitleColor = new Color32(0x1C, 0x1C, 0x1E, 0xFF);
        private static readonly Color BodyColor = new Color32(0x3A, 0x3A, 0x3C, 0xFF);
        private static readonly Color MutedColor = new Color32(0x8E, 0x8E, 0x93, 0xFF);
        private static readonly Color AccentColor = new Color32(0x0A, 0x84, 0xFF, 0xFF);
        private static readonly Color NoteColor = new Color32(0xE3, 0xEF, 0xFF, 0xFF);     // light blue note box
        private static readonly Color NoteTextColor = new Color32(0x0A, 0x4F, 0xA8, 0xFF); // dark blue, readable on it
        private static readonly Color LinkButtonColor = new Color32(0xFF, 0xFF, 0xFF, 0xE6);

        private CampusLocationDatabase database;
        private TMP_FontAsset font;
        private Canvas canvas;
        private GameObject sheet;          // full-screen dim + card
        private Sprite rowSprite;
        private RectTransform listContent; // rows go here
        private readonly List<Object> createdAssets = new List<Object>();

        /// <summary>
        /// Adds the "Where are the QR signs?" button to the scan screen (above cancelButton, same parent) and
        /// prepares the sheet on the root canvas. The button hides with the scan screen.
        /// </summary>
        public static SignListSheet Create(Canvas targetCanvas, RectTransform cancelButton, CampusLocationDatabase database,
            TMP_FontAsset font)
        {
            if (targetCanvas == null || cancelButton == null || cancelButton.parent == null) return null;
            Canvas rootCanvas = targetCanvas.rootCanvas;
            GameObject host = new GameObject("QR Sign List", typeof(RectTransform));
            host.transform.SetParent(rootCanvas.transform, false);
            SignListSheet s = host.AddComponent<SignListSheet>();
            s.canvas = rootCanvas;
            s.database = database;
            s.font = font;
            s.BuildOpenButton(cancelButton);
            s.BuildSheet();
            return s;
        }

        private void OnDestroy()
        {
            foreach (Object asset in createdAssets)
                if (asset != null) Destroy(asset);
        }

        public void Open()
        {
            FillList();
            sheet.SetActive(true);
            sheet.transform.SetAsLastSibling();
            transform.SetAsLastSibling();
        }

        public void Close()
        {
            sheet.SetActive(false);
        }

        /// <summary>True while the "Where are the QR signs?" sheet is showing.</summary>
        public bool IsOpen => sheet != null && sheet.activeInHierarchy;

        private GameObject openButton;

        private void LateUpdate()
        {
            // The scan screen closed (e.g. a sign was scanned while the list was open): close the list too
            if (sheet.activeSelf && openButton != null && !openButton.activeInHierarchy) Close();
        }

        // ---------- Content ----------

        private void FillList()
        {
            for (int i = listContent.childCount - 1; i >= 0; i--)
                Destroy(listContent.GetChild(i).gameObject);

            List<CampusNode> signs = new List<CampusNode>();
            List<CampusNode> nodes = MapDataManager.Instance?.CurrentMap?.nodes;
            if (nodes != null)
                foreach (CampusNode n in nodes)
                    if (n.nodeType == NodeType.QRAnchor) signs.Add(n);

            if (signs.Count == 0)
            {
                AddRow("No QR signs in the campus map yet.", "", MutedColor);
                return;
            }

            // Signs with a description first (in the database's order), then the rest by name
            List<KeyValuePair<CampusNode, SignInfo>> rows = new List<KeyValuePair<CampusNode, SignInfo>>();
            foreach (CampusNode n in signs) rows.Add(new KeyValuePair<CampusNode, SignInfo>(n, database != null ? database.GetSignInfo(n) : null));
            rows.Sort((a, b) =>
            {
                int ia = Order(a.Value), ib = Order(b.Value);
                if (ia != ib) return ia.CompareTo(ib);
                return string.Compare(SignName(a.Key, a.Value), SignName(b.Key, b.Value), System.StringComparison.OrdinalIgnoreCase);
            });

            foreach (KeyValuePair<CampusNode, SignInfo> r in rows)
            {
                string description = r.Value != null && !string.IsNullOrWhiteSpace(r.Value.description)
                    ? r.Value.description.Trim()
                    : "";
                AddRow(SignName(r.Key, r.Value), description, TitleColor);
            }
        }

        private int Order(SignInfo info)
        {
            if (info == null || database == null || database.signs == null) return int.MaxValue;
            int i = database.signs.IndexOf(info);
            return i < 0 ? int.MaxValue : i;
        }

        /// <summary>Name for a sign: the database's display name, else the map label without a "QR Sign -" prefix.</summary>
        public static string SignName(CampusNode node, SignInfo info)
        {
            if (info != null && !string.IsNullOrWhiteSpace(info.displayName)) return info.displayName.Trim();
            string label = string.IsNullOrWhiteSpace(node?.label) ? node?.id ?? "QR sign" : node.label.Trim();
            int dash = label.IndexOf('-');
            if (label.StartsWith("QR", System.StringComparison.OrdinalIgnoreCase) && dash >= 0 && dash < label.Length - 1)
                label = label.Substring(dash + 1).Trim();
            return label;
        }

        private void AddRow(string title, string body, Color titleColor)
        {
            GameObject row = new GameObject("Sign Row", typeof(RectTransform), typeof(Image), typeof(VerticalLayoutGroup),
                typeof(ContentSizeFitter));
            row.transform.SetParent(listContent, false);
            Image bg = row.GetComponent<Image>();
            if (rowSprite == null) rowSprite = RoundedSprite(RowColor, 24);
            bg.sprite = rowSprite;
            bg.type = Image.Type.Sliced;
            bg.raycastTarget = false;
            VerticalLayoutGroup v = row.GetComponent<VerticalLayoutGroup>();
            v.padding = new RectOffset(32, 32, 24, 24);
            v.spacing = 6f;
            v.childControlWidth = true;
            v.childControlHeight = true;
            v.childForceExpandWidth = true;
            v.childForceExpandHeight = false;
            row.GetComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            Label(row.transform, title, 36f, FontStyles.Bold, titleColor);
            if (!string.IsNullOrEmpty(body)) Label(row.transform, body, 30f, FontStyles.Normal, BodyColor);
        }

        // ---------- Building ----------

        private void BuildOpenButton(RectTransform cancel)
        {
            GameObject btn = new GameObject("Where Are QR Signs Button", typeof(RectTransform), typeof(Image), typeof(Button));
            openButton = btn;
            btn.transform.SetParent(cancel.parent, false);
            RectTransform rt = (RectTransform)btn.transform;
            rt.anchorMin = cancel.anchorMin;
            rt.anchorMax = cancel.anchorMax;
            rt.pivot = new Vector2(0.5f, 0f);
            float cancelTop = cancel.anchoredPosition.y + cancel.rect.height * (1f - cancel.pivot.y);
            rt.anchoredPosition = new Vector2(cancel.anchoredPosition.x, cancelTop + 24f);
            rt.sizeDelta = new Vector2(ButtonWidth, ButtonHeight);
            Image img = btn.GetComponent<Image>();
            img.sprite = RoundedSprite(LinkButtonColor, 44);
            img.type = Image.Type.Sliced;
            Button b = btn.GetComponent<Button>();
            b.targetGraphic = img;
            b.navigation = new UnityEngine.UI.Navigation { mode = UnityEngine.UI.Navigation.Mode.None };
            b.onClick.AddListener(Open);
            TextMeshProUGUI t = Label(btn.transform, "Where are the QR signs?", 32f, FontStyles.Bold, AccentColor);
            t.alignment = TextAlignmentOptions.Center;
            RectTransform trt = t.rectTransform;
            trt.anchorMin = Vector2.zero;
            trt.anchorMax = Vector2.one;
            trt.offsetMin = trt.offsetMax = Vector2.zero;
        }

        private void BuildSheet()
        {
            RectTransform host = (RectTransform)transform;
            host.anchorMin = Vector2.zero;
            host.anchorMax = Vector2.one;
            host.offsetMin = host.offsetMax = Vector2.zero;

            sheet = new GameObject("Sheet", typeof(RectTransform));
            sheet.transform.SetParent(transform, false);
            RectTransform srt = (RectTransform)sheet.transform;
            srt.anchorMin = Vector2.zero;
            srt.anchorMax = Vector2.one;
            srt.offsetMin = srt.offsetMax = Vector2.zero;

            // Dim background (tap outside the card closes). A sibling behind the card, not its parent, so taps on
            // the card don't bubble up to this button.
            GameObject dimGo = new GameObject("Dim", typeof(RectTransform), typeof(Image), typeof(Button));
            dimGo.transform.SetParent(sheet.transform, false);
            RectTransform drt = (RectTransform)dimGo.transform;
            drt.anchorMin = Vector2.zero;
            drt.anchorMax = Vector2.one;
            drt.offsetMin = drt.offsetMax = Vector2.zero;
            Image dim = dimGo.GetComponent<Image>();
            dim.color = DimColor;
            Button dimButton = dimGo.GetComponent<Button>();
            dimButton.transition = Selectable.Transition.None;
            dimButton.navigation = new UnityEngine.UI.Navigation { mode = UnityEngine.UI.Navigation.Mode.None };
            dimButton.onClick.AddListener(Close);

            // Card (inside the safe area, top 12% left free)
            GameObject card = new GameObject("Card", typeof(RectTransform), typeof(Image));
            card.transform.SetParent(sheet.transform, false);
            RectTransform crt = (RectTransform)card.transform;
            crt.anchorMin = new Vector2(0f, 0f);
            crt.anchorMax = new Vector2(1f, 0.88f);
            crt.offsetMin = new Vector2(SheetMargin, SheetMargin + SafeBottom());
            crt.offsetMax = new Vector2(-SheetMargin, 0f);
            Image cImg = card.GetComponent<Image>();
            cImg.sprite = RoundedSprite(SheetColor, 40);
            cImg.type = Image.Type.Sliced;
            cImg.raycastTarget = true; // taps on the card don't close the sheet

            TextMeshProUGUI title = Label(card.transform, "Where are the QR signs?", 48f, FontStyles.Bold, TitleColor);
            Place(title.rectTransform, 40f, 40f, -40f, 64f);
            title.alignment = TextAlignmentOptions.Center;

            // Where to look: a tinted note under the title so it stands out
            GameObject note = new GameObject("Where To Look", typeof(RectTransform), typeof(Image));
            note.transform.SetParent(card.transform, false);
            Place((RectTransform)note.transform, 32f, 116f, -32f, 88f);
            Image noteImg = note.GetComponent<Image>();
            noteImg.sprite = RoundedSprite(NoteColor, 20);
            noteImg.type = Image.Type.Sliced;
            noteImg.raycastTarget = false;
            TextMeshProUGUI sub = Label(note.transform,
                "Scan any of these to start. They are posted at eye level on building walls and beside entrance doors.",
                29f, FontStyles.Bold, NoteTextColor);
            RectTransform subRt = sub.rectTransform;
            subRt.anchorMin = Vector2.zero;
            subRt.anchorMax = Vector2.one;
            subRt.offsetMin = new Vector2(24f, 6f);
            subRt.offsetMax = new Vector2(-24f, -6f);
            sub.alignment = TextAlignmentOptions.Center;

            // Scrolling list
            GameObject scroll = new GameObject("List", typeof(RectTransform), typeof(Image), typeof(Mask), typeof(ScrollRect));
            scroll.transform.SetParent(card.transform, false);
            RectTransform lrt = (RectTransform)scroll.transform;
            lrt.anchorMin = new Vector2(0f, 0f);
            lrt.anchorMax = new Vector2(1f, 1f);
            lrt.offsetMin = new Vector2(32f, 160f);
            lrt.offsetMax = new Vector2(-32f, -212f);
            Image maskImg = scroll.GetComponent<Image>();
            maskImg.color = new Color(1f, 1f, 1f, 0.004f); // the mask needs a graphic; nearly invisible
            scroll.GetComponent<Mask>().showMaskGraphic = false;

            GameObject content = new GameObject("Content", typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(ContentSizeFitter));
            content.transform.SetParent(scroll.transform, false);
            listContent = (RectTransform)content.transform;
            listContent.anchorMin = new Vector2(0f, 1f);
            listContent.anchorMax = new Vector2(1f, 1f);
            listContent.pivot = new Vector2(0.5f, 1f);
            listContent.offsetMin = listContent.offsetMax = Vector2.zero;
            VerticalLayoutGroup v = content.GetComponent<VerticalLayoutGroup>();
            v.spacing = 16f;
            v.childControlWidth = true;
            v.childControlHeight = true;
            v.childForceExpandWidth = true;
            v.childForceExpandHeight = false;
            content.GetComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            ScrollRect sr = scroll.GetComponent<ScrollRect>();
            sr.content = listContent;
            sr.horizontal = false;
            sr.vertical = true;
            sr.movementType = ScrollRect.MovementType.Elastic;
            sr.scrollSensitivity = 30f;

            // Close button at the bottom of the card
            GameObject close = new GameObject("Close Button", typeof(RectTransform), typeof(Image), typeof(Button));
            close.transform.SetParent(card.transform, false);
            RectTransform brt = (RectTransform)close.transform;
            brt.anchorMin = new Vector2(0f, 0f);
            brt.anchorMax = new Vector2(1f, 0f);
            brt.pivot = new Vector2(0.5f, 0f);
            brt.offsetMin = new Vector2(40f, 32f);
            brt.offsetMax = new Vector2(-40f, 32f + 104f);
            Image bImg = close.GetComponent<Image>();
            bImg.sprite = RoundedSprite(AccentColor, 32);
            bImg.type = Image.Type.Sliced;
            Button b = close.GetComponent<Button>();
            b.targetGraphic = bImg;
            b.navigation = new UnityEngine.UI.Navigation { mode = UnityEngine.UI.Navigation.Mode.None };
            b.onClick.AddListener(Close);
            TextMeshProUGUI bt = Label(close.transform, "Close", 36f, FontStyles.Bold, Color.white);
            bt.alignment = TextAlignmentOptions.Center;
            RectTransform btr = bt.rectTransform;
            btr.anchorMin = Vector2.zero;
            btr.anchorMax = Vector2.one;
            btr.offsetMin = btr.offsetMax = Vector2.zero;

            sheet.SetActive(false);
        }

        private float SafeBottom()
        {
            float scale = canvas != null && canvas.scaleFactor > 0f ? canvas.scaleFactor : 1f;
            return Screen.safeArea.y / scale;
        }

        /// <summary>Top-anchored, full width with left/right insets: top = distance from the card top.</summary>
        private static void Place(RectTransform rt, float left, float top, float right, float height)
        {
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(1f, 1f);
            rt.pivot = new Vector2(0.5f, 1f);
            rt.offsetMin = new Vector2(left, -top - height);
            rt.offsetMax = new Vector2(right, -top);
        }

        private TextMeshProUGUI Label(Transform parent, string text, float size, FontStyles style, Color color)
        {
            GameObject go = new GameObject("Text", typeof(RectTransform));
            go.transform.SetParent(parent, false);
            TextMeshProUGUI t = go.AddComponent<TextMeshProUGUI>();
            if (font != null) t.font = font;
            t.text = text;
            t.fontSize = size;
            AppFonts.Apply(t, style); // Bold -> real Inter SemiBold, not fake bold
            t.color = color;
            t.alignment = TextAlignmentOptions.TopLeft;
            t.textWrappingMode = TextWrappingModes.Normal;
            t.raycastTarget = false;
            return t;
        }

        private Sprite RoundedSprite(Color color, int radius)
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
