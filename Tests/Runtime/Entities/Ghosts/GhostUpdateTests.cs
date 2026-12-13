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

        /// <summary>Dependent hooks run after their own traits and the followed reference's hook in one update.</summary>
        /// <returns>Frames used to collect the current packet before the next Realm update.</returns>
        [UnityTest]
        public IEnumerator OnUpdate_RunsAfterOwnTraitsAndWritesIntoTheCurrentSpatialBatch()
        {
            // Arrange. Report the dependent first so reference priority determines the update order.
            List<string> callbacks = new List<string>();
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
            Detector detector = new Detector();
            _realm.GetOrCreateAnchor("sdk", detector);
            ISpatialSource reference = SpatialSetup.Source(_realm, new Key("sdk", TestKind, "origin"));
            _realm.ReferenceFrame = new ReferenceFrame { Source = reference };
            SpatialSetup.For(_realm).Timing.ClockReference = reference;
            PipelineGhost target = (PipelineGhost)detector.Arrive("target").Root;
            PipelineGhost origin = (PipelineGhost)detector.Arrive("origin").Root;

            // Act. Run one update and wait for its spatial result.
            _realm.Update();
            yield return WaitForPoseWithoutRealmUpdate(origin, target);

            // Assert. The callback order and final offset come from that same pass.
            Assert.That(callbacks, Is.EqualTo(new[] { "origin trait", "origin hook", "target trait", "target hook" }));
            Assert.That(origin.transform.position, Is.EqualTo(Vector3.zero));
            Assert.That(target.transform.position, Is.EqualTo(new Vector3(13, 0, 0)));
        }

        /// <summary>Only Realm updates invoke Ghost hooks during startup and view requests.</summary>
        [Test]
        public void OnUpdate_RunsOnlyDuringRealmUpdates()
        {
            // Arrange
            PipelineGhost ghost = null;
            Detector detector = new Detector();
            detector.Starting = () => ghost = detector.Publish("one");

            // Act. Record hook counts around explicit updates and view requests.
            _realm.GetOrCreateAnchor("sdk", detector);
            int afterStartup = ghost.UpdateCount;
            _realm.Update();
            int afterUpdate = ghost.UpdateCount;
            _realm.Manifest(ghost);
            _realm.Demanifest(ghost);
            int afterViewRequests = ghost.UpdateCount;
            _realm.Update();

            // Assert
            Assert.That(new[] { afterStartup, afterUpdate, afterViewRequests, ghost.UpdateCount },
                Is.EqualTo(new[] { 0, 1, 1, 2 }));
        }

        /// <summary>A Ghost hook cannot start another Realm update during its own update.</summary>
        [Test]
        public void OnUpdate_RejectsReentrantRealmUpdate()
        {
            // Arrange
            Detector detector = new Detector();
            _realm.GetOrCreateAnchor("sdk", detector);
            PipelineGhost ghost = detector.Publish("one");
            InvalidOperationException error = null;
            ghost.Updating = () =>
            {
                ghost.Updating = null;
                error = Assert.Throws<InvalidOperationException>(_realm.Update);
            };

            // Act
            _realm.Update();

            // Assert
            Assert.That(error, Is.Not.Null);
            Assert.That(ghost.LastError, Is.Null);
        }

        /// <summary>Prepared, disabled and disappeared Ghosts do not run frame hooks.</summary>
        [Test]
        public void OnUpdate_SkipsIneligibleGhosts()
        {
            // Arrange. Retain the disappeared Ghost and record each hook count before the update.
            Detector detector = new Detector { DisappearanceGracePeriod = TimeSpan.FromMinutes(1) };
            _realm.GetOrCreateAnchor("sdk", detector);
            PipelineGhost prepared = _realm.Prepare<PipelineGhost>("sdk", TestKind, "prepared");
            PipelineGhost disabled = detector.Publish("disabled");
            PipelineGhost disappeared = detector.Publish("disappeared");
            disabled.enabled = false;
            _realm.Update();
            detector.Lose("disappeared");
            int beforeDisappearance = disappeared.UpdateCount;

            // Act
            _realm.Update();

            // Assert
            Assert.That(prepared.UpdateCount, Is.Zero);
            Assert.That(disabled.UpdateCount, Is.Zero);
            Assert.That(disappeared.UpdateCount, Is.EqualTo(beforeDisappearance));
        }

        /// <summary>Rediscovering a retained Ghost resumes its frame hook.</summary>
        [Test]
        public void OnUpdate_ResumesOnTheRetainedGhostAfterRediscovery()
        {
            // Arrange
            Detector detector = new Detector { DisappearanceGracePeriod = TimeSpan.FromMinutes(1) };
            _realm.GetOrCreateAnchor("sdk", detector);
            PipelineGhost ghost = detector.Publish("one");
            _realm.Update();
            detector.Lose("one");
            int beforeRediscovery = ghost.UpdateCount;

            // Act
            PipelineGhost rediscovered = detector.Publish("one");
            _realm.Update();

            // Assert
            Assert.That(rediscovered, Is.SameAs(ghost));
            Assert.That(ghost.UpdateCount, Is.EqualTo(beforeRediscovery + 1));
        }

        /// <summary>A failing hook is isolated to its Ghost and is not retried on subsequent updates.</summary>
        [Test]
        public void OnUpdate_FailureIsolatesOnlyItsEntity()
        {
            // Arrange. Have the hook report an identity owned by another detector.
            Detector failing = new Detector();
            Detector healthy = new Detector();
            _realm.GetOrCreateAnchor("sdk", failing, healthy);
            PipelineGhost bad = failing.Publish("bad");
            PipelineGhost sibling = failing.Publish("sibling");
            healthy.Publish("good");
            InvalidOperationException error = null;
            bad.Updating = () =>
            {
                try
                {
                    failing.Arrive("good");
                }
                catch (InvalidOperationException exception)
                {
                    error = exception;
                    throw;
                }
            };

            // Act. Advance through the failure and one subsequent update.
            ExpectedErrors.Verify(
                _realm.Update,
                "operation 'Ghost.OnUpdate'.*entity 'bad'.*The ghost is owned by another source");
            _realm.Update();

            // Assert. Only the failed Ghost stops its hooks and retains the error.
            Assert.That(bad.IsAvailable, Is.False);
            Assert.That(bad.LastError, Is.SameAs(error));
            Assert.That(bad.LastErrorContext, Does.Contain("Ghost.OnUpdate").And.Contain("bad"));
            Assert.That(bad.UpdateCount, Is.EqualTo(1));
            Assert.That(sibling.UpdateCount, Is.EqualTo(2));
        }

        /// <summary>Disposal during a Ghost callback prevents later callbacks on the released population.</summary>
        [Test]
        public void OnUpdate_DisposalStopsRemainingCallbacks()
        {
            // Arrange. Make either Ghost dispose the Realm from its first hook.
            Detector detector = new Detector();
            _realm.GetOrCreateAnchor("sdk", detector);
            PipelineGhost first = detector.Publish("first");
            PipelineGhost second = detector.Publish("second");
            first.Updating = _realm.Dispose;
            second.Updating = _realm.Dispose;

            // Act
            _realm.Update();
            _realm.Update();

            // Assert
            Assert.That(first.UpdateCount + second.UpdateCount, Is.EqualTo(1));
        }

        /// <summary>A root created during a Ghost hook waits until the next Realm update to run its own hook.</summary>
        [Test]
        public void OnUpdate_PopulationChangesWaitForNextPass()
        {
            // Arrange. Have an existing Ghost replace itself during its frame hook.
            Detector detector = new Detector();
            _realm.GetOrCreateAnchor("sdk", detector);
            PipelineGhost original = detector.Publish("one");
            _realm.Update();
            _realm.Update();
            PipelineGhost replacement = null;
            original.Updating = () =>
            {
                detector.Lose("one");
                replacement = detector.Publish("one");
            };

            // Act. Observe the replacement at the end of both passes.
            _realm.Update();
            int firstPassCalls = replacement.UpdateCount;
            _realm.Update();

            // Assert
            Assert.That(replacement, Is.Not.SameAs(original));
            Assert.That(firstPassCalls, Is.Zero);
            Assert.That(replacement.UpdateCount, Is.EqualTo(1));
        }

        private IEnumerator WaitForPoseWithoutRealmUpdate(PipelineGhost origin, PipelineGhost target)
        {
            for (int frame = 0; frame < 60; frame++)
            {
                if (origin.transform.position == Vector3.zero
                    && Vector3.Distance(target.transform.position, new Vector3(13, 0, 0)) < 0.01f)
                {
                    yield break;
                }

                yield return null;
            }
        }
    }
}
