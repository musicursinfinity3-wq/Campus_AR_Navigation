using UnityEngine;

namespace CampusNavigation.UI
{
    /// <summary>
    /// Hides this GameObject in release builds. It stays visible in the Editor and in Development Builds.
    /// Use on debug-only controls such as the "Simulate Scan" button.
    /// </summary>
    public class DevelopmentOnly : MonoBehaviour
    {
        private void Awake()
        {
#if !(UNITY_EDITOR || DEVELOPMENT_BUILD)
            gameObject.SetActive(false);
#endif
        }
    }
}
