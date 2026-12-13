using System;
using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Tests
{
    /// <summary>Covers position and rotation supplied by filters without raw input.</summary>
    public sealed class FilterChannelTests : FilterTestSetup
    {
        private sealed class PoseEstimate : Filter
        {
            /// <summary>Stores a position estimate to supply when set.</summary>
            internal Double3? Position;

            /// <summary>Stores a rotation estimate to supply when set.</summary>
            internal Quaternion? Rotation;

            /// <summary>Controls whether the filter clears the position estimate.</summary>
            internal bool DropPosition;

            /// <summary>Controls whether the filter clears the rotation estimate.</summary>
            internal bool DropRotation;

            /// <summary>Stores the last local processing time.</summary>
            internal double Time;

            /// <summary>Supplies or withdraws independent estimated channels without editing accepted SDK input.</summary>
            /// <param name="input">The preceding pose estimate.</param>
            /// <param name="context">Source coordinate conventions and filter timing.</param>
            /// <returns>The estimate with the configured channels supplied or unavailable.</returns>
            protected override FilterState Process(FilterState input, FilterContext context)
            {
                Time = context.Time;
                input.Position = DropPosition ? null : Position ?? input.Position;
                input.Rotation = DropRotation ? null : Rotation ?? input.Rotation;
                return input;
            }
        }

        /// <summary>
        /// A filter can withdraw and recover one pose channel while preserving the availability of the raw channels.
        /// </summary>
        [Test]
        public void Filters_SupplyMissingChannelsAndRetainIndependentAvailability()
        {
            // Arrange
            Spatial positionOnly = Create("estimated heading", out _);
            positionOnly.SetCartesianPosition(new Double3(10, 0, 0));
            PoseEstimate heading = positionOnly.gameObject.AddComponent<PoseEstimate>();
            heading.Rotation = Quaternion.AngleAxis(90, Vector3.up);
            Spatial rotationOnly = Create("estimated position", out _);
            Quaternion rawRotation = Quaternion.AngleAxis(20, Vector3.forward);
            rotationOnly.SetSourceRotation(rawRotation);
            PoseEstimate position = rotationOnly.gameObject.AddComponent<PoseEstimate>();
            position.Position = new Double3(5, 6, 7);

            // A filter supplies the missing pose channel on each root.
            TestRealm.Update();

            // Act. Withdraw the estimates and restore them with fresh values.
            heading.DropRotation = true;
            position.DropPosition = true;
            TestRealm.Update();

            Quaternion heldHeading = positionOnly.transform.rotation;
            bool keptPosition = positionOnly.IsInRange;
            bool keptEstimatedPosition = rotationOnly.IsInRange;

            heading.DropRotation = false;
            heading.Rotation = Quaternion.AngleAxis(180, Vector3.up);
            position.DropPosition = false;
            position.Position = new Double3(7, 8, 9);
            TestRealm.Update();

            // Assert
            Assert.That(Quaternion.Angle(heldHeading, Quaternion.AngleAxis(90, Vector3.up)), Is.LessThan(0.01f));
            Assert.That(keptPosition, Is.True);
            Assert.That(keptEstimatedPosition, Is.False);
            Assert.That(rotationOnly.IsInRange, Is.True);
            Assert.That(Quaternion.Angle(positionOnly.transform.rotation, heading.Rotation.Value), Is.LessThan(0.01f));
            Assert.That(rotationOnly.transform.position, Is.EqualTo(new Vector3(7, 8, 9)));
            Assert.That(positionOnly.HasRotation || rotationOnly.HasPosition, Is.False);
            Assert.That(rotationOnly.TryGetObservedUnityPose(out _), Is.False);
        }

        /// <summary>
        /// An estimated pose can supply a followed reference; estimated-only positions use their own range while raw positions
        /// retain observation-based limits.
        /// </summary>
        [Test]
        public void Filters_SupplyFollowedReferenceAndPreserveObservationRange()
        {
            // Arrange
            Spatial reference = Create("estimated reference", out _);
            PoseEstimate referenceEstimate = reference.gameObject.AddComponent<PoseEstimate>();
            referenceEstimate.Position = new Double3(100, 0, 0);
            referenceEstimate.Rotation = Quaternion.AngleAxis(90, Vector3.up);
            Spatial peer = Create("raw peer", out _);
            peer.SetCartesianPosition(new Double3(110, 0, 0));
            peer.SetSourceRotation(Quaternion.identity);
            Spatial estimated = Create("estimated peer", out _);
            PoseEstimate estimatedPose = estimated.gameObject.AddComponent<PoseEstimate>();
            estimatedPose.Position = new Double3(140, 0, 0);
            Spatial rawOutside = Create("raw outside", out _);
            rawOutside.SetCartesianPosition(new Double3(160, 0, 0));
            rawOutside.gameObject.AddComponent<PoseEstimate>().Position = new Double3(110, 0, 0);
            TestRealm.ReferenceFrame.Source = SpatialSetup.Source(TestRealm, reference.GetComponent<Ghost>().Key);
            SpatialSetup.For(TestRealm).Timing.ClockReference = TestRealm.ReferenceFrame.Source;
            TestRealm.ReferenceFrame.MaxDistance = 20;

            // Act. Project the estimates and move the estimated peer to the range limit.
            TestRealm.Update();
            Double3 followedPosition = ProjectionTestValues.Source(TestRealm).Position;
            bool initiallyCulled = !estimated.IsInRange && !rawOutside.IsInRange;

            estimatedPose.Position = new Double3(120, 0, 0);
            TestRealm.Update();
            bool estimatedPeerVisible = estimated.IsInRange;
            Vector3 estimatedPeerPosition = estimated.transform.position;

            // Withdraw the followed position and let the next update restore it.
            referenceEstimate.DropPosition = true;
            TestRealm.Update();
            bool followedPositionLost = !reference.IsInRange && !ProjectionTestValues.Source(TestRealm).IsAvailable;
            bool peerRetained = peer.IsInRange;
            Vector3 peerWhileReferenceMissing = peer.transform.position;

            referenceEstimate.DropPosition = false;
            TestRealm.Update();

            // Assert
            Assert.That(followedPosition, Is.EqualTo(referenceEstimate.Position.Value));
            Assert.That(initiallyCulled, Is.True);
            Assert.That(estimatedPeerVisible, Is.True);
            Assert.That(Vector3.Distance(estimatedPeerPosition, new Vector3(0, 0, 20)), Is.LessThan(0.0001f));
            Assert.That(followedPositionLost, Is.True);
            Assert.That(peerRetained, Is.True, "Reference loss preserves the last valid frame for peers.");
            Assert.That(Vector3.Distance(peerWhileReferenceMissing, new Vector3(0, 0, 10)), Is.LessThan(0.0001f));
            Assert.That(reference.IsInRange && peer.IsInRange, Is.True);
        }

        /// <summary>
        /// Moving filter-only channels start arrival timing at their estimate, retain held age and independently refresh changed
        /// or recovered output.
        /// </summary>
        /// <returns>An iterator that advances the filter's unscaled receipt clock.</returns>
        [UnityTest]
        public IEnumerator Filters_MissingChannelsUseEstimateReceiptTimes()
        {
            // Arrange. Let application uptime advance before the estimator supplies its first pose.
            yield return new WaitForSecondsRealtime(0.03f);
            Spatial spatial = Create("moving estimate", out Probe model);
            model.Model = new ConstantVelocityExtrapolation();
            spatial.SetCartesianVelocity(new Double3(10, 0, 0));
            spatial.SetBodyAngularVelocity(new Double3(0, 1, 0), CoordinateSystem.Unity);
            PoseEstimate estimate = spatial.gameObject.AddComponent<PoseEstimate>();
            estimate.Position = new Double3(5, 0, 0);
            estimate.Rotation = Quaternion.identity;

            // Act. Hold the estimates, refresh each channel independently and return to automatic timing.
            TestRealm.Update();
            double firstReceipt = estimate.Time;
            PredictionRequest first = model.Request;

            yield return new WaitForSecondsRealtime(0.03f);
            TestRealm.Update();
            double heldAge = estimate.Time - firstReceipt;
            PredictionRequest held = model.Request;

            estimate.Position = new Double3(20, 0, 0);
            TestRealm.Update();
            double positionReceipt = estimate.Time;
            PredictionRequest refreshedPosition = model.Request;

            estimate.DropRotation = true;
            TestRealm.Update();
            yield return new WaitForSecondsRealtime(0.03f);
            estimate.DropRotation = false;
            estimate.Rotation = Quaternion.AngleAxis(45, Vector3.up);
            TestRealm.Update();
            double rotationReceipt = estimate.Time;
            PredictionRequest refreshedRotation = model.Request;

            spatial.ResetPresentation();
            SpatialSetup.For(TestRealm).ResetTime();
            SpatialSetup.For(TestRealm).Timing.PredictionTime = 0;
            TestRealm.Update();

            // Assert
            Assert.That(new[] { first.PositionSeconds, held.PositionSeconds, refreshedPosition.PositionSeconds,
                    refreshedRotation.PositionSeconds, model.Request.PositionSeconds },
                Is.EqualTo(new[] { 0.2d, 0.2d + heldAge, 0.2d, 0.2d + rotationReceipt - positionReceipt, 0d })
                    .Within(0.00001d));
            Assert.That(new[] { first.RotationSeconds, held.RotationSeconds, refreshedPosition.RotationSeconds,
                    refreshedRotation.RotationSeconds, model.Request.RotationSeconds },
                Is.EqualTo(new[] { 0.2d, 0.2d + heldAge, 0.2d + positionReceipt - firstReceipt, 0.2d, 0d })
                    .Within(0.00001d));
            Assert.That(spatial.transform.position.x, Is.EqualTo(20f).Within(0.0001f));
            Assert.That(Quaternion.Angle(spatial.transform.rotation, estimate.Rotation.Value), Is.LessThan(0.01f));
            Assert.That(spatial.PositionTime.HasValue || spatial.RotationTime.HasValue, Is.False);
        }
    }
}
