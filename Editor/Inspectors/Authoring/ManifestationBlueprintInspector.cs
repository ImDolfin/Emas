using System.Collections.Generic;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;

namespace Emas.Editor
{
    /// <summary>Edits a blueprint's named appearances as an inline table.</summary>
    [CustomEditor(typeof(ManifestationBlueprint))]
    [CanEditMultipleObjects]
    public sealed class ManifestationBlueprintInspector : UnityEditor.Editor
    {
        private const string VariantsProperty = "_variants";
        private const string FallbackViewPrefabProperty = "_fallbackViewPrefab";
        private const string VariantNameProperty = "_name";
        private const string VariantPrefabProperty = "_prefab";
        private const string DefaultVariantName = "variant";
        private const int FirstVariantSuffix = 2;
        private const float NameColumnRatio = 0.4f;
        private const float ColumnGap = 6f;
        private const float HeaderIndent = 14f;
        private const float RowTopPadding = 3f;

        private ReorderableList _variants;

        /// <summary>Draws blueprint settings, the Name/Prefab table and configuration errors.</summary>
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            DrawPropertiesExcluding(serializedObject, InspectorLayout.ScriptProperty, VariantsProperty,
                FallbackViewPrefabProperty);
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Variants", EditorStyles.boldLabel);
            _variants.DoLayoutList();
            EditorGUILayout.PropertyField(serializedObject.FindProperty(FallbackViewPrefabProperty));
            serializedObject.ApplyModifiedProperties();

            // Save edits before checking them so errors describe the values shown in the Inspector.
            foreach (UnityEngine.Object value in targets)
            {
                string error = ((ManifestationBlueprint)value).GetConfigurationError();
                if (error != null)
                {
                    EditorGUILayout.HelpBox(error, MessageType.Error);
                }
            }
        }

        private void OnEnable()
        {
            // Set up list callbacks each time Unity creates this editor for the selected assets.
            _variants = new ReorderableList(serializedObject, serializedObject.FindProperty(VariantsProperty),
                true, true, true, true);
            _variants.elementHeight = EditorGUIUtility.singleLineHeight + ColumnGap;
            _variants.drawHeaderCallback = DrawHeader;
            _variants.drawElementCallback = DrawVariant;
            _variants.onAddCallback = AddVariant;
        }

        private static void Columns(Rect rect, out Rect name, out Rect prefab)
        {
            float nameWidth = rect.width * NameColumnRatio;
            name = new Rect(rect.x, rect.y, nameWidth - ColumnGap, EditorGUIUtility.singleLineHeight);
            prefab = new Rect(rect.x + nameWidth, rect.y, rect.width - nameWidth,
                EditorGUIUtility.singleLineHeight);
        }

        private static void DrawHeader(Rect rect)
        {
            rect.xMin += HeaderIndent;
            Rect name;
            Rect prefab;
            Columns(rect, out name, out prefab);
            EditorGUI.LabelField(name, new GUIContent("Name", "Case-sensitive Variant identifier used in code."));
            EditorGUI.LabelField(prefab, new GUIContent("View Prefab", "Visual child instantiated for this named Variant."));
        }

        private void DrawVariant(Rect rect, int index, bool isActive, bool isFocused)
        {
            SerializedProperty row = _variants.serializedProperty.GetArrayElementAtIndex(index);
            rect.y += RowTopPadding;
            Rect name;
            Rect prefab;
            Columns(rect, out name, out prefab);
            EditorGUI.PropertyField(name, row.FindPropertyRelative(VariantNameProperty), GUIContent.none);
            EditorGUI.PropertyField(prefab, row.FindPropertyRelative(VariantPrefabProperty), GUIContent.none);
        }

        private void AddVariant(ReorderableList list)
        {
            SerializedProperty rows = list.serializedProperty;
            HashSet<string> names = new HashSet<string>(System.StringComparer.Ordinal);
            // Choose a name that is unused in every selected blueprint.
            foreach (UnityEngine.Object value in targets)
            {
                using (SerializedObject blueprint = new SerializedObject(value))
                {
                    SerializedProperty variants = blueprint.FindProperty(VariantsProperty);
                    for (int index = 0; index < variants.arraySize; index++)
                    {
                        names.Add(variants.GetArrayElementAtIndex(index)
                            .FindPropertyRelative(VariantNameProperty).stringValue);
                    }
                }
            }

            string name = DefaultVariantName;
            // Find one unused name across all selected blueprints. Uppercase and lowercase names differ.
            int suffix = FirstVariantSuffix;
            while (names.Contains(name))
            {
                name = "variant_" + suffix++;
            }

            int newIndex = rows.arraySize;
            // Unity may copy the previous row when adding one. Reset both fields to avoid copying its prefab.
            rows.InsertArrayElementAtIndex(newIndex);
            SerializedProperty row = rows.GetArrayElementAtIndex(newIndex);
            row.FindPropertyRelative(VariantNameProperty).stringValue = name;
            row.FindPropertyRelative(VariantPrefabProperty).objectReferenceValue = null;
            list.index = newIndex;
        }
    }
}
