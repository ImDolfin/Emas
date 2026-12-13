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
        /// Filters can supply missing pose channels, withdraw them and resume after disable/reset without changing raw SDK
        /// availability.
        /// </summary>
        [Test]
        public void Filters_SupplyMissingChannelsAndRetainIndependentAvailability()
        {
            // Arrange
            Spatial positionOnly = Create("estimated heading", out Probe headingModel);
            positionOnly.SetCartesianPosition(new Double3(10, 0, 0));
            PoseEstimate heading = positionOnly.gameObject.AddComponent<PoseEstimate>();
            heading.Rotation = Quaternion.AngleAxis(90, Vector3.up);
            Spatial rotationOnly = Create("estimated position", out Probe positionModel);
            Quaternion rawRotation = Quaternion.AngleAxis(20, Vector3.forward);
            rotationOnly.SetSourceRotation(rawRotation);
            PoseEstimate position = rotationOnly.gameObject.AddComponent<PoseEstimate>();
            position.Position = new Double3(5, 6, 7);

            // Act
            TestRealm.Update();

            // Assert
            Assert.That(headingModel.Request.RotationContext.Rotation.HasValue, Is.True);
            Assert.That(positionModel.Request.PositionContext.Position, Is.EqualTo(position.Position));
            Assert.That(Quaternion.Angle(positionOnly.transform.rotation, heading.Rotation.Value), Is.LessThan(0.01f));
            Assert.That(rotationOnly.transform.position, Is.EqualTo(new Vector3(5, 6, 7)));
            Assert.That(rotationOnly.IsInRange, Is.True);
            Assert.That(positionOnly.HasRotation, Is.False);
            Assert.That(rotationOnly.HasPosition, Is.False);
            Assert.That(positionOnly.Position, Is.EqualTo(new Double3(10, 0, 0)));
            Assert.That(Quaternion.Angle(rotationOnly.Rotation, rawRotation), Is.LessThan(0.01f));
            Assert.That(rotationOnly.TryGetObservedUnityPose(out _), Is.False,
                "An estimated position must not become a raw observation.");

            // Act. Withdrawal stops writing that channel without invalidating the independent one.
            heading.DropRotation = true;
            position.DropPosition = true;
            TestRealm.Update();

            // Assert
            Assert.That(
                Quaternion.Angle(positionOnly.transform.rotation, Quaternion.AngleAxis(90, Vector3.up)),
                Is.LessThan(0.01f));
            Assert.That(positionOnly.IsInRange, Is.True);
            Assert.That(rotationOnly.IsInRange, Is.False);

            // Act. Recovered estimates start from their valid output, rather than a missing channel's default pose.
            heading.DropRotation = false;
            heading.Rotation = Quaternion.AngleAxis(180, Vector3.up);
            position.DropPosition = false;
            position.Position = new Double3(7, 8, 9);
            TestRealm.Update();

            // Assert
            Assert.That(Quaternion.Angle(positionOnly.transform.rotation, heading.Rotation.Value), Is.LessThan(0.01f));
            Assert.That(rotationOnly.transform.position, Is.EqualTo(new Vector3(7, 8, 9)));

            // Act. Disable both filters.
            heading.enabled = false;
            position.enabled = false;
            TestRealm.Update();

            // Assert
            Assert.That(positionOnly.IsInRange, Is.True);
            Assert.That(rotationOnly.IsInRange, Is.False);

            // Act. Give both filters fresh estimates before re-enabling them.
            heading.Rotation = Quaternion.AngleAxis(45, Vector3.up);
            position.Position = new Double3(9, 10, 11);
            heading.enabled = true;
            position.enabled = true;
            TestRealm.Update();

            // Assert
            Assert.That(Quaternion.Angle(positionOnly.transform.rotation, heading.Rotation.Value), Is.LessThan(0.01f));
            Assert.That(rotationOnly.transform.position, Is.EqualTo(new Vector3(9, 10, 11)));

            // Act. Reset presentation and the clock.
            positionOnly.ResetPresentation();
            rotationOnly.ResetPresentation();
            SpatialSetup.For(TestRealm).ResetTime();
            TestRealm.Update();

            // Assert
            Assert.That(Quaternion.Angle(positionOnly.transform.rotation, heading.Rotation.Value), Is.LessThan(0.01f));
            Assert.That(rotationOnly.transform.position, Is.EqualTo(new Vector3(9, 10, 11)));
            Assert.That(positionOnly.HasRotation || rotationOnly.HasPosition, Is.False);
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

            // Act
            TestRealm.Update();

            // Assert
            Assert.That(ProjectionTestValues.Source(TestRealm).Position, Is.EqualTo(referenceEstimate.Position.Value));
            Assert.That(reference.transform.position, Is.EqualTo(Vector3.zero));
            Assert.That(Quaternion.Angle(reference.transform.rotation, Quaternion.identity), Is.LessThan(0.01f));
            Assert.That(Vector3.Distance(peer.transform.position, new Vector3(0, 0, 10)), Is.LessThan(0.0001f));
            Assert.That(peer.IsInRange, Is.True);
            Assert.That(estimated.IsInRange, Is.False);
            Assert.That(rawOutside.IsInRange, Is.False,
                "A filter must not pull an out-of-range raw observation into view.");
            Assert.That(reference.HasPosition || reference.HasRotation, Is.False);
            Assert.That(reference.TryGetObservedUnityPose(out _), Is.False);

            // Act. Move the estimated peer to the range limit.
            estimatedPose.Position = new Double3(120, 0, 0);
            TestRealm.Update();

            // Assert
            Assert.That(estimated.IsInRange, Is.True);
            Assert.That(Vector3.Distance(estimated.transform.position, new Vector3(0, 0, 20)), Is.LessThan(0.0001f));

            // Act. Withdraw the followed position.
            referenceEstimate.DropPosition = true;
            TestRealm.Update();

            // Assert
            Assert.That(reference.IsInRange, Is.False);
            Assert.That(ProjectionTestValues.Source(TestRealm).IsAvailable, Is.False);
            Assert.That(peer.IsInRange, Is.True, "Reference loss preserves the last valid frame for peers.");
            Assert.That(Vector3.Distance(peer.transform.position, new Vector3(0, 0, 10)), Is.LessThan(0.0001f));

            // Act. Restore the followed position.
            referenceEstimate.DropPosition = false;
            TestRealm.Update();

            // Assert
            Assert.That(reference.IsInRange && peer.IsInRange, Is.True);
            Assert.That(Vector3.Distance(peer.transform.position, new Vector3(0, 0, 10)), Is.LessThan(0.0001f));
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

            // Act
            TestRealm.Update();

            // Assert
            double firstReceipt = estimate.Time;
            Assert.That(model.Request.PositionSeconds, Is.EqualTo(0.2d).Within(0.00001d));
            Assert.That(model.Request.RotationSeconds, Is.EqualTo(0.2d).Within(0.00001d));
            Assert.That(spatial.transform.position.x, Is.EqualTo(7f).Within(0.0001f));
            Assert.That(Quaternion.Angle(spatial.transform.rotation,
                Quaternion.AngleAxis((float)(0.2d * 180d / Math.PI), Vector3.up)), Is.LessThan(0.01f));

            // Act. Equal held estimates age normally instead of being marked fresh at every projection.
            yield return new WaitForSecondsRealtime(0.03f);
            TestRealm.Update();

            // Assert
            double heldAge = estimate.Time - firstReceipt;
            Assert.That(model.Request.PositionSeconds, Is.EqualTo(0.2d + heldAge).Within(0.00001d));
            Assert.That(model.Request.RotationSeconds, Is.EqualTo(0.2d + heldAge).Within(0.00001d));

            // Act. Change only the estimated position.
            estimate.Position = new Double3(20, 0, 0);
            TestRealm.Update();

            // Assert
            double positionReceipt = estimate.Time;
            Assert.That(model.Request.PositionSeconds, Is.EqualTo(0.2d).Within(0.00001d));
            Assert.That(model.Request.RotationSeconds, Is.EqualTo(0.2d + positionReceipt - firstReceipt).Within(0.00001d));

            // Act. Withdraw the rotation, then supply a fresh estimate.
            estimate.DropRotation = true;
            TestRealm.Update();
            yield return new WaitForSecondsRealtime(0.03f);
            estimate.DropRotation = false;
            estimate.Rotation = Quaternion.AngleAxis(45, Vector3.up);
            TestRealm.Update();

            // Assert
            Assert.That(model.Request.PositionSeconds, Is.EqualTo(0.2d + estimate.Time - positionReceipt).Within(0.00001d));
            Assert.That(model.Request.RotationSeconds, Is.EqualTo(0.2d).Within(0.00001d));

            // Act. Reset presentation and return to automatic timing.
            spatial.ResetPresentation();
            SpatialSetup.For(TestRealm).ResetTime();
            SpatialSetup.For(TestRealm).Timing.PredictionTime = 0;
            TestRealm.Update();

            // Assert
            Assert.That(model.Request.PositionSeconds, Is.EqualTo(0d).Within(0.00001d));
            Assert.That(model.Request.RotationSeconds, Is.EqualTo(0d).Within(0.00001d));
            Assert.That(spatial.transform.position.x, Is.EqualTo(20f).Within(0.0001f));
            Assert.That(Quaternion.Angle(spatial.transform.rotation, estimate.Rotation.Value), Is.LessThan(0.01f));
            Assert.That(spatial.HasPosition || spatial.HasRotation, Is.False);
            Assert.That(spatial.PositionTime.HasValue || spatial.RotationTime.HasValue, Is.False);
        }
    }
}
