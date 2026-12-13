using System;
using System.Collections.Generic;
using NUnit.Framework;

namespace Emas.Tests
{
    /// <summary>
    /// Verifies explicit source restarts preserve identities and isolate registration lifetimes.
    /// </summary>
    public sealed class RestartTests
    {
        private sealed class Probe : PresenceDetector
        {
            internal Action Starting;
            internal Action Updating;
            internal Action Stopping;
            internal Action<Action> Captured;
            internal int Starts;
            internal int Stops;

            internal IReadOnlyList<IGhost> Population => OwnedGhosts;

            internal TestGhost Publish(string id)
            {
                return GetOrCreate<TestGhost>(id, Kind);
            }

            internal void Enqueue(Action action)
            {
                Dispatch(action);
            }

            internal Action<Action> Capture()
            {
                return CaptureDispatcher();
            }

            /// <summary>Counts starts and invokes the configured startup behavior.</summary>
            protected override void OnStart()
            {
                Starts++;
                Starting?.Invoke();
            }

            /// <summary>Invokes the configured update behavior, including simulated source failures.</summary>
            protected override void OnUpdate()
            {
                Updating?.Invoke();
            }

            /// <summary>Counts stops and invokes the configured shutdown behavior.</summary>
            protected override void OnStop()
            {
                Stops++;
                Stopping?.Invoke();
            }
        }

        private sealed class TestGhost : Ghost
        {
        }

        private static readonly Kind Kind = new Kind("restart");
        private Realm _realm;

        /// <summary>
        /// Creates an isolated realm.
        /// </summary>
        [SetUp]
        public void SetUp()
        {
            _realm = new Realm();
        }

        /// <summary>
        /// Releases all tracked objects.
        /// </summary>
        [TearDown]
        public void TearDown()
        {
            _realm.Dispose();
        }

        /// <summary>
        /// Restart invalidates old work and recreates ghosts removed by a previous source failure.
        /// </summary>
        /// <param name="fail">Whether the detector fails before restart, requiring its population to be recreated.</param>
        [TestCase(false, TestName = "Restart_PreservesIdentityAndDiscardsQueuedWork")]
        [TestCase(true, TestName = "Restart_RecoversPopulationAfterFailure")]
        public void Restart_DiscardsOldWorkAndRecoversPopulation(bool fail)
        {
            // Arrange
            Probe source = new Probe();
            Anchor anchor = _realm.GetOrCreateAnchor("restart", source);
            TestGhost ghost = source.Publish("one");
            _realm.Update();
            // Test restart with a root that was kept and with one that was removed after a failure.
            if (fail)
            {
                source.Updating = () =>
                {
                    throw new InvalidOperationException("update failed");
                };
                ExpectedErrors.Verify(_realm.Update, "update failed");
                Assert.That(source.Population, Is.Empty);
                IGhost removed;
                Assert.That(_realm.TryGetGhost(ghost.Key, out removed), Is.False);
                source.Updating = null;
            }
            else
            {
                source.Enqueue(() => Assert.Fail("Old work ran after restart."));
            }

            // Act. After restart, ignore old queued work. Keep old roots hidden until they are reported again.
            anchor.RestartDetector(source);

            // Assert
            Assert.That(source.Starts, Is.EqualTo(2));
            Assert.That(source.Stops, Is.EqualTo(1));
            Assert.That(source.LastError, Is.Null);
            Assert.That(source.LastErrorContext, Is.Null);
            Assert.That(source.IsAttached && source.IsActive, Is.True);
            Assert.That(ghost.IsAvailable, Is.False);
            Assert.That(anchor.Detectors, Is.EqualTo(new[] { source }));

            // Act. Report the same Key again. Check when its old root is reused and when a new root is needed.
            TestGhost recovered = source.Publish("one");

            // Assert
            if (fail)
            {
                Assert.That(recovered, Is.Not.SameAs(ghost));
            }
            else
            {
                Assert.That(recovered, Is.SameAs(ghost));
            }

            // Act
            _realm.Update();

            // Assert
            Assert.That(recovered.IsAvailable, Is.True);
        }

