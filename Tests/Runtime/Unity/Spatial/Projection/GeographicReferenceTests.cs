using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Verifies projections around a moving WGS84 tangent frame.</summary>
    public sealed class GeographicReferenceTests
    {
        /// <summary>Moving a geographic origin updates the tangent axes used for a fixed point.</summary>
        [Test]
        public void ReferenceMovement_RebuildsTangentAxes()
        {
            // Arrange
            ReferenceFrame frame = CreateFrame(new GeoPosition(0, 0, 0));
            Double3 stationary = new GeoPosition(0, 0, 10).ToEarthCentered();

            // Act
            frame.GeographicPosition = new GeoPosition(0, 90, 0);
            ProjectionTestValues.Manual(frame).TryToUnityPosition(stationary, out Vector3 position);

            // Assert
            Assert.That(Vector3.Distance(position, new Vector3(-6378147, -6378137, 0)), Is.LessThan(1));
        }

        /// <summary>Nearby points across the date line project to their short eastward separation.</summary>
        [Test]
        public void GeographicProjection_PreservesNearbyDistanceAcrossDateLine()
        {
            // Arrange
            ReferenceFrame frame = CreateFrame(new GeoPosition(0, 179.9999, 0));
            GeoPosition across = new GeoPosition(0, -179.9999, 0);

            // Act
            ProjectionTestValues.Manual(frame).TryToUnityPosition(across, out Vector3 projected);

            // Assert
            Assert.That(projected.x, Is.EqualTo(22.263898).Within(0.0001));
        }

        /// <summary>Small displacements near a pole round-trip through WGS84 and rotated Unity placement.</summary>
        [Test]
        public void GeographicProjection_RoundTripsNearPole()
        {
            // Arrange
            ReferenceFrame frame = CreateFrame(new GeoPosition(89.9999, 40, 1000));
            frame.UnityPosition = new Vector3(5, 6, 7);
            frame.UnityRotation = Quaternion.AngleAxis(90, Vector3.up);
            Vector3 expected = new Vector3(25.25f, 6.125f, 4.5f);
            LocalProjection projection = ProjectionTestValues.Manual(frame);
            GeoPosition source = projection.ToGeographicPosition(expected);

            // Act
            projection.TryToUnityPosition(source, out Vector3 actual);

            // Assert
            Assert.That(Vector3.Distance(actual, expected), Is.LessThan(0.00001f));
        }

        /// <summary>Attitude projection uses the entity's own tangent plane when its location is supplied.</summary>
        [Test]
        public void AttitudeProjection_UsesEntityLocation()
        {
            // Arrange
            ReferenceFrame frame = CreateFrame(new GeoPosition(0, 0, 0));
            frame.Coordinates = CoordinateSystem.NorthEastDown;
            frame.UnityRotation = Quaternion.AngleAxis(25, Vector3.forward);
            GeoPosition east = new GeoPosition(0, 90, 0);
            Quaternion attitude = Quaternion.AngleAxis(90, Vector3.forward);
            Quaternion expected = frame.UnityRotation * Quaternion.AngleAxis(-90, Vector3.forward)
                * Quaternion.AngleAxis(90, Vector3.up);

            // Act
            Quaternion projected = ProjectionTestValues.Manual(frame).ToUnityRotation(attitude, east);

            // Assert
            Assert.That(Quaternion.Angle(projected, expected), Is.LessThan(0.05f));
        }

        /// <summary>A right-handed ECEF body convention maps a level north pose into Unity's forward axis.</summary>
        [Test]
        public void EarthCenteredAttitude_UsesSuppliedBodyAxes()
        {
            // Arrange. At latitude and longitude zero, a level north FRD attitude maps body X to ECEF Z.
            ReferenceFrame frame = CreateFrame(new GeoPosition(0, 0, 0));
            var forwardLeftUp = new CoordinateSystem(Axis.NegativeY, Axis.PositiveZ, Axis.PositiveX);
            Quaternion north = Quaternion.AngleAxis(-90, Vector3.up);
            Quaternion attitude = north * Quaternion.AngleAxis(180, Vector3.right);

            // Act
            Quaternion projected = ProjectionTestValues.Manual(frame).ToUnityEarthCenteredRotation(attitude, forwardLeftUp);

            // Assert
            Assert.That(Quaternion.Angle(projected, Quaternion.identity), Is.LessThan(0.05f));
        }

        /// <summary>Moving a frame with a followed ECEF attitude keeps reference and Unity alignment consistent.</summary>
        [Test]
        public void EarthCenteredReference_KeepsAttitudeWhenOriginMoves()
        {
            // Arrange
            ReferenceFrame frame = CreateFrame(new GeoPosition(0, 0, 0));
            frame.Coordinates = CoordinateSystem.NorthEastDown;
            frame.UnityRotation = Quaternion.Euler(10, 20, 30);
            Quaternion banked = Quaternion.AngleAxis(-90, Vector3.up) * Quaternion.AngleAxis(30, Vector3.right);
            frame.SetEarthCenteredRotation(banked);
            frame.FollowRotation = true;

            // Act
            frame.GeographicPosition = new GeoPosition(0, 90, 0);
            Quaternion projected = ProjectionTestValues.Manual(frame)
                .ToUnityEarthCenteredRotation(banked, CoordinateSystem.NorthEastDown);

            // Assert
            Assert.That(Quaternion.Angle(projected, frame.UnityRotation), Is.LessThan(0.05f));
        }

        /// <summary>ECEF attitude input rejects a left-handed body convention.</summary>
        [Test]
        public void EarthCenteredAttitude_RejectsLeftHandedBodyAxes()
        {
            // Arrange
            ReferenceFrame frame = CreateFrame(new GeoPosition(0, 0, 0));

            // Act
            TestDelegate edit = () => frame.SetEarthCenteredRotation(Quaternion.identity, CoordinateSystem.Unity);

            // Assert
            Assert.That(edit, Throws.ArgumentException);
        }

        private static ReferenceFrame CreateFrame(GeoPosition origin)
        {
            return new ReferenceFrame
            {
                Space = ReferenceSpace.Geographic,
                GeographicPosition = origin,
                FollowRotation = false
            };
        }
    }
}
