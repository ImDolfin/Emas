using System;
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

            internal TestGhost Publish(string id)
            {
                return GetOrCreate<TestGhost>(id, Kind);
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
        /// Restart reuses retained roots and recreates roots removed by a previous source failure.
        /// </summary>
        /// <param name="fail">Whether the detector fails before restart, requiring its population to be recreated.</param>
        [TestCase(false, TestName = "Restart_PreservesIdentity")]
        [TestCase(true, TestName = "Restart_RecoversPopulationAfterFailure")]
        public void Restart_RecoversPopulation(bool fail)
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
                source.Updating = null;
            }

            // Act
            anchor.RestartDetector(source);
            bool availableBeforeReport = ghost.IsAvailable;
            TestGhost recovered = source.Publish("one");
            _realm.Update();

            // Assert
            Assert.That(source.Starts, Is.EqualTo(2));
            Assert.That(source.Stops, Is.EqualTo(1));
            Assert.That(anchor.Detectors, Is.EqualTo(new[] { source }));
            Assert.That(availableBeforeReport, Is.False);
            Assert.That(ReferenceEquals(recovered, ghost), Is.EqualTo(!fail));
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
            TestGhost attemptedRoot = null;
            // Use an old root and create a new one before failing. Check that both are cleaned up correctly.
            source.Starting = () =>
            {
                attemptedRoot = source.Publish("one");
                source.Publish("partial");
                throw failure;
            };

            // Act
            InvalidOperationException thrown = Assert.Throws<InvalidOperationException>(() => anchor.RestartDetector(source));
            bool faultedInPlace = source.IsAttached && !source.IsActive;
            bool foundOriginal = _realm.TryGetGhost(ghost.Key, out IGhost _);
            bool foundPartial = _realm.TryGetGhost(new Key("restart", Kind, "partial"), out IGhost _);

            // Fix startup and retry after both roots from the failed attempt have been removed.
            source.Starting = () => source.Publish("one");
            anchor.RestartDetector(source);
            IGhost recovered = _realm.Query().Single();

            // Assert
            Assert.That(thrown, Is.SameAs(failure));
            Assert.That(attemptedRoot, Is.SameAs(ghost));
            Assert.That(faultedInPlace, Is.True);
            Assert.That(foundOriginal, Is.False);
            Assert.That(foundPartial, Is.False);
            Assert.That(recovered, Is.Not.SameAs(ghost));
            Assert.That(recovered.Key, Is.EqualTo(ghost.Key));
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

            // Act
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
            source.Starting = () => source.Captured = source.Capture();
            int calls = 0;

            // Act
            Exception detachedError = Assert.Catch(() => source.Capture());
            Anchor anchor = _realm.GetOrCreateAnchor("restart", source);
            Action<Action> original = source.Captured;
            original(() => calls++);

            // Queue work through both dispatchers after restarting.
            anchor.RestartDetector(source);
            Action<Action> current = source.Captured;
            original(() => calls += 100);
            current(() => calls += 10);
            _realm.Update();
            int callsBeforeRemoval = calls;

            // Reuse the current dispatcher after detaching its detector.
            anchor.RemoveDetector(source);
            current(() => calls += 100);
            _realm.Update();

            // Assert
            Assert.That(detachedError, Is.TypeOf<InvalidOperationException>());
            Assert.That(callsBeforeRemoval, Is.EqualTo(10));
            Assert.That(calls, Is.EqualTo(callsBeforeRemoval));
        }
    }
}
