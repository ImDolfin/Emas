using System;
using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Checks Singer prediction with and without supplied motion.</summary>
    public sealed class SingerPredictionTests : SpatialTestFixture
    {
        /// <summary>
        /// Singer follows an independently integrated decay curve through the constant velocity and acceleration limits.
        /// </summary>
        /// <param name="maneuverTime">The acceleration decay time constant in seconds.</param>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase(0.2f, "PredictsPosition")]
        [TestCase(float.MaxValue, "PredictsPosition")]
        [TestCase(float.Epsilon, "PredictsPosition")]
        [TestCase(0.2f, "PredictsRotation")]
        [TestCase(float.MaxValue, "PredictsRotation")]
        [TestCase(float.Epsilon, "PredictsRotation")]
        public void Singer_DecaysAccelerationAndPreservesStableLimitingCases(float maneuverTime, string observation)
        {
            // Arrange. Advance the clock past the prediction limit so the expected prediction time stays fixed.
            Double3 origin = new Double3(1e9, 0, 0);
            _realm.ReferenceFrame = new ReferenceFrame { Position = origin };
            TestGhost ghost = _source.Publish("Singer mean");
            Spatial spatial = ghost.gameObject.AddComponent<Spatial>();
            Extrapolation extrapolation = ghost.gameObject.AddComponent<Extrapolation>();
            SingerExtrapolation strategy = new SingerExtrapolation { ManeuverTimeConstant = maneuverTime };
            extrapolation.Strategy = strategy;
            extrapolation.MaximumExtrapolation = 0.4f;
            Timestamp time = new Timestamp(1000, 0);
            Double3 velocity = new Double3(8, 3, -1);
            Double3 acceleration = new Double3(4, -2, 1);
            Quaternion attitude = Quaternion.Euler(12, 25, -15);
            spatial.SetCartesianPosition(origin, time);
            spatial.SetSourceRotation(attitude, time);
            extrapolation.GetComponent<Spatial>().SetCartesianVelocity(velocity, time);
            extrapolation.GetComponent<Spatial>().SetCartesianAcceleration(acceleration, time);
            extrapolation.GetComponent<Spatial>()
                .SetBodyAngularVelocity(new Double3(0, Math.PI / 2, 0), CoordinateSystem.Unity, time);
            _source.Publish("Singer mean clock").gameObject.AddComponent<Spatial>()
                .SetCartesianPosition(origin, new Timestamp(1002, 0));

            // Sum acceleration in many small steps to check the strategy's formula independently.
            double horizon = extrapolation.MaximumExtrapolation;
            const int steps = 4000;
            double step = horizon / steps;
            double weight = 0;
            for (int index = 0; index < steps; index++)
            {
                double seconds = (index + 0.5d) * step;
                weight += (horizon - seconds) * Math.Exp(-seconds / maneuverTime) * step;
            }

            Double3 expected = velocity * horizon + acceleration * weight;

            // Act
            _realm.Update();

            // Assert
            switch (observation)
            {
                case "PredictsPosition":
                    AssertPosition(
                        ghost.transform.position, new Vector3((float)expected.X, (float)expected.Y, (float)expected.Z), 0.0001f);
                    break;
                case "PredictsRotation":
                    AssertRotation(ghost.transform.rotation, attitude * Quaternion.Euler(0, (float)(90 * horizon), 0));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>An invalid maneuver time constant leaves the current value intact.</summary>
        /// <param name="maneuverTime">The invalid time constant in seconds.</param>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase(0f, "RejectsInvalidConstant")]
        [TestCase(float.NaN, "RejectsInvalidConstant")]
        [TestCase(0f, "RetainsConstant")]
        [TestCase(float.NaN, "RetainsConstant")]
        public void Singer_RejectsInvalidTimeConstants(float maneuverTime, string observation)
        {
            // Arrange
            SingerExtrapolation strategy = new SingerExtrapolation { ManeuverTimeConstant = 0.2f };

            // Act and assert
            Exception rejectedInput = CaptureException(() => strategy.ManeuverTimeConstant = maneuverTime);
            switch (observation)
            {
                case "RejectsInvalidConstant":
                    Assert.That(rejectedInput, Is.TypeOf<ArgumentOutOfRangeException>());
                    break;
                case "RetainsConstant":
                    Assert.That(strategy.ManeuverTimeConstant, Is.EqualTo(0.2f));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>
        /// Singer uses only motion available at the buffered geographic position time; clearing optional channels restores
        /// velocity-only motion or a held pose.
        /// </summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("PredictsWithoutAcceleration")]
        [TestCase("UsesAcceleration")]
        [TestCase("ClearingAccelerationRestoresBaseline")]
        [TestCase("PlaybackUsesBufferedPosition")]
        public void Singer_RespectsIndependentChannelsAndOptionalMotionInGeographicPlayback(string observation)
        {
            // Arrange. Keep a future acceleration sample, but do not use it to predict from an older position.
            GeoPosition origin = new GeoPosition(48, 11, 1200);
            _realm.ReferenceFrame = new ReferenceFrame { Space = ReferenceSpace.Geographic, GeographicPosition = origin };
            SpatialSetup.For(_realm).Timing.Playback = new SynchronousPlayback(0.1f);
            TestGhost ghost = _source.Publish("Singer channels");
            Spatial spatial = ghost.gameObject.AddComponent<Spatial>();
            Extrapolation extrapolation = ghost.gameObject.AddComponent<Extrapolation>();
            extrapolation.Strategy = new SingerExtrapolation { ManeuverTimeConstant = 0.1f };
            extrapolation.MaximumExtrapolation = 0.2f;
            Timestamp time = new Timestamp(1000, 0);
            Timestamp later = new Timestamp(1002, 0);
            spatial.SetGeographicPosition(origin, time);
            extrapolation.GetComponent<Spatial>().SetGeographicVelocity(new Double3(10, 0, 0), origin, time);
            extrapolation.GetComponent<Spatial>().SetGeographicAcceleration(new Double3(4, 0, 0), origin, later);
            _source.Publish("Singer channels clock").gameObject.AddComponent<Spatial>()
                .SetGeographicPosition(origin, new Timestamp(1003, 0));

            // Act. Process the pending acceleration at successive pose times, then clear the motion inputs.
            _realm.Update();
            Vector3 beforeAcceleration = ghost.transform.position;

            spatial.SetGeographicPosition(origin, later);
            extrapolation.GetComponent<Spatial>().SetGeographicVelocity(new Double3(10, 0, 0), origin, later);
            _realm.Update();

            float withAcceleration = ghost.transform.position.x;

            spatial.ClearAcceleration();
            _realm.Update();
            Vector3 afterClearingAcceleration = ghost.transform.position;

            spatial.ClearVelocity();
            spatial.SetGeographicAcceleration(new Double3(4, 0, 0), origin);
            spatial.ResetPresentation();
            _realm.Update();

            // Assert
            switch (observation)
            {
                case "PredictsWithoutAcceleration":
                    AssertPosition(beforeAcceleration, new Vector3(2, 0, 0), 0.001f);
                    break;
                case "UsesAcceleration":
                    Assert.That(withAcceleration, Is.InRange(2.045f, 2.046f));
                    break;
                case "ClearingAccelerationRestoresBaseline":
                    AssertPosition(afterClearingAcceleration, beforeAcceleration, 0.001f);
                    break;
                case "PlaybackUsesBufferedPosition":
                    AssertPosition(ghost.transform.position, Vector3.zero, 0.001f);
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }
    }
}
