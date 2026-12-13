using System;
using NUnit.Framework;

namespace Emas.Tests
{
    /// <summary>
    /// Verifies spatial arithmetic retains useful precision over large and small distances.
    /// </summary>
    public sealed class Double3Tests
    {
        /// <summary>
        /// Subtraction preserves fractional differences at large origins.
        /// </summary>
        [Test]
        public void Subtraction_PreservesFractionalOffsetsAtLargeCoordinates()
        {
            // Arrange. The points are close together despite their large absolute coordinates.
            Double3 origin = new Double3(1e12 + 0.125d, -1e12 + 0.25d, 1e12 + 0.5d);
            Double3 position = new Double3(1e12 + 20.375d, -1e12 + 4.5d, 1e12 - 0.25d);

            // Act
            Double3 offset = position - origin;

            // Assert
            Assert.That(offset, Is.EqualTo(new Double3(20.25d, 4.25d, -0.75d)));
        }

        /// <summary>Addition preserves a fractional offset at a large origin.</summary>
        [Test]
        public void Addition_PreservesFractionalOffsetsAtLargeCoordinates()
        {
            Double3 origin = new Double3(1e12 + 0.125d, -1e12 + 0.25d, 1e12 + 0.5d);
            Double3 offset = new Double3(20.25d, 4.25d, -0.75d);
            Double3 position = new Double3(1e12 + 20.375d, -1e12 + 4.5d, 1e12 - 0.25d);

            Double3 reconstructed = origin + offset;

            Assert.That(reconstructed, Is.EqualTo(position));
        }

        /// <summary>Distance measures local offsets at a large origin.</summary>
        /// <param name="x">The offset along the first axis.</param>
        /// <param name="y">The offset along the second axis.</param>
        /// <param name="expected">The expected distance.</param>
        [TestCase(3d, 4d, 5d, TestName = "Distance_MeasuresNearbyPointsAtLargeCoordinates")]
        [TestCase(0d, 0d, 0d, TestName = "Distance_IsZeroForIdenticalPoints")]
        public void Distance_MeasuresLocalOffsets(double x, double y, double expected)
        {
            Double3 origin = new Double3(1e12 + 0.125d, -1e12 + 0.25d, 1e12 + 0.5d);
            Double3 position = origin + new Double3(x, y, 0d);

            double distance = Double3.Distance(origin, position);

            Assert.That(distance, Is.EqualTo(expected));
        }

        /// <summary>Representable extreme coordinates retain their values.</summary>
        /// <param name="value">The finite coordinate to store.</param>
        [TestCase(double.MinValue, TestName = "Constructor_PreservesMinimumFiniteCoordinate")]
        [TestCase(double.Epsilon, TestName = "Constructor_PreservesSubnormalCoordinate")]
        public void Constructor_PreservesFiniteExtremes(double value)
        {
            Double3 point = new Double3(value, value, value);

            Assert.That(new[] { point.X, point.Y, point.Z }, Is.All.EqualTo(value));
        }

        /// <summary>Signed zero keeps its sign bit.</summary>
        [Test]
        public void Constructor_PreservesSignedZero()
        {
            Double3 point = new Double3(0d, 0d, -0d);

            Assert.That(BitConverter.DoubleToInt64Bits(point.Z), Is.EqualTo(long.MinValue));
        }

        /// <summary>A point cannot contain any nonfinite coordinate.</summary>
        /// <param name="x">The first proposed coordinate.</param>
        /// <param name="y">The second proposed coordinate.</param>
        /// <param name="z">The third proposed coordinate.</param>
        [TestCase(double.NaN, 0d, 0d, TestName = "Constructor_RejectsNaNCoordinate")]
        [TestCase(0d, double.PositiveInfinity, 0d, TestName = "Constructor_RejectsPositiveInfinityCoordinate")]
        [TestCase(0d, 0d, double.NegativeInfinity, TestName = "Constructor_RejectsNegativeInfinityCoordinate")]
        public void Constructor_RejectsNonfiniteCoordinates(double x, double y, double z)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new Double3(x, y, z));
        }

        /// <summary>Addition rejects an unrepresentable result.</summary>
        [Test]
        public void Addition_RejectsOverflow()
        {
            Double3 largest = new Double3(double.MaxValue, 0d, 0d);

            Assert.Throws<ArgumentOutOfRangeException>(() => { _ = largest + largest; });
        }

        /// <summary>Scalar multiplication rejects a nonfinite result.</summary>
        /// <param name="x">The first coordinate to scale.</param>
        /// <param name="scale">The scalar multiplier.</param>
        [TestCase(double.MaxValue, 2d, TestName = "Multiplication_RejectsOverflow")]
        [TestCase(0d, double.NaN, TestName = "Multiplication_RejectsNaNScale")]
        public void Multiplication_RejectsNonfiniteResults(double x, double scale)
        {
            Double3 point = new Double3(x, 0d, 0d);

            Assert.Throws<ArgumentOutOfRangeException>(() => { _ = point * scale; });
        }

        /// <summary>
        /// Distance avoids overflow or underflow from squaring large or small representable offsets.
        /// </summary>
        /// <param name="x">The first offset component.</param>
        /// <param name="y">The second offset component.</param>
        /// <param name="expected">The expected distance.</param>
        /// <param name="tolerance">The allowable absolute error.</param>
        [TestCase(3e200, 4e200, 5e200, 1e185, TestName = "Distance_HandlesLargeOffsetsWithoutIntermediateOverflow")]
        [TestCase(3e-200, 4e-200, 5e-200, 1e-215, TestName = "Distance_HandlesSmallOffsetsWithoutIntermediateUnderflow")]
        public void Distance_HandlesExtremeRepresentableOffsets(double x, double y, double expected, double tolerance)
        {
            Double3 offset = new Double3(x, y, 0d);

            double distance = Double3.Distance(default, offset);

            Assert.That(distance, Is.EqualTo(expected).Within(tolerance));
        }

        /// <summary>An unrepresentable distance is positive infinity.</summary>
        [Test]
        public void Distance_ReturnsInfinityForUnrepresentableResult()
        {
            Double3 farRight = new Double3(double.MaxValue, 0d, 0d);
            Double3 farLeft = new Double3(-double.MaxValue, 0d, 0d);

            double distance = Double3.Distance(farRight, farLeft);

            Assert.That(distance, Is.EqualTo(double.PositiveInfinity));
        }

    }
}
