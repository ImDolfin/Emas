using System;
using System.Globalization;
using UnityEngine;

namespace Emas
{
    /// <summary>A WGS84 latitude, longitude and ellipsoidal height, stored in double precision.</summary>
    /// <remarks>
    /// Height is measured above the WGS84 ellipsoid, not mean sea level. The default value is 0 degrees, 0 degrees, 0 metres.
    /// </remarks>
    [Serializable]
    public struct GeoPosition
    {
        /// <summary>The WGS84 equatorial radius in metres.</summary>
        internal const double SemiMajorAxis = 6378137.0;

        /// <summary>The squared first eccentricity of the WGS84 ellipsoid.</summary>
        internal const double EccentricitySquared = Flattening * (2.0 - Flattening);

        private const double Flattening = 1.0 / 298.257223563;
        private const double MaximumLatitudeDegrees = AngleUnits.HalfTurnDegrees / 2d;
        private const double MaximumLongitudeDegrees = AngleUnits.HalfTurnDegrees;
        private const int MaximumLatitudeIterations = 32;
        private const double LatitudeConvergenceRadians = 1e-15;
        private const string DisplayFormat = "({0:R} deg, {1:R} deg, {2:R} m)";

        [Tooltip("WGS84 latitude in degrees north, from -90 to 90.")]
        [SerializeField]
        private double _latitudeDegrees;

        [Tooltip("WGS84 longitude in degrees east, from -180 to 180.")]
        [SerializeField]
        private double _longitudeDegrees;

        [Tooltip("Height above the WGS84 ellipsoid in metres. Convert mean-sea-level altitude before supplying it.")]
        [SerializeField]
        private double _heightMeters;

        /// <summary>Gets latitude in degrees north.</summary>
        /// <value>The geodetic latitude from -90 degrees at the south pole to 90 degrees at the north pole.</value>
        public double LatitudeDegrees => _latitudeDegrees;

        /// <summary>Gets longitude in degrees east.</summary>
        /// <value>The longitude in [-180, 180] degrees relative to the prime meridian.</value>
        public double LongitudeDegrees => _longitudeDegrees;

        /// <summary>Gets height above the WGS84 ellipsoid in metres.</summary>
        /// <value>The finite ellipsoidal height; negative values lie below the ellipsoid.</value>
        public double HeightMeters => _heightMeters;

        /// <summary>Creates a WGS84 position in degrees and ellipsoidal metres.</summary>
        /// <param name="latitudeDegrees">Latitude in [-90, 90], positive north.</param>
        /// <param name="longitudeDegrees">Longitude in [-180, 180], positive east.</param>
        /// <param name="heightMeters">Finite height above the WGS84 ellipsoid; negative heights are permitted.</param>
        /// <exception cref="ArgumentOutOfRangeException">
        /// Latitude is outside [-90, 90], longitude outside [-180, 180], or a value is not finite.
        /// </exception>
        public GeoPosition(double latitudeDegrees, double longitudeDegrees, double heightMeters)
        {
            Validate(latitudeDegrees, longitudeDegrees, heightMeters);
            _latitudeDegrees = latitudeDegrees;
            _longitudeDegrees = longitudeDegrees;
            _heightMeters = heightMeters;
        }

        /// <summary>Converts to Earth-centered, Earth-fixed XYZ metres without a local origin.</summary>
        /// <returns>
        /// ECEF metres: X through the equator at longitude zero, Y through 90 degrees east, Z through the north pole.
        /// </returns>
        /// <exception cref="ArgumentOutOfRangeException">
        /// Serialized coordinates are invalid or the result overflows double range.
        /// </exception>
        public Double3 ToEarthCentered()
        {
            Validate(_latitudeDegrees, _longitudeDegrees, _heightMeters);
            double latitude = _latitudeDegrees * AngleUnits.RadiansPerDegree;
            double longitude = _longitudeDegrees * AngleUnits.RadiansPerDegree;
            double sin = Math.Sin(latitude);
            double cos = Math.Cos(latitude);
            // Adjust the Earth radius for the flattening of the WGS84 Earth model at this latitude.
            double radius = SemiMajorAxis / Math.Sqrt(1.0 - EccentricitySquared * sin * sin);
            return new Double3((radius + _heightMeters) * cos * Math.Cos(longitude),
                (radius + _heightMeters) * cos * Math.Sin(longitude),
                (radius * (1.0 - EccentricitySquared) + _heightMeters) * sin);
        }

