using System;
using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Tests
{
    /// <summary>Checks pose smoothing, motion assistance and history recovery.</summary>
    public sealed class SmoothingPresentationTests : SpatialTestFixture
    {
        /// <summary>
        /// Position and rotation smooth at independent rates without velocity or game time, and changing either control
        /// preserves the other channel's history.
        /// </summary>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator Smoothing_WithoutVelocityFiltersIndependentChannelsAndCanBeResetOrDisabled()
        {
            // Arrange
            SimulatedTimeSource clock = ReplaceRealmWithSimulatedClock();
            // Start both filters at the first sample.
            TestGhost ghost = _source.PublishPosition("smooth", new Double3(1e9, 0, 0));
            Spatial spatial = ghost.GetComponent<Spatial>();
            Smoothing smoothing = ghost.gameObject.AddComponent<Smoothing>();
            smoothing.PositionHalfLife = 2;
            smoothing.RotationHalfLife = 0.5f;
            Quaternion initialRotation = Quaternion.Euler(0, 350, 0);
            spatial.SetSourceRotation(initialRotation);
            _realm.ReferenceFrame = new ReferenceFrame { Position = new Double3(1e9, 0, 0) };

            // Act
            _realm.Update();

            // Assert
            AssertPosition(ghost.transform.position, Vector3.zero);
            AssertRotation(ghost.transform.rotation, initialRotation);
            Assert.That(ghost.GetComponent<Extrapolation>(), Is.Null);

            // Act and assert. Reject invalid half-lives and preserve both settings.
            Assert.Throws<ArgumentOutOfRangeException>(() => smoothing.PositionHalfLife = float.NaN);
            Assert.Throws<ArgumentOutOfRangeException>(() => smoothing.PositionHalfLife = -1);
            Assert.Throws<ArgumentOutOfRangeException>(() => smoothing.RotationHalfLife = float.PositiveInfinity);
            Assert.Throws<ArgumentOutOfRangeException>(() => smoothing.RotationHalfLife = float.NaN);
            Assert.Throws<ArgumentOutOfRangeException>(() => smoothing.RotationHalfLife = -1);
            Assert.That(smoothing.PositionHalfLife, Is.EqualTo(2));
            Assert.That(smoothing.RotationHalfLife, Is.EqualTo(0.5f));

            float timeScale = Time.timeScale;
            try
            {
                // Act. Smoothing must keep using real time when game time is paused. Rotation must take the shortest path.
                Time.timeScale = 0;
                double positionStarted = clock.ElapsedTime;
                Double3 input = new Double3(1e9 + 10, 2, 0);
                Quaternion targetRotation = Quaternion.Euler(0, 10, 0);
                spatial.SetCartesianPosition(input);
                spatial.SetSourceRotation(targetRotation);
                spatial.Detach(); // A detached attachment reader can publish this state on every update.
                yield return AdvanceSmoothing(0.08, clock);

                // Assert
                Assert.That(ghost.transform.position.x, Is.GreaterThan(0).And.LessThan(10));
                Assert.That(ghost.transform.position.y, Is.GreaterThan(0).And.LessThan(2));
                Assert.That(Quaternion.Angle(initialRotation, ghost.transform.rotation), Is.GreaterThan(0).And.LessThan(20));
                Assert.That(
                    ghost.transform.eulerAngles.y,
                    Is.GreaterThan(350).Or.LessThan(10),
                    "Rotation crosses zero along the shortest arc.");
                double positionProgress = ghost.transform.position.x / 10d;
                double expectedPositionProgress = 1d - Math.Pow(0.5d,
                    (clock.ElapsedTime - positionStarted) / smoothing.PositionHalfLife);
                Assert.That(positionProgress, Is.EqualTo(expectedPositionProgress).Within(0.002),
                    "Half-life halves the remaining correction error independently of game time.");
                double expectedRotationProgress = 1d - Math.Pow(1d - positionProgress,
                    smoothing.PositionHalfLife / smoothing.RotationHalfLife);
                Assert.That(Quaternion.Angle(initialRotation, ghost.transform.rotation),
                    Is.EqualTo(20d * expectedRotationProgress).Within(0.05), "Each channel uses its own time constant.");
                Assert.That(spatial.Position, Is.EqualTo(input));
                AssertRotation(spatial.Rotation, targetRotation);

                // Act. Changing position or rotation smoothing must keep the other filter's state.
                smoothing.RotationHalfLife = 0;
                _realm.Update();
                yield return AdvanceSmoothing(0.3, clock);

                // Assert
                AssertRotation(ghost.transform.rotation, targetRotation);
                Assert.That(ghost.transform.position.x, Is.LessThan(10), "Changing rotation smoothing keeps position history.");

                // Act. Change position smoothing while a rotation correction is active.
                smoothing.RotationHalfLife = 2;
                _realm.Update();
                Quaternion nextRotation = Quaternion.Euler(0, 90, 0);
                spatial.SetSourceRotation(nextRotation);
                smoothing.PositionHalfLife = 0;
                _realm.Update();
                yield return AdvanceSmoothing(0.3, clock);

                // Assert
                AssertPosition(ghost.transform.position, new Vector3(10, 2, 0));
                Assert.That(Quaternion.Angle(targetRotation, ghost.transform.rotation), Is.GreaterThan(0).And.LessThan(80),
                    "Disabling position smoothing keeps rotation smoothing active.");

                // Act. Resetting must clear the remaining smoothing offset and show the current input immediately.
                spatial.ResetPresentation();
                _realm.Update();

                // Assert
                AssertPosition(ghost.transform.position, new Vector3(10, 2, 0));
                AssertRotation(ghost.transform.rotation, nextRotation);

                // Act. Publish a fresh sample with position smoothing disabled.
                spatial.SetCartesianPosition(new Double3(1e9 + 20, 2, 0));
                smoothing.PositionHalfLife = 0;
                _realm.Update();

                // Assert
                AssertPosition(ghost.transform.position, new Vector3(20, 2, 0));
            }
            finally
            {
                Time.timeScale = timeScale;
            }
        }

        /// <summary>
        /// SDK motion avoids smoothing lag on new observations even with extrapolation disabled; held samples never extrapolate
        /// and opposite corrections remain filtered.
        /// </summary>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator Smoothing_VelocityPredictsMotionWithoutRejectingCorrections()
        {
            // Arrange
            SimulatedTimeSource clock = ReplaceRealmWithSimulatedClock();
            // Accept a new position behind the current one, even with a strong forward velocity.
            _realm.ReferenceFrame = new ReferenceFrame
            {
                Coordinates = CoordinateSystem.NorthEastDown,
                Position = default(Double3)
            };
            TestGhost ghost = _source.PublishPosition("smooth", new Double3(10, 0, 0));
            Spatial spatial = ghost.GetComponent<Spatial>();
            Smoothing smoothing = ghost.gameObject.AddComponent<Smoothing>();
            smoothing.PositionHalfLife = 0.2f;
            Extrapolation extrapolation = ghost.gameObject.AddComponent<Extrapolation>();
            extrapolation.MaximumExtrapolation = 0.1f;
            spatial.SetCartesianVelocity(new Double3(8, 0, 0));
            _realm.Update();

            // Assert. Check the initial displayed position.
            AssertPosition(ghost.transform.position, new Vector3(0, 0, 10), 0.02f);

            // Act. Send a correction against the supplied velocity.
            spatial.SetCartesianPosition(new Double3(-10, 2, 0));
            yield return AdvanceSmoothing(0.04, clock);

            // Assert
            Assert.That(ghost.transform.position.z, Is.LessThan(10), "A correction opposite strong velocity is accepted.");
            Assert.That(ghost.transform.position.x, Is.GreaterThan(0));
            Assert.That(spatial.Position, Is.EqualTo(new Double3(-10, 2, 0)));
            Assert.That(spatial.HasVelocity, Is.True);
            Assert.That(spatial.Velocity, Is.EqualTo(new Double3(8, 0, 0)));

            // Act. Stop predicting acceleration at the time limit, even if the same position is sent repeatedly.
            spatial.ResetPresentation();
            spatial.SetCartesianPosition(default(Double3));
            spatial.SetCartesianVelocity(new Double3(8, 0, 0));
            spatial.SetCartesianAcceleration(new Double3(4, 0, 0));
            _realm.Update();
            yield return AdvanceSmoothing(0.3, clock);

            // Assert
            Assert.That(
                ghost.transform.position.z,
                Is.EqualTo(0.82f).Within(0.02f),
                "Extrapolation is capped independently of smoothing, including acceleration.");

            // Act. Keep publishing the same observation past the prediction cap.
            float stoppedExtrapolation = ghost.transform.position.z;
            double cachedUntil = clock.ElapsedTime + 0.08;
            do
            {
                yield return null;
                clock.ElapsedTime += SimulationFrameSeconds;
                spatial.SetCartesianPosition(default(Double3));
                _realm.Update();
            }
            while (clock.ElapsedTime < cachedUntil);

            // Assert
            Assert.That(ghost.transform.position.z, Is.EqualTo(stoppedExtrapolation).Within(0.01f));
            Assert.That(spatial.Position, Is.EqualTo(default(Double3)), "Extrapolation never changes the SDK input.");
            Assert.That(spatial.HasAcceleration, Is.True);
            Assert.That(spatial.Acceleration, Is.EqualTo(new Double3(4, 0, 0)));

            // Act and assert. Clear motion channels independently.
            spatial.ClearVelocity();
            yield return AdvanceSmoothing(0.04, clock);
            Assert.That(
                ghost.transform.position.z, Is.LessThan(stoppedExtrapolation), "Acceleration alone does not predict travel.");
            spatial.ClearAcceleration();
            _realm.Update();
            Assert.That(spatial.HasAcceleration, Is.False);

            // Act. Remove prediction while retaining the supplied motion.
            spatial.SetCartesianVelocity(new Double3(8, 0, 0));
            UnityEngine.Object.DestroyImmediate(extrapolation);
            _realm.Update();

            // Assert
            Assert.That(ghost.GetComponent<Extrapolation>(), Is.Null);
            Assert.That(
                spatial.Velocity,
                Is.EqualTo(new Double3(8, 0, 0)),
                "Removing a processing component must retain Spatial inputs.");

            // Act and assert. Check motion assistance without extrapolation.
            yield return AssertMotionWithoutExtrapolation(ghost, spatial, smoothing, clock);

            // Act. Check pose corrections after clearing velocity.
            spatial.ClearVelocity();
            float before = ghost.transform.position.z;
            spatial.SetCartesianPosition(new Double3(-8, 0, 0));
            yield return AdvanceSmoothing(0.04, clock);

            // Assert
            Assert.That(spatial.HasVelocity, Is.False);
            Assert.That(ghost.transform.position.z, Is.LessThan(before));

            // Act. Supply motion again and disable smoothing.
            spatial.SetCartesianVelocity(new Double3(8, 0, 0));
            smoothing.enabled = false;
            _realm.Update();
            yield return AdvanceSmoothing(0.3, clock);

            // Assert
            AssertPosition(ghost.transform.position, new Vector3(0, 0, -8));
        }

        /// <summary>
        /// Presentation-only range culling retains filter history; out-of-range source observations and re-enabled roots recover
        /// from fresh inputs.
        /// </summary>
        [Test]
        public void Smoothing_RangeRecoveryAndReenableDiscardOldHistory()
        {
            // Arrange. Moving the reference can put the smoothed pose outside range while the raw position stays inside.
            ReferenceFrame frame = new ReferenceFrame { Position = default(Double3), MaxDistance = 10 };
            _realm.ReferenceFrame = frame;
            TestGhost ghost = _source.PublishPosition("smooth", new Double3(5, 0, 0));
            Spatial spatial = ghost.GetComponent<Spatial>();
            Smoothing smoothing = ghost.gameObject.AddComponent<Smoothing>();
            smoothing.PositionHalfLife = 10;
            _realm.Update();

            // Act. Place the raw pose inside range while the smoothed pose stays outside.
            frame.Position = new Double3(20, 0, 0);
            spatial.SetCartesianPosition(new Double3(20, 0, 0));
            _realm.Update();

            // Assert
            Assert.That(spatial.IsInRange, Is.False,
                "The raw observation is eligible while the slower presentation remains outside the new frame's range.");

            // Act and assert. Check that a second projection still culls the same pose.
            _realm.Update();
            Assert.That(spatial.IsInRange, Is.False,
                "Culling only the filtered pose must not reset history and snap it into range on the next update.");

            // Act and assert. Reveal the retained smoothed pose by widening the range.
            frame.MaxDistance = 100;
            _realm.Update();
            Assert.That(spatial.IsInRange, Is.True);
            Assert.That(ghost.transform.position.x, Is.LessThan(-10),
                "Widening the range must reveal the retained filtered pose, not a reset at the latest raw position.");
            Assert.That(spatial.Position, Is.EqualTo(new Double3(20, 0, 0)));

            // Act. When raw input moves outside range, clear the filter. Returning to range must show the new input immediately.
            frame.Position = default(Double3);
            frame.MaxDistance = 10;
            spatial.SetCartesianPosition(new Double3(100, 0, 0));
            _realm.Update();

            // Assert
            Assert.That(spatial.IsInRange, Is.False);

            // Act. Return to range after an out-of-range observation.
            spatial.SetCartesianPosition(new Double3(7, 0, 0));
            _realm.Update();

            // Assert
            Assert.That(spatial.IsInRange, Is.True);
            AssertPosition(ghost.transform.position, new Vector3(7, 0, 0));

            // Act. Re-enabling must start from current source input, not the old displayed pose.
            spatial.enabled = false;
            ghost.transform.position = Vector3.zero;
            spatial.SetCartesianPosition(new Double3(8, 0, 0));
            _realm.Update();
            AssertPosition(ghost.transform.position, Vector3.zero);

            // Act. Re-enable the root.
            spatial.enabled = true;
            _realm.Update();

            // Assert
            AssertPosition(ghost.transform.position, new Vector3(8, 0, 0));
        }

        /// <summary>
        /// Compares timestamped motion support with ordinary smoothing, then holds and corrects the supplied observation.
        /// </summary>
        /// <param name="ghost">The moving root with supplied SDK velocity.</param>
        /// <param name="spatial">The root's raw observation and presentation contract.</param>
        /// <param name="smoothing">The filter configured identically to the unassisted comparison root.</param>
        /// <param name="clock">The simulated delivery clock.</param>
        /// <returns>An iterator that advances the moving stream, held sample and opposite correction.</returns>
        private IEnumerator AssertMotionWithoutExtrapolation(
            TestGhost ghost,
            Spatial spatial,
            Smoothing smoothing,
            SimulatedTimeSource clock)
        {
            // Compare the same smoothing settings with and without SDK velocity while prediction is disabled.
            TestGhost unassisted = _source.PublishPosition("unassisted", default(Double3));
            Spatial other = unassisted.GetComponent<Spatial>();
            Smoothing otherSmoothing = unassisted.gameObject.AddComponent<Smoothing>();
            smoothing.PositionHalfLife = 0.5f;
            otherSmoothing.PositionHalfLife = 0.5f;
            double started = clock.ElapsedTime;
            Timestamp sampleTime = Timestamp.FromSeconds(started);
            spatial.SetCartesianPosition(default(Double3), sampleTime);
            other.SetCartesianPosition(default(Double3), sampleTime);
            spatial.SetCartesianVelocity(new Double3(100, 0, 0), sampleTime);
            spatial.ResetPresentation();
            other.ResetPresentation();
            _realm.Update();
            double deadline = started + 0.8;
            do
            {
                yield return null;
                clock.ElapsedTime += SimulationFrameSeconds;
                double elapsed = clock.ElapsedTime - started;
                sampleTime = Timestamp.FromSeconds(clock.ElapsedTime);
                Double3 position = new Double3(100 * elapsed, 0, 0);
                spatial.SetCartesianPosition(position, sampleTime);
                other.SetCartesianPosition(position, sampleTime);
                spatial.SetCartesianVelocity(new Double3(100, 0, 0), sampleTime);
                _realm.Update();
                Assert.That(ghost.transform.position.z, Is.EqualTo(position.X).Within(0.05),
                    "Spatial motion must support smoothing without a prediction component between new timestamped "
                    + "observations.");
            }
            while (clock.ElapsedTime < deadline);
            Assert.That(Math.Abs(unassisted.transform.position.z - other.Position.X), Is.GreaterThan(20),
                "A Ghost without supplied motion must retain ordinary low-pass smoothing.");
            Assert.That(unassisted.GetComponent<Extrapolation>(), Is.Null);
            Assert.That(ghost.GetComponent<Extrapolation>(), Is.Null);

            // Once the source stops sending positions, supplied velocity must not keep moving the displayed pose.
            Double3 heldPosition = spatial.Position;
            double lastSampleSeconds = clock.ElapsedTime;
            yield return AdvanceSmoothing(0.12, clock);
            Assert.That(ghost.transform.position.z, Is.EqualTo(heldPosition.X).Within(0.05),
                "Supplied velocity must not advance a held observation while extrapolation is disabled.");
            Assert.That(spatial.Position, Is.EqualTo(heldPosition));
            Assert.That(spatial.PositionTime, Is.EqualTo(sampleTime));
            Assert.That(spatial.Velocity, Is.EqualTo(new Double3(100, 0, 0)));

            // Deliver a delayed correction of the last observation without adding travel over the delivery gap.
            Double3 corrected = heldPosition - new Double3(10, 0, 0);
            Timestamp correctionTime = Timestamp.FromSeconds(lastSampleSeconds + 0.001);
            spatial.SetCartesianPosition(corrected, correctionTime);
            spatial.SetCartesianVelocity(new Double3(100, 0, 0), correctionTime);
            yield return AdvanceSmoothing(0.08, clock);
            Assert.That(ghost.transform.position.z, Is.LessThan(heldPosition.X).And.GreaterThan(corrected.X + 1),
                "Motion support must filter a correction against travel instead of rejecting it or snapping to it.");
            Assert.That(spatial.Position, Is.EqualTo(corrected));
            Assert.That(spatial.PositionTime, Is.EqualTo(correctionTime));
        }
    }
}
