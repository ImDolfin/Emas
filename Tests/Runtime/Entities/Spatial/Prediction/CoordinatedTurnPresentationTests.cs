using System;
using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Tests
{
    /// <summary>Checks coordinated-turn presentation and correction across updated pose packets.</summary>
    public sealed class CoordinatedTurnPresentationTests : SpatialTestFixture
    {
        /// <summary>
        /// Rotating-body second-order motion agrees with an independent trajectory integral across Cartesian handedness,
        /// geographic attitude and ECEF body/world rates.
        /// </summary>
        /// <param name="representation">
        /// Zero for Cartesian NED, one for local geographic attitude, two for body-to-ECEF with world rates.
        /// </param>
        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        public void CoordinatedTurn_IntegratesBodyAccelerationAcrossCoordinateRepresentations(int representation)
        {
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
            AssertPosition(
                ghost.transform.position, new Vector3((float)expected.X, (float)expected.Y, (float)expected.Z), 0.004f);
            Quaternion expectedRotation = attitude * Quaternion.AngleAxis(
                rate.magnitude * extrapolation.MaximumExtrapolation * Mathf.Rad2Deg, rate.normalized);
            Assert.That(Quaternion.Angle(ghost.transform.rotation, expectedRotation), Is.LessThan(0.08f));
            Assert.That(spatial.Position, Is.EqualTo(ProjectionTestValues.Source(_realm, frame).Position));
            Assert.That(extrapolation.GetComponent<Spatial>().Acceleration, Is.EqualTo(sourceAcceleration));
        }

        /// <summary>
        /// Missing rates use a coordinated bank turn; supplied zero overrides bank, straight second-order motion has a stable
        /// zero-rate limit, and extreme motion recovers without corrupting raw input.
        /// </summary>
        [Test]
        public void CoordinatedTurn_BankFallbackRespectsZeroOverridesAndRecovery()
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

            // Act
            _realm.Update();

            // Assert
            double horizon = extrapolation.MaximumExtrapolation;
            double rate = strategy.Gravity / 100d;
            AssertPosition(ghost.transform.position, new Vector3((float)(100d * (1d - Math.Cos(rate * horizon)) / rate), 0,
                (float)(100d * Math.Sin(rate * horizon) / rate)), 0.001f);
            AssertRotation(ghost.transform.rotation, Quaternion.Euler(0, (float)(rate * horizon * 180d / Math.PI), 0) * bank);

            // Act. A supplied zero turn rate overrides the bank estimate and gives straight motion with acceleration.
            extrapolation.GetComponent<Spatial>().SetBodyAngularVelocity(default(Double3), CoordinateSystem.Unity, time);
            extrapolation.GetComponent<Spatial>().SetCartesianAcceleration(new Double3(2, 3, 4), time);
            spatial.ResetPresentation();
            _realm.Update();
            Vector3 straight = new Vector3(
                (float)(horizon * horizon), (float)(1.5d * horizon * horizon), (float)(100d * horizon + 2d * horizon * horizon));

            // Assert
            AssertPosition(ghost.transform.position, straight, 0.001f);
            AssertRotation(ghost.transform.rotation, bank);

            extrapolation.GetComponent<Spatial>().SetBodyAngularVelocity(new Double3(0, 1e-8, 0), CoordinateSystem.Unity);
            _realm.Update();
            AssertPosition(ghost.transform.position, straight, 0.001f);

            // Act. Very large motion must fall back safely, then recover using the valid source pose.
            extrapolation.GetComponent<Spatial>()
                .SetBodyAngularVelocity(new Double3(double.MaxValue, double.MaxValue, 0), CoordinateSystem.Unity);
            extrapolation.MaximumExtrapolation = 1;
            spatial.ResetPresentation();
            _realm.Update();

            // Assert
            AssertPosition(ghost.transform.position, Vector3.zero);
            AssertRotation(ghost.transform.rotation, bank);

            // Act. Use valid linear motion without relying on the bank fallback.
            extrapolation.GetComponent<Spatial>().ClearAngularVelocity();
            strategy.UseBankAngleWhenRatesUnavailable = false;
            extrapolation.MaximumExtrapolation = 0.4f;
            spatial.ResetPresentation();
            _realm.Update();

            // Assert
            AssertPosition(ghost.transform.position, straight, 0.001f);

            // Act and assert. Reject invalid gravity.
            Assert.Throws<ArgumentOutOfRangeException>(() => strategy.Gravity = 0);
            Assert.That(strategy.Gravity, Is.EqualTo(19.6133f));
        }

        /// <summary>
        /// Future-only attitude cannot bend an older position, while a new matching position enables body-frame coordinated
        /// turns.
        /// </summary>
        [Test]
        public void CoordinatedTurn_UsesOnlyAttitudeAvailableAtThePositionTime()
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

            // Act
            _realm.Update();

            // Assert
            Assert.That(ghost.transform.position.x, Is.EqualTo(0).Within(0.001f));
            Assert.That(ghost.transform.position.z, Is.EqualTo(10).Within(0.001f));

            // Act. Advance position to the attitude timestamp.
            spatial.SetGeographicPosition(origin, new Timestamp(1001, 0));
            _realm.Update();

            // Assert
            Assert.That(ghost.transform.position.x, Is.GreaterThan(0.04f));
            Assert.That(ghost.transform.position.z, Is.EqualTo(10).Within(0.001f));
        }

        /// <summary>
        /// Cubic packet correction retains presentation at arrival, follows a cubic curve, rebases interrupted
        /// position/quaternion corrections, ignores stale packets and resets per root with immediate, buffered or untimed input.
        /// </summary>
        /// <returns>An iterator that observes packet correction and exact convergence on unscaled time.</returns>
        [UnityTest]
        public IEnumerator CoordinatedTurn_CubicPacketCorrectionRebasesAndRemainsPerRoot()
        {
            // Arrange
            float previousScale = Time.timeScale;
            try
            {
                // Act and assert. Pause game time and run the scenario for each playback mode.
                Time.timeScale = 0;
                for (int mode = 0; mode < 3; mode++)
                {
                    yield return AssertCubicPackets(mode);
                }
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
        /// <returns>An iterator that continuously publishes the stopped pose while packet correction converges.</returns>
        [UnityTest]
        public IEnumerator CoordinatedTurn_ContinuousPacketsConvergeAfterMotionStops()
        {
            // Arrange. Compare roots with and without Smoothing, using timestamps, delayed playback and arrival times.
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

                // Assert
                foreach (TestGhost ghost in ghosts)
                {
                    AssertPosition(ghost.transform.position, new Vector3(10, 0, 0), 0.15f);
                    Assert.That(Quaternion.Angle(ghost.transform.rotation, stoppedRotation), Is.LessThan(1f));
                    Assert.That(ghost.GetComponent<Spatial>().Position, Is.EqualTo(new Double3(10, 0, 0)));
                }
            }
        }

        /// <summary>
        /// Exercises cubic arrival correction, interruption and per-root state with timed, buffered or untimed input.
        /// </summary>
        /// <param name="mode">Zero for timed input, one for buffered input, or two for untimed input.</param>
        private IEnumerator AssertCubicPackets(int mode)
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

            // Act. Publish a sudden position and attitude change.
            spatial.SetCartesianPosition(new Double3(10, 0, 0), mode == 2 ? (Timestamp?)null : new Timestamp(1001, 0));
            spatial.SetSourceRotation(Quaternion.Euler(0, 60, 0), mode == 2 ? (Timestamp?)null : new Timestamp(1001, 0));
            // A sudden packet change must start at the visible pose and follow the expected cubic correction curve.
            double started = Time.realtimeSinceStartupAsDouble;
            _realm.Update();

            // Assert
            AssertPosition(ghost.transform.position, Vector3.zero, 0.01f);
            AssertRotation(ghost.transform.rotation, Quaternion.identity);

            // Act. Let the first correction advance.
            yield return AdvanceSmoothing(0.07d);

            // Assert
            double u = Math.Min(
                1d, (Time.realtimeSinceStartupAsDouble - started) / ghost.GetComponent<PacketCorrection>().Duration);
            double weight = u * u * (3d - 2d * u);
            Assert.That(ghost.transform.position.x, Is.EqualTo(10d * weight).Within(0.15d));
            Assert.That(
                Quaternion.Angle(ghost.transform.rotation, Quaternion.Euler(0, (float)(60d * weight), 0)), Is.LessThan(1f));
            double beforeArrival = Time.realtimeSinceStartupAsDouble;

            // Act. Measure the starting pose inside this time interval. The previous frame may be older.
            _realm.Update();
            Vector3 before = ghost.transform.position;
            Quaternion beforeRotation = ghost.transform.rotation;
            spatial.SetCartesianPosition(new Double3(-5, 0, 0), mode == 2 ? (Timestamp?)null : new Timestamp(1002, 0));
            spatial.SetSourceRotation(Quaternion.Euler(0, -30, 0), mode == 2 ? (Timestamp?)null : new Timestamp(1002, 0));
            _realm.Update();

            // Assert
            double elapsed = Time.realtimeSinceStartupAsDouble - beforeArrival;
            AssertPosition(ghost.transform.position, before, (float)(0.02d + 75d * elapsed));
            Assert.That(Quaternion.Angle(ghost.transform.rotation, beforeRotation), Is.LessThan(0.1d + 450d * elapsed));

            // Act. Rejected old packets must not restart the correction or change the other root.
            if (time.HasValue)
            {
                spatial.SetCartesianPosition(new Double3(1000, 0, 0), time);
                spatial.SetSourceRotation(Quaternion.Euler(0, 150, 0), time);
            }
            yield return AdvanceSmoothing(0.3d);

            // Assert
            AssertPosition(ghost.transform.position, new Vector3(-5, 0, 0), 0.001f);
            AssertRotation(ghost.transform.rotation, Quaternion.Euler(0, -30, 0));
            AssertPosition(peer.transform.position, new Vector3(50, 0, 0));
            Assert.That(spatial.Position, Is.EqualTo(new Double3(-5, 0, 0)));
            Assert.That(ghost.GetComponent<Smoothing>(), Is.Null, "Packet correction is a separate pre-prediction filter.");

            // Act
            // New measured velocity changes the future lead immediately; observation filters do not smooth predicted motion.
            ghost.gameObject.AddComponent<Smoothing>();
            _realm.Update();
            ghost.GetComponent<Spatial>().SetCartesianVelocity(new Double3(70, 0, 0), new Timestamp(1002, 0));
            _realm.Update();

            // Assert
            AssertPosition(ghost.transform.position, new Vector3(-1.5f, 0, 0), 0.02f);
            yield return AdvanceSmoothing(0.35d);
            AssertPosition(ghost.transform.position, new Vector3(-1.5f, 0, 0), 0.02f);
            yield return AdvanceSmoothing(0.6d);
            AssertPosition(ghost.transform.position, new Vector3(-1.5f, 0, 0), 0.02f);
            ghost.GetComponent<Spatial>().SetCartesianVelocity(default(Double3));

            // Act. Check that filter reset and SDK clock reset each clear the corrections they own.
            spatial.SetCartesianPosition(new Double3(20, 0, 0), mode == 2 ? (Timestamp?)null : new Timestamp(1003, 0));
            _realm.Update();

            // Assert
            Assert.That(
                Math.Abs(ghost.transform.position.x - 20),
                Is.GreaterThan(0.1d),
                "A new packet retains correction error until reset.");

            // Act and assert. Reset presentation and check the current raw pose.
            spatial.ResetPresentation();
            _realm.Update();
            AssertPosition(ghost.transform.position, new Vector3(20, 0, 0));

            // Act and assert. Restart the clock and check the new raw pose.
            SpatialSetup.For(_realm).ResetTime();
            spatial.SetCartesianPosition(new Double3(5, 0, 0), new Timestamp(0, 0));
            _realm.Update();
            AssertPosition(ghost.transform.position, new Vector3(5, 0, 0));
        }
    }
}
