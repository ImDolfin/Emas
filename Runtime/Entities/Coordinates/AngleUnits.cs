using System;

namespace Emas
{
    /// <summary>Defines angular units shared by coordinate conversions.</summary>
    internal static class AngleUnits
    {
        /// <summary>A half-turn expressed in degrees.</summary>
        internal const double HalfTurnDegrees = 180d;

        /// <summary>A full turn expressed in degrees.</summary>
        internal const double FullTurnDegrees = 2d * HalfTurnDegrees;

        /// <summary>A full turn expressed in radians.</summary>
        internal const double FullTurnRadians = 2d * Math.PI;

        /// <summary>The radians corresponding to one degree.</summary>
        internal const double RadiansPerDegree = Math.PI / HalfTurnDegrees;
    }
}
