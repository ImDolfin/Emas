using System;
using System.Collections.Generic;
using NUnit.Framework;

namespace Emas.Tests
{
    /// <summary>Covers trait updates and rebinding to source readings and capabilities.</summary>
    public sealed class PresenceTraitTests : PresenceTestSetup
    {
        private interface IArticulationCapability
        {
        }

        /// <summary>A root exposes its owning anchor when the initializer runs.</summary>
        [Test]
        public void Initializer_ReceivesRootWithOwningAnchor()
        {
            Anchor observed = null;
            TestRealm.RegisterPresenceInitializer<PipelineGhost>(TrackedKind, (presence, root) => observed = root.Anchor);
            Detector detector = new Detector();
            Anchor anchor = TestRealm.GetOrCreateAnchor("sdk", detector);

            detector.PublishMetadata("one", null);
            TestRealm.Update();

            Assert.That(observed, Is.SameAs(anchor));
        }

        /// <summary>Arrival observes both trait values from the initial source reading.</summary>
        [Test]
        public void Traits_ApplyInitialReadingBeforeArrival()
        {
            BindReadingTraits();
            Detector detector = AttachDetector();
            Reading proxy = new Reading(new Double3(1, 2, 3), 7);
            var received = new List<(Double3 Position, int Articulation)>();
            using (TestRealm.Query().OnAvailable(ghost =>
                received.Add((ghost.GetRequired<Spatial>().Position, ((PipelineGhost)ghost).Articulation))))
            {
                detector.Arrive("one", proxy);
                TestRealm.Update();

                Assert.That(received, Is.EqualTo(new[] { (proxy.Position, proxy.Articulation) }));
            }
        }

        /// <summary>Bound traits read changed source data without a new detector report.</summary>
        [Test]
        public void Traits_UpdateFromBoundReadersWithoutDetectorReports()
        {
            BindReadingTraits();
            Detector detector = AttachDetector();
            Reading proxy = new Reading(new Double3(1, 2, 3), 7);
            Presence presence = detector.Arrive("one", proxy);
            TestRealm.Update();

            proxy.Position = new Double3(4, 5, 6);
            proxy.Articulation = 12;
            TestRealm.Update();
            PipelineGhost root = (PipelineGhost)presence.Root;

            Assert.That((root.GetRequired<Spatial>().Position, root.Articulation),
                Is.EqualTo((proxy.Position, proxy.Articulation)));
        }

        /// <summary>An ordinary trait update does not repeat availability notification.</summary>
        [Test]
        public void Traits_UpdatingReadingDoesNotRepeatArrival()
        {
            BindReadingTraits();
            Detector detector = AttachDetector();
            Reading proxy = new Reading(new Double3(1, 2, 3), 7);
            detector.Arrive("one", proxy);
            TestRealm.Update();
            int arrivals = 0;
            using (TestRealm.Query().OnAvailable(ghost => arrivals++))
            {
                proxy.Position = new Double3(4, 5, 6);
                TestRealm.Update();

                Assert.That(arrivals, Is.EqualTo(1));
            }
        }

        /// <summary>A trait binding requires a supplied reader.</summary>
        [Test]
        public void Traits_BindRejectsNullReader()
        {
            Reading proxy = new Reading(new Double3(1, 2, 3), 0);
            Presence presence = PublishPositionTrait(proxy, out _);
            PipelinePositionTrait trait = presence.Root.GetRequired<PipelinePositionTrait>();

            Assert.Throws<ArgumentNullException>(() => trait.Bind(null));
            GC.KeepAlive(proxy);
        }

        /// <summary>A disabled trait does not read the bound source.</summary>
        [Test]
        public void Traits_DisabledTraitSkipsReading()
        {
            int reads = 0;
            Reading proxy = new Reading(new Double3(1, 2, 3), 0);
            Presence presence = PublishPositionTrait(proxy, out _, () => reads++);
            presence.Root.GetRequired<PipelinePositionTrait>().enabled = false;

            TestRealm.Update();

            Assert.That(reads, Is.EqualTo(1));
            GC.KeepAlive(proxy);
        }

        /// <summary>An enabled trait reads its manually rebound source.</summary>
        [Test]
        public void Traits_EnabledTraitUsesManuallyReboundReader()
        {
            Reading proxy = new Reading(new Double3(1, 2, 3), 0);
            Presence presence = PublishPositionTrait(proxy, out _);
            PipelinePositionTrait trait = presence.Root.GetRequired<PipelinePositionTrait>();
            trait.enabled = false;
            TestRealm.Update();
            Double3 expected = new Double3(7, 8, 9);

            trait.enabled = true;
            trait.Bind(() => expected);
            TestRealm.Update();

            Assert.That(presence.Root.GetRequired<Spatial>().Position, Is.EqualTo(expected));
            GC.KeepAlive(proxy);
        }

