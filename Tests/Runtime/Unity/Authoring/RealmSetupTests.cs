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
        private static readonly string[] AutomaticallyStartsUpdatesAndStopsChecks =
        {
            "PublishesAtStart",
            "UpdatesOnNextFrame",
            "DisableClearsRealm",
            "DisableClearsAnchor",
            "DisableClearsPopulation"
        };

        private static readonly string[] CancelsAutomaticStartChecks =
        {
            "AutomaticStartCanceled",
            "ExplicitStartPublishes"
        };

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
        /// <param name="check">The observed result to verify.</param>
        [TestCase("DistinctRealms")]
        [TestCase("OuterOwnsItsPopulation")]
        [TestCase("GlobalQueryCombinesPopulations")]
        [TestCase("StopClearsOuterRealm")]
        [TestCase("InnerPopulationSurvives")]
        [TestCase("GlobalQueryExcludesStoppedRealm")]
        public void NestedRealms_OwnIndependentPopulations(string check)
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

            switch (check)
            {
                case "DistinctRealms":
                    Assert.That(outer, Is.Not.SameAs(inner).And.Not.SameAs(Realm.Default));
                    return;
                case "OuterOwnsItsPopulation":
                    Assert.That(outerPopulation, Is.EqualTo(1));
                    return;
                case "GlobalQueryCombinesPopulations":
                    Assert.That(combinedPopulation, Is.EqualTo(2));
                    return;
            }

            // Act
            environment.StopRealm();

            // Assert
            switch (check)
            {
                case "StopClearsOuterRealm":
                    Assert.That(environment.Realm, Is.Null);
                    break;
                case "InnerPopulationSurvives":
                    Assert.That(inner.Query().Count, Is.EqualTo(1));
                    break;
                case "GlobalQueryExcludesStoppedRealm":
                    Assert.That(Query.All().OfKind(TestKind).Count, Is.EqualTo(1));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
            }
        }

        /// <summary>
        /// An anchor enabled on demand configures its root and data trait before detection, once per realm lifetime.
        /// </summary>
        /// <param name="check">The observed result to verify.</param>
        [TestCase("ConfigurationCallsByLifecycle")]
        [TestCase("ReattachedRootUsesConfiguration")]
        [TestCase("ReplacementRealmUsesConfiguration")]
        public void EnabledAnchor_ConfiguresPresenceOncePerRealmLifetime(string check)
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

            if (check == "ReattachedRootUsesConfiguration")
            {
                Assert.That(reattachedValue, Is.EqualTo("one"));
                return;
            }

            setup.StopRealm();
            setup.StartRealm();

            // Assert
            switch (check)
            {
                case "ConfigurationCallsByLifecycle":
                    Assert.That(new[] { beforeEnable, afterEnable, afterReattach, configurator.Calls },
                        Is.EqualTo(new[] { 0, 1, 1, 2 }));
                    break;
                case "ReplacementRealmUsesConfiguration":
                    Assert.That(ReadConfiguredPresence(setup.Realm), Is.EqualTo("one"));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
            }
        }

        /// <summary>
        /// Moving a live anchor preserves detector and initializer context until disabled; re-enabling binds both to the new
        /// realm.
        /// </summary>
        /// <param name="check">The observed result to verify.</param>
        [TestCase("MoveRetainsContext")]
        [TestCase("OldOwnerRetainsPopulation")]
        [TestCase("NewOwnerHasNoPopulationYet")]
        [TestCase("DisableClearsContexts")]
        [TestCase("DisableClearsOldPopulation")]
        [TestCase("ReenableEstablishesNewOwner")]
        [TestCase("InitializerUsesNewAnchor")]
        [TestCase("DetectorUsesNewAnchor")]
        [TestCase("ReenableRestoresPopulation")]
        public void ReparentedAnchor_ReenableTransfersOwnership(string check)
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

            switch (check)
            {
                case "MoveRetainsContext":
                    Assert.That(movedContexts, Is.All.SameAs(original));
                    return;
                case "OldOwnerRetainsPopulation":
                    Assert.That(oldPopulationAfterMove, Is.EqualTo(1));
                    return;
                case "NewOwnerHasNoPopulationYet":
                    Assert.That(newPopulationAfterMove, Is.Zero);
                    return;
            }

            anchorSetup.enabled = false;
            Anchor[] disabledContexts = { anchorSetup.Anchor, initializer.Anchor, originalDetector.Anchor };
            int oldPopulationAfterDisable = first.Realm.Query().Count;

            switch (check)
            {
                case "DisableClearsContexts":
                    Assert.That(disabledContexts, Is.All.Null);
                    return;
                case "DisableClearsOldPopulation":
                    Assert.That(oldPopulationAfterDisable, Is.Zero);
                    return;
            }

            anchorSetup.enabled = true;
            first.StopRealm();

            // Assert
            switch (check)
            {
                case "ReenableEstablishesNewOwner":
                    Assert.That(anchorSetup.Anchor.Realm, Is.SameAs(second.Realm));
                    break;
                case "InitializerUsesNewAnchor":
                    Assert.That(initializer.Anchor, Is.SameAs(anchorSetup.Anchor));
                    break;
                case "DetectorUsesNewAnchor":
                    Assert.That(anchorSetup.Anchor.Detectors[0].Anchor, Is.SameAs(anchorSetup.Anchor));
                    break;
                case "ReenableRestoresPopulation":
                    Assert.That(second.Realm.Query().Count, Is.EqualTo(1));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
            }
        }

        /// <summary>
        /// A failed provider startup releases its partial realm so applications can correct the source and retry.
        /// </summary>
        /// <param name="check">The observed result to verify.</param>
        [TestCase("FailurePropagates")]
        [TestCase("FailureClearsRealm")]
        [TestCase("FailureClearsAnchor")]
        [TestCase("RetryRestoresPopulation")]
        public void StartupFailure_ReleasesRealmAndAllowsRetry(string check)
        {
            // Arrange
            RealmSetup setup = CreateRealm("retry");
            bool fail = true;
            TestProvider provider = CreateAnchor(setup,
                () => fail ? (PresenceDetector)new FailingDetector() : new PublishingDetector());
            setup.gameObject.SetActive(true);

            // Act. Attempt startup and retry with a working provider.
            Exception error = null;
            try
            {
                setup.StartRealm();
            }
            catch (InvalidOperationException failure)
            {
                error = failure;
            }
            Realm failedRealm = setup.Realm;
            Anchor failedAnchor = provider.GetComponent<AnchorSetup>().Anchor;

            switch (check)
            {
                case "FailurePropagates":
                    Assert.That(error, Is.TypeOf<InvalidOperationException>());
                    return;
                case "FailureClearsRealm":
                    Assert.That(failedRealm, Is.Null);
                    return;
                case "FailureClearsAnchor":
                    Assert.That(failedAnchor, Is.Null);
                    return;
            }
            fail = false;
            setup.StartRealm();

            // Assert
            if (check != "RetryRestoresPopulation")
            {
                throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
            }

            Assert.That(setup.Realm.Query().Count, Is.EqualTo(1));
        }

        /// <summary>
        /// Enabling a prefab starts and updates its detector without manual calls; disabling releases its population.
        /// </summary>
        /// <param name="check">The observed result to verify.</param>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator EnabledPrefab_AutomaticallyStartsUpdatesAndStops(
            [ValueSource(nameof(AutomaticallyStartsUpdatesAndStopsChecks))] string check)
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

            if (check == "PublishesAtStart")
            {
                Assert.That(startedId, Is.EqualTo("first"));
                yield break;
            }

            currentId = "second";
            yield return null;
            string updatedId = realm.Query().Single().Key.EntityId;

            if (check == "UpdatesOnNextFrame")
            {
                Assert.That(updatedId, Is.EqualTo("second"));
                yield break;
            }

            setup.gameObject.SetActive(false);

            // Assert
            switch (check)
            {
                case "DisableClearsRealm":
                    Assert.That(setup.Realm, Is.Null);
                    break;
                case "DisableClearsAnchor":
                    Assert.That(provider.GetComponent<AnchorSetup>().Anchor, Is.Null);
                    break;
                case "DisableClearsPopulation":
                    Assert.That(realm.Query().Count, Is.Zero);
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
            }
        }

        /// <summary>
        /// An explicit stop cancels pending automatic startup while preserving the configuration for a later manual start.
        /// </summary>
        /// <param name="check">The observed result to verify.</param>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator StopBeforeFirstUpdate_CancelsAutomaticStart(
            [ValueSource(nameof(CancelsAutomaticStartChecks))] string check)
        {
            // Arrange
            RealmSetup setup = CreateRealm("pending");
            CreateAnchor(setup, () => new PublishingDetector());

            // Act. Cancel automatic startup before Unity's first update.
            setup.gameObject.SetActive(true);
            setup.StopRealm();
            yield return null;
            Realm automaticRealm = setup.Realm;

            if (check == "AutomaticStartCanceled")
            {
                Assert.That(automaticRealm, Is.Null);
                yield break;
            }
            setup.StartRealm();

            // Assert
            if (check != "ExplicitStartPublishes")
            {
                throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
            }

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
