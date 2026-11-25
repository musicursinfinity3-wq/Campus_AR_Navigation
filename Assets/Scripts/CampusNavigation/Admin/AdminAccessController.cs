using System.Collections;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace CampusNavigation.Admin
{
    /// <summary>
    /// Hidden Admin access: long-press the BSU logo (LongPressTrigger) for 3 seconds, then enter a 4-digit PIN.
    /// After a correct PIN, Admin opens without asking again until the app is closed.
    /// Too many wrong PINs lock the prompt for a while.
    /// Note: the PIN is stored in the scene and the app build. It keeps curious users out, not someone who
    /// decompiles the APK (or reads the scene file in a public repository).
    /// </summary>
    public class AdminAccessController : MonoBehaviour
    {
        [Header("PIN")]
        [Tooltip("4-digit PIN that opens the Admin panel. Set this before building.")]
        [SerializeField] private string adminPin = "";

        [Tooltip("Wrong PINs allowed before the prompt locks.")]
        [SerializeField] private int maxAttempts = 5;

        [Tooltip("Lock time in seconds after too many wrong PINs.")]
        [SerializeField] private float lockoutSeconds = 60f;

        [Header("References (filled by Tools > Campus Nav)")]
        [SerializeField] private LongPressTrigger logoTrigger;
        [SerializeField] private AdminUIController adminController;
        [SerializeField] private GameObject pinPrompt;
        [SerializeField] private RectTransform promptCard;
        [SerializeField] private TMP_InputField pinInput;
        [SerializeField] private TextMeshProUGUI pinMessageText;
        [SerializeField] private Button pinCancelButton;

        private static bool unlockedThisSession;

        private int failedAttempts;
        private float lockedUntil = -1f;
        private bool clearPending;
        private bool unlockPending;
        private Coroutine shakeRoutine;
        private Vector2 cardRestPosition;
        private bool hasCardRest;

        /// <summary>True after a correct PIN, until Admin is locked or the app closes.</summary>
        public static bool IsUnlocked => unlockedThisSession;

        /// <summary>Requires the logo hold + PIN again (Admin sheet "Lock" button).</summary>
        public static void Lock()
        {
            unlockedThisSession = false;
        }

        private bool IsLocked => Time.unscaledTime < lockedUntil;
        private bool PinIsValid => IsFourDigits(adminPin);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            unlockedThisSession = false;
        }

        private void OnValidate()
        {
            if (adminPin != null)
                adminPin = adminPin.Trim();
            if (maxAttempts < 1)
                maxAttempts = 1;
        }

        private void Start()
        {
            if (adminController == null)
                adminController = FindFirstObjectByType<AdminUIController>(FindObjectsInactive.Include);

            if (logoTrigger != null)
                logoTrigger.OnLongPress += HandleLongPress;
            else
                Debug.LogWarning("[AdminAccessController] No logo LongPressTrigger assigned. Run Tools > Campus Nav > 5. Build Hidden Admin Access.");

            if (pinInput != null)
                pinInput.onValueChanged.AddListener(HandlePinChanged);
            if (pinCancelButton != null)
                pinCancelButton.onClick.AddListener(HidePrompt);

            if (promptCard != null)
            {
                cardRestPosition = promptCard.anchoredPosition;
                hasCardRest = true;
            }

            if (pinPrompt != null)
                pinPrompt.SetActive(false);

            if (!PinIsValid)
                Debug.LogWarning("[AdminAccessController] No valid 4-digit Admin PIN is set, so Admin cannot be opened. Set 'Admin Pin' on this component.");
        }

        private void OnDestroy()
        {
            if (logoTrigger != null)
                logoTrigger.OnLongPress -= HandleLongPress;
            if (pinInput != null)
                pinInput.onValueChanged.RemoveListener(HandlePinChanged);
            if (pinCancelButton != null)
                pinCancelButton.onClick.RemoveListener(HidePrompt);
        }

        private void Update()
        {
            // Actions requested from inside the input field's own callback run here, one frame later
            if (unlockPending)
            {
                unlockPending = false;
                HidePrompt();
                OpenAdmin();
            }

            if (clearPending)
            {
                clearPending = false;
                if (pinInput != null)
                {
                    pinInput.text = "";
                    if (!IsLocked)
                        FocusInput();
                }
            }

            // Lockout countdown, and re-enable the field when it ends
            if (lockedUntil > 0f && pinPrompt != null && pinPrompt.activeSelf)
            {
                if (IsLocked)
                {
                    UpdateLockMessage();
                }
                else
                {
                    lockedUntil = -1f;
                    SetMessage("");
                    SetInputEnabled(true);
                    FocusInput();
                }
            }
        }

        private void HandleLongPress()
        {
            if (adminController == null || adminController.IsAdminPanelActive)
                return;

            if (unlockedThisSession)
            {
                OpenAdmin();
                return;
            }

            ShowPrompt();
        }

        private void ShowPrompt()
        {
            if (pinPrompt == null)
            {
                Debug.LogWarning("[AdminAccessController] PIN prompt is missing. Run Tools > Campus Nav > 5. Build Hidden Admin Access.");
                return;
            }

            pinPrompt.SetActive(true);
            pinPrompt.transform.SetAsLastSibling();
            if (pinInput != null)
                pinInput.text = "";

            if (!PinIsValid)
            {
                SetMessage("No Admin PIN is set. Set one on AdminAccessController in Unity.");
                SetInputEnabled(false);
                return;
            }

            if (IsLocked)
            {
                SetInputEnabled(false);
                UpdateLockMessage();
                return;
            }

            SetMessage("");
            SetInputEnabled(true);
            FocusInput();
        }

        /// <summary>Closes the PIN prompt (Cancel button).</summary>
        public void HidePrompt()
        {
            StopShake();
            if (pinInput != null)
            {
                pinInput.DeactivateInputField();
                pinInput.text = "";
            }
            if (pinPrompt != null)
                pinPrompt.SetActive(false);
        }

        private void HandlePinChanged(string value)
        {
            if (value == null || value.Length < 4 || IsLocked || !PinIsValid)
                return;

            if (value == adminPin)
            {
                unlockedThisSession = true;
                failedAttempts = 0;
                unlockPending = true;
                return;
            }

            failedAttempts++;
            clearPending = true;
            Shake();

            if (failedAttempts >= maxAttempts)
            {
                failedAttempts = 0;
                lockedUntil = Time.unscaledTime + lockoutSeconds;
                SetInputEnabled(false);
                UpdateLockMessage();
            }
            else
            {
                int left = maxAttempts - failedAttempts;
                SetMessage(left == 1 ? "Wrong PIN. 1 try left." : $"Wrong PIN. {left} tries left.");
            }
        }

        private void OpenAdmin()
        {
            if (adminController != null && !adminController.IsAdminPanelActive)
                adminController.ToggleAdminPanel();
        }

        private void UpdateLockMessage()
        {
            int seconds = Mathf.Max(1, Mathf.CeilToInt(lockedUntil - Time.unscaledTime));
            SetMessage($"Too many attempts. Try again in {seconds} s.");
        }

        private void SetMessage(string message)
        {
            if (pinMessageText != null)
                pinMessageText.text = message;
        }

        private void SetInputEnabled(bool enabled)
        {
            if (pinInput == null)
                return;
            pinInput.interactable = enabled;
            if (!enabled)
                pinInput.DeactivateInputField();
        }

        private void FocusInput()
        {
            if (pinInput == null || !pinInput.interactable)
                return;
            pinInput.Select();
            pinInput.ActivateInputField(); // opens the number pad on the phone
        }

        private void Shake()
        {
            if (promptCard == null)
                return;
            if (!hasCardRest)
            {
                cardRestPosition = promptCard.anchoredPosition;
                hasCardRest = true;
            }
            StopShake();
            shakeRoutine = StartCoroutine(ShakeRoutine());
        }

        private void StopShake()
        {
            if (shakeRoutine != null)
            {
                StopCoroutine(shakeRoutine);
                shakeRoutine = null;
            }
            if (promptCard != null && hasCardRest)
                promptCard.anchoredPosition = cardRestPosition;
        }

        private IEnumerator ShakeRoutine()
        {
            const float duration = 0.4f;
            float t = 0f;
            while (t < duration)
            {
                t += Time.unscaledDeltaTime;
                float decay = 1f - Mathf.Clamp01(t / duration);
                promptCard.anchoredPosition = cardRestPosition + new Vector2(Mathf.Sin(t * 60f) * 28f * decay, 0f);
                yield return null;
            }
            promptCard.anchoredPosition = cardRestPosition;
            shakeRoutine = null;
        }

        private static bool IsFourDigits(string pin)
        {
            if (string.IsNullOrEmpty(pin) || pin.Length != 4)
                return false;
            foreach (char c in pin)
            {
                if (c < '0' || c > '9')
                    return false;
            }
            return true;
        }
    }
}
