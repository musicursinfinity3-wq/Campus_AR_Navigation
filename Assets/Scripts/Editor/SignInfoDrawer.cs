using System;
using System.Collections.Generic;
using System.IO;
using CampusNavigation.Data;
using UnityEditor;
using UnityEngine;
using UnityEngine.XR.ARSubsystems;

namespace CampusNavigation.EditorTools
{
    /// <summary>
    /// Location Database > Signs: each entry shows as a foldout titled with its sign, and QR Image Name gets the
    /// same picker button as the QR sign markers (the small circle at the right). The menu lists the images in
    /// CampusImageLibrary with the sign's name from the campus map; images that already have an entry in this list
    /// are shown but can't be picked. The name can still be typed by hand.
    /// </summary>
    [CustomPropertyDrawer(typeof(SignInfo))]
    public class SignInfoDrawer : PropertyDrawer
    {
        private const string ImageLibraryPath = "Assets/Settings/CampusImageLibrary.asset";
        private const float Gap = 2f;

        public override float GetPropertyHeight(SerializedProperty property, GUIContent label)
        {
            float h = EditorGUIUtility.singleLineHeight;
            if (!property.isExpanded) return h;
            h += Gap + EditorGUIUtility.singleLineHeight; // QR Image Name
            h += Gap + EditorGUI.GetPropertyHeight(property.FindPropertyRelative(nameof(SignInfo.displayName)), true);
            h += Gap + EditorGUI.GetPropertyHeight(property.FindPropertyRelative(nameof(SignInfo.description)), true);
            return h + Gap;
        }

        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            SerializedProperty image = property.FindPropertyRelative(nameof(SignInfo.qrImageName));
            SerializedProperty display = property.FindPropertyRelative(nameof(SignInfo.displayName));
            SerializedProperty description = property.FindPropertyRelative(nameof(SignInfo.description));

            string title = !string.IsNullOrWhiteSpace(display.stringValue) ? display.stringValue
                : !string.IsNullOrWhiteSpace(image.stringValue) ? image.stringValue : "New sign";
            Rect line = new Rect(position.x, position.y, position.width, EditorGUIUtility.singleLineHeight);
            property.isExpanded = EditorGUI.Foldout(line, property.isExpanded, title, true);
            if (!property.isExpanded) return;

            EditorGUI.indentLevel++;
            line.y += line.height + Gap;
            ImageField(line, property, image);

            line.y += line.height + Gap;
            line.height = EditorGUI.GetPropertyHeight(display, true);
            EditorGUI.PropertyField(line, display, true);

            line.y += line.height + Gap;
            line.height = EditorGUI.GetPropertyHeight(description, true);
            EditorGUI.PropertyField(line, description, true);
            EditorGUI.indentLevel--;
        }

        private static void ImageField(Rect r, SerializedProperty entry, SerializedProperty image)
        {
            Rect field = EditorGUI.PrefixLabel(r, new GUIContent("QR Image Name", image.tooltip));
            int indent = EditorGUI.indentLevel;
            EditorGUI.indentLevel = 0;
            const float buttonWidth = 19f;
            Rect textRect = new Rect(field.x, field.y, field.width - buttonWidth, field.height);
            Rect buttonRect = new Rect(field.xMax - buttonWidth, field.y, buttonWidth, field.height);

            EditorGUI.BeginChangeCheck();
            string typed = EditorGUI.TextField(textRect, image.stringValue);
            if (EditorGUI.EndChangeCheck()) image.stringValue = typed.Trim();

            GUIStyle pickerStyle = GUI.skin.FindStyle("ObjectFieldButton") ?? EditorStyles.miniButton;
            if (GUI.Button(buttonRect, GUIContent.none, pickerStyle)) ShowMenu(entry);
            EditorGUI.indentLevel = indent;
        }

        private static void ShowMenu(SerializedProperty entry)
        {
            XRReferenceImageLibrary lib = AssetDatabase.LoadAssetAtPath<XRReferenceImageLibrary>(ImageLibraryPath);
            if (lib == null)
            {
                EditorUtility.DisplayDialog("QR Image Name", "Could not load " + ImageLibraryPath + ".", "OK");
                return;
            }

            SerializedObject so = entry.serializedObject;
            string path = entry.propertyPath;                       // e.g. signs.Array.data[2]
            string current = entry.FindPropertyRelative(nameof(SignInfo.qrImageName)).stringValue;

            // Images that another entry of this list already describes
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            SerializedProperty list = so.FindProperty(nameof(CampusLocationDatabase.signs));
            if (list != null && list.isArray)
                for (int i = 0; i < list.arraySize; i++)
                {
                    SerializedProperty other = list.GetArrayElementAtIndex(i);
                    if (other.propertyPath == path) continue;
                    string n = other.FindPropertyRelative(nameof(SignInfo.qrImageName)).stringValue?.Trim();
                    if (!string.IsNullOrEmpty(n)) used.Add(n);
                }

            Dictionary<string, string> mapLabels = SignLabelsFromMap();
            var names = new List<string>();
            for (int i = 0; i < lib.count; i++)
                if (!string.IsNullOrEmpty(lib[i].name)) names.Add(lib[i].name);
            names.Sort(StringComparer.OrdinalIgnoreCase);

            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("(none)"), string.IsNullOrEmpty(current), () => Set(so, path, ""));
            menu.AddSeparator("");
            foreach (string n in names)
            {
                string name = n;
                string shown = mapLabels.TryGetValue(name, out string where) ? $"{name}   ({where.Replace('/', '-')})" : $"{name}   (not on the map yet)";
                if (used.Contains(name)) menu.AddDisabledItem(new GUIContent(shown + "   - already listed"), name == current);
                else menu.AddItem(new GUIContent(shown), name == current, () => Set(so, path, name));
            }
            menu.ShowAsContext();
        }

        /// <summary>QR image name -> the sign's label in StreamingAssets/campus_map.json (empty if it can't be read).</summary>
        private static Dictionary<string, string> SignLabelsFromMap()
        {
            var labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string file = Path.Combine(Application.streamingAssetsPath, "campus_map.json");
                if (!File.Exists(file)) return labels;
                CampusMapData map = JsonUtility.FromJson<CampusMapData>(File.ReadAllText(file));
                if (map?.nodes == null) return labels;
                foreach (CampusNode node in map.nodes)
                    if (node.nodeType == NodeType.QRAnchor && !string.IsNullOrWhiteSpace(node.qrPayload) && !labels.ContainsKey(node.qrPayload.Trim()))
                        labels.Add(node.qrPayload.Trim(), string.IsNullOrWhiteSpace(node.label) ? node.id : node.label.Trim());
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[SignInfoDrawer] Could not read campus_map.json: " + ex.Message);
            }
            return labels;
        }

        // The menu runs after OnGUI, so the property is looked up again by its path.
        private static void Set(SerializedObject so, string entryPath, string value)
        {
            so.Update();
            SerializedProperty p = so.FindProperty(entryPath + "." + nameof(SignInfo.qrImageName));
            if (p == null) return;
            p.stringValue = value;
            so.ApplyModifiedProperties();
        }
    }
}
