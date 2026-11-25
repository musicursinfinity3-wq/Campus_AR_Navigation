using System.Collections.Generic;
using UnityEngine;

namespace CampusNavigation.UI
{
    /// <summary>
    /// Keeps the phone screen on while at least one feature needs it (navigation, admin recording,
    /// Edit Map). Each feature calls Acquire(key) when it starts and Release(key) when it ends; the
    /// phone's normal sleep setting comes back when the last one releases. (PLAN.md Step 15.2)
    /// Plain static class: no scene object or Inspector setup needed.
    /// </summary>
    public static class ScreenAwake
    {
        private static readonly HashSet<string> holders = new HashSet<string>();

        public static void Acquire(string key)
        {
            if (string.IsNullOrEmpty(key))
                return;
            if (holders.Add(key) && holders.Count == 1)
                Screen.sleepTimeout = SleepTimeout.NeverSleep;
        }

        public static void Release(string key)
        {
            if (string.IsNullOrEmpty(key))
                return;
            if (holders.Remove(key) && holders.Count == 0)
                Screen.sleepTimeout = SleepTimeout.SystemSetting;
        }
    }
}
