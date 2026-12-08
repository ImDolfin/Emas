using UnityEditor;
using UnityEngine;

namespace Emas.Editor
{
    /// <summary>Authors a frame independently of its Realm or Anchor host.</summary>
    [CustomEditor(typeof(ReferenceFrameSetup))]
    [CanEditMultipleObjects]
    public sealed class ReferenceFrameSetupInspector : UnityEditor.Editor
    {
        /// <summary>Draws source, placement and range settings through Unity serialization.</summary>
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            InspectorLayout.Header("Reference frame", "Select a colocated Realm or Anchor. Disable to unregister its frame.");
            InspectorLayout.Field(serializedObject, "_target", "Target host");
            SerializedProperty follow = serializedObject.FindProperty("_followGhost");
            SerializedProperty space = serializedObject.FindProperty("_referenceSpace");
            bool geographic = !space.hasMultipleDifferentValues && space.intValue == (int)ReferenceSpace.Geographic;
            using (InspectorLayout.Section("Source", "A manual origin or an independently sampled tracked identity."))
            {
                InspectorLayout.Field(serializedObject, "_referenceSpace", "Reference space");
                InspectorLayout.Field(serializedObject, "_coordinates", geographic ? "Source quaternion axes" : "Coordinate system");
                InspectorLayout.Field(serializedObject, "_followGhost", "Follow a Ghost");
                if (follow.hasMultipleDifferentValues)
                {
                    EditorGUILayout.HelpBox("Select one source mode to edit its settings together.", MessageType.Info);
                }
                else if (follow.boolValue)
                {
                    InspectorLayout.Field(serializedObject, "_referenceEntityId", "Entity ID (optional)");
                    InspectorLayout.Field(serializedObject, "_referenceAnchorId", "Anchor ID");
                    EditorGUILayout.PropertyField(serializedObject.FindProperty("_referenceKind._id"), new GUIContent("Kind ID"));
                }
                else if (!space.hasMultipleDifferentValues)
                {
                    if (geographic)
                    {
                        SerializedProperty position = serializedObject.FindProperty("_geographicPosition");
                        EditorGUILayout.PropertyField(position.FindPropertyRelative("_latitudeDegrees"), new GUIContent("Latitude (degrees)"));
                        EditorGUILayout.PropertyField(position.FindPropertyRelative("_longitudeDegrees"), new GUIContent("Longitude (degrees)"));
                        EditorGUILayout.PropertyField(position.FindPropertyRelative("_heightMeters"), new GUIContent("Ellipsoidal height (m)"));
                    }
                    else
                    {
                        InspectorLayout.Position(serializedObject.FindProperty("_position"), "Reference position (source units)");
                    }
                }
                InspectorLayout.Field(serializedObject, "_followRotation", "Follow orientation");
                InspectorLayout.Rotation(serializedObject.FindProperty("_rotation"), "Manual orientation");
            }
            using (InspectorLayout.Section("Placement", "The frame's position and orientation in the next outer context."))
            {
                InspectorLayout.Field(serializedObject, "_unityPosition", "Position (Unity units)");
                InspectorLayout.Rotation(serializedObject.FindProperty("_unityRotation"), "Alignment");
                InspectorLayout.Field(serializedObject, "_limitDistance", "Limit view distance");
                using (new EditorGUI.DisabledScope(!InspectorLayout.IsOn(serializedObject.FindProperty("_limitDistance"))))
                {
                    InspectorLayout.Field(serializedObject, "_maxDistance", geographic ? "View distance (metres)" : "View distance (source units)");
                }
            }
            serializedObject.ApplyModifiedProperties();
            foreach (Object value in targets)
            {
                ReferenceFrameSetup setup = (ReferenceFrameSetup)value;
                string error = setup.GetConfigurationError();
                if (error != null)
                {
                    EditorGUILayout.HelpBox(setup.name + ": " + error, MessageType.Error);
                }
            }
        }
    }
}
