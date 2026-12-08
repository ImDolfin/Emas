using System;
using UnityEngine;

namespace Emas.AircraftFormation
{
    /// <summary>Defines the shared flight path and fixed formation offsets for the sample.</summary>
    internal static class FlightMotion
    {
        /// <summary>Returns the aircraft attitude at an SDK time.</summary>
        /// <param name="time">SDK time in seconds.</param>
        /// <returns>The body-to-simulation orientation in Unity axes.</returns>
        internal static Quaternion Rotation(double time)
        {
            // Use different wave speeds to combine maneuvers while keeping each angle within its limit.
            float yaw = (float)(22 * Math.Sin(0.31 * time) + 6 * Math.Sin(0.79 * time));
            float pitch = (float)(12 * Math.Sin(0.43 * time) + 3 * Math.Sin(1.1 * time));
            float bank = (float)(30 * Math.Sin(0.57 * time) + 8 * Math.Sin(1.3 * time));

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

            return new Double3(forward.x / length * 343, forward.y / length * 343, forward.z / length * 343);
        }

        /// <summary>Returns body-local angular velocity at an SDK time.</summary>
        /// <param name="time">SDK time in seconds.</param>
        /// <returns>Angular velocity in radians per second.</returns>
        internal static Double3 AngularVelocity(double time)
        {
            const double interval = 0.002;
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
            return index == 0 ? default(Double3) : new Double3(index == 1 ? -70 : 70, index == 1 ? 20 : -20, 350);
        }
    }
}
