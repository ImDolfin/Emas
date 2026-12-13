using System;
using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Checks Singer prediction with and without supplied motion.</summary>
    public sealed class SingerPredictionTests : SpatialTestFixture
    {
        /// <summary>
        /// Singer acceleration follows an independently integrated decay curve, retains angular motion and raw observations, and
        /// approaches constant velocity/acceleration without numerical cancellation.
        /// </summary>
        [Test]
        public void Singer_DecaysAccelerationAndPreservesStableLimitingCases()
        {
            // Arrange. Advance the clock past the prediction limit so the expected prediction time stays fixed.
            Double3 origin = new Double3(1e9, 0, 0);
            _realm.ReferenceFrame = new ReferenceFrame { Position = origin };
            TestGhost ghost = _source.Publish("Singer mean");
            Spatial spatial = ghost.gameObject.AddComponent<Spatial>();
            Extrapolation extrapolation = ghost.gameObject.AddComponent<Extrapolation>();
            SingerExtrapolation strategy = new SingerExtrapolation { ManeuverTimeConstant = 0.2f };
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

            // Act
            _realm.Update();

            // Sum acceleration in many small steps to check the strategy's formula independently.
            double horizon = extrapolation.MaximumExtrapolation;
            const int steps = 4000;
            double step = horizon / steps;
            double weight = 0;
            for (int index = 0; index < steps; index++)
            {
                double seconds = (index + 0.5d) * step;
                weight += (horizon - seconds) * Math.Exp(-seconds / strategy.ManeuverTimeConstant) * step;
            }

            Double3 expected = velocity * horizon + acceleration * weight;

            // Assert
            AssertPosition(
                ghost.transform.position, new Vector3((float)expected.X, (float)expected.Y, (float)expected.Z), 0.0001f);
            AssertRotation(ghost.transform.rotation, attitude * Quaternion.Euler(0, (float)(90 * horizon), 0));

            // Act. Repeat projection with the same observations.
            Vector3 held = ghost.transform.position;
            _realm.Update();

            // Assert
            AssertPosition(ghost.transform.position, held);
            Assert.That(spatial.Position, Is.EqualTo(origin));
            Assert.That(spatial.PositionTime, Is.EqualTo(time));
            Assert.That(extrapolation.GetComponent<Spatial>().Acceleration, Is.EqualTo(acceleration));

            // Act. Check that the same input approaches constant acceleration and constant velocity at the two limits.
            strategy.ManeuverTimeConstant = float.MaxValue;
            _realm.Update();
            expected = velocity * horizon + acceleration * (0.5d * horizon * horizon);

            // Assert
            AssertPosition(
                ghost.transform.position, new Vector3((float)expected.X, (float)expected.Y, (float)expected.Z), 0.0001f);

            // Act. Use near-instant acceleration decay.
            strategy.ManeuverTimeConstant = float.Epsilon;
            _realm.Update();
            expected = velocity * horizon;

            // Assert
            AssertPosition(
                ghost.transform.position, new Vector3((float)expected.X, (float)expected.Y, (float)expected.Z), 0.0001f);

            // Act and assert. Reject invalid time constants.
            Assert.Throws<ArgumentOutOfRangeException>(() => strategy.ManeuverTimeConstant = 0);
            Assert.Throws<ArgumentOutOfRangeException>(() => strategy.ManeuverTimeConstant = float.NaN);
            Assert.That(strategy.ManeuverTimeConstant, Is.EqualTo(float.Epsilon));
        }

        /// <summary>
        /// Singer uses only motion available at the buffered geographic position time; clearing optional channels restores
        /// velocity-only motion or a held pose.
        /// </summary>
        [Test]
        public void Singer_RespectsIndependentChannelsAndOptionalMotionInGeographicPlayback()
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

            // Act
            _realm.Update();

            // Assert
            AssertPosition(ghost.transform.position, new Vector3(2, 0, 0), 0.001f);

            // Act. Advance the pose to the pending acceleration.
            spatial.SetGeographicPosition(origin, later);
            extrapolation.GetComponent<Spatial>().SetGeographicVelocity(new Double3(10, 0, 0), origin, later);
            _realm.Update();

            // Assert
            Assert.That(ghost.transform.position.x, Is.InRange(2.045f, 2.046f));
            Assert.That(
                extrapolation.GetComponent<Spatial>().Acceleration,
                Is.EqualTo(origin.ToEarthCenteredVector(new Double3(4, 0, 0))));

            // Act. Clear the acceleration override.
            extrapolation.GetComponent<Spatial>().ClearAcceleration();
            _realm.Update();

            // Assert
            AssertPosition(ghost.transform.position, new Vector3(2, 0, 0), 0.001f);

            // Act. Clear velocity, retain acceleration, and reset presentation.
            extrapolation.GetComponent<Spatial>().ClearVelocity();
            extrapolation.GetComponent<Spatial>().SetGeographicAcceleration(new Double3(4, 0, 0), origin);
            spatial.ResetPresentation();
            _realm.Update();

            // Assert
            AssertPosition(ghost.transform.position, Vector3.zero, 0.001f);
            Assert.That(extrapolation.GetComponent<Spatial>().HasAcceleration, Is.True);
            Assert.That(extrapolation.GetComponent<Spatial>().HasVelocity, Is.False);
        }
    }
}
