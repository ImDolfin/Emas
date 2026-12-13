using System;
using NUnit.Framework;

namespace Emas.Tests
{
    /// <summary>Covers trait updates and rebinding to source readings and capabilities.</summary>
    public sealed class PresenceTraitTests : PresenceTestSetup
    {
        private interface IArticulationCapability
        {
        }

        /// <summary>
        /// Ghost-defined traits read the latest mapped values without additional detections,
        /// and the owning anchor is ready during initialization before query consumers see the entity.
        /// </summary>
        [Test]
        public void Traits_UpdateFromBoundReadersWithoutDetectorReports()
        {
            Reading proxy = new Reading(new Double3(1, 2, 3), 7);
            int initializations = 0;
            TestRealm.RegisterPresenceInitializer<PipelineGhost>(TrackedKind, (presence, root) =>
            {
                initializations++;
                Assert.That(root.Anchor.Realm, Is.SameAs(TestRealm));
                Assert.That(root.Anchor.Id, Is.EqualTo(presence.Key.AnchorId));
                root.GetComponent<PipelinePositionTrait>().Bind(() => ((Reading)presence.Source).Position);
                root.GetComponent<PipelineArticulationTrait>().Bind(() => ((Reading)presence.Source).Articulation);
            });
            Detector detector = new Detector();
            TestRealm.GetOrCreateAnchor("sdk", detector);
            int arrivals = 0;
            using (TestRealm.Query().OnAvailable(ghost =>
            {
                Assert.That(ghost.GetRequired<Spatial>().Position, Is.EqualTo(proxy.Position));
                Assert.That(((PipelineGhost)ghost).Articulation, Is.EqualTo(proxy.Articulation));
                arrivals++;
            }))
            {
                Presence presence = detector.Arrive("one", proxy);
                Ghost root = presence.Root;
                Assert.That(root.GetComponents<Trait>().Length, Is.EqualTo(3));
                Assert.That(presence.IsAvailable, Is.False);
                TestRealm.Update();
                Assert.That(arrivals, Is.EqualTo(1));

                // Readers keep getting new values without new detection reports or arrival callbacks.
                proxy.Position = new Double3(4, 5, 6);
                proxy.Articulation = 12;
                TestRealm.Update();
                Assert.That(root.GetComponent<Spatial>().Position, Is.EqualTo(proxy.Position));
                Assert.That(((PipelineGhost)root).Articulation, Is.EqualTo(12));
                Assert.That(TestRealm.TryGetPresence(presence.Key, out Presence found), Is.True);
                Assert.That(found, Is.SameAs(presence));
                Assert.That(found.Root, Is.SameAs(root));
                Assert.That(initializations, Is.EqualTo(1));
                Assert.That(arrivals, Is.EqualTo(1));
            }
        }

        /// <summary>
        /// A trait can be disabled and rebound; a returning presence reconnects its existing
        /// components and owning anchor after grace without reading the departed proxy.
        /// </summary>
        [Test]
        public void Traits_StopWhileDisabledOrMissingAndRebindOnReturn()
        {
            int reads = 0;
            int initializations = 0;
            Reading proxy = new Reading(new Double3(1, 2, 3), 0);
            TestRealm.RegisterPresenceInitializer<PipelineGhost>(TrackedKind, (presence, root) =>
            {
                initializations++;
                Reading current = (Reading)presence.Source;
                root.GetComponent<PipelinePositionTrait>().Bind(() =>
                {
                    reads++;
                    return current.Position;
                });
            });
            Detector detector = new Detector { DisappearanceGracePeriod = TimeSpan.FromSeconds(60) };
            TestRealm.GetOrCreateAnchor("sdk", detector);
            Presence presence = detector.Arrive("one", proxy);
            TestRealm.Update();
            PipelinePositionTrait trait = presence.Root.GetComponent<PipelinePositionTrait>();
            Assert.Throws<ArgumentNullException>(() => trait.Bind(null));
            trait.enabled = false;
            TestRealm.Update();
            Assert.That(reads, Is.EqualTo(1));
            trait.enabled = true;
            trait.Bind(() => new Double3(7, 8, 9));
            TestRealm.Update();
            Assert.That(presence.Root.GetComponent<Spatial>().Position, Is.EqualTo(new Double3(7, 8, 9)));

            // Clear the source when the object disappears. Read from the new source when it returns.
            detector.Lose("one");
            TestRealm.Update();
            Assert.That(reads, Is.EqualTo(1));
            Assert.That(presence.IsAvailable, Is.False);
            Assert.That(presence.Source, Is.Null);
            Assert.That(presence.Root.Anchor, Is.SameAs(detector.Anchor));
            proxy = new Reading(new Double3(10, 11, 12), 0);
            Assert.That(detector.Arrive("one", proxy), Is.SameAs(presence));
            TestRealm.Update();
            Assert.That(presence.Root.GetComponent<PipelinePositionTrait>(), Is.SameAs(trait));
            Assert.That(presence.Root.GetComponent<Spatial>().Position, Is.EqualTo(proxy.Position));
            Assert.That(initializations, Is.EqualTo(2));
            Assert.That(reads, Is.EqualTo(2));
        }

