using System.Collections.Generic;
using System.IO;
using CampusNavigation.Admin;
using CampusNavigation.Navigation;
using CampusNavigation.UI;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.TextCore.LowLevel;
using UnityEngine.UI;

namespace CampusNavigation.EditorTools
{
    /// <summary>
    /// Tools > Campus Nav menu: builds and restyles the campus UI in the open scene with an
    /// iOS-inspired look in BSU colours. Every command is undoable (Ctrl+Z) and does not save the scene.
    /// Existing objects are restyled in place (names, parents of top-level panels, Inspector links and
    /// button OnClick events are kept). Safe to run more than once.
    /// </summary>
    public static class CampusUIStyler
    {
        // ------------------------------------------------------------------ Theme

        private const string AssetFolder = "Assets/UI/iOS";
        private const string FontFolder = "Assets/UI/Fonts";
        private const string RoundRectPath = AssetFolder + "/iOS_RoundRect.png";
        private const string ChevronPath = AssetFolder + "/iOS_Chevron.png";
        private const string SearchIconPath = AssetFolder + "/iOS_Search.png";
        private const string CheckIconPath = AssetFolder + "/iOS_Check.png";
        private const string PinIconPath = AssetFolder + "/iOS_Pin.png";
        private const string ClockIconPath = AssetFolder + "/iOS_Clock.png";
        private const string BuildingIconPath = AssetFolder + "/iOS_Building.png";
        private const string FontRegularAssetPath = AssetFolder + "/Inter-Regular SDF.asset";
        private const string FontSemiBoldAssetPath = AssetFolder + "/Inter-SemiBold SDF.asset";
        private const int RoundRectRadiusPx = 64; // corner radius baked into the 9-slice sprite

        private static readonly Color BsuGreen = Hex("20640B");
        private static readonly Color BsuGold = Hex("EFD314");
        private static readonly Color LabelPrimary = Hex("1C1C1E");
        private static readonly Color LabelSecondary = Hex("3C3C43"); // solid dark grey, ~10:1 on white (readable in sunlight)
        private static readonly Color LabelTertiary = new Color(0.235f, 0.235f, 0.263f, 0.70f);  // ~4.5:1 (placeholders, chevrons)
        private static readonly Color FillGray = new Color(0.463f, 0.463f, 0.502f, 0.12f);
        private static readonly Color Separator = Hex("C6C6C8");
        private static readonly Color SheetWhite = new Color(1f, 1f, 1f, 0.96f);
        private static readonly Color FrostedWhite = new Color(1f, 1f, 1f, 0.92f);
        private static readonly Color DimBlack = new Color(0f, 0f, 0f, 0.55f);
        private static readonly Color Destructive = Hex("FF453A");
        private static readonly Color DarkBackground = new Color(0f, 0f, 0f, 0.9f);
        private static readonly Color DarkTile = Hex("2C2C2E");
        private static readonly Color DarkCard = Hex("1C1C1E");
        private static readonly Color DarkLabelSecondary = new Color(0.922f, 0.922f, 0.961f, 0.6f);

        // Type scale (1080 x 1920 reference)
        private const float LargeTitle = 64f;
        private const float Title = 52f;
        private const float Headline = 42f;
        private const float Body = 40f;
        private const float Callout = 36f;
        private const float Caption = 32f;

        private static Sprite roundRect;
        private static Sprite chevron;
        private static Sprite searchIcon;
        private static Sprite checkIcon;
        private static Sprite pinIcon;
        private static Sprite clockIcon;
        private static Sprite buildingIcon;
        private static TMP_FontAsset fontRegular;
        private static TMP_FontAsset fontSemiBold;

        // ------------------------------------------------------------------ Menu

        [MenuItem("Tools/Campus Nav/1. Generate Style Assets", false, 1)]
        public static void MenuGenerateAssets()
        {
            GenerateAssets(true);
            EditorUtility.DisplayDialog("Campus Nav",
                "Style assets are ready in " + AssetFolder + "." +
                (fontRegular != null ? "\nInter font assets created." : "\nInter not found in " + FontFolder + " - the current font is kept."),
                "OK");
        }

        [MenuItem("Tools/Campus Nav/2. Build Directory + Arrival Card", false, 2)]
        public static void MenuBuildDirectory()
        {
            RunCommand("Build Directory + Arrival Card", BuildDirectoryAndArrival);
        }

        [MenuItem("Tools/Campus Nav/3. Restyle Visitor Screens", false, 3)]
        public static void MenuRestyleVisitor()
        {
            RunCommand("Restyle Visitor Screens", RestyleVisitorScreens);
        }

        [MenuItem("Tools/Campus Nav/4. Restyle Admin Panel", false, 4)]
        public static void MenuRestyleAdmin()
        {
            RunCommand("Restyle Admin Panel", RestyleAdminPanel);
        }

        [MenuItem("Tools/Campus Nav/5. Build Hidden Admin Access", false, 5)]
        public static void MenuBuildAdminAccess()
        {
            RunCommand("Build Hidden Admin Access", BuildHiddenAdminAccess);
        }

        [MenuItem("Tools/Campus Nav/Run All (1-5)", false, 20)]
        public static void MenuRunAll()
        {
            RunCommand("Campus Nav UI Restyle", () =>
            {
                bool ok = BuildDirectoryAndArrival();
                ok &= RestyleVisitorScreens();
                ok &= RestyleAdminPanel();
                ok &= BuildHiddenAdminAccess();
                return ok;
            });
        }

        private static void RunCommand(string undoName, System.Func<bool> action)
        {
            GenerateAssets(false);

            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName(undoName);
            int group = Undo.GetCurrentGroup();

            bool ok = false;
            try
            {
                ok = action();
            }
            catch (System.Exception e)
            {
                Debug.LogError($"[CampusUIStyler] {undoName} failed: {e}");
            }

            Undo.CollapseUndoOperations(group);
            EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());

            if (ok)
                Debug.Log($"[CampusUIStyler] {undoName} done. Review the Game view (1080x1920), then save the scene. Ctrl+Z undoes it.");
        }

        // ------------------------------------------------------------------ Assets

        private static void GenerateAssets(bool force)
        {
            if (!AssetDatabase.IsValidFolder("Assets/UI"))
                AssetDatabase.CreateFolder("Assets", "UI");
            if (!AssetDatabase.IsValidFolder(AssetFolder))
                AssetDatabase.CreateFolder("Assets/UI", "iOS");

            roundRect = EnsureSprite(RoundRectPath, force, 256, 256, RoundRectRadiusPx,
                (x, y) => Coverage(SdRoundRect(x, y, 128f, 128f, 128f, 128f, RoundRectRadiusPx)));

            chevron = EnsureSprite(ChevronPath, force, 48, 80, 0, (x, y) =>
            {
                float d = Mathf.Min(SdSegment(x, y, 12f, 10f, 36f, 40f), SdSegment(x, y, 36f, 40f, 12f, 70f));
                return Coverage(d - 4.5f);
            });

            searchIcon = EnsureSprite(SearchIconPath, force, 64, 64, 0, (x, y) =>
            {
                float ring = Mathf.Abs(Mathf.Sqrt((x - 27f) * (x - 27f) + (y - 37f) * (y - 37f)) - 17f) - 3.5f;
                float handle = SdSegment(x, y, 39.5f, 24.5f, 54f, 10f) - 4f;
                return Coverage(Mathf.Min(ring, handle));
            });

            checkIcon = EnsureSprite(CheckIconPath, force, 96, 96, 0, (x, y) =>
            {
                float d = Mathf.Min(SdSegment(x, y, 22f, 50f, 40f, 30f), SdSegment(x, y, 40f, 30f, 74f, 66f));
                return Coverage(d - 6f);
            });

            // Navigation banner icons (white, tinted by the Image colour)
            pinIcon = EnsureSprite(PinIconPath, force, 96, 96, 0, (x, y) =>
            {
                float head = Mathf.Sqrt((x - 48f) * (x - 48f) + (y - 60f) * (y - 60f)) - 26f;
                float tip = SdTriangle(x, y, 25f, 50f, 71f, 50f, 48f, 8f);
                float hole = 11f - Mathf.Sqrt((x - 48f) * (x - 48f) + (y - 60f) * (y - 60f));
                return Coverage(Mathf.Max(Mathf.Min(head, tip), hole));
            });

            clockIcon = EnsureSprite(ClockIconPath, force, 96, 96, 0, (x, y) =>
            {
                float ring = Mathf.Abs(Mathf.Sqrt((x - 48f) * (x - 48f) + (y - 48f) * (y - 48f)) - 34f) - 5f;
                float hour = SdSegment(x, y, 48f, 48f, 48f, 72f) - 5f;
                float minute = SdSegment(x, y, 48f, 48f, 66f, 48f) - 5f;
                return Coverage(Mathf.Min(ring, Mathf.Min(hour, minute)));
            });

            buildingIcon = EnsureSprite(BuildingIconPath, force, 96, 96, 0, (x, y) =>
            {
                float outline = Mathf.Abs(SdRoundRect(x, y, 48f, 48f, 28f, 38f, 4f)) - 4.5f;
                float d = outline;
                d = Mathf.Min(d, SdRoundRect(x, y, 37f, 66f, 6f, 6f, 1f));
                d = Mathf.Min(d, SdRoundRect(x, y, 59f, 66f, 6f, 6f, 1f));
                d = Mathf.Min(d, SdRoundRect(x, y, 37f, 46f, 6f, 6f, 1f));
                d = Mathf.Min(d, SdRoundRect(x, y, 59f, 46f, 6f, 6f, 1f));
                d = Mathf.Min(d, SdRoundRect(x, y, 48f, 20f, 7f, 10f, 1f));
                return Coverage(d);
            });

            EnsureFonts(force);
        }

