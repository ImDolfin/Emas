using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Tests
{
    /// <summary>Verifies scene adapters share the code-based detector and trait contracts.</summary>
    public sealed class ComponentSetupTests
    {
        private sealed class Reading
        {
            /// <summary>Supplies the value available to the bound trait.</summary>
            internal string Value = "first";
        }

        private sealed class SceneDetector : PresenceDetectorComponent
        {
            /// <summary>The current SDK reading owned by the component.</summary>
            internal Reading Source = new Reading();
            /// <summary>The handle to the published entity.</summary>
            internal Presence Current;
            /// <summary>Runs application work before the update reads the source.</summary>
            internal Action BeforeRead;
            /// <summary>The dispatcher captured for the current attachment.</summary>
            internal Action<Action> Captured;

            /// <summary>Publishes the current source for the tracked entity.</summary>
            internal void Publish()
            {
                Current = Detect("one", TestKind, source: Source);
            }

            /// <summary>Captures the dispatcher and publishes the initial reading.</summary>
            protected override void OnStart()
            {
                Captured = CaptureDispatcher();
                Publish();
            }

            /// <summary>Runs the configured action before bound traits read the source.</summary>
            protected override void OnUpdate()
            {
                BeforeRead?.Invoke();
            }

        }

        private sealed class SceneInitializer : GhostInitializer
        {
            /// <summary>Whether this initializer rejects the source.</summary>
            internal bool Fail;

            /// <summary>
            /// Binds the source value or raises the configured mapping failure.
            /// </summary>
            /// <param name="presence">The detected presence being initialized.</param>
            /// <param name="ghost">The root created for the detected presence.</param>
            protected override void Initialize(Presence presence, Ghost ghost)
            {
                if (Fail)
                {
                    throw new InvalidOperationException("mapping failed");
                }
                ghost.GetComponent<TextTrait>().Bind(() => ((Reading)presence.Source).Value);
            }
        }

        private sealed class CodeDetector : PresenceDetector
        {
            /// <summary>Detects the entity used to exercise authored initialization.</summary>
            protected override void OnStart()
            {
                Detect("one", TestKind);
            }
        }

        private static readonly Kind TestKind = new Kind("components.entity");
        private readonly List<UnityEngine.Object> _objects = new List<UnityEngine.Object>();
        private RealmSetup _setup;
        private SceneDetector _source;
        private SceneInitializer _initializer;

        /// <summary>Creates an inactive authored source beneath a running, configured realm.</summary>
        [SetUp]
        public void SetUp()
        {
            // Set up the source while it is inactive, before it can publish any data.
            GameObject root = new GameObject("component realm");
            _objects.Add(root);
            root.SetActive(false);
            _setup = root.AddComponent<RealmSetup>();
            GameObject owner = new GameObject("component source");
            owner.SetActive(false);
            owner.transform.SetParent(root.transform, false);
            _source = owner.AddComponent<SceneDetector>();
            owner.AddComponent<AnchorSetup>();
            _initializer = owner.AddComponent<SceneInitializer>();
            root.SetActive(true);
            _setup.StartRealm();

            // The initializer connects the trait on each copy of this root to source data.
            GameObject prefab = new GameObject("authored root");
            _objects.Add(prefab);
            prefab.SetActive(false);
            Ghost ghost = prefab.AddComponent<TextGhost>();
            ManifestationBlueprint blueprint = ScriptableObject.CreateInstance<ManifestationBlueprint>();
            _objects.Add(blueprint);
            blueprint.Configure(TestKind, ghost, null, null);
            _setup.Realm.RegisterManifestationBlueprint(blueprint);
        }

        /// <summary>Releases realms, source components and authored roots.</summary>
        [TearDown]
        public void TearDown()
        {
            foreach (UnityEngine.Object value in _objects)
            {
                if (value != null)
                {
                    UnityEngine.Object.DestroyImmediate(value);
                }
            }
            _objects.Clear();
        }

        /// <summary>An authored initializer binds its reading before availability observers see the root.</summary>
        [Test]
        public void Initializer_BindsFirstReadingBeforeAvailability()
        {
            // Arrange
            string observed = null;
            using (_setup.Realm.Query().OnAvailable(ghost => observed = ((Ghost)ghost).GetComponent<TextTrait>().Value))
            {
                // Act
                ActivateSource();

                // Assert
                Assert.That(observed, Is.EqualTo("first"));
            }
        }

        /// <summary>Replacing a source updates the already-authored trait on the retained Ghost.</summary>
        [Test]
        public void Initializer_RebindsRetainedGhostWhenSourceChanges()
        {
            // Arrange
            ActivateSource();
            TextTrait trait = _source.Current.Root.GetComponent<TextTrait>();

            // Act
            _source.Source = new Reading { Value = "replacement" };
            _source.Publish();
            _setup.Realm.Update();

            // Assert
            Assert.That(trait.Value, Is.EqualTo("replacement"));
        }

        /// <summary>A local initializer overrides only its own Anchor's mapping.</summary>
        [Test]
        public void LocalMapping_DoesNotReplaceRealmRegistration()
        {
            // Arrange
            _setup.Realm.RegisterPresenceInitializer<TextGhost>(TestKind,
                (presence, root) => root.GetComponent<TextTrait>().Bind(() => "realm mapping"));

            // Act
            ActivateSource();
            _setup.Realm.GetOrCreateAnchor("code").AddDetector(new CodeDetector());
            Ghost code = (Ghost)_setup.Realm.Query().InAnchor("code").Single();

            // Assert
            Assert.That(new[] { _source.Current.Root.GetComponent<TextTrait>().Value, code.GetComponent<TextTrait>().Value },
                Is.EqualTo(new[] { "first", "realm mapping" }));
        }

        /// <summary>A component restart invalidates its saved dispatcher for the previous activation.</summary>
        [Test]
        public void Restart_RejectsDispatchFromPreviousActivation()
        {
            // Arrange
            ActivateSource();
            Action<Action> stale = _source.Captured;
            RestartSource();
            List<string> callbacks = new List<string>();

            // Act
            stale(() => callbacks.Add("stale"));
            _source.Captured(() => callbacks.Add("current"));
            _setup.Realm.Update();

            // Assert
            Assert.That(callbacks, Is.EqualTo(new[] { "current" }));
        }

        /// <summary>Disposing the runtime Anchor releases both authored components' bound context.</summary>
        [Test]
        public void DisposeAnchor_ReleasesDetectorAndInitializerContext()
        {
            // Arrange
            ActivateSource();

            // Act
            _source.Anchor.Dispose();

            // Assert
            Assert.That(new[] { _source.Anchor, _initializer.Anchor }, Is.All.Null);
        }

        /// <summary>Disabling the detector component releases the population it owns.</summary>
        [Test]
        public void DisableComponent_ReleasesDetectorPopulation()
        {
            // Arrange
            ActivateSource();

            // Act
            _source.enabled = false;

            // Assert
            Assert.That(_setup.Realm.Query().Count, Is.Zero);
        }

        /// <summary>The component can republish its population after an update failure stops it.</summary>
        [Test]
        public void UpdateFailure_StopsAndCanRestart()
        {
            // Arrange
            ActivateSource();
            _source.BeforeRead = () => throw new InvalidOperationException("component update failed");
            LogAssert.Expect(LogType.Exception, new Regex("component update failed"));

            // Act. Recover through the same component registration.
            _setup.Realm.Update();
            int populationAfterFailure = _setup.Realm.Query().Count;
            _source.BeforeRead = null;
            RestartSource();

            // Assert
            Assert.That(new[] { populationAfterFailure, _setup.Realm.Query().Count }, Is.EqualTo(new[] { 0, 1 }));
        }

        /// <summary>A restart can recover the same Presence after an authored initializer fails.</summary>
        [Test]
        public void InitializerFailure_NewAttachmentRecoversRetainedPresence()
        {
            // Arrange
            ActivateSource();
            Presence original = _source.Current;
            _initializer.Fail = true;
            LogAssert.Expect(LogType.Exception, new Regex("Initialize Ghost.*mapping failed"));
            RestartSource();
            _initializer.Fail = false;

            // Act
            RestartSource();
            _setup.Realm.Update();

            // Assert
            Assert.That(_setup.Realm.Query().Single(), Is.SameAs(original.Root));
        }

        private void ActivateSource()
        {
            _source.gameObject.SetActive(true);
            _setup.Realm.Update();
        }

        private void RestartSource()
        {
            _source.GetComponent<AnchorSetup>().Anchor.RestartDetector(_source.Detector);
        }
    }
}
