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
            internal string Value = "first";
        }

        private sealed class SceneDetector : PresenceDetectorComponent
        {
            internal Reading Source = new Reading();
            internal Presence Current;
            internal Action BeforeRead;
            internal Action<Action> Captured;
            internal int Starts;
            internal int Stops;

            internal int OwnedCount
            {
                get
                {
                    return OwnedPresences.Count;
                }
            }

            internal void Publish()
            {
                Current = Detect("one", TestKind, source: Source);
            }

            internal void Remove()
            {
                Disappear(TestKind, "one");
            }

            internal void Queue(Action action)
            {
                Dispatch(action);
            }

            /// <summary>Verifies bound ownership, captures the current dispatcher and publishes the initial reading.</summary>
            protected override void OnStart()
            {
                Assert.That(Anchor, Is.Not.Null);
                Assert.That(Realm, Is.SameAs(Anchor.Realm));
                Starts++;
                Captured = CaptureDispatcher();
                Publish();
            }

            /// <summary>Runs the configured action before bound traits read the source.</summary>
            protected override void OnUpdate()
            {
                BeforeRead?.Invoke();
            }

            /// <summary>Verifies ownership remains available during shutdown and counts the callback.</summary>
            protected override void OnStop()
            {
                Assert.That(Anchor, Is.Not.Null);
                Assert.That(Realm, Is.SameAs(Anchor.Realm));
                Stops++;
            }
        }

        private sealed class SceneInitializer : GhostInitializer
        {
            internal int Calls;
            internal bool Fail;

            /// <summary>
            /// Checks initializer ownership and binds the source value, or raises the configured mapping failure.
            /// </summary>
            /// <param name="presence">The detected presence being initialized.</param>
            /// <param name="ghost">The root created for the detected presence.</param>
            protected override void Initialize(Presence presence, Ghost ghost)
            {
                Assert.That(Anchor, Is.Not.Null);
                Assert.That(Realm, Is.SameAs(Anchor.Realm));
                Assert.That(Anchor.Id, Is.EqualTo(presence.Key.AnchorId));
                Assert.That(Realm.Ghosts, Does.Contain(ghost));
                Calls++;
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

        /// <summary>
        /// Local mapping sees bound Anchor/Realm context before availability, reads updated values, and reconnects the same root
        /// to a new source.
        /// </summary>
        [Test]
        public void Initializer_BindsAuthoredTraitsAndRebindsSource()
        {
            // Arrange. Confirm the fixture starts detached.
            Assert.That(_initializer.Anchor, Is.Null);
            Assert.That(_initializer.Realm, Is.Null);
            Assert.That(_source.Anchor, Is.Null);
            Assert.That(_source.Realm, Is.Null);
            string observed = null;
            using (_setup.Realm.Query().OnAvailable(ghost => observed = ((Ghost)ghost).GetComponent<TextTrait>().Value))
            {
                // Act. Enable the authored source and process its first observation.
                _source.gameObject.SetActive(true);
                _setup.Realm.Update();
            }

            // Assert
            Assert.That(observed, Is.EqualTo("first"));
            Assert.That(_initializer.Anchor, Is.SameAs(_source.Anchor));
            Assert.That(_initializer.Realm, Is.SameAs(_setup.Realm));
            Assert.That(_source.Realm, Is.SameAs(_setup.Realm));
            Assert.That(_source.Detector.Anchor, Is.SameAs(_source.Anchor));
            Assert.That(_source.Detector.Realm, Is.SameAs(_setup.Realm));
            Presence presence = _source.Current;
            TextTrait trait = presence.Root.GetComponent<TextTrait>();

            // Act and assert. Update the source before reading traits in the same Realm update.
            _source.BeforeRead = () => _source.Source.Value = "updated";
            _setup.Realm.Update();
            Assert.That(trait.Value, Is.EqualTo("updated"));
            Assert.That(_initializer.Calls, Is.EqualTo(1));

            // Act and assert. Use the replacement source with the same Ghost and trait.
            _source.BeforeRead = null;
            _source.Source = new Reading { Value = "replacement" };
            _source.Publish();
            _setup.Realm.Update();
            Assert.That(_source.Current, Is.SameAs(presence));
            Assert.That(_source.Current.Root.GetComponent<TextTrait>(), Is.SameAs(trait));
            Assert.That(trait.Value, Is.EqualTo("replacement"));
            Assert.That(_initializer.Calls, Is.EqualTo(2));
            Assert.That(presence.Source, Is.SameAs(_source.Source));
        }

        /// <summary>A local initializer overrides only its Anchor; plain detectors retain the Realm fallback.</summary>
        [Test]
        public void LocalMapping_DoesNotReplaceRealmRegistration()
        {
            // Arrange
            _setup.Realm.RegisterPresenceInitializer<TextGhost>(TestKind,
                (presence, root) => root.GetComponent<TextTrait>().Bind(() => "realm mapping"));

            // Act
            _source.gameObject.SetActive(true);
            _setup.Realm.GetOrCreateAnchor("code").AddDetector(new CodeDetector());
            Ghost code = (Ghost)_setup.Realm.Query().InAnchor("code").Single();

            // Assert
            Assert.That(code.GetComponent<TextTrait>().Value, Is.EqualTo("realm mapping"));
            Assert.That(_source.Current.Root.GetComponent<TextTrait>().Value, Is.EqualTo("first"));

            // Act and assert. Detach the source and verify that it releases its context.
            _source.gameObject.SetActive(false);
            Assert.That(_initializer.Anchor, Is.Null);
            Assert.That(_initializer.Realm, Is.Null);
            Assert.That(_source.Anchor, Is.Null);
            Assert.That(_source.Realm, Is.Null);

            // Act and assert. Reattach without the local initializer and use the Realm initializer.
            _initializer.enabled = false;
            _source.gameObject.SetActive(true);
            Assert.That(_source.Current.Root.GetComponent<TextTrait>().Value, Is.EqualTo("realm mapping"));
            Assert.That(_initializer.Calls, Is.EqualTo(1));
            Assert.That(_initializer.Anchor, Is.Null);
            Assert.That(_initializer.Realm, Is.Null);
        }

        /// <summary>
        /// Restart retains bound context and identities; direct Anchor disposal releases initializer and detector context.
        /// </summary>
        [Test]
        public void Restart_UsesTheExistingDetectorLifecycle()
        {
            // Arrange
            _source.gameObject.SetActive(true);
            Presence original = _source.Current;
            Action<Action> stale = _source.Captured;

            // Act. Restart must ignore old queued work and old saved dispatchers.
            _source.Queue(() => _source.Source.Value = "stale queued work");
            _source.GetComponent<AnchorSetup>().Anchor.RestartDetector(_source.Detector);
            int called = 0;
            stale(() => called++);
            _source.Captured(() => called++);
            _source.Queue(() => called++);
            _setup.Realm.Update();

            // Assert
            Assert.That(called, Is.EqualTo(2));
            Assert.That(_source.Current, Is.SameAs(original));
            Assert.That(_source.Current.Root.GetComponent<TextTrait>().Value, Is.EqualTo("first"));
            Assert.That(_source.Starts, Is.EqualTo(2));
            Assert.That(_source.Stops, Is.EqualTo(1));
            Assert.That(_source.OwnedCount, Is.EqualTo(1));
            Assert.That(_source.Anchor, Is.SameAs(_source.GetComponent<AnchorSetup>().Anchor));
            Assert.That(_initializer.Anchor, Is.SameAs(_source.Anchor));
            Assert.That(_initializer.Realm, Is.SameAs(_setup.Realm));

            // Act and assert. Dispose the anchor and verify that both components release their context.
            _source.Anchor.Dispose();
            Assert.That(_source.Anchor, Is.Null);
            Assert.That(_source.Realm, Is.Null);
            Assert.That(_initializer.Anchor, Is.Null);
            Assert.That(_initializer.Realm, Is.Null);
        }

        /// <summary>A disabled detector opts out of scene startup; enable, disable and destruction own its attachment.</summary>
        [Test]
        public void ComponentActivation_StartsAndReleasesItsAnchor()
        {
            // Arrange
            _setup.StopRealm();
            _initializer.enabled = false;
            _source.enabled = false;
            _source.gameObject.SetActive(true);

            // Act and assert. Start the Realm with the detector disabled.
            _setup.StartRealm();
            Assert.That(_setup.Realm.Anchors, Is.Empty);

            // Act and assert. Enable the detector and publish its presence.
            _source.enabled = true;
            Assert.That(_setup.Realm.Query().Count, Is.EqualTo(1));

            // Act and assert. Disable the detector and release the anchor.
            _source.enabled = false;
            Assert.That(_setup.Realm.Anchors, Is.Empty);
            Assert.That(_source.Stops, Is.EqualTo(1));

            // Act and assert. Destroy the re-enabled detector and release the anchor again.
            _source.enabled = true;
            PresenceDetector detector = _source.Detector;
            UnityEngine.Object.DestroyImmediate(_source);
            Assert.That(detector.IsAttached, Is.False);
            Assert.That(_setup.Realm.Query().Count, Is.Zero);
        }

        /// <summary>Grace configuration on the underlying detector retains a disappearing entity until it returns.</summary>
        [Test]
        public void Disappear_UsesConfiguredGraceAndRebindsOnReturn()
        {
            // Arrange
            _source.Detector.DisappearanceGracePeriod = TimeSpan.FromMinutes(1);
            _source.gameObject.SetActive(true);
            Presence original = _source.Current;

            // Act
            _source.Remove();

            // Assert
            Assert.That(_setup.Realm.Query().Count, Is.Zero);
            Assert.That(original.Source, Is.Null);

            // Act and assert. Republish within the grace period.
            _source.Publish();
            _setup.Realm.Update();
            Assert.That(_source.Current, Is.SameAs(original));
            Assert.That(_source.Current.IsAvailable, Is.True);
            Assert.That(_initializer.Calls, Is.EqualTo(2));
        }

        /// <summary>Component update failures stop their registration and release its population once.</summary>
        [Test]
        public void UpdateFailure_StopsAndCanRestart()
        {
            // Arrange
            _source.gameObject.SetActive(true);
            _source.BeforeRead = () => throw new InvalidOperationException("component update failed");
            LogAssert.Expect(LogType.Exception, new Regex("component update failed"));

            // Act
            _setup.Realm.Update();

            // Assert
            Assert.That(_source.Detector.IsActive, Is.False);
            Assert.That(_source.Detector.LastError, Is.TypeOf<InvalidOperationException>());
            Assert.That(_setup.Realm.Query().Count, Is.Zero);
            Assert.That(_source.Stops, Is.EqualTo(1));

            // Act and assert. Clear the update error and explicitly restart the detector.
            _source.BeforeRead = null;
            _source.GetComponent<AnchorSetup>().Anchor.RestartDetector(_source.Detector);
            Assert.That(_source.Detector.LastError, Is.Null);
            Assert.That(_setup.Realm.Query().Count, Is.EqualTo(1));
        }

        /// <summary>
        /// An authored initializer failure retains its diagnostics and identity; a new attachment rebuilds bindings after the
        /// cause is corrected.
        /// </summary>
        [Test]
        public void InitializerFailure_RetainsDiagnosticsUntilNewAttachment()
        {
            // Arrange
            _source.gameObject.SetActive(true);
            _initializer.Fail = true;
            Anchor anchor = _source.GetComponent<AnchorSetup>().Anchor;
            Presence original = _source.Current;

            // Act and assert. Restart with an initializer error and inspect the retained diagnostics.
            ExpectedErrors.Verify(() => anchor.RestartDetector(_source.Detector), "Initialize Ghost.*mapping failed");
            Assert.That(_source.Detector.IsActive, Is.True);
            Assert.That(_source.Detector.LastError, Is.Null);
            Assert.That(_source.Current, Is.SameAs(original));
            Assert.That(original.LastErrorContext, Does.Contain("Initialize Ghost"));
            Assert.That(_setup.Realm.Query().Count, Is.Zero);
            Assert.That(_source.Stops, Is.EqualTo(1));

            // Act and assert. Restart successfully and verify that the diagnostics clear.
            _initializer.Fail = false;
            anchor.RestartDetector(_source.Detector);
            _setup.Realm.Update();
            Assert.That(_source.Current, Is.SameAs(original));
            Assert.That(original.IsAvailable, Is.True);
            Assert.That(original.Root.GetComponent<TextTrait>().Value, Is.EqualTo("first"));
            Assert.That(original.LastError, Is.Null);
            Assert.That(original.LastErrorContext, Is.Null);
        }
    }
}
