using System;
using UnityEngine;
using UnityEngine.EventSystems;

namespace CampusNavigation.Admin
{
    /// <summary>
    /// Raises OnLongPress after the pointer (finger or mouse) is held on this UI element for holdSeconds
    /// without lifting or sliding off. Shows nothing while holding, so the gesture stays hidden.
    /// Needs a Graphic with Raycast Target enabled on the same GameObject (e.g. the logo Image).
    /// </summary>
    public class LongPressTrigger : MonoBehaviour, IPointerDownHandler, IPointerUpHandler, IPointerExitHandler
    {
        [Tooltip("Seconds the logo must be held.")]
        [SerializeField] private float holdSeconds = 3f;

        [Tooltip("Short vibration when the hold completes (Android only).")]
        [SerializeField] private bool vibrate = true;

        public event Action OnLongPress;

        private bool pressed;
        private float pressedAt;

        public void OnPointerDown(PointerEventData eventData)
        {
            pressed = true;
            pressedAt = Time.unscaledTime;
        }

        public void OnPointerUp(PointerEventData eventData)
        {
            pressed = false;
        }

        public void OnPointerExit(PointerEventData eventData)
        {
            pressed = false;
        }

        private void OnDisable()
        {
            pressed = false;
        }

        private void Update()
        {
            if (!pressed || Time.unscaledTime - pressedAt < holdSeconds)
                return;

            pressed = false; // fire once per press
            if (vibrate)
                VibrateDevice(VIBRATE_MILLISECONDS);
            OnLongPress?.Invoke();
        }

        private const long VIBRATE_MILLISECONDS = 100;
        private const int VIBRATE_AMPLITUDE = 255; // strongest (1-255)

        /// <summary>
        /// Short buzz using Android's current Vibrator API (VibrationEffect, Android 8+).
        /// Handheld.Vibrate() uses a legacy call that many newer phones ignore or play too weakly.
        /// </summary>
        private static void VibrateDevice(long milliseconds)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity"))
                using (var vibrator = activity.Call<AndroidJavaObject>("getSystemService", "vibrator"))
                {
                    if (vibrator == null || !vibrator.Call<bool>("hasVibrator"))
                    {
                        Debug.LogWarning("[LongPressTrigger] This device reports no vibrator.");
                        return;
                    }

                    int sdkInt;
                    using (var version = new AndroidJavaClass("android.os.Build$VERSION"))
                        sdkInt = version.GetStatic<int>("SDK_INT");

                    if (sdkInt >= 26)
                    {
                        using (var effectClass = new AndroidJavaClass("android.os.VibrationEffect"))
                        using (var effect = effectClass.CallStatic<AndroidJavaObject>("createOneShot", milliseconds, VIBRATE_AMPLITUDE))
                        {
                            vibrator.Call("vibrate", effect);
                        }
                    }
                    else
                    {
                        vibrator.Call("vibrate", milliseconds);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[LongPressTrigger] Vibrator API failed ({ex.Message}); using Handheld.Vibrate().");
                // Keep this reference: it is also what makes Unity add the VIBRATE permission to the Android manifest.
                Handheld.Vibrate();
            }
#endif
        }
    }
}
