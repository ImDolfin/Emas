using System;
using System.Globalization;
using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Verifies WGS84 input, Earth-centered storage and geographic recovery.</summary>
    public sealed class GeoPositionTests
    {
        /// <summary>Earth-centered axes and ellipsoidal height agree with equatorial and polar WGS84 landmarks.</summary>
        /// <param name="latitude">The landmark latitude in degrees.</param>
        /// <param name="longitude">The landmark longitude in degrees.</param>
        /// <param name="height">The landmark height in metres.</param>
        /// <param name="x">The expected Earth-centered X coordinate.</param>
        /// <param name="y">The expected Earth-centered Y coordinate.</param>
        /// <param name="z">The expected Earth-centered Z coordinate.</param>
        [TestCase(0, 0, 10, 6378147, 0, 0, TestName = "ToEarthCentered_MapsGreenwich")]
        [TestCase(0, 90, 0, 0, 6378137, 0, TestName = "ToEarthCentered_MapsEasternEquator")]
        [TestCase(90, 0, 0, 0, 0, 6356752.314245179, TestName = "ToEarthCentered_MapsNorthPole")]
        public void ToEarthCentered_MapsKnownLandmarks(
            double latitude, double longitude, double height, double x, double y, double z)
        {
            GeoPosition landmark = new GeoPosition(latitude, longitude, height);

            Double3 coordinates = landmark.ToEarthCentered();

            Assert.That(Double3.Distance(coordinates, new Double3(x, y, z)), Is.LessThan(1e-8));
        }

        /// <summary>The south pole uses latitude minus 90 and the canonical longitude of zero.</summary>
        [Test]
        public void FromEarthCentered_RecoversSouthPole()
        {
            Double3 southPole = new Double3(0, 0, -6356762.314245179);
            GeoPosition pole = GeoPosition.FromEarthCentered(southPole);

            Assert.That(
                new[] { pole.LatitudeDegrees + 90, pole.LongitudeDegrees, (pole.HeightMeters - 10) / 100 },
                Is.All.EqualTo(0).Within(1e-10));
        }

        /// <summary>Earth-centered conversion round-trips WGS84 positions at representative geographic extremes.</summary>
        /// <param name="latitude">The source latitude in degrees.</param>
        /// <param name="longitude">The source longitude in degrees.</param>
        /// <param name="height">The source height in metres.</param>
        [TestCase(-33.9, -179.9999, -400)]
        [TestCase(89.99999, 179.9999, 12000)]
        [TestCase(0, -180, 35786000)]
        public void EarthCenteredConversion_RoundTripsGlobalPositions(double latitude, double longitude, double height)
        {
            // Arrange
            GeoPosition position = new GeoPosition(latitude, longitude, height);

            // Act
            GeoPosition recovered = GeoPosition.FromEarthCentered(position.ToEarthCentered());

            // Assert
            Assert.That(new[]
            {
                Math.Abs(recovered.LatitudeDegrees - latitude) / 1e-10,
                Math.Abs(recovered.LongitudeDegrees - longitude) / 1e-10,
                Math.Abs(recovered.HeightMeters - height) / 1e-7
            }, Is.All.LessThanOrEqualTo(1));
        }

        /// <summary>
        /// ENU motion vectors rotate at their explicit tangent origin.
        /// </summary>
        /// <param name="latitude">The tangent origin latitude in degrees.</param>
        /// <param name="longitude">The tangent origin longitude in degrees.</param>
        /// <param name="height">The tangent origin height in metres.</param>
        /// <param name="x">The expected Earth-centered X component.</param>
        /// <param name="y">The expected Earth-centered Y component.</param>
        /// <param name="z">The expected Earth-centered Z component.</param>
        [TestCase(0, 0, 0, 3, 1, 2, TestName = "ToEarthCenteredVector_RotatesAtGreenwich")]
        [TestCase(0, 90, 1000, -1, 3, 2, TestName = "ToEarthCenteredVector_RotatesAtEasternEquator")]
        [TestCase(90, 0, -100, -2, 1, 3, TestName = "ToEarthCenteredVector_RotatesAtNorthPole")]
        public void ToEarthCenteredVector_RotatesAtSuppliedOrigin(
            double latitude, double longitude, double height, double x, double y, double z)
        {
            Double3 enu = new Double3(1, 2, 3);
            GeoPosition origin = new GeoPosition(latitude, longitude, height);

            Double3 rotated = origin.ToEarthCenteredVector(enu);

            Assert.That(Double3.Distance(rotated, new Double3(x, y, z)), Is.LessThan(1e-12));
        }

        /// <summary>Rotating a motion vector preserves its length.</summary>
        [Test]
        public void ToEarthCenteredVector_PreservesLength()
        {
            Double3 enu = new Double3(1, 2, 3);
            GeoPosition origin = new GeoPosition(52.520008, 13.404954, 40);

            Double3 rotated = origin.ToEarthCenteredVector(enu);

            Assert.That(Double3.Distance(rotated, default(Double3)),
                Is.EqualTo(Double3.Distance(enu, default(Double3))).Within(1e-12));
        }

        /// <summary>The tangent rotation is independent of the origin's height.</summary>
        [Test]
        public void ToEarthCenteredVector_IgnoresOriginHeight()
        {
            Double3 enu = new Double3(1, 2, 3);
            GeoPosition origin = new GeoPosition(52.520008, 13.404954, 40);
            GeoPosition raisedOrigin = new GeoPosition(origin.LatitudeDegrees, origin.LongitudeDegrees, 40000);

            Double3 rotated = origin.ToEarthCenteredVector(enu);
            Double3 rotatedAtAltitude = raisedOrigin.ToEarthCenteredVector(enu);

            Assert.That(rotatedAtAltitude, Is.EqualTo(rotated));
        }

        /// <summary>Vector conversion validates deserialized origins.</summary>
        [Test]
        public void ToEarthCenteredVector_RejectsMalformedOrigin()
        {
            // Arrange. Deserialization can bypass the validating constructor.
            GeoPosition invalid = JsonUtility.FromJson<GeoPosition>("{\"_latitudeDegrees\":100}");

            // Act and assert
            Assert.Throws<ArgumentOutOfRangeException>(() => invalid.ToEarthCenteredVector(new Double3(1, 2, 3)));
        }

        /// <summary>Vector conversion rejects unrepresentable results.</summary>
        [Test]
        public void ToEarthCenteredVector_RejectsOverflow()
        {
            Double3 extreme = new Double3(double.MaxValue, double.MaxValue, double.MaxValue);

            Assert.Throws<ArgumentOutOfRangeException>(() => new GeoPosition(0, 45, 0).ToEarthCenteredVector(extreme));
        }

        /// <summary>
        /// Serialized geographic values retain their physical location.
        /// </summary>
        [Test]
        public void Serialization_RetainsGeographicCoordinates()
        {
            // Arrange
            GeoPosition source = new GeoPosition(52.5, 13.25, 40.125);

            // Act
            GeoPosition copy = JsonUtility.FromJson<GeoPosition>(JsonUtility.ToJson(source));

            // Assert. Serialization retains the physical location.
            Assert.That(Double3.Distance(source.ToEarthCentered(), copy.ToEarthCentered()), Is.LessThan(1e-9));
        }

        /// <summary>The formatted pose keeps invariant decimal separators in a comma-decimal culture.</summary>
        [Test]
        public void Formatting_UsesInvariantGeographicUnits()
        {
            // Arrange
            GeoPosition pose = new GeoPosition(52.5, 13.25, 40.125);
            CultureInfo previous = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = new CultureInfo("de-DE");

                // Act
                string text = pose.ToString();

                // Assert
                Assert.That(text, Is.EqualTo("(52.5 deg, 13.25 deg, 40.125 m)"));
            }
            finally
            {
                CultureInfo.CurrentCulture = previous;
            }
        }

        /// <summary>Geographic coordinates must be finite and within WGS84 bounds.</summary>
        /// <param name="latitude">The proposed latitude in degrees.</param>
        /// <param name="longitude">The proposed longitude in degrees.</param>
        /// <param name="height">The proposed height in metres.</param>
        [TestCase(91, 0, 0, TestName = "Constructor_RejectsOutOfRangeLatitude")]
        [TestCase(0, -181, 0, TestName = "Constructor_RejectsOutOfRangeLongitude")]
        [TestCase(double.NaN, 0, 0, TestName = "Constructor_RejectsNaNLatitude")]
        [TestCase(0, 0, double.PositiveInfinity, TestName = "Constructor_RejectsInfiniteHeight")]
        public void Constructor_RejectsInvalidCoordinates(double latitude, double longitude, double height)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new GeoPosition(latitude, longitude, height));
        }

        /// <summary>The Earth's center has no geographic coordinates.</summary>
        [Test]
        public void FromEarthCentered_RejectsEarthCenter()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => GeoPosition.FromEarthCentered(default));
        }

        /// <summary>Point conversion validates deserialized coordinates.</summary>
        [Test]
        public void ToEarthCentered_RejectsMalformedCoordinates()
        {
            // Arrange. Serialized data can reach conversion without calling the validating constructor.
            GeoPosition invalid = JsonUtility.FromJson<GeoPosition>("{\"_latitudeDegrees\":100}");

            // Act and assert
            Assert.Throws<ArgumentOutOfRangeException>(() => invalid.ToEarthCentered());
        }
    }
}
