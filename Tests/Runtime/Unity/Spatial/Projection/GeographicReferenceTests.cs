using System;
using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Verifies projection around a moving WGS84 tangent frame through public conversion APIs.</summary>
    public sealed class GeographicReferenceTests
    {
        /// <summary>
        /// Moving the geographic reference rotates north/up with its location instead of retaining a static tangent frame.
        /// </summary>
        [Test]
        public void ReferenceMovement_RebuildsTangentAxesAcrossTheGlobe()
        {
            // Arrange
            ReferenceFrame frame = new ReferenceFrame
            {
                Space = ReferenceSpace.Geographic,
                GeographicPosition = new GeoPosition(0, 0, 0),
                FollowRotation = false
            };
            Double3 stationary = new GeoPosition(0, 0, 10).ToEarthCentered();

            // Act and assert. Check the original tangent axes.
            Assert.That(ProjectionTestValues.Manual(frame).TryToUnityPosition(stationary, out Vector3 local), Is.True);
            Assert.That(Vector3.Distance(local, new Vector3(0, 10, 0)), Is.LessThan(0.0001f));

            // Act and assert. Move the reference around Earth while keeping the observed ECEF point still.
            frame.GeographicPosition = new GeoPosition(0, 90, 0);
            Assert.That(ProjectionTestValues.Manual(frame).TryToUnityPosition(stationary, out local), Is.True);
            Assert.That(Vector3.Distance(local, new Vector3(-6378147, -6378137, 0)), Is.LessThan(1));
            Assert.That(ProjectionTestValues.Manual(frame).TryToUnityPosition(new GeoPosition(0, 90, 10), out local), Is.True);
            Assert.That(Vector3.Distance(local, new Vector3(0, 10, 0)), Is.LessThan(0.0001f));

            // Act and assert. Points just across the date line must still be close together.
            frame.GeographicPosition = new GeoPosition(0, 179.9999, 0);
            GeoPosition acrossDateLine = new GeoPosition(0, -179.9999, 0);
            Assert.That(ProjectionTestValues.Manual(frame).TryToUnityPosition(acrossDateLine, out local), Is.True);
            Assert.That(local.x, Is.EqualTo(22.263898).Within(0.0001));
            Assert.That(Math.Abs(local.y), Is.LessThan(0.0001));
            Assert.That(
                Double3.Distance(
                    ProjectionTestValues.Manual(frame).ToGeographicPosition(local).ToEarthCentered(),
                    acrossDateLine.ToEarthCentered()),
                Is.LessThan(0.00001));
        }

        /// <summary>
        /// Geographic projection preserves small displacements, placement, inverse conversion and distance limits.
        /// </summary>
        [Test]
        public void PlacementAndRange_PreserveDoublePrecisionAndRoundTripNearAPole()
        {
            // Arrange
            ReferenceFrame frame = new ReferenceFrame
            {
                Space = ReferenceSpace.Geographic,
                GeographicPosition = new GeoPosition(89.9999, 40, 1000),
                UnityPosition = new Vector3(5, 6, 7),
                UnityRotation = Quaternion.AngleAxis(90, Vector3.up),
                MaxDistance = 30
            };
            Vector3 expected = new Vector3(25.25f, 6.125f, 4.5f);

            // Act
            Double3 earthCentered = ProjectionTestValues.Manual(frame).ToSimulationPosition(expected);

            // Act and assert. Round-trip ECEF and geographic positions and check the range.
            Assert.That(ProjectionTestValues.Manual(frame).TryToUnityPosition(earthCentered, out Vector3 actual), Is.True);
            Assert.That(Vector3.Distance(actual, expected), Is.LessThan(0.00001f));
            GeoPosition geographic = ProjectionTestValues.Manual(frame).ToGeographicPosition(expected);
            Assert.That(ProjectionTestValues.Manual(frame).TryToUnityPosition(geographic, out actual), Is.True);
            Assert.That(Vector3.Distance(actual, expected), Is.LessThan(0.00001f));
            Assert.That(
                ProjectionTestValues.Manual(frame).DistanceTo(earthCentered),
                Is.EqualTo(Vector3.Distance(expected, frame.UnityPosition)).Within(0.00001));
            Assert.That(
                ProjectionTestValues.Manual(frame).TryToUnityPosition(frame.Position + new Double3(31, 0, 0), out actual),
                Is.False);
            Assert.That(frame.GeographicPosition.HeightMeters, Is.EqualTo(1000).Within(1e-7));
        }

        /// <summary>
        /// Attitudes use each entity's tangent plane, selected axes and the optional reference attitude cancellation.
        /// </summary>
        [Test]
        public void Attitudes_AccountForEntityLocationAndFollowOrientation()
        {
            // Arrange
            ReferenceFrame frame = new ReferenceFrame
            {
                Space = ReferenceSpace.Geographic,
                GeographicPosition = new GeoPosition(0, 0, 0),
                Coordinates = CoordinateSystem.NorthEastDown,
                Rotation = Quaternion.AngleAxis(90, Vector3.forward),
                UnityRotation = Quaternion.AngleAxis(25, Vector3.forward),
                FollowRotation = false
            };
            GeoPosition east = new GeoPosition(0, 90, 0);
            Quaternion attitude = Quaternion.AngleAxis(90, Vector3.forward);
            Quaternion expected = frame.UnityRotation * Quaternion.AngleAxis(-90, Vector3.forward)
                * Quaternion.AngleAxis(90, Vector3.up);

            // Act and assert. Convert attitude at the object's location.
            Assert.That(
                Quaternion.Angle(ProjectionTestValues.Manual(frame).ToUnityRotation(attitude, east), expected),
                Is.LessThan(0.05f));
            Assert.That(
                Quaternion.Angle(ProjectionTestValues.Manual(frame).ToSimulationRotation(expected, east), attitude),
                Is.LessThan(0.05f));

            // Act and assert. Check rotation at the object's location first, then turn on reference rotation cancellation.
            frame.FollowRotation = true;
            Assert.That(
                Quaternion.Angle(
                    ProjectionTestValues.Manual(frame).ToUnityRotation(attitude, frame.GeographicPosition),
                    frame.UnityRotation),
                Is.LessThan(0.05f));
            Quaternion projected = ProjectionTestValues.Manual(frame).ToUnityRotation(attitude, east);
            Assert.That(
                Quaternion.Angle(ProjectionTestValues.Manual(frame).ToSimulationRotation(projected, east), attitude),
                Is.LessThan(0.05f));
            Assert.That(
                Quaternion.Angle(ProjectionTestValues.Manual(frame).ToUnityRotation(attitude), frame.UnityRotation),
                Is.LessThan(0.05f));
            Assert.That(
                Quaternion.Angle(ProjectionTestValues.Manual(frame).ToSimulationRotation(frame.UnityRotation), attitude),
                Is.LessThan(0.05f));

            // Act and assert. Aircraft yaw, pitch and roll must keep the same meaning with any source-axis setting.
            frame.UnityRotation = Quaternion.identity;
            frame.SetGeographicRotation(90, 30, 90);
            Assert.That(frame.RotationSpace, Is.EqualTo(RotationSpace.Geographic));
            Assert.That(
                ProjectionTestValues.Manual(frame).TryToUnityPosition(new GeoPosition(0, 0, 10), out Vector3 banked),
                Is.True);
            Assert.That(Vector3.Distance(banked, new Vector3(-8.660254f, 0, 5)), Is.LessThan(0.0001f));

            // Act and assert. Reject invalid angles and keep the last valid rotation.
            Quaternion retained = frame.Rotation;
            Assert.Throws<ArgumentOutOfRangeException>(() => frame.SetGeographicRotation(double.PositiveInfinity, 0, 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => frame.SetGeographicRotation(0, 0, double.NegativeInfinity));
            Assert.That(frame.RotationSpace, Is.EqualTo(RotationSpace.Geographic));
            Assert.That(Quaternion.Angle(frame.Rotation, retained), Is.LessThan(0.05f));
        }

        /// <summary>
        /// ECEF attitudes honor source body axes and round-trip through scene alignment and reference following.
        /// </summary>
        [Test]
        public void EarthCenteredAttitudes_ConvertBodyFramesAndManualReference()
        {
            // Arrange
            ReferenceFrame frame = new ReferenceFrame
            {
                Space = ReferenceSpace.Geographic,
                Position = new Double3(6378137, 0, 0),
                Coordinates = CoordinateSystem.NorthEastDown,
                FollowRotation = false
            };
            // At lat/lon zero, level north maps FRD body X to ECEF Z, Y to Y, and Z to -X.
            Quaternion north = Quaternion.AngleAxis(-90, Vector3.up);

            // Act and assert. Convert attitudes from each body-axis convention.
            Assert.That(
                Quaternion.Angle(
                    ProjectionTestValues.Manual(frame).ToUnityEarthCenteredRotation(north, CoordinateSystem.NorthEastDown),
                    Quaternion.identity),
                Is.LessThan(0.05f));
            Quaternion enuBody = Quaternion.AngleAxis(120, Vector3.one.normalized);
            Assert.That(
                Quaternion.Angle(
                    ProjectionTestValues.Manual(frame).ToUnityEarthCenteredRotation(enuBody, CoordinateSystem.EastNorthUp),
                    Quaternion.identity),
                Is.LessThan(0.05f));
            CoordinateSystem forwardLeftUp = new CoordinateSystem(Axis.NegativeY, Axis.PositiveZ, Axis.PositiveX);
            Quaternion fluBody = north * Quaternion.AngleAxis(180, Vector3.right);
            Assert.That(
                Quaternion.Angle(
                    ProjectionTestValues.Manual(frame).ToUnityEarthCenteredRotation(fluBody, forwardLeftUp),
                    Quaternion.identity),
                Is.LessThan(0.05f));
            Assert.That(
                Quaternion.Angle(
                    ProjectionTestValues.Manual(frame).ToEarthCenteredRotation(Quaternion.identity, forwardLeftUp),
                    fluBody),
                Is.LessThan(0.05f));

            // Act and assert. Combine bank and scene rotation, then use that rotation for the reference too.
            frame.UnityRotation = Quaternion.Euler(10, 20, 30);
            Quaternion banked = north * Quaternion.AngleAxis(30, Vector3.right);
            Quaternion expected = frame.UnityRotation * Quaternion.AngleAxis(-30, Vector3.forward);
            Assert.That(
                Quaternion.Angle(
                    ProjectionTestValues.Manual(frame).ToUnityEarthCenteredRotation(banked, CoordinateSystem.NorthEastDown),
                    expected),
                Is.LessThan(0.05f));
            Assert.That(
                Quaternion.Angle(
                    ProjectionTestValues.Manual(frame).ToEarthCenteredRotation(expected, CoordinateSystem.NorthEastDown),
                    banked),
                Is.LessThan(0.05f));

            // Act and assert. Use the banked ECEF attitude as the reference.
            frame.SetEarthCenteredRotation(banked);
            frame.FollowRotation = true;
            Assert.That(frame.RotationSpace, Is.EqualTo(RotationSpace.EarthCentered));
            Assert.That(Quaternion.Angle(frame.Rotation, banked), Is.LessThan(0.05f));
            Assert.That(
                Quaternion.Angle(
                    ProjectionTestValues.Manual(frame).ToUnityEarthCenteredRotation(banked, CoordinateSystem.NorthEastDown),
                    frame.UnityRotation),
                Is.LessThan(0.05f));

            // Act and assert. Move the reference and check that its ECEF attitude stays fixed.
            frame.GeographicPosition = new GeoPosition(0, 90, 0);
            Assert.That(
                Quaternion.Angle(
                    ProjectionTestValues.Manual(frame).ToUnityEarthCenteredRotation(banked, CoordinateSystem.NorthEastDown),
                    frame.UnityRotation),
                Is.LessThan(0.05f));
            Assert.That(
                Quaternion.Angle(
                    ProjectionTestValues.Manual(frame).ToEarthCenteredRotation(
                        frame.UnityRotation,
                        CoordinateSystem.NorthEastDown),
                    banked),
                Is.LessThan(0.05f));

            // Act and assert. Assign a source-space rotation.
            frame.Rotation = Quaternion.identity;
            Assert.That(frame.RotationSpace, Is.EqualTo(RotationSpace.Source));
        }

        /// <summary>Invalid ECEF body conventions fail without replacing a usable reference attitude.</summary>
        [Test]
        public void EarthCenteredAttitudes_RejectInvalidBodyAxesAndRequireGeographicSpace()
        {
            // Arrange
            ReferenceFrame frame = new ReferenceFrame();

            // Act and assert. Reject geographic attitudes in source space.
            Assert.Throws<InvalidOperationException>(() => frame.SetGeographicRotation(0, 0, 0));
            Assert.Throws<InvalidOperationException>(() => frame.SetEarthCenteredRotation(Quaternion.identity));

            // Arrange. Configure a valid ECEF attitude before trying invalid inputs.
            frame.Space = ReferenceSpace.Geographic;
            frame.GeographicPosition = new GeoPosition(0, 0, 0);
            Quaternion north = Quaternion.AngleAxis(-90, Vector3.up);
            frame.SetEarthCenteredRotation(north);

            // Act and assert. Reject invalid axes and angles and keep the valid attitude.
            Assert.Throws<ArgumentException>(() => frame.SetEarthCenteredRotation(Quaternion.identity, CoordinateSystem.Unity));
            Assert.Throws<ArgumentException>(
                () => ProjectionTestValues.Manual(frame).ToUnityEarthCenteredRotation(north, default(CoordinateSystem)));
            Assert.Throws<ArgumentException>(
                () => ProjectionTestValues.Manual(frame).ToEarthCenteredRotation(Quaternion.identity, CoordinateSystem.Unity));
            Assert.Throws<ArgumentOutOfRangeException>(() => frame.SetEarthCenteredRotation(new Quaternion(0, 0, float.NaN, 1)));
            Assert.That(frame.RotationSpace, Is.EqualTo(RotationSpace.EarthCentered));
            Assert.That(
                Quaternion.Angle(
                    ProjectionTestValues.Manual(frame).ToUnityEarthCenteredRotation(north, CoordinateSystem.NorthEastDown),
                    Quaternion.identity),
                Is.LessThan(0.05f));
        }

        /// <summary>
        /// Uninitialized and invalid geographic references cannot project entities or silently replace valid settings.
        /// </summary>
        [Test]
        public void GeographicValidation_WaitsForPositionAndRejectsInvalidConfiguration()
        {
            // Arrange
            ReferenceFrame frame = new ReferenceFrame();

            // Act and assert. Reject geographic operations in source space.
            Assert.Throws<InvalidOperationException>(() => frame.GeographicPosition = default);
            Assert.Throws<InvalidOperationException>(
                () => ProjectionTestValues.Manual(frame).TryToUnityPosition(new GeoPosition(), out Vector3 unused));
            Assert.Throws<ArgumentOutOfRangeException>(() => frame.Space = (ReferenceSpace)42);

            // Act and assert. Switch to geographic space without setting an origin.
            frame.Space = ReferenceSpace.Geographic;
            Assert.That(ProjectionTestValues.Manual(frame).TryToUnityPosition(new GeoPosition(), out Vector3 waiting), Is.False);
            Assert.Throws<InvalidOperationException>(
                () => ProjectionTestValues.Manual(frame).ToGeographicPosition(Vector3.zero));
            Assert.Throws<InvalidOperationException>(
                () => ProjectionTestValues.Manual(frame).ToUnityRotation(Quaternion.identity, new GeoPosition()));
            Assert.Throws<ArgumentOutOfRangeException>(() => frame.Position = default);

            // Act and assert. Set an origin and check that raw Cartesian projection is still unavailable.
            frame.GeographicPosition = new GeoPosition(0, 0, 0);
            Assert.That(ProjectionTestValues.Manual(frame).TryToUnityPosition(default(Double3), out waiting), Is.False);
            Assert.That(frame.HasPosition, Is.True);
        }
    }
}
