using System;
using UnityEditor;
using UnityEngine;

namespace Emas.Editor
{
    /// <summary>Offers coordinate presets and inline signed-axis selectors for custom mappings.</summary>
    [CustomPropertyDrawer(typeof(CoordinateSystem))]
    public sealed class CoordinateSystemDrawer : PropertyDrawer
    {
        private const int NoPresetIndex = -1;
        private const int CustomPresetIndex = 3;
        private const int CustomAxisRowCount = 3;
        private const string RightProperty = "_right";
        private const string UpProperty = "_up";
        private const string ForwardProperty = "_forward";

        private static readonly GUIContent[] _presets =
        {
            new GUIContent("Unity", "X right, Y up, Z forward."),
            new GUIContent("East North Up (ENU)", "X east, Y north, Z up."),
            new GUIContent("North East Down (NED)", "X north, Y east, Z down."),
            new GUIContent("Custom", "Choose the source axis mapped to each Unity direction.")
        };
        private static readonly CoordinateSystem[] _coordinates =
        {
            CoordinateSystem.Unity, CoordinateSystem.EastNorthUp, CoordinateSystem.NorthEastDown
        };
        private static readonly Axis[] _axes =
        {
            Axis.PositiveX, Axis.NegativeX, Axis.PositiveY, Axis.NegativeY, Axis.PositiveZ, Axis.NegativeZ
        };
        private static readonly GUIContent[] _axisLabels =
        {
            new GUIContent("+X"), new GUIContent("-X"), new GUIContent("+Y"),
            new GUIContent("-Y"), new GUIContent("+Z"), new GUIContent("-Z")
        };

        /// <summary>Reserves additional rows only while custom axes are being edited.</summary>
        /// <param name="property">The serialized coordinate-system value, including its expanded editing state.</param>
        /// <param name="label">The label supplied by the containing Inspector.</param>
        /// <returns>The height of the preset row and, when visible, its three custom-axis rows.</returns>
        public override float GetPropertyHeight(SerializedProperty property, GUIContent label)
        {
            return EditorGUIUtility.singleLineHeight
                + (ShowCustom(property)
                    ? CustomAxisRowCount * (EditorGUIUtility.singleLineHeight + EditorGUIUtility.standardVerticalSpacing) : 0);
        }

        /// <summary>Draws the preset and, for Custom, its source axes using Unity serialized editing.</summary>
        /// <param name="position">The rectangle allocated for the complete coordinate-system control.</param>
        /// <param name="property">The serialized coordinate-system value to edit.</param>
        /// <param name="label">The label displayed beside the preset selector.</param>
        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            using (new EditorGUI.PropertyScope(position, label, property))
            {
                Rect row = position;
                row.height = EditorGUIUtility.singleLineHeight;
                // Keep Custom selected while editing, even if the axes match a preset.
                int preset = property.isExpanded ? CustomPresetIndex : PresetIndex(property);
                // Restore the shared mixed-value display setting before drawing the next property.
                bool mixed = EditorGUI.showMixedValue;
                EditorGUI.showMixedValue = property.hasMultipleDifferentValues;
                EditorGUI.BeginChangeCheck();
                int selected = EditorGUI.Popup(row, label, preset, _presets);
                if (EditorGUI.EndChangeCheck())
                {
                    property.isExpanded = selected == CustomPresetIndex;
                    if (selected >= 0 && selected < _coordinates.Length)
                    {
                        CoordinateSystem value = _coordinates[selected];
                        property.FindPropertyRelative(RightProperty).intValue = (int)value.Right;
                        property.FindPropertyRelative(UpProperty).intValue = (int)value.Up;
                        property.FindPropertyRelative(ForwardProperty).intValue = (int)value.Forward;
                    }
                }
                EditorGUI.showMixedValue = mixed;

                if (ShowCustom(property))
                {
                    // Restore the preset row's display setting before drawing the individual axes.
                    EditorGUI.indentLevel++;
                    DrawAxis(ref row, property.FindPropertyRelative(RightProperty), "Unity right",
                        "Source axis mapped to Unity positive X.");
                    DrawAxis(ref row, property.FindPropertyRelative(UpProperty), "Unity up",
                        "Source axis mapped to Unity positive Y.");
                    DrawAxis(ref row, property.FindPropertyRelative(ForwardProperty), "Unity forward",
                        "Source axis mapped to Unity positive Z.");
                    EditorGUI.indentLevel--;
                }
            }
        }

        private static void DrawAxis(ref Rect row, SerializedProperty property, string label, string tooltip)
        {
            row.y += EditorGUIUtility.singleLineHeight + EditorGUIUtility.standardVerticalSpacing;
            GUIContent content = new GUIContent(label, tooltip);
            using (new EditorGUI.PropertyScope(row, content, property))
            {
                bool mixed = EditorGUI.showMixedValue;
                EditorGUI.showMixedValue = property.hasMultipleDifferentValues;
                EditorGUI.BeginChangeCheck();
                int selected = EditorGUI.Popup(row, content, Array.IndexOf(_axes, (Axis)property.intValue), _axisLabels);
                if (EditorGUI.EndChangeCheck() && selected >= 0)
                {
                    property.intValue = (int)_axes[selected];
                }
                EditorGUI.showMixedValue = mixed;
            }
        }

        private static bool ShowCustom(SerializedProperty property)
        {
            return property.isExpanded || (!property.hasMultipleDifferentValues && PresetIndex(property) == CustomPresetIndex);
        }

        private static int PresetIndex(SerializedProperty property)
        {
            if (property.hasMultipleDifferentValues)
            {
                return NoPresetIndex;
            }

            int right = property.FindPropertyRelative(RightProperty).intValue;
            int up = property.FindPropertyRelative(UpProperty).intValue;
            int forward = property.FindPropertyRelative(ForwardProperty).intValue;
            for (int index = 0; index < _coordinates.Length; index++)
            {
                CoordinateSystem value = _coordinates[index];
                if (right == (int)value.Right && up == (int)value.Up && forward == (int)value.Forward)
                {
                    return index;
                }
            }

            return CustomPresetIndex;
        }
    }
}
