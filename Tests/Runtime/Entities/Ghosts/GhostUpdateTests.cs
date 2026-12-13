using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Tests
{
    /// <summary>Verifies the realm-driven lifecycle hook for application Ghost behavior.</summary>
    public sealed class GhostUpdateTests
    {
        private sealed class Detector : PresenceDetector
        {
            internal Action Starting;

            internal Presence Arrive(string id)
            {
                return Detect(id, TestKind);
            }

            internal PipelineGhost Publish(string id)
            {
                return GetOrCreate<PipelineGhost>(id, TestKind);
            }

            internal void Lose(string id)
            {
                Disappear(TestKind, id);
            }

            /// <inheritdoc />
            protected override void OnStart()
            {
                Starting?.Invoke();
            }
        }

        private static readonly Kind TestKind = new Kind("tests.ghost.update");
        private Realm _realm;

        /// <summary>Creates an isolated realm for each lifecycle scenario.</summary>
        [SetUp]
        public void SetUp()
        {
            _realm = new Realm();
            SpatialSetup.For(_realm).Timing.Playback = new SynchronousPlayback();
        }

        /// <summary>Releases the realm and its population.</summary>
        [TearDown]
        public void TearDown()
        {
            _realm.Dispose();
        }

        /// <summary>A dependent hook runs after its own traits and the followed reference's hook.</summary>
        [Test]
        public void OnUpdate_RunsAfterOwnTraitsAndFollowedReference()
        {
            // Arrange
            List<string> callbacks = new List<string>();
            PreparePairedHooks(callbacks);

            // Act
            _realm.Update();

            // Assert
            Assert.That(callbacks, Is.EqualTo(new[] { "origin trait", "origin hook", "target trait", "target hook" }));
        }

        /// <summary>A spatial observation written by the Ghost hook applies in the same Realm update.</summary>
        [UnityTest]
        public IEnumerator OnUpdate_WritesIntoTheCurrentSpatialBatch()
        {
            // Arrange
            PipelineGhost target = PreparePairedHooks(new List<string>());

            // Act
            _realm.Update();
            for (int frame = 0; frame < 60 && Vector3.Distance(target.transform.position, new Vector3(13, 0, 0)) > 0.01f;
                frame++)
            {
                yield return null;
            }

            // Assert
            Assert.That(target.transform.position, Is.EqualTo(new Vector3(13, 0, 0)));
        }

        /// <summary>Publishing a root during startup does not invoke its frame hook.</summary>
        [Test]
        public void OnUpdate_StartupDoesNotInvokeFrameHook()
        {
            // Arrange
            PipelineGhost ghost = null;
            Detector detector = new Detector();
            detector.Starting = () => ghost = detector.Publish("one");

            // Act
            _realm.GetOrCreateAnchor("sdk", detector);

            // Assert
            Assert.That(ghost.UpdateCount, Is.Zero);
        }

        /// <summary>One Realm update invokes one frame hook on an eligible root.</summary>
        [Test]
        public void OnUpdate_RunsOncePerRealmUpdate()
        {
            // Arrange
            PipelineGhost ghost = StartDetector().Publish("one");

            // Act
            _realm.Update();

            // Assert
            Assert.That(ghost.UpdateCount, Is.EqualTo(1));
        }

        /// <summary>View requests do not invoke the root's frame hook.</summary>
        /// <param name="requestView">Whether to request or release the view.</param>
        [TestCase(true, TestName = "OnUpdate_ManifestDoesNotInvokeFrameHook")]
        [TestCase(false, TestName = "OnUpdate_DemanifestDoesNotInvokeFrameHook")]
        public void OnUpdate_ViewRequestsDoNotInvokeFrameHook(bool requestView)
        {
            // Arrange
            PipelineGhost ghost = StartDetector().Publish("one");
            _realm.Update();
            if (!requestView)
            {
                _realm.Manifest(ghost);
            }

            int previous = ghost.UpdateCount;

            // Act
            if (requestView)
            {
                _realm.Manifest(ghost);
            }
            else
            {
                _realm.Demanifest(ghost);
            }

            // Assert
            Assert.That(ghost.UpdateCount, Is.EqualTo(previous));
        }

        /// <summary>A Ghost hook cannot start another Realm update during its own update.</summary>
        [Test]
        public void OnUpdate_RejectsReentrantRealmUpdate()
        {
            // Arrange
            PipelineGhost ghost = StartDetector().Publish("one");
            InvalidOperationException error = null;
            ghost.Updating = () => error = TryReentrantUpdate();

            // Act
            _realm.Update();

            // Assert
            Assert.That(error, Is.TypeOf<InvalidOperationException>());
        }

        /// <summary>A caught reentrant update rejection does not fault the current Ghost hook.</summary>
        [Test]
        public void OnUpdate_CaughtReentryLeavesGhostHealthy()
        {
            // Arrange
            PipelineGhost ghost = StartDetector().Publish("one");
            ghost.Updating = () => TryReentrantUpdate();

            // Act
            _realm.Update();

            // Assert
            Assert.That(ghost.LastError, Is.Null);
        }

        /// <summary>An ineligible Ghost skips its frame hook.</summary>
        /// <param name="state">The state that makes the Ghost ineligible.</param>
        [TestCase("prepared", TestName = "OnUpdate_PreparedGhostSkipsFrameHook")]
        [TestCase("disabled", TestName = "OnUpdate_DisabledGhostSkipsFrameHook")]
        [TestCase("disappeared", TestName = "OnUpdate_DisappearedGhostSkipsFrameHook")]
        public void OnUpdate_IneligibleGhostSkipsFrameHook(string state)
        {
            // Arrange
            Detector detector = StartDetector();
            PipelineGhost ghost = state == "prepared"
                ? _realm.Prepare<PipelineGhost>("sdk", TestKind, state)
                : detector.Publish(state);
            if (state == "disabled")
            {
                ghost.enabled = false;
            }
            else if (state == "disappeared")
            {
                _realm.Update();
                detector.Lose(state);
            }

            int previous = ghost.UpdateCount;

            // Act
            _realm.Update();

            // Assert
            Assert.That(ghost.UpdateCount, Is.EqualTo(previous));
        }

        /// <summary>Rediscovering a retained Ghost resumes its frame hook.</summary>
        [Test]
        public void OnUpdate_ResumesOnTheRetainedGhostAfterRediscovery()
        {
            // Arrange
            Detector detector = StartDetector();
            PipelineGhost ghost = detector.Publish("one");
            _realm.Update();
            detector.Lose("one");
            int beforeRediscovery = ghost.UpdateCount;

            // Act
            detector.Publish("one");
            _realm.Update();

            // Assert
            Assert.That(ghost.UpdateCount, Is.EqualTo(beforeRediscovery + 1));
        }

        /// <summary>A failure in one root's hook leaves a sibling eligible for future updates.</summary>
        [Test]
        public void OnUpdate_FailureDoesNotStopSibling()
        {
            // Arrange
            ArrangeHookFailure(out _, out PipelineGhost sibling, _ => { });

            // Act
            UpdateWithHookFailure();
            _realm.Update();

            // Assert
            Assert.That(sibling.UpdateCount, Is.EqualTo(2));
        }

        /// <summary>A failed Ghost hook makes its root unavailable.</summary>
        [Test]
        public void OnUpdate_FailureMarksItsGhostUnavailable()
        {
            // Arrange
            ArrangeHookFailure(out PipelineGhost bad, out _, _ => { });

            // Act
            UpdateWithHookFailure();

            // Assert
            Assert.That(bad.IsAvailable, Is.False);
        }

        /// <summary>A failed Ghost hook keeps the original exception on the Ghost.</summary>
        [Test]
        public void OnUpdate_FailureRetainsOriginalError()
        {
            // Arrange
            InvalidOperationException error = null;
            ArrangeHookFailure(out PipelineGhost bad, out _, failure => error = failure);

            // Act
            UpdateWithHookFailure();

            // Assert
            Assert.That(bad.LastError, Is.SameAs(error).And.Not.Null);
        }

        /// <summary>A later Realm update does not retry the failed hook.</summary>
        [Test]
        public void OnUpdate_FailedGhostSkipsLaterUpdates()
        {
            // Arrange
            ArrangeHookFailure(out PipelineGhost bad, out _, _ => { });
            UpdateWithHookFailure();
            int previous = bad.UpdateCount;

            // Act
            _realm.Update();

            // Assert
            Assert.That(bad.UpdateCount, Is.EqualTo(previous));
        }

        /// <summary>Disposal during a Ghost callback prevents later callbacks on the released population.</summary>
        [Test]
        public void OnUpdate_DisposalStopsRemainingCallbacks()
        {
            // Arrange
            Detector detector = StartDetector();
            PipelineGhost first = detector.Publish("first");
            PipelineGhost second = detector.Publish("second");
            first.Updating = _realm.Dispose;
            second.Updating = _realm.Dispose;

            // Act
            _realm.Update();

            // Assert
            Assert.That(first.UpdateCount + second.UpdateCount, Is.EqualTo(1));
        }

        /// <summary>A root created in a hook skips the update that creates it.</summary>
        [Test]
        public void OnUpdate_NewRootSkipsCurrentPass()
        {
            // Arrange
            Func<PipelineGhost> replacement = ArrangeReplacementDuringUpdate();

            // Act
            _realm.Update();

            // Assert
            Assert.That(replacement().UpdateCount, Is.Zero);
        }

        /// <summary>A root created in a hook begins updating on the next pass.</summary>
        [Test]
        public void OnUpdate_NewRootRunsOnNextPass()
        {
            // Arrange
            Func<PipelineGhost> replacement = ArrangeReplacementDuringUpdate();
            _realm.Update();

            // Act
            _realm.Update();

            // Assert
            Assert.That(replacement().UpdateCount, Is.EqualTo(1));
        }

        private Detector StartDetector()
        {
            Detector detector = new Detector { DisappearanceGracePeriod = TimeSpan.FromMinutes(1) };
            _realm.GetOrCreateAnchor("sdk", detector);
            return detector;
        }

        private PipelineGhost PreparePairedHooks(List<string> callbacks)
        {
            _realm.RegisterPresenceInitializer<PipelineGhost>(TestKind, (presence, root) =>
            {
                string id = presence.Key.EntityId;
                bool isOrigin = id == "origin";
                root.GetComponent<PipelinePositionTrait>().Bind(() =>
                {
                    callbacks.Add(id + " trait");
                    return new Double3(isOrigin ? 1000 : 1010, 0, 0);
                });
                root.Updating = () =>
                {
                    callbacks.Add(id + " hook");
                    root.GetComponent<Spatial>().SetCartesianPosition(new Double3(isOrigin ? 1002 : 1015, 0, 0));
                };
            });
            Detector detector = StartDetector();
            ISpatialSource reference = SpatialSetup.Source(_realm, new Key("sdk", TestKind, "origin"));
            _realm.ReferenceFrame = new ReferenceFrame { Source = reference };
            SpatialSetup.For(_realm).Timing.ClockReference = reference;
            // Publish the dependent first so the scheduling policy determines update order.
            PipelineGhost target = (PipelineGhost)detector.Arrive("target").Root;
            detector.Arrive("origin");
            return target;
        }

        private InvalidOperationException TryReentrantUpdate()
        {
            try
            {
                _realm.Update();
                return null;
            }
            catch (InvalidOperationException error)
            {
                return error;
            }
        }

        private void ArrangeHookFailure(out PipelineGhost bad, out PipelineGhost sibling,
            Action<InvalidOperationException> capture)
        {
            Detector failing = new Detector();
            Detector healthy = new Detector();
            _realm.GetOrCreateAnchor("sdk", failing, healthy);
            bad = failing.Publish("bad");
            sibling = failing.Publish("sibling");
            healthy.Publish("good");
            bad.Updating = () =>
            {
                try
                {
                    failing.Arrive("good");
                }
                catch (InvalidOperationException error)
                {
                    capture(error);
                    throw;
                }
            };
        }

        private void UpdateWithHookFailure()
        {
            ExpectedErrors.Verify(_realm.Update,
                "operation 'Ghost.OnUpdate'.*entity 'bad'.*The ghost is owned by another source");
        }

        private Func<PipelineGhost> ArrangeReplacementDuringUpdate()
        {
            Detector detector = new Detector();
            _realm.GetOrCreateAnchor("sdk", detector);
            PipelineGhost original = detector.Publish("one");
            _realm.Update();
            PipelineGhost replacement = null;
            original.Updating = () =>
            {
                detector.Lose("one");
                replacement = detector.Publish("one");
            };
            return () => replacement;
        }
    }
}
