using System;
using NUnit.Framework;
using UnityEngine;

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
        }

        /// <summary>Releases the realm and its population.</summary>
        [TearDown]
        public void TearDown()
        {
            _realm.Dispose();
        }

        /// <summary>All readers precede Ghost behavior, which precedes projection and query notification.</summary>
        [Test]
        public void OnUpdate_UsesFreshTraitsBeforeReferenceProjectionAndQueries()
        {
            // Ghost behavior changes the input after readers finish. The followed Ghost must use those changes too.
            int reads = 0;
            _realm.RegisterPresenceInitializer<PipelineGhost>(TestKind, (presence, root) =>
            {
                root.GetComponent<PipelinePositionTrait>().Bind(() =>
                {
                    reads++;
                    return new Double3(presence.Key.EntityId == "origin" ? 1000 : 1010, 0, 0);
                });
                root.Updating = () =>
                {
                    Assert.That(reads, Is.EqualTo(2), "Every trait reader must finish before any Ghost hook.");
                    Spatial spatial = root.GetComponent<Spatial>();
                    spatial.SetCartesianPosition(
                        spatial.Position + new Double3(presence.Key.EntityId == "origin" ? 2 : 5, 0, 0));
                };
            });
            Detector detector = new Detector();
            _realm.GetOrCreateAnchor("sdk", detector);
            _realm.ReferenceFrame = new ReferenceFrame
            {
                Source = SpatialSetup.Source(
                _realm,
                new Key("sdk", TestKind, "origin"))
            };
            SpatialSetup.For(_realm).Timing.ClockReference = _realm.ReferenceFrame.Source;
            PipelineGhost target = (PipelineGhost)detector.Arrive("target").Root;
            PipelineGhost origin = (PipelineGhost)detector.Arrive("origin").Root;
            int arrivals = 0;
            // Send arrival callbacks only after behavior and final placement are done.
            using (_realm.Query().OnAvailable(ghost =>
            {
                Assert.That(((PipelineGhost)ghost).UpdateCount, Is.EqualTo(1));
                Assert.That(((Ghost)ghost).transform.position,
                    Is.EqualTo(ghost.Key.EntityId == "origin" ? Vector3.zero : new Vector3(13, 0, 0)));
                arrivals++;
            }))
            {
                Assert.That(target.gameObject.activeSelf, Is.False);
                _realm.Update();
                Assert.That(arrivals, Is.EqualTo(2));
                Assert.That(origin.UpdateCount, Is.EqualTo(1));
                reads = 0;
                _realm.Update();
                Assert.That(target.UpdateCount, Is.EqualTo(2));
                Assert.That(origin.UpdateCount, Is.EqualTo(2));
                Assert.That(target.transform.position, Is.EqualTo(new Vector3(13, 0, 0)));
            }
        }

        /// <summary>Only realm updates invoke the hook; startup, view requests and rejected nested updates do not.</summary>
        [Test]
        public void OnUpdate_RunsOncePerUpdateWithoutStartupOrViewRequestTicks()
        {
            PipelineGhost ghost = null;
            Detector detector = new Detector();
            detector.Starting = () => ghost = detector.Publish("one");
            _realm.GetOrCreateAnchor("sdk", detector);
            Assert.That(ghost.IsAvailable, Is.True);
            Assert.That(ghost.UpdateCount, Is.Zero);
            ghost.Updating = () =>
            {
                // Reject a nested update. Requesting a view here must not run Ghost behavior again.
                Assert.Throws<InvalidOperationException>(() => _realm.Update());
                _realm.Manifest(ghost);
            };
            _realm.Update();
            Assert.That(ghost.UpdateCount, Is.EqualTo(1));
            _realm.Manifest(ghost);
            _realm.Demanifest(ghost);
            Assert.That(ghost.UpdateCount, Is.EqualTo(1));
            _realm.Update();
            Assert.That(ghost.UpdateCount, Is.EqualTo(2));
        }

        /// <summary>Prepared, disabled and disappeared Ghosts skip behavior until owned, enabled and present.</summary>
        [Test]
        public void OnUpdate_SkipsIneligibleGhostsAndResumesAfterRediscovery()
        {
            Detector detector = new Detector { DisappearanceGracePeriod = TimeSpan.FromMinutes(1) };
            _realm.GetOrCreateAnchor("sdk", detector);
            // Preparing a Ghost does not mark it as detected. Disabling its behavior must not remove it.
            PipelineGhost ghost = _realm.Prepare<PipelineGhost>("sdk", TestKind, "one");
            _realm.Update();
            Assert.That(ghost.UpdateCount, Is.Zero);
            Assert.That(detector.Publish("one"), Is.SameAs(ghost));
            ghost.enabled = false;
            _realm.Update();
            Assert.That(ghost.UpdateCount, Is.Zero);
            ghost.enabled = true;
            _realm.Update();
            Assert.That(ghost.UpdateCount, Is.EqualTo(1));
            // Keep the object during the grace period. Run its behavior again when it returns.
            detector.Lose("one");
            _realm.Update();
            Assert.That(ghost.IsAvailable, Is.False);
            Assert.That(ghost.UpdateCount, Is.EqualTo(1));
            Assert.That(detector.Publish("one"), Is.SameAs(ghost));
            _realm.Update();
            Assert.That(ghost.UpdateCount, Is.EqualTo(2));
        }

        /// <summary>
        /// A failing hook leaves only its entity unavailable while siblings and other detectors continue without rerunning the
        /// failed hook.
        /// </summary>
        [Test]
        public void OnUpdate_FailureIsolatesOnlyItsEntity()
        {
            Detector failing = new Detector();
            Detector healthy = new Detector();
            _realm.GetOrCreateAnchor("sdk", failing, healthy);
            PipelineGhost bad = failing.Publish("bad");
            PipelineGhost sibling = failing.Publish("sibling");
            PipelineGhost good = healthy.Publish("good");
            InvalidOperationException error = null;
            bad.Updating = () =>
            {
                try
                {
                    // Invalid reporting inside a Ghost hook must reach the entity boundary before detector failure handling.
                    failing.Arrive("good");
                }
                catch (InvalidOperationException exception)
                {
                    error = exception;
                    throw;
                }
            };
            // Keep the same detector running for its healthy sibling.
            ExpectedErrors.Verify(
                _realm.Update,
                "operation 'Ghost.OnUpdate'.*entity 'bad'.*The ghost is owned by another source");
            Assert.That(failing.IsActive, Is.True);
            Assert.That(failing.LastError, Is.Null);
            Assert.That(bad.LastError, Is.SameAs(error));
            Assert.That(bad.LastErrorContext, Does.Contain("Ghost.OnUpdate").And.Contain("bad"));
            Assert.That(sibling.IsAvailable, Is.True);
            Assert.That(healthy.IsActive, Is.True);
            Assert.That(good.UpdateCount, Is.EqualTo(1));
            Assert.That(_realm.Query().Count, Is.EqualTo(2));
            _realm.Update();
            Assert.That(bad.UpdateCount, Is.EqualTo(1));
            Assert.That(sibling.UpdateCount, Is.EqualTo(2));
            Assert.That(bad.IsAvailable, Is.False);
            Assert.That(bad.LastError, Is.SameAs(error));
        }

        /// <summary>Disposal during a Ghost callback prevents later callbacks and projection on destroyed population.</summary>
        [Test]
        public void OnUpdate_DisposalStopsRemainingCallbacks()
        {
            Detector detector = new Detector();
            _realm.GetOrCreateAnchor("sdk", detector);
            PipelineGhost first = detector.Publish("first");
            PipelineGhost second = detector.Publish("second");
            first.Updating = _realm.Dispose;
            second.Updating = _realm.Dispose;
            _realm.Update();
            Assert.That(_realm.Query().Count, Is.Zero);
            _realm.Update();
            Assert.That(first.UpdateCount + second.UpdateCount, Is.EqualTo(1));
        }

        /// <summary>
        /// Callbacks can replace population without changing the update's saved membership; new roots run on the next pass.
        /// </summary>
        [Test]
        public void OnUpdate_PopulationChangesWaitForNextPass()
        {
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

            // Removal invalidates the current population, while the Ghost pass keeps its original snapshot.
            _realm.Update();
            Assert.That(replacement, Is.Not.SameAs(original));
            Assert.That(replacement.UpdateCount, Is.Zero);
            Assert.That(replacement.IsAvailable, Is.False);
            Assert.That(_realm.Ghosts.Count, Is.EqualTo(1));

            _realm.Update();
            Assert.That(replacement.UpdateCount, Is.EqualTo(1));
            Assert.That(replacement.IsAvailable, Is.True);
            Assert.That(_realm.Query().Single(), Is.SameAs(replacement));
        }
    }
}
