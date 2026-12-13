using System;
using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>
    /// Verifies reference configuration and conversion between shared coordinates and Unity coordinates.
    /// </summary>
    public sealed class ReferenceFrameTests
    {
        /// <summary>
        /// Projection requires an explicit reference position so uninitialized frames cannot invent a world origin.
        /// </summary>
        [Test]
        public void Defaults_RequireAnExplicitReferencePosition()
        {
            // Arrange
            ReferenceFrame frame = new ReferenceFrame();

            // Act and assert. Check which operations require a configured origin.
            Assert.That(frame.HasPosition, Is.False);
            Assert.That(ProjectionTestValues.Manual(frame).HasPosition, Is.False);
            Assert.That(ProjectionTestValues.Manual(frame).TryToUnityPosition(default(Double3), out Vector3 unused), Is.False);
            Assert.Throws<InvalidOperationException>(
                () => ProjectionTestValues.Manual(frame).ToSimulationPosition(Vector3.zero));
            Assert.Throws<InvalidOperationException>(
                () => ProjectionTestValues.Manual(frame).ToUnityRotation(Quaternion.identity));
            Assert.Throws<InvalidOperationException>(
                () => ProjectionTestValues.Manual(frame).ToSimulationRotation(Quaternion.identity));
            Assert.Throws<InvalidOperationException>(() => ProjectionTestValues.Manual(frame).DistanceTo(default));
        }

        /// <summary>
        /// Projection combines an inverse reference rotation with the desired Unity rotation.
        /// </summary>
        [Test]
        public void PoseConversions_RoundTripLargeOriginsAndRotatedUnityPlacement()
        {
            // Arrange. Use a large world origin and keep the small local offsets through both rotations.
            ReferenceFrame frame = new ReferenceFrame();
            frame.Position = new Double3(1e12 + 0.125d, -1e12 + 0.25d, 1e12 + 0.5d);
            frame.Rotation = new Quaternion(0f, 1f, 0f, 1f);
            frame.UnityPosition = new Vector3(5f, 6f, 7f);
            frame.UnityRotation = new Quaternion(0f, 0f, 1f, 1f);
            Double3 entity = frame.Position + new Double3(20.25d, 4.5d, -2.75d);
            Quaternion entityRotation = Quaternion.Euler(15f, 25f, 35f);
            Quaternion expectedRotation = frame.UnityRotation * Quaternion.Inverse(frame.Rotation) * entityRotation;

            // Act
            bool projected = ProjectionTestValues.Manual(frame).TryToUnityPosition(entity, out Vector3 unity);

            // Assert. Round-trip the position.
            Assert.That(projected, Is.True);
            Assert.That(Vector3.Distance(unity, new Vector3(0.5f, 8.75f, 27.25f)), Is.LessThan(0.00001f));
            Assert.That(
                Double3.Distance(ProjectionTestValues.Manual(frame).ToSimulationPosition(unity), entity),
                Is.LessThan(0.001d));

            // Act and assert. Apply the reference and scene rotations in the same order for position and attitude.
            Quaternion projectedRotation = ProjectionTestValues.Manual(frame).ToUnityRotation(entityRotation);
            Assert.That(Quaternion.Angle(projectedRotation, expectedRotation), Is.LessThan(0.05f));
            Assert.That(
                Quaternion.Angle(ProjectionTestValues.Manual(frame).ToSimulationRotation(projectedRotation), entityRotation),
                Is.LessThan(0.05f));
            Assert.That(
                Quaternion.Angle(ProjectionTestValues.Manual(frame).ToUnityRotation(frame.Rotation), frame.UnityRotation),
                Is.LessThan(0.05f));
        }

        /// <summary>
        /// Geographic presets map physical directions and handed rotations into Unity's right/up/forward axes.
        /// </summary>
        [Test]
        public void GeographicCoordinates_MapPositionsAndRotations()
        {
            // Arrange
            ReferenceFrame frame = new ReferenceFrame
            {
                Position = default,
                Coordinates = CoordinateSystem.EastNorthUp
            };

            // Act and assert. Project position and attitude with ENU axes.
            Assert.That(ProjectionTestValues.Manual(frame).TryToUnityPosition(new Double3(2, 3, 5), out Vector3 enu), Is.True);
            Assert.That(enu, Is.EqualTo(new Vector3(2, 5, 3)));
            Quaternion sourceTurn = Quaternion.AngleAxis(90, Vector3.forward);
            Assert.That(
                Vector3.Distance(
                    ProjectionTestValues.Manual(frame).ToUnityRotation(sourceTurn) * Vector3.forward,
                    Vector3.left),
                Is.LessThan(0.0001f));

            // Act and assert. Try the same values with NED axes. Changing the axes also changes the positive turn direction.
            frame.Coordinates = CoordinateSystem.NorthEastDown;
            Assert.That(ProjectionTestValues.Manual(frame).TryToUnityPosition(new Double3(2, 3, 5), out Vector3 ned), Is.True);
            Assert.That(ned, Is.EqualTo(new Vector3(3, -5, 2)));
            Assert.That(
                Vector3.Distance(
                    ProjectionTestValues.Manual(frame).ToUnityRotation(sourceTurn) * Vector3.forward,
                    Vector3.right),
                Is.LessThan(0.0001f));

            // Act and assert. Combine turns on all three axes to check every axis direction and sign.
            Quaternion source = Quaternion.AngleAxis(30, Vector3.right)
                * Quaternion.AngleAxis(40, Vector3.up) * Quaternion.AngleAxis(50, Vector3.forward);
            Quaternion expected = Quaternion.AngleAxis(-30, Vector3.forward)
                * Quaternion.AngleAxis(-40, Vector3.right) * Quaternion.AngleAxis(50, Vector3.up);
            Assert.That(
                Quaternion.Angle(ProjectionTestValues.Manual(frame).ToUnityRotation(source), expected),
                Is.LessThan(0.05f));
            Assert.That(
                Quaternion.Angle(ProjectionTestValues.Manual(frame).ToSimulationRotation(expected), source),
                Is.LessThan(0.05f));
            Assert.That(
                Double3.Distance(ProjectionTestValues.Manual(frame).ToSimulationPosition(ned), new Double3(2, 3, 5)),
                Is.LessThan(0.00001d));
        }

        /// <summary>
        /// Serialized custom axes compose with reference placement and use live handedness changes without losing large-origin
        /// precision.
        /// </summary>
        [Test]
        public void SerializedCustomCoordinates_RoundTripReferenceAndUnityPlacement()
        {
            // Arrange. Save and load the axis settings with Unity, then use them with a large origin.
            CoordinateSystem coordinates = new CoordinateSystem(Axis.NegativeZ, Axis.NegativeX, Axis.PositiveY);
            ReferenceFrame frame = new ReferenceFrame
            {
                Position = new Double3(1e12, -1e12, 1e12),
                Coordinates = JsonUtility.FromJson<CoordinateSystem>(JsonUtility.ToJson(coordinates)),
                Rotation = Quaternion.AngleAxis(90, Vector3.right),
                UnityPosition = new Vector3(5, 6, 7),
                UnityRotation = Quaternion.AngleAxis(90, Vector3.forward)
            };
            Double3 source = frame.Position + new Double3(20.25d, 4.5d, -2.75d);

            // Act and assert. Round-trip the position with the saved axes.
            Assert.That(ProjectionTestValues.Manual(frame).TryToUnityPosition(source, out Vector3 unity), Is.True);
            Assert.That(Vector3.Distance(unity, new Vector3(25.25f, 10.5f, 4.25f)), Is.LessThan(0.0001f));
            Assert.That(
                Double3.Distance(ProjectionTestValues.Manual(frame).ToSimulationPosition(unity), source),
                Is.LessThan(0.001d));

            // Act and assert. Check rotation separately from position to catch a wrong quaternion sign.
            Quaternion sourceRotation = frame.Rotation * Quaternion.AngleAxis(90, Vector3.forward);
            Quaternion expected = frame.UnityRotation * Quaternion.AngleAxis(-90, Vector3.right);
            Assert.That(
                Quaternion.Angle(ProjectionTestValues.Manual(frame).ToUnityRotation(sourceRotation), expected),
                Is.LessThan(0.05f));
            Assert.That(
                Quaternion.Angle(ProjectionTestValues.Manual(frame).ToSimulationRotation(expected), sourceRotation),
                Is.LessThan(0.05f));
            Assert.That(
                Quaternion.Angle(ProjectionTestValues.Manual(frame).ToUnityRotation(frame.Rotation), frame.UnityRotation),
                Is.LessThan(0.05f));

            // Act and assert. Replacing the convention updates the forward mapping, inverse, and reflection sign.
            coordinates = new CoordinateSystem(Axis.NegativeZ, Axis.PositiveX, Axis.PositiveY);
            frame.Coordinates = JsonUtility.FromJson<CoordinateSystem>(JsonUtility.ToJson(coordinates));
            frame.FollowRotation = false;
            frame.UnityRotation = Quaternion.identity;
            Assert.That(ProjectionTestValues.Manual(frame).TryToUnityPosition(source, out unity), Is.True);
            Assert.That(Vector3.Distance(unity, new Vector3(7.75f, 26.25f, 11.5f)), Is.LessThan(0.0001f));
            Assert.That(
                Double3.Distance(ProjectionTestValues.Manual(frame).ToSimulationPosition(unity), source),
                Is.LessThan(0.001d));
            sourceRotation = Quaternion.AngleAxis(90, Vector3.right);
            expected = Quaternion.AngleAxis(-90, Vector3.up);
            Assert.That(
                Quaternion.Angle(ProjectionTestValues.Manual(frame).ToUnityRotation(sourceRotation), expected),
                Is.LessThan(0.05f));
            Assert.That(
                Quaternion.Angle(ProjectionTestValues.Manual(frame).ToSimulationRotation(expected), sourceRotation),
                Is.LessThan(0.05f));
        }

        /// <summary>
        /// Position-only following preserves source axes and Unity placement while ignoring the reference orientation.
        /// </summary>
        [Test]
        public void PositionOnlyMode_RetainsCoordinateConvention()
        {
            // Arrange
            ReferenceFrame frame = new ReferenceFrame
            {
                Position = new Double3(1000, 2000, 3000),
                Coordinates = CoordinateSystem.NorthEastDown,
                Rotation = Quaternion.AngleAxis(90, Vector3.forward),
                UnityPosition = new Vector3(5, 6, 7),
                UnityRotation = Quaternion.AngleAxis(90, Vector3.forward),
                FollowRotation = false
            };
            Double3 source = frame.Position + new Double3(3, 4, 5);
            Quaternion expected = frame.UnityRotation * Quaternion.AngleAxis(90, Vector3.up);

            // Act and assert. Round-trip position without applying the reference rotation.
            Assert.That(ProjectionTestValues.Manual(frame).TryToUnityPosition(source, out Vector3 unity), Is.True);
            Assert.That(Vector3.Distance(unity, new Vector3(10, 10, 10)), Is.LessThan(0.0001f));
            Assert.That(
                Double3.Distance(ProjectionTestValues.Manual(frame).ToSimulationPosition(unity), source),
                Is.LessThan(0.0001d));

            // Act and assert. Round-trip attitude using the coordinate convention.
            Assert.That(
                Quaternion.Angle(ProjectionTestValues.Manual(frame).ToUnityRotation(frame.Rotation), expected),
                Is.LessThan(0.05f));
            Assert.That(
                Quaternion.Angle(ProjectionTestValues.Manual(frame).ToSimulationRotation(expected), frame.Rotation),
                Is.LessThan(0.05f));
        }

        /// <summary>
        /// Presentation distance is measured in double-precision shared coordinates and includes its boundary.
        /// </summary>
        [Test]
        public void MaxDistance_UsesSimulationDistanceAndCanBeCleared()
        {
            // Arrange
            ReferenceFrame frame = new ReferenceFrame();
            frame.Position = new Double3(1e12, 1e12, 1e12);
            frame.UnityPosition = new Vector3(500f, 600f, 700f);
            frame.MaxDistance = 5d;
            frame.Coordinates = CoordinateSystem.NorthEastDown;
            Double3 outside = frame.Position + new Double3(3d, 4.25d, 0d);

            // Act and assert. Check points at and beyond the source-space limit.
            Assert.That(frame.MaxDistance, Is.EqualTo(5d));
            Assert.That(
                ProjectionTestValues.Manual(frame).TryToUnityPosition(
                    frame.Position + new Double3(3d, 4d, 0d),
                    out Vector3 boundary),
                Is.True);
            Assert.That(boundary, Is.EqualTo(new Vector3(504f, 600f, 703f)));
            Assert.That(ProjectionTestValues.Manual(frame).TryToUnityPosition(outside, out Vector3 unused), Is.False);
            Assert.That(ProjectionTestValues.Manual(frame).DistanceTo(outside), Is.GreaterThan(5d));

            // Act and assert. Remove the range limit so the same source point can be shown again.
            frame.MaxDistance = null;
            Assert.That(ProjectionTestValues.Manual(frame).TryToUnityPosition(outside, out unused), Is.True);
            Assert.That(frame.MaxDistance, Is.Null);
        }

        /// <summary>
        /// Unrepresentable relative positions are not written to Unity transforms.
        /// </summary>
        [Test]
        public void Projection_RejectsFloatOverflowEvenWithoutARangeLimit()
        {
            // Arrange
            ReferenceFrame frame = new ReferenceFrame();
            frame.Position = default;

            // Act and assert. Reject positions outside Unity's float range.
            Assert.That(
                ProjectionTestValues.Manual(frame).TryToUnityPosition(new Double3(1e100, 0d, 0d), out Vector3 unused),
                Is.False);

            // Act and assert. Reject overflow when subtracting the reference origin.
            frame.Position = new Double3(-double.MaxValue, 0d, 0d);
            Assert.That(
                ProjectionTestValues.Manual(frame).TryToUnityPosition(new Double3(double.MaxValue, 0d, 0d), out unused),
                Is.False);
        }

        /// <summary>
        /// Invalid configuration is rejected while valid nonunit rotations are normalized.
        /// </summary>
        [Test]
        public void Configuration_RejectsInvalidValuesAndNormalizesRotations()
        {
            // Arrange
            ReferenceFrame frame = new ReferenceFrame();

            // Act and assert. Reject invalid settings.
            Assert.Throws<ArgumentOutOfRangeException>(() => frame.MaxDistance = 0d);
            Assert.Throws<ArgumentOutOfRangeException>(() => frame.MaxDistance = -1d);
            Assert.Throws<ArgumentOutOfRangeException>(() => frame.MaxDistance = double.NaN);
            Assert.Throws<ArgumentOutOfRangeException>(() => frame.MaxDistance = double.PositiveInfinity);
            Assert.Throws<ArgumentOutOfRangeException>(() => frame.UnityPosition = new Vector3(float.NaN, 0f, 0f));
            Assert.Throws<ArgumentOutOfRangeException>(() => frame.UnityPosition = new Vector3(0f, float.PositiveInfinity, 0f));
            Assert.Throws<ArgumentOutOfRangeException>(() => frame.Rotation = default);
            Assert.Throws<ArgumentOutOfRangeException>(() => frame.UnityRotation = new Quaternion(0f, 0f, 0f, float.NaN));

            // Act. After rejecting bad input, accept valid quaternions and adjust them to unit length.
            frame.Rotation = new Quaternion(0f, 0f, 0f, 4f);
            frame.UnityRotation = new Quaternion(0f, 0f, 0f, 2f);

            // Assert
            Assert.That(frame.Rotation, Is.EqualTo(Quaternion.identity));
            Assert.That(frame.UnityRotation, Is.EqualTo(Quaternion.identity));

            // Act and assert. Reject invalid pose inputs after configuring an origin.
            frame.Position = default;
            Assert.Throws<ArgumentOutOfRangeException>(
                () => ProjectionTestValues.Manual(frame).ToSimulationPosition(new Vector3(0f, 0f, float.PositiveInfinity)));
            Assert.Throws<ArgumentOutOfRangeException>(() => ProjectionTestValues.Manual(frame).ToUnityRotation(default));
            Assert.Throws<ArgumentOutOfRangeException>(() => ProjectionTestValues.Manual(frame).ToSimulationRotation(default));
        }

    }
}
