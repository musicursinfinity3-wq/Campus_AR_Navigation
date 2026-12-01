using System;
using System.Collections.Generic;
using CampusNavigation.Data;
using UnityEditor;
using UnityEngine;
using UnityEngine.XR.ARSubsystems;

namespace CampusNavigation.EditorTools
{
    /// <summary>
    /// Inspector for CampusModelMarker: QR Image Name gets a picker button (the small circle at the right, like an
    /// object field). It lists the images in CampusImageLibrary; images already used by another QR sign are shown
    /// but can't be picked, so two signs never share an image. The name can still be typed by hand.
    /// </summary>
    [CustomEditor(typeof(CampusModelMarker))]
    [CanEditMultipleObjects]
    public class CampusModelMarkerEditor : Editor
    {
        private const string ImageLibraryPath = "Assets/Settings/CampusImageLibrary.asset";

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            SerializedProperty it = serializedObject.GetIterator();
            bool enterChildren = true;
            while (it.NextVisible(enterChildren))
            {
                enterChildren = false;
                if (it.propertyPath == "m_Script")
                {
                    using (new EditorGUI.DisabledScope(true)) EditorGUILayout.PropertyField(it);
                    continue;
                }
                if (it.propertyPath == "qrImageName") { QRImageField(it); continue; }
                EditorGUILayout.PropertyField(it, true);
            }
            serializedObject.ApplyModifiedProperties();
        }

        private void QRImageField(SerializedProperty prop)
        {
            SerializedProperty kind = serializedObject.FindProperty("kind");
            bool isSign = kind != null && !kind.hasMultipleDifferentValues
                          && kind.enumValueIndex == (int)CampusModelMarker.MarkerKind.QRSign;

            using (new EditorGUI.DisabledScope(!isSign))
            {
                Rect r = EditorGUILayout.GetControlRect();
                GUIContent label = new GUIContent(prop.displayName, prop.tooltip);
                Rect field = EditorGUI.PrefixLabel(r, label);
                const float buttonWidth = 19f;
                Rect textRect = new Rect(field.x, field.y, field.width - buttonWidth, field.height);
                Rect buttonRect = new Rect(field.xMax - buttonWidth, field.y, buttonWidth, field.height);

                EditorGUI.showMixedValue = prop.hasMultipleDifferentValues;
                EditorGUI.BeginChangeCheck();
                string typed = EditorGUI.TextField(textRect, prop.stringValue);
                if (EditorGUI.EndChangeCheck()) prop.stringValue = typed.Trim();
                EditorGUI.showMixedValue = false;

                GUIStyle pickerStyle = GUI.skin.FindStyle("ObjectFieldButton") ?? EditorStyles.miniButton;
                if (GUI.Button(buttonRect, GUIContent.none, pickerStyle)) ShowMenu(prop);
            }
            if (!isSign && kind != null && !kind.hasMultipleDifferentValues)
                EditorGUILayout.LabelField(" ", "Only used by QR Sign markers.", EditorStyles.miniLabel);
        }

        private void ShowMenu(SerializedProperty prop)
        {
            XRReferenceImageLibrary lib = AssetDatabase.LoadAssetAtPath<XRReferenceImageLibrary>(ImageLibraryPath);
            if (lib == null)
            {
                EditorUtility.DisplayDialog("QR Image Name", "Could not load " + ImageLibraryPath + ".", "OK");
                return;
            }

            // Which images other QR signs in the open scene already use
            HashSet<UnityEngine.Object> editing = new HashSet<UnityEngine.Object>(targets);
            Dictionary<string, string> usedBy = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (CampusModelMarker m in FindObjectsByType<CampusModelMarker>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (editing.Contains(m) || m.kind != CampusModelMarker.MarkerKind.QRSign) continue;
                string img = (m.qrImageName ?? "").Trim();
                if (img.Length > 0 && !usedBy.ContainsKey(img))
                    usedBy.Add(img, string.IsNullOrWhiteSpace(m.label) ? m.name : m.label.Trim());
            }

            List<string> names = new List<string>();
            for (int i = 0; i < lib.count; i++)
                if (!string.IsNullOrEmpty(lib[i].name)) names.Add(lib[i].name);
            names.Sort(StringComparer.OrdinalIgnoreCase);

            string current = prop.hasMultipleDifferentValues ? null : prop.stringValue;
            GenericMenu menu = new GenericMenu();
            menu.AddItem(new GUIContent("(none)"), string.IsNullOrEmpty(current), () => Set(prop, ""));
            menu.AddSeparator("");
            foreach (string n in names)
            {
                string name = n;
                if (usedBy.TryGetValue(name, out string owner))
                    menu.AddDisabledItem(new GUIContent($"{name}   (used by {owner.Replace('/', '-')})"), name == current);
                else
                    menu.AddItem(new GUIContent(name), name == current, () => Set(prop, name));
            }
            menu.ShowAsContext();
        }

        // The menu runs after OnInspectorGUI, when the property passed in (the inspector's iterator) has moved on,
        // so look the field up again by its name.
        private void Set(SerializedProperty prop, string value)
        {
            serializedObject.Update();
            SerializedProperty p = serializedObject.FindProperty(nameof(CampusModelMarker.qrImageName));
            if (p == null) return;
            p.stringValue = value;
            serializedObject.ApplyModifiedProperties();
        }
    }
}
