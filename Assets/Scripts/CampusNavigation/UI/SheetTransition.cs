using UnityEngine;

namespace CampusNavigation.UI
{
    /// <summary>
    /// Lightweight iOS-style show animation (no packages): every time the object is enabled it
    /// slides in from an offset, fades in and/or scales in with a fast-start, soft-landing ease.
    /// Hiding stays instant. Uses unscaled time.
    /// </summary>
    [RequireComponent(typeof(RectTransform))]
    public class SheetTransition : MonoBehaviour
    {
        [Tooltip("Start offset relative to the resting position (e.g. (0,-240) slides up from below).")]
        [SerializeField] private Vector2 slideFrom = Vector2.zero;

        [Tooltip("Start scale (1 = no scale animation). iOS alerts start slightly larger, e.g. 1.08.")]
        [SerializeField] private float scaleFrom = 1f;

        [SerializeField] private bool fade = true;

        [SerializeField] private float duration = 0.3f;

        private RectTransform rectTransform;
        private CanvasGroup canvasGroup;
        private Vector2 restPosition;
        private Vector3 restScale = Vector3.one;
        private float elapsed;
        private bool playing;

        public void Configure(Vector2 slide, float startScale, bool useFade, float seconds)
        {
            slideFrom = slide;
            scaleFrom = startScale;
            fade = useFade;
            duration = seconds;
        }

        private void Awake()
        {
            rectTransform = GetComponent<RectTransform>();
            restScale = rectTransform.localScale;
            if (fade)
            {
                canvasGroup = GetComponent<CanvasGroup>();
                if (canvasGroup == null)
                    canvasGroup = gameObject.AddComponent<CanvasGroup>();
            }
        }

        private void OnEnable()
        {
            if (rectTransform == null)
                return;

            // Resting position is read each time so layout/safe-area changes are respected
            restPosition = rectTransform.anchoredPosition;
            elapsed = 0f;
            playing = duration > 0.001f;
            ApplyProgress(playing ? 0f : 1f);
        }

        private void OnDisable()
        {
            if (playing)
            {
                playing = false;
                ApplyProgress(1f);
            }
        }

        private void Update()
        {
            if (!playing)
                return;

            elapsed += Time.unscaledDeltaTime;
            float t = Mathf.Clamp01(elapsed / duration);
            ApplyProgress(t);
            if (t >= 1f)
                playing = false;
        }

        private void ApplyProgress(float t)
        {
            // easeOutQuint: quick start, gentle settle (close to UIKit's default spring feel)
            float e = 1f - Mathf.Pow(1f - t, 5f);

            if (slideFrom != Vector2.zero)
                rectTransform.anchoredPosition = restPosition + slideFrom * (1f - e);

            if (!Mathf.Approximately(scaleFrom, 1f))
                rectTransform.localScale = restScale * Mathf.LerpUnclamped(scaleFrom, 1f, e);

            if (fade && canvasGroup != null)
                canvasGroup.alpha = e;
        }
    }
}
