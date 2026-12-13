using System;
using NUnit.Framework;

namespace Emas.Tests
{
    /// <summary>Verifies SDK seconds/nanoseconds retain precision for packet ordering and elapsed motion time.</summary>
    public sealed class TimestampTests
    {
        /// <summary>
        /// Large epochs preserve nanosecond intervals, second rollover and chronological ordering.
        /// </summary>
        [Test]
        public void SampleIntervals_PreserveNanosecondsAcrossEpochsAndSecondRollover()
        {
            // Arrange. Place two one-nanosecond gaps around a second boundary at a large epoch.
            Timestamp first = new Timestamp(1700000000L, 999999998U);
            Timestamp next = new Timestamp(1700000000L, 999999999U);
            Timestamp rollover = new Timestamp(1700000001L, 0U);

            // Act
            double sameSecondGap = next.ElapsedSince(first);
            double rolloverGap = rollover.ElapsedSince(next);
            int sameSecondOrder = first.CompareTo(next);
            int rolloverOrder = rollover.CompareTo(next);
            double extremeGap = new Timestamp(long.MaxValue, 0).ElapsedSince(new Timestamp(long.MinValue, 0));
            int extremeOrder = new Timestamp(long.MinValue, 999999999U).CompareTo(new Timestamp(long.MaxValue, 0));

            // Assert. Converting a large epoch must preserve subsecond precision and order.
            Assert.That(sameSecondGap, Is.EqualTo(1e-9).Within(1e-16));
            Assert.That(rolloverGap, Is.EqualTo(1e-9).Within(1e-16));
            Assert.That(sameSecondOrder, Is.LessThan(0));
            Assert.That(rolloverOrder, Is.GreaterThan(0));
            Assert.That(next.Equals(new Timestamp(1700000000L, 999999999U)), Is.True);

            Assert.That(extremeGap, Is.GreaterThan(0), "Extremely separated clocks do not overflow integer subtraction.");
            Assert.That(extremeOrder, Is.LessThan(0));
        }

        /// <summary>Negative fractional seconds use whole seconds plus a nonnegative nanosecond offset.</summary>
        [Test]
        public void FromSeconds_NormalizesNegativeFractions()
        {
            // Arrange
            double seconds = -0.25;

            // Act
            Timestamp converted = Timestamp.FromSeconds(seconds);

            // Assert
            Assert.That(converted.ElapsedSince(new Timestamp(-1, 750000000U)), Is.Zero);
        }

        /// <summary>Out-of-range fractions and nonfinite seconds cannot create timestamps.</summary>
        [Test]
        public void Timestamp_RejectsInvalidTimeValues()
        {
            // Arrange
            uint nanosecondsPerSecond = 1000000000U;

            // Act and assert
            Assert.Throws<ArgumentOutOfRangeException>(() => new Timestamp(0, nanosecondsPerSecond));
            Assert.Throws<ArgumentOutOfRangeException>(() => Timestamp.FromSeconds(double.PositiveInfinity));
        }
    }
}
