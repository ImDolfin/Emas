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
        [Test]
        public void EarthCenteredConversion_MapsKnownLandmarks()
        {
            // Arrange. Use landmarks with known WGS84 coordinates.
            GeoPosition greenwich = new GeoPosition(0, 0, 10);
            GeoPosition equatorEast = new GeoPosition(0, 90, 0);
            GeoPosition northPole = new GeoPosition(90, 0, 0);
            Double3 southPole = new Double3(0, 0, -6356762.314245179);

            // Act
            Double3 greenwichCoordinates = greenwich.ToEarthCentered();
            Double3 easternCoordinates = equatorEast.ToEarthCentered();
            Double3 northCoordinates = northPole.ToEarthCentered();
            GeoPosition pole = GeoPosition.FromEarthCentered(southPole);

            // Assert. Each landmark maps to its expected Earth-centered axis and height.
            Assert.That(Double3.Distance(greenwichCoordinates, new Double3(6378147, 0, 0)), Is.LessThan(1e-8));
            Assert.That(Double3.Distance(easternCoordinates, new Double3(0, 6378137, 0)), Is.LessThan(1e-8));
            Assert.That(Double3.Distance(northCoordinates, new Double3(0, 0, 6356752.314245179)), Is.LessThan(1e-8));
            Assert.That(pole.LatitudeDegrees, Is.EqualTo(-90));
            Assert.That(pole.LongitudeDegrees, Is.Zero);
            Assert.That(pole.HeightMeters, Is.EqualTo(10).Within(1e-8));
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
            Assert.That(recovered.LatitudeDegrees, Is.EqualTo(latitude).Within(1e-10));
            Assert.That(recovered.LongitudeDegrees, Is.EqualTo(longitude).Within(1e-10));
            Assert.That(recovered.HeightMeters, Is.EqualTo(height).Within(1e-7));
        }

        /// <summary>
        /// ENU motion vectors rotate at their explicit tangent origin without translation, height dependence or an east/up/north
        /// axis swap.
        /// </summary>
        [Test]
        public void EarthCenteredVectors_RotateEastNorthUpAtTheSuppliedOrigin()
        {
            // Arrange. Use distinct components to expose any axis swap.
            Double3 enu = new Double3(1, 2, 3);
            GeoPosition greenwich = new GeoPosition(0, 0, 0);
            GeoPosition equatorEast = new GeoPosition(0, 90, 1000);
            GeoPosition northPole = new GeoPosition(90, 0, -100);
            GeoPosition origin = new GeoPosition(52.520008, 13.404954, 40);
            GeoPosition raisedOrigin = new GeoPosition(origin.LatitudeDegrees, origin.LongitudeDegrees, 40000);

            // Act
            Double3 greenwichVector = greenwich.ToEarthCenteredVector(enu);
            Double3 equatorEastVector = equatorEast.ToEarthCenteredVector(enu);
            Double3 northPoleVector = northPole.ToEarthCenteredVector(enu);
            Double3 rotated = origin.ToEarthCenteredVector(enu);
            Double3 rotatedAtAltitude = raisedOrigin.ToEarthCenteredVector(enu);

            // Assert. The tangent axes depend on latitude and longitude and preserve length at any height.
            Assert.That(Double3.Distance(greenwichVector, new Double3(3, 1, 2)), Is.LessThan(1e-12));
            Assert.That(Double3.Distance(equatorEastVector, new Double3(-1, 3, 2)), Is.LessThan(1e-12));
            Assert.That(Double3.Distance(northPoleVector, new Double3(-2, 1, 3)), Is.LessThan(1e-12));
            Assert.That(Double3.Distance(rotated, default(Double3)),
                Is.EqualTo(Double3.Distance(enu, default(Double3))).Within(1e-12));
            Assert.That(rotatedAtAltitude, Is.EqualTo(rotated));
        }

        /// <summary>Vector conversion rejects malformed origins and results that cannot be represented.</summary>
        [Test]
        public void EarthCenteredVectors_RejectInvalidConversionInputs()
        {
            // Arrange. Deserialization can bypass the validating constructor.
            GeoPosition invalid = JsonUtility.FromJson<GeoPosition>("{\"_latitudeDegrees\":100}");
            Double3 extreme = new Double3(double.MaxValue, double.MaxValue, double.MaxValue);

            // Act and assert
            Assert.Throws<ArgumentOutOfRangeException>(() => invalid.ToEarthCenteredVector(new Double3(1, 2, 3)));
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

        /// <summary>
        /// Invalid WGS84 readings and undefined Earth-center conversions fail before they can enter projection.
        /// </summary>
        [Test]
        public void InvalidReadings_AreRejectedIncludingSerializedInput()
        {
            // Arrange. Serialized data can reach conversion without calling the validating constructor.
            GeoPosition invalid = JsonUtility.FromJson<GeoPosition>("{\"_latitudeDegrees\":100}");

            // Act and assert. Both constructed and deserialized invalid readings are rejected.
            Assert.Throws<ArgumentOutOfRangeException>(() => new GeoPosition(91, 0, 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => new GeoPosition(0, -181, 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => new GeoPosition(double.NaN, 0, 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => new GeoPosition(0, 0, double.PositiveInfinity));
            Assert.Throws<ArgumentOutOfRangeException>(() => GeoPosition.FromEarthCentered(default));
            Assert.Throws<ArgumentOutOfRangeException>(() => invalid.ToEarthCentered());
        }
    }
}
