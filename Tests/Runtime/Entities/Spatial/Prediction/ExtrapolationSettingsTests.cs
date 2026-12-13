using System;
using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Tests
{
    /// <summary>Checks live strategy and prediction settings changes on an existing Ghost.</summary>
    public sealed class ExtrapolationSettingsTests : SpatialTestFixture
    {
        private static readonly string[] SwitchAtRuntimeWithoutLosingObservationsObservations =
        {
            "SwitchPreservesContinuity",
            "StrategyPredictsPosition",
            "StrategyPredictsAttitude",
            "PreservesRawPosition",
            "PreservesPositionTime",
            "PreservesVelocity",
            "PreservesAcceleration",
        };

        private static readonly string[] LiveTuningRemainsContinuousWithoutSmoothingObservations =
        {
            "PreventsJump",
            "PreservesTravel",
            "UsesNewCap",
            "BufferedPlaybackRemovesLead",
            "RestoresCappedLead",
            "RetainsPosition",
            "RetainsPositionTime",
        };

        /// <summary>A new extrapolation component uses constant acceleration by default.</summary>
        [Test]
        public void Extrapolation_StartsWithConstantAcceleration()
        {
            // Arrange
            TestGhost ghost = _source.Publish("default strategy");

            // Act
            Extrapolation extrapolation = ghost.gameObject.AddComponent<Extrapolation>();

            // Assert
            Assert.That(extrapolation.Strategy, Is.TypeOf<ConstantAccelerationExtrapolation>());
        }

        /// <summary>
        /// Consumers can switch built-in and application strategies on held observations without replacing traits or losing
        /// motion; immediate, buffered and untimed presentation converge through live transitions.
        /// </summary>
        /// <param name="check">The behavior to check for this scenario.</param>
        /// <returns>An iterator that lets extrapolation caps and live-setting transitions complete.</returns>
        [UnityTest]
        public IEnumerator ExtrapolationStrategies_SwitchAtRuntimeWithoutLosingObservations(
            [ValueSource(nameof(SwitchAtRuntimeWithoutLosingObservationsObservations))] string check)
        {
            var modes = new (float Jump, float PositionError, float RotationError, Double3 Position, Timestamp? PositionTime,
                Double3 Velocity, Double3 Acceleration)[3];

            for (int mode = 0; mode < modes.Length; mode++)
            {
                // Arrange. Keep input poses and motion fixed through every strategy transition.
                SpatialSetup.For(_realm).Timing.Playback = new SynchronousPlayback(mode == 1 ? 0.1f : 0);
                TestGhost ghost = _source.Publish("strategies-" + mode);
                Spatial spatial = ghost.gameObject.AddComponent<Spatial>();
                Extrapolation extrapolation = ghost.gameObject.AddComponent<Extrapolation>();
                Smoothing smoothing = ghost.gameObject.AddComponent<Smoothing>();
                smoothing.PositionHalfLife = 0.02f;
                smoothing.RotationHalfLife = 0.02f;
                extrapolation.MaximumExtrapolation = 0.1f;
                Timestamp? time = mode == 2 ? (Timestamp?)null : new Timestamp(1000, 0);
                spatial.SetCartesianPosition(default(Double3), time);
                spatial.SetSourceRotation(Quaternion.identity, time);
                extrapolation.GetComponent<Spatial>().SetCartesianVelocity(new Double3(8, 0, 0), time);
                extrapolation.GetComponent<Spatial>().SetCartesianAcceleration(new Double3(4, 0, 0), time);
                extrapolation.GetComponent<Spatial>()
                    .SetBodyAngularVelocity(new Double3(0, Math.PI / 2, 0), CoordinateSystem.Unity, time);
                TestGhost witness = _source.Publish("strategy-clock-" + mode);
                witness.gameObject.AddComponent<Spatial>()
                    .SetCartesianPosition(default(Double3), new Timestamp(1002 + mode, 0));

                _realm.Update();
                yield return AdvanceSmoothing(0.4d);

                IExtrapolationStrategy[] strategies =
                {
                    new ConstantVelocityExtrapolation(),
                    new SingerExtrapolation { ManeuverTimeConstant = 0.05f },
                    new HalfSpeedExtrapolation(),
                    new NoExtrapolation(), new ConstantAccelerationExtrapolation()
                };
                float[] distances = { 0.8f, 0.8113534f, 0.4f, 0, 0.82f };
                float[] angles = { 9, 9, 4.5f, 0, 9 };
                float maximumJump = 0;
                float maximumPositionError = 0;
                float maximumRotationError = 0;

                // Act. Switch strategies while the pose and motion remain fixed.
                for (int index = 0; index < strategies.Length; index++)
                {
                    Vector3 before = ghost.transform.position;
                    extrapolation.Strategy = strategies[index];
                    _realm.Update();
                    float jump = Vector3.Distance(ghost.transform.position, before);
                    yield return AdvanceSmoothing(0.4d);
                    maximumJump = Math.Max(maximumJump, jump);
                    maximumPositionError = Math.Max(maximumPositionError,
                        Vector3.Distance(ghost.transform.position, new Vector3(distances[index], 0, 0)));
                    maximumRotationError = Math.Max(maximumRotationError,
                        Quaternion.Angle(ghost.transform.rotation, Quaternion.Euler(0, angles[index], 0)));
                }

                modes[mode] = (maximumJump, maximumPositionError, maximumRotationError, spatial.Position,
                    spatial.PositionTime, spatial.Velocity, spatial.Acceleration);
            }

            // Assert
            switch (check)
            {
                case "SwitchPreservesContinuity":
                    Assert.That(modes.Select(mode => mode.Jump), Is.All.LessThan(0.005f));
                    break;
                case "StrategyPredictsPosition":
                    Assert.That(modes.Select(mode => mode.PositionError), Is.All.LessThanOrEqualTo(0.005f));
                    break;
                case "StrategyPredictsAttitude":
                    Assert.That(modes.Select(mode => mode.RotationError), Is.All.LessThan(0.05f));
                    break;
                case "PreservesRawPosition":
                    Assert.That(modes.Select(mode => mode.Position), Is.All.EqualTo(default(Double3)));
                    break;
                case "PreservesPositionTime":
                    Assert.That(modes.Select(mode => mode.PositionTime),
                        Is.EqualTo(new Timestamp?[] { new Timestamp(1000, 0), new Timestamp(1000, 0), null }));
                    break;
                case "PreservesVelocity":
                    Assert.That(modes.Select(mode => mode.Velocity), Is.All.EqualTo(new Double3(8, 0, 0)));
                    break;
                case "PreservesAcceleration":
                    Assert.That(modes.Select(mode => mode.Acceleration), Is.All.EqualTo(new Double3(4, 0, 0)));
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(check));
            }
        }

        /// <summary>A null strategy is rejected and leaves the current strategy installed.</summary>
        /// <param name="check">The behavior to check for this scenario.</param>
        [TestCase("RejectsNull")]
        [TestCase("RetainsStrategy")]
        public void ExtrapolationStrategy_RejectsNull(string check)
        {
            // Arrange
            Extrapolation motion = _source.Publish("null strategy").gameObject.AddComponent<Extrapolation>();
            IExtrapolationStrategy strategy = motion.Strategy;

            // Act and assert
            Exception rejectedInput = CaptureException(() => motion.Strategy = null);
            switch (check)
            {
                case "RejectsNull":
                    Assert.That(rejectedInput, Is.TypeOf<ArgumentNullException>());
                    break;
                case "RetainsStrategy":
                    Assert.That(motion.Strategy, Is.SameAs(strategy));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
            }
        }

        /// <summary>
        /// Extrapolation clamps small and saved zero limits to 7 ms for both pose channels.
        /// </summary>
        /// <param name="limit">The requested limit in seconds.</param>
        /// <param name="serialized">Whether a saved field value bypasses the setter.</param>
        /// <param name="check">The behavior to check for this scenario.</param>
        [TestCase(0f, false, "ClampsSetting")]
        [TestCase(0.001f, false, "ClampsSetting")]
        [TestCase(0f, true, "ClampsSetting")]
        [TestCase(0f, false, "ClampsPositionPrediction")]
        [TestCase(0.001f, false, "ClampsPositionPrediction")]
        [TestCase(0f, true, "ClampsPositionPrediction")]
        [TestCase(0f, false, "ClampsAttitudePrediction")]
        [TestCase(0.001f, false, "ClampsAttitudePrediction")]
        [TestCase(0f, true, "ClampsAttitudePrediction")]
        public void Extrapolation_ClampsTheMinimumLimit(float limit, bool serialized, string check)
        {
            // Arrange
            TestGhost ghost = _source.Publish("minimum prediction");
            Spatial spatial = ghost.gameObject.AddComponent<Spatial>();
            Extrapolation motion = ghost.gameObject.AddComponent<Extrapolation>();
            Timestamp sample = new Timestamp(1000, 0);
            spatial.SetCartesianPosition(default(Double3), sample);
            spatial.SetSourceRotation(Quaternion.identity, sample);
            motion.GetComponent<Spatial>().SetCartesianVelocity(new Double3(100, 0, 0), sample);
            motion.GetComponent<Spatial>().SetBodyAngularVelocity(new Double3(0, 1, 0), CoordinateSystem.Unity, sample);
            TestGhost clock = _source.Publish("minimum prediction clock");
            clock.gameObject.AddComponent<Spatial>().SetCartesianPosition(default(Double3), new Timestamp(1001, 0));

            // Act. The known sample age exceeds the requested cap.
            if (serialized)
            {
                JsonUtility.FromJsonOverwrite("{\"_maximumExtrapolation\":0}", motion);
            }
            else
            {
                motion.MaximumExtrapolation = limit;
            }
            _realm.Update();

            // Assert
            switch (check)
            {
                case "ClampsSetting":
                    Assert.That(motion.MaximumExtrapolation, Is.EqualTo(0.007f));
                    break;
                case "ClampsPositionPrediction":
                    AssertPosition(ghost.transform.position, new Vector3(0.7f, 0, 0), 0.001f);
                    break;
                case "ClampsAttitudePrediction":
                    AssertRotation(ghost.transform.rotation, Quaternion.AngleAxis(0.007f * Mathf.Rad2Deg, Vector3.up));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
            }
        }

        /// <summary>Invalid limits are rejected without changing the configured limit.</summary>
        /// <param name="limit">The invalid limit in seconds.</param>
        /// <param name="check">The behavior to check for this scenario.</param>
        [TestCase(-1f, "RejectsInvalidLimit")]
        [TestCase(float.NaN, "RejectsInvalidLimit")]
        [TestCase(float.PositiveInfinity, "RejectsInvalidLimit")]
        [TestCase(-1f, "RetainsLimit")]
        [TestCase(float.NaN, "RetainsLimit")]
        [TestCase(float.PositiveInfinity, "RetainsLimit")]
        public void Extrapolation_RejectsInvalidLimits(float limit, string check)
        {
            // Arrange
            Extrapolation motion = _source.Publish("invalid limit").gameObject.AddComponent<Extrapolation>();
            motion.MaximumExtrapolation = 0.2f;

            // Act and assert
            Exception rejectedInput = CaptureException(() => motion.MaximumExtrapolation = limit);
            switch (check)
            {
                case "RejectsInvalidLimit":
                    Assert.That(rejectedInput, Is.TypeOf<ArgumentOutOfRangeException>());
                    break;
                case "RetainsLimit":
                    Assert.That(motion.MaximumExtrapolation, Is.EqualTo(0.2f));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
            }
        }

        /// <summary>
        /// Extrapolation and shared-delay tuning preserve the displayed pose, settle to the new timeline and keep a moving
        /// stream advancing through repeated edits without changing raw observations.
        /// </summary>
        /// <param name="check">The behavior to check for this scenario.</param>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator TimestampedExtrapolation_LiveTuningRemainsContinuousWithoutSmoothing(
            [ValueSource(nameof(LiveTuningRemainsContinuousWithoutSmoothingObservations))] string check)
        {
            // Arrange
            const double origin = 1e9;
            _realm.ReferenceFrame = new ReferenceFrame { Position = new Double3(origin, 0, 0) };
            TestGhost ghost = _source.Publish("tuned");
            Spatial spatial = ghost.gameObject.AddComponent<Spatial>();
            Extrapolation extrapolation = ghost.gameObject.AddComponent<Extrapolation>();
            extrapolation.MaximumExtrapolation = 0.09f;
            Double3 observation = new Double3(origin, 0, 0);
            TestGhost clock = _source.Publish("current-clock");
            Spatial clockSpatial = clock.gameObject.AddComponent<Spatial>();
            float largestJump = 0;

            void ChangeSetting(Action change)
            {
                float before = ghost.transform.position.x;
                change();
                _realm.Update();
                largestJump = Mathf.Max(largestJump, Mathf.Abs(ghost.transform.position.x - before));
            }

            void PublishMovingObservation(double seconds)
            {
                Timestamp sampleTime = Timestamp.FromSeconds(1002 + seconds);
                spatial.SetCartesianPosition(new Double3(origin + 100 * seconds, 0, 0), sampleTime);
                extrapolation.GetComponent<Spatial>().SetCartesianVelocity(new Double3(100, 0, 0), sampleTime);
                // A second source observation establishes that this entity's packets are 200 ms old.
                clockSpatial.SetCartesianPosition(observation, Timestamp.FromSeconds(1002.2 + seconds));
            }

            PublishMovingObservation(0);
            _realm.Update();
            double started = Time.realtimeSinceStartupAsDouble;
            float initialPresentation = ghost.transform.position.x;
            double elapsed;
            float[] horizons = { 0.03f, 0.15f, 0.06f };
            int edit = 0;

            // Act. Change the prediction settings while packets arrive.
            do
            {
                yield return null;
                elapsed = Time.realtimeSinceStartupAsDouble - started;
                PublishMovingObservation(elapsed);
                _realm.Update();
                float horizon = horizons[edit % horizons.Length];
                ChangeSetting(() => extrapolation.MaximumExtrapolation = horizon);
                edit++;
            }
            while (elapsed < 0.35);

            float travel = ghost.transform.position.x - initialPresentation;
            Double3 lastObservation = spatial.Position;
            Timestamp? lastObservationTime = spatial.PositionTime;
            ChangeSetting(() => extrapolation.MaximumExtrapolation = 0.03f);
            yield return AdvanceSmoothing(0.3);
            float capped = ghost.transform.position.x;

            // Clear older observations before changing playback delay.
            spatial.ResetPresentation();
            _realm.Update();

            ChangeSetting(() => SpatialSetup.For(_realm).Timing.Playback = new SynchronousPlayback(2));
            yield return AdvanceSmoothing(0.3);
            float buffered = ghost.transform.position.x;
            ChangeSetting(() => SpatialSetup.For(_realm).Timing.Playback = new SynchronousPlayback(0));
            yield return AdvanceSmoothing(0.3);

            // Assert
            switch (check)
            {
                case "PreventsJump":
                    Assert.That(largestJump, Is.LessThan(0.05f));
                    break;
                case "PreservesTravel":
                    Assert.That(travel, Is.InRange(100 * elapsed - 16, 100 * elapsed + 16));
                    break;
                case "UsesNewCap":
                    Assert.That(capped, Is.EqualTo(lastObservation.X - origin + 3).Within(0.001));
                    break;
                case "BufferedPlaybackRemovesLead":
                    Assert.That(buffered, Is.EqualTo(lastObservation.X - origin).Within(0.001));
                    break;
                case "RestoresCappedLead":
                    Assert.That(ghost.transform.position.x, Is.EqualTo(lastObservation.X - origin + 3).Within(0.001));
                    break;
                case "RetainsPosition":
                    Assert.That(spatial.Position, Is.EqualTo(lastObservation));
                    break;
                case "RetainsPositionTime":
                    Assert.That(spatial.PositionTime, Is.EqualTo(lastObservationTime));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
            }
        }
    }
}
