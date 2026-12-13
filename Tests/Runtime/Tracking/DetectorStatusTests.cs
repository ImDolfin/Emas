using System;
using System.Collections.Generic;
using NUnit.Framework;

namespace Emas.Tests
{
    /// <summary>
    /// Checks public source health and collection snapshots across registration lifetimes.
    /// </summary>
    public sealed class DetectorStatusTests
    {
        /// <summary>
        /// A minimal component used to test source identity and availability.
        /// </summary>
        public sealed class StatusGhost : Ghost
        {
        }

        private sealed class ProbeSource : PresenceDetector
        {
            internal Action Starting;
            internal Action Updating;
            internal Action Stopping;
            internal int Stops;

            internal StatusGhost Publish(string id)
            {
                return GetOrCreate<StatusGhost>(id, new Kind("status"));
            }

            /// <summary>Runs the configured startup action to exercise detector status transitions.</summary>
            protected override void OnStart()
            {
                Starting?.Invoke();
            }

            /// <summary>Runs the configured update action, including simulated detector failures.</summary>
            protected override void OnUpdate()
            {
                Updating?.Invoke();
            }

            /// <summary>Counts shutdowns and runs the configured cleanup action.</summary>
            protected override void OnStop()
            {
                Stops++;
                Stopping?.Invoke();
            }
        }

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
        /// Releases all sources and scene objects.
        /// </summary>
        [TearDown]
        public void TearDown()
        {
            _realm.Dispose();
        }

        /// <summary>Startup rollback rethrows the original startup exception.</summary>
        [Test]
        public void StartupFailure_ThrowsOriginalError()
        {
            InvalidOperationException primary = new InvalidOperationException("startup failure");
            Exception thrown = FailStartup(primary, out _, out _);

            Assert.That(thrown, Is.SameAs(primary));
        }

        /// <summary>A later cleanup failure does not replace the startup error.</summary>
        [Test]
        public void StartupFailure_RetainsOriginalError()
        {
            InvalidOperationException primary = new InvalidOperationException("startup failure");
            FailStartup(primary, out ProbeSource source, out _);

            Assert.That(source.LastError, Is.SameAs(primary));
        }

        /// <summary>Startup rollback leaves the detector detached and inactive.</summary>
        [Test]
        public void StartupFailure_ClearsAttachment()
        {
            InvalidOperationException primary = new InvalidOperationException("startup failure");
            FailStartup(primary, out ProbeSource source, out _);

            Assert.That((source.IsAttached, source.IsActive), Is.EqualTo((false, false)));
        }

        /// <summary>Startup rollback clears the detector's anchor and realm references.</summary>
        [Test]
        public void StartupFailure_ClearsOwner()
        {
            InvalidOperationException primary = new InvalidOperationException("startup failure");
            FailStartup(primary, out ProbeSource source, out _);

            Assert.That((source.Anchor, source.Realm), Is.EqualTo(((Anchor)null, (Realm)null)));
        }

        /// <summary>Retry clears the previous startup error before invoking OnStart.</summary>
        [Test]
        public void StartupFailure_RetryClearsErrorBeforeStartup()
        {
            InvalidOperationException primary = new InvalidOperationException("startup failure");
            FailStartup(primary, out ProbeSource source, out Anchor anchor);
            Exception errorOnRetry = primary;
            source.Starting = () => errorOnRetry = source.LastError;

            anchor.AddDetector(source);

            Assert.That(errorOnRetry, Is.Null);
        }

        /// <summary>Retry attaches and activates the detector after startup rollback.</summary>
        [Test]
        public void StartupFailure_RetryStartsDetector()
        {
            InvalidOperationException primary = new InvalidOperationException("startup failure");
            FailStartup(primary, out ProbeSource source, out Anchor anchor);
            source.Starting = null;

            anchor.AddDetector(source);

            Assert.That((source.IsAttached, source.IsActive), Is.EqualTo((true, true)));
        }

        /// <summary>Lifecycle callbacks can discover the bound anchor and realm during rollback.</summary>
        /// <param name="duringCleanup">Whether to observe the cleanup callback instead of startup.</param>
        [TestCase(false, TestName = "StartupFailure_StartupCanReadOwner")]
        [TestCase(true, TestName = "StartupFailure_CleanupCanReadOwner")]
        public void StartupFailure_CallbackExposesOwner(bool duringCleanup)
        {
            InvalidOperationException primary = new InvalidOperationException("startup failure");
            (Anchor Anchor, Realm Realm) owner = default;
            Action<ProbeSource> capture = source => owner = (source.Anchor, source.Realm);

            FailStartup(primary, out _, out Anchor anchor,
                starting: duringCleanup ? null : capture, stopping: duringCleanup ? capture : null);

            Assert.That(owner, Is.EqualTo((anchor, _realm)));
        }

