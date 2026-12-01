using TMPro;
using UnityEngine;

namespace CampusNavigation.UI
{
    /// <summary>
    /// The app's two Inter weights (Assets/UI/iOS/Inter-Regular SDF and Inter-SemiBold SDF, used by the scene).
    /// Bold text built in code uses the real SemiBold font instead of TextMeshPro's fake bold, which thickens
    /// Inter Regular and spreads its letters (the "too wide" look). If the fonts aren't loaded, it falls back to
    /// fake bold so nothing breaks.
    /// </summary>
    public static class AppFonts
    {
        private static TMP_FontAsset regular, semiBold;
        private static bool searched;

        private static void Find()
        {
            if (searched && regular != null && semiBold != null) return;
            searched = true;
            foreach (TMP_FontAsset f in Resources.FindObjectsOfTypeAll<TMP_FontAsset>())
            {
                if (f == null || f.name.IndexOf("Inter", System.StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (f.name.IndexOf("SemiBold", System.StringComparison.OrdinalIgnoreCase) >= 0) semiBold = f;
                else if (f.name.IndexOf("Regular", System.StringComparison.OrdinalIgnoreCase) >= 0) regular = f;
            }
        }

        /// <summary>SemiBold (true) or Regular (false), always without fake bold when the font is there.</summary>
        public static void SetWeight(TMP_Text t, bool semiBoldWeight)
        {
            if (t == null) return;
            Find();
            TMP_FontAsset want = semiBoldWeight ? semiBold : regular;
            if (want != null)
            {
                t.font = want;
                t.fontStyle &= ~FontStyles.Bold;
            }
            else if (semiBoldWeight) t.fontStyle |= FontStyles.Bold;
            else t.fontStyle &= ~FontStyles.Bold;
        }

        /// <summary>Applies a style from code: a Bold flag becomes the SemiBold font; other flags (italic, ...) stay.</summary>
        public static void Apply(TMP_Text t, FontStyles style)
        {
            if (t == null) return;
            bool bold = (style & FontStyles.Bold) != 0;
            t.fontStyle = style & ~FontStyles.Bold;
            if (bold) SetWeight(t, true);
        }
    }
}
