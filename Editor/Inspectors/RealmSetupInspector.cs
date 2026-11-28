using UnityEditor;
using UnityEngine;

namespace Emas.Editor
{
    /// <summary>Organizes realm authoring separately from its read-only runtime state.</summary>
    [CustomEditor(typeof(RealmSetup))]
    [CanEditMultipleObjects]
    public sealed class RealmSetupInspector : UnityEditor.Editor
    {
        /// <summary>Draws grouped configuration, units, dependent controls and runtime diagnostics.</summary>
        public override void OnInspectorGUI()
        {
            // Source/reference setup is captured at startup. Presentation policy can
            // change live through Unity serialization, including Undo and prefab edits.
            serializedObject.Update();
            bool running = false;
            foreach (Object value in targets)
            {
                running |= ((RealmSetup)value).Realm != null;
            }
            InspectorLayout.Header("Realm", "One entity world. Configure Kind mappings here; attach detectors on its Anchors.");
            using (new EditorGUI.DisabledScope(running))
            {
                using (InspectorLayout.Section("Entities", "One mapping per Kind, shared by every Anchor. Leave empty for entities without views or a custom prefab."))
                {
                    InspectorLayout.Field(serializedObject, "_blueprints", "Kind mappings");
                }

                using (InspectorLayout.Section("Playback", "One timestamped position and orientation timeline for every entity and the followed reference."))
                {
                    InspectorLayout.Field(serializedObject, "_interpolationDelay", "Interpolation delay (s)");
                }

                DrawReference();
            }
            DrawPresentation();
            serializedObject.ApplyModifiedProperties();
            // Check settings before startup. Once running, show the settings actually used by the Realm.
            foreach (Object value in targets)
            {
                RealmSetup setup = (RealmSetup)value;
                if (setup.Realm == null)
                {
                    string error = setup.GetConfigurationError();
                    if (error != null)
                    {
                        EditorGUILayout.HelpBox(setup.name + ": " + error, MessageType.Error);
                    }
                }
                else
                {
                    string error = setup.GetPresentationError();
                    if (error != null)
                    {
                        EditorGUILayout.HelpBox(error, MessageType.Error);
                    }
                    DrawRuntime(setup);
                }
            }
        }

        /// <summary>Keeps the live Realm summary current while the application is playing.</summary>
        /// <returns>True in Play Mode; otherwise false.</returns>
        public override bool RequiresConstantRepaint()
        {
            return Application.isPlaying;
        }

        private void DrawReference()
        {
            SerializedProperty useFrame = serializedObject.FindProperty("_useReferenceFrame");
            SerializedProperty follow = serializedObject.FindProperty("_followGhost");
            SerializedProperty space = serializedObject.FindProperty("_referenceSpace");
            SerializedProperty rotation = serializedObject.FindProperty("_followRotation");
            using (InspectorLayout.Section("Reference", "Project shared Cartesian positions or WGS84 positions around a manual or followed reference."))
            {
                InspectorLayout.Field(serializedObject, "_useReferenceFrame", "Use reference frame");
                if (!useFrame.hasMultipleDifferentValues && !useFrame.boolValue)
                {
                    return;
                }
                using (new EditorGUI.DisabledScope(!InspectorLayout.IsOn(useFrame)))
                {
                    // Show fields for the chosen coordinate space and reference mode.
                    InspectorLayout.Field(serializedObject, "_referenceSpace", "Reference space");
                    bool geographic = !space.hasMultipleDifferentValues && space.intValue == (int)ReferenceSpace.Geographic;
                    InspectorLayout.Field(serializedObject, "_coordinates", geographic ? "Source quaternion axes" : "Coordinate system");
                    InspectorLayout.Field(serializedObject, "_followGhost", "Follow a Ghost");
                    if (follow.hasMultipleDifferentValues)
                    {
                        EditorGUILayout.HelpBox("Reference modes differ. Select one mode to edit its source settings together.", MessageType.Info);
                    }
                    else if (follow.boolValue)
                    {
                        SerializedProperty entityId = serializedObject.FindProperty("_referenceEntityId");
                        InspectorLayout.Field(serializedObject, "_referenceEntityId", "Entity ID (optional)");
                        using (new EditorGUI.DisabledScope(!entityId.hasMultipleDifferentValues && string.IsNullOrEmpty(entityId.stringValue)))
                        {
                            InspectorLayout.Field(serializedObject, "_referenceAnchorId", "Anchor ID");
                            SerializedProperty kind = serializedObject.FindProperty("_referenceKind._id");
                            EditorGUILayout.PropertyField(kind, new GUIContent("Kind ID", "The Kind passed to Detect, not a prefab name."));
                        }
                    }
                    else if (!space.hasMultipleDifferentValues)
                    {
                        // Use latitude, longitude and altitude for geographic input, or source units for Cartesian input.
                        if (geographic)
                        {
                            SerializedProperty position = serializedObject.FindProperty("_geographicPosition");
                            EditorGUILayout.PropertyField(position.FindPropertyRelative("_latitudeDegrees"), new GUIContent("Latitude (degrees)", "WGS84 latitude, -90 to 90 degrees north."));
                            EditorGUILayout.PropertyField(position.FindPropertyRelative("_longitudeDegrees"), new GUIContent("Longitude (degrees)", "WGS84 longitude, -180 to 180 degrees east."));
                            EditorGUILayout.PropertyField(position.FindPropertyRelative("_heightMeters"), new GUIContent("Ellipsoidal height (m)", "Height above the WGS84 ellipsoid, not mean sea level."));
                        }
                        else
                        {
                            InspectorLayout.Position(serializedObject.FindProperty("_position"), "Reference position (shared units)");
                        }
                    }
                    InspectorLayout.Field(serializedObject, "_followRotation", "Follow orientation");
                    using (new EditorGUI.DisabledScope(!InspectorLayout.IsOn(rotation) || follow.hasMultipleDifferentValues))
                    {
                        InspectorLayout.Rotation(serializedObject.FindProperty("_rotation"), follow.boolValue ? "Initial reference rotation" : "Reference rotation");
                    }
                }
            }
            using (new EditorGUI.DisabledScope(!InspectorLayout.IsOn(useFrame)))
            {
                // Apply scene placement and visibility after converting to the reference, in every reference mode.
                using (InspectorLayout.Section("Placement", "Where the reference appears in the scene. Keep this near the origin for float precision."))
                {
                    InspectorLayout.Field(serializedObject, "_unityPosition", "Position (Unity units)");
                    InspectorLayout.Rotation(serializedObject.FindProperty("_unityRotation"), "Scene alignment");
                }
            }
        }

