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
        /// Trait diagnostics identify the anchor, unlabeled detector, operation and entity, retaining the original exception and
        /// label.
        /// </summary>
        [Test]
        public void TraitFailure_IdentifiesOperationAndEntity()
        {
            // Arrange
            Exception failure = new InvalidOperationException("trait rejected item");
            _realm.RegisterPresenceInitializer<TextGhost>(VehicleKind, (presence, root) =>
                root.GetComponent<TextTrait>().Bind(() =>
                {
                    throw failure;
                }));
            ArrivalDetector source = new ArrivalDetector { Name = " " };
            _realm.GetOrCreateAnchor("vehicles", source);

            // Act and assert
            ExpectedErrors.Verify(_realm.Update, "vehicles.*ArrivalDetector.*Update traits.*trait rejected item");

            // Assert
            Assert.That(_realm.TryGetPresence(new Key("vehicles", VehicleKind, "42"), out Presence presence), Is.True);
            Assert.That(presence.LastError, Is.SameAs(failure));
            Assert.That(presence.Root.LastError, Is.SameAs(failure));
            Assert.That(presence.LastErrorContext, Does.Contain("anchor 'vehicles'").And.Contain("source 'ArrivalDetector'"));
            Assert.That(
                presence.LastErrorContext,
                Does.Contain("operation 'Update traits'").And.Contain("kind 'car'").And.Contain("entity '42'"));
            Assert.That(source.IsActive, Is.True);
            Assert.That(source.LastError, Is.Null);
            // Changing the name later must not change the saved error details.
            string recorded = presence.LastErrorContext;

            // Act
            source.Name = "Renamed";
            _realm.Update();

            // Assert
            Assert.That(presence.LastErrorContext, Is.EqualTo(recorded));
        }

        /// <summary>
        /// A detector lifecycle failure still stops its attachment, preserves primary context through cleanup and clears on
        /// restart.
        /// </summary>
        [Test]
        public void Cleanup_PreservesPrimaryContextAndRestartClearsIt()
        {
            // Arrange
            bool failing = true;
            InvalidOperationException primary = new InvalidOperationException("report failed");
            ArrivalDetector source = new ArrivalDetector
            {
                Name = "Shared SDK",
                Updating = () =>
                {
                    if (failing)
                    {
                        throw primary;
                    }
                },
                Stopping = () =>
                {
                    if (failing)
                    {
                        throw new Exception("cleanup failed");
                    }
                }
            };
            Anchor anchor = _realm.GetOrCreateAnchor("vehicles", source);

            // Act and assert
            ExpectedErrors.Verify(_realm.Update, "operation 'OnUpdate'.*report failed", "operation 'OnStop'.*cleanup failed");

            // Assert
            Assert.That(source.LastErrorContext, Does.Contain("OnUpdate"));
            Assert.That(source.LastError, Is.SameAs(primary));
            Assert.That(source.IsAttached, Is.True);
            Assert.That(source.IsActive, Is.False);

            // Act. Fix both errors, then restart. Clear the old errors before accepting new data.
            failing = false;
            anchor.RestartDetector(source);

            // Assert
            Assert.That(source.LastErrorContext, Is.Null);

            // Act
            _realm.Update();

            // Assert
            Assert.That(source.LastError, Is.Null);
            Assert.That(source.IsAttached && source.IsActive, Is.True);
        }

    }
}
