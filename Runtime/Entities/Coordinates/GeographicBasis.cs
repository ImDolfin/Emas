using System;
using UnityEngine;

namespace Emas
{
    // WGS84 tangent axes in ECEF. Local components are east/up/north to match Unity.
    internal readonly struct GeographicBasis
    {
        private readonly Double3 _east;
        private readonly Double3 _up;
        private readonly Double3 _north;

        internal GeographicBasis(GeoPosition position)
        {
            position.Validate();
            double latitude = position.LatitudeDegrees * AngleUnits.RadiansPerDegree;
            double longitude = position.LongitudeDegrees * AngleUnits.RadiansPerDegree;
            double sinLatitude = Math.Sin(latitude);
            double cosLatitude = Math.Cos(latitude);
            double sinLongitude = Math.Sin(longitude);
            double cosLongitude = Math.Cos(longitude);

            // Up points away from the local WGS84 surface. It does not point straight away from Earth's center.
            _east = new Double3(-sinLongitude, cosLongitude, 0);
            _up = new Double3(cosLatitude * cosLongitude, cosLatitude * sinLongitude, sinLatitude);
            _north = new Double3(-sinLatitude * cosLongitude, -sinLatitude * sinLongitude, cosLatitude);
        }

        internal Double3 ToLocal(Double3 displacement)
        {
            return new Double3(Dot(_east, displacement), Dot(_up, displacement), Dot(_north, displacement));
        }

        internal Double3 ToEarthCentered(Double3 displacement)
        {
            // Validate the final vector once instead of constructing five intermediate
            // Double3 values for every velocity, acceleration and angular-rate input.
            return new Double3(_east.X * displacement.X + _up.X * displacement.Y + _north.X * displacement.Z,
                _east.Y * displacement.X + _up.Y * displacement.Y + _north.Y * displacement.Z,
                _east.Z * displacement.X + _up.Z * displacement.Y + _north.Z * displacement.Z);
        }

        internal Double3 ToEarthCenteredPosition(double height)
        {
            // The stored axes retain all four latitude/longitude trigonometric values.
            // Preserve GeoPosition.ToEarthCentered's multiplication order and precision.
            double sin = _up.Z;
            double radius = GeoPosition.SemiMajorAxis / Math.Sqrt(1d - GeoPosition.EccentricitySquared * sin * sin);
            return new Double3((radius + height) * _north.Z * _east.Y,
                (radius + height) * _north.Z * -_east.X,
                (radius * (1d - GeoPosition.EccentricitySquared) + height) * sin);
        }

        internal Quaternion RotationFrom(GeoPosition position)
        {
            // Convert the other location's north/up directions to these local axes to account for Earth's curve.
            GeographicBasis other = new GeographicBasis(position);
            return RotationFrom(other);
        }

        internal Quaternion RotationFrom(in GeographicBasis other)
        {
            Double3 forward = ToLocal(other._north);
            Double3 up = ToLocal(other._up);
            return Quaternion.LookRotation(new Vector3((float)forward.X, (float)forward.Y, (float)forward.Z),
                new Vector3((float)up.X, (float)up.Y, (float)up.Z));
        }

        // Convert model forward/up into source body axes, rotate them into ECEF, then express them in local tangent axes.
        internal Quaternion ToLocalEarthCenteredRotation(Quaternion rotation, CoordinateSystem bodyAxes)
        {
            Double3 forward = ToLocal(SpatialMath.Rotate(rotation, bodyAxes.ToSource(new Double3(0, 0, 1))));
            Double3 up = ToLocal(SpatialMath.Rotate(rotation, bodyAxes.ToSource(new Double3(0, 1, 0))));
            return Quaternion.LookRotation(ToVector3(forward), ToVector3(up));
        }

        internal Quaternion ToEarthCenteredRotation(Quaternion localRotation, CoordinateSystem bodyAxes)
        {
            // Convert body forward/up back to ECEF axes to rebuild the body-to-ECEF rotation.
            Double3 forward = ToEarthCentered(SpatialMath.Rotate(localRotation, bodyAxes.ToUnity(new Double3(0, 0, 1))));
            Double3 up = ToEarthCentered(SpatialMath.Rotate(localRotation, bodyAxes.ToUnity(new Double3(0, 1, 0))));
            return Quaternion.LookRotation(ToVector3(forward), ToVector3(up));
        }

        private static Vector3 ToVector3(Double3 vector)
        {
            return new Vector3((float)vector.X, (float)vector.Y, (float)vector.Z);
        }

        private static double Dot(Double3 left, Double3 right)
        {
            return left.X * right.X + left.Y * right.Y + left.Z * right.Z;
        }
    }
}
