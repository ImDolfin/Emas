using UnityEditor;
using UnityEngine;

namespace Emas.Editor
{
    /// <summary>Authors a frame independently of its Realm or Anchor host.</summary>
    [CustomEditor(typeof(ReferenceFrameSetup))]
    [CanEditMultipleObjects]
    public sealed class ReferenceFrameSetupInspector : UnityEditor.Editor
    {
        private const string TargetProperty = "_target";
        private const string FollowGhostProperty = "_followGhost";
        private const string ReferenceSpaceProperty = "_referenceSpace";
        private const string CoordinatesProperty = "_coordinates";
        private const string ReferenceEntityIdProperty = "_referenceEntityId";
        private const string ReferenceAnchorIdProperty = "_referenceAnchorId";
        private const string ReferenceKindIdProperty = "_referenceKind._id";
        private const string GeographicPositionProperty = "_geographicPosition";
        private const string LatitudeDegreesProperty = "_latitudeDegrees";
        private const string LongitudeDegreesProperty = "_longitudeDegrees";
        private const string HeightMetersProperty = "_heightMeters";
        private const string PositionProperty = "_position";
        private const string RotationProperty = "_rotation";
        private const string FollowRotationProperty = "_followRotation";
        private const string UnityPositionProperty = "_unityPosition";
        private const string UnityRotationProperty = "_unityRotation";
        private const string LimitDistanceProperty = "_limitDistance";
        private const string MaxDistanceProperty = "_maxDistance";

        /// <summary>Draws source, placement and range settings through Unity serialization.</summary>
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            InspectorLayout.Header("Reference frame", "Select a colocated Realm or Anchor. Disable to unregister its frame.");
            InspectorLayout.Field(serializedObject, TargetProperty, "Target host");
            SerializedProperty follow = serializedObject.FindProperty(FollowGhostProperty);
            SerializedProperty space = serializedObject.FindProperty(ReferenceSpaceProperty);
            bool geographic = !space.hasMultipleDifferentValues && space.intValue == (int)ReferenceSpace.Geographic;
            using (InspectorLayout.Section("Source", "A manual origin or an independently sampled tracked identity."))
            {
                InspectorLayout.Field(serializedObject, ReferenceSpaceProperty, "Reference space");
                InspectorLayout.Field(serializedObject, CoordinatesProperty,
                    geographic ? "Source quaternion axes" : "Coordinate system");
                InspectorLayout.Field(serializedObject, FollowGhostProperty, "Follow a Ghost");
                if (follow.hasMultipleDifferentValues)
                {
                    EditorGUILayout.HelpBox("Select one source mode to edit its settings together.", MessageType.Info);
                }
                else if (follow.boolValue)
                {
                    InspectorLayout.Field(serializedObject, ReferenceEntityIdProperty, "Entity ID (optional)");
                    InspectorLayout.Field(serializedObject, ReferenceAnchorIdProperty, "Anchor ID");
                    EditorGUILayout.PropertyField(serializedObject.FindProperty(ReferenceKindIdProperty),
                        new GUIContent("Kind ID"));
                }
                else if (!space.hasMultipleDifferentValues)
                {
                    if (geographic)
                    {
                        SerializedProperty position = serializedObject.FindProperty(GeographicPositionProperty);
                        EditorGUILayout.PropertyField(position.FindPropertyRelative(LatitudeDegreesProperty),
                            new GUIContent("Latitude (degrees)"));
                        EditorGUILayout.PropertyField(position.FindPropertyRelative(LongitudeDegreesProperty),
                            new GUIContent("Longitude (degrees)"));
                        EditorGUILayout.PropertyField(position.FindPropertyRelative(HeightMetersProperty),
                            new GUIContent("Ellipsoidal height (m)"));
                    }
                    else
                    {
                        InspectorLayout.Position(serializedObject.FindProperty(PositionProperty),
                            "Reference position (source units)");
                    }
                }
                InspectorLayout.Field(serializedObject, FollowRotationProperty, "Follow orientation");
                InspectorLayout.Rotation(serializedObject.FindProperty(RotationProperty), "Manual orientation");
            }
            using (InspectorLayout.Section("Placement", "The frame's position and orientation in the next outer context."))
            {
                InspectorLayout.Field(serializedObject, UnityPositionProperty, "Position (Unity units)");
                InspectorLayout.Rotation(serializedObject.FindProperty(UnityRotationProperty), "Alignment");
                InspectorLayout.Field(serializedObject, LimitDistanceProperty, "Limit view distance");
                using (new EditorGUI.DisabledScope(!InspectorLayout.IsOn(serializedObject.FindProperty(LimitDistanceProperty))))
                {
                    InspectorLayout.Field(serializedObject, MaxDistanceProperty,
                        geographic ? "View distance (metres)" : "View distance (source units)");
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
