using UnityEngine;

namespace CampusNavigation.UI
{
    /// <summary>
    /// Keeps UI clear of the notch, status bar and gesture bar (Screen.safeArea).
    /// Stretch: a full-screen RectTransform is shrunk to the safe area (use on a "Safe" container).
    /// Offset: a corner/edge-anchored element is pushed inward by the inset on its anchored side(s).
    /// </summary>
    [DefaultExecutionOrder(-50)]
    [RequireComponent(typeof(RectTransform))]
    public class SafeAreaFitter : MonoBehaviour
    {
        public enum FitMode { Stretch, Offset }

        [SerializeField] private FitMode mode = FitMode.Stretch;
        [SerializeField] private bool applyTop = true;
        [SerializeField] private bool applyBottom = true;
        [SerializeField] private bool applyLeft = true;
        [SerializeField] private bool applyRight = true;

        private RectTransform rectTransform;
        private Vector2 baseAnchoredPosition;
        private bool hasBase;
        private Rect lastSafeArea;
        private Vector2Int lastScreenSize;

        public FitMode Mode
        {
            get => mode;
            set => mode = value;
        }

        private void Awake()
        {
            rectTransform = GetComponent<RectTransform>();
            baseAnchoredPosition = rectTransform.anchoredPosition;
            hasBase = true;
        }

        private void OnEnable()
        {
            Apply();
        }

        private void Update()
        {
            if (Screen.safeArea != lastSafeArea
                || Screen.width != lastScreenSize.x
                || Screen.height != lastScreenSize.y)
            {
                Apply();
            }
        }

        private void Apply()
        {
            if (rectTransform == null)
                rectTransform = GetComponent<RectTransform>();
            if (!hasBase)
            {
                baseAnchoredPosition = rectTransform.anchoredPosition;
                hasBase = true;
            }

            Rect safe = Screen.safeArea;
            lastSafeArea = safe;
            lastScreenSize = new Vector2Int(Screen.width, Screen.height);

            if (Screen.width <= 0 || Screen.height <= 0)
                return;

            if (mode == FitMode.Stretch)
            {
                Vector2 min = new Vector2(safe.xMin / Screen.width, safe.yMin / Screen.height);
                Vector2 max = new Vector2(safe.xMax / Screen.width, safe.yMax / Screen.height);
                if (!applyLeft) min.x = 0f;
                if (!applyBottom) min.y = 0f;
                if (!applyRight) max.x = 1f;
                if (!applyTop) max.y = 1f;
                rectTransform.anchorMin = min;
                rectTransform.anchorMax = max;
                return;
            }

            // Offset mode: convert pixel insets to canvas units
            Canvas canvas = GetComponentInParent<Canvas>();
            float scale = canvas != null && canvas.rootCanvas != null ? canvas.rootCanvas.scaleFactor : 1f;
            if (scale <= 0f) scale = 1f;

            float top = (Screen.height - safe.yMax) / scale;
            float bottom = safe.yMin / scale;
            float left = safe.xMin / scale;
            float right = (Screen.width - safe.xMax) / scale;

            Vector2 offset = Vector2.zero;
            Vector2 anchor = (rectTransform.anchorMin + rectTransform.anchorMax) * 0.5f;
            if (applyTop && anchor.y > 0.99f) offset.y -= top;
            if (applyBottom && anchor.y < 0.01f) offset.y += bottom;
            if (applyLeft && anchor.x < 0.01f) offset.x += left;
            if (applyRight && anchor.x > 0.99f) offset.x -= right;

            rectTransform.anchoredPosition = baseAnchoredPosition + offset;
        }
    }
}
