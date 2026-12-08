using UnityEditor;
using UnityEngine;

namespace Emas.Editor
{
    /// <summary>Organizes realm authoring separately from its read-only runtime state.</summary>
    [CustomEditor(typeof(RealmSetup))]
    [CanEditMultipleObjects]
    public sealed class RealmSetupInspector : UnityEditor.Editor
    {
        private const string BlueprintsProperty = "_blueprints";
        private const string BufferedPlaybackProperty = "_bufferedPlayback";
        private const string PlaybackDelayProperty = "_playbackDelay";
        private const string AutomaticViewsProperty = "_automaticViews";
        private const string LimitPoseProcessingProperty = "_limitPoseProcessing";
        private const string PoseProcessingDistanceProperty = "_poseProcessingDistance";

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
                using (InspectorLayout.Section(
                    "Entities",
                    "One mapping per Kind, shared by every Anchor. Leave empty for entities without views or a custom prefab."))
                {
                    InspectorLayout.Field(serializedObject, BlueprintsProperty, "Kind mappings");
                }

                using (InspectorLayout.Section(
                    "Playback",
                    "One timestamped position and orientation timeline for every entity and the followed reference."))
                {
                    InspectorLayout.Field(serializedObject, BufferedPlaybackProperty, "Buffered playback");
                    using (new EditorGUI.DisabledScope(!InspectorLayout.IsOn(
                        serializedObject.FindProperty(BufferedPlaybackProperty))))
                    {
                        InspectorLayout.Field(serializedObject, PlaybackDelayProperty, "Playback delay (s)");
                    }
                }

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

        private void DrawPresentation()
        {
            using (InspectorLayout.Section(
                "Presentation",
                "Shared processing policy. Reference-frame components own placement and visibility."))
            {
                InspectorLayout.Field(serializedObject, AutomaticViewsProperty, "Automatic views");
                InspectorLayout.Field(serializedObject, LimitPoseProcessingProperty, "Limit processing distance");
                using (new EditorGUI.DisabledScope(!InspectorLayout.IsOn(
                    serializedObject.FindProperty(LimitPoseProcessingProperty))))
                {
                    InspectorLayout.Field(serializedObject, PoseProcessingDistanceProperty,
                        "Processing distance (source units)");
                }
            }
        }

        private static void DrawRuntime(RealmSetup setup)
        {
            Realm realm = setup.Realm;
            using (InspectorLayout.Section(
                "Live realm: " + setup.name,
                "Read-only. Presentation controls apply on the next update; reference-frame components register independently."))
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
                SpatialRuntime spatial = SpatialSetup.For(realm);
                BufferedInterpolation buffered = spatial.Timing.Playback as BufferedInterpolation;
                InspectorLayout.ReadOnly("Playback", buffered != null ? "Buffered: " + buffered.Delay.ToString("G") + " s"
                    : spatial.Timing.Playback == null ? "Immediate" : spatial.Timing.Playback.GetType().Name);
                InspectorLayout.ReadOnly("Processing distance (live)", spatial.ProcessingDistance.HasValue
                    ? spatial.ProcessingDistance.Value.ToString("G6") : "Unlimited");
                InspectorLayout.Object("Reference frame", setup.GetComponent<ReferenceFrameSetup>());

            }
        }
    }
}