        /// <summary>
        /// Failed restart removes its population while keeping the source attached for a later retry.
        /// </summary>
        [Test]
        public void RestartFailure_RemovesGhostsAndCanRetry()
        {
            // Arrange
            Probe source = new Probe();
            Anchor anchor = _realm.GetOrCreateAnchor("restart", source);
            TestGhost ghost = source.Publish("one");
            _realm.Update();
            InvalidOperationException failure = new InvalidOperationException("retry failed");
            // Use an old root and create a new one before failing. Check that both are cleaned up correctly.
            source.Starting = () =>
            {
                Assert.That(source.Publish("one"), Is.SameAs(ghost));
                source.Publish("partial");
                throw failure;
            };

            // Act and assert
            Assert.That(Assert.Throws<InvalidOperationException>(() => anchor.RestartDetector(source)), Is.SameAs(failure));

            // Assert
            Assert.That(source.LastError, Is.SameAs(failure));
            Assert.That(source.LastErrorContext, Does.Contain("OnStart"));
            Assert.That(source.IsAttached, Is.True);
            Assert.That(source.IsActive, Is.False);
            Assert.That(_realm.Query().Count, Is.Zero);
            Assert.That(source.Population, Is.Empty);
            Assert.That(ghost.IsAvailable, Is.False);
            Assert.That(ghost.gameObject.activeSelf, Is.False);
            IGhost found;
            Assert.That(_realm.TryGetGhost(ghost.Key, out found), Is.False);
            Assert.That(_realm.TryGetGhost(new Key("restart", Kind, "partial"), out found), Is.False);

            // Act. Fix startup and retry the attached detector. An object removed earlier now needs a new root.
            source.Starting = () => source.Publish("one");
            anchor.RestartDetector(source);

            // Assert
            Assert.That(_realm.Query().Single(), Is.Not.SameAs(ghost));
            Assert.That(_realm.Query().Single().Key, Is.EqualTo(ghost.Key));
            Assert.That(source.Starts, Is.EqualTo(3));
            Assert.That(source.Stops, Is.EqualTo(2));
            Assert.That(source.LastError, Is.Null);
        }

        /// <summary>
        /// Cleanup failures are logged once and do not prevent a new attachment.
        /// </summary>
        [Test]
        public void Restart_CleanupFailureDoesNotPreventStartup()
        {
            // Arrange
            Probe source = new Probe();
            Anchor anchor = _realm.GetOrCreateAnchor("restart", source);
            source.Stopping = () =>
            {
                throw new InvalidOperationException("cleanup failed");
            };

            // Act and assert
            ExpectedErrors.Verify(() => anchor.RestartDetector(source), "operation 'OnStop'.*cleanup failed");
            source.Stopping = null;

            // Assert
            Assert.That(source.IsActive, Is.True);
            Assert.That(source.Stops, Is.EqualTo(1));
            Assert.That(source.LastError, Is.Null);
        }

        /// <summary>
        /// Captured dispatchers ignore old callbacks even after the same source starts again.
        /// </summary>
        [Test]
        public void CapturedDispatcher_RejectsStaleCallbacksAfterRestart()
        {
            // Arrange
            Probe source = new Probe();

            // Act and assert
            Assert.Throws<InvalidOperationException>(() => source.Capture());

            // Arrange
            source.Starting = () => source.Captured = source.Capture();
            Anchor anchor = _realm.GetOrCreateAnchor("restart", source);
            Action<Action> original = source.Captured;
            int calls = 0;
            original(() => calls++);

            // Act. After restart, queue work through the old and new dispatchers. Only the new one should work.
            anchor.RestartDetector(source);
            Action<Action> current = source.Captured;
            original(() => calls += 100);
            current(() => calls += 10);
            _realm.Update();

            // Assert
            Assert.That(calls, Is.EqualTo(10));

            // Act. A dispatcher must also ignore work after its detector is detached.
            anchor.RemoveDetector(source);
            current(() => calls += 100);
            _realm.Update();

            // Assert
            Assert.That(calls, Is.EqualTo(10));
        }
    }
}
