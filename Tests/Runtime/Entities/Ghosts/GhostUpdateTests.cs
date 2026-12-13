using System;
using System.Collections;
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

        /// <summary>Reference traits precede dependent hooks and hook writes join the current spatial batch.</summary>
        /// <returns>Frames used to collect the current packet before the next Realm update.</returns>
        [UnityTest]
        public IEnumerator OnUpdate_RunsAfterOwnTraitsAndWritesIntoTheCurrentSpatialBatch()
        {
            // Arrange. Record trait reads and hook order for a followed origin and its target.
            int originReads = 0;
            int targetReads = 0;
            bool originUpdated = false;
            _realm.RegisterPresenceInitializer<PipelineGhost>(TestKind, (presence, root) =>
            {
                bool isOrigin = presence.Key.EntityId == "origin";
                root.GetComponent<PipelinePositionTrait>().Bind(() =>
                {
                    if (isOrigin)
                    {
                        originReads++;
                    }
                    else
                    {
                        targetReads++;
                    }
                    return new Double3(isOrigin ? 1000 : 1010, 0, 0);
                });
                root.Updating = () =>
                {
                    if (isOrigin)
                    {
                        Assert.That(originReads, Is.EqualTo(root.UpdateCount));
                        root.GetComponent<Spatial>().SetCartesianPosition(new Double3(1002, 0, 0));
                        originUpdated = true;
                        return;
                    }

                    Assert.That(targetReads, Is.EqualTo(root.UpdateCount));
                    Assert.That(originUpdated, Is.True, "The reference entity must update before its dependent.");
                    Spatial spatial = root.GetComponent<Spatial>();
                    spatial.SetCartesianPosition(new Double3(1015, 0, 0));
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

            // Act. Run one Realm update to publish both Ghost packets.
            _realm.Update();

            // Assert. The origin reports once and both traits are read once.
            Assert.That(origin.UpdateCount, Is.EqualTo(1));
            Assert.That(originReads, Is.EqualTo(1));
            Assert.That(targetReads, Is.EqualTo(1));

            // Act. Let Unity collect the pending spatial result.
            yield return WaitForPoseWithoutRealmUpdate(origin, target);

            // Assert. The applied target pose includes the data written by its hook.
            Assert.That(origin.transform.position, Is.EqualTo(Vector3.zero));
            Assert.That(target.transform.position, Is.EqualTo(new Vector3(13, 0, 0)));

            // Act. Advance again and check for a single new read and hook call per Ghost.
            originUpdated = false;
            _realm.Update();
            Assert.That(target.UpdateCount, Is.EqualTo(2));
            Assert.That(origin.UpdateCount, Is.EqualTo(2));
            Assert.That(originReads, Is.EqualTo(2));
            Assert.That(targetReads, Is.EqualTo(2));
        }

        /// <summary>Only realm updates invoke the hook; startup, view requests and rejected nested updates do not.</summary>
        [Test]
        public void OnUpdate_RunsOncePerUpdateWithoutStartupOrViewRequestTicks()
        {
            // Arrange. Publish the Ghost from the detector's startup callback.
            PipelineGhost ghost = null;
            Detector detector = new Detector();
            detector.Starting = () => ghost = detector.Publish("one");

            // Act. Start the detector.
            _realm.GetOrCreateAnchor("sdk", detector);

            // Assert. Startup activates the Ghost without calling its frame hook.
            Assert.That(ghost.IsAvailable, Is.True);
            Assert.That(ghost.UpdateCount, Is.Zero);
            ghost.Updating = () =>
            {
                // Reject a nested update. Requesting a view here must not run Ghost behavior again.
                Assert.Throws<InvalidOperationException>(() => _realm.Update());
                _realm.Manifest(ghost);
            };

            // Act and assert. Only Realm.Update advances the hook count.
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
            // Arrange. Retain a disappeared Ghost long enough to test rediscovery.
            Detector detector = new Detector { DisappearanceGracePeriod = TimeSpan.FromMinutes(1) };
            _realm.GetOrCreateAnchor("sdk", detector);
            // Act and assert. Preparing a Ghost does not mark it as detected. Disabling its behavior must not remove it.
            PipelineGhost ghost = _realm.Prepare<PipelineGhost>("sdk", TestKind, "one");
            _realm.Update();
            Assert.That(ghost.UpdateCount, Is.Zero);

            // Act and assert. A disabled Ghost remains tracked while its frame hook is skipped.
            Assert.That(detector.Publish("one"), Is.SameAs(ghost));
            ghost.enabled = false;
            _realm.Update();
            Assert.That(ghost.UpdateCount, Is.Zero);

            // Act and assert. Re-enabling the Ghost restores its frame hook.
            ghost.enabled = true;
            _realm.Update();
            Assert.That(ghost.UpdateCount, Is.EqualTo(1));
            // Act and assert. Keep the object during the grace period. Run its behavior again when it returns.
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
            // Arrange. Place a failing Ghost beside healthy Ghosts on the same and separate detectors.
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
            // Act. Keep the same detector running for its healthy sibling.
            ExpectedErrors.Verify(
                _realm.Update,
                "operation 'Ghost.OnUpdate'.*entity 'bad'.*The ghost is owned by another source");

            // Assert. The failure is confined to the Ghost that threw.
            Assert.That(failing.IsActive, Is.True);
            Assert.That(failing.LastError, Is.Null);
            Assert.That(bad.LastError, Is.SameAs(error));
            Assert.That(bad.LastErrorContext, Does.Contain("Ghost.OnUpdate").And.Contain("bad"));
            Assert.That(sibling.IsAvailable, Is.True);
            Assert.That(healthy.IsActive, Is.True);
            Assert.That(good.UpdateCount, Is.EqualTo(1));
            Assert.That(_realm.Query().Count, Is.EqualTo(2));

            // Act and assert. On the next update only the healthy Ghosts keep running.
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
            // Arrange. Make either Ghost dispose the Realm from its first hook.
            Detector detector = new Detector();
            _realm.GetOrCreateAnchor("sdk", detector);
            PipelineGhost first = detector.Publish("first");
            PipelineGhost second = detector.Publish("second");
            first.Updating = _realm.Dispose;
            second.Updating = _realm.Dispose;

            // Act. Run the update that disposes the Realm.
            _realm.Update();

            // Assert. The remaining hook is skipped, including on a later update.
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

            // Act. Removal invalidates the current population, while the Ghost pass keeps its original snapshot.
            _realm.Update();

            // Assert. The replacement is retained but has not entered the current pass.
            Assert.That(replacement, Is.Not.SameAs(original));
            Assert.That(replacement.UpdateCount, Is.Zero);
            Assert.That(replacement.IsAvailable, Is.False);
            Assert.That(_realm.Ghosts.Count, Is.EqualTo(1));

            // Act and assert. The next pass activates and updates the replacement.
            _realm.Update();
            Assert.That(replacement.UpdateCount, Is.EqualTo(1));
            Assert.That(replacement.IsAvailable, Is.True);
            Assert.That(_realm.Query().Single(), Is.SameAs(replacement));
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

            Assert.That(origin.transform.position, Is.EqualTo(Vector3.zero));
            Assert.That(target.transform.position, Is.EqualTo(new Vector3(13, 0, 0)));
        }
    }
}
