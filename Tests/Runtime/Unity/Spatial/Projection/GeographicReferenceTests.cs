using System;
using System.Linq;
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
            GeoPosition acrossDateLine = new GeoPosition(0, -179.9999, 0);

            // Act. Move the reference while keeping the observed ECEF point fixed.
            bool initial = ProjectionTestValues.Manual(frame).TryToUnityPosition(stationary, out Vector3 initialLocal);
            frame.GeographicPosition = new GeoPosition(0, 90, 0);
            LocalProjection moved = ProjectionTestValues.Manual(frame);
            bool stationaryProjected = moved.TryToUnityPosition(stationary, out Vector3 far);
            bool nearProjected = moved.TryToUnityPosition(new GeoPosition(0, 90, 10), out Vector3 near);
            frame.GeographicPosition = new GeoPosition(0, 179.9999, 0);
            LocalProjection dateLine = ProjectionTestValues.Manual(frame);
            bool dateLineProjected = dateLine.TryToUnityPosition(acrossDateLine, out Vector3 across);
            Double3 restored = dateLine.ToGeographicPosition(across).ToEarthCentered();

            // Assert
            Assert.That(new[] { initial, stationaryProjected, nearProjected, dateLineProjected }, Is.All.True);
            Assert.That(Vector3.Distance(initialLocal, new Vector3(0, 10, 0)), Is.LessThan(0.0001f));
            Assert.That(Vector3.Distance(far, new Vector3(-6378147, -6378137, 0)), Is.LessThan(1));
            Assert.That(Vector3.Distance(near, initialLocal), Is.LessThan(0.0001f));
            Assert.That(across.x, Is.EqualTo(22.263898).Within(0.0001));
            Assert.That(Math.Abs(across.y), Is.LessThan(0.0001));
            Assert.That(Double3.Distance(restored, acrossDateLine.ToEarthCentered()), Is.LessThan(0.00001));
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
            LocalProjection projection = ProjectionTestValues.Manual(frame);
            Double3 earthCentered = projection.ToSimulationPosition(expected);
            bool projectedEarthCentered = projection.TryToUnityPosition(earthCentered, out Vector3 fromEarthCentered);
            GeoPosition geographic = projection.ToGeographicPosition(expected);
            bool projectedGeographic = projection.TryToUnityPosition(geographic, out Vector3 fromGeographic);
            double distance = projection.DistanceTo(earthCentered);
            bool projectedOutside = projection.TryToUnityPosition(frame.Position + new Double3(31, 0, 0), out _);

            // Assert
            Assert.That(new[] { projectedEarthCentered, projectedGeographic }, Is.All.True);
            Assert.That(Vector3.Distance(fromEarthCentered, expected), Is.LessThan(0.00001f));
            Assert.That(Vector3.Distance(fromGeographic, expected), Is.LessThan(0.00001f));
            Assert.That(distance, Is.EqualTo(Vector3.Distance(expected, frame.UnityPosition)).Within(0.00001));
            Assert.That(projectedOutside, Is.False);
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

            // Act. Convert the entity attitude with and without following the reference attitude.
            LocalProjection fixedAxes = ProjectionTestValues.Manual(frame);
            Quaternion fixedRotation = fixedAxes.ToUnityRotation(attitude, east);
            Quaternion fixedRestored = fixedAxes.ToSimulationRotation(expected, east);
            frame.FollowRotation = true;
            LocalProjection following = ProjectionTestValues.Manual(frame);
            Quaternion atOrigin = following.ToUnityRotation(attitude, frame.GeographicPosition);
            Quaternion projected = following.ToUnityRotation(attitude, east);
            Quaternion restored = following.ToSimulationRotation(projected, east);
            Quaternion expectedAtOrigin = frame.UnityRotation;
            Quaternion withoutLocation = following.ToUnityRotation(attitude);
            Quaternion withoutLocationRestored = following.ToSimulationRotation(expectedAtOrigin);

            // Aircraft angles retain their meaning when the source axes are North/East/Down.
            frame.UnityRotation = Quaternion.identity;
            frame.SetGeographicRotation(90, 30, 90);
            bool projectedBanked = ProjectionTestValues.Manual(frame)
                .TryToUnityPosition(new GeoPosition(0, 0, 10), out Vector3 banked);
            Quaternion retained = frame.Rotation;
            Exception invalid = Assert.Catch(() => frame.SetGeographicRotation(double.PositiveInfinity, 0, 0));

            // Assert
            Assert.That(Quaternion.Angle(fixedRotation, expected), Is.LessThan(0.05f));
            Assert.That(Quaternion.Angle(fixedRestored, attitude), Is.LessThan(0.05f));
            Assert.That(Quaternion.Angle(atOrigin, expectedAtOrigin), Is.LessThan(0.05f));
            Assert.That(Quaternion.Angle(restored, attitude), Is.LessThan(0.05f));
            Assert.That(Quaternion.Angle(withoutLocation, expectedAtOrigin), Is.LessThan(0.05f));
            Assert.That(Quaternion.Angle(withoutLocationRestored, attitude), Is.LessThan(0.05f));
            Assert.That(projectedBanked, Is.True);
            Assert.That(Vector3.Distance(banked, new Vector3(-8.660254f, 0, 5)), Is.LessThan(0.0001f));
            Assert.That(invalid, Is.TypeOf<ArgumentOutOfRangeException>());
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

            Quaternion enuBody = Quaternion.AngleAxis(120, Vector3.one.normalized);
            CoordinateSystem forwardLeftUp = new CoordinateSystem(Axis.NegativeY, Axis.PositiveZ, Axis.PositiveX);
            Quaternion fluBody = north * Quaternion.AngleAxis(180, Vector3.right);
            CoordinateSystem ned = CoordinateSystem.NorthEastDown;
            Quaternion banked = north * Quaternion.AngleAxis(30, Vector3.right);

            // Act. Convert body attitudes before applying scene alignment and following a banked reference.
            LocalProjection original = ProjectionTestValues.Manual(frame);
            Quaternion convertedNed = original.ToUnityEarthCenteredRotation(north, ned);
            Quaternion convertedEnu = original.ToUnityEarthCenteredRotation(enuBody, CoordinateSystem.EastNorthUp);
            Quaternion convertedFlu = original.ToUnityEarthCenteredRotation(fluBody, forwardLeftUp);
            Quaternion restoredFlu = original.ToEarthCenteredRotation(Quaternion.identity, forwardLeftUp);
            frame.UnityRotation = Quaternion.Euler(10, 20, 30);
            Quaternion sceneRotation = frame.UnityRotation;
            Quaternion expected = sceneRotation * Quaternion.AngleAxis(-30, Vector3.forward);
            LocalProjection aligned = ProjectionTestValues.Manual(frame);
            Quaternion sceneBank = aligned.ToUnityEarthCenteredRotation(banked, ned);
            Quaternion restoredBank = aligned.ToEarthCenteredRotation(expected, ned);

            frame.SetEarthCenteredRotation(banked);
            frame.FollowRotation = true;
            RotationSpace followedSpace = frame.RotationSpace;
            Quaternion followedRotation = frame.Rotation;
            Quaternion followed = ProjectionTestValues.Manual(frame).ToUnityEarthCenteredRotation(banked, ned);
            frame.GeographicPosition = new GeoPosition(0, 90, 0);
            LocalProjection moved = ProjectionTestValues.Manual(frame);
            Quaternion movedRotation = moved.ToUnityEarthCenteredRotation(banked, ned);
            Quaternion movedRestored = moved.ToEarthCenteredRotation(sceneRotation, ned);
            frame.Rotation = Quaternion.identity;

            // Assert
            Assert.That(new[] { convertedNed, convertedEnu, convertedFlu }.Select(value =>
                Quaternion.Angle(value, Quaternion.identity)), Is.All.LessThan(0.05f));
            Assert.That(Quaternion.Angle(restoredFlu, fluBody), Is.LessThan(0.05f));
            Assert.That(Quaternion.Angle(sceneBank, expected), Is.LessThan(0.05f));
            Assert.That(Quaternion.Angle(restoredBank, banked), Is.LessThan(0.05f));
            Assert.That(followedSpace, Is.EqualTo(RotationSpace.EarthCentered));
            Assert.That(Quaternion.Angle(followedRotation, banked), Is.LessThan(0.05f));
            Assert.That(Quaternion.Angle(followed, sceneRotation), Is.LessThan(0.05f));
            Assert.That(Quaternion.Angle(movedRotation, sceneRotation), Is.LessThan(0.05f));
            Assert.That(Quaternion.Angle(movedRestored, banked), Is.LessThan(0.05f));
            Assert.That(frame.RotationSpace, Is.EqualTo(RotationSpace.Source));
        }

        /// <summary>Invalid ECEF body conventions fail without replacing a usable reference attitude.</summary>
        [Test]
        public void EarthCenteredAttitudes_RejectInvalidBodyAxesAndRequireGeographicSpace()
        {
            // Arrange
            ReferenceFrame frame = new ReferenceFrame();

            // Act. Try the wrong space, then try invalid axes in a configured geographic frame.
            Exception geographicSpaceError = Assert.Catch(() => frame.SetGeographicRotation(0, 0, 0));
            Exception earthCenteredSpaceError = Assert.Catch(() => frame.SetEarthCenteredRotation(Quaternion.identity));

            frame.Space = ReferenceSpace.Geographic;
            frame.GeographicPosition = new GeoPosition(0, 0, 0);
            Quaternion north = Quaternion.AngleAxis(-90, Vector3.up);
            frame.SetEarthCenteredRotation(north);

            LocalProjection projection = ProjectionTestValues.Manual(frame);
            Exception[] axisErrors =
            {
                Assert.Catch(() => frame.SetEarthCenteredRotation(Quaternion.identity, CoordinateSystem.Unity)),
                Assert.Catch(() => projection.ToUnityEarthCenteredRotation(north, default(CoordinateSystem))),
                Assert.Catch(() => projection.ToEarthCenteredRotation(Quaternion.identity, CoordinateSystem.Unity))
            };
            Exception angleError = Assert.Catch(() => frame.SetEarthCenteredRotation(new Quaternion(0, 0, float.NaN, 1)));
            Quaternion retained = ProjectionTestValues.Manual(frame)
                .ToUnityEarthCenteredRotation(north, CoordinateSystem.NorthEastDown);

            // Assert
            Assert.That(new[] { geographicSpaceError, earthCenteredSpaceError }, Is.All.TypeOf<InvalidOperationException>());
            Assert.That(axisErrors, Is.All.TypeOf<ArgumentException>());
            Assert.That(angleError, Is.TypeOf<ArgumentOutOfRangeException>());
            Assert.That(frame.RotationSpace, Is.EqualTo(RotationSpace.EarthCentered));
            Assert.That(Quaternion.Angle(retained, Quaternion.identity), Is.LessThan(0.05f));
        }

        /// <summary>
        /// Uninitialized and invalid geographic references cannot project entities or silently replace valid settings.
        /// </summary>
        [Test]
        public void GeographicValidation_WaitsForPositionAndRejectsInvalidConfiguration()
        {
            // Arrange
            ReferenceFrame frame = new ReferenceFrame();

            // Act. Try geographic operations before and after the space and origin are configured.
            Exception sourceSpaceError = Assert.Catch(() => frame.GeographicPosition = default);
            Exception projectionSpaceError = Assert.Catch(() =>
                ProjectionTestValues.Manual(frame).TryToUnityPosition(new GeoPosition(), out _));
            Exception enumError = Assert.Catch(() => frame.Space = (ReferenceSpace)42);
            frame.Space = ReferenceSpace.Geographic;
            LocalProjection waiting = ProjectionTestValues.Manual(frame);
            bool projectedBeforeOrigin = waiting.TryToUnityPosition(new GeoPosition(), out _);
            Exception geographicError = Assert.Catch(() => waiting.ToGeographicPosition(Vector3.zero));
            Exception rotationError = Assert.Catch(() => waiting.ToUnityRotation(Quaternion.identity, new GeoPosition()));
            Exception originError = Assert.Catch(() => frame.Position = default);
            frame.GeographicPosition = new GeoPosition(0, 0, 0);
            bool projectedCartesian = ProjectionTestValues.Manual(frame).TryToUnityPosition(default(Double3), out _);

            // Assert
            Assert.That(new[] { sourceSpaceError, projectionSpaceError, geographicError, rotationError },
                Is.All.TypeOf<InvalidOperationException>());
            Assert.That(new[] { enumError, originError }, Is.All.TypeOf<ArgumentOutOfRangeException>());
            Assert.That(projectedBeforeOrigin, Is.False);
            Assert.That(projectedCartesian, Is.False);
            Assert.That(frame.HasPosition, Is.True);
        }
    }
}