        /// <summary>
        /// Rotates an east/north/up vector into ECEF XYZ at this WGS84 tangent origin without adding a position offset.
        /// </summary>
        /// <param name="eastNorthUp">
        /// X east, Y north, Z up; units are preserved, including velocity and linear acceleration.
        /// </param>
        /// <returns>The same vector expressed in ECEF XYZ axes, without the origin's position added.</returns>
        /// <remarks>Uses geodetic latitude and longitude. Height does not affect vector rotation.</remarks>
        /// <exception cref="ArgumentOutOfRangeException">
        /// The origin or vector is invalid, or the rotated vector overflows.
        /// </exception>
        public Double3 ToEarthCenteredVector(Double3 eastNorthUp)
        {
            SpatialMath.ValidatePosition(eastNorthUp, nameof(eastNorthUp));
            GeographicBasis basis = new GeographicBasis(this);
            // Internal axes are east/up/north. The public SDK input uses east/north/up (ENU).
            return basis.ToEarthCentered(new Double3(eastNorthUp.X, eastNorthUp.Z, eastNorthUp.Y));
        }

        /// <summary>Converts Earth-centered, Earth-fixed XYZ metres into a WGS84 position.</summary>
        /// <param name="position">Finite ECEF XYZ metres, excluding Earth's center.</param>
        /// <returns>Latitude, longitude and ellipsoidal height of the supplied point.</returns>
        /// <remarks>At an exact pole with X = Y = 0, longitude is defined as zero.</remarks>
        /// <exception cref="ArgumentOutOfRangeException">
        /// The position is not finite, is Earth's center, or exceeds representable geographic values.
        /// </exception>
        public static GeoPosition FromEarthCentered(Double3 position)
        {
            SpatialMath.ValidatePosition(position, nameof(position));
            if (position == default(Double3))
            {
                throw new ArgumentOutOfRangeException(nameof(position), "Earth's center has no geographic reference direction.");
            }

            // Start with an approximate latitude that accounts for Earth being flatter at the poles.
            double horizontal = Double3.Distance(new Double3(position.X, position.Y, 0), default(Double3));
            double latitude = Math.Atan2(position.Z, horizontal * (1.0 - EccentricitySquared));
            // Improve the latitude estimate until it stops changing or reaches the loop limit.
            for (int iteration = 0; iteration < MaximumLatitudeIterations; iteration++)
            {
                double sin = Math.Sin(latitude);
                double radius = SemiMajorAxis / Math.Sqrt(1.0 - EccentricitySquared * sin * sin);
                double next = Math.Atan2(position.Z + EccentricitySquared * radius * sin, horizontal);
                double change = Math.Abs(next - latitude);
                latitude = next;
                if (change < LatitudeConvergenceRadians)
                {
                    break;
                }
            }

            double sinLatitude = Math.Sin(latitude);
            // Measure height along the local up direction to avoid dividing by zero at the poles.
            double height = horizontal * Math.Cos(latitude) + position.Z * sinLatitude
                - SemiMajorAxis * Math.Sqrt(1.0 - EccentricitySquared * sinLatitude * sinLatitude);
            return new GeoPosition(latitude / AngleUnits.RadiansPerDegree,
                Math.Atan2(position.Y, position.X) / AngleUnits.RadiansPerDegree, height);
        }

        /// <summary>Formats latitude, longitude and ellipsoidal height using invariant culture.</summary>
        /// <returns>A parenthesized latitude, longitude, and height triple with degree and metre units.</returns>
        public override string ToString()
        {
            return string.Format(CultureInfo.InvariantCulture, DisplayFormat,
                _latitudeDegrees, _longitudeDegrees, _heightMeters);
        }

        internal void Validate()
        {
            Validate(_latitudeDegrees, _longitudeDegrees, _heightMeters);
        }

        private static void Validate(double latitudeDegrees, double longitudeDegrees, double heightMeters)
        {
            if (!SpatialMath.IsFinite(latitudeDegrees)
                || latitudeDegrees < -MaximumLatitudeDegrees || latitudeDegrees > MaximumLatitudeDegrees)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(latitudeDegrees), "WGS84 latitude must be finite and between -90 and 90 degrees.");
            }
            if (!SpatialMath.IsFinite(longitudeDegrees)
                || longitudeDegrees < -MaximumLongitudeDegrees || longitudeDegrees > MaximumLongitudeDegrees)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(longitudeDegrees), "WGS84 longitude must be finite and between -180 and 180 degrees.");
            }
            if (!SpatialMath.IsFinite(heightMeters))
            {
                throw new ArgumentOutOfRangeException(nameof(heightMeters), "WGS84 ellipsoidal height must be finite.");
            }
        }
    }
}
