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
        private static readonly string[] UsesIndependentHalfLivesWhileGameTimeIsPausedObservations =
        {
            "PositionsUseTheirHalfLife",
            "VerticalPositionUsesItsHalfLife",
            "RotationUsesShortestArcAndOwnHalfLife",
        };

        private static readonly string[] DisablingOneChannelPreservesTheOtherObservations =
        {
            "DisabledRotationSnaps",
            "PositionKeepsSmoothing",
            "DisabledPositionSnaps",
            "RotationKeepsSmoothing",
        };

        private static readonly string[] UsesVelocityOnlyWhenNewObservationsArriveObservations =
        {
            "TracksSuppliedVelocity",
            "UnsuppliedVelocityLags",
            "HeldObservationStaysStill",
            "CorrectionBlends",
        };

        /// <summary>
        /// Position and rotation use their own half-lives while game time is paused.
        /// </summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator Smoothing_UsesIndependentHalfLivesWhileGameTimeIsPaused(
            [ValueSource(nameof(UsesIndependentHalfLivesWhileGameTimeIsPausedObservations))] string observation)
        {
            bool checkedObservation = false;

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

            _realm.Update();

            float timeScale = Time.timeScale;
            try
            {
                // Act. Smooth a correction while game time is paused.
                Time.timeScale = 0;
                double positionStarted = clock.ElapsedTime;
                Double3 input = new Double3(1e9 + 10, 2, 0);
                Quaternion targetRotation = Quaternion.Euler(0, 10, 0);
                spatial.SetCartesianPosition(input);
                spatial.SetSourceRotation(targetRotation);
                spatial.Detach(); // A detached attachment reader can publish this state on every update.
                yield return AdvanceSmoothing(0.08, clock);

                // Assert. Each channel uses its own half-life and rotation crosses zero along the shortest arc.
                double expectedPositionProgress = 1d - Math.Pow(0.5d,
                    (clock.ElapsedTime - positionStarted) / smoothing.PositionHalfLife);
                switch (observation)
                {
                    case "PositionsUseTheirHalfLife":
                        checkedObservation = true;
                        Assert.That(ghost.transform.position.x / 10d, Is.EqualTo(expectedPositionProgress).Within(0.002));
                        break;
                    case "VerticalPositionUsesItsHalfLife":
                        checkedObservation = true;
                        Assert.That(ghost.transform.position.y / 2d, Is.EqualTo(expectedPositionProgress).Within(0.002));
                        break;
                }
                double expectedRotationProgress = 1d - Math.Pow(1d - expectedPositionProgress,
                    smoothing.PositionHalfLife / smoothing.RotationHalfLife);
                Quaternion expectedRotation = Quaternion.Slerp(initialRotation, targetRotation, (float)expectedRotationProgress);
                if (observation == "RotationUsesShortestArcAndOwnHalfLife")
                {
                    checkedObservation = true;
                    Assert.That(Quaternion.Angle(ghost.transform.rotation, expectedRotation), Is.LessThan(0.05f));
                }
            }
            finally
            {
                Time.timeScale = timeScale;
            }

            if (!checkedObservation)
            {
                throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>Invalid half-lives leave the configured duration intact.</summary>
        /// <param name="rotation">Whether to test the rotation half-life.</param>
        /// <param name="invalid">The invalid duration in seconds.</param>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase(false, -1f, "RejectsInvalidHalfLife")]
        [TestCase(false, float.NaN, "RejectsInvalidHalfLife")]
        [TestCase(true, -1f, "RejectsInvalidHalfLife")]
        [TestCase(true, float.NaN, "RejectsInvalidHalfLife")]
        [TestCase(true, float.PositiveInfinity, "RejectsInvalidHalfLife")]
        [TestCase(false, -1f, "RetainsPositionHalfLife")]
        [TestCase(false, float.NaN, "RetainsPositionHalfLife")]
        [TestCase(true, -1f, "RetainsPositionHalfLife")]
        [TestCase(true, float.NaN, "RetainsPositionHalfLife")]
        [TestCase(true, float.PositiveInfinity, "RetainsPositionHalfLife")]
        [TestCase(false, -1f, "RetainsRotationHalfLife")]
        [TestCase(false, float.NaN, "RetainsRotationHalfLife")]
        [TestCase(true, -1f, "RetainsRotationHalfLife")]
        [TestCase(true, float.NaN, "RetainsRotationHalfLife")]
        [TestCase(true, float.PositiveInfinity, "RetainsRotationHalfLife")]
        public void Smoothing_InvalidHalfLifePreservesTheCurrentSetting(bool rotation, float invalid, string observation)
        {
            // Arrange
            Smoothing smoothing = _source.Publish("settings").gameObject.AddComponent<Smoothing>();
            smoothing.PositionHalfLife = 2;
            smoothing.RotationHalfLife = 0.5f;

            // Act
            TestDelegate change = () =>
            {
                if (rotation)
                {
                    smoothing.RotationHalfLife = invalid;
                    return;
                }

                smoothing.PositionHalfLife = invalid;
            };

            // Assert
            Exception rejectedInput = CaptureException(change);
            switch (observation)
            {
                case "RejectsInvalidHalfLife":
                    Assert.That(rejectedInput, Is.TypeOf<ArgumentOutOfRangeException>());
                    break;
                case "RetainsPositionHalfLife":
                    Assert.That(smoothing.PositionHalfLife, Is.EqualTo(2));
                    break;
                case "RetainsRotationHalfLife":
                    Assert.That(smoothing.RotationHalfLife, Is.EqualTo(0.5f));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>Disabling one smoothing channel preserves the other channel's correction.</summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        /// <returns>An iterator that advances the active correction.</returns>
        [UnityTest]
        public IEnumerator Smoothing_DisablingOneChannelPreservesTheOther(
            [ValueSource(nameof(DisablingOneChannelPreservesTheOtherObservations))] string observation)
        {
            // Arrange
            SimulatedTimeSource clock = ReplaceRealmWithSimulatedClock();
            TestGhost position = _source.PublishPosition("smooth position", default(Double3));
            TestGhost rotation = _source.PublishPosition("smooth rotation", default(Double3));
            Smoothing positionSmoothing = position.gameObject.AddComponent<Smoothing>();
            Smoothing rotationSmoothing = rotation.gameObject.AddComponent<Smoothing>();
            Quaternion target = Quaternion.Euler(0, 80, 0);
            foreach (TestGhost ghost in new[] { position, rotation })
            {
                Smoothing smoothing = ghost.GetComponent<Smoothing>();
                smoothing.PositionHalfLife = 2;
                smoothing.RotationHalfLife = 2;
                ghost.GetComponent<Spatial>().SetSourceRotation(Quaternion.identity);
            }
            _realm.Update();
            foreach (TestGhost ghost in new[] { position, rotation })
            {
                Spatial spatial = ghost.GetComponent<Spatial>();
                spatial.SetCartesianPosition(new Double3(10, 0, 0));
                spatial.SetSourceRotation(target);
            }
            yield return AdvanceSmoothing(0.08, clock);

            // Act
            positionSmoothing.RotationHalfLife = 0;
            rotationSmoothing.PositionHalfLife = 0;
            _realm.Update();
            yield return AdvanceSmoothing(0.3, clock);

            // Assert
            switch (observation)
            {
                case "DisabledRotationSnaps":
                    AssertRotation(position.transform.rotation, target);
                    break;
                case "PositionKeepsSmoothing":
                    Assert.That(position.transform.position.x, Is.LessThan(9.9f));
                    break;
                case "DisabledPositionSnaps":
                    AssertPosition(rotation.transform.position, new Vector3(10, 0, 0));
                    break;
                case "RotationKeepsSmoothing":
                    Assert.That(Quaternion.Angle(rotation.transform.rotation, target), Is.GreaterThan(0.1f));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>
        /// Supplied velocity avoids smoothing lag on new observations, while held samples stay still and corrections blend.
        /// </summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator Smoothing_UsesVelocityOnlyWhenNewObservationsArrive(
            [ValueSource(nameof(UsesVelocityOnlyWhenNewObservationsArriveObservations))] string observation)
        {
            // Arrange
            SimulatedTimeSource clock = ReplaceRealmWithSimulatedClock();
            _realm.ReferenceFrame = new ReferenceFrame
            {
                Coordinates = CoordinateSystem.NorthEastDown,
                Position = default(Double3)
            };
            TestGhost ghost = _source.PublishPosition("assisted", default(Double3));
            TestGhost unassisted = _source.PublishPosition("unassisted", default(Double3));
            Spatial spatial = ghost.GetComponent<Spatial>();
            Spatial other = unassisted.GetComponent<Spatial>();
            ghost.gameObject.AddComponent<Smoothing>().PositionHalfLife = 0.5f;
            unassisted.gameObject.AddComponent<Smoothing>().PositionHalfLife = 0.5f;
            double started = clock.ElapsedTime;
            Timestamp sampleTime = Timestamp.FromSeconds(started);
            spatial.SetCartesianPosition(default(Double3), sampleTime);
            other.SetCartesianPosition(default(Double3), sampleTime);
            spatial.SetCartesianVelocity(new Double3(100, 0, 0), sampleTime);
            _realm.Update();
            double maximumTrackingError = 0;

            // Act. Stream observations, hold the last sample, then correct it against the motion.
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
                maximumTrackingError = Math.Max(maximumTrackingError, Math.Abs(ghost.transform.position.z - position.X));
            }
            while (clock.ElapsedTime < deadline);
            double unassistedLag = other.Position.X - unassisted.transform.position.z;
            Double3 heldPosition = spatial.Position;
            double lastSampleSeconds = clock.ElapsedTime;
            yield return AdvanceSmoothing(0.12, clock);
            float heldPresentation = ghost.transform.position.z;

            Double3 corrected = heldPosition - new Double3(10, 0, 0);
            Timestamp correctionTime = Timestamp.FromSeconds(lastSampleSeconds + 0.001);
            spatial.SetCartesianPosition(corrected, correctionTime);
            spatial.SetCartesianVelocity(new Double3(100, 0, 0), correctionTime);
            yield return AdvanceSmoothing(0.08, clock);

            // Assert
            switch (observation)
            {
                case "TracksSuppliedVelocity":
                    Assert.That(maximumTrackingError, Is.LessThan(0.05d));
                    break;
                case "UnsuppliedVelocityLags":
                    Assert.That(unassistedLag, Is.GreaterThan(20d));
                    break;
                case "HeldObservationStaysStill":
                    Assert.That(heldPresentation, Is.EqualTo(heldPosition.X).Within(0.05d));
                    break;
                case "CorrectionBlends":
                    Assert.That(ghost.transform.position.z, Is.LessThan(heldPosition.X).And.GreaterThan(corrected.X + 1));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>
        /// Range culling retains history when only the smoothed pose is outside the frame.
        /// </summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("CullsDistantPose")]
        [TestCase("RestoresRange")]
        [TestCase("RetainsSmoothingHistory")]
        public void Smoothing_PresentationCullingRetainsHistory(string observation)
        {
            // Arrange. Moving the reference can put the smoothed pose outside range while the raw position stays inside.
            ReferenceFrame frame = new ReferenceFrame { Position = default(Double3), MaxDistance = 10 };
            _realm.ReferenceFrame = frame;
            TestGhost ghost = _source.PublishPosition("smooth", new Double3(5, 0, 0));
            Spatial spatial = ghost.GetComponent<Spatial>();
            Smoothing smoothing = ghost.gameObject.AddComponent<Smoothing>();
            smoothing.PositionHalfLife = 10;
            _realm.Update();

            // Act. Cull the smoothed pose across two projections and widen the range to reveal it.
            frame.Position = new Double3(20, 0, 0);
            spatial.SetCartesianPosition(new Double3(20, 0, 0));
            _realm.Update();

            _realm.Update();
            bool culled = !spatial.IsInRange;

            frame.MaxDistance = 100;
            _realm.Update();

            // Assert
            switch (observation)
            {
                case "CullsDistantPose":
                    Assert.That(culled, Is.True);
                    break;
                case "RestoresRange":
                    Assert.That(spatial.IsInRange, Is.True);
                    break;
                case "RetainsSmoothingHistory":
                    Assert.That(ghost.transform.position.x, Is.LessThan(-10));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>Smoothing starts from the next eligible observation after its history is cleared.</summary>
        /// <param name="reset">Whether to reset explicitly instead of leaving range.</param>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase(false, "RestoresRange")]
        [TestCase(true, "RestoresRange")]
        [TestCase(false, "StartsFromCurrentPose")]
        [TestCase(true, "StartsFromCurrentPose")]
        public void Smoothing_RecoveringFromDiscardedHistoryUsesTheCurrentPose(bool reset, string observation)
        {
            // Arrange
            _realm.ReferenceFrame = new ReferenceFrame { Position = default(Double3), MaxDistance = 10 };
            TestGhost ghost = _source.PublishPosition("smooth", new Double3(5, 0, 0));
            Spatial spatial = ghost.GetComponent<Spatial>();
            ghost.gameObject.AddComponent<Smoothing>().PositionHalfLife = 10;
            _realm.Update();

            // Act. Clear the old filter state and project a fresh observation.
            if (reset)
            {
                spatial.ResetPresentation();
            }
            else
            {
                spatial.SetCartesianPosition(new Double3(100, 0, 0));
                _realm.Update();
            }
            spatial.SetCartesianPosition(new Double3(7, 0, 0));
            _realm.Update();

            // Assert
            switch (observation)
            {
                case "RestoresRange":
                    Assert.That(spatial.IsInRange, Is.True);
                    break;
                case "StartsFromCurrentPose":
                    AssertPosition(ghost.transform.position, new Vector3(7, 0, 0));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

    }
}
