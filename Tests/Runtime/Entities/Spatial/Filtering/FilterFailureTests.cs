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
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase(false, "SourceStaysActive")]
        [TestCase(true, "SourceStaysActive")]
        [TestCase(false, "FailedReferenceUnavailable")]
        [TestCase(true, "FailedReferenceUnavailable")]
        [TestCase(false, "RetainsPrimaryError")]
        [TestCase(true, "RetainsPrimaryError")]
        [TestCase(false, "ErrorMessageDescribesFailure")]
        [TestCase(true, "ErrorMessageDescribesFailure")]
        [TestCase(false, "ProjectionReferenceUnavailable")]
        [TestCase(true, "ProjectionReferenceUnavailable")]
        [TestCase(false, "HealthyGhostAvailable")]
        [TestCase(true, "HealthyGhostAvailable")]
        [TestCase(false, "HealthyPlacementRetained")]
        [TestCase(true, "HealthyPlacementRetained")]
        public void ProcessingFailure_IsolatesReferenceAndPreservesPrimaryError(bool failInStrategy, string observation)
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

            // Capture the expected processing and cleanup errors during the failing update.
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

            Exception failure = reference.LastError;
            TestRealm.Update();

            // Clear the application error before projecting the remaining roots.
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
            switch (observation)
            {
                case "SourceStaysActive":
                    Assert.That(Source.IsActive, Is.True);
                    break;
                case "FailedReferenceUnavailable":
                    Assert.That(reference.IsAvailable, Is.False);
                    break;
                case "RetainsPrimaryError":
                    Assert.That(reference.LastError, Is.SameAs(failure));
                    break;
                case "ErrorMessageDescribesFailure":
                    Assert.That(failure?.Message, Does.Contain("calculation failed"));
                    break;
                case "ProjectionReferenceUnavailable":
                    Assert.That(ProjectionTestValues.Source(TestRealm).IsAvailable, Is.False);
                    break;
                case "HealthyGhostAvailable":
                    Assert.That(healthy.IsAvailable, Is.True);
                    break;
                case "HealthyPlacementRetained":
                    Assert.That(healthy.transform.position.x, Is.EqualTo(12).Within(0.001f));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>
        /// Automatic reset-hook failures preserve the primary error and isolate the entity across range, clock and source-basis
        /// changes.
        /// </summary>
        /// <param name="boundary">The automatic reset entry point.</param>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase(ResetBoundary.Range, "SourceStaysActive")]
        [TestCase(ResetBoundary.Clock, "SourceStaysActive")]
        [TestCase(ResetBoundary.InputBasis, "SourceStaysActive")]
        [TestCase(ResetBoundary.InputBasisSetter, "SourceStaysActive")]
        [TestCase(ResetBoundary.Range, "SourceHasNoError")]
        [TestCase(ResetBoundary.Clock, "SourceHasNoError")]
        [TestCase(ResetBoundary.InputBasis, "SourceHasNoError")]
        [TestCase(ResetBoundary.InputBasisSetter, "SourceHasNoError")]
        [TestCase(ResetBoundary.Range, "ReportsResetError")]
        [TestCase(ResetBoundary.Clock, "ReportsResetError")]
        [TestCase(ResetBoundary.InputBasis, "ReportsResetError")]
        [TestCase(ResetBoundary.InputBasisSetter, "ReportsResetError")]
        [TestCase(ResetBoundary.Range, "FailedRootDeactivated")]
        [TestCase(ResetBoundary.Clock, "FailedRootDeactivated")]
        [TestCase(ResetBoundary.InputBasis, "FailedRootDeactivated")]
        [TestCase(ResetBoundary.InputBasisSetter, "FailedRootDeactivated")]
        [TestCase(ResetBoundary.Range, "HealthyGhostAvailable")]
        [TestCase(ResetBoundary.Clock, "HealthyGhostAvailable")]
        [TestCase(ResetBoundary.InputBasis, "HealthyGhostAvailable")]
        [TestCase(ResetBoundary.InputBasisSetter, "HealthyGhostAvailable")]
        [TestCase(ResetBoundary.Range, "OnlyHealthyRootIsQueried")]
        [TestCase(ResetBoundary.Clock, "OnlyHealthyRootIsQueried")]
        [TestCase(ResetBoundary.InputBasis, "OnlyHealthyRootIsQueried")]
        [TestCase(ResetBoundary.InputBasisSetter, "OnlyHealthyRootIsQueried")]
        [TestCase(ResetBoundary.Clock, "HealthyClockIsReset")]
        [TestCase(ResetBoundary.Range, "FailedResetIsNotRetried")]
        [TestCase(ResetBoundary.Clock, "FailedResetIsNotRetried")]
        [TestCase(ResetBoundary.InputBasis, "FailedResetIsNotRetried")]
        [TestCase(ResetBoundary.InputBasisSetter, "FailedResetIsNotRetried")]
        [TestCase(ResetBoundary.Range, "FailedGhostUnavailable")]
        [TestCase(ResetBoundary.Clock, "FailedGhostUnavailable")]
        [TestCase(ResetBoundary.InputBasis, "FailedGhostUnavailable")]
        [TestCase(ResetBoundary.InputBasisSetter, "FailedGhostUnavailable")]
        public void ResetFailure_IsolatesEntityAndCompletesOtherClockResets(ResetBoundary boundary, string observation)
        {
            bool checkedObservation = false;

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

            // Act. Trigger the reset through its public operation, then revisit the remaining roots.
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
                ExpectedErrors.Verify(
                    TestRealm.Update,
                    "Accept spatial input.*filter cleanup failed",
                    "Clear trait bindings.*filter cleanup failed");
            }

            int completedResets = resetCalls;
            Timestamp? peerTimeAfterReset = peer.PositionTime;
            filter.Fail = false;
            if (basisReset)
            {
                anchor.ReferenceFrame = new ReferenceFrame { Position = default(Double3) };
            }
            TestRealm.Update();

            // Assert
            switch (observation)
            {
                case "SourceStaysActive":
                    checkedObservation = true;
                    Assert.That(Source.IsActive, Is.True);
                    break;
                case "SourceHasNoError":
                    checkedObservation = true;
                    Assert.That(Source.LastError, Is.Null);
                    break;
                case "ReportsResetError":
                    checkedObservation = true;
                    Assert.That(bad.LastError?.Message, Is.EqualTo("filter cleanup failed"));
                    break;
                case "FailedRootDeactivated":
                    checkedObservation = true;
                    Assert.That(bad.gameObject.activeSelf, Is.False);
                    break;
                case "HealthyGhostAvailable":
                    checkedObservation = true;
                    Assert.That(healthy.IsAvailable, Is.True);
                    break;
                case "OnlyHealthyRootIsQueried":
                    checkedObservation = true;
                    Assert.That(TestRealm.Query().Single(), Is.SameAs(healthy));
                    break;
            }
            if (boundary == ResetBoundary.Clock)
            {
                if (observation == "HealthyClockIsReset")
                {
                    checkedObservation = true;
                    Assert.That(peerTimeAfterReset, Is.Null, "The failed reset must not skip later entities.");
                }
            }
            switch (observation)
            {
                case "FailedResetIsNotRetried":
                    checkedObservation = true;
                    Assert.That(
                        resetCalls,
                        Is.EqualTo(completedResets),
                        "Failed roots must not retry application resets on later scope changes.");
                    break;
                case "FailedGhostUnavailable":
                    checkedObservation = true;
                    Assert.That(bad.IsAvailable, Is.False);
                    break;
            }

            if (!checkedObservation)
            {
                throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>
        /// An invalid custom estimate falls back to valid observations and can recover without corrupting SDK input or skipping
        /// prediction.
        /// </summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("FilterResetsAfterInvalidOutput")]
        [TestCase("FallsBackToObservedPosition")]
        [TestCase("DropsInvalidRotation")]
        [TestCase("PredictionContinuesAfterInvalidOutput")]
        [TestCase("ValidEstimateRecoversPlacement")]
        [TestCase("PreservesRawPosition")]
        [TestCase("DoesNotInventRawRotation")]
        public void Filters_InvalidOutputRetainsValidStateAndCanRecover(string observation)
        {
            // Arrange
            Spatial spatial = Create("recovering filter", out Probe model);
            spatial.SetCartesianPosition(default(Double3), new Timestamp(1000, 0));
            RecoveringFilter filter = spatial.gameObject.AddComponent<RecoveringFilter>();

            // Act. Process the invalid estimate and the next valid estimate from the same filter.
            TestRealm.Update();
            Vector3 fallbackPosition = spatial.transform.position;
            bool fallbackHasRotation = spatial.HasRotation;

            filter.Invalid = false;
            TestRealm.Update();

            // Assert
            switch (observation)
            {
                case "FilterResetsAfterInvalidOutput":
                    Assert.That(filter.Resets, Is.GreaterThanOrEqualTo(1));
                    break;
                case "FallsBackToObservedPosition":
                    Assert.That(fallbackPosition, Is.EqualTo(Vector3.zero));
                    break;
                case "DropsInvalidRotation":
                    Assert.That(fallbackHasRotation, Is.False);
                    break;
                case "PredictionContinuesAfterInvalidOutput":
                    Assert.That(model.Calls, Is.EqualTo(2));
                    break;
                case "ValidEstimateRecoversPlacement":
                    Assert.That(spatial.transform.position.x, Is.EqualTo(10).Within(0.0001f));
                    break;
                case "PreservesRawPosition":
                    Assert.That(spatial.Position, Is.EqualTo(default(Double3)));
                    break;
                case "DoesNotInventRawRotation":
                    Assert.That(spatial.HasRotation, Is.False);
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }
    }
}