        /// <summary>A missing presence releases its source during grace.</summary>
        [Test]
        public void Traits_MissingPresenceReleasesProxy()
        {
            Reading proxy = new Reading(new Double3(1, 2, 3), 0);
            Presence presence = PublishPositionTrait(proxy, out Detector detector);

            detector.Lose("one");
            TestRealm.Update();

            Assert.That(presence.Source, Is.Null);
            GC.KeepAlive(proxy);
        }

        /// <summary>A missing root retains its owning anchor during grace.</summary>
        [Test]
        public void Traits_MissingRootKeepsOwningAnchor()
        {
            Reading proxy = new Reading(new Double3(1, 2, 3), 0);
            Presence presence = PublishPositionTrait(proxy, out Detector detector);

            detector.Lose("one");
            TestRealm.Update();

            Assert.That(presence.Root.Anchor, Is.SameAs(detector.Anchor));
            GC.KeepAlive(proxy);
        }

        /// <summary>Rediscovery updates the retained trait from the returning proxy.</summary>
        [Test]
        public void Traits_RediscoveryUsesReturningProxy()
        {
            Reading proxy = new Reading(new Double3(1, 2, 3), 0);
            Presence presence = PublishPositionTrait(proxy, out Detector detector);
            detector.Lose("one");
            TestRealm.Update();
            Reading returning = new Reading(new Double3(10, 11, 12), 0);

            detector.Arrive("one", returning);
            TestRealm.Update();

            Assert.That(presence.Root.GetRequired<Spatial>().Position, Is.EqualTo(returning.Position));
            GC.KeepAlive(proxy);
        }

        /// <summary>Rediscovery reuses the configured root component.</summary>
        [Test]
        public void Traits_RediscoveryRetainsBoundComponent()
        {
            Reading proxy = new Reading(new Double3(1, 2, 3), 0);
            Presence presence = PublishPositionTrait(proxy, out Detector detector);
            PipelinePositionTrait original = presence.Root.GetRequired<PipelinePositionTrait>();
            detector.Lose("one");
            TestRealm.Update();
            Reading returning = new Reading(new Double3(10, 11, 12), 0);

            Presence recovered = detector.Arrive("one", returning);
            TestRealm.Update();

            Assert.That(recovered.Root.GetRequired<PipelinePositionTrait>(), Is.SameAs(original));
            GC.KeepAlive(proxy);
            GC.KeepAlive(returning);
        }

        /// <summary>A retained component stops reading while absent and resumes once after rediscovery.</summary>
        [Test]
        public void Traits_ReadsResumeAfterRediscovery()
        {
            Reading proxy = new Reading(new Double3(1, 2, 3), 0);
            Reading returning = new Reading(new Double3(10, 11, 12), 0);
            int reads = 0;
            PublishPositionTrait(proxy, out Detector detector, () => reads++);

            detector.Lose("one");
            TestRealm.Update();
            int whileMissing = reads;
            detector.Arrive("one", returning);
            TestRealm.Update();

            Assert.That(new[] { whileMissing, reads }, Is.EqualTo(new[] { 1, 2 }));
            GC.KeepAlive(proxy);
            GC.KeepAlive(returning);
        }

        /// <summary>Detector replacement keeps existing roots unavailable during new source startup.</summary>
        [Test]
        public void SourceReplacement_RootIsUnavailableDuringStartup()
        {
            bool? available = null;

            ReplaceDetector((anchor, root) => available = root.IsAvailable);

            Assert.That(available, Is.False);
        }

        /// <summary>Detector replacement keeps the same owning anchor during startup.</summary>
        [Test]
        public void SourceReplacement_RootKeepsAnchorDuringStartup()
        {
            Anchor observed = null;
            Anchor expected = null;

            ReplaceDetector((anchor, root) =>
            {
                expected = anchor;
                observed = root.Anchor;
            });

            Assert.That(observed, Is.Not.Null.And.SameAs(expected));
        }

        /// <summary>Detector replacement reconnects the retained component to the new SDK.</summary>
        [Test]
        public void SourceReplacement_BindsToNewSdk()
        {
            Ghost root = ReplaceDetector();

            Assert.That(root.GetRequired<Spatial>().Position, Is.EqualTo(new Double3(7, 8, 9)));
        }

        /// <summary>Detector replacement retains the original configured trait component.</summary>
        [Test]
        public void SourceReplacement_RetainsConfiguredComponent()
        {
            PipelinePositionTrait previous = null;
            Ghost root = ReplaceDetector((anchor, existing) => previous = existing.GetRequired<PipelinePositionTrait>());

            Assert.That(root.GetRequired<PipelinePositionTrait>(), Is.SameAs(previous));
        }

        /// <summary>Capability metadata changes enable the configured trait's reader.</summary>
        [Test]
        public void Detect_CapabilityChangesRebindConfiguredTrait()
        {
            Presence presence = PublishWithoutCapability(out Detector detector);

            detector.PublishMetadata("one", "Renamed", typeof(IArticulationCapability));
            TestRealm.Update();

            Assert.That(((PipelineGhost)presence.Root).Articulation, Is.EqualTo(12));
        }

