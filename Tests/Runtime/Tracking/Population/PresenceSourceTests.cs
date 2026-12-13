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
        /// Repeated publication of the same source and a metadata update preserve the original binding.
        /// </summary>
        [Test]
        public void Detect_UnchangedSourceKeepsBinding()
        {
            int initializations = 0;
            BindPositionToSource(() => initializations++);
            Detector detector = AttachDetector();
            Reading proxy = new Reading(new Double3(1, 2, 3), 0);
            detector.Arrive("one", proxy);
            TestRealm.Update();

            detector.Arrive("one", proxy);
            detector.PublishMetadata("one", "Renamed");

            Assert.That(initializations, Is.EqualTo(1));
            GC.KeepAlive(proxy);
        }

        /// <summary>A supplied source is available to the initializer.</summary>
        [Test]
        public void Detect_ExposesSourceDuringInitialization()
        {
            Reading expected = new Reading(new Double3(1, 2, 3), 0);
            object observed = null;
            TestRealm.RegisterPresenceInitializer<PipelineGhost>(TrackedKind, (presence, root) =>
                observed = presence.Source);
            Detector detector = AttachDetector();

            detector.Arrive("one", expected);
            TestRealm.Update();

            Assert.That(observed, Is.SameAs(expected));
        }

        /// <summary>Replacing a source preserves the presence identity.</summary>
        [Test]
        public void Detect_SourceReplacementRetainsPresence()
        {
            Detector detector = AttachDetector();
            Reading proxy = new Reading(new Double3(1, 2, 3), 0);
            PositionSdk sdk = new PositionSdk();
            Presence presence = detector.Arrive("one", proxy);
            TestRealm.Update();

            Presence reported = detector.Arrive("one", sdk);

            Assert.That(reported, Is.SameAs(presence));
            GC.KeepAlive(proxy);
            GC.KeepAlive(sdk);
        }

        /// <summary>Replacing a source preserves the root identity.</summary>
        [Test]
        public void Detect_SourceReplacementRetainsRoot()
        {
            Detector detector = AttachDetector();
            Reading proxy = new Reading(new Double3(1, 2, 3), 0);
            Presence presence = detector.Arrive("one", proxy);
            Ghost root = presence.Root;
            PositionSdk sdk = new PositionSdk();
            TestRealm.Update();

            detector.Arrive("one", sdk);
            TestRealm.Update();

            Assert.That(presence.Root, Is.SameAs(root));
            GC.KeepAlive(proxy);
            GC.KeepAlive(sdk);
        }

        /// <summary>Replacing a source reruns the presence initializer.</summary>
        [Test]
        public void Detect_SourceReplacementRerunsInitializer()
        {
            int initializations = 0;
            BindPositionToSource(() => initializations++);
            Detector detector = AttachDetector();
            Reading proxy = new Reading(new Double3(1, 2, 3), 0);
            detector.Arrive("one", proxy);
            PositionSdk sdk = new PositionSdk { Position = new Double3(4, 5, 6) };
            TestRealm.Update();

            detector.Arrive("one", sdk);
            TestRealm.Update();

            Assert.That(initializations, Is.EqualTo(2));
            GC.KeepAlive(proxy);
            GC.KeepAlive(sdk);
        }

        /// <summary>Replacing a source redirects spatial traits to the new SDK.</summary>
        [Test]
        public void Detect_SourceReplacementRefreshesPosition()
        {
            BindPositionToSource();
            Detector detector = AttachDetector();
            Reading proxy = new Reading(new Double3(1, 2, 3), 0);
            Presence presence = detector.Arrive("one", proxy);
            PositionSdk sdk = new PositionSdk { Position = new Double3(4, 5, 6) };
            TestRealm.Update();

            detector.Arrive("one", sdk);
            TestRealm.Update();

            Assert.That(presence.Root.GetComponent<Spatial>().Position, Is.EqualTo(sdk.Position));
            GC.KeepAlive(proxy);
            GC.KeepAlive(sdk);
        }

        /// <summary>Removal clears the presence's reference to its source.</summary>
        [Test]
        public void Disappear_ClearsSourceReference()
        {
            Detector detector = AttachDetector();
            PositionSdk sdk = new PositionSdk();
            Presence presence = detector.Arrive("one", sdk);
            TestRealm.Update();

            detector.Lose("one");

            Assert.That(presence.Source, Is.Null);
            GC.KeepAlive(sdk);
        }

        /// <summary>The application retains SDK ownership after presence removal.</summary>
        [Test]
        public void Disappear_LeavesSdkUndisposed()
        {
            Detector detector = AttachDetector();
            PositionSdk sdk = new PositionSdk();
            detector.Arrive("one", sdk);
            TestRealm.Update();

            detector.Lose("one");

            Assert.That(sdk.IsDisposed, Is.False);
        }

        /// <summary>
        /// Retaining a Presence does not keep an otherwise unreferenced managed source alive.
        /// </summary>
        [Test]
        public void Source_DoesNotKeepManagedObjectsAlive()
        {
            // Arrange
            Detector detector = AttachDetector();
            Presence presence = DetectTemporarySource(detector);

            // Act. Keep the temporary source out of this method's local variables so it can be collected.
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            // Assert
            Assert.That(presence.Source, Is.Null);
        }

        /// <summary>
        /// A destroyed Unity object resolves to null even while its managed wrapper remains alive.
        /// </summary>
        [Test]
        public void Source_TreatsDestroyedUnityObjectsAsMissing()
        {
            // Arrange
            Detector detector = AttachDetector();
            GameObject source = new GameObject("SDK proxy");
            try
            {
                Presence presence = detector.Arrive("one", source);

                // Act
                UnityEngine.Object.DestroyImmediate(source);

                // Assert
                Assert.That(presence.Source, Is.Null);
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

        private Detector AttachDetector()
        {
            Detector detector = new Detector();
            TestRealm.GetOrCreateAnchor("sdk", detector);
            return detector;
        }

        private void BindPositionToSource(Action initializing = null)
        {
            TestRealm.RegisterPresenceInitializer<PipelineGhost>(TrackedKind, (presence, root) =>
            {
                initializing?.Invoke();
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
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Presence DetectTemporarySource(Detector detector)
        {
            return detector.Arrive("temporary", new object());
        }
    }
}
