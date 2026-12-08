using System;
using UnityEngine;

namespace Emas.AircraftFormation
{
    /// <summary>Defines the shared flight path and fixed formation offsets for the sample.</summary>
    internal static class FlightMotion
    {
        /// <summary>The index of the reference aircraft stream.</summary>
        internal const int ReferenceIndex = 0;

        /// <summary>The index of the left wingman stream.</summary>
        internal const int LeftIndex = 1;

        /// <summary>The index of the right wingman stream.</summary>
        internal const int RightIndex = 2;

        private const double YawPrimaryAmplitudeDegrees = 22.0;
        private const double YawPrimaryFrequency = 0.31;
        private const double YawSecondaryAmplitudeDegrees = 6.0;
        private const double YawSecondaryFrequency = 0.79;

        private const double PitchPrimaryAmplitudeDegrees = 12.0;
        private const double PitchPrimaryFrequency = 0.43;
        private const double PitchSecondaryAmplitudeDegrees = 3.0;
        private const double PitchSecondaryFrequency = 1.1;

        private const double BankPrimaryAmplitudeDegrees = 30.0;
        private const double BankPrimaryFrequency = 0.57;
        private const double BankSecondaryAmplitudeDegrees = 8.0;
        private const double BankSecondaryFrequency = 1.3;

        private const double AircraftSpeedMetersPerSecond = 343.0;
        private const double AngularVelocitySampleIntervalSeconds = 0.002;

        private const double WingmanLateralOffsetMeters = 70.0;
        private const double WingmanVerticalOffsetMeters = 20.0;
        private const double WingmanForwardOffsetMeters = 350.0;

        /// <summary>Returns the aircraft attitude at an SDK time.</summary>
        /// <param name="time">SDK time in seconds.</param>
        /// <returns>The body-to-simulation orientation in Unity axes.</returns>
        internal static Quaternion Rotation(double time)
        {
            // Use different wave speeds to combine maneuvers while keeping each angle within its limit.
            float yaw = (float)(YawPrimaryAmplitudeDegrees * Math.Sin(YawPrimaryFrequency * time)
                + YawSecondaryAmplitudeDegrees * Math.Sin(YawSecondaryFrequency * time));
            float pitch = (float)(PitchPrimaryAmplitudeDegrees * Math.Sin(PitchPrimaryFrequency * time)
                + PitchSecondaryAmplitudeDegrees * Math.Sin(PitchSecondaryFrequency * time));
            float bank = (float)(BankPrimaryAmplitudeDegrees * Math.Sin(BankPrimaryFrequency * time)
                + BankSecondaryAmplitudeDegrees * Math.Sin(BankSecondaryFrequency * time));

            return Quaternion.Euler(-pitch, yaw, -bank);
        }

        /// <summary>Returns the forward velocity at an SDK time.</summary>
        /// <param name="time">SDK time in seconds.</param>
        /// <returns>The Cartesian velocity in metres per second.</returns>
        internal static Double3 Velocity(double time)
        {
            Vector3 forward = Rotation(time) * Vector3.forward;

            // Use double precision to normalize the direction so quaternion rounding does not change airspeed.
            double length = Math.Sqrt((double)forward.x * forward.x + (double)forward.y * forward.y
                + (double)forward.z * forward.z);

            return new Double3(forward.x / length * AircraftSpeedMetersPerSecond,
                forward.y / length * AircraftSpeedMetersPerSecond,
                forward.z / length * AircraftSpeedMetersPerSecond);
        }

        /// <summary>Returns body-local angular velocity at an SDK time.</summary>
        /// <param name="time">SDK time in seconds.</param>
        /// <returns>Angular velocity in radians per second.</returns>
        internal static Double3 AngularVelocity(double time)
        {
            const double interval = AngularVelocitySampleIntervalSeconds;
            Quaternion start = Rotation(time - interval * 0.5);
            Quaternion end = Rotation(time + interval * 0.5);

            // Compare local rotations to find body angular rates, including combined pitch, yaw and roll.
            Quaternion delta = Quaternion.Inverse(start) * end;
            double length = Math.Sqrt((double)delta.x * delta.x + (double)delta.y * delta.y + (double)delta.z * delta.z);

            if (length < 1e-10)
            {
                return default(Double3);
            }

            // Use atan2 so small rotations stay accurate even when float rounding makes w equal to one.
            double angle = 2 * Math.Atan2(length, delta.w);

            if (angle > Math.PI)
            {
                angle -= 2 * Math.PI;
            }

            double scale = angle / (length * interval);

            return new Double3(delta.x * scale, delta.y * scale, delta.z * scale);
        }

        /// <summary>Returns the fixed simulation-space offset for an aircraft stream.</summary>
        /// <param name="index">The aircraft stream index: reference, left or right.</param>
        /// <returns>The Cartesian offset in metres.</returns>
        internal static Double3 Offset(int index)
        {
            return index == ReferenceIndex ? default(Double3) : new Double3(
                index == LeftIndex ? -WingmanLateralOffsetMeters : WingmanLateralOffsetMeters,
                index == LeftIndex ? WingmanVerticalOffsetMeters : -WingmanVerticalOffsetMeters,
                WingmanForwardOffsetMeters);
        }
    }
}
