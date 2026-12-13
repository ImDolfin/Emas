using System;
using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Tests
{
    /// <summary>Checks coordinated-turn presentation and correction across updated pose packets.</summary>
    public sealed class CoordinatedTurnPresentationTests : SpatialTestFixture
    {
        private static readonly string[] ContinuousPacketsConvergeAfterMotionStopsObservations =
        {
            "PositionConverges",
            "RotationConverges",
            "RawPositionRetained",
        };

        private static readonly int[] PlaybackModes = { 0, 1, 2 };

        private static readonly string[] CubicPacketChecks =
        {
            "ArrivalPositionContinuous",
            "ArrivalRotationContinuous",
            "PositionFollowsCubicCurve",
            "RotationFollowsCubicCurve",
            "InterruptedPositionContinuous",
            "InterruptedRotationContinuous",
            "SettlesAtAcceptedPosition",
            "SettlesAtAcceptedRotation",
            "PeerPoseUnaffected",
            "NewCorrectionStartsFromPreviousPosition",
            "ResetSnapsToCurrentPosition",
        };

        /// <summary>
        /// Rotating-body second-order motion agrees with an independent trajectory integral across Cartesian handedness,
        /// geographic attitude and ECEF body/world rates.
        /// </summary>
        /// <param name="representation">
        /// Zero for Cartesian NED, one for local geographic attitude, two for body-to-ECEF with world rates.
        /// </param>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase(0, "PredictsPosition")]
        [TestCase(1, "PredictsPosition")]
        [TestCase(2, "PredictsPosition")]
        [TestCase(0, "PredictsAttitude")]
        [TestCase(1, "PredictsAttitude")]
        [TestCase(2, "PredictsAttitude")]
        [TestCase(0, "RetainsRawPosition")]
        [TestCase(1, "RetainsRawPosition")]
        [TestCase(2, "RetainsRawPosition")]
        [TestCase(0, "RetainsRawAcceleration")]
        [TestCase(1, "RetainsRawAcceleration")]
        [TestCase(2, "RetainsRawAcceleration")]
        public void CoordinatedTurn_IntegratesBodyAccelerationAcrossCoordinateRepresentations(
            int representation, string observation)
        {
            bool checkedObservation = false;

            // Arrange. Send the same turning motion using three different source coordinate settings.
            GeoPosition origin = new GeoPosition(48, 11, 1200);
            ReferenceFrame frame = new ReferenceFrame
            {
                Space = representation == 0 ? ReferenceSpace.Cartesian : ReferenceSpace.Geographic,
                Position = representation == 0 ? new Double3(1e9, 0, 0) : origin.ToEarthCentered(),
                Coordinates = CoordinateSystem.NorthEastDown
            };
            _realm.ReferenceFrame = frame;
            SpatialSetup.For(_realm).Timing.Playback = new SynchronousPlayback(representation == 1 ? 0.1f : 0);
            TestGhost ghost = _source.Publish("body second order");
            Spatial spatial = ghost.gameObject.AddComponent<Spatial>();
            Extrapolation extrapolation = ghost.gameObject.AddComponent<Extrapolation>();
            extrapolation.Strategy = new CoordinatedTurnExtrapolation { };
            extrapolation.MaximumExtrapolation = 0.4f;
            Quaternion attitude = Quaternion.Euler(15, 20, -30);
            Vector3 rate = new Vector3(0.1f, 0.6f, 0.2f);
            Vector3 bodyVelocity = new Vector3(3, 2, 120);
            Vector3 bodyAcceleration = new Vector3(0, 0, 2);
            Vector3 velocity = attitude * bodyVelocity;
            Vector3 acceleration = attitude * (bodyAcceleration + Vector3.Cross(rate, bodyVelocity));
            Timestamp time = new Timestamp(1000, 0);
            SetRepresentationPosition(spatial, representation, ProjectionTestValues.Source(_realm, frame).Position, time);
            if (representation == 2)
            {
                spatial.SetEarthCenteredRotation(
                    ProjectionTestValues.Local(_realm, frame)
                        .ToEarthCenteredRotation(attitude, CoordinateSystem.NorthEastDown), sampleTime: time);
                Vector3 worldRate = attitude * rate;
                extrapolation.GetComponent<Spatial>()
                    .SetGeographicAngularVelocity(new Double3(-worldRate.x, -worldRate.z, -worldRate.y), origin, time);
            }
            else
            {
                spatial.SetSourceRotation(ProjectionTestValues.Local(_realm, frame).ToSimulationRotation(attitude), time);
                extrapolation.GetComponent<Spatial>()
                    .SetBodyAngularVelocity(new Double3(rate.x, rate.y, rate.z), CoordinateSystem.Unity, time);
            }

            Double3 sourceVelocity = ProjectionTestValues.Local(
                _realm, frame).ToSimulationPosition(velocity) - ProjectionTestValues.Source(_realm, frame).Position;
            Double3 sourceAcceleration = ProjectionTestValues.Local(
                _realm, frame).ToSimulationPosition(acceleration) - ProjectionTestValues.Source(_realm, frame).Position;
            if (representation == 0)
            {
                spatial.SetCartesianVelocity(sourceVelocity, time);
                spatial.SetCartesianAcceleration(sourceAcceleration, time);
            }
            else
            {
                spatial.SetEarthCenteredVelocity(sourceVelocity, time);
                spatial.SetEarthCenteredAcceleration(sourceAcceleration, time);
            }
            SetRepresentationPosition(
                _source.Publish("body clock").gameObject.AddComponent<Spatial>(),
                representation,
                ProjectionTestValues.Source(_realm, frame).Position,
                new Timestamp(1002, 0));

            // Act
            _realm.Update();

            // Sum body velocity in many small steps to get an independent expected path.
            const int steps = 4000;
            double step = extrapolation.MaximumExtrapolation / (double)steps;
            Double3 expected = default(Double3);
            for (int index = 0; index < steps; index++)
            {
                double seconds = (index + 0.5d) * step;
                Quaternion rotation = attitude * Quaternion.AngleAxis(
                    (float)(rate.magnitude * seconds * 180d / Math.PI), rate.normalized);
                Vector3 current = rotation * (bodyVelocity + bodyAcceleration * (float)seconds);
                expected += new Double3(current.x, current.y, current.z) * step;
            }

            // Assert
            if (observation == "PredictsPosition")
            {
                checkedObservation = true;
                AssertPosition(
                    ghost.transform.position, new Vector3((float)expected.X, (float)expected.Y, (float)expected.Z), 0.004f);
            }
            Quaternion expectedRotation = attitude * Quaternion.AngleAxis(
                rate.magnitude * extrapolation.MaximumExtrapolation * Mathf.Rad2Deg, rate.normalized);
            switch (observation)
            {
                case "PredictsAttitude":
                    checkedObservation = true;
                    Assert.That(Quaternion.Angle(ghost.transform.rotation, expectedRotation), Is.LessThan(0.08f));
                    break;
                case "RetainsRawPosition":
                    checkedObservation = true;
                    Assert.That(spatial.Position, Is.EqualTo(ProjectionTestValues.Source(_realm, frame).Position));
                    break;
                case "RetainsRawAcceleration":
                    checkedObservation = true;
                    Assert.That(extrapolation.GetComponent<Spatial>().Acceleration, Is.EqualTo(sourceAcceleration));
                    break;
            }

            if (!checkedObservation)
            {
                throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>
        /// Missing rates use a coordinated bank turn; supplied zero overrides bank, straight second-order motion has a stable
        /// zero-rate limit, and extreme motion recovers without corrupting raw input.
        /// </summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("BankDeterminesTurnPosition")]
        [TestCase("BankDeterminesTurnAttitude")]
        [TestCase("ZeroRateKeepsStraightPath")]
        [TestCase("ZeroRateKeepsAttitude")]
        [TestCase("NearZeroRateKeepsStraightPath")]
        [TestCase("UnusableRateHoldsPosition")]
        [TestCase("UnusableRateHoldsAttitude")]
        [TestCase("FreshRateRecovers")]
        public void CoordinatedTurn_BankFallbackRespectsZeroOverridesAndRecovery(string observation)
        {
            // Arrange. Start without rotation rates so the strategy must estimate the turn from bank and speed.
            TestGhost ghost = _source.Publish("bank turn");
            Spatial spatial = ghost.gameObject.AddComponent<Spatial>();
            Extrapolation extrapolation = ghost.gameObject.AddComponent<Extrapolation>();
            CoordinatedTurnExtrapolation strategy = new CoordinatedTurnExtrapolation { Gravity = 19.6133f };
            extrapolation.Strategy = strategy;
            extrapolation.MaximumExtrapolation = 0.4f;
            Timestamp time = new Timestamp(1000, 0);
            Quaternion bank = Quaternion.Euler(0, 0, -45);
            spatial.SetCartesianPosition(default(Double3), time);
            spatial.SetSourceRotation(bank, time);
            extrapolation.GetComponent<Spatial>().SetCartesianVelocity(new Double3(0, 0, 100), time);
            _source.Publish("bank clock").gameObject.AddComponent<Spatial>()
                .SetCartesianPosition(default(Double3), new Timestamp(1002, 0));

            // Act. Switch from bank-inferred motion through supplied rates and recover from an unusable rate.
            _realm.Update();
            Vector3 bankPosition = ghost.transform.position;
            Quaternion bankRotation = ghost.transform.rotation;

            double horizon = extrapolation.MaximumExtrapolation;

            // A supplied zero turn rate overrides the bank estimate.
            extrapolation.GetComponent<Spatial>().SetBodyAngularVelocity(default(Double3), CoordinateSystem.Unity, time);
            extrapolation.GetComponent<Spatial>().SetCartesianAcceleration(new Double3(2, 3, 4), time);
            spatial.ResetPresentation();
            _realm.Update();
            Vector3 straight = new Vector3(
                (float)(horizon * horizon), (float)(1.5d * horizon * horizon), (float)(100d * horizon + 2d * horizon * horizon));

            Vector3 zeroRate = ghost.transform.position;
            Quaternion zeroRateRotation = ghost.transform.rotation;

            extrapolation.GetComponent<Spatial>().SetBodyAngularVelocity(new Double3(0, 1e-8, 0), CoordinateSystem.Unity);
            _realm.Update();
            Vector3 nearZeroRate = ghost.transform.position;

            extrapolation.GetComponent<Spatial>()
                .SetBodyAngularVelocity(new Double3(double.MaxValue, double.MaxValue, 0), CoordinateSystem.Unity);
            extrapolation.MaximumExtrapolation = 1;
            spatial.ResetPresentation();
            _realm.Update();

            Vector3 unusableRate = ghost.transform.position;
            Quaternion unusableRateRotation = ghost.transform.rotation;

            extrapolation.GetComponent<Spatial>().ClearAngularVelocity();
            strategy.UseBankAngleWhenRatesUnavailable = false;
            extrapolation.MaximumExtrapolation = 0.4f;
            spatial.ResetPresentation();
            _realm.Update();

            // Assert
            double rate = strategy.Gravity / 100d;
            switch (observation)
            {
                case "BankDeterminesTurnPosition":
                    AssertPosition(bankPosition, new Vector3((float)(100d * (1d - Math.Cos(rate * horizon)) / rate), 0,
                        (float)(100d * Math.Sin(rate * horizon) / rate)), 0.001f);
                    break;
                case "BankDeterminesTurnAttitude":
                    AssertRotation(bankRotation, Quaternion.Euler(0, (float)(rate * horizon * 180d / Math.PI), 0) * bank);
                    break;
                case "ZeroRateKeepsStraightPath":
                    AssertPosition(zeroRate, straight, 0.001f);
                    break;
                case "ZeroRateKeepsAttitude":
                    AssertRotation(zeroRateRotation, bank);
                    break;
                case "NearZeroRateKeepsStraightPath":
                    AssertPosition(nearZeroRate, straight, 0.001f);
                    break;
                case "UnusableRateHoldsPosition":
                    AssertPosition(unusableRate, Vector3.zero);
                    break;
                case "UnusableRateHoldsAttitude":
                    AssertRotation(unusableRateRotation, bank);
                    break;
                case "FreshRateRecovers":
                    AssertPosition(ghost.transform.position, straight, 0.001f);
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>
        /// Future-only attitude cannot bend an older position, while a new matching position enables body-frame coordinated
        /// turns.
        /// </summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("WithoutAttitudeNoLateralTurn")]
        [TestCase("WithoutAttitudeForwardMotion")]
        [TestCase("WithAttitudePredictsTurn")]
        [TestCase("WithAttitudePreservesForwardMotion")]
        public void CoordinatedTurn_UsesOnlyAttitudeAvailableAtThePositionTime(string observation)
        {
            // Arrange
            GeoPosition origin = new GeoPosition(48, 11, 1200);
            _realm.ReferenceFrame = new ReferenceFrame { Space = ReferenceSpace.Geographic, GeographicPosition = origin };
            TestGhost ghost = _source.Publish("independent aircraft channels");
            Spatial spatial = ghost.gameObject.AddComponent<Spatial>();
            Extrapolation extrapolation = ghost.gameObject.AddComponent<Extrapolation>();
            extrapolation.Strategy = new CoordinatedTurnExtrapolation { };
            extrapolation.MaximumExtrapolation = 0.1f;
            spatial.SetGeographicPosition(origin, new Timestamp(1000, 0));
            spatial.SetGeographicRotation(0, 0, 45, new Timestamp(1001, 0));
            extrapolation.GetComponent<Spatial>().SetGeographicVelocity(new Double3(0, 100, 0), origin, new Timestamp(1000, 0));
            _source.Publish("independent aircraft clock").gameObject.AddComponent<Spatial>()
                .SetGeographicPosition(origin, new Timestamp(1002, 0));

            // Act. Advance position to the attitude timestamp after projecting the older pose.
            _realm.Update();
            Vector3 beforeAttitude = ghost.transform.position;

            spatial.SetGeographicPosition(origin, new Timestamp(1001, 0));
            _realm.Update();

            // Assert
            switch (observation)
            {
                case "WithoutAttitudeNoLateralTurn":
                    Assert.That(beforeAttitude.x, Is.EqualTo(0).Within(0.001f));
                    break;
                case "WithoutAttitudeForwardMotion":
                    Assert.That(beforeAttitude.z, Is.EqualTo(10).Within(0.001f));
                    break;
                case "WithAttitudePredictsTurn":
                    Assert.That(ghost.transform.position.x, Is.GreaterThan(0.04f));
                    break;
                case "WithAttitudePreservesForwardMotion":
                    Assert.That(ghost.transform.position.z, Is.EqualTo(10).Within(0.001f));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>
        /// Cubic packet correction retains presentation at arrival, follows a cubic curve, rebases interrupted
        /// position/quaternion corrections, ignores stale packets and resets per root with immediate, buffered or untimed input.
        /// </summary>
        /// <param name="check">The behavior to verify.</param>
        /// <param name="mode">Zero for timed input, one for buffered input, or two for untimed input.</param>
        /// <returns>An iterator that observes packet correction and exact convergence on unscaled time.</returns>
        [UnityTest]
        public IEnumerator CoordinatedTurn_CubicPacketCorrectionRebasesAndRemainsPerRoot(
            [ValueSource(nameof(CubicPacketChecks))] string check,
            [ValueSource(nameof(PlaybackModes))] int mode)
        {
            // Arrange
            float previousScale = Time.timeScale;
            try
            {
                // Act and assert. Measure packet correction with game time paused.
                Time.timeScale = 0;
                yield return AssertCubicPackets(mode, check);
            }
            finally
            {
                Time.timeScale = previousScale;
            }
        }

        /// <summary>
        /// Packets received every presentation frame still correct a stopped aircraft's position and attitude, with or without
        /// additional filtering and with timed, buffered or untimed input.
        /// </summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        /// <returns>An iterator that continuously publishes the stopped pose while packet correction converges.</returns>
        [UnityTest]
        public IEnumerator CoordinatedTurn_ContinuousPacketsConvergeAfterMotionStops(
            [ValueSource(nameof(ContinuousPacketsConvergeAfterMotionStopsObservations))] string observation)
        {
            // Arrange. Compare roots with and without Smoothing, using timestamps, delayed playback and arrival times.
            var results = new (float PositionError, float RotationError, Double3 Position)[6];
            for (int mode = 0; mode < 3; mode++)
            {
                SpatialSetup.For(_realm).Timing.Playback = new SynchronousPlayback(mode == 1 ? 0.05f : 0);
                TestGhost[] ghosts =
                {
                    _source.Publish("continuous packets " + mode),
                    _source.Publish("filtered continuous packets " + mode)
                };
                Timestamp? initialTime = mode == 2 ? (Timestamp?)null : new Timestamp(1000, 0);
                foreach (TestGhost ghost in ghosts)
                {
                    Spatial spatial = ghost.gameObject.AddComponent<Spatial>();
                    spatial.SetCartesianPosition(default(Double3), initialTime);
                    spatial.SetSourceRotation(Quaternion.Euler(0, 0, -30), initialTime);
                    Extrapolation extrapolation = ghost.gameObject.AddComponent<Extrapolation>();
                    extrapolation.Strategy = new CoordinatedTurnExtrapolation();
                    extrapolation.GetComponent<Spatial>().SetCartesianVelocity(new Double3(0, 0, 100), initialTime);
                    extrapolation.GetComponent<Spatial>()
                        .SetBodyAngularVelocity(new Double3(0, 0.2d, 0), CoordinateSystem.Unity, initialTime);
                }

                Smoothing smoothing = ghosts[1].gameObject.AddComponent<Smoothing>();
                smoothing.PositionHalfLife = 0.08f;
                smoothing.RotationHalfLife = 0.04f;
                _realm.Update();

                // Act. Send another stationary packet each frame while the previous correction is still fading.
                double started = Time.realtimeSinceStartupAsDouble;
                Quaternion stoppedRotation = Quaternion.Euler(10, 60, -30);
                do
                {
                    yield return null;
                    double elapsed = Time.realtimeSinceStartupAsDouble - started;
                    Timestamp? time = mode == 2 ? (Timestamp?)null : Timestamp.FromSeconds(1000d + elapsed);
                    foreach (TestGhost ghost in ghosts)
                    {
                        Spatial spatial = ghost.GetComponent<Spatial>();
                        spatial.SetCartesianPosition(new Double3(10, 0, 0), time);
                        spatial.SetSourceRotation(stoppedRotation, time);
                        Extrapolation extrapolation = ghost.GetComponent<Extrapolation>();
                        extrapolation.GetComponent<Spatial>().SetCartesianVelocity(default(Double3), time);
                        extrapolation.GetComponent<Spatial>()
                            .SetBodyAngularVelocity(default(Double3), CoordinateSystem.Unity, time);
                    }

                    _realm.Update();
                }
                while (Time.realtimeSinceStartupAsDouble - started < 0.9d);

                for (int index = 0; index < ghosts.Length; index++)
                {
                    TestGhost ghost = ghosts[index];
                    results[mode * ghosts.Length + index] = (
                        Vector3.Distance(ghost.transform.position, new Vector3(10, 0, 0)),
                        Quaternion.Angle(ghost.transform.rotation, stoppedRotation),
                        ghost.GetComponent<Spatial>().Position);
                }
            }

            // Assert
            switch (observation)
            {
                case "PositionConverges":
                    Assert.That(results.Select(result => result.PositionError), Is.All.LessThanOrEqualTo(0.15f));
                    break;
                case "RotationConverges":
                    Assert.That(results.Select(result => result.RotationError), Is.All.LessThan(1f));
                    break;
                case "RawPositionRetained":
                    Assert.That(results.Select(result => result.Position), Is.All.EqualTo(new Double3(10, 0, 0)));
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(observation));
            }
        }

        /// <summary>
        /// Exercises cubic arrival correction, interruption and per-root state with timed, buffered or untimed input.
        /// </summary>
        /// <param name="mode">Zero for timed input, one for buffered input, or two for untimed input.</param>
        /// <param name="check">The behavior to verify.</param>
        private IEnumerator AssertCubicPackets(int mode, string check)
        {
            // Arrange. Roots that share a strategy must still keep separate packet corrections.
            SpatialSetup.For(_realm).Timing.Playback = new SynchronousPlayback(mode == 1 ? 0.1f : 0);
            TestGhost ghost = _source.Publish("cubic aircraft " + mode);
            TestGhost peer = _source.Publish("independent aircraft " + mode);
            Spatial spatial = ghost.gameObject.AddComponent<Spatial>();
            Spatial peerSpatial = peer.gameObject.AddComponent<Spatial>();
            CoordinatedTurnExtrapolation strategy = new CoordinatedTurnExtrapolation();
            Timestamp? time = mode == 2 ? (Timestamp?)null : new Timestamp(1000, 0);
            foreach (TestGhost root in new[] { ghost, peer })
            {
                Extrapolation extrapolation = root.gameObject.AddComponent<Extrapolation>();
                extrapolation.Strategy = strategy;
                root.gameObject.AddComponent<PacketCorrection>().Duration = 0.2f;
                extrapolation.MaximumExtrapolation = 0.05f;
                extrapolation.GetComponent<Spatial>().SetCartesianVelocity(default(Double3), time);
                extrapolation.GetComponent<Spatial>().SetBodyAngularVelocity(default(Double3), CoordinateSystem.Unity, time);
            }

            spatial.SetCartesianPosition(default(Double3), time);
            spatial.SetSourceRotation(Quaternion.identity, time);
            peerSpatial.SetCartesianPosition(new Double3(50, 0, 0), time);
            peerSpatial.SetSourceRotation(Quaternion.identity, time);
            _source.Publish("cubic clock " + mode).gameObject.AddComponent<Spatial>()
                .SetCartesianPosition(default(Double3), new Timestamp(1005, 0));
            _realm.Update();

            // Act. Advance an interrupted correction, then replace it with a new one and reset.
            spatial.SetCartesianPosition(new Double3(10, 0, 0), mode == 2 ? (Timestamp?)null : new Timestamp(1001, 0));
            spatial.SetSourceRotation(Quaternion.Euler(0, 60, 0), mode == 2 ? (Timestamp?)null : new Timestamp(1001, 0));
            // A sudden packet change must start at the visible pose and follow the expected cubic correction curve.
            double started = Time.realtimeSinceStartupAsDouble;
            _realm.Update();

            Vector3 atArrival = ghost.transform.position;
            Quaternion atArrivalRotation = ghost.transform.rotation;

            yield return AdvanceSmoothing(0.07d);

            double u = Math.Min(
                1d, (Time.realtimeSinceStartupAsDouble - started) / ghost.GetComponent<PacketCorrection>().Duration);
            double weight = u * u * (3d - 2d * u);
            float firstPosition = ghost.transform.position.x;
            Quaternion firstRotation = ghost.transform.rotation;
            double beforeArrival = Time.realtimeSinceStartupAsDouble;

            // Measure the starting pose inside this time interval because the previous frame may be older.
            _realm.Update();
            Vector3 before = ghost.transform.position;
            Quaternion beforeRotation = ghost.transform.rotation;
            spatial.SetCartesianPosition(new Double3(-5, 0, 0), mode == 2 ? (Timestamp?)null : new Timestamp(1002, 0));
            spatial.SetSourceRotation(Quaternion.Euler(0, -30, 0), mode == 2 ? (Timestamp?)null : new Timestamp(1002, 0));
            _realm.Update();

            double elapsed = Time.realtimeSinceStartupAsDouble - beforeArrival;
            float positionJump = Vector3.Distance(ghost.transform.position, before);
            float rotationJump = Quaternion.Angle(ghost.transform.rotation, beforeRotation);

            // Rejected old packets must leave the interrupted correction intact.
            if (time.HasValue)
            {
                spatial.SetCartesianPosition(new Double3(1000, 0, 0), time);
                spatial.SetSourceRotation(Quaternion.Euler(0, 150, 0), time);
            }
            yield return AdvanceSmoothing(0.3d);

            Vector3 settledPosition = ghost.transform.position;
            Quaternion settledRotation = ghost.transform.rotation;

            spatial.SetCartesianPosition(new Double3(20, 0, 0), mode == 2 ? (Timestamp?)null : new Timestamp(1003, 0));
            _realm.Update();
            double remainingCorrection = Math.Abs(ghost.transform.position.x - 20);
            spatial.ResetPresentation();
            _realm.Update();

            // Assert
            switch (check)
            {
                case "ArrivalPositionContinuous":
                    AssertPosition(atArrival, Vector3.zero, 0.01f);
                    break;
                case "ArrivalRotationContinuous":
                    AssertRotation(atArrivalRotation, Quaternion.identity);
                    break;
                case "PositionFollowsCubicCurve":
                    Assert.That(firstPosition, Is.EqualTo(10d * weight).Within(0.15d));
                    break;
                case "RotationFollowsCubicCurve":
                    Assert.That(Quaternion.Angle(firstRotation, Quaternion.Euler(0, (float)(60d * weight), 0)), Is.LessThan(1f));
                    break;
                case "InterruptedPositionContinuous":
                    Assert.That(positionJump, Is.LessThanOrEqualTo(0.02d + 75d * elapsed));
                    break;
                case "InterruptedRotationContinuous":
                    Assert.That(rotationJump, Is.LessThan(0.1d + 450d * elapsed));
                    break;
                case "SettlesAtAcceptedPosition":
                    AssertPosition(settledPosition, new Vector3(-5, 0, 0), 0.001f);
                    break;
                case "SettlesAtAcceptedRotation":
                    AssertRotation(settledRotation, Quaternion.Euler(0, -30, 0));
                    break;
                case "PeerPoseUnaffected":
                    AssertPosition(peer.transform.position, new Vector3(50, 0, 0));
                    break;
                case "NewCorrectionStartsFromPreviousPosition":
                    Assert.That(remainingCorrection, Is.GreaterThan(0.1d));
                    break;
                case "ResetSnapsToCurrentPosition":
                    AssertPosition(ghost.transform.position, new Vector3(20, 0, 0));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
            }
        }
    }
}
