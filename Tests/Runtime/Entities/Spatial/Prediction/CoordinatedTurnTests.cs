using System;
using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Tests
{
    /// <summary>Checks steady-turn reconstruction and presentation against sampled flight paths.</summary>
    public sealed class CoordinatedTurnTests : TurnPredictionTestFixture
    {
        private static readonly string[] DefaultPacketCorrectionTracksThePredictedTrajectoryObservations =
        {
            "SamplesSteadyFrames",
            "FollowsPredictedPosition",
            "FollowsPredictedAttitude",
        };

        /// <summary>
        /// Pose history recovers the current flight tangent. An SDK velocity overrides the estimate.
        /// </summary>
        /// <param name="suppliedRate">Whether the angular rate comes from the SDK or timestamped attitudes.</param>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase(false, "UsesExplicitMotion")]
        [TestCase(true, "UsesExplicitMotion")]
        [TestCase(false, "RecoversEndpointVelocity")]
        [TestCase(true, "RecoversEndpointVelocity")]
        [TestCase(false, "PredictsAttitude")]
        [TestCase(true, "PredictsAttitude")]
        [TestCase(false, "StraightLineUsesCompatibleMotion")]
        [TestCase(true, "StraightLineUsesCompatibleMotion")]
        [TestCase(false, "RepeatedProjectionIsStable")]
        [TestCase(true, "RepeatedProjectionIsStable")]
        [TestCase(false, "RetainsPositionTime")]
        [TestCase(true, "RetainsPositionTime")]
        public void SteadyTurn_PositionHistoryRecoversEndpointVelocity(bool suppliedRate, string observation)
        {
            // Arrange
            CoordinatedTurnExtrapolation model = new CoordinatedTurnExtrapolation();
            Spatial estimated = Create("pose-derived", model);
            Spatial supplied = Create("SDK velocity", model);
            Spatial straight = Create("SDK zero", model);
            Quaternion initial = Quaternion.Euler(15, 20, -30);
            Double3 rate = new Double3(0.2d, 1.2d, -0.3d);
            Double3 bodyVelocity = new Double3(4, 2, 150);

            // Give each root the same poses and vary which motion channels it receives.
            foreach (double time in new[] { 0d, 0.025d, 0.07d, 0.115d, 0.18d, 0.24d })
            {
                Quaternion attitude = Attitude(initial, rate, time);
                Double3 position = Path(initial, rate, bodyVelocity, default(Double3), time);
                SetPose(estimated, position, attitude, time);
                SetPose(supplied, position, attitude, time);
                SetPose(straight, position, attitude, time);
                SetVelocity(supplied, ToSourceVector(Rotate(attitude, bodyVelocity)), Stamp(time));
                SetVelocity(straight, default(Double3), Stamp(time));
                if (suppliedRate)
                {
                    estimated.SetBodyAngularVelocity(rate, CoordinateSystem.Unity, Stamp(time));
                    supplied.SetBodyAngularVelocity(rate, CoordinateSystem.Unity, Stamp(time));
                    straight.SetBodyAngularVelocity(rate, CoordinateSystem.Unity, Stamp(time));
                }

                if (time == 0)
                {
                    Realm.Update();
                }
            }

            Double3 expected = Path(initial, rate, bodyVelocity, default(Double3), 0.64d);

            // Act. Advance the common clock to the prediction target.
            AdvanceClock();
            Realm.Update();
            Vector3 firstPrediction = estimated.transform.position;

            // Reevaluate the held samples to detect feedback into the source history.
            Realm.Update();

            // Assert
            double estimateError = Error(estimated, expected);
            double suppliedError = Error(supplied, expected);
            TestContext.WriteLine("Turn error: pose-derived=" + estimateError + " m; supplied=" + suppliedError + " m");
            switch (observation)
            {
                case "UsesExplicitMotion":
                    Assert.That(suppliedError, Is.LessThan(0.002d));
                    break;
                case "RecoversEndpointVelocity":
                    Assert.That(estimateError, Is.LessThan(0.004d));
                    break;
                case "PredictsAttitude":
                    Assert.That(
                        Quaternion.Angle(estimated.transform.rotation, Attitude(initial, rate, 0.64d)),
                        Is.LessThan(0.08f));
                    break;
                case "StraightLineUsesCompatibleMotion":
                    Assert.That(
                        Error(straight, Path(initial, rate, bodyVelocity, default(Double3), 0.24d)),
                        Is.LessThan(0.002d));
                    break;
                case "RepeatedProjectionIsStable":
                    Assert.That(Vector3.Distance(estimated.transform.position, firstPrediction), Is.LessThan(0.004f));
                    break;
                case "RetainsPositionTime":
                    Assert.That(estimated.PositionTime, Is.EqualTo(Stamp(0.24d)));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>
        /// Cold batches and reset windows reconstruct velocity with supplied inertial acceleration, including explicit zero.
        /// </summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("UsesInertialAcceleration")]
        [TestCase("TeleportDiscardsHistory")]
        [TestCase("FreshMotionResumesPrediction")]
        public void PositionHistory_UsesInertialAccelerationAndRestartsAfterTeleport(string observation)
        {
            // Arrange
            Realm.ReferenceFrame = new ReferenceFrame
            {
                Space = ReferenceSpace.Geographic,
                GeographicPosition = new GeoPosition(48, 11, 1200)
            };
            CoordinatedTurnExtrapolation model = new CoordinatedTurnExtrapolation();
            Spatial spatial = Create("accelerating turn", model);
            Quaternion initial = Quaternion.Euler(10, 30, 20);
            Double3 rate = new Double3(0.3d, 0.8d, 0.1d);
            Double3 velocity = new Double3(2, 1, 100);
            Double3 acceleration = new Double3(1, -2, 8);
            foreach (double time in new[] { 0d, 0.045d, 0.12d, 0.24d })
            {
                Quaternion attitude = Attitude(initial, rate, time);
                SetPose(spatial, Path(initial, rate, velocity, acceleration, time), attitude, time);
                spatial.SetBodyAngularVelocity(rate, CoordinateSystem.Unity, Stamp(time));
                Double3 currentVelocity = velocity + acceleration * time;
                SetAcceleration(
                    spatial,
                    ToSourceVector(Rotate(attitude, acceleration + Cross(rate, currentVelocity))),
                    Stamp(time));
            }

            // Act. Advance past the newest observed turn.
            AdvanceClock();
            Realm.Update();

            double approachError = Error(spatial, Path(initial, rate, velocity, acceleration, 0.64d));

            // Start a new trajectory on the other side of the discontinuity.
            SetPose(spatial, new Double3(1000, 0, 0), Quaternion.identity, 0.3d);
            spatial.ClearAcceleration();
            spatial.ClearAngularVelocity();
            spatial.ResetPresentation();
            Realm.Update();

            double resetError = Error(spatial, new Double3(1000, 0, 0));

            // Publish a second sample after the teleport.
            SetPose(spatial, new Double3(1001, 0, 0), Quaternion.identity, 0.4d);
            SetAcceleration(spatial, default(Double3), Stamp(0.4d));
            Realm.Update();

            // Assert
            switch (observation)
            {
                case "UsesInertialAcceleration":
                    Assert.That(approachError, Is.LessThan(0.004d));
                    break;
                case "TeleportDiscardsHistory":
                    Assert.That(resetError, Is.LessThan(0.001d));
                    break;
                case "FreshMotionResumesPrediction":
                    Assert.That(Error(spatial, new Double3(1005, 0, 0)), Is.LessThan(0.001d));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>
        /// Default packet correction and optional smoothing retain steady-turn tracking at the shared predicted time.
        /// </summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        /// <returns>An iterator delivering a continuous timestamped aircraft stream.</returns>
        [UnityTest]
        public IEnumerator ContinuousTurn_DefaultPacketCorrectionTracksThePredictedTrajectory(
            [ValueSource(nameof(DefaultPacketCorrectionTracksThePredictedTrajectoryObservations))] string observation)
        {
            bool checkedObservation = false;

            // Arrange
            ReferenceFrame frame = Realm.ReferenceFrame;
            Double3 origin = frame.Position;
            frame.Source = SpatialSetup.Source(Realm, new Key("turns", new Kind("turn"), "reference"));
            SpatialSetup.For(Realm).Timing.ClockReference = frame.Source;
            frame.FollowRotation = false;
            SpatialSetup.For(Realm).Timing.PredictionTime = 0.1f;
            Spatial reference = CreateReference("reference");
            reference.SetCartesianPosition(origin, Stamp(0));
            Realm.Update();
            CoordinatedTurnExtrapolation model = new CoordinatedTurnExtrapolation();
            Spatial direct = Create("packet correction", model);
            Spatial filtered = Create("with smoothing", model);
            Smoothing smoothing = filtered.gameObject.AddComponent<Smoothing>();
            smoothing.PositionHalfLife = 0.08f;
            smoothing.RotationHalfLife = 0.04f;
            Quaternion initial = Quaternion.Euler(15, 20, -30);
            Double3 rate = new Double3(0.2d, 1.2d, -0.3d);
            Double3 bodyVelocity = new Double3(4, 2, 150);
            double started = Time.realtimeSinceStartupAsDouble;
            double maxPositionError = 0;
            float maxAngularError = 0;
            int checkedFrames = 0;

            // Act. Stream the same turn to both roots.
            do
            {
                double time = Time.realtimeSinceStartupAsDouble - started;
                reference.SetCartesianPosition(origin, Stamp(time));
                Quaternion attitude = Attitude(initial, rate, time);
                Double3 position = Path(initial, rate, bodyVelocity, default(Double3), time);
                SetPose(direct, position, attitude, time);
                SetPose(filtered, position, attitude, time);
                Double3 velocity = ToSourceVector(Rotate(attitude, bodyVelocity));
                SetVelocity(direct, velocity, Stamp(time));
                SetVelocity(filtered, velocity, Stamp(time));
                direct.SetBodyAngularVelocity(rate, CoordinateSystem.Unity, Stamp(time));
                filtered.SetBodyAngularVelocity(rate, CoordinateSystem.Unity, Stamp(time));
                Realm.Update();

                // Let the filter settle, then use the shared target to account for frame scheduling jitter.
                if (time > 0.25d)
                {
                    double target = SpatialSetup.For(Realm).ProjectedTime.Value.ElapsedSince(Stamp(0));
                    Double3 expected = Path(initial, rate, bodyVelocity, default(Double3), target);
                    Quaternion expectedRotation = Attitude(initial, rate, target);
                    maxPositionError = Math.Max(maxPositionError, Math.Max(Error(direct, expected), Error(filtered, expected)));
                    maxAngularError = Mathf.Max(
                        maxAngularError,
                        Mathf.Max(
                            Quaternion.Angle(direct.transform.rotation, expectedRotation),
                            Quaternion.Angle(filtered.transform.rotation, expectedRotation)));
                    checkedFrames++;
                }

                yield return new WaitForSecondsRealtime(1f / 60f);
            }
            while (Time.realtimeSinceStartupAsDouble - started < 0.55d);

            // Assert
            TestContext.WriteLine(
                "Continuous turn: max position error=" + maxPositionError
                    + " m; max angular error=" + maxAngularError + " degrees");
            if (observation == "SamplesSteadyFrames")
            {
                checkedObservation = true;
                Assert.That(checkedFrames, Is.GreaterThan(2));
            }
            // Allow the packet-correction transient and variable editor frame spacing,
            // while rejecting a delayed trajectory (15 m behind at this speed and lead).
            switch (observation)
            {
                case "FollowsPredictedPosition":
                    checkedObservation = true;
                    Assert.That(maxPositionError, Is.LessThan(1d));
                    break;
                case "FollowsPredictedAttitude":
                    checkedObservation = true;
                    Assert.That(maxAngularError, Is.LessThan(0.2f));
                    break;
            }

            if (!checkedObservation)
            {
                throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }
    }
}
