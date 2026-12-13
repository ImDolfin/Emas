using System;
using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Verifies conversion between Cartesian source coordinates and Unity coordinates.</summary>
    public sealed class ReferenceFrameTests
    {
        /// <summary>An uninitialized frame cannot project a point.</summary>
        [Test]
        public void Projection_RequiresExplicitOrigin()
        {
            // Arrange
            LocalProjection projection = ProjectionTestValues.Manual(new ReferenceFrame());

            // Act
            bool projected = projection.TryToUnityPosition(default(Double3), out _);

            // Assert
            Assert.That(projected, Is.False);
        }

        /// <summary>Projection applies the rotations after subtracting a large origin in doubles.</summary>
        [Test]
        public void Projection_RetainsSmallOffsetsWithRotatedUnityPlacement()
        {
            // Arrange
            ReferenceFrame frame = CreateLargeFrame();
            Double3 entity = frame.Position + new Double3(20.25d, 4.5d, -2.75d);

            // Act
            Vector3 position = Project(ProjectionTestValues.Manual(frame), entity);

            // Assert
            Assert.That(Vector3.Distance(position, new Vector3(0.5f, 8.75f, 27.25f)), Is.LessThan(0.00001f));
        }

        /// <summary>Inverse position conversion restores the large source origin and its local offset.</summary>
        [Test]
        public void Projection_RoundTripsDoublePrecisionPosition()
        {
            // Arrange
            ReferenceFrame frame = CreateLargeFrame();
            LocalProjection projection = ProjectionTestValues.Manual(frame);
            Double3 source = frame.Position + new Double3(20.25d, 4.5d, -2.75d);
            Vector3 position = Project(projection, source);

            // Act
            Double3 restored = projection.ToSimulationPosition(position);

            // Assert
            Assert.That(Double3.Distance(restored, source), Is.LessThan(0.001d));
        }

        /// <summary>Position-only following still maps an attitude's source axes and scene alignment.</summary>
        [Test]
        public void PositionOnlyMode_ProjectsAttitudeWithoutCancelingReferenceRotation()
        {
            // Arrange
            ReferenceFrame frame = new ReferenceFrame
            {
                Position = new Double3(1000, 2000, 3000),
                Coordinates = CoordinateSystem.NorthEastDown,
                Rotation = Quaternion.AngleAxis(90, Vector3.forward),
                UnityRotation = Quaternion.AngleAxis(90, Vector3.forward),
                FollowRotation = false
            };

            // Act
            Quaternion projected = ProjectionTestValues.Manual(frame).ToUnityRotation(frame.Rotation);

            // Assert
            Quaternion expected = frame.UnityRotation * Quaternion.AngleAxis(90, Vector3.up);
            Assert.That(Quaternion.Angle(projected, expected), Is.LessThan(0.05f));
        }

        /// <summary>Editing a serialized source convention changes the projection of retained input.</summary>
        [Test]
        public void SerializedAxes_LiveChangeReprojectsSourcePosition()
        {
            // Arrange
            ReferenceFrame frame = new ReferenceFrame
            {
                Position = new Double3(1e12, -1e12, 1e12),
                Coordinates = new CoordinateSystem(Axis.NegativeZ, Axis.NegativeX, Axis.PositiveY),
                FollowRotation = false,
                UnityPosition = new Vector3(5, 6, 7)
            };
            Double3 source = frame.Position + new Double3(20.25d, 4.5d, -2.75d);
            var changed = new CoordinateSystem(Axis.NegativeZ, Axis.PositiveX, Axis.PositiveY);

            // Act
            frame.Coordinates = JsonUtility.FromJson<CoordinateSystem>(JsonUtility.ToJson(changed));
            Vector3 position = Project(ProjectionTestValues.Manual(frame), source);

            // Assert
            Assert.That(Vector3.Distance(position, new Vector3(7.75f, 26.25f, 11.5f)), Is.LessThan(0.0001f));
        }

        /// <summary>The presentation distance includes its upper boundary in simulation units.</summary>
        [Test]
        public void MaxDistance_IncludesBoundary()
        {
            // Arrange
            ReferenceFrame frame = new ReferenceFrame
            {
                Position = new Double3(1e12, 1e12, 1e12),
                UnityPosition = new Vector3(500, 600, 700),
                Coordinates = CoordinateSystem.NorthEastDown,
                MaxDistance = 5
            };

            // Act
            Vector3 boundary = Project(ProjectionTestValues.Manual(frame), frame.Position + new Double3(3, 4, 0));

            // Assert
            Assert.That(boundary, Is.EqualTo(new Vector3(504, 600, 703)));
        }

        /// <summary>Removing the presentation distance restores projection for an otherwise valid outside point.</summary>
        [Test]
        public void MaxDistance_ClearingLimitRestoresProjection()
        {
            // Arrange
            ReferenceFrame frame = new ReferenceFrame { Position = default, MaxDistance = 5 };
            Double3 outside = new Double3(3, 4.25, 0);
            bool before = ProjectionTestValues.Manual(frame).TryToUnityPosition(outside, out _);

            // Act
            frame.MaxDistance = null;
            bool after = ProjectionTestValues.Manual(frame).TryToUnityPosition(outside, out _);

            // Assert
            Assert.That(new[] { before, after }, Is.EqualTo(new[] { false, true }));
        }

        /// <summary>Isolated double precision positions must still fit in Unity's float coordinate range.</summary>
        [Test]
        public void Projection_RejectsUnityOverflowWithoutRangeLimit()
        {
            // Arrange
            var frame = new ReferenceFrame { Position = default };

            // Act
            bool projected = ProjectionTestValues.Manual(frame).TryToUnityPosition(new Double3(1e100, 0, 0), out _);

            // Assert
            Assert.That(projected, Is.False);
        }

        /// <summary>A presentation limit must be finite.</summary>
        [Test]
        public void MaxDistance_RejectsInfiniteLimit()
        {
            // Arrange
            var frame = new ReferenceFrame { Position = default, MaxDistance = 5 };

            // Act and assert
            Assert.Throws<ArgumentOutOfRangeException>(() => frame.MaxDistance = double.PositiveInfinity);
        }

        private static ReferenceFrame CreateLargeFrame()
        {
            return new ReferenceFrame
            {
                Position = new Double3(1e12 + 0.125d, -1e12 + 0.25d, 1e12 + 0.5d),
                Rotation = new Quaternion(0, 1, 0, 1),
                UnityPosition = new Vector3(5, 6, 7),
                UnityRotation = new Quaternion(0, 0, 1, 1)
            };
        }

        private static Vector3 Project(LocalProjection projection, Double3 source)
        {
            if (!projection.TryToUnityPosition(source, out Vector3 position))
            {
                throw new InvalidOperationException("The arranged source position could not be projected.");
            }

            return position;
        }
    }
}