        /// <summary>An update failure remains primary when cleanup also fails.</summary>
        [Test]
        public void UpdateFailure_RetainsPrimaryError()
        {
            InvalidOperationException primary = new InvalidOperationException("runtime failure");
            FailUpdate(primary, out ProbeSource source, out _, out _);

            Assert.That(source.LastError, Is.SameAs(primary));
        }

        /// <summary>A detector stays attached and inactive after update failure.</summary>
        [Test]
        public void UpdateFailure_LeavesInactiveAttachment()
        {
            InvalidOperationException primary = new InvalidOperationException("runtime failure");
            FailUpdate(primary, out ProbeSource source, out _, out _);

            Assert.That((source.IsAttached, source.IsActive), Is.EqualTo((true, false)));
        }

        /// <summary>Update failure makes the failed detector's root unavailable.</summary>
        [Test]
        public void UpdateFailure_MakesGhostUnavailable()
        {
            InvalidOperationException primary = new InvalidOperationException("runtime failure");
            FailUpdate(primary, out _, out StatusGhost ghost, out _);

            Assert.That(ghost.IsAvailable, Is.False);
        }

        /// <summary>Update failure deactivates the failed detector's root GameObject.</summary>
        [Test]
        public void UpdateFailure_DeactivatesGhost()
        {
            InvalidOperationException primary = new InvalidOperationException("runtime failure");
            FailUpdate(primary, out _, out StatusGhost ghost, out _);

            Assert.That(ghost.gameObject.activeSelf, Is.False);
        }

        /// <summary>Update failure removes the failed detector's root from lookup.</summary>
        [Test]
        public void UpdateFailure_RemovesGhostFromLookup()
        {
            InvalidOperationException primary = new InvalidOperationException("runtime failure");
            FailUpdate(primary, out _, out StatusGhost ghost, out _);
            bool found = _realm.TryGetGhost(ghost.Key, out _);

            Assert.That(found, Is.False);
        }

        /// <summary>Update failure invokes detector cleanup once.</summary>
        [Test]
        public void UpdateFailure_StopsDetectorOnce()
        {
            InvalidOperationException primary = new InvalidOperationException("runtime failure");
            FailUpdate(primary, out ProbeSource source, out _, out _);
            _realm.Update();

            Assert.That(source.Stops, Is.EqualTo(1));
        }

        /// <summary>The failed detector's sibling remains in the realm query.</summary>
        [Test]
        public void UpdateFailure_KeepsHealthyGhostAvailable()
        {
            InvalidOperationException primary = new InvalidOperationException("runtime failure");
            FailUpdate(primary, out _, out _, out StatusGhost healthy);

            Assert.That(_realm.Query().Single(), Is.SameAs(healthy));
        }

        /// <summary>Another detector continues updating during and after a sibling failure.</summary>
        [Test]
        public void UpdateFailure_KeepsHealthyDetectorUpdating()
        {
            InvalidOperationException primary = new InvalidOperationException("runtime failure");
            int healthyUpdates = 0;
            FailUpdate(primary, out _, out _, out _, () => healthyUpdates++);
            _realm.Update();

            Assert.That(healthyUpdates, Is.EqualTo(3));
        }

        /// <summary>Detachment retains its cleanup exception for diagnostics.</summary>
        [Test]
        public void CleanupFailure_RetainsError()
        {
            Exception failure = new Exception("cleanup only");
            ProbeSource source = RemoveWithFailure(failure);

            Assert.That(source.LastError, Is.SameAs(failure));
        }

        /// <summary>Detachment identifies the cleanup operation in the error context.</summary>
        [Test]
        public void CleanupFailure_RetainsErrorContext()
        {
            Exception failure = new Exception("cleanup only");
            ProbeSource source = RemoveWithFailure(failure);

            Assert.That(source.LastErrorContext, Does.Contain("OnStop"));
        }

        /// <summary>A cleanup failure does not prevent detector detachment.</summary>
        [Test]
        public void CleanupFailure_DetachesDetector()
        {
            Exception failure = new Exception("cleanup only");
            ProbeSource source = RemoveWithFailure(failure);

            Assert.That((source.IsAttached, source.IsActive), Is.EqualTo((false, false)));
        }

        /// <summary>Failing cleanup still runs only once.</summary>
        [Test]
        public void CleanupFailure_StopsDetectorOnce()
        {
            Exception failure = new Exception("cleanup only");
            ProbeSource source = RemoveWithFailure(failure);

            Assert.That(source.Stops, Is.EqualTo(1));
        }