        private static Sprite EnsureSprite(string path, bool force, int w, int h, int border,
            System.Func<float, float, float> alphaAt)
        {
            if (!force)
            {
                Sprite existing = AssetDatabase.LoadAssetAtPath<Sprite>(path);
                if (existing != null)
                    return existing;
            }

            Texture2D tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            Color32[] pixels = new Color32[w * h];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    float a = Mathf.Clamp01(alphaAt(x + 0.5f, y + 0.5f));
                    pixels[y * w + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(a * 255f));
                }
            }
            tex.SetPixels32(pixels);
            tex.Apply();
            File.WriteAllBytes(path, tex.EncodeToPNG());
            Object.DestroyImmediate(tex);

            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            TextureImporter importer = (TextureImporter)AssetImporter.GetAtPath(path);
            importer.textureType = TextureImporterType.Sprite;
            importer.spriteImportMode = SpriteImportMode.Single;
            importer.spritePixelsPerUnit = 100f;
            importer.spriteBorder = new Vector4(border, border, border, border);
            importer.mipmapEnabled = false;
            importer.alphaIsTransparency = true;
            importer.wrapMode = TextureWrapMode.Clamp;
            importer.filterMode = FilterMode.Bilinear;
            importer.textureCompression = TextureImporterCompression.Uncompressed;
            importer.SaveAndReimport();

            return AssetDatabase.LoadAssetAtPath<Sprite>(path);
        }

        private static void EnsureFonts(bool force)
        {
            // 1. Find the upright Inter source files currently in the Fonts folder
            Font regular = null;
            Font semiBold = null;
            if (AssetDatabase.IsValidFolder(FontFolder))
            {
                foreach (string guid in AssetDatabase.FindAssets("t:Font", new[] { FontFolder }))
                {
                    string p = AssetDatabase.GUIDToAssetPath(guid);
                    string file = Path.GetFileNameWithoutExtension(p).ToLowerInvariant();
                    if (!file.Contains("inter")) continue;
                    if (file.Contains("italic")) continue; // never pick SemiBoldItalic/Italic by mistake
                    Font f = AssetDatabase.LoadAssetAtPath<Font>(p);
                    if (file.Contains("semibold")) semiBold = f;
                    else if (file.Contains("regular")) regular = f;
                }
            }

            // 2. Keep existing font assets only if they are valid and built from those files
            fontRegular = LoadValidFontAsset(FontRegularAssetPath, regular, force);
            fontSemiBold = LoadValidFontAsset(FontSemiBoldAssetPath, semiBold, force);

            // 3. Build any missing ones
            try
            {
                if (fontRegular == null && regular != null)
                    fontRegular = CreateFontAsset(regular, FontRegularAssetPath);
                if (fontSemiBold == null && semiBold != null)
                    fontSemiBold = CreateFontAsset(semiBold, FontSemiBoldAssetPath);
            }
            catch (System.Exception e)
            {
                Debug.LogWarning($"[CampusUIStyler] Could not create Inter font assets, keeping the current font: {e.Message}");
            }

            if (fontSemiBold == null)
                fontSemiBold = fontRegular;
        }

        /// <summary>
        /// Loads a generated font asset. It is deleted (and rebuilt from <paramref name="source"/>) when it was
        /// built from an italic face, from a different font file, or when forced. It is only deleted if a
        /// replacement source file exists, so texts never lose their font.
        /// </summary>
        private static TMP_FontAsset LoadValidFontAsset(string path, Font source, bool force)
        {
            TMP_FontAsset asset = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(path);
            if (asset == null)
                return null;

            string style = asset.faceInfo.styleName ?? "";
            bool italic = style.ToLowerInvariant().Contains("italic");
            bool wrongSource = source != null && asset.sourceFontFile != source;

            if (source != null && (force || italic || wrongSource))
            {
                Debug.Log($"[CampusUIStyler] Rebuilding {path} from {source.name} (was {asset.faceInfo.familyName} {style}).");
                AssetDatabase.DeleteAsset(path);
                return null;
            }

            if (italic)
                Debug.LogWarning($"[CampusUIStyler] {path} is italic ({asset.faceInfo.familyName} {style}). Add an upright Inter file to {FontFolder} and run command 1.");
            return asset;
        }

        private static TMP_FontAsset CreateFontAsset(Font font, string path)
        {
            // Single 1024 atlas is plenty for English/Filipino text and keeps the asset small
            TMP_FontAsset asset = TMP_FontAsset.CreateFontAsset(font, 90, 9, GlyphRenderMode.SDFAA, 1024, 1024,
                AtlasPopulationMode.Dynamic, false);
            if (asset == null)
                return null;
            asset.name = Path.GetFileNameWithoutExtension(path);
            AssetDatabase.CreateAsset(asset, path);
            if (asset.atlasTextures != null && asset.atlasTextures.Length > 0 && asset.atlasTextures[0] != null)
            {
                asset.atlasTextures[0].name = asset.name + " Atlas";
                AssetDatabase.AddObjectToAsset(asset.atlasTextures[0], asset);
            }
            if (asset.material != null)
            {
                asset.material.name = asset.name + " Material";
                AssetDatabase.AddObjectToAsset(asset.material, asset);
            }
            EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssets();
            return asset;
        }

        // Signed-distance helpers (pixel units) used to draw anti-aliased sprites
        private static float Coverage(float signedDistance) => Mathf.Clamp01(0.5f - signedDistance);

        private static float SdRoundRect(float x, float y, float cx, float cy, float hw, float hh, float r)
        {
            float qx = Mathf.Abs(x - cx) - (hw - r);
            float qy = Mathf.Abs(y - cy) - (hh - r);
            float ox = Mathf.Max(qx, 0f);
            float oy = Mathf.Max(qy, 0f);
            return Mathf.Sqrt(ox * ox + oy * oy) + Mathf.Min(Mathf.Max(qx, qy), 0f) - r;
        }

        /// <summary>Signed distance to a filled triangle (negative inside).</summary>
        private static float SdTriangle(float px, float py, float ax, float ay, float bx, float by, float cx, float cy)
        {
            float edge = Mathf.Min(SdSegment(px, py, ax, ay, bx, by),
                Mathf.Min(SdSegment(px, py, bx, by, cx, cy), SdSegment(px, py, cx, cy, ax, ay)));
            float s1 = (bx - ax) * (py - ay) - (by - ay) * (px - ax);
            float s2 = (cx - bx) * (py - by) - (cy - by) * (px - bx);
            float s3 = (ax - cx) * (py - cy) - (ay - cy) * (px - cx);
            bool inside = (s1 >= 0f && s2 >= 0f && s3 >= 0f) || (s1 <= 0f && s2 <= 0f && s3 <= 0f);
            return inside ? -edge : edge;
        }

        private static float SdSegment(float px, float py, float ax, float ay, float bx, float by)
        {
            float pax = px - ax, pay = py - ay, bax = bx - ax, bay = by - ay;
            float h = Mathf.Clamp01((pax * bax + pay * bay) / (bax * bax + bay * bay));
            float dx = pax - bax * h, dy = pay - bay * h;
            return Mathf.Sqrt(dx * dx + dy * dy);
        }

        // ------------------------------------------------------------------ Scene lookup

        private static UserNavigationUI FindNavUi()
        {
            UserNavigationUI ui = Object.FindFirstObjectByType<UserNavigationUI>(FindObjectsInactive.Include);
            if (ui == null)
                EditorUtility.DisplayDialog("Campus Nav", "No UserNavigationUI found in the open scene. Open SampleScene first.", "OK");
            return ui;
        }

        private static T Ref<T>(SerializedObject so, string field) where T : Object
        {
            SerializedProperty p = so.FindProperty(field);
            return p != null ? p.objectReferenceValue as T : null;
        }

        private static GameObject RefGo(SerializedObject so, string field)
        {
            Object o = Ref<Object>(so, field);
            if (o is GameObject go) return go;
            if (o is Component c) return c.gameObject;
            return null;
        }

        private static void SetRef(SerializedObject so, string field, Object value)
        {
            SerializedProperty p = so.FindProperty(field);
            if (p != null)
                p.objectReferenceValue = value;
            else
                Debug.LogWarning($"[CampusUIStyler] Field '{field}' not found on {so.targetObject.GetType().Name}.");
        }

        private static void SetColor(SerializedObject so, string field, Color value)
        {
            SerializedProperty p = so.FindProperty(field);
            if (p != null)
                p.colorValue = value;
        }

        private static Transform FindDeep(Transform root, string name)
        {
            if (root == null) return null;
            if (root.name == name) return root;
            foreach (Transform child in root)
            {
                Transform hit = FindDeep(child, name);
                if (hit != null) return hit;
            }
            return null;
        }

        // ------------------------------------------------------------------ Object helpers

        private static RectTransform GetOrCreate(Transform parent, string name)
        {
            Transform existing = parent.Find(name);
            if (existing != null)
                return (RectTransform)existing;

            GameObject go = new GameObject(name, typeof(RectTransform));
            Undo.RegisterCreatedObjectUndo(go, "Create " + name);
            go.layer = parent.gameObject.layer;
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.SetParent(parent, false);
            rt.localScale = Vector3.one;
            return rt;
        }

        private static T Ensure<T>(GameObject go) where T : Component
        {
            T c = go.GetComponent<T>();
            if (c == null)
                c = Undo.AddComponent<T>(go);
            else
                Undo.RecordObject(c, "Modify " + typeof(T).Name);
            return c;
        }

        private static void Reparent(Transform child, Transform newParent)
        {
            if (child == null || newParent == null || child.parent == newParent)
                return;
            Undo.SetTransformParent(child, newParent, "Reparent " + child.name);
            child.localScale = Vector3.one;
        }

        private static void Stretch(RectTransform rt, float left = 0, float bottom = 0, float right = 0, float top = 0)
        {
            Undo.RecordObject(rt, "Layout");
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.offsetMin = new Vector2(left, bottom);
            rt.offsetMax = new Vector2(-right, -top);
            rt.localScale = Vector3.one;
            rt.localRotation = Quaternion.identity;
        }

        private static void Place(RectTransform rt, Vector2 anchor, Vector2 pivot, Vector2 position, Vector2 size)
        {
            Undo.RecordObject(rt, "Layout");
            rt.anchorMin = anchor;
            rt.anchorMax = anchor;
            rt.pivot = pivot;
            rt.anchoredPosition = position;
            rt.sizeDelta = size;
            rt.localScale = Vector3.one;
            rt.localRotation = Quaternion.identity;
        }

        /// <summary>Horizontal band anchored to the top (topOffset/height measured downward from the top edge).</summary>
        private static void TopBand(RectTransform rt, float topOffset, float height, float left, float right)
        {
            Undo.RecordObject(rt, "Layout");
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(1f, 1f);
            rt.pivot = new Vector2(0.5f, 1f);
            rt.offsetMin = new Vector2(left, -topOffset - height);
            rt.offsetMax = new Vector2(-right, -topOffset);
            rt.localScale = Vector3.one;
        }

        /// <summary>Horizontal band anchored to the bottom.</summary>
        private static void BottomBand(RectTransform rt, float bottomOffset, float height, float left, float right)
        {
            Undo.RecordObject(rt, "Layout");
            rt.anchorMin = new Vector2(0f, 0f);
            rt.anchorMax = new Vector2(1f, 0f);
            rt.pivot = new Vector2(0.5f, 0f);
            rt.offsetMin = new Vector2(left, bottomOffset);
            rt.offsetMax = new Vector2(-right, bottomOffset + height);
            rt.localScale = Vector3.one;
        }

        private static Image StyleImage(GameObject go, Color color, float radius)
        {
            Image img = Ensure<Image>(go);
            img.color = color;
            if (radius > 0f && roundRect != null)
            {
                img.sprite = roundRect;
                img.type = Image.Type.Sliced;
                img.fillCenter = true;
                img.pixelsPerUnitMultiplier = RoundRectRadiusPx / radius;
            }
            else if (radius <= 0f)
            {
                img.sprite = null;
                img.type = Image.Type.Simple;
            }
            return img;
        }

        private static TMP_Text StyleText(TMP_Text t, float size, Color color, bool semiBold,
            HorizontalAlignmentOptions h = HorizontalAlignmentOptions.Center,
            VerticalAlignmentOptions v = VerticalAlignmentOptions.Middle,
            bool wrap = true)
        {
            if (t == null) return null;
            Undo.RecordObject(t, "Style Text");
            TMP_FontAsset font = semiBold ? fontSemiBold : fontRegular;
            if (font != null)
            {
                t.font = font;
                t.fontStyle = FontStyles.Normal;
            }
            else
            {
                t.fontStyle = semiBold ? FontStyles.Bold : FontStyles.Normal;
            }
            t.fontSize = size;
            t.enableAutoSizing = false;
            t.color = color;
            t.horizontalAlignment = h;
            t.verticalAlignment = v;
            t.textWrappingMode = wrap ? TextWrappingModes.Normal : TextWrappingModes.NoWrap;
            t.overflowMode = TextOverflowModes.Ellipsis;
            t.margin = Vector4.zero;
            t.raycastTarget = false;
            return t;
        }

        private static void AutoSize(TMP_Text t, float min, float max)
        {
            if (t == null) return;
            Undo.RecordObject(t, "Auto Size");
            t.enableAutoSizing = true;
            t.fontSizeMin = min;
            t.fontSizeMax = max;
        }

        private static TextMeshProUGUI CreateText(Transform parent, string name, string text)
        {
            RectTransform rt = GetOrCreate(parent, name);
            TextMeshProUGUI t = Ensure<TextMeshProUGUI>(rt.gameObject);
            t.text = text;
            return t;
        }

        private static void StyleButton(Button b, Graphic target = null)
        {
            if (b == null) return;
            Undo.RecordObject(b, "Style Button");
            if (target != null)
                b.targetGraphic = target;
            b.transition = Selectable.Transition.ColorTint;
            ColorBlock cb = b.colors;
            cb.normalColor = Color.white;
            cb.highlightedColor = Color.white;   // no sticky hover on touch screens
            cb.selectedColor = Color.white;      // no sticky selection after a tap
            cb.pressedColor = new Color(0.78f, 0.78f, 0.78f, 1f);
            cb.disabledColor = new Color(1f, 1f, 1f, 0.45f);
            cb.colorMultiplier = 1f;
            cb.fadeDuration = 0.08f;
            b.colors = cb;
            // Fully qualified: inside CampusNavigation.*, "Navigation" means the CampusNavigation.Navigation namespace
            UnityEngine.UI.Navigation nav = b.navigation;
            nav.mode = UnityEngine.UI.Navigation.Mode.None;
            b.navigation = nav;
        }

        /// <summary>Filled rounded button: background colour + label.</summary>
        private static void FilledButton(Button b, Color fill, float radius, Color labelColor, float labelSize)
        {
            if (b == null) return;
            Image bg = StyleImage(b.gameObject, fill, radius);
            StyleButton(b, bg);
            DisableEffects(b.gameObject);
            TMP_Text label = b.GetComponentInChildren<TMP_Text>(true);
            if (label != null)
            {
                Stretch(label.rectTransform, 24, 0, 24, 0);
                StyleText(label, labelSize, labelColor, true);
            }
        }

        /// <summary>Text-only button (iOS link style); the label is the tint target.</summary>
        private static void TextButton(Button b, Color labelColor, float labelSize)
        {
            if (b == null) return;
            Image bg = StyleImage(b.gameObject, new Color(1f, 1f, 1f, 0f), 0f);
            bg.raycastTarget = true;
            DisableEffects(b.gameObject);
            TMP_Text label = b.GetComponentInChildren<TMP_Text>(true);
            if (label != null)
            {
                Stretch(label.rectTransform);
                StyleText(label, labelSize, labelColor, true);
            }
            StyleButton(b, label != null ? (Graphic)label : bg);
        }

        private static void DisableEffects(GameObject go)
        {
            foreach (Shadow s in go.GetComponents<Shadow>()) // Outline derives from Shadow
            {
                Undo.RecordObject(s, "Disable Effect");
                s.enabled = false;
            }
        }

        private static LayoutElement Layout(GameObject go, float preferredHeight = -1, float minHeight = -1,
            float flexibleHeight = -1, float flexibleWidth = -1, bool ignore = false)
        {
            LayoutElement le = Ensure<LayoutElement>(go);
            le.ignoreLayout = ignore;
            le.preferredHeight = preferredHeight;
            le.minHeight = minHeight;
            le.flexibleHeight = flexibleHeight;
            le.flexibleWidth = flexibleWidth;
            return le;
        }

        private static VerticalLayoutGroup VStack(GameObject go, RectOffset padding, float spacing,
            TextAnchor align = TextAnchor.UpperCenter)
        {
            VerticalLayoutGroup v = Ensure<VerticalLayoutGroup>(go);
            v.padding = padding;
            v.spacing = spacing;
            v.childAlignment = align;
            v.childControlWidth = true;
            v.childControlHeight = true;
            v.childForceExpandWidth = true;
            v.childForceExpandHeight = false;
            v.childScaleWidth = false;
            v.childScaleHeight = false;
            return v;
        }

        private static HorizontalLayoutGroup HStack(GameObject go, RectOffset padding, float spacing)
        {
            HorizontalLayoutGroup h = Ensure<HorizontalLayoutGroup>(go);
            h.padding = padding;
            h.spacing = spacing;
            h.childAlignment = TextAnchor.MiddleCenter;
            h.childControlWidth = true;
            h.childControlHeight = true;
            h.childForceExpandWidth = true;
            h.childForceExpandHeight = true;
            return h;
        }

        private static void Transition(GameObject go, Vector2 slide, float scale, bool fade, float duration)
        {
            if (fade)
                Ensure<CanvasGroup>(go);
            SheetTransition st = Ensure<SheetTransition>(go);
            st.Configure(slide, scale, fade, duration);
            EditorUtility.SetDirty(st);
        }

        private static RectTransform SafeContainer(Transform panel, string name = "Safe")
        {
            RectTransform safe = GetOrCreate(panel, name);
            Stretch(safe);
            SafeAreaFitter fitter = Ensure<SafeAreaFitter>(safe.gameObject);
            fitter.Mode = SafeAreaFitter.FitMode.Stretch;
            EditorUtility.SetDirty(fitter);
            return safe;
        }

        private static void SafeOffset(GameObject go)
        {
            SafeAreaFitter fitter = Ensure<SafeAreaFitter>(go);
            fitter.Mode = SafeAreaFitter.FitMode.Offset;
            EditorUtility.SetDirty(fitter);
        }

        private static void SetCanvasScaler(Transform canvasRoot)
        {
            CanvasScaler scaler = canvasRoot.GetComponent<CanvasScaler>();
            if (scaler == null) return;
            Undo.RecordObject(scaler, "Canvas Scaler");
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1080f, 1920f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;
        }

        // ------------------------------------------------------------------ 2. Directory + arrival

        private static bool BuildDirectoryAndArrival()
        {
            UserNavigationUI navUi = FindNavUi();
            if (navUi == null) return false;

            SerializedObject so = new SerializedObject(navUi);
            GameObject searchPanel = RefGo(so, "searchPanel");
            if (searchPanel == null)
            {
                Debug.LogError("[CampusUIStyler] UserNavigationUI.searchPanel is not assigned.");
                return false;
            }

            RectTransform content = SheetContent(searchPanel.transform);

            // --- Search field
            RectTransform field = GetOrCreate(content, "Search Field");
            Image fieldBg = StyleImage(field.gameObject, FillGray, 22f);
            Layout(field.gameObject, preferredHeight: 100f);

            RectTransform icon = GetOrCreate(field, "Icon");
            Image iconImg = Ensure<Image>(icon.gameObject);
            iconImg.sprite = searchIcon;
            iconImg.color = LabelSecondary;
            iconImg.raycastTarget = false;
            iconImg.preserveAspect = true;
            Place(icon, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(28f, 0f), new Vector2(44f, 44f));

            RectTransform textArea = GetOrCreate(field, "Text Area");
            Stretch(textArea, 88f, 8f, 28f, 8f);
            Ensure<RectMask2D>(textArea.gameObject);

            TextMeshProUGUI placeholder = CreateText(textArea, "Placeholder", "Search offices or buildings");
            Stretch(placeholder.rectTransform);
            StyleText(placeholder, Body, LabelTertiary, false, HorizontalAlignmentOptions.Left, VerticalAlignmentOptions.Middle, false);

            TextMeshProUGUI inputText = CreateText(textArea, "Text", "");
            Stretch(inputText.rectTransform);
            StyleText(inputText, Body, LabelPrimary, false, HorizontalAlignmentOptions.Left, VerticalAlignmentOptions.Middle, false);
            inputText.raycastTarget = true;

            TMP_InputField input = Ensure<TMP_InputField>(field.gameObject);
            input.textViewport = textArea;
            input.textComponent = inputText;
            input.placeholder = placeholder;
            input.targetGraphic = fieldBg;
            input.lineType = TMP_InputField.LineType.SingleLine;
            input.pointSize = Body;
            input.caretColor = BsuGreen;
            input.customCaretColor = true;
            input.caretWidth = 3;
            input.selectionColor = new Color(BsuGreen.r, BsuGreen.g, BsuGreen.b, 0.25f);
            if (fontRegular != null)
                input.fontAsset = fontRegular;

            // --- Category chips: a horizontally scrolling row of pill buttons sized to their labels
            BuildCategoryChips(content, out RectTransform tabs, out Button tabButton);

            // --- Results: inset grouped list in a rounded card
            RectTransform results = GetOrCreate(content, "Results");
            Layout(results.gameObject, minHeight: 300f, flexibleHeight: 1f);

            RectTransform viewport = GetOrCreate(results, "Viewport");
            Stretch(viewport);
            StyleImage(viewport.gameObject, Color.white, 26f);
            Mask mask = Ensure<Mask>(viewport.gameObject);
            mask.showMaskGraphic = true;

            RectTransform list = GetOrCreate(viewport, "Content");
            Undo.RecordObject(list, "Layout");
            list.anchorMin = new Vector2(0f, 1f);
            list.anchorMax = new Vector2(1f, 1f);
            list.pivot = new Vector2(0.5f, 1f);
            list.anchoredPosition = Vector2.zero;
            list.sizeDelta = Vector2.zero;
            VStack(list.gameObject, new RectOffset(0, 0, 0, 0), 0f);
            ContentSizeFitter fitter = Ensure<ContentSizeFitter>(list.gameObject);
            fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            ScrollRect scroll = Ensure<ScrollRect>(results.gameObject);
            scroll.viewport = viewport;
            scroll.content = list;
            scroll.horizontal = false;
            scroll.vertical = true;
            scroll.movementType = ScrollRect.MovementType.Elastic;
            scroll.scrollSensitivity = 30f;

            RectTransform rowTemplate = BuildResultRowTemplate(list);

            TextMeshProUGUI noResults = CreateText(results, "No Results Text", "No matching offices");
            Stretch(noResults.rectTransform, 40f, 40f, 40f, 40f);
            StyleText(noResults, Body, LabelSecondary, false);
            noResults.gameObject.SetActive(false);

            // Lay out and order the whole sheet (also gives existing controls their heights)
            RestyleSearchSheet(so);

            // --- Arrival card (child of the canvas root, drawn on top)
            Transform canvasRoot = navUi.transform;
            BuildArrivalCard(canvasRoot, out GameObject arrivalPanel, out TMP_Text arrivalTitle,
                out TMP_Text arrivalDetail, out Button arrivalOk);

            // --- Wire UserNavigationUI
            Undo.RecordObject(navUi, "Wire UserNavigationUI");
            so.Update();
            SetRef(so, "searchInputField", input);
            SetRef(so, "categoryTabContainer", tabs);
            SetRef(so, "categoryTabTemplate", tabButton);
            SetRef(so, "resultsContent", list);
            SetRef(so, "resultItemTemplate", rowTemplate.GetComponent<Button>());
            SetRef(so, "noResultsText", noResults);
            SetColor(so, "tabSelectedColor", BsuGreen);
            SetColor(so, "tabSelectedTextColor", Color.white);
            SetColor(so, "tabNormalColor", FillGray);
            SetColor(so, "tabNormalTextColor", LabelPrimary);
            SetRef(so, "arrivalPanel", arrivalPanel);
            SetRef(so, "arrivalTitleText", arrivalTitle);
            SetRef(so, "arrivalDetailText", arrivalDetail);
            SetRef(so, "arrivalCloseButton", arrivalOk);
            so.ApplyModifiedProperties();

            return true;
        }

        /// <summary>
        /// Category Scroller (ScrollRect, horizontal) > Category Tabs (content, HLayout sized to chips) > Tab Template.
        /// Reuses an existing "Category Tabs" object so UserNavigationUI's reference stays valid.
        /// </summary>
        private static void BuildCategoryChips(Transform content, out RectTransform tabs, out Button tabButton)
        {
            RectTransform scroller = GetOrCreate(content, "Category Scroller");
            Layout(scroller.gameObject, preferredHeight: 76f, minHeight: 76f);
            Image hit = StyleImage(scroller.gameObject, new Color(1f, 1f, 1f, 0f), 0f);
            hit.raycastTarget = true; // lets drags in the gaps between chips still scroll
            Ensure<RectMask2D>(scroller.gameObject);

            Transform existing = FindDeep(content, "Category Tabs");
            tabs = existing != null ? (RectTransform)existing : GetOrCreate(scroller, "Category Tabs");
            Reparent(tabs, scroller);
            Undo.RecordObject(tabs, "Layout");
            tabs.anchorMin = new Vector2(0f, 0f);
            tabs.anchorMax = new Vector2(0f, 1f);
            tabs.pivot = new Vector2(0f, 0.5f);
            tabs.anchoredPosition = Vector2.zero;
            tabs.sizeDelta = Vector2.zero;

            // The old segmented-control background and layout element are no longer wanted
            Image oldBg = tabs.GetComponent<Image>();
            if (oldBg != null) Undo.DestroyObjectImmediate(oldBg);
            LayoutElement oldLe = tabs.GetComponent<LayoutElement>();
            if (oldLe != null) Undo.DestroyObjectImmediate(oldLe);

            HorizontalLayoutGroup row = Ensure<HorizontalLayoutGroup>(tabs.gameObject);
            row.padding = new RectOffset(0, 0, 0, 0);
            row.spacing = 14f;
            row.childAlignment = TextAnchor.MiddleLeft;
            row.childControlWidth = true;
            row.childControlHeight = true;
            row.childForceExpandWidth = false;
            row.childForceExpandHeight = true;
            ContentSizeFitter fit = Ensure<ContentSizeFitter>(tabs.gameObject);
            fit.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
            fit.verticalFit = ContentSizeFitter.FitMode.Unconstrained;

            ScrollRect scroll = Ensure<ScrollRect>(scroller.gameObject);
            scroll.viewport = scroller;
            scroll.content = tabs;
            scroll.horizontal = true;
            scroll.vertical = false;
            scroll.movementType = ScrollRect.MovementType.Elastic;
            scroll.scrollSensitivity = 30f;

            RectTransform template = GetOrCreate(tabs, "Tab Template");
            Image chipBg = StyleImage(template.gameObject, FillGray, 38f);
            tabButton = Ensure<Button>(template.gameObject);
            StyleButton(tabButton, chipBg);
            Layout(template.gameObject); // clear any old fixed/flexible sizes: width comes from the label
            HorizontalLayoutGroup chip = Ensure<HorizontalLayoutGroup>(template.gameObject);
            chip.padding = new RectOffset(32, 32, 0, 0);
            chip.spacing = 0f;
            chip.childAlignment = TextAnchor.MiddleCenter;
            chip.childControlWidth = true;
            chip.childControlHeight = true;
            chip.childForceExpandWidth = false;
            chip.childForceExpandHeight = true;

            TextMeshProUGUI label = CreateText(template, "Label", "Tab");
            StyleText(label, 32f, LabelPrimary, false, HorizontalAlignmentOptions.Center, VerticalAlignmentOptions.Middle, false);
            label.enableAutoSizing = false;
            label.overflowMode = TextOverflowModes.Overflow;

            template.gameObject.SetActive(false);
        }

        private static RectTransform BuildResultRowTemplate(Transform list)
        {
            RectTransform row = GetOrCreate(list, "Result Template");
            Image rowBg = StyleImage(row.gameObject, Color.white, 0f);
            Button rowButton = Ensure<Button>(row.gameObject);
            StyleButton(rowButton, rowBg);
            Layout(row.gameObject, preferredHeight: 124f, minHeight: 124f);
            VerticalLayoutGroup rowLayout = VStack(row.gameObject, new RectOffset(40, 96, 18, 18), 4f, TextAnchor.MiddleLeft);
            rowLayout.childForceExpandHeight = false;

            TextMeshProUGUI title = CreateText(row, "Title", "Office name");
            StyleText(title, Body, LabelPrimary, false, HorizontalAlignmentOptions.Left, VerticalAlignmentOptions.Middle, false);

            TextMeshProUGUI subtitle = CreateText(row, "Subtitle", "Building · Floor");
            StyleText(subtitle, Caption, LabelSecondary, false, HorizontalAlignmentOptions.Left, VerticalAlignmentOptions.Middle, false);

            // Title must be the first text and Subtitle the second (UserNavigationUI relies on this order)
            Undo.SetSiblingIndex(title.transform, 0, "Order");
            Undo.SetSiblingIndex(subtitle.transform, 1, "Order");

            RectTransform chev = GetOrCreate(row, "Chevron");
            Image chevImg = Ensure<Image>(chev.gameObject);
            chevImg.sprite = chevron;
            chevImg.color = LabelTertiary;
            chevImg.raycastTarget = false;
            chevImg.preserveAspect = true;
            Layout(chev.gameObject, ignore: true);
            Place(chev, new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-40f, 0f), new Vector2(18f, 30f));

            RectTransform sep = GetOrCreate(row, "Separator");
            Image sepImg = Ensure<Image>(sep.gameObject);
            sepImg.sprite = null;
            sepImg.color = Separator;
            sepImg.raycastTarget = false;
            Layout(sep.gameObject, ignore: true);
            Undo.RecordObject(sep, "Layout");
            sep.anchorMin = new Vector2(0f, 0f);
            sep.anchorMax = new Vector2(1f, 0f);
            sep.pivot = new Vector2(0.5f, 0f);
            sep.offsetMin = new Vector2(40f, 0f);
            sep.offsetMax = new Vector2(0f, 2f);

            row.gameObject.SetActive(false);
            return row;
        }

        private static void BuildArrivalCard(Transform canvasRoot, out GameObject panel, out TMP_Text title,
            out TMP_Text detail, out Button ok)
        {
            RectTransform overlay = GetOrCreate(canvasRoot, "Arrival Card");
            Stretch(overlay);
            StyleImage(overlay.gameObject, new Color(0f, 0f, 0f, 0.4f), 0f).raycastTarget = true;
            Transition(overlay.gameObject, Vector2.zero, 1f, true, 0.2f);

            RectTransform card = GetOrCreate(overlay, "Card");
            Undo.RecordObject(card, "Layout");
            card.anchorMin = new Vector2(0f, 0.5f);
            card.anchorMax = new Vector2(1f, 0.5f);
            card.pivot = new Vector2(0.5f, 0.5f);
            card.offsetMin = new Vector2(96f, card.offsetMin.y);
            card.offsetMax = new Vector2(-96f, card.offsetMax.y);
            card.anchoredPosition = new Vector2(0f, 0f);
            StyleImage(card.gameObject, SheetWhite, 36f);
            VStack(card.gameObject, new RectOffset(48, 48, 48, 0), 18f);
            ContentSizeFitter cardFit = Ensure<ContentSizeFitter>(card.gameObject);
            cardFit.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            cardFit.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            Transition(card.gameObject, Vector2.zero, 1.08f, false, 0.3f);

            RectTransform badgeRow = GetOrCreate(card, "Badge");
            Layout(badgeRow.gameObject, preferredHeight: 120f);
            RectTransform circle = GetOrCreate(badgeRow, "Circle");
            StyleImage(circle.gameObject, BsuGreen, 56f).raycastTarget = false;
            Place(circle, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(112f, 112f));
            RectTransform check = GetOrCreate(circle, "Check");
            Image checkImg = Ensure<Image>(check.gameObject);
            checkImg.sprite = checkIcon;
            checkImg.color = Color.white;
            checkImg.raycastTarget = false;
            Place(check, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(72f, 72f));

            TextMeshProUGUI titleText = CreateText(card, "Title", "You've arrived!");
            StyleText(titleText, Title, LabelPrimary, true);
            Layout(titleText.gameObject, minHeight: 56f);

            TextMeshProUGUI detailText = CreateText(card, "Detail", "Destination details");
            StyleText(detailText, Callout, LabelSecondary, false);
            Layout(detailText.gameObject, minHeight: 40f);

            RectTransform sep = GetOrCreate(card, "Separator");
            Image sepImg = Ensure<Image>(sep.gameObject);
            sepImg.sprite = null;
            sepImg.color = Separator;
            sepImg.raycastTarget = false;
            Layout(sep.gameObject, preferredHeight: 2f, minHeight: 2f);

            RectTransform okRt = GetOrCreate(card, "OK Button");
            Button okButton = Ensure<Button>(okRt.gameObject);
            Layout(okRt.gameObject, preferredHeight: 112f, minHeight: 112f);
            CreateText(okRt, "Label", "OK");
            TextButton(okButton, BsuGreen, Headline);

            panel = overlay.gameObject;
            title = titleText;
            detail = detailText;
            ok = okButton;

            Undo.SetSiblingIndex(overlay, canvasRoot.childCount - 1, "Order");
            overlay.gameObject.SetActive(false);
        }

        /// <summary>Creates (or returns) the vertical layout container inside the search sheet and moves the sheet's children into it.</summary>
        private static RectTransform SheetContent(Transform searchPanel)
        {
            RectTransform content = GetOrCreate(searchPanel, "Sheet Content");
            Stretch(content);
            VStack(content.gameObject, new RectOffset(48, 48, 20, 120), 20f);

            List<Transform> toMove = new List<Transform>();
            foreach (Transform child in searchPanel)
                if (child != content) toMove.Add(child);
            foreach (Transform child in toMove)
                Reparent(child, content);

            // Grab handle
            RectTransform grabRow = GetOrCreate(content, "Grabber");
            Layout(grabRow.gameObject, preferredHeight: 14f, minHeight: 14f);
            RectTransform grab = GetOrCreate(grabRow, "Handle");
            StyleImage(grab.gameObject, Hex("C7C7CC"), 5f).raycastTarget = false;
            Place(grab, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(80f, 10f));

            return content;
        }

        private static void OrderSheet(Transform content)
        {
            string[] order =
            {
                "Grabber", "Panel Title", "Panel Subtitle", "Status Chip", "Search Field",
                "Category Scroller", "Destination Dropdown", "Results", "Start Nav Button",
                "Status Feedback Text", "Rescan Button"
            };
            int index = 0;
            foreach (string name in order)
            {
                Transform t = content.Find(name);
                if (t == null) continue;
                Undo.SetSiblingIndex(t, index++, "Order");
            }
        }

        // ------------------------------------------------------------------ 3. Visitor screens

        private static bool RestyleVisitorScreens()
        {
            UserNavigationUI navUi = FindNavUi();
            if (navUi == null) return false;

            SerializedObject so = new SerializedObject(navUi);
            SetCanvasScaler(navUi.transform);

            RestyleStart(so);
            RestyleScanPrompt(so);
            RestyleSearchSheet(so);
            RestyleActiveNav(so);

            Transform toggle = navUi.transform.Find("Toggle Admin Button");
            if (toggle != null)
            {
                Button tb = toggle.GetComponent<Button>();
                FilledButton(tb, new Color(0f, 0f, 0f, 0.55f), 36f, Color.white, Caption);
                Place((RectTransform)toggle, new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-32f, -32f), new Vector2(170f, 72f));
                SafeOffset(toggle.gameObject);
            }

            // Arrival card may not exist yet if command 2 was not run
            Transform arrival = navUi.transform.Find("Arrival Card");
            if (arrival != null)
                Undo.SetSiblingIndex(arrival, navUi.transform.childCount - 1, "Order");
            if (toggle != null)
                Undo.SetSiblingIndex(toggle, navUi.transform.childCount - 1, "Order");

            return true;
        }

        private static void RestyleStart(SerializedObject so)
        {
            GameObject start = RefGo(so, "startPanel");
            if (start == null) return;

            Stretch((RectTransform)start.transform);
            StyleImage(start, Color.white, 0f);
            Transition(start, Vector2.zero, 1f, true, 0.25f);

            RectTransform safe = SafeContainer(start.transform);
            List<Transform> toMove = new List<Transform>();
            foreach (Transform child in start.transform)
                if (child != safe) toMove.Add(child);
            foreach (Transform child in toMove)
                Reparent(child, safe);

            // Top to bottom: logo, "WELCOME TO", title, subtitle, How-it-works card ... hint, Scan button
            Transform logo = safe.Find("SchoolLogo");
            if (logo != null)
            {
                Place((RectTransform)logo, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -110f), new Vector2(240f, 240f));
                Image li = logo.GetComponent<Image>();
                // Raycast stays on: long-pressing the logo opens the hidden Admin access
                if (li != null) { Undo.RecordObject(li, "Logo"); li.preserveAspect = true; li.raycastTarget = true; }
            }

            TextMeshProUGUI welcome = CreateText(safe, "Welcome Caption", "WELCOME TO");
            TopBand(welcome.rectTransform, 384f, 40f, 64f, 64f);
            StyleText(welcome, Caption, LabelSecondary, true, HorizontalAlignmentOptions.Center, VerticalAlignmentOptions.Middle, false);
            welcome.characterSpacing = 8f;

            TMP_Text title = safe.Find("Title")?.GetComponent<TMP_Text>();
            if (title != null)
            {
                TopBand(title.rectTransform, 428f, 150f, 64f, 64f);
                StyleText(title, LargeTitle, LabelPrimary, true);
                AutoSize(title, 40f, LargeTitle);
                SetText(title, "Benguet State University");
            }

            TMP_Text subtitle = safe.Find("Text")?.GetComponent<TMP_Text>();
            if (subtitle != null)
            {
                TopBand(subtitle.rectTransform, 584f, 48f, 64f, 64f);
                StyleText(subtitle, Callout, LabelSecondary, false);
                SetText(subtitle, "AR directions to offices and facilities on campus");
            }

            BuildHowItWorks(safe);

            TMP_Text message = safe.Find("WelcomeMessage")?.GetComponent<TMP_Text>();
            if (message != null)
            {
                BottomBand(message.rectTransform, 280f, 64f, 72f, 72f);
                StyleText(message, Callout, LabelSecondary, false);
                SetText(message, "No mobile data needed. The app works offline.");
            }

            Button begin = Ref<Button>(so, "beginButton");
            if (begin != null)
            {
                if (begin.transform.parent != safe) Reparent(begin.transform, safe);
                BottomBand((RectTransform)begin.transform, 140f, 116f, 64f, 64f);
                FilledButton(begin, BsuGreen, 58f, Color.white, Headline);
                TMP_Text label = begin.GetComponentInChildren<TMP_Text>(true);
                float textWidth = 220f;
                if (label != null)
                {
                    SetText(label, "Scan QR Code");
                    // Icon + label are centred as one group: shift the label right by half the icon + gap
                    Stretch(label.rectTransform, 24f + 40f, 0f, 24f - 40f, 0f);
                    textWidth = Mathf.Max(120f, label.GetPreferredValues("Scan QR Code").x);
                }
                Transform qr = begin.transform.Find("qrcodescanner");
                if (qr != null)
                {
                    Place((RectTransform)qr, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                        new Vector2(40f - textWidth * 0.5f - 44f, 0f), new Vector2(52f, 52f));
                    Image qi = qr.GetComponent<Image>();
                    if (qi != null) { Undo.RecordObject(qi, "Icon"); qi.color = Color.white; qi.preserveAspect = true; qi.raycastTarget = false; }
                }
            }
        }

        private static void SetText(TMP_Text t, string text)
        {
            if (t == null) return;
            Undo.RecordObject(t, "Text");
            t.text = text;
        }

        /// <summary>Grouped card with three numbered steps (iOS onboarding style).</summary>
        private static void BuildHowItWorks(Transform safe)
        {
            RectTransform card = GetOrCreate(safe, "How It Works");
            TopBand(card, 660f, 600f, 56f, 56f);
            // White card (best contrast) with a thin gray outline so it still reads as a card on the white screen
            StyleImage(card.gameObject, Color.white, 32f).raycastTarget = false;
            Outline cardOutline = Ensure<Outline>(card.gameObject);
            cardOutline.enabled = true;
            cardOutline.effectColor = Hex("D1D1D6");
            cardOutline.effectDistance = new Vector2(2f, -2f);
            cardOutline.useGraphicAlpha = true;
            VStack(card.gameObject, new RectOffset(40, 40, 36, 40), 28f, TextAnchor.UpperLeft);
            // Height follows the text (top edge stays put because the pivot is at the top)
            ContentSizeFitter cardFit = Ensure<ContentSizeFitter>(card.gameObject);
            cardFit.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            cardFit.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            TextMeshProUGUI header = CreateText(card, "Header", "HOW IT WORKS");
            StyleText(header, Caption, LabelSecondary, true, HorizontalAlignmentOptions.Left, VerticalAlignmentOptions.Middle, false);
            header.characterSpacing = 6f;
            Layout(header.gameObject, preferredHeight: 42f, minHeight: 42f);

            // Each step: short bold title + one plain-language sentence
            string[,] steps =
            {
                { "Find a QR code",
                  "Find a campus QR code near gates and building entrances. Tap Scan QR Code, hold your phone about an arm's length away, and fit the QR code inside the frame until it turns green." },
                { "Pick where to go",
                  "Type the office or building you need, or browse by category, then tap it." },
                { "Follow the arrows",
                  "Hold your phone at chest height and follow the arrows. Watch your step! Don't lock the screen, switch apps or cover the camera, or you'll need to rescan a QR code. We'll tell you when you've arrived." }
            };
            for (int i = 0; i < steps.GetLength(0); i++)
            {
                RectTransform row = GetOrCreate(card, $"Step {i + 1}");
                Layout(row.gameObject, minHeight: 64f); // height follows the text
                HorizontalLayoutGroup h = Ensure<HorizontalLayoutGroup>(row.gameObject);
                h.padding = new RectOffset(0, 0, 0, 0);
                h.spacing = 28f;
                h.childAlignment = TextAnchor.UpperLeft;
                h.childControlWidth = true;
                h.childControlHeight = true;
                h.childForceExpandWidth = false;
                h.childForceExpandHeight = false;

                RectTransform badge = GetOrCreate(row, "Number");
                StyleImage(badge.gameObject, BsuGreen, 32f).raycastTarget = false;
                LayoutElement bl = Layout(badge.gameObject, preferredHeight: 64f, minHeight: 64f);
                bl.preferredWidth = 64f;
                bl.minWidth = 64f;
                TextMeshProUGUI num = CreateText(badge, "Label", (i + 1).ToString());
                Stretch(num.rectTransform);
                StyleText(num, Headline, Color.white, true, HorizontalAlignmentOptions.Center, VerticalAlignmentOptions.Middle, false);

                // Older one-line version of this step (from a previous run): remove it
                Transform oldText = row.Find("Text");
                if (oldText != null)
                    Undo.DestroyObjectImmediate(oldText.gameObject);

                RectTransform column = GetOrCreate(row, "Column");
                VStack(column.gameObject, new RectOffset(0, 0, 4, 0), 4f, TextAnchor.UpperLeft);
                Layout(column.gameObject, flexibleWidth: 1f);

                TextMeshProUGUI stepTitle = CreateText(column, "Title", steps[i, 0]);
                StyleText(stepTitle, Body, LabelPrimary, true, HorizontalAlignmentOptions.Left, VerticalAlignmentOptions.Top, true);
                SetText(stepTitle, steps[i, 0]);

                TextMeshProUGUI stepDetail = CreateText(column, "Detail", steps[i, 1]);
                StyleText(stepDetail, 36f, LabelSecondary, false, HorizontalAlignmentOptions.Left, VerticalAlignmentOptions.Top, true);
                SetText(stepDetail, steps[i, 1]);
            }
        }

        private static void RestyleScanPrompt(SerializedObject so)
        {
            GameObject scan = RefGo(so, "scanPromptPanel");
            if (scan == null) return;

            Stretch((RectTransform)scan.transform);
            StyleImage(scan, new Color(0f, 0f, 0f, 0f), 0f);
            Transition(scan, Vector2.zero, 1f, true, 0.2f);

            const float half = 300f; // half of the 600 px scan window

            Transform overlays = scan.transform.Find("Overlays");
            if (overlays != null)
            {
                Stretch((RectTransform)overlays);
                SetOverlay(overlays.Find("Top"), new Vector2(0f, 0.5f), new Vector2(1f, 1f), new Vector2(0f, half), Vector2.zero);
                SetOverlay(overlays.Find("Bottom"), new Vector2(0f, 0f), new Vector2(1f, 0.5f), Vector2.zero, new Vector2(0f, -half));
                SetOverlay(overlays.Find("Left"), new Vector2(0f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0f, -half), new Vector2(-half, half));
                SetOverlay(overlays.Find("Right"), new Vector2(0.5f, 0.5f), new Vector2(1f, 0.5f), new Vector2(half, -half), new Vector2(0f, half));
            }

            Transform frame = scan.transform.Find("Scanner Frame");
            if (frame != null)
            {
                Place((RectTransform)frame, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(half * 2f, half * 2f));
                Corner(frame, "TL_H", new Vector2(0f, 1f), new Vector2(96f, 10f));
                Corner(frame, "TL_V", new Vector2(0f, 1f), new Vector2(10f, 96f));
                Corner(frame, "TR_H", new Vector2(1f, 1f), new Vector2(96f, 10f));
                Corner(frame, "TR_V", new Vector2(1f, 1f), new Vector2(10f, 96f));
                Corner(frame, "BL_H", new Vector2(0f, 0f), new Vector2(96f, 10f));
                Corner(frame, "BL_V", new Vector2(0f, 0f), new Vector2(10f, 96f));
                Corner(frame, "BR_H", new Vector2(1f, 0f), new Vector2(96f, 10f));
                Corner(frame, "BR_V", new Vector2(1f, 0f), new Vector2(10f, 96f));

                Transform line = frame.Find("Scanning Line");
                if (line != null)
                {
                    RectTransform lrt = (RectTransform)line;
                    Undo.RecordObject(lrt, "Layout");
                    lrt.anchorMin = new Vector2(0f, 0.5f);
                    lrt.anchorMax = new Vector2(1f, 0.5f);
                    lrt.pivot = new Vector2(0.5f, 0.5f);
                    lrt.sizeDelta = new Vector2(-48f, 6f);
                    lrt.anchoredPosition = Vector2.zero;
                    StyleImage(line.gameObject, new Color(BsuGold.r, BsuGold.g, BsuGold.b, 0.9f), 3f).raycastTarget = false;

                    MonoBehaviour anim = null;
                    foreach (MonoBehaviour mb in line.GetComponents<MonoBehaviour>())
                        if (mb != null && mb.GetType().Name == "ScanningLineAnimation") anim = mb;
                    if (anim != null)
                    {
                        SerializedObject aso = new SerializedObject(anim);
                        SerializedProperty h = aso.FindProperty("height");
                        if (h != null) { h.floatValue = half * 2f - 48f; aso.ApplyModifiedProperties(); }
                    }
                }
            }

            // Safe container for the hint, buttons. Keep it after Overlays/Frame so the hint text stays the
            // first TextMeshPro in the panel (UserNavigationUI finds the hint text that way).
            RectTransform safe = SafeContainer(scan.transform);
            Undo.SetSiblingIndex(safe, scan.transform.childCount - 1, "Order");

            Transform hint = FindDeep(scan.transform, "Scan Promp Text");
            if (hint != null)
            {
                RectTransform pill = GetOrCreate(safe, "Hint Pill");
                TopBand(pill, 120f, 168f, 64f, 64f);
                StyleImage(pill.gameObject, FrostedWhite, 40f).raycastTarget = false;
                Undo.SetSiblingIndex(pill, 0, "Order");
                Reparent(hint, pill);
                TMP_Text ht = hint.GetComponent<TMP_Text>();
                Stretch(ht.rectTransform, 40f, 16f, 40f, 16f);
                StyleText(ht, Callout, LabelPrimary, false);
                AutoSize(ht, 20f, Callout);
            }

            Transform simulate = FindDeep(scan.transform, "Simulate Scan Button");
            if (simulate != null)
            {
                Reparent(simulate, safe);
                Place((RectTransform)simulate, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 240f), new Vector2(380f, 88f));
                FilledButton(simulate.GetComponent<Button>(), new Color(0f, 0f, 0f, 0.5f), 44f, Color.white, Caption);
                Ensure<DevelopmentOnly>(simulate.gameObject); // hidden in release builds
            }

            Button cancel = Ref<Button>(so, "cancelScanButton");
            if (cancel != null)
            {
                Reparent(cancel.transform, safe);
                Place((RectTransform)cancel.transform, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 104f), new Vector2(380f, 104f));
                FilledButton(cancel, FrostedWhite, 52f, LabelPrimary, Body);
            }
        }

        private static void SetOverlay(Transform t, Vector2 aMin, Vector2 aMax, Vector2 offMin, Vector2 offMax)
        {
            if (t == null) return;
            RectTransform rt = (RectTransform)t;
            Undo.RecordObject(rt, "Layout");
            rt.anchorMin = aMin;
            rt.anchorMax = aMax;
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.offsetMin = offMin;
            rt.offsetMax = offMax;
            StyleImage(t.gameObject, DimBlack, 0f).raycastTarget = false;
        }

        private static void Corner(Transform frame, string name, Vector2 corner, Vector2 size)
        {
            Transform t = frame.Find(name);
            if (t == null) return;
            Place((RectTransform)t, corner, corner, Vector2.zero, size);
            StyleImage(t.gameObject, Color.white, 5f).raycastTarget = false;
        }

        private static void RestyleSearchSheet(SerializedObject so)
        {
            GameObject searchPanel = RefGo(so, "searchPanel");
            if (searchPanel == null) return;

            // Parent (User Navigation Panel) stays full screen and transparent
            RectTransform userNav = searchPanel.transform.parent as RectTransform;
            if (userNav != null)
            {
                Stretch(userNav);
                StyleImage(userNav.gameObject, new Color(0f, 0f, 0f, 0f), 0f).raycastTarget = false;
            }

            // Bottom sheet covering ~80% of the screen; its bottom corners sit below the screen edge
            RectTransform sheet = (RectTransform)searchPanel.transform;
            Undo.RecordObject(sheet, "Layout");
            sheet.anchorMin = new Vector2(0f, 0f);
            sheet.anchorMax = new Vector2(1f, 0.8f);
            sheet.pivot = new Vector2(0.5f, 0.5f);
            sheet.offsetMin = new Vector2(0f, -48f);
            sheet.offsetMax = Vector2.zero;
            StyleImage(searchPanel, SheetWhite, 44f);
            Transition(searchPanel, new Vector2(0f, -260f), 1f, true, 0.32f);

            RectTransform content = SheetContent(searchPanel.transform);

            TMP_Text title = content.Find("Panel Title")?.GetComponent<TMP_Text>();
            if (title != null)
            {
                StyleText(title, LargeTitle, LabelPrimary, true, HorizontalAlignmentOptions.Left);
                Layout(title.gameObject, preferredHeight: 72f, minHeight: 72f);
                SetText(title, "Where to?");
            }

            TMP_Text subtitle = content.Find("Panel Subtitle")?.GetComponent<TMP_Text>();
            if (subtitle != null)
            {
                StyleText(subtitle, Callout, LabelSecondary, false, HorizontalAlignmentOptions.Left);
                Layout(subtitle.gameObject, minHeight: 40f);
                SetText(subtitle, "Choose an office or facility");
            }

            // Alignment status as a rounded chip ("Waiting for alignment...", "Location Verified: ...")
            TMP_Text anchorStatus = Ref<TMP_Text>(so, "anchorStatusText");
            if (anchorStatus != null)
            {
                RectTransform chip = GetOrCreate(content, "Status Chip");
                StyleImage(chip.gameObject, FillGray, 22f).raycastTarget = false;
                Layout(chip.gameObject, preferredHeight: 64f, minHeight: 64f);
                Reparent(anchorStatus.transform, chip);
                Layout(anchorStatus.gameObject, ignore: true);
                Stretch(anchorStatus.rectTransform, 28f, 6f, 28f, 6f);
                StyleText(anchorStatus, Caption, LabelPrimary, true, HorizontalAlignmentOptions.Left, VerticalAlignmentOptions.Middle, false);
                AutoSize(anchorStatus, 18f, Caption);
            }

            // Category chips (converts an older segmented control if present)
            if (FindDeep(content, "Category Tabs") != null)
                BuildCategoryChips(content, out _, out _);

            TMP_Dropdown dropdown = Ref<TMP_Dropdown>(so, "destinationDropdown");
            if (dropdown != null)
            {
                StyleImage(dropdown.gameObject, FillGray, 22f);
                Layout(dropdown.gameObject, preferredHeight: 100f);
                if (dropdown.captionText != null)
                    StyleText(dropdown.captionText, Body, LabelPrimary, false, HorizontalAlignmentOptions.Left);
            }

            Button startNav = Ref<Button>(so, "startNavButton");
            if (startNav != null)
            {
                FilledButton(startNav, BsuGreen, 54f, Color.white, Headline);
                Layout(startNav.gameObject, preferredHeight: 108f);
            }

            TMP_Text status = Ref<TMP_Text>(so, "statusFeedbackText");
            if (status != null)
            {
                StyleText(status, Caption, LabelSecondary, false);
                Layout(status.gameObject, minHeight: 36f);
                SetText(status, ""); // clear Unity's "New Text" placeholder
            }

            Transform rescan = content.Find("Rescan Button");
            if (rescan != null)
            {
                TextButton(rescan.GetComponent<Button>(), BsuGreen, Callout);
                Layout(rescan.gameObject, preferredHeight: 88f);
                SetText(rescan.GetComponentInChildren<TMP_Text>(true), "Scan Another QR Code"); // no missing-glyph arrow
            }

            OrderSheet(content);
        }

        // Navigation banner layout (canvas units, measured down from the card's top edge)
        private const float NavCardHeight = 284f;
        private const float NavPad = 32f;
        private const float NavTextLeft = 164f;   // right of the pin badge
        private const float NavTextRight = 210f;  // left of the End button
        // The pin and End button are centred on the card's height, nudged up so they sit centred above the
        // progress bar. They follow the card when it shrinks (no info chips).
        private const float NavSideItemsLift = 20f;

        private static void RestyleActiveNav(SerializedObject so)
        {
            GameObject nav = RefGo(so, "activeNavPanel");
            if (nav == null) return;

            // Floating card at the top in BSU green: pin badge, distance, "to <destination>",
            // info chips (hours, building/floor/room), End button and a progress bar.
            RectTransform card = (RectTransform)nav.transform;
            Undo.RecordObject(card, "Layout");
            card.anchorMin = new Vector2(0f, 1f);
            card.anchorMax = new Vector2(1f, 1f);
            card.pivot = new Vector2(0.5f, 1f);
            card.offsetMin = new Vector2(24f, -24f - NavCardHeight);
            card.offsetMax = new Vector2(-24f, -24f);
            StyleImage(nav, BsuGreen, 40f);
            SafeOffset(nav);
            Transition(nav, Vector2.zero, 0.96f, true, 0.28f);

            // Gold pin badge
            RectTransform badge = GetOrCreate(nav.transform, "Pin Badge");
            Place(badge, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(NavPad, NavSideItemsLift), new Vector2(104f, 104f));
            StyleImage(badge.gameObject, BsuGold, 52f).raycastTarget = false;
            RectTransform pin = GetOrCreate(badge, "Icon");
            Place(pin, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(60f, 60f));
            StyleIcon(pin.gameObject, pinIcon, BsuGreen);

            TMP_Text distance = Ref<TMP_Text>(so, "distanceText");
            if (distance != null)
            {
                TopBand(distance.rectTransform, 20f, 84f, NavTextLeft, NavTextRight);
                StyleText(distance, 68f, Color.white, true, HorizontalAlignmentOptions.Left, VerticalAlignmentOptions.Middle, false);
                SetText(distance, "");
            }

            TMP_Text dest = Ref<TMP_Text>(so, "destinationNameText");
            if (dest != null)
            {
                TopBand(dest.rectTransform, 104f, 48f, NavTextLeft, NavTextRight);
                StyleText(dest, Callout, Color.white, false, HorizontalAlignmentOptions.Left, VerticalAlignmentOptions.Middle, false);
                SetText(dest, "");
            }

            // Info chips replace the old wrapped office-hours line
            RectTransform row = GetOrCreate(nav.transform, "Info Row");
            TopBand(row, 168f, 56f, NavPad, NavPad);
            HorizontalLayoutGroup h = Ensure<HorizontalLayoutGroup>(row.gameObject);
            h.padding = new RectOffset(0, 0, 0, 0);
            h.spacing = 14f;
            h.childAlignment = TextAnchor.MiddleLeft;
            h.childControlWidth = true;
            h.childControlHeight = true;
            h.childForceExpandWidth = false;
            h.childForceExpandHeight = true;
            NavChip(row, "Hours Chip", clockIcon);
            NavChip(row, "Place Chip", buildingIcon);

            GameObject hoursPanel = RefGo(so, "officeHoursPanel");
            if (hoursPanel != null && hoursPanel != nav)
            {
                Undo.RecordObject(hoursPanel, "Hide");
                hoursPanel.SetActive(false);
            }
            TMP_Text hours = Ref<TMP_Text>(so, "officeHoursText");
            if (hours != null)
            {
                Undo.RecordObject(hours, "Text");
                hours.text = "";
            }

            // Progress bar: gold fill on a faint white track (the fill's width is set at runtime)
            RectTransform track = GetOrCreate(nav.transform, "Progress Track");
            TopBand(track, 248f, 8f, NavPad, NavPad);
            StyleImage(track.gameObject, new Color(1f, 1f, 1f, 0.22f), 4f).raycastTarget = false;
            RectTransform fill = GetOrCreate(track, "Progress Fill");
            Undo.RecordObject(fill, "Layout");
            fill.anchorMin = Vector2.zero;
            fill.anchorMax = new Vector2(0f, 1f);
            fill.pivot = new Vector2(0f, 0.5f);
            fill.offsetMin = Vector2.zero;
            fill.offsetMax = Vector2.zero;
            fill.localScale = Vector3.one;
            StyleImage(fill.gameObject, BsuGold, 4f).raycastTarget = false;

            // White "End" pill replaces the round X (same button, same OnClick)
            Button cancel = Ref<Button>(so, "cancelNavButton");
            if (cancel != null)
            {
                Place((RectTransform)cancel.transform, new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-NavPad, NavSideItemsLift), new Vector2(150f, 76f));
                foreach (Transform child in cancel.transform)
                {
                    if (child.name == "End Label") continue;
                    Undo.RecordObject(child.gameObject, "Hide");
                    child.gameObject.SetActive(false);
                }
                Image bg = StyleImage(cancel.gameObject, Color.white, 38f);
                bg.material = null;
                bg.raycastTarget = true;
                DisableEffects(cancel.gameObject);
                StyleButton(cancel, bg);

                TextMeshProUGUI label = CreateText(cancel.transform, "End Label", "End");
                Undo.RecordObject(label.gameObject, "Show");
                label.gameObject.SetActive(true);
                Stretch(label.rectTransform);
                StyleText(label, Headline, BsuGreen, true, HorizontalAlignmentOptions.Center, VerticalAlignmentOptions.Middle, false);
                SetText(label, "End");
            }
        }

        /// <summary>Rounded see-through chip with an icon and a one-line label (filled in at runtime).</summary>
        private static void NavChip(Transform row, string name, Sprite iconSprite)
        {
            RectTransform chip = GetOrCreate(row, name);
            StyleImage(chip.gameObject, new Color(1f, 1f, 1f, 0.16f), 28f).raycastTarget = false;
            HorizontalLayoutGroup h = Ensure<HorizontalLayoutGroup>(chip.gameObject);
            h.padding = new RectOffset(18, 22, 0, 0);
            h.spacing = 10f;
            h.childAlignment = TextAnchor.MiddleLeft;
            h.childControlWidth = true;
            h.childControlHeight = true;
            h.childForceExpandWidth = false;
            h.childForceExpandHeight = false;

            RectTransform icon = GetOrCreate(chip, "Icon");
            StyleIcon(icon.gameObject, iconSprite, Color.white);
            LayoutElement il = Ensure<LayoutElement>(icon.gameObject);
            il.minWidth = il.preferredWidth = 30f;
            il.minHeight = il.preferredHeight = 30f;
            il.flexibleWidth = 0f;

            TextMeshProUGUI label = CreateText(chip, "Label", "");
            StyleText(label, Caption, Color.white, false, HorizontalAlignmentOptions.Left, VerticalAlignmentOptions.Middle, false);
            SetText(label, "");
        }

        private static Image StyleIcon(GameObject go, Sprite sprite, Color color)
        {
            Image img = Ensure<Image>(go);
            img.sprite = sprite;
            img.type = Image.Type.Simple;
            img.preserveAspect = true;
            img.color = color;
            img.raycastTarget = false;
            return img;
        }

        // ------------------------------------------------------------------ 4. Admin panel (dark)

        private static bool RestyleAdminPanel()
        {
            AdminUIController admin = Object.FindFirstObjectByType<AdminUIController>(FindObjectsInactive.Include);
            if (admin == null)
            {
                EditorUtility.DisplayDialog("Campus Nav", "No AdminUIController found in the open scene.", "OK");
                return false;
            }

            SerializedObject so = new SerializedObject(admin);
            GameObject panel = RefGo(so, "adminPanel");
            if (panel == null) panel = admin.gameObject;

            // Dark bottom sheet (~72% of the screen) so the camera stays visible above it,
            // which is needed to aim at a QR sign while recording an anchor.
            RectTransform sheet = (RectTransform)panel.transform;
            Undo.RecordObject(sheet, "Layout");
            sheet.anchorMin = new Vector2(0f, 0f);
            sheet.anchorMax = new Vector2(1f, 0.72f);
            sheet.pivot = new Vector2(0.5f, 0.5f);
            sheet.offsetMin = new Vector2(0f, -48f); // rounded bottom corners sit below the screen edge
            sheet.offsetMax = Vector2.zero;
            sheet.localScale = Vector3.one;
            StyleImage(panel, DarkBackground, 44f);
            Transition(panel, new Vector2(0f, -220f), 1f, true, 0.3f);

            // The "Safe" container no longer needs screen safe-area math (the sheet is not full screen)
            RectTransform safe = GetOrCreate(panel.transform, "Safe");
            SafeAreaFitter oldFitter = safe.GetComponent<SafeAreaFitter>();
            if (oldFitter != null) Undo.DestroyObjectImmediate(oldFitter);
            Stretch(safe);

            RectTransform content = GetOrCreate(safe, "Content");
            Stretch(content);
            VStack(content.gameObject, new RectOffset(40, 40, 16, 112), 16f);

            RectTransform grabRow = GetOrCreate(content, "Grabber");
            Layout(grabRow.gameObject, preferredHeight: 14f, minHeight: 14f);
            RectTransform grab = GetOrCreate(grabRow, "Handle");
            StyleImage(grab.gameObject, new Color(1f, 1f, 1f, 0.3f), 5f).raycastTarget = false;
            Place(grab, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(80f, 10f));

            // Header row: "Map Recorder" + Lock (closes Admin and requires the logo hold + PIN again)
            RectTransform headerRow = GetOrCreate(content, "Header Row");
            Layout(headerRow.gameObject, preferredHeight: 64f, minHeight: 64f);
            HorizontalLayoutGroup headerLayout = Ensure<HorizontalLayoutGroup>(headerRow.gameObject);
            headerLayout.padding = new RectOffset(0, 0, 0, 0);
            headerLayout.spacing = 16f;
            headerLayout.childAlignment = TextAnchor.MiddleLeft;
            headerLayout.childControlWidth = true;
            headerLayout.childControlHeight = true;
            headerLayout.childForceExpandWidth = false;
            headerLayout.childForceExpandHeight = true;

            Transform existingHeader = FindDeep(content, "Header");
            TextMeshProUGUI header = existingHeader != null ? existingHeader.GetComponent<TextMeshProUGUI>() : null;
            if (header == null)
                header = CreateText(headerRow, "Header", "Map Recorder");
            Reparent(header.transform, headerRow);
            StyleText(header, Title, Color.white, true, HorizontalAlignmentOptions.Left);
            Layout(header.gameObject, flexibleWidth: 1f);

            RectTransform lockRt = GetOrCreate(headerRow, "Lock Button");
            Button lockButton = Ensure<Button>(lockRt.gameObject);
            LayoutElement lockLayout = Layout(lockRt.gameObject);
            lockLayout.preferredWidth = 150f;
            lockLayout.minWidth = 150f;
            CreateText(lockRt, "Label", "Lock");
            TextButton(lockButton, new Color(1f, 1f, 1f, 0.9f), Callout);
            Undo.SetSiblingIndex(lockRt, headerRow.childCount - 1, "Order");

            so.Update();
            SetRef(so, "lockButton", lockButton);
            so.ApplyModifiedProperties();

            // Stats card
            RectTransform statsCard = GetOrCreate(content, "Stats Card");
            StyleImage(statsCard.gameObject, DarkCard, 26f).raycastTarget = false;
            Layout(statsCard.gameObject, preferredHeight: 140f, minHeight: 140f);
            TMP_Text stats = Ref<TMP_Text>(so, "statsText");
            if (stats != null)
            {
                Reparent(stats.transform, statsCard);
                Stretch(stats.rectTransform, 32f, 20f, 32f, 20f);
                StyleText(stats, Caption, Color.white, false, HorizontalAlignmentOptions.Left);
                AutoSize(stats, 18f, Callout);
            }

            // Name field
            TMP_InputField input = Ref<TMP_InputField>(so, "destinationInputField");
            if (input != null)
            {
                Reparent(input.transform, content);
                StyleImage(input.gameObject, DarkTile, 22f);
                Layout(input.gameObject, preferredHeight: 104f, minHeight: 104f);
                if (input.textComponent != null)
                    StyleText(input.textComponent, Body, Color.white, false, HorizontalAlignmentOptions.Left, VerticalAlignmentOptions.Middle, false);
                if (input.placeholder is TMP_Text ph)
                {
                    StyleText(ph, Body, DarkLabelSecondary, false, HorizontalAlignmentOptions.Left, VerticalAlignmentOptions.Middle, false);
                    Undo.RecordObject(ph, "Text");
                    ph.text = "Landmark / office name";
                }
                if (input.textViewport != null)
                    Stretch(input.textViewport, 32f, 8f, 32f, 8f);
                Undo.RecordObject(input, "Input");
                input.caretColor = Color.white;
                input.customCaretColor = true;
                if (fontRegular != null) input.fontAsset = fontRegular;
            }

            // Primary action
            Button record = Ref<Button>(so, "recordButton");
            if (record != null)
            {
                Reparent(record.transform, content);
                FilledButton(record, BsuGreen, 28f, Color.white, Headline);
                Layout(record.gameObject, preferredHeight: 112f, minHeight: 112f);
            }

            Transform panelRoot = panel.transform;
            Button qrAnchor = FindDeep(panelRoot, "Record QR Anchor Button")?.GetComponent<Button>();
            Button bypassQr = FindDeep(panelRoot, "Bypass QR Button")?.GetComponent<Button>();

            TileRow(content, "Row Mark", Ref<Button>(so, "markDestinationButton"), qrAnchor);
            TileRow(content, "Row Link", Ref<Button>(so, "linkJunctionButton"), Ref<Button>(so, "joinPathButton"));

            TextMeshProUGUI testing = CreateText(content, "Testing Caption", "TESTING");
            StyleText(testing, Caption, DarkLabelSecondary, false, HorizontalAlignmentOptions.Left);
            Layout(testing.gameObject, preferredHeight: 36f, minHeight: 36f);

            // "Skip to Destinations" duplicated "Go to Destinations" and left Admin open on top of the list.
            // Hidden (not deleted) so UserNavigationUI's reference to it stays valid.
            if (bypassQr != null)
            {
                Undo.RecordObject(bypassQr.gameObject, "Hide Skip Button");
                bypassQr.gameObject.SetActive(false);
            }
            TileRow(content, "Row Bypass", Ref<Button>(so, "bypassDestinationButton"), null);

            RectTransform spacer = GetOrCreate(content, "Spacer");
            Layout(spacer.gameObject, flexibleHeight: 1f);

            Button clear = Ref<Button>(so, "clearMapButton");
            if (clear != null)
            {
                Reparent(clear.transform, content);
                FilledButton(clear, DarkTile, 28f, Destructive, Body);
                Layout(clear.gameObject, preferredHeight: 96f, minHeight: 96f);
            }

            // Final order
            string[] order =
            {
                "Grabber", "Header Row", "Stats Card", input != null ? input.name : null, record != null ? record.name : null,
                "Row Mark", "Row Link", "Testing Caption", "Row Bypass", "Spacer", clear != null ? clear.name : null
            };
            int index = 0;
            foreach (string name in order)
            {
                if (string.IsNullOrEmpty(name)) continue;
                Transform t = content.Find(name);
                if (t != null) Undo.SetSiblingIndex(t, index++, "Order");
            }

            Undo.SetSiblingIndex(safe, panel.transform.childCount - 1, "Order");
            return true;
        }

        private static void TileRow(Transform content, string rowName, Button a, Button b)
        {
            RectTransform row = GetOrCreate(content, rowName);
            Layout(row.gameObject, preferredHeight: 108f, minHeight: 108f);
            HStack(row.gameObject, new RectOffset(0, 0, 0, 0), 16f);

            foreach (Button button in new[] { a, b })
            {
                if (button == null) continue;
                Reparent(button.transform, row);
                FilledButton(button, DarkTile, 26f, Color.white, Callout);
                LayoutElement le = Layout(button.gameObject, flexibleWidth: 1f);
                le.preferredHeight = -1f;
                TMP_Text label = button.GetComponentInChildren<TMP_Text>(true);
                if (label != null)
                {
                    Stretch(label.rectTransform, 20f, 8f, 20f, 8f);
                    AutoSize(label, 18f, Callout);
                }
            }
        }

        // ------------------------------------------------------------------ 5. Hidden Admin access

        /// <summary>
        /// Long-press the BSU logo (3 s) + 4-digit PIN opens Admin. The top-right Admin button becomes "Done"
        /// and is shown only while Admin is open. Never touches the PIN value itself.
        /// </summary>
        private static bool BuildHiddenAdminAccess()
        {
            UserNavigationUI navUi = FindNavUi();
            if (navUi == null) return false;

            AdminUIController admin = Object.FindFirstObjectByType<AdminUIController>(FindObjectsInactive.Include);
            if (admin == null)
            {
                EditorUtility.DisplayDialog("Campus Nav", "No AdminUIController found in the open scene.", "OK");
                return false;
            }

            Transform canvasRoot = navUi.transform;
            SerializedObject navSo = new SerializedObject(navUi);
            GameObject start = RefGo(navSo, "startPanel");
            Transform logo = start != null ? FindDeep(start.transform, "SchoolLogo") : null;
            if (logo == null)
            {
                EditorUtility.DisplayDialog("Campus Nav", "Could not find 'SchoolLogo' in the Start panel.", "OK");
                return false;
            }

            // 1. Logo: touchable, with the long-press trigger
            Image logoImage = logo.GetComponent<Image>();
            if (logoImage != null)
            {
                Undo.RecordObject(logoImage, "Logo");
                logoImage.raycastTarget = true;
            }
            LongPressTrigger trigger = Ensure<LongPressTrigger>(logo.gameObject);

            // 2. PIN prompt
            BuildPinPrompt(canvasRoot, out GameObject prompt, out RectTransform card, out TMP_InputField pinField,
                out TextMeshProUGUI message, out Button cancel);

            // 3. Controller on the canvas root (always active). The PIN field is left as you set it.
            AdminAccessController access = Ensure<AdminAccessController>(canvasRoot.gameObject);
            SerializedObject accessSo = new SerializedObject(access);
            SetRef(accessSo, "logoTrigger", trigger);
            SetRef(accessSo, "adminController", admin);
            SetRef(accessSo, "pinPrompt", prompt);
            SetRef(accessSo, "promptCard", card);
            SetRef(accessSo, "pinInput", pinField);
            SetRef(accessSo, "pinMessageText", message);
            SetRef(accessSo, "pinCancelButton", cancel);
            accessSo.ApplyModifiedProperties();

            // 4. The top-right Admin button becomes "Done", visible only while Admin is open
            Transform toggle = canvasRoot.Find("Toggle Admin Button");
            if (toggle != null)
            {
                SetText(toggle.GetComponentInChildren<TMP_Text>(true), "Done");
                Undo.RecordObject(toggle.gameObject, "Hide Admin Button");
                toggle.gameObject.SetActive(false);

                SerializedObject adminSo = new SerializedObject(admin);
                SetRef(adminSo, "adminDoneButton", toggle.GetComponent<Button>());
                adminSo.ApplyModifiedProperties();
            }

            Undo.SetSiblingIndex(prompt.transform, canvasRoot.childCount - 1, "Order");

            SerializedProperty pin = accessSo.FindProperty("adminPin");
            string pinValue = pin != null ? pin.stringValue : "";
            if (string.IsNullOrEmpty(pinValue) || pinValue.Length != 4)
            {
                EditorUtility.DisplayDialog("Campus Nav - set your Admin PIN",
                    "Hidden Admin access is ready: long-press the BSU logo for 3 seconds.\n\n" +
                    "Now set a 4-digit PIN: select the 'UI' object > AdminAccessController > Admin Pin.\n" +
                    "Until then, Admin cannot be opened.", "OK");
            }
            return true;
        }

        /// <summary>iOS-style alert card with a masked 4-digit field, placed high so the number pad doesn't cover it.</summary>
        private static void BuildPinPrompt(Transform canvasRoot, out GameObject prompt, out RectTransform card,
            out TMP_InputField pinField, out TextMeshProUGUI message, out Button cancel)
        {
            RectTransform overlay = GetOrCreate(canvasRoot, "Admin PIN Prompt");
            Stretch(overlay);
            StyleImage(overlay.gameObject, new Color(0f, 0f, 0f, 0.45f), 0f).raycastTarget = true;
            Transition(overlay.gameObject, Vector2.zero, 1f, true, 0.2f);

            card = GetOrCreate(overlay, "Card");
            Undo.RecordObject(card, "Layout");
            card.anchorMin = new Vector2(0f, 0.68f);
            card.anchorMax = new Vector2(1f, 0.68f);
            card.pivot = new Vector2(0.5f, 0.5f);
            card.offsetMin = new Vector2(96f, card.offsetMin.y);
            card.offsetMax = new Vector2(-96f, card.offsetMax.y);
            card.anchoredPosition = Vector2.zero;
            StyleImage(card.gameObject, SheetWhite, 36f);
            VStack(card.gameObject, new RectOffset(48, 48, 48, 0), 18f);
            ContentSizeFitter cardFit = Ensure<ContentSizeFitter>(card.gameObject);
            cardFit.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            cardFit.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            Transition(card.gameObject, Vector2.zero, 1.08f, false, 0.3f);

            TextMeshProUGUI title = CreateText(card, "Title", "Admin Access");
            StyleText(title, Title, LabelPrimary, true);
            Layout(title.gameObject, minHeight: 56f);

            TextMeshProUGUI subtitle = CreateText(card, "Subtitle", "Enter the 4-digit PIN");
            StyleText(subtitle, Callout, LabelSecondary, false);
            Layout(subtitle.gameObject, minHeight: 40f);

            // Masked number field
            RectTransform field = GetOrCreate(card, "PIN Field");
            Image fieldBg = StyleImage(field.gameObject, FillGray, 22f);
            Layout(field.gameObject, preferredHeight: 112f, minHeight: 112f);

            RectTransform area = GetOrCreate(field, "Text Area");
            Stretch(area, 24f, 8f, 24f, 8f);
            Ensure<RectMask2D>(area.gameObject);

            TextMeshProUGUI placeholder = CreateText(area, "Placeholder", "•  •  •  •");
            Stretch(placeholder.rectTransform);
            StyleText(placeholder, 44f, LabelTertiary, false, HorizontalAlignmentOptions.Center, VerticalAlignmentOptions.Middle, false);

            TextMeshProUGUI text = CreateText(area, "Text", "");
            Stretch(text.rectTransform);
            StyleText(text, 48f, LabelPrimary, true, HorizontalAlignmentOptions.Center, VerticalAlignmentOptions.Middle, false);
            text.characterSpacing = 30f;
            text.raycastTarget = true;

            pinField = Ensure<TMP_InputField>(field.gameObject);
            pinField.textViewport = area;
            pinField.textComponent = text;
            pinField.placeholder = placeholder;
            pinField.targetGraphic = fieldBg;
            pinField.lineType = TMP_InputField.LineType.SingleLine;
            pinField.contentType = TMP_InputField.ContentType.Pin; // digits only, masked, number pad
            pinField.characterLimit = 4;
            pinField.asteriskChar = '•';
            pinField.shouldHideMobileInput = true;
            pinField.pointSize = 48f;
            pinField.caretColor = BsuGreen;
            pinField.customCaretColor = true;
            pinField.caretWidth = 3;
            pinField.selectionColor = new Color(BsuGreen.r, BsuGreen.g, BsuGreen.b, 0.25f);
            pinField.text = "";

            message = CreateText(card, "Message", "");
            StyleText(message, Caption, Destructive, false);
            Layout(message.gameObject, minHeight: 36f);

            RectTransform sep = GetOrCreate(card, "Separator");
            Image sepImg = Ensure<Image>(sep.gameObject);
            sepImg.sprite = null;
            sepImg.color = Separator;
            sepImg.raycastTarget = false;
            Layout(sep.gameObject, preferredHeight: 2f, minHeight: 2f);

            RectTransform cancelRt = GetOrCreate(card, "Cancel Button");
            cancel = Ensure<Button>(cancelRt.gameObject);
            Layout(cancelRt.gameObject, preferredHeight: 112f, minHeight: 112f);
            CreateText(cancelRt, "Label", "Cancel");
            TextButton(cancel, BsuGreen, Headline);

            prompt = overlay.gameObject;
            overlay.gameObject.SetActive(false);
        }

        // ------------------------------------------------------------------ Utils

        private static Color Hex(string hex)
        {
            ColorUtility.TryParseHtmlString("#" + hex, out Color c);
            return c;
        }
    }
}
