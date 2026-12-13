using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Tests
{
    /// <summary>
    /// Exercises prefab realm ownership and the public provider/configurator lifecycle.
    /// </summary>
    public sealed class RealmSetupTests
    {
        private sealed class TestProvider : MonoBehaviour, IDetectorProvider
        {
            internal Func<PresenceDetector> Factory;

            /// <summary>
            /// Creates the detector selected by the application scenario.
            /// </summary>
            /// <returns>The detector created by the configured test factory.</returns>
            public PresenceDetector CreateDetector()
            {
                return Factory();
            }
        }

        private sealed class TestConfigurator : MonoBehaviour, IRealmConfigurator
        {
            internal int Calls;

            /// <summary>
            /// Registers a typed root and trait before the detector publishes data.
            /// </summary>
            /// <param name="realm">The Realm being configured before its detectors start.</param>
            public void ConfigureRealm(Realm realm)
            {
                Calls++;
                realm.RegisterPresenceInitializer<TextGhost>(TestKind,
                    (presence, root) => root.GetComponent<TextTrait>().Bind(() => presence.Key.EntityId));
            }
        }

        private sealed class PublishingDetector : PresenceDetector
        {
            /// <summary>Publishes the typed root used to verify authored Realm configuration.</summary>
            protected override void OnStart()
            {
                GetOrCreate<TextGhost>("one", TestKind);
            }
        }

        private sealed class ReadingDetector : PresenceDetector
        {
            /// <summary>Detects the entity whose source reading is mapped by the configured initializer.</summary>
            protected override void OnStart()
            {
                Detect("one", TestKind);
            }
        }

        private sealed class CurrentEntityDetector : PresenceDetector
        {
            private readonly Func<string> _readId;
            private string _previousId;

            internal CurrentEntityDetector(Func<string> readId)
            {
                _readId = readId;
            }

            /// <summary>Publishes the currently selected source entity during startup.</summary>
            protected override void OnStart()
            {
                OnUpdate();
            }

            /// <summary>Retires a changed source identity and detects the current entity.</summary>
            protected override void OnUpdate()
            {
                string id = _readId();
                if (_previousId != null && _previousId != id)
                {
                    Disappear(TestKind, _previousId);
                }

                Detect(id, TestKind);
                _previousId = id;
            }
        }

        private sealed class ContextInitializer : GhostInitializer
        {
            /// <summary>Accepts initialization without bindings so the scenario can inspect the initializer context.</summary>
            /// <param name="presence">The detected presence being initialized.</param>
            /// <param name="ghost">The root created for the detected presence.</param>
            protected override void Initialize(Presence presence, Ghost ghost)
            {
            }
        }

        private sealed class FailingDetector : PresenceDetector
        {
            /// <summary>Raises a startup failure to verify authored setup cleanup and error reporting.</summary>
            protected override void OnStart()
            {
                throw new InvalidOperationException("source startup failed");
            }
        }

        private static readonly Kind TestKind = new Kind("setup.entity");
        private readonly List<UnityEngine.Object> _objects = new List<UnityEngine.Object>();

        /// <summary>
        /// Releases the scene objects and their owned realms after each scenario.
        /// </summary>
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
        /// Nested prefab realms may reuse anchor IDs; stopping the parent realm leaves the child population usable.
        /// </summary>
        [Test]
        public void NestedRealms_OwnIndependentPopulations()
        {
            // Arrange. Each setup owns its own tracked objects, even when the setups are nested in the scene.
            RealmSetup environment = CreateRealm("environment");
            RealmSetup screen = CreateRealm("screen");
            screen.transform.SetParent(environment.transform, false);
            CreateAnchor(environment, () => new PublishingDetector());
            CreateAnchor(screen, () => new PublishingDetector());

            environment.gameObject.SetActive(true);
            screen.gameObject.SetActive(true);
            environment.StartRealm();
            screen.StartRealm();
            Realm outer = environment.Realm;
            Realm inner = screen.Realm;
            int outerPopulation = outer.Query().Count;
            int combinedPopulation = Query.All().OfKind(TestKind).Count;

            // Act
            environment.StopRealm();

            // Assert
            Assert.That(outer, Is.Not.SameAs(inner).And.Not.SameAs(Realm.Default));
            Assert.That(outerPopulation, Is.EqualTo(1));
            Assert.That(combinedPopulation, Is.EqualTo(2));
            Assert.That(environment.Realm, Is.Null);
            Assert.That(inner.Query().Count, Is.EqualTo(1));
            Assert.That(Query.All().OfKind(TestKind).Count, Is.EqualTo(1));
        }

        /// <summary>
        /// An anchor enabled on demand configures its root and data trait before detection, once per realm lifetime.
        /// </summary>
        [Test]
        public void EnabledAnchor_ConfiguresPresenceOncePerRealmLifetime()
        {
            // Arrange
            RealmSetup setup = CreateRealm("on-demand source");
            TestProvider provider = CreateAnchor(setup, () => new ReadingDetector());
            TestConfigurator configurator = provider.gameObject.AddComponent<TestConfigurator>();
            provider.gameObject.SetActive(false);

            setup.gameObject.SetActive(true);
            setup.StartRealm();
            int beforeEnable = configurator.Calls;

            // Act. Attach twice to one Realm, then attach to its replacement.
            provider.gameObject.SetActive(true);
            int afterEnable = configurator.Calls;

            provider.gameObject.SetActive(false);
            provider.gameObject.SetActive(true);
            int afterReattach = configurator.Calls;
            string reattachedValue = ReadConfiguredPresence(setup.Realm);

            setup.StopRealm();
            setup.StartRealm();

            // Assert
            Assert.That(new[] { beforeEnable, afterEnable, afterReattach, configurator.Calls },
                Is.EqualTo(new[] { 0, 1, 1, 2 }));
            Assert.That(reattachedValue, Is.EqualTo("one"));
            Assert.That(ReadConfiguredPresence(setup.Realm), Is.EqualTo("one"));
        }

        /// <summary>
        /// Moving a live anchor preserves detector and initializer context until disabled; re-enabling binds both to the new
        /// realm.
        /// </summary>
        [Test]
        public void ReparentedAnchor_ReenableTransfersOwnership()
        {
            // Arrange
            RealmSetup first = CreateRealm("original realm");
            RealmSetup second = CreateRealm("next realm");
            TestProvider provider = CreateAnchor(first, () => new PublishingDetector());
            AnchorSetup anchorSetup = provider.GetComponent<AnchorSetup>();
            ContextInitializer initializer = provider.gameObject.AddComponent<ContextInitializer>();

            first.gameObject.SetActive(true);
            first.StartRealm();
            Anchor original = anchorSetup.Anchor;
            PresenceDetector originalDetector = original.Detectors[0];
            second.gameObject.SetActive(true);

            // Act. Move the running Anchor, then re-enable it under its new owner.
            provider.transform.SetParent(second.transform, false);
            second.StartRealm();
            Anchor[] movedContexts = { anchorSetup.Anchor, initializer.Anchor, originalDetector.Anchor };
            int oldPopulationAfterMove = first.Realm.Query().Count;
            int newPopulationAfterMove = second.Realm.Query().Count;

            anchorSetup.enabled = false;
            Anchor[] disabledContexts = { anchorSetup.Anchor, initializer.Anchor, originalDetector.Anchor };
            int oldPopulationAfterDisable = first.Realm.Query().Count;

            anchorSetup.enabled = true;
            first.StopRealm();

            // Assert
            Assert.That(movedContexts, Is.All.SameAs(original));
            Assert.That(oldPopulationAfterMove, Is.EqualTo(1));
            Assert.That(newPopulationAfterMove, Is.Zero);
            Assert.That(disabledContexts, Is.All.Null);
            Assert.That(oldPopulationAfterDisable, Is.Zero);
            Assert.That(anchorSetup.Anchor.Realm, Is.SameAs(second.Realm));
            Assert.That(initializer.Anchor, Is.SameAs(anchorSetup.Anchor));
            Assert.That(anchorSetup.Anchor.Detectors[0].Anchor, Is.SameAs(anchorSetup.Anchor));
            Assert.That(second.Realm.Query().Count, Is.EqualTo(1));
        }

        /// <summary>
        /// A failed provider startup releases its partial realm so applications can correct the source and retry.
        /// </summary>
        [Test]
        public void StartupFailure_ReleasesRealmAndAllowsRetry()
        {
            // Arrange
            RealmSetup setup = CreateRealm("retry");
            bool fail = true;
            TestProvider provider = CreateAnchor(setup,
                () => fail ? (PresenceDetector)new FailingDetector() : new PublishingDetector());
            setup.gameObject.SetActive(true);

            // Act. Attempt startup and retry with a working provider.
            Exception error = Assert.Catch(() => setup.StartRealm());
            Realm failedRealm = setup.Realm;
            Anchor failedAnchor = provider.GetComponent<AnchorSetup>().Anchor;
            fail = false;
            setup.StartRealm();

            // Assert
            Assert.That(error, Is.TypeOf<InvalidOperationException>());
            Assert.That(failedRealm, Is.Null);
            Assert.That(failedAnchor, Is.Null);
            Assert.That(setup.Realm.Query().Count, Is.EqualTo(1));
        }

        /// <summary>
        /// Enabling a prefab starts and updates its detector without manual calls; disabling releases its population.
        /// </summary>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator EnabledPrefab_AutomaticallyStartsUpdatesAndStops()
        {
            // Arrange
            RealmSetup setup = CreateRealm("automatic lifecycle");
            string currentId = "first";
            TestProvider provider = CreateAnchor(setup, () => new CurrentEntityDetector(() => currentId));

            // Act. Let Unity start and update the components.
            setup.gameObject.SetActive(true);
            yield return null;

            Realm realm = setup.Realm;
            string startedId = realm.Query().Single().Key.EntityId;

            currentId = "second";
            yield return null;
            string updatedId = realm.Query().Single().Key.EntityId;

            setup.gameObject.SetActive(false);

            // Assert
            Assert.That(startedId, Is.EqualTo("first"));
            Assert.That(updatedId, Is.EqualTo("second"));
            Assert.That(setup.Realm, Is.Null);
            Assert.That(provider.GetComponent<AnchorSetup>().Anchor, Is.Null);
            Assert.That(realm.Query().Count, Is.Zero);
        }

        /// <summary>
        /// An explicit stop cancels pending automatic startup while preserving the configuration for a later manual start.
        /// </summary>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator StopBeforeFirstUpdate_CancelsAutomaticStart()
        {
            // Arrange
            RealmSetup setup = CreateRealm("pending");
            CreateAnchor(setup, () => new PublishingDetector());

            // Act. Cancel automatic startup before Unity's first update.
            setup.gameObject.SetActive(true);
            setup.StopRealm();
            yield return null;
            Realm automaticRealm = setup.Realm;
            setup.StartRealm();

            // Assert
            Assert.That(automaticRealm, Is.Null);
            Assert.That(setup.Realm.Query().Count, Is.EqualTo(1));
        }

        private RealmSetup CreateRealm(string name)
        {
            GameObject root = new GameObject(name);
            _objects.Add(root);
            // Finish setting up the inactive prefab before Unity can start it.
            root.SetActive(false);
            return root.AddComponent<RealmSetup>();
        }

        private TestProvider CreateAnchor(RealmSetup realm, Func<PresenceDetector> factory)
        {
            GameObject owner = new GameObject("source");
            _objects.Add(owner);
            owner.transform.SetParent(realm.transform, false);
            TestProvider provider = owner.AddComponent<TestProvider>();
            provider.Factory = factory;
            owner.AddComponent<AnchorSetup>();
            return provider;
        }

        private static string ReadConfiguredPresence(Realm realm)
        {
            TextGhost ghost = realm.Query().Single() as TextGhost;
            return ghost == null ? null : ghost.GetComponent<TextTrait>()?.Value;
        }

    }
}