        private void DrawPresentation()
        {
            SerializedProperty space = serializedObject.FindProperty("_referenceSpace");
            bool geographic = !space.hasMultipleDifferentValues && space.intValue == (int)ReferenceSpace.Geographic;
            string units = geographic ? " (metres)" : " (shared units)";
            using (InspectorLayout.Section("Presentation", "Shared by every Anchor. View distance hides presentation; processing distance bypasses motion processing while keeping raw poses visible."))
            {
                InspectorLayout.Field(serializedObject, "_automaticViews", "Automatic views");
                using (new EditorGUI.DisabledScope(!InspectorLayout.IsOn(serializedObject.FindProperty("_useReferenceFrame"))))
                {
                    InspectorLayout.Field(serializedObject, "_limitDistance", "Limit view distance");
                    using (new EditorGUI.DisabledScope(!InspectorLayout.IsOn(serializedObject.FindProperty("_limitDistance"))))
                    {
                        InspectorLayout.Field(serializedObject, "_maxDistance", "View distance" + units);
                    }
                }
                InspectorLayout.Field(serializedObject, "_limitPoseProcessing", "Limit processing distance");
                using (new EditorGUI.DisabledScope(!InspectorLayout.IsOn(serializedObject.FindProperty("_limitPoseProcessing"))))
                {
                    InspectorLayout.Field(serializedObject, "_poseProcessingDistance", "Processing distance" + units);
                }
            }
        }

        private static void DrawRuntime(RealmSetup setup)
        {
            Realm realm = setup.Realm;
            using (InspectorLayout.Section("Live realm: " + setup.name, "Read-only. Presentation controls apply on the next update; source and reference setup is captured at startup."))
            {
                InspectorLayout.ReadOnly("Anchors", realm.Anchors.Count.ToString());
                InspectorLayout.ReadOnly("Available entities", realm.Query().Count.ToString());
                // Failed roots remain tracked and selectable even after their Console entry is cleared.
                foreach (IGhost tracked in realm.Ghosts)
                {
                    Ghost ghost = tracked as Ghost;
                    if (ghost != null && ghost.LastError != null)
                    {
                        EditorGUILayout.HelpBox(ghost.LastErrorContext + "\n" + ghost.LastError.Message, MessageType.Error);
                        EditorGUILayout.ObjectField("Failed entity", ghost, typeof(Ghost), true);
                    }
                }
                InspectorLayout.ReadOnly("Interpolation delay (s)", realm.InterpolationDelay.ToString("G"));
                InspectorLayout.ReadOnly("Processing distance (live)", realm.PoseProcessingDistance.HasValue
                    ? realm.PoseProcessingDistance.Value.ToString("G6") : "Unlimited");
                ReferenceFrame frame = realm.ReferenceFrame;
                InspectorLayout.ReadOnly("Reference", frame == null ? "Identity / world coordinates" : frame.IsReferenceAvailable ? "Available" : frame.HasPosition ? "Last known pose" : frame.FollowedGhost.HasValue ? "Waiting for position" : "Waiting for reference");
                if (frame != null)
                {
                    bool geographic = frame.Space == ReferenceSpace.Geographic;
                    InspectorLayout.ReadOnly(geographic ? "WGS84 position" : "Shared position", frame.HasPosition
                        ? (geographic ? frame.GeographicPosition.ToString() : frame.Position.ToString()) : "Not received");
                    InspectorLayout.ReadOnly(geographic ? "Range (metres)" : "Range (shared units)", frame.MaxDistance.HasValue ? frame.MaxDistance.Value.ToString("G") : "Unlimited");
                }
            }
        }
    }
}
