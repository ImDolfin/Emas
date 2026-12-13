using System;
using NUnit.Framework;

namespace Emas.Tests
{
    /// <summary>Covers source replacement and source lifetime without changing the root identity.</summary>
    public sealed class PresenceSourceTests : PresenceTestSetup
    {
        /// <summary>
        /// A presence exposes its supplied proxy or SDK before initialization; changing that
        /// object reconnects existing traits, while repeated metadata preserves the binding.
        /// </summary>
        [Test]
        public void Detect_SourceReplacementReinitializesTheSameGhost()
        {
            // Arrange
            int initializations = 0;
            TestRealm.RegisterPresenceInitializer<PipelineGhost>(TrackedKind, (presence, root) =>
            {
                initializations++;
                PipelinePositionTrait trait = root.GetComponent<PipelinePositionTrait>();
                if (presence.Source is Reading)
                {
                    trait.Bind(() => ((Reading)presence.Source).Position);
                }
                else
                {
                    trait.Bind(() => ((PositionSdk)presence.Source).Position);
                }
            });
            Detector detector = new Detector();
            TestRealm.GetOrCreateAnchor("sdk", detector);
            Reading proxy = new Reading(new Double3(1, 2, 3), 0);
            Presence presence = detector.Arrive("one", proxy);
            Ghost root = presence.Root;
            PositionSdk sdk = new PositionSdk { Position = new Double3(4, 5, 6) };

            // Act
            TestRealm.Update();
            detector.Arrive("one", proxy);
            detector.PublishMetadata("one", "Renamed");
            int initializationsBeforeReplacement = initializations;
            object sourceBeforeReplacement = presence.Source;

            Presence reported = detector.Arrive("one", sdk);
            TestRealm.Update();
            Ghost rootAfterReplacement = presence.Root;
            Double3 positionAfterReplacement = root.GetComponent<Spatial>().Position;

            // Removing the entity releases the source reference while the application retains ownership.
            detector.Lose("one");

            // Assert
            Assert.That(initializationsBeforeReplacement, Is.EqualTo(1));
            Assert.That(sourceBeforeReplacement, Is.SameAs(proxy));
            Assert.That(reported, Is.SameAs(presence));
            Assert.That(rootAfterReplacement, Is.SameAs(root));
            Assert.That(initializations, Is.EqualTo(2));
            Assert.That(positionAfterReplacement, Is.EqualTo(sdk.Position));
            Assert.That(presence.Source, Is.Null);
            Assert.That(sdk.IsDisposed, Is.False, "SDK ownership remains with the application.");
            GC.KeepAlive(proxy);
            GC.KeepAlive(sdk);
        }
    }
}