        /// <summary>
        /// A replacement SDK can bind the same Ghost traits from a different proxy shape,
        /// preserving roots and their owning anchor and reconnecting inputs before the new attachment activates.
        /// </summary>
        [Test]
        public void SourceReplacement_RebindsExistingTraitsToAnotherSdk()
        {
            Reading firstProxy = new Reading(new Double3(1, 2, 3), 7);
            PositionSdk secondSdk = new PositionSdk { Position = new Double3(4, 5, 6) };
            int initializations = 0;
            TestRealm.RegisterPresenceInitializer<PipelineGhost>(TrackedKind, (presence, root) =>
            {
                initializations++;
                PipelinePositionTrait trait = root.GetComponent<PipelinePositionTrait>();
                if (presence.Source is PositionSdk)
                {
                    trait.Bind(() => ((PositionSdk)presence.Source).Position);
                }
                else
                {
                    trait.Bind(() => ((Reading)presence.Source).Position);
                }
            });
            Detector first = new Detector { Starting = detector => detector.Arrive("one", firstProxy) };
            Anchor anchor = TestRealm.GetOrCreateAnchor("sdk", first);
            Assert.That(TestRealm.TryGetPresence(new Key("sdk", TrackedKind, "one"), out Presence presence), Is.True);
            Ghost root = presence.Root;
            PipelinePositionTrait originalTrait = root.GetComponent<PipelinePositionTrait>();
            // Keep old roots unavailable until the replacement connects their readers to its sources.
            anchor.ReplaceDetector(first, new Detector
            {
                Starting = detector =>
                {
                    Assert.That(root.IsAvailable, Is.False);
                    Assert.That(root.Anchor, Is.SameAs(anchor));
                    detector.Arrive("one", secondSdk);
                }
            });
            Assert.That(presence.Source, Is.SameAs(secondSdk));
            Assert.That(presence.Root, Is.SameAs(root));
            Assert.That(root.Anchor, Is.SameAs(anchor));
            Assert.That(root.GetComponent<PipelinePositionTrait>(), Is.SameAs(originalTrait));
            Assert.That(root.GetComponent<Spatial>().Position, Is.EqualTo(new Double3(4, 5, 6)));
            Assert.That(initializations, Is.EqualTo(2));
            // Change both SDK values to prove the reader now uses the replacement source.
            firstProxy.Position = new Double3(90, 90, 90);
            secondSdk.Position = new Double3(7, 8, 9);
            TestRealm.Update();
            Assert.That(root.GetComponent<Spatial>().Position, Is.EqualTo(new Double3(7, 8, 9)));
        }

        /// <summary>
        /// Changed capability metadata reruns input binding without adding or replacing Ghost traits.
        /// </summary>
        [Test]
        public void Detect_CapabilityChangesRebindConfiguredTraits()
        {
            int initializations = 0;
            TestRealm.RegisterPresenceInitializer<PipelineGhost>(TrackedKind, (presence, root) =>
            {
                initializations++;
                if (presence.HasCapability<IArticulationCapability>())
                {
                    root.GetComponent<PipelineArticulationTrait>().Bind(() => 12);
                }
            });
            Detector detector = new Detector();
            TestRealm.GetOrCreateAnchor("sdk", detector);
            Presence presence = detector.PublishMetadata("one", "Car");
            TestRealm.Update();
            Assert.That(((PipelineGhost)presence.Root).Articulation, Is.Zero);
            Assert.That(detector.PublishMetadata("one", "Renamed", typeof(IArticulationCapability)), Is.SameAs(presence));
            TestRealm.Update();
            Assert.That(((PipelineGhost)presence.Root).Articulation, Is.EqualTo(12));
            Assert.That(presence.Root.GetComponents<Trait>().Length, Is.EqualTo(3));
            Assert.That(presence.Name, Is.EqualTo("Renamed"));
            Assert.That(initializations, Is.EqualTo(2));
        }

        /// <summary>
        /// A reader that removes its entity cannot apply a stale value.
        /// </summary>
        [Test]
        public void ReaderRemoval_PreventsStaleValueApplication()
        {
            Detector detector = new Detector();
            TestRealm.RegisterPresenceInitializer<PipelineGhost>(TrackedKind, (presence, root) =>
            {
                root.GetComponent<PipelinePositionTrait>().Bind(() =>
                {
                    // A reader can remove its own object before returning a value.
                    Assert.Throws<InvalidOperationException>(TestRealm.Update);
                    detector.Lose(presence.Key.EntityId);
                    return new Double3(1, 2, 3);
                });
            });
            TestRealm.GetOrCreateAnchor("sdk", detector);
            Presence presence = detector.PublishMetadata("one", null);
            Spatial spatial = presence.Root.GetComponent<Spatial>();
            TestRealm.Update();
            Assert.That(presence.IsRemoved, Is.True);
            Assert.That(spatial.HasPosition, Is.False);
        }
    }
}
