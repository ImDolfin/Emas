using System;
using UnityEditor;
using UnityEngine;

namespace Emas.Editor
{
    internal static class InspectorLayout
    {
        /// <summary>Serialized path for Unity's script reference field.</summary>
        internal const string ScriptProperty = "m_Script";
        private const string PositionXProperty = "_x";
        private const string PositionYProperty = "_y";
        private const string PositionZProperty = "_z";
        private const float SectionSpacing = 5f;
        private const float HeaderSpacing = 4f;
        private const float PositionAxisLabelWidth = 14f;
        private const string MissingValue = "?";

        internal static IDisposable Section(string title, string description = null)
        {
            EditorGUILayout.Space(SectionSpacing);
            EditorGUILayout.VerticalScope scope = new EditorGUILayout.VerticalScope(EditorStyles.helpBox);
            EditorGUILayout.LabelField(new GUIContent(title, description), EditorStyles.boldLabel);
            return scope;
        }

        internal static void Header(string title, string description)
        {
            EditorGUILayout.Space(HeaderSpacing);
            EditorGUILayout.LabelField(new GUIContent(title, description), EditorStyles.largeLabel);
        }

        internal static void Field(SerializedObject owner, string property, string label)
        {
            SerializedProperty value = owner.FindProperty(property);
            EditorGUILayout.PropertyField(value, new GUIContent(label, value.tooltip), true);
        }

        internal static void ReadOnly(string label, string value, string tooltip = null)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.PrefixLabel(new GUIContent(label, tooltip));
                EditorGUILayout.SelectableLabel(value ?? MissingValue, GUILayout.Height(EditorGUIUtility.singleLineHeight));
            }
        }

        internal static void Object(string label, UnityEngine.Object value)
        {
            using (new EditorGUI.DisabledScope(true))
            {
                EditorGUILayout.ObjectField(label, value, typeof(UnityEngine.Object), true);
            }
        }

        // Show Euler angles, but save the quaternion only when edited so viewing it does not change it.
        internal static void Rotation(SerializedProperty property, string label)
        {
            EditorGUILayout.LabelField(new GUIContent(label + " (degrees)", property.tooltip));
            Rect rect = EditorGUILayout.GetControlRect();
            using (new EditorGUI.PropertyScope(rect, GUIContent.none, property))
            {
                bool mixed = EditorGUI.showMixedValue;
                EditorGUI.showMixedValue = property.hasMultipleDifferentValues;
                EditorGUI.BeginChangeCheck();
                Vector3 angles = EditorGUI.Vector3Field(rect, GUIContent.none, property.quaternionValue.eulerAngles);
                if (EditorGUI.EndChangeCheck())
                {
                    property.quaternionValue = Quaternion.Euler(angles);
                }
                EditorGUI.showMixedValue = mixed;
            }
        }

        internal static void Position(SerializedProperty property, string label)
        {
            // Edit Double3's saved values directly so converting through Vector3 does not lose precision.
            EditorGUILayout.LabelField(new GUIContent(label, property.tooltip));
            using (new EditorGUILayout.HorizontalScope())
            {
                float width = EditorGUIUtility.labelWidth;
                EditorGUIUtility.labelWidth = PositionAxisLabelWidth;
                EditorGUILayout.PropertyField(property.FindPropertyRelative(PositionXProperty), new GUIContent("X"));
                EditorGUILayout.PropertyField(property.FindPropertyRelative(PositionYProperty), new GUIContent("Y"));
                EditorGUILayout.PropertyField(property.FindPropertyRelative(PositionZProperty), new GUIContent("Z"));
                EditorGUIUtility.labelWidth = width;
            }
        }

        internal static bool IsOn(SerializedProperty property)
        {
            return !property.hasMultipleDifferentValues && property.boolValue;
        }
    }
}
