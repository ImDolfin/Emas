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

            // Act
            LocalProjection projection = ProjectionTestValues.Manual(frame);
            bool projected = projection.TryToUnityPosition(default(Double3), out _);
            Exception[] errors =
            {
                Assert.Catch(() => projection.ToSimulationPosition(Vector3.zero)),
                Assert.Catch(() => projection.ToUnityRotation(Quaternion.identity)),
                Assert.Catch(() => projection.ToSimulationRotation(Quaternion.identity)),
                Assert.Catch(() => projection.DistanceTo(default))
            };

            // Assert
            Assert.That(frame.HasPosition, Is.False);
            Assert.That(projection.HasPosition, Is.False);
            Assert.That(projected, Is.False);
            Assert.That(errors, Is.All.TypeOf<InvalidOperationException>());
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
            LocalProjection projection = ProjectionTestValues.Manual(frame);
            bool projected = projection.TryToUnityPosition(entity, out Vector3 unity);
            Double3 restored = projection.ToSimulationPosition(unity);
            Quaternion projectedRotation = projection.ToUnityRotation(entityRotation);
            Quaternion restoredRotation = projection.ToSimulationRotation(projectedRotation);
            Quaternion projectedReference = projection.ToUnityRotation(frame.Rotation);

            // Assert
            Assert.That(projected, Is.True);
            Assert.That(Vector3.Distance(unity, new Vector3(0.5f, 8.75f, 27.25f)), Is.LessThan(0.00001f));
            Assert.That(
                Double3.Distance(restored, entity),
                Is.LessThan(0.001d));

            Assert.That(Quaternion.Angle(projectedRotation, expectedRotation), Is.LessThan(0.05f));
            Assert.That(Quaternion.Angle(restoredRotation, entityRotation), Is.LessThan(0.05f));
            Assert.That(Quaternion.Angle(projectedReference, frame.UnityRotation), Is.LessThan(0.05f));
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

            Quaternion sourceTurn = Quaternion.AngleAxis(90, Vector3.forward);
            Double3 position = new Double3(2, 3, 5);
            Quaternion source = Quaternion.AngleAxis(30, Vector3.right)
                * Quaternion.AngleAxis(40, Vector3.up) * Quaternion.AngleAxis(50, Vector3.forward);
            Quaternion expected = Quaternion.AngleAxis(-30, Vector3.forward)
                * Quaternion.AngleAxis(-40, Vector3.right) * Quaternion.AngleAxis(50, Vector3.up);

            // Act. Project the same input with both conventions.
            LocalProjection enuProjection = ProjectionTestValues.Manual(frame);
            bool projectsEnu = enuProjection.TryToUnityPosition(position, out Vector3 enu);
            Vector3 enuDirection = enuProjection.ToUnityRotation(sourceTurn) * Vector3.forward;
            frame.Coordinates = CoordinateSystem.NorthEastDown;
            LocalProjection nedProjection = ProjectionTestValues.Manual(frame);
            bool projectsNed = nedProjection.TryToUnityPosition(position, out Vector3 ned);
            Vector3 nedDirection = nedProjection.ToUnityRotation(sourceTurn) * Vector3.forward;
            Quaternion mapped = nedProjection.ToUnityRotation(source);
            Quaternion restored = nedProjection.ToSimulationRotation(expected);
            Double3 restoredPosition = nedProjection.ToSimulationPosition(ned);

            // Assert
            Assert.That(new[] { projectsEnu, projectsNed }, Is.All.True);
            Assert.That(enu, Is.EqualTo(new Vector3(2, 5, 3)));
            Assert.That(ned, Is.EqualTo(new Vector3(3, -5, 2)));
            Assert.That(Vector3.Distance(enuDirection, Vector3.left), Is.LessThan(0.0001f));
            Assert.That(Vector3.Distance(nedDirection, Vector3.right), Is.LessThan(0.0001f));
            Assert.That(Quaternion.Angle(mapped, expected), Is.LessThan(0.05f));
            Assert.That(Quaternion.Angle(restored, source), Is.LessThan(0.05f));
            Assert.That(Double3.Distance(restoredPosition, position), Is.LessThan(0.00001d));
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
            Quaternion sourceRotation = frame.Rotation * Quaternion.AngleAxis(90, Vector3.forward);
            Quaternion expected = frame.UnityRotation * Quaternion.AngleAxis(-90, Vector3.right);
            Quaternion changedRotation = Quaternion.AngleAxis(90, Vector3.right);
            Quaternion changedExpected = Quaternion.AngleAxis(-90, Vector3.up);

            // Act. Project the same input before and after the serialized convention changes.
            LocalProjection original = ProjectionTestValues.Manual(frame);
            bool projected = original.TryToUnityPosition(source, out Vector3 unity);
            Double3 restored = original.ToSimulationPosition(unity);
            Quaternion mappedRotation = original.ToUnityRotation(sourceRotation);
            Quaternion restoredRotation = original.ToSimulationRotation(expected);
            Quaternion mappedReference = original.ToUnityRotation(frame.Rotation);

            coordinates = new CoordinateSystem(Axis.NegativeZ, Axis.PositiveX, Axis.PositiveY);
            frame.Coordinates = JsonUtility.FromJson<CoordinateSystem>(JsonUtility.ToJson(coordinates));
            frame.FollowRotation = false;
            frame.UnityRotation = Quaternion.identity;
            LocalProjection changed = ProjectionTestValues.Manual(frame);
            bool projectedAfterChange = changed.TryToUnityPosition(source, out Vector3 newUnity);
            Double3 restoredAfterChange = changed.ToSimulationPosition(newUnity);
            Quaternion mappedAfterChange = changed.ToUnityRotation(changedRotation);
            Quaternion restoredRotationAfterChange = changed.ToSimulationRotation(changedExpected);

            // Assert
            Assert.That(new[] { projected, projectedAfterChange }, Is.All.True);
            Assert.That(Double3.Distance(restored, source), Is.LessThan(0.001d));
            Assert.That(Double3.Distance(restoredAfterChange, source), Is.LessThan(0.001d));
            Assert.That(Vector3.Distance(unity, new Vector3(25.25f, 10.5f, 4.25f)), Is.LessThan(0.0001f));
            Assert.That(Vector3.Distance(newUnity, new Vector3(7.75f, 26.25f, 11.5f)), Is.LessThan(0.0001f));
            Assert.That(Quaternion.Angle(mappedRotation, expected), Is.LessThan(0.05f));
            Assert.That(Quaternion.Angle(restoredRotation, sourceRotation), Is.LessThan(0.05f));
            Assert.That(Quaternion.Angle(mappedReference, Quaternion.AngleAxis(90, Vector3.forward)), Is.LessThan(0.05f));
            Assert.That(Quaternion.Angle(mappedAfterChange, changedExpected), Is.LessThan(0.05f));
            Assert.That(Quaternion.Angle(restoredRotationAfterChange, changedRotation), Is.LessThan(0.05f));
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

            // Act
            LocalProjection projection = ProjectionTestValues.Manual(frame);
            bool projected = projection.TryToUnityPosition(source, out Vector3 unity);
            Double3 restored = projection.ToSimulationPosition(unity);
            Quaternion rotation = projection.ToUnityRotation(frame.Rotation);
            Quaternion restoredRotation = projection.ToSimulationRotation(expected);

            // Assert
            Assert.That(projected, Is.True);
            Assert.That(Vector3.Distance(unity, new Vector3(10, 10, 10)), Is.LessThan(0.0001f));
            Assert.That(
                Double3.Distance(restored, source),
                Is.LessThan(0.0001d));

            Assert.That(Quaternion.Angle(rotation, expected), Is.LessThan(0.05f));
            Assert.That(Quaternion.Angle(restoredRotation, frame.Rotation), Is.LessThan(0.05f));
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

            // Act. Project at the boundary, then project the outside point with and without the limit.
            LocalProjection limited = ProjectionTestValues.Manual(frame);
            bool projectedAtLimit = limited.TryToUnityPosition(frame.Position + new Double3(3d, 4d, 0d), out Vector3 boundary);
            bool projectedOutside = limited.TryToUnityPosition(outside, out _);
            double distance = limited.DistanceTo(outside);

            frame.MaxDistance = null;
            bool projectedWithoutLimit = ProjectionTestValues.Manual(frame).TryToUnityPosition(outside, out _);

            // Assert
            Assert.That(projectedAtLimit, Is.True);
            Assert.That(boundary, Is.EqualTo(new Vector3(504f, 600f, 703f)));
            Assert.That(projectedOutside, Is.False);
            Assert.That(distance, Is.GreaterThan(5d));
            Assert.That(projectedWithoutLimit, Is.True);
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

            // Act. Try overflow in Unity's float range and the source's double range.
            bool floatProjected = ProjectionTestValues.Manual(frame).TryToUnityPosition(new Double3(1e100, 0d, 0d), out _);
            frame.Position = new Double3(-double.MaxValue, 0d, 0d);
            bool doubleProjected = ProjectionTestValues.Manual(frame)
                .TryToUnityPosition(new Double3(double.MaxValue, 0d, 0d), out _);

            // Assert
            Assert.That(new[] { floatProjected, doubleProjected }, Is.All.False);
        }

        /// <summary>
        /// Frame settings and projections reject invalid distances, positions and rotations.
        /// </summary>
        [Test]
        public void Configuration_RejectsInvalidPoseAndRange()
        {
            // Arrange
            ReferenceFrame frame = new ReferenceFrame { Position = default };
            LocalProjection projection = ProjectionTestValues.Manual(frame);

            // Act
            Exception[] errors =
            {
                Assert.Catch(() => frame.MaxDistance = 0d),
                Assert.Catch(() => frame.MaxDistance = double.PositiveInfinity),
                Assert.Catch(() => frame.UnityPosition = new Vector3(float.NaN, 0f, 0f)),
                Assert.Catch(() => frame.Rotation = default),
                Assert.Catch(() => frame.UnityRotation = new Quaternion(0f, 0f, 0f, float.NaN)),
                Assert.Catch(() => projection.ToSimulationPosition(new Vector3(0f, 0f, float.PositiveInfinity))),
                Assert.Catch(() => projection.ToUnityRotation(default)),
                Assert.Catch(() => projection.ToSimulationRotation(default))
            };

            // Assert
            Assert.That(errors, Is.All.TypeOf<ArgumentOutOfRangeException>());
        }

        /// <summary>A frame normalizes both valid nonunit orientation inputs.</summary>
        [Test]
        public void Configuration_NormalizesReferenceAndUnityRotations()
        {
            // Arrange
            ReferenceFrame frame = new ReferenceFrame();

            // Act
            frame.Rotation = new Quaternion(0f, 0f, 0f, 4f);
            frame.UnityRotation = new Quaternion(0f, 0f, 0f, 2f);

            // Assert
            Assert.That(new[] { frame.Rotation, frame.UnityRotation }, Is.All.EqualTo(Quaternion.identity));
        }

    }
}
