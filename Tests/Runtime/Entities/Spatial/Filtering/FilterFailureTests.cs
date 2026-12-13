using System;
using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Covers isolation and recovery after filter, reset and prediction failures.</summary>
    public sealed class FilterFailureTests : FilterTestSetup
    {
        /// <summary>Identifies the automatic processing-reset boundary exercised by a consumer scenario.</summary>
        public enum ResetBoundary
        {
            /// <summary>Raw input leaves the presentation radius during projection.</summary>
            Range,
            /// <summary>The integrator explicitly restarts the SDK clock.</summary>
            Clock,
            /// <summary>A completion pass discovers a changed shared/local input role.</summary>
            InputBasis,
            /// <summary>A detector supplies new data after its input role changes.</summary>
            InputBasisSetter
        }

        private sealed class RecoveringFilter : Filter
        {
            /// <summary>Controls whether the filter returns an invalid rotation.</summary>
            internal bool Invalid = true;

            /// <summary>Counts discarded filter states.</summary>
            internal int Resets;

            /// <summary>Demonstrates an estimator that first produces an invalid attitude and later recovers.</summary>
            /// <param name="input">Accepted observations.</param>
            /// <param name="context">Filter timing and coordinates.</param>
            /// <returns>An invalid first output or a finite translated estimate after recovery.</returns>
            protected override FilterState Process(FilterState input, FilterContext context)
            {
                if (Invalid)
                {
                    input.Rotation = new Quaternion(0, 0, 0, 0);
                }
                else if (input.Position.HasValue)
                {
                    input.Position += new Double3(10, 0, 0);
                }

                return input;
            }

            /// <summary>Records the framework discarding invalid estimator state.</summary>
            protected override void OnReset()
            {
                Resets++;
            }
        }

        private sealed class FailingFilter : Filter
        {
            /// <summary>Controls whether reset and eligible processing calls fail.</summary>
            internal bool Fail;

            /// <summary>Controls whether a failure also occurs during processing.</summary>
            internal bool FailProcessing = true;

            /// <summary>Stores a callback to run before a reset fails.</summary>
            internal Action Resetting;

            /// <summary>Fails processing on demand to exercise the entity boundary.</summary>
            /// <param name="input">Accepted observation state.</param>
            /// <param name="context">Source coordinates and processing timing.</param>
            /// <returns>The unchanged input while healthy.</returns>
            protected override FilterState Process(FilterState input, FilterContext context)
            {
                if (Fail && FailProcessing)
                {
                    throw new InvalidOperationException("filter calculation failed");
                }
                return input;
            }

            /// <summary>Fails cleanup too so it cannot hide the primary error or stop cleanup of other roots.</summary>
            protected override void OnReset()
            {
                if (Fail)
                {
                    Resetting?.Invoke();
                    throw new InvalidOperationException("filter cleanup failed");
                }
            }
        }

        /// <summary>
        /// Filter and strategy exceptions isolate a followed entity, freeze its reference and retain the primary error even if
        /// cleanup fails.
        /// </summary>
        /// <param name="failInStrategy">True to fail a prediction strategy; false to fail filter processing and cleanup.</param>
        [TestCase(false)]
        [TestCase(true)]
        public void ProcessingFailure_IsolatesReferenceAndPreservesPrimaryError(bool failInStrategy)
        {
            // Arrange
            Ghost reference = Source.Publish("reference");
            Spatial spatial = reference.gameObject.AddComponent<Spatial>();
            spatial.SetCartesianPosition(new Double3(10, 0, 0));
            FailingFilter filter = null;
            Probe strategy = null;
            if (failInStrategy)
            {
                strategy = new Probe();
                reference.gameObject.AddComponent<Extrapolation>().Strategy = strategy;
            }
            else
            {
                filter = reference.gameObject.AddComponent<FailingFilter>();
            }
            Ghost healthy = Source.Publish("healthy");
            Spatial peer = healthy.gameObject.AddComponent<Spatial>();
            peer.SetCartesianPosition(new Double3(12, 0, 0));
            TestRealm.ReferenceFrame.Source = SpatialSetup.Source(TestRealm, reference.Key);
            SpatialSetup.For(TestRealm).Timing.ClockReference = TestRealm.ReferenceFrame.Source;
            TestRealm.Update();
            Assert.That(healthy.transform.position.x, Is.EqualTo(2).Within(0.001f));

            // Act. Fail the next evaluation after the reference has positioned its healthy peer.
            if (failInStrategy)
            {
                strategy.Failure = new InvalidOperationException("strategy calculation failed");
            }
            else
            {
                filter.Fail = true;
                // A nested report from a failing reset hook must not reach the detector failure handler.
                filter.Resetting = () => Source.Report("reference");
            }
            spatial.SetCartesianPosition(new Double3(20, 0, 0));
            peer.SetCartesianPosition(new Double3(22, 0, 0));

            // Act and assert. Check the expected processing and cleanup errors.
            if (failInStrategy)
            {
                ExpectedErrors.Verify(TestRealm.Update, "Prepare spatial source.*strategy calculation failed");
            }
            else
            {
                ExpectedErrors.Verify(
                    TestRealm.Update,
                    "Prepare spatial source.*filter calculation failed",
                    "Clear trait bindings.*Cannot report an entity while its initializer or binding cleanup is running");
            }

            // Assert
            Assert.That(Source.IsActive, Is.True);
            Assert.That(reference.IsAvailable, Is.False);
            Assert.That(reference.LastError.Message, Does.Contain("calculation failed"));
            Assert.That(ProjectionTestValues.Source(TestRealm).IsAvailable, Is.False);
            Assert.That(healthy.IsAvailable, Is.True);
            Assert.That(healthy.transform.position.x, Is.EqualTo(12).Within(0.001f));
            TestRealm.Update();

            // Act. Clearing the application error must leave the failed reference isolated.
            if (failInStrategy)
            {
                strategy.Failure = null;
            }
            else
            {
                filter.Fail = false;
            }
            TestRealm.Update();

            // Assert
            Assert.That(reference.IsAvailable, Is.False);
            Assert.That(reference.LastError, Is.Not.Null);
            Assert.That(healthy.transform.position.x, Is.EqualTo(12).Within(0.001f));
        }

        /// <summary>
        /// Automatic reset-hook failures preserve the primary error and isolate the entity across range, clock and source-basis
        /// changes.
        /// </summary>
        /// <param name="boundary">The automatic reset entry point.</param>
        [TestCase(ResetBoundary.Range)]
        [TestCase(ResetBoundary.Clock)]
        [TestCase(ResetBoundary.InputBasis)]
        [TestCase(ResetBoundary.InputBasisSetter)]
        public void ResetFailure_IsolatesEntityAndCompletesOtherClockResets(ResetBoundary boundary)
        {
            // Arrange
            bool basisReset = boundary == ResetBoundary.InputBasis || boundary == ResetBoundary.InputBasisSetter;
            Anchor anchor = TestRealm.GetOrCreateAnchor("filters", Source);
            if (basisReset)
            {
                anchor.ReferenceFrame = new ReferenceFrame { Position = default(Double3) };
            }
            Ghost bad = Source.Publish("bad reset");
            Spatial spatial = bad.gameObject.AddComponent<Spatial>();
            FailingFilter filter = bad.gameObject.AddComponent<FailingFilter>();
            filter.FailProcessing = false;
            spatial.SetCartesianPosition(new Double3(2, 0, 0), new Timestamp(10, 0));
            Ghost healthy = Source.Publish("healthy");
            Spatial peer = healthy.gameObject.AddComponent<Spatial>();
            peer.SetCartesianPosition(new Double3(1, 0, 0), new Timestamp(10, 0));
            TestRealm.ReferenceFrame.MaxDistance = 5;
            TestRealm.Update();

            // Act and assert. Trigger the reset through its public operation and check the reported error.
            int resetCalls = 0;
            filter.Resetting = () => resetCalls++;
            filter.Fail = true;
            if (boundary == ResetBoundary.Clock)
            {
                ExpectedErrors.Verify(
                    () =>
                    {
                        SpatialSetup.For(TestRealm).ResetTime();
                        TestRealm.Update();
                    },
                    "Accept spatial input.*filter cleanup failed",
                    "Clear trait bindings.*filter cleanup failed");

                // Assert
                Assert.That(peer.PositionTime, Is.Null, "The failed reset must not skip later entities.");
            }
            else if (basisReset)
            {
                anchor.ReferenceFrame = null;
                if (boundary == ResetBoundary.InputBasisSetter)
                {
                    Source.NextUpdate = () =>
                    {
                        spatial.SetCartesianPosition(new Double3(3, 0, 0), new Timestamp(11, 0));
                        peer.SetCartesianPosition(new Double3(2, 0, 0), new Timestamp(11, 0));
                    };
                }
                ExpectedErrors.Verify(
                    TestRealm.Update,
                    "Accept spatial input.*filter cleanup failed",
                    "Clear trait bindings.*filter cleanup failed");
            }
            else
            {
                spatial.SetCartesianPosition(new Double3(20, 0, 0), new Timestamp(11, 0));
                // Committing the out-of-range pose stages the reset for the next update.
                TestRealm.Update();
                Assert.That(spatial.IsInRange, Is.False);
                ExpectedErrors.Verify(
                    TestRealm.Update,
                    "Accept spatial input.*filter cleanup failed",
                    "Clear trait bindings.*filter cleanup failed");
            }

            // Assert
            Assert.That(Source.IsActive, Is.True);
            Assert.That(Source.LastError, Is.Null);
            Assert.That(bad.LastError.Message, Is.EqualTo("filter cleanup failed"));
            Assert.That(bad.IsAvailable, Is.False);
            Assert.That(bad.gameObject.activeSelf, Is.False);
            Assert.That(healthy.IsAvailable, Is.True);
            Assert.That(TestRealm.Query().Single(), Is.SameAs(healthy));

            // Act. Later scope changes must skip the failed root.
            int completedResets = resetCalls;
            filter.Fail = false;
            if (basisReset)
            {
                anchor.ReferenceFrame = new ReferenceFrame { Position = default(Double3) };
            }
            TestRealm.Update();

            // Assert
            Assert.That(
                resetCalls,
                Is.EqualTo(completedResets),
                "Failed roots must not retry application resets on later scope changes.");
            Assert.That(bad.IsAvailable, Is.False);
            Assert.That(bad.LastError, Is.Not.Null);
        }

        /// <summary>
        /// An invalid custom estimate falls back to valid observations and can recover without corrupting SDK input or skipping
        /// prediction.
        /// </summary>
        [Test]
        public void Filters_InvalidOutputRetainsValidStateAndCanRecover()
        {
            // Arrange
            Spatial spatial = Create("recovering filter", out Probe model);
            spatial.SetCartesianPosition(default(Double3), new Timestamp(1000, 0));
            RecoveringFilter filter = spatial.gameObject.AddComponent<RecoveringFilter>();

            // Act
            TestRealm.Update();

            // Assert
            Assert.That(filter.Resets, Is.GreaterThanOrEqualTo(1));
            Assert.That(model.Calls, Is.EqualTo(1));
            Assert.That(spatial.transform.position, Is.EqualTo(Vector3.zero));
            Assert.That(spatial.HasRotation, Is.False);

            // Act. The same filter can return a valid estimate on a later update.
            filter.Invalid = false;
            TestRealm.Update();

            // Assert
            Assert.That(model.Calls, Is.EqualTo(2));
            Assert.That(spatial.transform.position.x, Is.EqualTo(10).Within(0.0001f));
            Assert.That(spatial.Position, Is.EqualTo(default(Double3)));
            Assert.That(spatial.HasRotation, Is.False);
        }
    }
}
