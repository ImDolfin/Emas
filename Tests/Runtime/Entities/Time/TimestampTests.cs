using System;
using NUnit.Framework;

namespace Emas.Tests
{
    /// <summary>Verifies SDK seconds/nanoseconds retain precision for packet ordering and elapsed motion time.</summary>
    public sealed class TimestampTests
    {
        /// <summary>
        /// Large epochs preserve nanosecond intervals within a second and across a second boundary.
        /// </summary>
        /// <param name="earlierNanoseconds">The fractional part of the earlier timestamp.</param>
        /// <param name="laterSeconds">The whole seconds of the later timestamp.</param>
        /// <param name="laterNanoseconds">The fractional part of the later timestamp.</param>
        [TestCase(999999998U, 1700000000L, 999999999U, TestName = "ElapsedSince_PreservesNanosecondsWithinSecond")]
        [TestCase(999999999U, 1700000001L, 0U, TestName = "ElapsedSince_PreservesNanosecondsAcrossSecondBoundary")]
        public void ElapsedSince_PreservesNanosecondIntervals(
            uint earlierNanoseconds, long laterSeconds, uint laterNanoseconds)
        {
            Timestamp earlier = new Timestamp(1700000000L, earlierNanoseconds);
            Timestamp later = new Timestamp(laterSeconds, laterNanoseconds);

            double elapsed = later.ElapsedSince(earlier);

            Assert.That(elapsed, Is.EqualTo(1e-9).Within(1e-16));
        }

        /// <summary>Elapsed time stays positive across the full range of whole seconds.</summary>
        [Test]
        public void ElapsedSince_HandlesExtremeEpochs()
        {
            Timestamp earlier = new Timestamp(long.MinValue, 0);
            Timestamp later = new Timestamp(long.MaxValue, 0);

            double elapsed = later.ElapsedSince(earlier);

            Assert.That(elapsed, Is.GreaterThan(0));
        }

        /// <summary>Timestamp ordering compares whole seconds before fractional seconds.</summary>
        /// <param name="firstSeconds">The whole seconds of the first timestamp.</param>
        /// <param name="firstNanoseconds">The fractional part of the first timestamp.</param>
        /// <param name="secondSeconds">The whole seconds of the second timestamp.</param>
        /// <param name="secondNanoseconds">The fractional part of the second timestamp.</param>
        /// <param name="expectedSign">The expected sign of the comparison.</param>
        [TestCase(1700000000L, 999999998U, 1700000000L, 999999999U, -1, TestName = "CompareTo_OrdersNanoseconds")]
        [TestCase(1700000001L, 0U, 1700000000L, 999999999U, 1, TestName = "CompareTo_OrdersSecondRollover")]
        [TestCase(long.MinValue, 999999999U, long.MaxValue, 0U, -1, TestName = "CompareTo_OrdersExtremeEpochs")]
        public void CompareTo_PreservesChronologicalOrder(
            long firstSeconds, uint firstNanoseconds, long secondSeconds, uint secondNanoseconds, int expectedSign)
        {
            Timestamp first = new Timestamp(firstSeconds, firstNanoseconds);
            Timestamp second = new Timestamp(secondSeconds, secondNanoseconds);

            int order = first.CompareTo(second);

            Assert.That(Math.Sign(order), Is.EqualTo(expectedSign));
        }

        /// <summary>Identical whole seconds and fractional seconds compare equal.</summary>
        [Test]
        public void Equals_ComparesSecondsAndNanoseconds()
        {
            Timestamp first = new Timestamp(1700000000L, 999999999U);
            Timestamp second = new Timestamp(1700000000L, 999999999U);

            bool equal = first.Equals(second);

            Assert.That(equal, Is.True);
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

        /// <summary>A fractional part cannot contain a whole second.</summary>
        [Test]
        public void Constructor_RejectsOutOfRangeNanoseconds()
        {
            // Arrange
            uint nanosecondsPerSecond = 1000000000U;

            // Act and assert
            Assert.Throws<ArgumentOutOfRangeException>(() => new Timestamp(0, nanosecondsPerSecond));
        }

        /// <summary>Nonfinite seconds cannot create a timestamp.</summary>
        [Test]
        public void FromSeconds_RejectsInfinity()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => Timestamp.FromSeconds(double.PositiveInfinity));
        }
    }
}
