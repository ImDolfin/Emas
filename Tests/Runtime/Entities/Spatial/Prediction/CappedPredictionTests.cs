using System;
using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Tests
{
    /// <summary>Checks that capped prediction preserves estimated motion and independent pose channels.</summary>
    public sealed class CappedPredictionTests : SpatialTestFixture
    {
        /// <summary>
        /// Late coherent observations retain their supplied motion after the extrapolation cap, with immediate and buffered
        /// playback, while a held packet cannot continue advancing the filter.
        /// </summary>
        /// <returns>An iterator that delivers a 560-knot stream at 60 Hz while requesting 90 Hz presentation.</returns>
        [UnityTest]
        public IEnumerator TimestampedExtrapolation_LatePacketsPreserveMotionAfterTheExtrapolationCap()
        {
            // Arrange
            int targetFrameRate = Application.targetFrameRate;
            int verticalSync = QualitySettings.vSyncCount;
            try
            {
                QualitySettings.vSyncCount = 0;
                Application.targetFrameRate = 90;
                _realm.ReferenceFrame = new ReferenceFrame { Position = new Double3(1e9, 0, 0) };
                TestGhost ghost = _source.Publish("late moving entity");
                Spatial spatial = ghost.gameObject.AddComponent<Spatial>();
                Extrapolation extrapolation = ghost.gameObject.AddComponent<Extrapolation>();
                extrapolation.MaximumExtrapolation = 0.05f;
                ghost.gameObject.AddComponent<Smoothing>().PositionHalfLife = 0.3f;
                Spatial clock = _source.Publish("fresh clock witness").gameObject.AddComponent<Spatial>();

                // Act and assert. Run the late-packet stream with and without buffering.
                foreach (float delay in new[] { 0f, 0.1f })
                {
                    yield return AssertLatePacketsPreserveCappedMotion(spatial, extrapolation, clock, delay);
                }
            }
            finally
            {
                Application.targetFrameRate = targetFrameRate;
                QualitySettings.vSyncCount = verticalSync;
            }
        }

        /// <summary>
        /// Coherent SDK maneuvers revise extrapolation lead immediately while position noise stays filtered, with immediate and
        /// buffered playback and a rotating followed reference.
        /// </summary>
        [Test]
        public void TimestampedExtrapolation_ManeuversPreserveMotionWithoutSmoothingTheExtrapolationLead()
        {
            // Arrange
            TestGhost reference = _source.Publish("maneuvering reference");
            Spatial spatial = reference.gameObject.AddComponent<Spatial>();
            Extrapolation extrapolation = reference.gameObject.AddComponent<Extrapolation>();
            extrapolation.MaximumExtrapolation = 0.1f;
            reference.gameObject.AddComponent<Smoothing>().PositionHalfLife = 0.3f;
            ReferenceFrame frame = new ReferenceFrame { Source = SpatialSetup.Source(_realm, reference.Key) };
            _realm.ReferenceFrame = frame;
            Spatial witness = _source.Publish("current clock").gameObject.AddComponent<Spatial>();
            // The witness advances the common clock while the followed frame remains the maneuvering reference.
            SpatialSetup.For(_realm).Timing.ClockReference = SpatialSetup.Source(_realm, witness.GetComponent<Ghost>().Key);
            TestGhost target = _source.PublishPosition("stationary target", new Double3(30, 0, 0));

            // Act. Project the maneuver with immediate and buffered playback.
            foreach (float delay in new[] { 0f, 0.1f })
            {
                SpatialSetup.For(_realm).ResetTime();
                SpatialSetup.For(_realm).Timing.Playback = new SynchronousPlayback(delay);
                spatial.SetCartesianPosition(default(Double3), new Timestamp(0, 0));
                spatial.SetSourceRotation(Quaternion.identity, new Timestamp(0, 0));
                extrapolation.GetComponent<Spatial>().SetCartesianVelocity(new Double3(100, 0, 0), new Timestamp(0, 0));
                extrapolation.GetComponent<Spatial>().ClearAcceleration();
                witness.SetCartesianPosition(default(Double3), new Timestamp(1, 0));
                _realm.Update();

                // Assert. Check the initial followed position.
                Assert.That(ProjectionTestValues.Source(_realm, frame).Position.X, Is.EqualTo(10).Within(0.001));

                // Act. These positions and velocities describe the same period of constant acceleration.
                // The new acceleration changes predicted movement without changing the position measurement error.
                Timestamp turnTime = new Timestamp(0, 20000000);
                Double3 position = new Double3(1.8, 0.2, 0);
                Double3 velocity = new Double3(80, 20, 0);
                Double3 acceleration = new Double3(-1000, 1000, 0);
                spatial.SetCartesianPosition(position, turnTime);
                spatial.SetSourceRotation(Quaternion.Euler(25, 0, 35), turnTime);
                extrapolation.GetComponent<Spatial>().SetCartesianVelocity(velocity, turnTime);
                extrapolation.GetComponent<Spatial>().SetCartesianAcceleration(acceleration, turnTime);
                _realm.Update();

                // Assert
                double horizon = extrapolation.MaximumExtrapolation;
                Double3 expected = position + velocity * horizon + acceleration * (0.5 * horizon * horizon);
                Assert.That(Double3.Distance(ProjectionTestValues.Source(_realm, frame).Position, expected), Is.LessThan(0.001),
                    "A known maneuver must not acquire the position filter's half-life lag.");
                Assert.That(
                    ProjectionTestValues.Local(_realm, frame)
                        .TryToUnityPosition(target.GetComponent<Spatial>().Position, out Vector3 expectedTarget), Is.True);
                AssertPosition(target.transform.position, expectedTarget, 0.001f);
                AssertPosition(reference.transform.position, frame.UnityPosition);
                Assert.That(spatial.Position, Is.EqualTo(position));

                // Act. Send the next maneuver packet with position noise.
                Timestamp nextTime = new Timestamp(0, 40000000);
                Double3 nextVelocity = new Double3(60, 40, 0);
                Double3 cleanPosition = new Double3(3.2, 0.8, 0);
                spatial.SetCartesianPosition(cleanPosition + new Double3(0, 0, 2), nextTime);
                extrapolation.GetComponent<Spatial>().SetCartesianVelocity(nextVelocity, nextTime);
                extrapolation.GetComponent<Spatial>().SetCartesianAcceleration(acceleration, nextTime);
                _realm.Update();

                // Assert
                Assert.That(
                    ProjectionTestValues.Source(_realm, frame).Position.Z,
                    Is.LessThan(1),
                    "Position noise must still be smoothed.");
                expected = cleanPosition + nextVelocity * horizon + acceleration * (0.5 * horizon * horizon);
                Assert.That(ProjectionTestValues.Source(_realm, frame).Position.X, Is.EqualTo(expected.X).Within(0.001));
                Assert.That(ProjectionTestValues.Source(_realm, frame).Position.Y, Is.EqualTo(expected.Y).Within(0.001));
            }
        }

        /// <summary>
        /// Independent timed motion is sampled at the position observation, and orientation gaps share the extrapolation cap
        /// with immediate or buffered playback.
        /// </summary>
        [Test]
        public void TimestampedExtrapolation_IndependentMotionAndOrientationShareThePoseTimeline()
        {
            // Arrange
            // Later velocity can help interpolate earlier motion. Do not use acceleration with no sample at or before the pose.
            TestGhost ghost = _source.Publish("independent channels");
            Spatial spatial = ghost.gameObject.AddComponent<Spatial>();
            Extrapolation extrapolation = ghost.gameObject.AddComponent<Extrapolation>();
            extrapolation.MaximumExtrapolation = 0.05f;
            Spatial witness = _source.Publish("current clock").gameObject.AddComponent<Spatial>();

            // Act. Publish independent pose and motion timestamps.
            foreach (float delay in new[] { 0f, 0.01f })
            {
                SpatialSetup.For(_realm).ResetTime();
                SpatialSetup.For(_realm).Timing.Playback = new SynchronousPlayback(delay);
                spatial.SetCartesianPosition(default(Double3), new Timestamp(2, 0));
                spatial.SetSourceRotation(Quaternion.identity, new Timestamp(1, 0));
                spatial.SetSourceRotation(Quaternion.AngleAxis(40, new Vector3(1, 0, 1).normalized), new Timestamp(2, 0));
                extrapolation.GetComponent<Spatial>().SetCartesianVelocity(default(Double3), new Timestamp(1, 0));
                extrapolation.GetComponent<Spatial>().SetCartesianVelocity(new Double3(200, 0, 0), new Timestamp(3, 0));
                extrapolation.GetComponent<Spatial>()
                    .SetCartesianAcceleration(new Double3(4000, 0, 0), new Timestamp(2, 10000000));
                witness.SetCartesianPosition(default(Double3), new Timestamp(4, 0));
                _realm.Update();

                // Assert
                AssertPosition(ghost.transform.position, new Vector3(5, 0, 0), 0.001f);
                AssertRotation(ghost.transform.rotation, Quaternion.AngleAxis(42, new Vector3(1, 0, 1).normalized));
                Assert.That(
                    extrapolation.GetComponent<Spatial>().Velocity,
                    Is.EqualTo(new Double3(200, 0, 0)),
                    "Later input remains accepted without replacing earlier motion.");
                Assert.That(extrapolation.GetComponent<Spatial>().Acceleration, Is.EqualTo(new Double3(4000, 0, 0)));

                // Act. Disable extrapolation and reset presentation.
                extrapolation.enabled = false;
                spatial.ResetPresentation();
                _realm.Update();

                // Assert
                AssertPosition(ghost.transform.position, Vector3.zero);
                AssertRotation(ghost.transform.rotation, spatial.Rotation);
                extrapolation.enabled = true;
            }
        }

        /// <summary>
        /// Measures filter error against the capped target while coherent packets arrive 300 ms behind another entity's SDK
        /// observations.
        /// </summary>
        /// <param name="spatial">The moving entity observed with a fixed transport delay.</param>
        /// <param name="extrapolation">Its enabled motion provider with a 50 ms extrapolation limit.</param>
        /// <param name="clock">
        /// A stationary entity reporting the same SDK clock without the moving entity's transport delay.
        /// </param>
        /// <param name="interpolationDelay">The realm's immediate or buffered presentation delay.</param>
        /// <returns>
        /// An iterator that advances the source and projection streams, then holds the final capped observation.
        /// </returns>
        private IEnumerator AssertLatePacketsPreserveCappedMotion(Spatial spatial, Extrapolation extrapolation,
            Spatial clock, float interpolationDelay)
        {
            // Arrange
            SpatialSetup.For(_realm).ResetTime();
            SpatialSetup.For(_realm).Timing.Playback = new SynchronousPlayback(interpolationDelay);
            const double speed = 560d * 1852d / 3600d;
            Timestamp latest = new Timestamp(1000, 0);
            void Publish(double observedSeconds)
            {
                latest = Timestamp.FromSeconds(1000 + observedSeconds);
                spatial.SetCartesianPosition(new Double3(1e9 + speed * observedSeconds, 0, 0), latest);
                extrapolation.GetComponent<Spatial>().SetCartesianVelocity(new Double3(speed, 0, 0), latest);
                // Both channels use the same SDK clock: the moving entity's packet was observed 300 ms earlier.
                clock.SetCartesianPosition(new Double3(1e9, 0, 0), Timestamp.FromSeconds(1000.3 + observedSeconds));
            }

            // Act. Process the first late packet.
            Publish(0);
            _realm.Update();

            // Assert
            AssertPosition(
                spatial.transform.position, new Vector3((float)(speed * extrapolation.MaximumExtrapolation), 0, 0), 0.001f);
            double started = Time.realtimeSinceStartupAsDouble;
            double elapsed;
            double maximumError = 0;
            int nextPacket = 1;
            int updates = 0;

            // Act. Continue delivering late packets at 60 Hz.
            do
            {
                yield return null;
                elapsed = Time.realtimeSinceStartupAsDouble - started;
                while (nextPacket / 60d <= elapsed)
                {
                    Publish(nextPacket / 60d);
                    nextPacket++;
                }

                _realm.Update();
                Double3 expected = spatial.Position
                    + extrapolation.GetComponent<Spatial>().Velocity * extrapolation.MaximumExtrapolation;
                Double3 presented = ProjectionTestValues.Local(_realm).ToSimulationPosition(spatial.transform.position);
                maximumError = Math.Max(maximumError, Double3.Distance(presented, expected));
                updates++;
            }
            while (elapsed < 1);

            // Assert
            TestContext.WriteLine("Late capped packets: delay=" + interpolationDelay + " s; maximum filter error="
                + maximumError + " m; observed updates=" + updates / elapsed + " Hz");
            Assert.That(spatial.PositionTime, Is.EqualTo(latest));
            Assert.That(spatial.IsInRange, Is.True);
            Assert.That(maximumError, Is.LessThan(1),
                "Fresh late packets must advance motion assistance even when the previous observation already reached its "
                + "extrapolation cap.");

            // Act. Hold the last packet through additional projections.
            Double3 heldPosition = spatial.Position;
            Double3 heldTarget = heldPosition
                + extrapolation.GetComponent<Spatial>().Velocity * extrapolation.MaximumExtrapolation;
            Double3 heldPresentation = ProjectionTestValues.Local(_realm).ToSimulationPosition(spatial.transform.position);
            double initialError = Double3.Distance(heldPresentation, heldTarget);
            double holdDeadline = Time.realtimeSinceStartupAsDouble + 0.12;
            do
            {
                yield return null;
                _realm.Update();

                // Assert
                Assert.That(extrapolation.enabled, Is.True);
                Assert.That(spatial.PositionTime, Is.EqualTo(latest));
                Assert.That(spatial.Position, Is.EqualTo(heldPosition));
                Assert.That(spatial.IsInRange, Is.True);
                Double3 presented = ProjectionTestValues.Local(_realm).ToSimulationPosition(spatial.transform.position);
                Assert.That(Double3.Distance(presented, heldTarget), Is.LessThanOrEqualTo(initialError + 0.001),
                    "Holding an already capped packet may settle the remaining correction but must not keep integrating "
                    + "velocity.");
            }
            while (Time.realtimeSinceStartupAsDouble < holdDeadline);
        }
    }
}