        /// <summary>A captured detector list keeps its previous membership after replacement.</summary>
        [Test]
        public void Detectors_SnapshotRetainsMembershipAfterReplacement()
        {
            ProbeSource source = new ProbeSource();
            Anchor anchor = _realm.GetOrCreateAnchor("first", source);
            IReadOnlyList<PresenceDetector> snapshot = anchor.Detectors;

            anchor.ReplaceDetector(source, new ProbeSource());

            Assert.That(snapshot, Is.EqualTo(new[] { source }));
        }

        /// <summary>A fresh detector list reflects the replacement.</summary>
        [Test]
        public void Detectors_NewSnapshotReflectsReplacement()
        {
            ProbeSource source = new ProbeSource();
            ProbeSource replacement = new ProbeSource();
            Anchor anchor = _realm.GetOrCreateAnchor("first", source);

            anchor.ReplaceDetector(source, replacement);

            Assert.That(anchor.Detectors, Is.EqualTo(new[] { replacement }));
        }

        /// <summary>A captured anchor list keeps its original membership after another anchor registers.</summary>
        [Test]
        public void Anchors_SnapshotRetainsMembershipAfterRegistration()
        {
            Anchor first = _realm.GetOrCreateAnchor("first", new ProbeSource());
            IReadOnlyList<Anchor> snapshot = _realm.Anchors;

            _realm.GetOrCreateAnchor("second", new ProbeSource());

            Assert.That(snapshot, Is.EqualTo(new[] { first }));
        }

        /// <summary>A fresh anchor list reflects registration.</summary>
        [Test]
        public void Anchors_NewSnapshotReflectsRegistration()
        {
            Anchor first = _realm.GetOrCreateAnchor("first", new ProbeSource());

            Anchor second = _realm.GetOrCreateAnchor("second", new ProbeSource());

            Assert.That(_realm.Anchors, Is.EquivalentTo(new[] { first, second }));
        }

        /// <summary>Realm disposal empties the live anchor membership.</summary>
        [Test]
        public void Anchors_NewSnapshotIsEmptyAfterDisposal()
        {
            _realm.GetOrCreateAnchor("first", new ProbeSource());

            _realm.Dispose();

            Assert.That(_realm.Anchors, Is.Empty);
        }

        /// <summary>Realm disposal empties a detached anchor's detector membership.</summary>
        [Test]
        public void Detectors_NewSnapshotIsEmptyAfterDisposal()
        {
            Anchor anchor = _realm.GetOrCreateAnchor("first", new ProbeSource());

            _realm.Dispose();

            Assert.That(anchor.Detectors, Is.Empty);
        }

        private Exception FailStartup(
            InvalidOperationException primary,
            out ProbeSource source,
            out Anchor anchor,
            Action<ProbeSource> starting = null,
            Action<ProbeSource> stopping = null)
        {
            ProbeSource detector = new ProbeSource();
            Anchor owner = _realm.GetOrCreateAnchor("status");
            detector.Starting = () =>
            {
                starting?.Invoke(detector);
                throw primary;
            };
            detector.Stopping = () =>
            {
                stopping?.Invoke(detector);
                throw new Exception("cleanup failure");
            };

            Exception thrown = null;
            ExpectedErrors.Verify(() =>
            {
                try
                {
                    owner.AddDetector(detector);
                }
                catch (InvalidOperationException error)
                {
                    thrown = error;
                }
            }, "cleanup failure");
            detector.Stopping = null;

            source = detector;
            anchor = owner;
            return thrown;
        }

        private void FailUpdate(
            InvalidOperationException primary,
            out ProbeSource source,
            out StatusGhost ghost,
            out StatusGhost other,
            Action healthyUpdate = null)
        {
            source = new ProbeSource();
            ProbeSource healthy = new ProbeSource { Updating = healthyUpdate };
            _realm.GetOrCreateAnchor("status", source, healthy);
            ghost = source.Publish("failed");
            other = healthy.Publish("healthy");
            _realm.Update();
            source.Stopping = () =>
            {
                throw new Exception("cleanup failure");
            };
            source.Updating = () =>
            {
                throw primary;
            };

            ExpectedErrors.Verify(_realm.Update, "runtime failure", "cleanup failure");
            source.Stopping = null;
        }

        private ProbeSource RemoveWithFailure(Exception failure)
        {
            ProbeSource source = new ProbeSource
            {
                Stopping = () =>
                {
                    throw failure;
                }
            };
            Anchor anchor = _realm.GetOrCreateAnchor("status", source);

            ExpectedErrors.Verify(() => anchor.RemoveDetector(source), "cleanup only");
            return source;
        }
    }
}
