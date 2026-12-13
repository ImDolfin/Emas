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
            TestGhost recovered = source.Publish("one");
            _realm.Update();

            // Assert
            Assert.That(ReferenceEquals(recovered, ghost), Is.EqualTo(!fail));
        }

        /// <summary>A restart stops the old startup and starts the same detector once more.</summary>
        [Test]
        public void Restart_RunsStopAndStartOnce()
        {
            Probe source = new Probe();
            Anchor anchor = _realm.GetOrCreateAnchor("restart", source);

            anchor.RestartDetector(source);

            Assert.That((source.Stops, source.Starts), Is.EqualTo((1, 2)));
        }

        /// <summary>A restart preserves one attachment for the detector.</summary>
        [Test]
        public void Restart_RetainsDetectorAttachment()
        {
            Probe source = new Probe();
            Anchor anchor = _realm.GetOrCreateAnchor("restart", source);

            anchor.RestartDetector(source);

            Assert.That(anchor.Detectors, Is.EqualTo(new[] { source }));
        }

        /// <summary>A retained root stays unavailable until a new report.</summary>
        [Test]
        public void Restart_MakesRootUnavailableUntilReport()
        {
            Probe source = new Probe();
            Anchor anchor = _realm.GetOrCreateAnchor("restart", source);
            TestGhost ghost = source.Publish("one");
            _realm.Update();

            anchor.RestartDetector(source);

            Assert.That(ghost.IsAvailable, Is.False);
        }

        /// <summary>A report after restart makes the root available again.</summary>
        [Test]
        public void Restart_ReportRestoresAvailability()
        {
            Probe source = new Probe();
            Anchor anchor = _realm.GetOrCreateAnchor("restart", source);
            source.Publish("one");
            _realm.Update();
            anchor.RestartDetector(source);

            TestGhost recovered = source.Publish("one");
            _realm.Update();

            Assert.That(recovered.IsAvailable, Is.True);
        }

        /// <summary>
        /// Failed restart removes its population while keeping the source attached for a later retry.
        /// </summary>
        [Test]
        public void RestartFailure_RemovesOldAndPartialRoots()
        {
            InvalidOperationException failure = new InvalidOperationException("retry failed");
            RestartWithFailure(failure, out _, out _, out _);

            bool original = _realm.TryGetGhost(new Key("restart", Kind, "one"), out _);
            bool partial = _realm.TryGetGhost(new Key("restart", Kind, "partial"), out _);

            Assert.That(new[] { original, partial }, Is.All.False);
        }

        /// <summary>A failed restart rethrows its original error.</summary>
        [Test]
        public void RestartFailure_ThrowsOriginalError()
        {
            InvalidOperationException failure = new InvalidOperationException("retry failed");

            Exception thrown = RestartWithFailure(failure, out _, out _, out _);

            Assert.That(thrown, Is.SameAs(failure));
        }

        /// <summary>A failed restart leaves the detector attached but inactive for retry.</summary>
        [Test]
        public void RestartFailure_LeavesInactiveAttachment()
        {
            InvalidOperationException failure = new InvalidOperationException("retry failed");

            RestartWithFailure(failure, out Probe source, out _, out _);

            Assert.That((source.IsAttached, source.IsActive), Is.EqualTo((true, false)));
        }

        /// <summary>A successful retry publishes a new root for the original key.</summary>
        [Test]
        public void RestartFailure_RetryCreatesNewRootForOriginalKey()
        {
            InvalidOperationException failure = new InvalidOperationException("retry failed");
            RestartWithFailure(failure, out Probe source, out Anchor anchor, out TestGhost ghost);
            source.Starting = () => source.Publish("one");

            anchor.RestartDetector(source);
            _realm.TryGetGhost(ghost.Key, out IGhost recovered);

            Assert.That(recovered, Is.Not.Null.And.Not.SameAs(ghost));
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
        }

        /// <summary>Capturing a dispatcher requires an active attachment.</summary>
        [Test]
        public void CapturedDispatcher_RejectsDetachedDetector()
        {
            Probe source = new Probe();

            Assert.Throws<InvalidOperationException>(() => source.Capture());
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
            Anchor anchor = _realm.GetOrCreateAnchor("restart", source);
            Action<Action> original = source.Captured;
            original(() => calls++);

            // Queue work through both dispatchers after restarting.
            anchor.RestartDetector(source);
            Action<Action> current = source.Captured;
            original(() => calls += 100);
            current(() => calls += 10);
            _realm.Update();
            // Assert
            Assert.That(calls, Is.EqualTo(10));
        }

        /// <summary>A detached detector's captured dispatcher ignores new callbacks.</summary>
        [Test]
        public void CapturedDispatcher_IgnoresCallbacksAfterDetachment()
        {
            Probe source = new Probe();
            source.Starting = () => source.Captured = source.Capture();
            Anchor anchor = _realm.GetOrCreateAnchor("restart", source);
            Action<Action> dispatcher = source.Captured;
            bool ran = false;
            anchor.RemoveDetector(source);

            dispatcher(() => ran = true);
            _realm.Update();

            Assert.That(ran, Is.False);
        }

        private Exception RestartWithFailure(
            Exception failure, out Probe source, out Anchor anchor, out TestGhost ghost)
        {
            Probe detector = new Probe();
            Anchor attached = _realm.GetOrCreateAnchor("restart", detector);
            ghost = detector.Publish("one");
            _realm.Update();
            detector.Starting = () =>
            {
                detector.Publish("one");
                detector.Publish("partial");
                throw failure;
            };
            source = detector;
            anchor = attached;

            try
            {
                attached.RestartDetector(detector);
                return null;
            }
            catch (InvalidOperationException thrown)
            {
                return thrown;
            }
        }
    }
}
