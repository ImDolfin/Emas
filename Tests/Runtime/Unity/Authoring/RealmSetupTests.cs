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
            /// <summary>Creates a detector for this provider.</summary>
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
            /// <summary>Counts the completed configuration callbacks.</summary>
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

            /// <summary>Creates a detector that follows a changing source identity.</summary>
            /// <param name="readId">Returns the current entity ID.</param>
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

        /// <summary>Stopping an outer prefab Realm leaves its nested Realm's population available.</summary>
        [Test]
        public void StopRealm_PreservesNestedRealmPopulation()
        {
            // Arrange. Use the same Anchor and entity identity in each Realm.
            RealmSetup outer = CreateRealm("environment");
            RealmSetup inner = CreateRealm("screen");
            inner.transform.SetParent(outer.transform, false);
            CreateAnchor(outer, () => new PublishingDetector());
            CreateAnchor(inner, () => new PublishingDetector());
            StartPrefab(outer);
            StartPrefab(inner);
            IGhost survivor = inner.Realm.Query().Single();

            // Act
            outer.StopRealm();

            // Assert
            Assert.That(Query.All().OfKind(TestKind).Single(), Is.SameAs(survivor));
        }

        /// <summary>A late Anchor configures typed Ghosts once per Realm lifetime.</summary>
        [Test]
        public void LateAnchor_ConfiguresOncePerRealmLifetime()
        {
            // Arrange
            RealmSetup setup = CreateRealm("on-demand source");
            TestProvider provider = CreateAnchor(setup, () => new ReadingDetector());
            TestConfigurator configurator = provider.gameObject.AddComponent<TestConfigurator>();
            provider.gameObject.SetActive(false);
            StartPrefab(setup);
            int beforeAttach = configurator.Calls;

            // Act. Attach twice to one Realm and once to its replacement.
            provider.gameObject.SetActive(true);
            int firstAttach = configurator.Calls;
            string firstReading = ReadText(setup.Realm);
            provider.gameObject.SetActive(false);
            provider.gameObject.SetActive(true);
            int reattach = configurator.Calls;
            setup.StopRealm();
            setup.StartRealm();

            // Assert. The callback follows attachment, while the mapping is available in both Realm lifetimes.
            Assert.That(new[] { beforeAttach, firstAttach, reattach, configurator.Calls },
                Is.EqualTo(new[] { 0, 1, 1, 2 }));
            Assert.That(new[] { firstReading, ReadText(setup.Realm) }, Is.All.EqualTo("one"));
        }

        /// <summary>Reparenting a running Anchor preserves its owner until the component is re-enabled.</summary>
        [Test]
        public void MoveAnchor_KeepsOwnershipUntilReenabled()
        {
            // Arrange
            RealmSetup original = CreateRealm("original");
            RealmSetup destination = CreateRealm("destination");
            TestProvider provider = CreateAnchor(original, () => new PublishingDetector());
            StartPrefab(original);
            StartPrefab(destination);
            AnchorSetup anchor = provider.GetComponent<AnchorSetup>();

            // Act
            anchor.transform.SetParent(destination.transform, false);

            // Assert
            Assert.That(anchor.Anchor.Realm, Is.SameAs(original.Realm));
        }

        /// <summary>Re-enabling a moved Anchor transfers the detector and initializer to the destination Realm.</summary>
        [Test]
        public void ReenableMovedAnchor_AttachesToDestinationRealm()
        {
            // Arrange
            RealmSetup original = CreateRealm("original");
            RealmSetup destination = CreateRealm("destination");
            TestProvider provider = CreateAnchor(original, () => new PublishingDetector());
            ContextInitializer initializer = provider.gameObject.AddComponent<ContextInitializer>();
            StartPrefab(original);
            StartPrefab(destination);
            AnchorSetup anchor = provider.GetComponent<AnchorSetup>();
            anchor.transform.SetParent(destination.transform, false);
            anchor.enabled = false;

            // Act
            anchor.enabled = true;

            // Assert
            Assert.That(new[] { anchor.Anchor.Realm, initializer.Anchor.Realm, anchor.Anchor.Detectors[0].Anchor.Realm },
                Is.All.SameAs(destination.Realm));
        }

        /// <summary>A failed provider startup leaves no partial Realm or Anchor and allows a retry.</summary>
        [Test]
        public void StartupFailure_ReleasesOwnershipAndAllowsRetry()
        {
            // Arrange
            RealmSetup setup = CreateRealm("retry");
            bool fail = true;
            TestProvider provider = CreateAnchor(setup,
                () => fail ? (PresenceDetector)new FailingDetector() : new PublishingDetector());
            setup.gameObject.SetActive(true);

            // Act. Correct the failed provider and retry with the same setup.
            Exception error = RecordStartupFailure(setup);
            bool released = setup.Realm == null && provider.GetComponent<AnchorSetup>().Anchor == null;
            fail = false;
            setup.StartRealm();

            // Assert
            Assert.That((error?.GetType(), released, setup.Realm.Query().Count),
                Is.EqualTo((typeof(InvalidOperationException), true, 1)));
        }

        /// <summary>An enabled prefab publishes source changes through Unity updates.</summary>
        /// <returns>An iterator that lets Unity start and tick the components.</returns>
        [UnityTest]
        public IEnumerator EnabledPrefab_StartsAndUpdatesAutomatically()
        {
            // Arrange
            RealmSetup setup = CreateRealm("automatic lifecycle");
            string currentId = "first";
            CreateAnchor(setup, () => new CurrentEntityDetector(() => currentId));
            setup.gameObject.SetActive(true);
            yield return null;

            // Act
            currentId = "second";
            yield return null;

            // Assert
            Assert.That(setup.Realm.Query().Single().Key.EntityId, Is.EqualTo("second"));
        }

        /// <summary>Disabling a prefab releases the population its Realm owns.</summary>
        [Test]
        public void DisablePrefab_ReleasesItsPopulation()
        {
            // Arrange
            RealmSetup setup = CreateRealm("disabled prefab");
            CreateAnchor(setup, () => new PublishingDetector());
            StartPrefab(setup);
            Realm realm = setup.Realm;

            // Act
            setup.gameObject.SetActive(false);

            // Assert
            Assert.That(realm.Query().Count, Is.Zero);
        }

        /// <summary>An explicit stop prevents the pending automatic startup on the next frame.</summary>
        /// <returns>An iterator that waits for the scheduled startup frame.</returns>
        [UnityTest]
        public IEnumerator StopBeforeFirstUpdate_CancelsAutomaticStart()
        {
            // Arrange
            RealmSetup setup = CreateRealm("pending");
            CreateAnchor(setup, () => new PublishingDetector());
            setup.gameObject.SetActive(true);

            // Act
            setup.StopRealm();
            yield return null;

            // Assert
            Assert.That(setup.Realm, Is.Null);
        }

        private static void StartPrefab(RealmSetup setup)
        {
            setup.gameObject.SetActive(true);
            setup.StartRealm();
        }

        private static string ReadText(Realm realm)
        {
            var ghost = realm.Query().Single() as TextGhost;
            return ghost?.GetComponent<TextTrait>()?.Value;
        }

        private static Exception RecordStartupFailure(RealmSetup setup)
        {
            try
            {
                setup.StartRealm();
                return null;
            }
            catch (InvalidOperationException error)
            {
                return error;
            }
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
    }
}
