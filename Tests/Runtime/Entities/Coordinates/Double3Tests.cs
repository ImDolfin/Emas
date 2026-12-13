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
        /// Nearby arithmetic and distance retain fractional differences at large origins without float conversion.
        /// </summary>
        [Test]
        public void NearbyArithmetic_PreservesFractionalOffsetsAtLargeCoordinates()
        {
            // Arrange. The points are close together despite their large absolute coordinates.
            Double3 origin = new Double3(1e12 + 0.125d, -1e12 + 0.25d, 1e12 + 0.5d);
            Double3 position = new Double3(1e12 + 20.375d, -1e12 + 4.5d, 1e12 - 0.25d);

            // Act
            Double3 offset = position - origin;
            Double3 reconstructed = origin + offset;
            double nearbyDistance = Double3.Distance(origin, origin + new Double3(3d, 4d, 0d));
            double samePointDistance = Double3.Distance(origin, origin);

            // Assert. Arithmetic preserves the local offsets and the original position.
            Assert.That(offset.X, Is.EqualTo(20.25d));
            Assert.That(offset.Y, Is.EqualTo(4.25d));
            Assert.That(offset.Z, Is.EqualTo(-0.75d));
            Assert.That(reconstructed, Is.EqualTo(position));
            Assert.That(nearbyDistance, Is.EqualTo(5d));
            Assert.That(samePointDistance, Is.Zero);
        }

        /// <summary>Representable extreme coordinates retain their values.</summary>
        [Test]
        public void Coordinates_PreserveFiniteExtremes()
        {
            // Arrange. Include a subnormal value and signed zero.
            double smallest = double.Epsilon;

            // Act
            Double3 finiteLimits = new Double3(double.MinValue, smallest, -0d);

            // Assert. Finite extremes and signed zero do not get normalized away.
            Assert.That(finiteLimits.X, Is.EqualTo(double.MinValue));
            Assert.That(finiteLimits.Y, Is.EqualTo(double.Epsilon));
            Assert.That(BitConverter.DoubleToInt64Bits(finiteLimits.Z), Is.EqualTo(long.MinValue));

        }

        /// <summary>Invalid input or an arithmetic overflow cannot create a nonfinite point.</summary>
        [Test]
        public void Coordinates_RejectNonfiniteValuesAndArithmeticOverflow()
        {
            // Arrange. Use a valid operand whose calculated result is unrepresentable.
            Double3 largest = new Double3(double.MaxValue, 0d, 0d);

            // Act and assert
            Assert.Throws<ArgumentOutOfRangeException>(() => new Double3(double.NaN, 0d, 0d));
            Assert.Throws<ArgumentOutOfRangeException>(() => new Double3(0d, double.PositiveInfinity, 0d));
            Assert.Throws<ArgumentOutOfRangeException>(() => new Double3(0d, 0d, double.NegativeInfinity));
            Assert.Throws<ArgumentOutOfRangeException>(() => { _ = largest + largest; });
            Assert.Throws<ArgumentOutOfRangeException>(() => { _ = largest * 2d; });
            Assert.Throws<ArgumentOutOfRangeException>(() => { _ = default(Double3) * double.NaN; });
        }

        /// <summary>
        /// Distance avoids overflow or underflow from squaring large or small representable offsets.
        /// </summary>
        [Test]
        public void Distance_HandlesVeryLargeAndVerySmallOffsets()
        {
            // Arrange. Squaring these component offsets would overflow or underflow.
            Double3 largeOffset = new Double3(3e200, 4e200, 0d);
            Double3 smallOffset = new Double3(3e-200, 4e-200, 0d);
            Double3 farRight = new Double3(double.MaxValue, 0d, 0d);
            Double3 farLeft = new Double3(-double.MaxValue, 0d, 0d);

            // Act
            double largeDistance = Double3.Distance(default, largeOffset);
            double smallDistance = Double3.Distance(default, smallOffset);
            double unrepresentableDistance = Double3.Distance(farRight, farLeft);

            // Assert. Infinity is only expected when the final distance cannot be represented.
            Assert.That(largeDistance, Is.EqualTo(5e200).Within(1e185));
            Assert.That(smallDistance, Is.EqualTo(5e-200).Within(1e-215));
            Assert.That(unrepresentableDistance, Is.EqualTo(double.PositiveInfinity));
        }

    }
}
