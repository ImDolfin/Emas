using System;
using NUnit.Framework;

namespace Emas.Tests
{
    /// <summary>Verifies SDK seconds/nanoseconds retain precision for packet ordering and elapsed motion time.</summary>
    public sealed class TimestampTests
    {
        /// <summary>
        /// Large epochs preserve nanosecond intervals, second rollover and chronological ordering; malformed fractions fail
        /// before ingestion.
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

            // Assert. Converting a large epoch must preserve subsecond precision and order.
            Assert.That(sameSecondGap, Is.EqualTo(1e-9).Within(1e-16));
            Assert.That(rolloverGap, Is.EqualTo(1e-9).Within(1e-16));
            Assert.That(sameSecondOrder, Is.LessThan(0));
            Assert.That(rolloverOrder, Is.GreaterThan(0));
            Assert.That(next.Equals(new Timestamp(1700000000L, 999999999U)), Is.True);

            // Act and assert. Negative fractions and extreme epoch comparisons preserve their sign.
            Assert.That(Timestamp.FromSeconds(-0.25).ElapsedSince(new Timestamp(-1, 750000000U)), Is.Zero);
            Assert.That(new Timestamp(long.MaxValue, 0).ElapsedSince(new Timestamp(long.MinValue, 0)),
                Is.GreaterThan(0), "Extremely separated clocks do not overflow integer subtraction.");
            Assert.That(new Timestamp(long.MinValue, 999999999U).CompareTo(new Timestamp(long.MaxValue, 0)), Is.LessThan(0));
            Assert.That(new Timestamp(long.MaxValue, 0).CompareTo(new Timestamp(long.MinValue, 999999999U)), Is.GreaterThan(0));

            // Act and assert. Invalid fractions fail before ingestion.
            Assert.Throws<ArgumentOutOfRangeException>(() => new Timestamp(0, 1000000000U));
            Assert.Throws<ArgumentOutOfRangeException>(() => Timestamp.FromSeconds(double.PositiveInfinity));
        }
    }
}
