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
        [TestCase(false)]
        [TestCase(true)]
        public void ConstantTurnAcceleration_EstimatesAcceleratingTurns(bool geographic)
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

            // Act
            Realm.Update();

            // Assert
            double poseError = Error(poses, expected);
            double velocityError = Error(supplied, expected);
            double turnError = Error(control, expected);
            TestContext.WriteLine(
                "Accelerating turn: CTA poses=" + poseError + " m; CTA velocities=" + velocityError
                    + " m; CT=" + turnError + " m");
            Assert.That(poseError, Is.LessThan(0.008d));
            Assert.That(velocityError, Is.LessThan(0.008d));
            Assert.That(Error(currentOnly, expected), Is.LessThan(0.008d));
            Assert.That(turnError, Is.GreaterThan(0.3d));
            Assert.That(Quaternion.Angle(poses.transform.rotation, Attitude(initial, rate, 0.64d)), Is.LessThan(0.08f));

            // Act. Repeat the same prediction.
            Realm.Update();

            // Assert
            Assert.That(Error(poses, expected), Is.LessThan(0.008d));
            Assert.That(poses.PositionTime, Is.EqualTo(Stamp(0.24d)));

            // Act. SDK velocity predates the new pose. The fit must supply its endpoint value,
            // rather than starting the next prediction with an old held speed.
            SetPose(supplied, Path(initial, rate, velocity, acceleration, 0.3d), Attitude(initial, rate, 0.3d), 0.3d);
            Realm.Update();

            // Assert
            Assert.That(Error(supplied, Path(initial, rate, velocity, acceleration, 0.7d)), Is.LessThan(0.008d));
        }

        /// <summary>
        /// Supplied motion overrides the fit. Fresh samples rebuild the fit after a reset.
        /// </summary>
        [Test]
        public void ConstantTurnAcceleration_PreservesSdkOverridesAndResetRecovery()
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

            // Assert
            Double3 expected = position + Path(observed, rate, currentVelocity, Cross(rate, currentVelocity) * -1d, 0.4d);
            Assert.That(Error(spatial, expected), Is.LessThan(0.008d));

            // Act. Replace fitted velocity with an explicit zero.
            spatial.ClearVelocity();
            SetVelocity(spatial, default(Double3), Stamp(0.24d));
            Realm.Update();

            // Assert
            Assert.That(Error(spatial, position), Is.LessThan(0.002d));

            // Act. The first teleported sample holds position. Later samples recover velocity and acceleration.
            spatial.ClearVelocity();
            spatial.ClearAcceleration();
            spatial.ClearAngularVelocity();
            SetPose(spatial, new Double3(1000, 0, 0), Quaternion.identity, 0.3d);
            spatial.ResetPresentation();
            Realm.Update();

            // Assert
            Assert.That(Error(spatial, new Double3(1000, 0, 0)), Is.LessThan(0.001d));

            // Act and assert. Check the initial recovery from the new samples.
            SetPose(spatial, new Double3(1001, 0, 0), Quaternion.identity, 0.4d);
            Realm.Update();
            Assert.That(Error(spatial, new Double3(1005, 0, 0)), Is.LessThan(0.001d));

            // Act and assert. Check the recovered acceleration on the next sample.
            SetPose(spatial, new Double3(1004, 0, 0), Quaternion.identity, 0.5d);
            Realm.Update();
            Assert.That(Error(spatial, new Double3(1036, 0, 0)), Is.LessThan(0.001d));
        }

        /// <summary>Rejects non-finite gravity and invalid prediction horizons.</summary>
        [Test]
        public void ConstantTurnAcceleration_RejectsInvalidSettingsAndHorizons()
        {
            // Arrange
            ConstantTurnAccelerationExtrapolation strategy = new ConstantTurnAccelerationExtrapolation();

            // Act and assert
            Assert.Throws<ArgumentOutOfRangeException>(() => strategy.Gravity = float.NaN);
            Assert.Throws<ArgumentOutOfRangeException>(
                () => strategy.Predict(new PredictionRequest(
                    default(ExtrapolationContext),
                    default(ExtrapolationContext),
                    default(Double3),
                    Quaternion.identity,
                    -1,
                    0)));
            Assert.Throws<ArgumentOutOfRangeException>(
                () => strategy.Predict(new PredictionRequest(
                    default(ExtrapolationContext),
                    default(ExtrapolationContext),
                    default(Double3),
                    Quaternion.identity,
                    0,
                    double.PositiveInfinity)));
        }

        /// <summary>
        /// Without attitude, prediction estimates world acceleration and requires velocity to move.
        /// </summary>
        [Test]
        public void ConstantTurnAcceleration_MissingAttitudeUsesWorldMotion()
        {
            // Arrange
            Spatial spatial = Create("CTA no attitude", new ConstantTurnAccelerationExtrapolation());
            Double3 origin = ProjectionTestValues.Source(Realm).Position;
            spatial.SetCartesianPosition(origin, Stamp(0.2d));
            SetVelocity(spatial, new Double3(5, 0, 0), Stamp(0));
            SetVelocity(spatial, new Double3(7, 0, 0), Stamp(0.1d));
            AdvanceClock();

            // Act
            Realm.Update();

            // Assert
            Assert.That(Double3.Distance(ProjectionTestValues.Local(Realm).ToSimulationPosition(spatial.transform.position),
                origin + new Double3(5.2d, 0, 0)), Is.LessThan(0.001d));

            // Act. Clear the velocity and reset presentation.
            spatial.ClearVelocity();
            SetAcceleration(spatial, new Double3(20, 0, 0), Stamp(0.2d));
            spatial.ResetPresentation();
            Realm.Update();

            // Assert
            Assert.That(
                Double3.Distance(ProjectionTestValues.Local(Realm).ToSimulationPosition(spatial.transform.position), origin),
                Is.LessThan(0.001d));
        }
    }
}
