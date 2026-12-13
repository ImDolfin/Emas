using System;
using System.Collections.Generic;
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
        /// <param name="check">The observed result to verify.</param>
        [TestCase("InitialHeight")]
        [TestCase("StationaryEcefAfterMove")]
        [TestCase("LocalHeightAfterMove")]
        [TestCase("DateLineEast")]
        [TestCase("DateLineHeight")]
        [TestCase("DateLineInverse")]
        public void ReferenceMovement_RebuildsTangentAxesAcrossTheGlobe(string check)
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

            if (check == "InitialHeight")
            {
                Assert.That(initial ? Vector3.Distance(initialLocal, new Vector3(0, 10, 0)) : float.PositiveInfinity,
                    Is.LessThan(0.0001f));
                return;
            }
            frame.GeographicPosition = new GeoPosition(0, 90, 0);
            LocalProjection moved = ProjectionTestValues.Manual(frame);
            bool stationaryProjected = moved.TryToUnityPosition(stationary, out Vector3 far);
            bool nearProjected = moved.TryToUnityPosition(new GeoPosition(0, 90, 10), out Vector3 near);

            switch (check)
            {
                case "StationaryEcefAfterMove":
                    Assert.That(stationaryProjected ? Vector3.Distance(far, new Vector3(-6378147, -6378137, 0))
                        : float.PositiveInfinity, Is.LessThan(1));
                    return;
                case "LocalHeightAfterMove":
                    Assert.That(nearProjected ? Vector3.Distance(near, initialLocal) : float.PositiveInfinity,
                        Is.LessThan(0.0001f));
                    return;
            }
            frame.GeographicPosition = new GeoPosition(0, 179.9999, 0);
            LocalProjection dateLine = ProjectionTestValues.Manual(frame);
            bool dateLineProjected = dateLine.TryToUnityPosition(acrossDateLine, out Vector3 across);
            Double3 restored = dateLine.ToGeographicPosition(across).ToEarthCentered();

            // Assert
            switch (check)
            {
                case "DateLineEast":
                    Assert.That(dateLineProjected ? across.x : float.PositiveInfinity, Is.EqualTo(22.263898).Within(0.0001));
                    break;
                case "DateLineHeight":
                    Assert.That(dateLineProjected ? Math.Abs(across.y) : float.PositiveInfinity, Is.LessThan(0.0001));
                    break;
                case "DateLineInverse":
                    Assert.That(Double3.Distance(restored, acrossDateLine.ToEarthCentered()), Is.LessThan(0.00001));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
            }
        }

        /// <summary>
        /// Geographic projection preserves small displacements, placement, inverse conversion and distance limits.
        /// </summary>
        /// <param name="check">The observed result to verify.</param>
        [TestCase("EarthCenteredRoundTrip")]
        [TestCase("GeographicRoundTrip")]
        [TestCase("LocalDistance")]
        [TestCase("OutsideRange")]
        [TestCase("ReferenceHeight")]
        public void PlacementAndRange_PreserveDoublePrecisionAndRoundTripNearAPole(string check)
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
            switch (check)
            {
                case "EarthCenteredRoundTrip":
                    Assert.That(projectedEarthCentered ? Vector3.Distance(fromEarthCentered, expected) : float.PositiveInfinity,
                        Is.LessThan(0.00001f));
                    break;
                case "GeographicRoundTrip":
                    Assert.That(projectedGeographic ? Vector3.Distance(fromGeographic, expected) : float.PositiveInfinity,
                        Is.LessThan(0.00001f));
                    break;
                case "LocalDistance":
                    Assert.That(distance, Is.EqualTo(Vector3.Distance(expected, frame.UnityPosition)).Within(0.00001));
                    break;
                case "OutsideRange":
                    Assert.That(projectedOutside, Is.False);
                    break;
                case "ReferenceHeight":
                    Assert.That(frame.GeographicPosition.HeightMeters, Is.EqualTo(1000).Within(1e-7));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
            }
        }

        /// <summary>
        /// Attitudes use each entity's tangent plane, selected axes and the optional reference attitude cancellation.
        /// </summary>
        /// <param name="check">The observed result to verify.</param>
        [TestCase("FixedAxesForward")]
        [TestCase("FixedAxesInverse")]
        [TestCase("FollowingAtOrigin")]
        [TestCase("FollowingAtEntity")]
        [TestCase("ImplicitLocationForward")]
        [TestCase("ImplicitLocationInverse")]
        [TestCase("AircraftBanking")]
        [TestCase("GeographicRotationSpace")]
        public void Attitudes_AccountForEntityLocationAndFollowOrientation(string check)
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

            switch (check)
            {
                case "FixedAxesForward":
                    Assert.That(Quaternion.Angle(fixedRotation, expected), Is.LessThan(0.05f));
                    return;
                case "FixedAxesInverse":
                    Assert.That(Quaternion.Angle(fixedRestored, attitude), Is.LessThan(0.05f));
                    return;
            }
            frame.FollowRotation = true;
            LocalProjection following = ProjectionTestValues.Manual(frame);
            Quaternion atOrigin = following.ToUnityRotation(attitude, frame.GeographicPosition);
            Quaternion projected = following.ToUnityRotation(attitude, east);
            Quaternion restored = following.ToSimulationRotation(projected, east);
            Quaternion expectedAtOrigin = frame.UnityRotation;
            Quaternion withoutLocation = following.ToUnityRotation(attitude);
            Quaternion withoutLocationRestored = following.ToSimulationRotation(expectedAtOrigin);

            switch (check)
            {
                case "FollowingAtOrigin":
                    Assert.That(Quaternion.Angle(atOrigin, expectedAtOrigin), Is.LessThan(0.05f));
                    return;
                case "FollowingAtEntity":
                    Assert.That(Quaternion.Angle(restored, attitude), Is.LessThan(0.05f));
                    return;
                case "ImplicitLocationForward":
                    Assert.That(Quaternion.Angle(withoutLocation, expectedAtOrigin), Is.LessThan(0.05f));
                    return;
                case "ImplicitLocationInverse":
                    Assert.That(Quaternion.Angle(withoutLocationRestored, attitude), Is.LessThan(0.05f));
                    return;
            }

            // Aircraft angles retain their meaning when the source axes are North/East/Down.
            frame.UnityRotation = Quaternion.identity;
            frame.SetGeographicRotation(90, 30, 90);
            bool projectedBanked = ProjectionTestValues.Manual(frame)
                .TryToUnityPosition(new GeoPosition(0, 0, 10), out Vector3 banked);


            // Assert
            switch (check)
            {
                case "AircraftBanking":
                    float bankedError = projectedBanked
                        ? Vector3.Distance(banked, new Vector3(-8.660254f, 0, 5))
                        : float.PositiveInfinity;
                    Assert.That(bankedError, Is.LessThan(0.0001f));
                    break;
                case "GeographicRotationSpace":
                    Assert.That(frame.RotationSpace, Is.EqualTo(RotationSpace.Geographic));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
            }
        }

        /// <summary>
        /// ECEF attitudes honor source body axes and round-trip through scene alignment and reference following.
        /// </summary>
        /// <param name="check">The observed result to verify.</param>
        [TestCase("NorthEastDown")]
        [TestCase("EastNorthUp")]
        [TestCase("ForwardLeftUp")]
        [TestCase("ForwardLeftUpInverse")]
        [TestCase("AlignedBank")]
        [TestCase("AlignedBankInverse")]
        [TestCase("EarthCenteredSpace")]
        [TestCase("RetainedEarthCenteredRotation")]
        [TestCase("FollowingAlignsToUnity")]
        [TestCase("MovingOriginAlignsToUnity")]
        [TestCase("MovingOriginInverse")]
        [TestCase("SourceRotationResetsSpace")]
        public void EarthCenteredAttitudes_ConvertBodyFramesAndManualReference(string check)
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

            switch (check)
            {
                case "NorthEastDown":
                    Assert.That(Quaternion.Angle(convertedNed, Quaternion.identity), Is.LessThan(0.05f));
                    return;
                case "EastNorthUp":
                    Assert.That(Quaternion.Angle(convertedEnu, Quaternion.identity), Is.LessThan(0.05f));
                    return;
                case "ForwardLeftUp":
                    Assert.That(Quaternion.Angle(convertedFlu, Quaternion.identity), Is.LessThan(0.05f));
                    return;
                case "ForwardLeftUpInverse":
                    Assert.That(Quaternion.Angle(restoredFlu, fluBody), Is.LessThan(0.05f));
                    return;
            }
            frame.UnityRotation = Quaternion.Euler(10, 20, 30);
            Quaternion sceneRotation = frame.UnityRotation;
            Quaternion expected = sceneRotation * Quaternion.AngleAxis(-30, Vector3.forward);
            LocalProjection aligned = ProjectionTestValues.Manual(frame);
            Quaternion sceneBank = aligned.ToUnityEarthCenteredRotation(banked, ned);
            Quaternion restoredBank = aligned.ToEarthCenteredRotation(expected, ned);

            switch (check)
            {
                case "AlignedBank":
                    Assert.That(Quaternion.Angle(sceneBank, expected), Is.LessThan(0.05f));
                    return;
                case "AlignedBankInverse":
                    Assert.That(Quaternion.Angle(restoredBank, banked), Is.LessThan(0.05f));
                    return;
            }

            frame.SetEarthCenteredRotation(banked);
            frame.FollowRotation = true;
            RotationSpace followedSpace = frame.RotationSpace;
            Quaternion followedRotation = frame.Rotation;
            Quaternion followed = ProjectionTestValues.Manual(frame).ToUnityEarthCenteredRotation(banked, ned);

            switch (check)
            {
                case "EarthCenteredSpace":
                    Assert.That(followedSpace, Is.EqualTo(RotationSpace.EarthCentered));
                    return;
                case "RetainedEarthCenteredRotation":
                    Assert.That(Quaternion.Angle(followedRotation, banked), Is.LessThan(0.05f));
                    return;
                case "FollowingAlignsToUnity":
                    Assert.That(Quaternion.Angle(followed, sceneRotation), Is.LessThan(0.05f));
                    return;
            }
            frame.GeographicPosition = new GeoPosition(0, 90, 0);
            LocalProjection moved = ProjectionTestValues.Manual(frame);
            Quaternion movedRotation = moved.ToUnityEarthCenteredRotation(banked, ned);
            Quaternion movedRestored = moved.ToEarthCenteredRotation(sceneRotation, ned);

            switch (check)
            {
                case "MovingOriginAlignsToUnity":
                    Assert.That(Quaternion.Angle(movedRotation, sceneRotation), Is.LessThan(0.05f));
                    return;
                case "MovingOriginInverse":
                    Assert.That(Quaternion.Angle(movedRestored, banked), Is.LessThan(0.05f));
                    return;
            }
            frame.Rotation = Quaternion.identity;

            // Assert
            if (check != "SourceRotationResetsSpace")
            {
                throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
            }

            Assert.That(frame.RotationSpace, Is.EqualTo(RotationSpace.Source));
        }

        /// <summary>Geographic and Earth-centered frame operations reject Cartesian references.</summary>
        /// <param name="configure">The operation requiring a geographic frame.</param>
        [TestCaseSource(nameof(GeographicSpaceRequirements))]
        public void CartesianFrame_RejectsGeographicOperation(Action<ReferenceFrame> configure)
        {
            ReferenceFrame frame = new ReferenceFrame();

            Assert.Throws<InvalidOperationException>(() => configure(frame));
        }

        /// <summary>Geographic projection operations require a configured reference position.</summary>
        /// <param name="convert">The operation requiring a reference position.</param>
        [TestCaseSource(nameof(GeographicPositionRequirements))]
        public void GeographicProjection_RequiresPosition(Action<LocalProjection> convert)
        {
            ReferenceFrame frame = new ReferenceFrame { Space = ReferenceSpace.Geographic };
            LocalProjection projection = ProjectionTestValues.Manual(frame);

            Assert.Throws<InvalidOperationException>(() => convert(projection));
        }

        /// <summary>Earth-centered rotation operations reject invalid body frames.</summary>
        /// <param name="convert">The operation using invalid body axes.</param>
        [TestCaseSource(nameof(InvalidBodyAxes))]
        public void EarthCenteredAttitude_RejectsInvalidBodyAxes(Action<ReferenceFrame> convert)
        {
            ReferenceFrame frame = CreateEarthCenteredFrame();

            Assert.Throws<ArgumentException>(() => convert(frame));
        }

        /// <summary>A frame rejects a reference-space value outside the supported enum.</summary>
        [Test]
        public void Frame_RejectsUnknownReferenceSpace()
        {
            ReferenceFrame frame = new ReferenceFrame();

            Assert.Throws<ArgumentOutOfRangeException>(() => frame.Space = (ReferenceSpace)42);
        }

        /// <summary>A geographic frame rejects Earth-centered origins without a valid geodetic position.</summary>
        [Test]
        public void GeographicFrame_RejectsInvalidEarthCenteredOrigin()
        {
            ReferenceFrame frame = new ReferenceFrame { Space = ReferenceSpace.Geographic };

            Assert.Throws<ArgumentOutOfRangeException>(() => frame.Position = default);
        }

        /// <summary>Forward geographic projection returns false before a reference position is set.</summary>
        [Test]
        public void GeographicProjection_RejectsPositionWithoutOrigin()
        {
            ReferenceFrame frame = new ReferenceFrame { Space = ReferenceSpace.Geographic };

            bool projected = ProjectionTestValues.Manual(frame).TryToUnityPosition(new GeoPosition(), out _);

            Assert.That(projected, Is.False);
        }

        /// <summary>A geographic projection rejects an Earth-centered zero vector.</summary>
        [Test]
        public void GeographicProjection_RejectsInvalidEarthCenteredPosition()
        {
            ReferenceFrame frame = CreateEarthCenteredFrame();

            bool projected = ProjectionTestValues.Manual(frame).TryToUnityPosition(default(Double3), out _);

            Assert.That(projected, Is.False);
        }

        /// <summary>Assigning a geographic origin marks the reference position available.</summary>
        [Test]
        public void GeographicOrigin_MarksReferencePositionAvailable()
        {
            ReferenceFrame frame = new ReferenceFrame { Space = ReferenceSpace.Geographic };

            frame.GeographicPosition = new GeoPosition(0, 0, 0);

            Assert.That(frame.HasPosition, Is.True);
        }

        /// <summary>Geographic attitude angles must be finite.</summary>
        [Test]
        public void GeographicRotation_RejectsInfiniteAngle()
        {
            ReferenceFrame frame = CreateEarthCenteredFrame();

            Assert.Throws<ArgumentOutOfRangeException>(() => frame.SetGeographicRotation(double.PositiveInfinity, 0, 0));
        }

        /// <summary>An invalid geographic attitude leaves the current attitude intact.</summary>
        [Test]
        public void GeographicRotationFailure_RetainsAttitude()
        {
            ReferenceFrame frame = CreateEarthCenteredFrame();
            frame.Coordinates = CoordinateSystem.NorthEastDown;
            frame.SetGeographicRotation(90, 30, 90);
            Quaternion initial = frame.Rotation;

            IgnoreInvalidRotation(() => frame.SetGeographicRotation(double.PositiveInfinity, 0, 0));

            Assert.That(Quaternion.Angle(frame.Rotation, initial), Is.LessThan(0.05f));
        }

        /// <summary>Earth-centered reference quaternions must be finite.</summary>
        [Test]
        public void EarthCenteredRotation_RejectsNonFiniteQuaternion()
        {
            ReferenceFrame frame = CreateEarthCenteredFrame();

            Assert.Throws<ArgumentOutOfRangeException>(() => frame.SetEarthCenteredRotation(InvalidRotation()));
        }

        /// <summary>An invalid Earth-centered quaternion leaves the reference rotation space intact.</summary>
        [Test]
        public void EarthCenteredRotationFailure_RetainsRotationSpace()
        {
            ReferenceFrame frame = CreateEarthCenteredFrame();

            IgnoreInvalidRotation(() => frame.SetEarthCenteredRotation(InvalidRotation()));

            Assert.That(frame.RotationSpace, Is.EqualTo(RotationSpace.EarthCentered));
        }

        /// <summary>An invalid Earth-centered quaternion leaves the reference attitude intact.</summary>
        [Test]
        public void EarthCenteredRotationFailure_RetainsAttitude()
        {
            ReferenceFrame frame = CreateEarthCenteredFrame();
            Quaternion north = Quaternion.AngleAxis(-90, Vector3.up);

            IgnoreInvalidRotation(() => frame.SetEarthCenteredRotation(InvalidRotation()));

            Quaternion actual = ProjectionTestValues.Manual(frame)
                .ToUnityEarthCenteredRotation(north, CoordinateSystem.NorthEastDown);
            Assert.That(Quaternion.Angle(actual, Quaternion.identity), Is.LessThan(0.05f));
        }

        private static IEnumerable<TestCaseData> GeographicSpaceRequirements()
        {
            yield return FrameOperation("CartesianFrame_RejectsGeographicOrigin", frame => frame.GeographicPosition = default);
            yield return FrameOperation("CartesianFrame_RejectsGeographicAttitude",
                frame => frame.SetGeographicRotation(0, 0, 0));
            yield return FrameOperation("CartesianFrame_RejectsEarthCenteredAttitude",
                frame => frame.SetEarthCenteredRotation(Quaternion.identity));
            yield return FrameOperation("CartesianProjection_RejectsGeographicPosition",
                frame => ProjectionTestValues.Manual(frame).TryToUnityPosition(new GeoPosition(), out _));
        }

        private static IEnumerable<TestCaseData> GeographicPositionRequirements()
        {
            Action<LocalProjection> position = projection => projection.ToGeographicPosition(Vector3.zero);
            yield return new TestCaseData(position).SetName("GeographicProjection_RejectsInverseWithoutOrigin");
            Action<LocalProjection> rotation = projection => projection.ToUnityRotation(Quaternion.identity, new GeoPosition());
            yield return new TestCaseData(rotation).SetName("GeographicProjection_RejectsRotationWithoutOrigin");
        }

        private static IEnumerable<TestCaseData> InvalidBodyAxes()
        {
            yield return FrameOperation("EarthCenteredRotation_RejectsUnityBodyAxes",
                frame => frame.SetEarthCenteredRotation(Quaternion.identity, CoordinateSystem.Unity));
            yield return FrameOperation("EarthCenteredForwardConversion_RejectsUndefinedBodyAxes", frame =>
                ProjectionTestValues.Manual(frame).ToUnityEarthCenteredRotation(Quaternion.identity, default(CoordinateSystem)));
            yield return FrameOperation("EarthCenteredInverseConversion_RejectsUnityBodyAxes", frame =>
                ProjectionTestValues.Manual(frame).ToEarthCenteredRotation(Quaternion.identity, CoordinateSystem.Unity));
        }

        private static TestCaseData FrameOperation(string name, Action<ReferenceFrame> operation)
        {
            return new TestCaseData(operation).SetName(name);
        }

        private static ReferenceFrame CreateEarthCenteredFrame()
        {
            ReferenceFrame frame = new ReferenceFrame
            {
                Space = ReferenceSpace.Geographic,
                GeographicPosition = new GeoPosition(0, 0, 0)
            };
            frame.SetEarthCenteredRotation(Quaternion.AngleAxis(-90, Vector3.up));
            return frame;
        }

        private static Quaternion InvalidRotation()
        {
            return new Quaternion(0, 0, float.NaN, 1);
        }

        private static void IgnoreInvalidRotation(Action assign)
        {
            try
            {
                assign();
            }
            catch (ArgumentOutOfRangeException)
            {
            }
        }
    }
}
