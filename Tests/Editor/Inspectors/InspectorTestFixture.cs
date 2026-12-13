using System;
using System.Collections;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Editor.Tests
{
    /// <summary>
    /// Owns the Unity objects and setup shared by Inspector scenarios.
    /// </summary>
    public abstract class InspectorTestFixture
    {
        private sealed class SynchronousPlayback : IPlaybackStrategy
        {
            private readonly IPlaybackStrategy _inner;

            /// <summary>Wraps the current playback timing to select the synchronous spatial engine.</summary>
            /// <param name="inner">The configured strategy to preserve, or null for direct source time.</param>
            public SynchronousPlayback(IPlaybackStrategy inner)
            {
                _inner = inner;
            }

            /// <summary>Selects the presentation time used by the wrapped strategy.</summary>
            /// <param name="tick">The shared pre-playback target capture.</param>
            /// <returns>The wrapped selection, or source time when playback is null.</returns>
            public Timestamp? SelectTime(SpatialTick tick)
            {
                return _inner == null ? tick.SourceTime : _inner.SelectTime(tick);
            }
        }

        /// <summary>Creates test detectors through Unity's serialized provider contract.</summary>
        protected sealed class InspectorProvider : MonoBehaviour, IDetectorProvider
        {
            /// <summary>Creates the detector selected by the test.</summary>
            internal Func<PresenceDetector> Factory;

            /// <summary>
            /// Creates the detector used by the authored prefab.
            /// </summary>
            /// <returns>The detector created by the configured test factory.</returns>
            public PresenceDetector CreateDetector()
            {
                return Factory();
            }
        }

        /// <summary>Supplies an application setting for authoring and manifestation scenarios.</summary>
        protected sealed class InspectorGhost : Ghost
        {
            [SerializeField]
            private int _customValue = 7;
        }

        /// <summary>Publishes one Ghost when the test Anchor starts.</summary>
        protected sealed class PublishingDetector : PresenceDetector
        {
            /// <inheritdoc />
            protected override void OnStart()
            {
                GetOrCreate<InspectorGhost>("one", TestKind);
            }
        }

        /// <summary>Identifies entities published by authoring scenarios.</summary>
        protected static readonly Kind TestKind = new Kind("authoring.entity");

        private readonly List<UnityEngine.Object> _objects = new List<UnityEngine.Object>();

        /// <summary>
        /// Releases authored objects and returns to Edit Mode even when a runtime assertion fails.
        /// </summary>
        /// <returns>An iterator that waits for Unity to finish releasing the scenario assets.</returns>
        [UnityTearDown]
        public IEnumerator TearDown()
        {
            foreach (UnityEngine.Object value in _objects)
            {
                if (value != null)
                {
                    UnityEngine.Object.DestroyImmediate(value);
                }
            }

            _objects.Clear();
            if (EditorApplication.isPlaying)
            {
                yield return new ExitPlayMode();
            }
        }

        /// <summary>Registers an authored object for teardown.</summary>
        /// <param name="value">The object to destroy after the scenario.</param>
        protected void Track(UnityEngine.Object value)
        {
            _objects.Add(value);
        }

        /// <summary>Gets the spatial source selected by the Realm frame.</summary>
        /// <param name="realm">The Realm under test.</param>
        /// <returns>The selected spatial source.</returns>
        protected static SpatialSource FrameSource(Realm realm)
        {
            ProjectionContext context;
            return SpatialSetup.For(realm).TryGetFrameContext(realm.ReferenceFrame, out context)
                ? context.Source : default(SpatialSource);
        }

        /// <summary>Selects synchronous spatial processing for deterministic assertions.</summary>
        /// <param name="realm">The Realm whose playback is preserved.</param>
        protected static void UseSynchronousProcessing(Realm realm)
        {
            SpatialTiming timing = SpatialSetup.For(realm).Timing;
            if (!(timing.Playback is SynchronousPlayback))
            {
                timing.Playback = new SynchronousPlayback(timing.Playback);
            }
        }

        /// <summary>Creates an inactive Realm setup owned by the fixture.</summary>
        /// <returns>The setup ready for serialized edits.</returns>
        protected RealmSetup CreateRealm()
        {
            GameObject root = new GameObject("authored realm");
            Track(root);
            root.SetActive(false);
            return root.AddComponent<RealmSetup>();
        }

        /// <summary>Creates and configures a child Anchor with a test provider.</summary>
        /// <param name="realm">The owning Realm setup.</param>
        /// <param name="id">The Anchor identifier.</param>
        /// <returns>The authored Anchor setup.</returns>
        protected static AnchorSetup CreateAnchor(RealmSetup realm, string id)
        {
            GameObject owner = new GameObject(id);
            // Finish identity and provider configuration before OnEnable can attach
            // this source to an already running Realm.
            owner.SetActive(false);
            owner.transform.SetParent(realm.transform, false);
            InspectorProvider provider = owner.AddComponent<InspectorProvider>();
            provider.Factory = () => new PublishingDetector();
            AnchorSetup anchor = owner.AddComponent<AnchorSetup>();
            SerializedObject serialized = new SerializedObject(anchor);
            serialized.FindProperty("_anchorId").stringValue = id;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            owner.SetActive(true);
            return anchor;
        }

        /// <summary>Creates a blueprint and its prefab objects for the test Kind.</summary>
        /// <param name="viewName">The name of the authored view.</param>
        /// <returns>The configured blueprint.</returns>
        protected ManifestationBlueprint CreateBlueprint(string viewName)
        {
            GameObject prefab = null;
            if (viewName != null)
            {
                prefab = new GameObject(viewName);
                prefab.SetActive(false);
                Track(prefab);
            }

            ManifestationBlueprint blueprint = ScriptableObject.CreateInstance<ManifestationBlueprint>();
            blueprint.Configure(TestKind, null, null, prefab);
            Track(blueprint);
            return blueprint;
        }

        /// <summary>Assigns a blueprint through Unity serialization.</summary>
        /// <param name="target">The Realm or Anchor setup to configure.</param>
        /// <param name="blueprint">The blueprint to assign.</param>
        protected static void SetBlueprint(UnityEngine.Object target, ManifestationBlueprint blueprint)
        {
            SerializedObject serialized = new SerializedObject(target);
            SerializedProperty entries = serialized.FindProperty("_blueprints");
            entries.arraySize = 1;
            entries.GetArrayElementAtIndex(0).objectReferenceValue = blueprint;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }
    }
}
