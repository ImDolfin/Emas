using System;
using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Checks accelerating turns, SDK overrides and fallback to world motion.</summary>
    public sealed class ConstantTurnAccelerationTests : TurnPredictionTestFixture
    {
        /// <summary>
        /// Recovers constant body acceleration from poses or SDK velocities in Cartesian and ECEF flight.
        /// </summary>
        /// <param name="geographic">
        /// Whether the feed uses ECEF positions and world angular rates rather than Cartesian NED and pose-derived rates.
        /// </param>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase(false, "PredictsFromPoseHistory")]
        [TestCase(true, "PredictsFromPoseHistory")]
        [TestCase(false, "PredictsFromVelocityHistory")]
        [TestCase(true, "PredictsFromVelocityHistory")]
        [TestCase(false, "PredictsFromSingleVelocity")]
        [TestCase(true, "PredictsFromSingleVelocity")]
        [TestCase(false, "ConstantTurnControlLags")]
        [TestCase(true, "ConstantTurnControlLags")]
        [TestCase(false, "PredictsAttitude")]
        [TestCase(true, "PredictsAttitude")]
        [TestCase(false, "PredictsFromSuppliedMotion")]
        [TestCase(true, "PredictsFromSuppliedMotion")]
        public void ConstantTurnAcceleration_EstimatesAcceleratingTurns(bool geographic, string observation)
        {
            // Arrange
            GeoPosition origin = new GeoPosition(48, 11, 1200);
            if (geographic)
            {
                Realm.ReferenceFrame = new ReferenceFrame { Space = ReferenceSpace.Geographic, GeographicPosition = origin };
            }

            ConstantTurnAccelerationExtrapolation strategy = new ConstantTurnAccelerationExtrapolation();
            Spatial poses = Create("CTA poses", strategy);
            Spatial supplied = Create("CTA velocities", strategy);
            Spatial currentOnly = Create("CTA current velocity", strategy);
            Spatial control = Create(
                "constant body speed",
                new CoordinatedTurnExtrapolation());
            Quaternion initial = Quaternion.Euler(15, 20, -30);
            Double3 rate = new Double3(0.2d, 1.2d, -0.3d);
            Double3 velocity = new Double3(4, 2, 150);
            Double3 acceleration = new Double3(1, -2, 8);

            // Compare strategies and SDK input channels against the same accelerating flight path.
            foreach (double time in new[] { 0d, 0.03d, 0.075d, 0.12d, 0.18d, 0.24d })
            {
                Quaternion attitude = Attitude(initial, rate, time);
                Double3 position = Path(initial, rate, velocity, acceleration, time);
                SetPose(poses, position, attitude, time);
                SetPose(supplied, position, attitude, time);
                SetPose(currentOnly, position, attitude, time);
                SetPose(control, position, attitude, time);
                Double3 sourceVelocity = ToSourceVector(Rotate(attitude, velocity + acceleration * time));
                SetVelocity(supplied, sourceVelocity, Stamp(time));
                SetVelocity(control, sourceVelocity, Stamp(time));
                if (geographic)
                {
                    Double3 world = Rotate(attitude, rate);
                    Double3 enu = new Double3(-world.X, -world.Z, -world.Y);
                    poses.SetGeographicAngularVelocity(enu, origin, Stamp(time));
                    supplied.SetGeographicAngularVelocity(enu, origin, Stamp(time));
                    currentOnly.SetGeographicAngularVelocity(enu, origin, Stamp(time));
                    control.SetGeographicAngularVelocity(enu, origin, Stamp(time));
                }
            }

            // A feed may expose only one current SDK velocity. Retained positions can
            // still determine acceleration while keeping that velocity authoritative.
            SetVelocity(currentOnly, ToSourceVector(Rotate(Attitude(initial, rate, 0.24d),
                velocity + acceleration * 0.24d)), Stamp(0.24d));
            AdvanceClock();

            Double3 expected = Path(initial, rate, velocity, acceleration, 0.64d);

            // Act. Predict the common path, then advance one pose beyond its last SDK velocity.
            Realm.Update();

            double poseError = Error(poses, expected);
            double velocityError = Error(supplied, expected);
            double turnError = Error(control, expected);
            double singleVelocityError = Error(currentOnly, expected);
            float attitudeError = Quaternion.Angle(poses.transform.rotation, Attitude(initial, rate, 0.64d));
            SetPose(supplied, Path(initial, rate, velocity, acceleration, 0.3d), Attitude(initial, rate, 0.3d), 0.3d);
            Realm.Update();

            // Assert
            TestContext.WriteLine(
                "Accelerating turn: CTA poses=" + poseError + " m; CTA velocities=" + velocityError
                    + " m; CT=" + turnError + " m");
            switch (observation)
            {
                case "PredictsFromPoseHistory":
                    Assert.That(poseError, Is.LessThan(0.008d));
                    break;
                case "PredictsFromVelocityHistory":
                    Assert.That(velocityError, Is.LessThan(0.008d));
                    break;
                case "PredictsFromSingleVelocity":
                    Assert.That(singleVelocityError, Is.LessThan(0.008d));
                    break;
                case "ConstantTurnControlLags":
                    Assert.That(turnError, Is.GreaterThan(0.3d));
                    break;
                case "PredictsAttitude":
                    Assert.That(attitudeError, Is.LessThan(0.08f));
                    break;
                case "PredictsFromSuppliedMotion":
                    Assert.That(Error(supplied, Path(initial, rate, velocity, acceleration, 0.7d)), Is.LessThan(0.008d));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>
        /// Supplied motion overrides the fit. Fresh samples rebuild the fit after a reset.
        /// </summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("ZeroAccelerationOverridesFit")]
        [TestCase("ZeroVelocityOverridesFit")]
        [TestCase("ResetClearsHistory")]
        [TestCase("FreshMotionRestoresPrediction")]
        public void ConstantTurnAcceleration_PreservesSdkOverridesAndResetRecovery(string observation)
        {
            // Arrange
            ConstantTurnAccelerationExtrapolation strategy = new ConstantTurnAccelerationExtrapolation();
            Spatial spatial = Create("CTA overrides", strategy);
            Quaternion initial = Quaternion.Euler(15, 20, -30);
            Double3 rate = new Double3(0.2d, 1.2d, -0.3d);
            Double3 velocity = new Double3(4, 2, 150);
            Double3 acceleration = new Double3(1, -2, 8);
            foreach (double time in new[] { 0d, 0.06d, 0.12d, 0.18d, 0.24d })
            {
                Quaternion attitude = Attitude(initial, rate, time);
                SetPose(spatial, Path(initial, rate, velocity, acceleration, time), attitude, time);
                SetVelocity(
                    spatial,
                    ToSourceVector(Rotate(attitude, velocity + acceleration * time)),
                    Stamp(time));
                spatial.SetBodyAngularVelocity(rate, CoordinateSystem.Unity, Stamp(time));
            }

            AdvanceClock();
            Realm.Update();
            Double3 position = Path(initial, rate, velocity, acceleration, 0.24d);
            Quaternion observed = Attitude(initial, rate, 0.24d);
            Double3 currentVelocity = velocity + acceleration * 0.24d;

            // Act. Explicit zero acceleration and velocity each take priority over the sample history.
            SetAcceleration(spatial, default(Double3), Stamp(0.24d));
            Realm.Update();

            Double3 expected = position + Path(observed, rate, currentVelocity, Cross(rate, currentVelocity) * -1d, 0.4d);
            double zeroAccelerationError = Error(spatial, expected);

            spatial.ClearVelocity();
            SetVelocity(spatial, default(Double3), Stamp(0.24d));
            Realm.Update();
            double zeroVelocityError = Error(spatial, position);

            // Start a new trajectory after a teleport.
            spatial.ClearVelocity();
            spatial.ClearAcceleration();
            spatial.ClearAngularVelocity();
            SetPose(spatial, new Double3(1000, 0, 0), Quaternion.identity, 0.3d);
            spatial.ResetPresentation();
            Realm.Update();

            double resetError = Error(spatial, new Double3(1000, 0, 0));

            SetPose(spatial, new Double3(1001, 0, 0), Quaternion.identity, 0.4d);
            Realm.Update();
            SetPose(spatial, new Double3(1004, 0, 0), Quaternion.identity, 0.5d);
            Realm.Update();

            // Assert
            switch (observation)
            {
                case "ZeroAccelerationOverridesFit":
                    Assert.That(zeroAccelerationError, Is.LessThan(0.008d));
                    break;
                case "ZeroVelocityOverridesFit":
                    Assert.That(zeroVelocityError, Is.LessThan(0.002d));
                    break;
                case "ResetClearsHistory":
                    Assert.That(resetError, Is.LessThan(0.001d));
                    break;
                case "FreshMotionRestoresPrediction":
                    Assert.That(Error(spatial, new Double3(1036, 0, 0)), Is.LessThan(0.001d));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>Gravity must be finite.</summary>
        [Test]
        public void ConstantTurnAcceleration_RejectsNonfiniteGravity()
        {
            // Arrange
            var strategy = new ConstantTurnAccelerationExtrapolation();

            // Act and assert
            Assert.Throws<ArgumentOutOfRangeException>(() => strategy.Gravity = float.NaN);
        }

        /// <summary>Position and rotation prediction horizons must be finite and nonnegative.</summary>
        /// <param name="positionSeconds">The requested position horizon.</param>
        /// <param name="rotationSeconds">The requested rotation horizon.</param>
        [TestCase(-1d, 0d)]
        [TestCase(0d, double.PositiveInfinity)]
        public void ConstantTurnAcceleration_RejectsInvalidHorizon(double positionSeconds, double rotationSeconds)
        {
            // Arrange
            var strategy = new ConstantTurnAccelerationExtrapolation();

            // Act and assert
            Assert.Throws<ArgumentOutOfRangeException>(() => strategy.Predict(new PredictionRequest(
                default, default, default, Quaternion.identity, positionSeconds, rotationSeconds)));
        }

        /// <summary>
        /// Without attitude, prediction estimates world acceleration and requires velocity to move.
        /// </summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("PredictsFromWorldVelocity")]
        [TestCase("NoMotionWithoutVelocity")]
        public void ConstantTurnAcceleration_MissingAttitudeUsesWorldMotion(string observation)
        {
            // Arrange
            Spatial spatial = Create("CTA no attitude", new ConstantTurnAccelerationExtrapolation());
            Double3 origin = ProjectionTestValues.Source(Realm).Position;
            spatial.SetCartesianPosition(origin, Stamp(0.2d));
            SetVelocity(spatial, new Double3(5, 0, 0), Stamp(0));
            SetVelocity(spatial, new Double3(7, 0, 0), Stamp(0.1d));
            AdvanceClock();

            // Act. Project with no attitude, then clear the velocity and reset presentation.
            Realm.Update();
            Double3 withVelocity = ProjectionTestValues.Local(Realm).ToSimulationPosition(spatial.transform.position);
            spatial.ClearVelocity();
            SetAcceleration(spatial, new Double3(20, 0, 0), Stamp(0.2d));
            spatial.ResetPresentation();
            Realm.Update();

            // Assert
            switch (observation)
            {
                case "PredictsFromWorldVelocity":
                    Assert.That(Double3.Distance(withVelocity, origin + new Double3(5.2d, 0, 0)), Is.LessThan(0.001d));
                    break;
                case "NoMotionWithoutVelocity":
                    Assert.That(
                        Double3.Distance(
                            ProjectionTestValues.Local(Realm).ToSimulationPosition(spatial.transform.position), origin),
                        Is.LessThan(0.001d));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }
    }
}
