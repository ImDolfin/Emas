using System;
using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Publishes flight observations and supplies an independent expected trajectory.</summary>
    public abstract class TurnPredictionTestFixture
    {
        private sealed class Detector : PresenceDetector
        {
            /// <summary>Publishes the root for a flight observation.</summary>
            /// <param name="id">The source identity.</param>
            /// <returns>The tracked root.</returns>
            internal Ghost Publish(string id)
            {
                return (Ghost)Detect(id, new Kind("turn")).Root;
            }
        }

        private Detector _source;

        /// <summary>Gets the isolated realm for the test.</summary>
        protected Realm Realm { get; private set; }

        /// <summary>Creates an isolated Cartesian population without playback delay.</summary>
        [SetUp]
        public void SetUp()
        {
            Realm = new Realm
            {
                ReferenceFrame = new ReferenceFrame
                {
                    Position = new Double3(1e9, -2e9, 3e9),
                    Coordinates = CoordinateSystem.NorthEastDown
                }
            };
            SpatialSetup.For(Realm).Timing.Playback = new SynchronousPlayback();
            _source = new Detector();
            Realm.GetOrCreateAnchor("turns", _source);
        }

        /// <summary>Releases all roots and their motion histories.</summary>
        [TearDown]
        public void TearDown()
        {
            Realm.Dispose();
        }

        /// <summary>Publishes a root with the given strategy and a prediction limit of 0.4 seconds.</summary>
        /// <param name="id">The source identity.</param>
        /// <param name="model">The strategy the root will use.</param>
        /// <returns>The root's pose input and presentation component.</returns>
        protected Spatial Create(string id, IExtrapolationStrategy model)
        {
            Ghost ghost = _source.Publish(id);
            Spatial spatial = ghost.gameObject.AddComponent<Spatial>();
            Extrapolation motion = ghost.gameObject.AddComponent<Extrapolation>();
            motion.Strategy = model;
            motion.MaximumExtrapolation = 0.4f;
            return spatial;
        }

        /// <summary>Publishes an observation at two seconds to advance the source clock.</summary>
        protected void AdvanceClock()
        {
            Spatial clock = _source.Publish("clock").gameObject.AddComponent<Spatial>();
            SetSourcePosition(clock, ProjectionTestValues.Source(Realm).Position, Stamp(2d));
        }

        /// <summary>Creates a reference root without an extrapolation strategy.</summary>
        /// <param name="id">The source identity.</param>
        /// <returns>The reference root's pose input.</returns>
        protected Spatial CreateReference(string id)
        {
            return _source.Publish(id).gameObject.AddComponent<Spatial>();
        }

        /// <summary>Publishes velocity using the active reference space.</summary>
        /// <param name="spatial">The target pose input.</param>
        /// <param name="velocity">Velocity in source coordinates.</param>
        /// <param name="time">The observation time.</param>
        protected void SetVelocity(Spatial spatial, Double3 velocity, Timestamp time)
        {
            if (Realm.ReferenceFrame.Space == ReferenceSpace.Geographic)
            {
                spatial.SetEarthCenteredVelocity(velocity, time);
            }
            else
            {
                spatial.SetCartesianVelocity(velocity, time);
            }
        }

        /// <summary>Publishes inertial acceleration using the active reference space.</summary>
        /// <param name="spatial">The target pose input.</param>
        /// <param name="acceleration">Acceleration in source coordinates.</param>
        /// <param name="time">The observation time.</param>
        protected void SetAcceleration(Spatial spatial, Double3 acceleration, Timestamp time)
        {
            if (Realm.ReferenceFrame.Space == ReferenceSpace.Geographic)
            {
                spatial.SetEarthCenteredAcceleration(acceleration, time);
            }
            else
            {
                spatial.SetCartesianAcceleration(acceleration, time);
            }
        }

        /// <summary>Converts a Unity world pose into an observation in the active reference space.</summary>
        /// <param name="spatial">The target pose input.</param>
        /// <param name="position">The Unity world position.</param>
        /// <param name="attitude">The Unity world rotation.</param>
        /// <param name="time">Seconds from the sample epoch.</param>
        protected void SetPose(Spatial spatial, Double3 position, Quaternion attitude, double time)
        {
            ReferenceFrame frame = Realm.ReferenceFrame;
            SetSourcePosition(
                spatial,
                ProjectionTestValues.Local(Realm, frame).ToSimulationPosition(ToVector(position)),
                Stamp(time));
            if (frame.Space == ReferenceSpace.Geographic)
            {
                spatial.SetEarthCenteredRotation(
                    ProjectionTestValues.Local(Realm, frame).ToEarthCenteredRotation(attitude, CoordinateSystem.NorthEastDown),
                    sampleTime: Stamp(time));
            }
            else
            {
                spatial.SetSourceRotation(
                    ProjectionTestValues.Local(Realm, frame).ToSimulationRotation(attitude),
                    Stamp(time));
            }
        }

        /// <summary>Converts a Unity world vector into the active source coordinates.</summary>
        /// <param name="vector">The world vector.</param>
        /// <returns>The source vector without the origin offset.</returns>
        protected Double3 ToSourceVector(Double3 vector)
        {
            return ProjectionTestValues.Local(Realm).ToSimulationPosition(ToVector(vector))
                - ProjectionTestValues.Source(Realm).Position;
        }

        /// <summary>Creates a timestamp at the fixture sample epoch.</summary>
        /// <param name="seconds">Seconds from the sample epoch.</param>
        /// <returns>The absolute timestamp.</returns>
        protected static Timestamp Stamp(double seconds)
        {
            Timestamp offset = Timestamp.FromSeconds(seconds);
            return new Timestamp(1000000000000L + offset.Seconds, offset.Nanoseconds);
        }

        /// <summary>Measures the distance from the presented pose to the expected position.</summary>
        /// <param name="spatial">The tracked root's pose component.</param>
        /// <param name="expected">The expected Unity world position.</param>
        /// <returns>The position error in meters.</returns>
        protected static double Error(Spatial spatial, Double3 expected)
        {
            Vector3 position = spatial.transform.position;
            return Double3.Distance(new Double3(position.x, position.y, position.z), expected);
        }

        /// <summary>Computes the attitude attained at a constant body angular rate.</summary>
        /// <param name="initial">The starting attitude.</param>
        /// <param name="rate">The body angular rate in radians per second.</param>
        /// <param name="seconds">Seconds since the starting attitude.</param>
        /// <returns>The attained attitude.</returns>
        protected static Quaternion Attitude(Quaternion initial, Double3 rate, double seconds)
        {
            double speed = Math.Sqrt(rate.X * rate.X + rate.Y * rate.Y + rate.Z * rate.Z);
            return initial * Quaternion.AngleAxis((float)(speed * seconds * Mathf.Rad2Deg),
                new Vector3((float)(rate.X / speed), (float)(rate.Y / speed), (float)(rate.Z / speed)));
        }

        /// <summary>Integrates the prescribed rotating flight path independently of the prediction strategy.</summary>
        /// <param name="initial">The starting attitude.</param>
        /// <param name="rate">The body angular rate in radians per second.</param>
        /// <param name="velocity">The initial body velocity in meters per second.</param>
        /// <param name="acceleration">The body acceleration in meters per second squared.</param>
        /// <param name="seconds">The sample time in seconds.</param>
        /// <returns>The integrated Unity world displacement in meters.</returns>
        protected static Double3 Path(
            Quaternion initial,
            Double3 rate,
            Double3 velocity,
            Double3 acceleration,
            double seconds)
        {
            // Independently integrate the prescribed aircraft motion. Midpoint sampling
            // avoids copying the strategy's closed-form integral into the expected result.
            const int steps = 4000;
            double step = seconds / steps;
            Double3 position = default(Double3);
            for (int index = 0; index < steps; index++)
            {
                double time = (index + 0.5d) * step;
                position += Rotate(Attitude(initial, rate, time), velocity + acceleration * time) * step;
            }

            return position;
        }

        /// <summary>Rotates a vector using the supplied Unity attitude.</summary>
        /// <param name="rotation">The attitude to apply.</param>
        /// <param name="value">The vector in body coordinates.</param>
        /// <returns>The rotated vector.</returns>
        protected static Double3 Rotate(Quaternion rotation, Double3 value)
        {
            Vector3 rotated = rotation * new Vector3((float)value.X, (float)value.Y, (float)value.Z);
            return new Double3(rotated.x, rotated.y, rotated.z);
        }

        /// <summary>Computes the cross product of two vectors.</summary>
        /// <param name="left">The first vector.</param>
        /// <param name="right">The second vector.</param>
        /// <returns>The cross product.</returns>
        protected static Double3 Cross(Double3 left, Double3 right)
        {
            return new Double3(left.Y * right.Z - left.Z * right.Y,
                left.Z * right.X - left.X * right.Z, left.X * right.Y - left.Y * right.X);
        }

        private void SetSourcePosition(Spatial spatial, Double3 position, Timestamp time)
        {
            if (Realm.ReferenceFrame.Space == ReferenceSpace.Geographic)
            {
                spatial.SetEarthCenteredPosition(position, time);
            }
            else
            {
                spatial.SetCartesianPosition(position, time);
            }
        }

        private static Vector3 ToVector(Double3 value)
        {
            return new Vector3((float)value.X, (float)value.Y, (float)value.Z);
        }
    }
}
