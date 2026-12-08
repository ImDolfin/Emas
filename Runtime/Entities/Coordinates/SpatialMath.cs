using System;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace Emas
{
    /// <summary>Validates and converts spatial values without retaining runtime state.</summary>
    internal static class SpatialMath
    {
        private const string RotationParameterName = "rotation";
        private const string AngularVelocityParameterName = "angularVelocity";

        /// <summary>Checks that all coordinates are finite.</summary>
        /// <param name="position">The coordinate to validate.</param>
        /// <param name="parameter">The caller's parameter name.</param>
        /// <exception cref="ArgumentOutOfRangeException">A coordinate is NaN or infinite.</exception>
        internal static void ValidatePosition(Double3 position, string parameter)
        {
            if (!IsFinite(position))
            {
                throw new ArgumentOutOfRangeException(parameter, "Spatial positions must be finite.");
            }
        }

        internal static Quaternion GeographicRotation(double yawDegrees, double pitchDegrees, double rollDegrees)
        {
            RequireFiniteAngle(yawDegrees, nameof(yawDegrees));
            RequireFiniteAngle(pitchDegrees, nameof(pitchDegrees));
            RequireFiniteAngle(rollDegrees, nameof(rollDegrees));

            // Yaw, pitch and roll use aircraft directions, regardless of the source quaternion axes.
            Quaternion yaw = Quaternion.AngleAxis((float)(yawDegrees % AngleUnits.FullTurnDegrees), Vector3.up);
            Quaternion pitch = Quaternion.AngleAxis(-(float)(pitchDegrees % AngleUnits.FullTurnDegrees), Vector3.right);
            Quaternion roll = Quaternion.AngleAxis(-(float)(rollDegrees % AngleUnits.FullTurnDegrees), Vector3.forward);
            return NormalizeRotation(yaw * pitch * roll, RotationParameterName);
        }

        /// <summary>Checks an ordered finite double without converting it to its bit representation.</summary>
        /// <param name="value">The value to check.</param>
        /// <returns>False for NaN and either infinity; true for every finite double.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static bool IsFinite(double value)
        {
            // Ordered comparisons reject NaN and both infinities without Mono's bit-conversion helpers.
            return value > double.NegativeInfinity && value < double.PositiveInfinity;
        }

        /// <summary>Checks that all float vector coordinates are finite.</summary>
        /// <param name="value">The vector to check.</param>
        /// <returns>True when all three coordinates are finite.</returns>
        internal static bool IsFinite(Vector3 value)
        {
            return IsFinite(value.x) && IsFinite(value.y) && IsFinite(value.z);
        }

        /// <summary>Checks that all double vector coordinates are finite.</summary>
        /// <param name="value">The vector to check, including deserialized input.</param>
        /// <returns>True when all three coordinates are finite.</returns>
        internal static bool IsFinite(Double3 value)
        {
            return IsFinite(value.X) && IsFinite(value.Y) && IsFinite(value.Z);
        }

        internal static Quaternion NormalizeRotation(Quaternion value, string paramName)
        {
            if (!IsFinite(value.x) || !IsFinite(value.y) || !IsFinite(value.z) || !IsFinite(value.w))
            {
                throw new ArgumentOutOfRangeException(paramName, "A rotation must have finite components.");
            }

            // Squaring float components in doubles avoids overflow when a valid quaternion has a large finite scale.
            double x = value.x;
            double y = value.y;
            double z = value.z;
            double w = value.w;
            double length = Math.Sqrt(x * x + y * y + z * z + w * w);
            if (length == 0d)
            {
                throw new ArgumentOutOfRangeException(paramName, "A rotation must have nonzero length.");
            }

            return new Quaternion((float)(x / length), (float)(y / length), (float)(z / length), (float)(w / length));
        }

        internal static Double3 Rotate(Quaternion normalizedRotation, Double3 vector)
        {
            double x = normalizedRotation.x;
            double y = normalizedRotation.y;
            double z = normalizedRotation.z;
            double w = normalizedRotation.w;
            double xx = x * x;
            double yy = y * y;
            double zz = z * z;
            double ww = w * w;
            double xy = x * y;
            double xz = x * z;
            double yz = y * z;
            double xw = x * w;
            double yw = y * w;
            double zw = z * w;
            double squaredLength = xx + yy + zz + ww;

            // A normalized Unity quaternion still has float rounding error. Dividing by
            // its double-precision norm avoids introducing scale error into large offsets.
            return new Double3(
                ((xx + ww - yy - zz) / squaredLength) * vector.X
                    + (2d * (xy - zw) / squaredLength) * vector.Y
                    + (2d * (xz + yw) / squaredLength) * vector.Z,
                (2d * (xy + zw) / squaredLength) * vector.X
                    + ((yy + ww - xx - zz) / squaredLength) * vector.Y
                    + (2d * (yz - xw) / squaredLength) * vector.Z,
                (2d * (xz - yw) / squaredLength) * vector.X
                    + (2d * (yz + xw) / squaredLength) * vector.Y
                    + ((zz + ww - xx - yy) / squaredLength) * vector.Z);
        }

        internal static Quaternion AngularDisplacement(Double3 angularVelocity, double seconds)
        {
            return AngularDisplacement(angularVelocity.X, angularVelocity.Y, angularVelocity.Z, seconds);
        }

        /// <summary>Integrates a finite angular-rate vector without constructing temporary validated vectors.</summary>
        /// <param name="x">The X rate in radians per second.</param>
        /// <param name="y">The Y rate in radians per second.</param>
        /// <param name="z">The Z rate in radians per second.</param>
        /// <param name="seconds">The integration interval in seconds.</param>
        /// <returns>The equivalent axis-angle quaternion.</returns>
        /// <exception cref="ArgumentOutOfRangeException">The angular displacement is not finite.</exception>
        internal static Quaternion AngularDisplacement(double x, double y, double z, double seconds)
        {
            double largest = Math.Max(Math.Abs(x), Math.Max(Math.Abs(y), Math.Abs(z)));
            if (largest == 0 || seconds == 0)
            {
                return Quaternion.identity;
            }

            // Scaling before taking the norm avoids squaring extreme but finite SDK rates.
            double scaledX = x / largest;
            double scaledY = y / largest;
            double scaledZ = z / largest;
            double length = Math.Sqrt(scaledX * scaledX + scaledY * scaledY + scaledZ * scaledZ);
            double radians = largest * seconds * length;
            if (!IsFinite(radians))
            {
                throw new ArgumentOutOfRangeException(AngularVelocityParameterName, "The angular displacement must be finite.");
            }

            Vector3 axis = new Vector3((float)(scaledX / length), (float)(scaledY / length), (float)(scaledZ / length));
            return Quaternion.AngleAxis(
                (float)((radians % AngleUnits.FullTurnRadians) * AngleUnits.HalfTurnDegrees / Math.PI), axis);
        }

        internal static Double3 RotationRate(Quaternion before, Quaternion after, double seconds)
        {
            // Find the shortest rotation change in world axes before dividing by elapsed time.
            Quaternion arc = NormalizeRotation(after * Quaternion.Inverse(before), nameof(after));
            if (arc.w < 0)
            {
                arc = new Quaternion(-arc.x, -arc.y, -arc.z, -arc.w);
            }

            double length = Math.Sqrt((double)arc.x * arc.x + (double)arc.y * arc.y + (double)arc.z * arc.z);
            return length > 0 ? new Double3(arc.x, arc.y, arc.z) * (2d * Math.Atan2(length, arc.w) / (length * seconds))
                : default(Double3);
        }

        internal static bool TryToVector3(Double3 value, out Vector3 result)
        {
            if (!IsFinite(value)
                || Math.Abs(value.X) > float.MaxValue
                || Math.Abs(value.Y) > float.MaxValue
                || Math.Abs(value.Z) > float.MaxValue)
            {
                result = default;
                return false;
            }

            result = new Vector3((float)value.X, (float)value.Y, (float)value.Z);
            return true;
        }

        private static void RequireFiniteAngle(double value, string parameter)
        {
            if (!IsFinite(value))
            {
                throw new ArgumentOutOfRangeException(parameter, "An angle must be finite and expressed in degrees.");
            }
        }
    }
}
