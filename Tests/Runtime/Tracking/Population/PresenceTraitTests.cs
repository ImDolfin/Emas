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
            // Arrange
            Reading proxy = new Reading(new Double3(1, 2, 3), 7);
            int initializations = 0;
            Anchor initializedAnchor = null;
            Double3 positionOnArrival = default(Double3);
            int articulationOnArrival = 0;
            TestRealm.RegisterPresenceInitializer<PipelineGhost>(TrackedKind, (presence, root) =>
            {
                initializations++;
                initializedAnchor = root.Anchor;
                root.GetComponent<PipelinePositionTrait>().Bind(() => ((Reading)presence.Source).Position);
                root.GetComponent<PipelineArticulationTrait>().Bind(() => ((Reading)presence.Source).Articulation);
            });
            Detector detector = new Detector();
            Anchor anchor = TestRealm.GetOrCreateAnchor("sdk", detector);
            int arrivals = 0;
            using (TestRealm.Query().OnAvailable(ghost =>
            {
                positionOnArrival = ghost.GetRequired<Spatial>().Position;
                articulationOnArrival = ((PipelineGhost)ghost).Articulation;
                arrivals++;
            }))
            {
                // Act
                Presence presence = detector.Arrive("one", proxy);
                Ghost root = presence.Root;
                TestRealm.Update();

                // Change only the source data to check that the bound readers still run.
                proxy.Position = new Double3(4, 5, 6);
                proxy.Articulation = 12;
                TestRealm.Update();

                // Assert
                Assert.That(initializedAnchor, Is.SameAs(anchor));
                Assert.That(positionOnArrival, Is.EqualTo(new Double3(1, 2, 3)));
                Assert.That(articulationOnArrival, Is.EqualTo(7));
                Assert.That(root.GetComponent<Spatial>().Position, Is.EqualTo(proxy.Position));
                Assert.That(((PipelineGhost)root).Articulation, Is.EqualTo(12));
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
            // Arrange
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

            // Act
            Assert.Throws<ArgumentNullException>(() => trait.Bind(null));
            trait.enabled = false;
            TestRealm.Update();
            int readsWhileDisabled = reads;

            trait.enabled = true;
            trait.Bind(() => new Double3(7, 8, 9));
            TestRealm.Update();
            Double3 reboundPosition = presence.Root.GetComponent<Spatial>().Position;

            // Return with new source data after the old reader is detached.
            detector.Lose("one");
            TestRealm.Update();
            object sourceWhileMissing = presence.Source;
            Anchor anchorWhileMissing = presence.Root.Anchor;

            proxy = new Reading(new Double3(10, 11, 12), 0);
            Presence recovered = detector.Arrive("one", proxy);
            TestRealm.Update();

            // Assert
            Assert.That(readsWhileDisabled, Is.EqualTo(1));
            Assert.That(reboundPosition, Is.EqualTo(new Double3(7, 8, 9)));
            Assert.That(sourceWhileMissing, Is.Null);
            Assert.That(anchorWhileMissing, Is.SameAs(detector.Anchor));
            Assert.That(recovered, Is.SameAs(presence));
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
            // Arrange
            Reading firstProxy = new Reading(new Double3(1, 2, 3), 7);
            PositionSdk secondSdk = new PositionSdk { Position = new Double3(4, 5, 6) };
            TestRealm.RegisterPresenceInitializer<PipelineGhost>(TrackedKind, (presence, root) =>
            {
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
            TestRealm.TryGetPresence(new Key("sdk", TrackedKind, "one"), out Presence presence);
            Ghost root = presence.Root;
            PipelinePositionTrait originalTrait = root.GetComponent<PipelinePositionTrait>();
            bool availableDuringStartup = true;
            Anchor anchorDuringStartup = null;

            // Act. Keep old roots unavailable until the replacement connects their readers to its sources.
            anchor.ReplaceDetector(first, new Detector
            {
                Starting = detector =>
                {
                    availableDuringStartup = root.IsAvailable;
                    anchorDuringStartup = root.Anchor;
                    detector.Arrive("one", secondSdk);
                }
            });

            // Change both sources to check that the reader uses the replacement.
            firstProxy.Position = new Double3(90, 90, 90);
            secondSdk.Position = new Double3(7, 8, 9);
            TestRealm.Update();

            // Assert
            Assert.That(availableDuringStartup, Is.False);
            Assert.That(anchorDuringStartup, Is.SameAs(anchor));
            Assert.That(presence.Root, Is.SameAs(root));
            Assert.That(root.GetComponent<PipelinePositionTrait>(), Is.SameAs(originalTrait));
            Assert.That(root.GetComponent<Spatial>().Position, Is.EqualTo(new Double3(7, 8, 9)));
        }

        /// <summary>
        /// Changed capability metadata reruns input binding without adding or replacing Ghost traits.
        /// </summary>
        [Test]
        public void Detect_CapabilityChangesRebindConfiguredTraits()
        {
            // Arrange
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

            PipelineArticulationTrait trait = presence.Root.GetComponent<PipelineArticulationTrait>();

            // Act
            Presence reported = detector.PublishMetadata("one", "Renamed", typeof(IArticulationCapability));
            TestRealm.Update();

            // Assert
            Assert.That(reported, Is.SameAs(presence));
            Assert.That(((PipelineGhost)presence.Root).Articulation, Is.EqualTo(12));
            Assert.That(presence.Root.GetComponent<PipelineArticulationTrait>(), Is.SameAs(trait));
            Assert.That(initializations, Is.EqualTo(2));
        }

        /// <summary>
        /// A reader that removes its entity cannot apply a stale value.
        /// </summary>
        [Test]
        public void ReaderRemoval_PreventsStaleValueApplication()
        {
            // Arrange
            Detector detector = new Detector();
            bool reentrantUpdateRejected = false;
            TestRealm.RegisterPresenceInitializer<PipelineGhost>(TrackedKind, (presence, root) =>
            {
                root.GetComponent<PipelinePositionTrait>().Bind(() =>
                {
                    // A reader can remove its own object before returning a value.
                    try
                    {
                        TestRealm.Update();
                    }
                    catch (InvalidOperationException)
                    {
                        reentrantUpdateRejected = true;
                    }

                    detector.Lose(presence.Key.EntityId);
                    return new Double3(1, 2, 3);
                });
            });
            TestRealm.GetOrCreateAnchor("sdk", detector);
            Presence presence = detector.PublishMetadata("one", null);
            Spatial spatial = presence.Root.GetComponent<Spatial>();

            // Act
            TestRealm.Update();

            // Assert
            Assert.That(reentrantUpdateRejected, Is.True);
            Assert.That(presence.IsRemoved, Is.True);
            Assert.That(spatial.HasPosition, Is.False);
        }
    }
}
