using System;
using NUnit.Framework;

namespace Emas.Tests
{
    /// <summary>
    /// Verifies diagnostics retain source, operation and entity context alongside the original exception.
    /// </summary>
    public sealed class ErrorContextTests
    {
        private sealed class ArrivalDetector : PresenceDetector
        {
            internal Action Updating;
            internal Action Stopping;

            /// <summary>Publishes the vehicle used to test error context during initialization.</summary>
            protected override void OnUpdate()
            {
                Updating?.Invoke();
                Detect("42", VehicleKind);
            }

            /// <summary>Runs the cleanup action whose failure must retain detector context.</summary>
            protected override void OnStop()
            {
                Stopping?.Invoke();
            }
        }

        private static readonly Kind VehicleKind = new Kind("car");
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
        /// Releases tracking state.
        /// </summary>
        [TearDown]
        public void TearDown()
        {
            _realm.Dispose();
        }

        /// <summary>
        /// Trait diagnostics retain the detector label, anchor, operation and entity.
        /// </summary>
        [Test]
        public void TraitFailure_IdentifiesOperationAndEntity()
        {
            Presence presence = FailTrait(new InvalidOperationException("trait rejected item"), out ArrivalDetector source);

            // Rename the detector after failure to check that diagnostics keep the original label.
            source.Name = "Renamed";
            _realm.Update();

            // Assert
            Assert.That(
                presence.LastErrorContext,
                Does.Contain("anchor 'vehicles'").And.Contain("source 'ArrivalDetector'")
                    .And.Contain("operation 'Update traits'").And.Contain("kind 'car'").And.Contain("entity '42'"));
        }

        /// <summary>Trait failure is exposed as the original exception on the presence and root.</summary>
        /// <param name="readRoot">Whether to read the diagnostic from the root instead of the presence.</param>
        [TestCase(false, TestName = "TraitFailure_PresenceRetainsOriginalError")]
        [TestCase(true, TestName = "TraitFailure_RootRetainsOriginalError")]
        public void TraitFailure_RetainsOriginalError(bool readRoot)
        {
            Exception failure = new InvalidOperationException("trait rejected item");

            Presence presence = FailTrait(failure, out _);
            Exception retained = readRoot ? presence.Root.LastError : presence.LastError;

            Assert.That(retained, Is.SameAs(failure));
        }

        /// <summary>A detector cleanup failure cannot replace the original updater error.</summary>
        [Test]
        public void Cleanup_PreservesPrimaryError()
        {
            InvalidOperationException primary = new InvalidOperationException("report failed");

            ArrivalDetector source = FailUpdateAndCleanup(primary, out _);

            Assert.That(source.LastError, Is.SameAs(primary));
        }

        /// <summary>A detector cleanup failure cannot replace the original updater error context.</summary>
        [Test]
        public void Cleanup_PreservesPrimaryContext()
        {
            InvalidOperationException primary = new InvalidOperationException("report failed");

            ArrivalDetector source = FailUpdateAndCleanup(primary, out _);

            Assert.That(source.LastErrorContext, Does.Contain("OnUpdate"));
        }

        /// <summary>A successful restart clears the previously recorded detector failure.</summary>
        [Test]
        public void Restart_ClearsFailureDiagnostics()
        {
            InvalidOperationException primary = new InvalidOperationException("report failed");
            ArrivalDetector source = FailUpdateAndCleanup(primary, out Anchor anchor);
            source.Updating = null;
            source.Stopping = null;

            anchor.RestartDetector(source);

            Assert.That((source.LastError, source.LastErrorContext), Is.EqualTo(((Exception)null, (string)null)));
        }

        /// <summary>A successful restart reactivates the detector after update and cleanup failures.</summary>
        [Test]
        public void Restart_ReactivatesFailedDetector()
        {
            InvalidOperationException primary = new InvalidOperationException("report failed");
            ArrivalDetector source = FailUpdateAndCleanup(primary, out Anchor anchor);
            source.Updating = null;
            source.Stopping = null;

            anchor.RestartDetector(source);

            Assert.That(source.IsAttached && source.IsActive, Is.True);
        }

        private Presence FailTrait(Exception failure, out ArrivalDetector source)
        {
            _realm.RegisterPresenceInitializer<TextGhost>(VehicleKind, (presence, root) =>
                root.GetComponent<TextTrait>().Bind(() =>
                {
                    throw failure;
                }));
            source = new ArrivalDetector { Name = " " };
            _realm.GetOrCreateAnchor("vehicles", source);

            ExpectedErrors.Verify(_realm.Update, "vehicles.*ArrivalDetector.*Update traits.*trait rejected item");
            _realm.TryGetPresence(new Key("vehicles", VehicleKind, "42"), out Presence presence);
            return presence;
        }

        private ArrivalDetector FailUpdateAndCleanup(Exception primary, out Anchor anchor)
        {
            ArrivalDetector source = new ArrivalDetector
            {
                Name = "Shared SDK",
                Updating = () =>
                {
                    throw primary;
                },
                Stopping = () =>
                {
                    throw new Exception("cleanup failed");
                }
            };
            anchor = _realm.GetOrCreateAnchor("vehicles", source);

            ExpectedErrors.Verify(_realm.Update, "operation 'OnUpdate'.*report failed", "operation 'OnStop'.*cleanup failed");
            source.Stopping = null;
            return source;
        }

    }
}
