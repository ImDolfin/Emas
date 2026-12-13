using System;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using UnityEngine;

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
            Assert.That(presence.Source, Is.SameAs(proxy));
            TestRealm.Update();
            detector.Arrive("one", proxy);
            detector.PublishMetadata("one", "Renamed");
            Assert.That(initializations, Is.EqualTo(1));
            Assert.That(presence.Source, Is.SameAs(proxy));

            // Read from a different kind of source object while keeping the same Presence and root.
            PositionSdk sdk = new PositionSdk { Position = new Double3(4, 5, 6) };
            Assert.That(detector.Arrive("one", sdk), Is.SameAs(presence));
            Assert.That(presence.Root, Is.SameAs(root));
            Assert.That(initializations, Is.EqualTo(2));
            Assert.That(presence.Source, Is.SameAs(sdk));
            TestRealm.Update();
            Assert.That(root.GetComponent<Spatial>().Position, Is.EqualTo(sdk.Position));
            // Removing tracking clears the source reference. The application still owns the SDK object.
            detector.Lose("one");
            Assert.That(presence.Source, Is.Null);
            Assert.That(sdk.IsDisposed, Is.False, "SDK ownership remains with the application.");
            GC.KeepAlive(proxy);
            GC.KeepAlive(sdk);
        }

        /// <summary>
        /// Retaining a Presence does not keep an otherwise unreferenced managed source alive.
        /// </summary>
        [Test]
        public void Source_DoesNotKeepManagedObjectsAlive()
        {
            Detector detector = new Detector();
            TestRealm.GetOrCreateAnchor("sdk", detector);
            Presence presence = DetectTemporarySource(detector);
            // Keep the temporary source out of this method's local variables so it can be collected.
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Assert.That(presence.Source, Is.Null);
            Assert.That(presence.IsRemoved, Is.False);
        }

        /// <summary>
        /// A destroyed Unity object resolves to null even while its managed wrapper remains alive.
        /// </summary>
        [Test]
        public void Source_TreatsDestroyedUnityObjectsAsMissing()
        {
            Detector detector = new Detector();
            TestRealm.GetOrCreateAnchor("sdk", detector);
            GameObject source = new GameObject("SDK proxy");
            try
            {
                Presence presence = detector.Arrive("one", source);
                Assert.That(presence.Source, Is.SameAs(source));
                UnityEngine.Object.DestroyImmediate(source);
                Assert.That(presence.Source, Is.Null);
                Assert.That(presence.IsRemoved, Is.False);
                GC.KeepAlive(source);
            }
            finally
            {
                if (source != null)
                {
                    UnityEngine.Object.DestroyImmediate(source);
                }
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Presence DetectTemporarySource(Detector detector)
        {
            return detector.Arrive("temporary", new object());
        }
    }
}