        /// <summary>Capability metadata changes retain the configured trait component.</summary>
        [Test]
        public void Detect_CapabilityChangesRetainTraitComponent()
        {
            Presence presence = PublishWithoutCapability(out Detector detector);
            PipelineArticulationTrait trait = presence.Root.GetRequired<PipelineArticulationTrait>();

            Presence reported = detector.PublishMetadata("one", "Renamed", typeof(IArticulationCapability));
            TestRealm.Update();

            Assert.That(reported.Root.GetRequired<PipelineArticulationTrait>(), Is.SameAs(trait));
        }

        /// <summary>A trait reader cannot start a second update during the current update.</summary>
        [Test]
        public void Reader_RejectsReentrantUpdate()
        {
            bool rejected = false;
            PublishRemovingReader(() =>
            {
                try
                {
                    TestRealm.Update();
                }
                catch (InvalidOperationException)
                {
                    rejected = true;
                }
            });

            TestRealm.Update();

            Assert.That(rejected, Is.True);
        }

        /// <summary>A trait reader can remove its own presence.</summary>
        [Test]
        public void ReaderRemoval_RemovesPresence()
        {
            Presence presence = PublishRemovingReader();

            TestRealm.Update();

            Assert.That(presence.IsRemoved, Is.True);
        }

        /// <summary>A reader that removes its entity cannot apply a stale value.</summary>
        [Test]
        public void ReaderRemoval_PreventsStaleValueApplication()
        {
            Presence presence = PublishRemovingReader();
            Spatial spatial = presence.Root.GetRequired<Spatial>();

            TestRealm.Update();

            Assert.That(spatial.HasPosition, Is.False);
        }

        private Detector AttachDetector()
        {
            Detector detector = new Detector { DisappearanceGracePeriod = TimeSpan.FromSeconds(60) };
            TestRealm.GetOrCreateAnchor("sdk", detector);
            return detector;
        }

        private void BindReadingTraits()
        {
            TestRealm.RegisterPresenceInitializer<PipelineGhost>(TrackedKind, (presence, root) =>
            {
                root.GetRequired<PipelinePositionTrait>().Bind(() => ((Reading)presence.Source).Position);
                root.GetRequired<PipelineArticulationTrait>().Bind(() => ((Reading)presence.Source).Articulation);
            });
        }

        private Presence PublishPositionTrait(Reading proxy, out Detector detector, Action reading = null)
        {
            TestRealm.RegisterPresenceInitializer<PipelineGhost>(TrackedKind, (presence, root) =>
            {
                Reading current = (Reading)presence.Source;
                root.GetRequired<PipelinePositionTrait>().Bind(() =>
                {
                    reading?.Invoke();
                    return current.Position;
                });
            });
            detector = AttachDetector();
            Presence published = detector.Arrive("one", proxy);
            TestRealm.Update();
            return published;
        }

        private Ghost ReplaceDetector(Action<Anchor, Ghost> starting = null)
        {
            Reading firstProxy = new Reading(new Double3(1, 2, 3), 7);
            PositionSdk secondSdk = new PositionSdk { Position = new Double3(4, 5, 6) };
            TestRealm.RegisterPresenceInitializer<PipelineGhost>(TrackedKind, (presence, root) =>
            {
                PipelinePositionTrait trait = root.GetRequired<PipelinePositionTrait>();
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
            Presence reported = null;

            anchor.ReplaceDetector(first, new Detector
            {
                Starting = detector =>
                {
                    starting?.Invoke(anchor, root);
                    reported = detector.Arrive("one", secondSdk);
                }
            });
            firstProxy.Position = new Double3(90, 90, 90);
            secondSdk.Position = new Double3(7, 8, 9);
            TestRealm.Update();
            return reported.Root;
        }

        private Presence PublishWithoutCapability(out Detector detector)
        {
            TestRealm.RegisterPresenceInitializer<PipelineGhost>(TrackedKind, (presence, root) =>
            {
                if (presence.HasCapability<IArticulationCapability>())
                {
                    root.GetRequired<PipelineArticulationTrait>().Bind(() => 12);
                }
            });
            detector = AttachDetector();
            Presence presence = detector.PublishMetadata("one", "Car");
            TestRealm.Update();
            return presence;
        }

        private Presence PublishRemovingReader(Action reading = null)
        {
            Detector detector = new Detector();
            TestRealm.RegisterPresenceInitializer<PipelineGhost>(TrackedKind, (presence, root) =>
            {
                root.GetRequired<PipelinePositionTrait>().Bind(() =>
                {
                    reading?.Invoke();
                    detector.Lose(presence.Key.EntityId);
                    return new Double3(1, 2, 3);
                });
            });
            TestRealm.GetOrCreateAnchor("sdk", detector);
            return detector.PublishMetadata("one", null);
        }
    }
}
