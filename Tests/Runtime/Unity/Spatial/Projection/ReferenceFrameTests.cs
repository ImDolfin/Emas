using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Verifies reference configuration and coordinate conversion.</summary>
    public sealed class ReferenceFrameTests
    {
        /// <summary>Default reference frames have no source position.</summary>
        [Test]
        public void DefaultFrame_HasNoPosition()
        {
            ReferenceFrame frame = new ReferenceFrame();

            Assert.That(frame.HasPosition, Is.False);
        }

        /// <summary>A projection retains the reference frame's missing position.</summary>
        [Test]
        public void DefaultProjection_HasNoPosition()
        {
            LocalProjection projection = ProjectionTestValues.Manual(new ReferenceFrame());

            Assert.That(projection.HasPosition, Is.False);
        }

        /// <summary>A projection without a reference position rejects forward position conversion.</summary>
        [Test]
        public void DefaultProjection_RejectsUnityPositionConversion()
        {
            LocalProjection projection = ProjectionTestValues.Manual(new ReferenceFrame());

            Assert.That(projection.TryToUnityPosition(default(Double3), out _), Is.False);
        }

        /// <summary>Projection methods that require an origin reject a missing reference position.</summary>
        /// <param name="convert">The projection operation requiring an origin.</param>
        [TestCaseSource(nameof(ConversionsRequiringPosition))]
        public void DefaultProjection_RejectsConversion(Action<LocalProjection> convert)
        {
            LocalProjection projection = ProjectionTestValues.Manual(new ReferenceFrame());

            Assert.Throws<InvalidOperationException>(() => convert(projection));
        }

        /// <summary>Forward position conversion keeps the local offset at a large rotated origin.</summary>
        [Test]
        public void LargeRotatedOrigin_ProjectsPosition()
        {
            ReferenceFrame frame = CreateLargeRotatedFrame();
            Double3 position = frame.Position + new Double3(20.25d, 4.5d, -2.75d);
            Vector3 expected = new Vector3(0.5f, 8.75f, 27.25f);

            LocalProjection projection = ProjectionTestValues.Manual(frame);
            float error = projection.TryToUnityPosition(position, out Vector3 unity)
                ? Vector3.Distance(unity, expected)
                : float.PositiveInfinity;

            Assert.That(error, Is.LessThan(0.00001f));
        }

        /// <summary>Inverse position conversion keeps the local offset at a large rotated origin.</summary>
        [Test]
        public void LargeRotatedOrigin_RestoresPosition()
        {
            ReferenceFrame frame = CreateLargeRotatedFrame();
            Double3 expected = frame.Position + new Double3(20.25d, 4.5d, -2.75d);

            Double3 restored = ProjectionTestValues.Manual(frame).ToSimulationPosition(new Vector3(0.5f, 8.75f, 27.25f));

            Assert.That(Double3.Distance(restored, expected), Is.LessThan(0.001d));
        }

        /// <summary>Forward rotation conversion combines the reference orientation and Unity placement.</summary>
        /// <param name="useReference">Whether to project the reference orientation itself.</param>
        [TestCase(false, TestName = "LargeRotatedOrigin_ProjectsEntityRotation")]
        [TestCase(true, TestName = "LargeRotatedOrigin_ProjectsReferenceRotationToUnityPlacement")]
        public void LargeRotatedOrigin_ProjectsRotation(bool useReference)
        {
            ReferenceFrame frame = CreateLargeRotatedFrame();
            Quaternion rotation = useReference ? frame.Rotation : Quaternion.Euler(15f, 25f, 35f);
            Quaternion expected = useReference
                ? frame.UnityRotation
                : frame.UnityRotation * Quaternion.Inverse(frame.Rotation) * rotation;

            Quaternion projected = ProjectionTestValues.Manual(frame).ToUnityRotation(rotation);

            Assert.That(Quaternion.Angle(projected, expected), Is.LessThan(0.05f));
        }

        /// <summary>Inverse rotation conversion restores the source orientation.</summary>
        [Test]
        public void LargeRotatedOrigin_RestoresRotation()
        {
            ReferenceFrame frame = CreateLargeRotatedFrame();
            Quaternion expected = Quaternion.Euler(15f, 25f, 35f);
            Quaternion unity = frame.UnityRotation * Quaternion.Inverse(frame.Rotation) * expected;

            Quaternion restored = ProjectionTestValues.Manual(frame).ToSimulationRotation(unity);

            Assert.That(Quaternion.Angle(restored, expected), Is.LessThan(0.05f));
        }

        /// <summary>Geographic coordinate conventions map source positions to their Unity axes.</summary>
        /// <param name="eastNorthUp">Whether to use east, north and up source axes.</param>
        /// <param name="x">The expected Unity x coordinate.</param>
        /// <param name="y">The expected Unity y coordinate.</param>
        /// <param name="z">The expected Unity z coordinate.</param>
        [TestCase(true, 2, 5, 3, TestName = "EastNorthUp_ProjectsPosition")]
        [TestCase(false, 3, -5, 2, TestName = "NorthEastDown_ProjectsPosition")]
        public void GeographicCoordinates_ProjectsPosition(bool eastNorthUp, int x, int y, int z)
        {
            LocalProjection projection = CreateGeographicProjection(eastNorthUp);

            Vector3? position = projection.TryToUnityPosition(new Double3(2, 3, 5), out Vector3 unity)
                ? (Vector3?)unity
                : null;

            Assert.That(position, Is.EqualTo(new Vector3(x, y, z)));
        }

        /// <summary>Geographic coordinate conventions preserve the handedness of a turn.</summary>
        /// <param name="eastNorthUp">Whether to use east, north and up source axes.</param>
        /// <param name="direction">The expected Unity x direction.</param>
        [TestCase(true, -1, TestName = "EastNorthUp_ProjectsTurn")]
        [TestCase(false, 1, TestName = "NorthEastDown_ProjectsTurn")]
        public void GeographicCoordinates_ProjectsTurn(bool eastNorthUp, int direction)
        {
            Quaternion turn = Quaternion.AngleAxis(90, Vector3.forward);

            Vector3 projected = CreateGeographicProjection(eastNorthUp).ToUnityRotation(turn) * Vector3.forward;

            Assert.That(Vector3.Distance(projected, Vector3.right * direction), Is.LessThan(0.0001f));
        }

        /// <summary>North-east-down rotation conversion maps compound rotations in either direction.</summary>
        /// <param name="inverse">Whether to convert a Unity rotation into source coordinates.</param>
        [TestCase(false, TestName = "NorthEastDown_ProjectsCompoundRotation")]
        [TestCase(true, TestName = "NorthEastDown_RestoresCompoundRotation")]
        public void NorthEastDown_ConvertsCompoundRotation(bool inverse)
        {
            LocalProjection projection = CreateGeographicProjection(false);
            Quaternion source = Quaternion.AngleAxis(30, Vector3.right)
                * Quaternion.AngleAxis(40, Vector3.up) * Quaternion.AngleAxis(50, Vector3.forward);
            Quaternion unity = Quaternion.AngleAxis(-30, Vector3.forward)
                * Quaternion.AngleAxis(-40, Vector3.right) * Quaternion.AngleAxis(50, Vector3.up);

            Quaternion result = inverse ? projection.ToSimulationRotation(unity) : projection.ToUnityRotation(source);

            Assert.That(Quaternion.Angle(result, inverse ? source : unity), Is.LessThan(0.05f));
        }

        /// <summary>Inverse north-east-down projection restores the source coordinates.</summary>
        [Test]
        public void NorthEastDown_RestoresPosition()
        {
            LocalProjection projection = CreateGeographicProjection(false);

            Double3 position = projection.ToSimulationPosition(new Vector3(3, -5, 2));

            Assert.That(Double3.Distance(position, new Double3(2, 3, 5)), Is.LessThan(0.00001d));
        }

        /// <summary>Serialized axes project nearby world positions at a large origin.</summary>
        /// <param name="changed">Whether to replace the axes and placement before projecting.</param>
        [TestCase(false, TestName = "SerializedCustomCoordinates_ProjectPosition")]
        [TestCase(true, TestName = "ChangedSerializedCustomCoordinates_ProjectPosition")]
        public void SerializedCustomCoordinates_ProjectPosition(bool changed)
        {
            ReferenceFrame frame = CreateCustomFrame(changed);
            Vector3 expected = CustomUnityPosition(changed);
            Double3 position = frame.Position + new Double3(20.25d, 4.5d, -2.75d);

            LocalProjection projection = ProjectionTestValues.Manual(frame);
            float error = projection.TryToUnityPosition(position, out Vector3 unity)
                ? Vector3.Distance(unity, expected)
                : float.PositiveInfinity;

            Assert.That(error, Is.LessThan(0.0001f));
        }

        /// <summary>Inverse projection with serialized axes restores nearby world positions at a large origin.</summary>
        /// <param name="changed">Whether to replace the axes and placement before projecting.</param>
        [TestCase(false, TestName = "SerializedCustomCoordinates_RestorePosition")]
        [TestCase(true, TestName = "ChangedSerializedCustomCoordinates_RestorePosition")]
        public void SerializedCustomCoordinates_RestorePosition(bool changed)
        {
            ReferenceFrame frame = CreateCustomFrame(changed);
            Double3 expected = frame.Position + new Double3(20.25d, 4.5d, -2.75d);

            Double3 restored = ProjectionTestValues.Manual(frame).ToSimulationPosition(CustomUnityPosition(changed));

            Assert.That(Double3.Distance(restored, expected), Is.LessThan(0.001d));
        }

        /// <summary>Serialized axes map rotations in either direction before and after a live change.</summary>
        /// <param name="changed">Whether to replace the axes and placement before projecting.</param>
        /// <param name="inverse">Whether to convert a Unity rotation into source coordinates.</param>
        [TestCase(false, false, TestName = "SerializedCustomCoordinates_ProjectRotation")]
        [TestCase(false, true, TestName = "SerializedCustomCoordinates_RestoreRotation")]
        [TestCase(true, false, TestName = "ChangedSerializedCustomCoordinates_ProjectRotation")]
        [TestCase(true, true, TestName = "ChangedSerializedCustomCoordinates_RestoreRotation")]
        public void SerializedCustomCoordinates_ConvertRotation(bool changed, bool inverse)
        {
            ReferenceFrame frame = CreateCustomFrame(changed);
            LocalProjection projection = ProjectionTestValues.Manual(frame);
            Quaternion source = changed
                ? Quaternion.AngleAxis(90, Vector3.right)
                : frame.Rotation * Quaternion.AngleAxis(90, Vector3.forward);
            Quaternion unity = changed
                ? Quaternion.AngleAxis(-90, Vector3.up)
                : frame.UnityRotation * Quaternion.AngleAxis(-90, Vector3.right);

            Quaternion result = inverse ? projection.ToSimulationRotation(unity) : projection.ToUnityRotation(source);

            Assert.That(Quaternion.Angle(result, inverse ? source : unity), Is.LessThan(0.05f));
        }

        /// <summary>The reference rotation projects to the Unity placement with serialized axes.</summary>
        [Test]
        public void SerializedCustomCoordinates_ProjectReferenceRotation()
        {
            ReferenceFrame frame = CreateCustomFrame(false);

            Quaternion result = ProjectionTestValues.Manual(frame).ToUnityRotation(frame.Rotation);

            Assert.That(Quaternion.Angle(result, Quaternion.AngleAxis(90, Vector3.forward)), Is.LessThan(0.05f));
        }

        /// <summary>Position-only following still applies the source axes and Unity placement.</summary>
        [Test]
        public void PositionOnlyMode_ProjectsPosition()
        {
            ReferenceFrame frame = CreatePositionOnlyFrame();
            Double3 source = frame.Position + new Double3(3, 4, 5);

            LocalProjection projection = ProjectionTestValues.Manual(frame);
            float error = projection.TryToUnityPosition(source, out Vector3 unity)
                ? Vector3.Distance(unity, new Vector3(10, 10, 10))
                : float.PositiveInfinity;

            Assert.That(error, Is.LessThan(0.0001f));
        }

        /// <summary>Inverse position-only conversion restores the position in source axes.</summary>
        [Test]
        public void PositionOnlyMode_RestoresPosition()
        {
            ReferenceFrame frame = CreatePositionOnlyFrame();
            Double3 expected = frame.Position + new Double3(3, 4, 5);

            Double3 restored = ProjectionTestValues.Manual(frame).ToSimulationPosition(new Vector3(10, 10, 10));

            Assert.That(Double3.Distance(restored, expected), Is.LessThan(0.0001d));
        }

        /// <summary>Position-only following ignores the reference orientation during rotation conversion.</summary>
        /// <param name="inverse">Whether to convert a Unity rotation into source coordinates.</param>
        [TestCase(false, TestName = "PositionOnlyMode_ProjectsRotation")]
        [TestCase(true, TestName = "PositionOnlyMode_RestoresRotation")]
        public void PositionOnlyMode_ConvertsRotation(bool inverse)
        {
            ReferenceFrame frame = CreatePositionOnlyFrame();
            LocalProjection projection = ProjectionTestValues.Manual(frame);
            Quaternion unity = frame.UnityRotation * Quaternion.AngleAxis(90, Vector3.up);

            Quaternion result = inverse
                ? projection.ToSimulationRotation(unity)
                : projection.ToUnityRotation(frame.Rotation);

            Assert.That(Quaternion.Angle(result, inverse ? frame.Rotation : unity), Is.LessThan(0.05f));
        }

        /// <summary>The distance boundary includes positions exactly at the limit.</summary>
        [Test]
        public void MaxDistance_IncludesBoundary()
        {
            ReferenceFrame frame = CreateLimitedFrame();
            LocalProjection projection = ProjectionTestValues.Manual(frame);

            Vector3? position = projection.TryToUnityPosition(frame.Position + new Double3(3, 4, 0), out Vector3 unity)
                ? (Vector3?)unity
                : null;

            Assert.That(position, Is.EqualTo(new Vector3(504, 600, 703)));
        }

        /// <summary>A position outside the limit projects only after the limit is cleared.</summary>
        /// <param name="clearLimit">Whether to clear the limit before projecting.</param>
        [TestCase(false, TestName = "MaxDistance_RejectsPositionOutsideBoundary")]
        [TestCase(true, TestName = "ClearedMaxDistance_ProjectsPositionOutsideFormerBoundary")]
        public void MaxDistance_ControlsProjectionOutsideBoundary(bool clearLimit)
        {
            ReferenceFrame frame = CreateLimitedFrame();
            if (clearLimit)
            {
                frame.MaxDistance = null;
            }

            LocalProjection projection = ProjectionTestValues.Manual(frame);
            bool projected = projection.TryToUnityPosition(frame.Position + new Double3(3, 4.25, 0), out _);

            Assert.That(projected, Is.EqualTo(clearLimit));
        }

        /// <summary>Distance to a position uses the simulation coordinates at a large origin.</summary>
        [Test]
        public void DistanceTo_UsesSimulationDistance()
        {
            ReferenceFrame frame = CreateLimitedFrame();
            LocalProjection projection = ProjectionTestValues.Manual(frame);

            double distance = projection.DistanceTo(frame.Position + new Double3(3, 4.25, 0));

            Assert.That(distance, Is.GreaterThan(5d));
        }

        /// <summary>Clearing the distance limit retains a null setting.</summary>
        [Test]
        public void MaxDistance_CanBeCleared()
        {
            ReferenceFrame frame = CreateLimitedFrame();

            frame.MaxDistance = null;

            Assert.That(frame.MaxDistance, Is.Null);
        }

        /// <summary>Projection rejects offsets beyond the Unity or source numeric range.</summary>
        /// <param name="origin">The reference coordinate on the x axis.</param>
        /// <param name="position">The source coordinate on the x axis.</param>
        [TestCase(0d, 1e100, TestName = "Projection_RejectsFloatOverflow")]
        [TestCase(-double.MaxValue, double.MaxValue, TestName = "Projection_RejectsDoubleOverflow")]
        public void Projection_RejectsOverflow(double origin, double position)
        {
            ReferenceFrame frame = new ReferenceFrame { Position = new Double3(origin, 0, 0) };
            LocalProjection projection = ProjectionTestValues.Manual(frame);

            bool projected = projection.TryToUnityPosition(new Double3(position, 0, 0), out _);

            Assert.That(projected, Is.False);
        }

        /// <summary>Frame settings reject invalid distances, positions and rotations.</summary>
        /// <param name="configure">The invalid configuration operation.</param>
        [TestCaseSource(nameof(InvalidFrameConfiguration))]
        public void FrameConfiguration_RejectsInvalidInput(Action<ReferenceFrame> configure)
        {
            ReferenceFrame frame = new ReferenceFrame { Position = default };

            Assert.Throws<ArgumentOutOfRangeException>(() => configure(frame));
        }

        /// <summary>Projection methods reject invalid positions and rotations.</summary>
        /// <param name="convert">The conversion with invalid input.</param>
        [TestCaseSource(nameof(InvalidProjectionInputs))]
        public void Projection_RejectsInvalidInput(Action<LocalProjection> convert)
        {
            ReferenceFrame frame = new ReferenceFrame { Position = default };
            LocalProjection projection = ProjectionTestValues.Manual(frame);

            Assert.Throws<ArgumentOutOfRangeException>(() => convert(projection));
        }

        /// <summary>Valid nonunit quaternion assignments are normalized.</summary>
        /// <param name="unity">Whether to assign the Unity orientation.</param>
        [TestCase(false, TestName = "ReferenceRotation_NormalizesNonunitQuaternion")]
        [TestCase(true, TestName = "UnityRotation_NormalizesNonunitQuaternion")]
        public void Orientation_NormalizesNonunitQuaternion(bool unity)
        {
            ReferenceFrame frame = new ReferenceFrame();

            if (unity)
            {
                frame.UnityRotation = new Quaternion(0, 0, 0, 2);
            }
            else
            {
                frame.Rotation = new Quaternion(0, 0, 0, 4);
            }

            Assert.That(unity ? frame.UnityRotation : frame.Rotation, Is.EqualTo(Quaternion.identity));
        }

        private static IEnumerable<TestCaseData> ConversionsRequiringPosition()
        {
            yield return ProjectionCase("DefaultProjection_RejectsSimulationPosition",
                p => p.ToSimulationPosition(Vector3.zero));
            yield return ProjectionCase("DefaultProjection_RejectsUnityRotation", p => p.ToUnityRotation(Quaternion.identity));
            yield return ProjectionCase("DefaultProjection_RejectsSimulationRotation",
                p => p.ToSimulationRotation(Quaternion.identity));
            yield return ProjectionCase("DefaultProjection_RejectsDistance", p => p.DistanceTo(default));
        }

        private static IEnumerable<TestCaseData> InvalidFrameConfiguration()
        {
            yield return FrameCase("MaxDistance_RejectsZero", frame => frame.MaxDistance = 0d);
            yield return FrameCase("MaxDistance_RejectsInfinity", frame => frame.MaxDistance = double.PositiveInfinity);
            yield return FrameCase("UnityPosition_RejectsNaN", frame => frame.UnityPosition = new Vector3(float.NaN, 0f, 0f));
            yield return FrameCase("ReferenceRotation_RejectsZeroQuaternion", frame => frame.Rotation = default);
            yield return FrameCase("UnityRotation_RejectsNaN",
                frame => frame.UnityRotation = new Quaternion(0, 0, 0, float.NaN));
        }

        private static IEnumerable<TestCaseData> InvalidProjectionInputs()
        {
            yield return ProjectionCase("Projection_RejectsInfiniteUnityPosition",
                p => p.ToSimulationPosition(new Vector3(0, 0, float.PositiveInfinity)));
            yield return ProjectionCase("Projection_RejectsZeroSourceQuaternion", p => p.ToUnityRotation(default));
            yield return ProjectionCase("Projection_RejectsZeroUnityQuaternion", p => p.ToSimulationRotation(default));
        }

        private static TestCaseData ProjectionCase(string name, Action<LocalProjection> convert)
        {
            return new TestCaseData(convert).SetName(name);
        }

        private static TestCaseData FrameCase(string name, Action<ReferenceFrame> configure)
        {
            return new TestCaseData(configure).SetName(name);
        }

        private static ReferenceFrame CreateLargeRotatedFrame()
        {
            return new ReferenceFrame
            {
                Position = new Double3(1e12 + 0.125d, -1e12 + 0.25d, 1e12 + 0.5d),
                Rotation = new Quaternion(0f, 1f, 0f, 1f),
                UnityPosition = new Vector3(5f, 6f, 7f),
                UnityRotation = new Quaternion(0f, 0f, 1f, 1f)
            };
        }

        private static LocalProjection CreateGeographicProjection(bool eastNorthUp)
        {
            ReferenceFrame frame = new ReferenceFrame
            {
                Position = default,
                Coordinates = eastNorthUp ? CoordinateSystem.EastNorthUp : CoordinateSystem.NorthEastDown
            };
            return ProjectionTestValues.Manual(frame);
        }

        private static ReferenceFrame CreateCustomFrame(bool changed)
        {
            ReferenceFrame frame = new ReferenceFrame
            {
                Position = new Double3(1e12, -1e12, 1e12),
                Coordinates = SerializedAxes(Axis.NegativeX),
                Rotation = Quaternion.AngleAxis(90, Vector3.right),
                UnityPosition = new Vector3(5, 6, 7),
                UnityRotation = Quaternion.AngleAxis(90, Vector3.forward)
            };

            if (changed)
            {
                frame.Coordinates = SerializedAxes(Axis.PositiveX);
                frame.FollowRotation = false;
                frame.UnityRotation = Quaternion.identity;
            }

            return frame;
        }

        private static CoordinateSystem SerializedAxes(Axis lateral)
        {
            CoordinateSystem coordinates = new CoordinateSystem(Axis.NegativeZ, lateral, Axis.PositiveY);
            return JsonUtility.FromJson<CoordinateSystem>(JsonUtility.ToJson(coordinates));
        }

        private static Vector3 CustomUnityPosition(bool changed)
        {
            return changed ? new Vector3(7.75f, 26.25f, 11.5f) : new Vector3(25.25f, 10.5f, 4.25f);
        }

        private static ReferenceFrame CreatePositionOnlyFrame()
        {
            return new ReferenceFrame
            {
                Position = new Double3(1000, 2000, 3000),
                Coordinates = CoordinateSystem.NorthEastDown,
                Rotation = Quaternion.AngleAxis(90, Vector3.forward),
                UnityPosition = new Vector3(5, 6, 7),
                UnityRotation = Quaternion.AngleAxis(90, Vector3.forward),
                FollowRotation = false
            };
        }

        private static ReferenceFrame CreateLimitedFrame()
        {
            return new ReferenceFrame
            {
                Position = new Double3(1e12, 1e12, 1e12),
                UnityPosition = new Vector3(500f, 600f, 700f),
                MaxDistance = 5d,
                Coordinates = CoordinateSystem.NorthEastDown
            };
        }
    }
}
