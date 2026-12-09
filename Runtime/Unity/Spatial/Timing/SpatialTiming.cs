using System;

namespace Emas
{
    /// <summary>Configures source-clock alignment and optional playback independently of geometric frames.</summary>
    public sealed class SpatialTiming
    {
        private TimestampClock _clockMode;
        private double _clockOffset;
        private float _predictionTime;

        /// <summary>Gets or sets the independent source used for shared clock alignment.</summary>
        /// <value>
        /// A source port, or null. Realm cycles then use their primary frame source when available;
        /// standalone cycles use timed observations.
        /// </value>
        public ISpatialSource ClockReference
        {
            get; set;
        }

        /// <summary>Gets or sets how creation timestamps are interpreted.</summary>
        /// <value>Automatic, Unix UTC or an arbitrary simulation epoch.</value>
        /// <exception cref="ArgumentOutOfRangeException">The clock mode is unknown.</exception>
        public TimestampClock ClockMode
        {
            get => _clockMode;
            set
            {
                if (value != TimestampClock.Automatic && value != TimestampClock.Unix && value != TimestampClock.Simulation)
                {
                    throw new ArgumentOutOfRangeException(nameof(value));
                }
                _clockMode = value;
            }
        }

        /// <summary>Gets or sets the correction from host UTC to source UTC.</summary>
        /// <value>Finite signed seconds, zero by default.</value>
        /// <exception cref="ArgumentOutOfRangeException">The offset is not finite.</exception>
        public double ClockOffset
        {
            get => _clockOffset;
            set
            {
                if (!SpatialMath.IsFinite(value))
                {
                    throw new ArgumentOutOfRangeException(nameof(value));
                }
                _clockOffset = value;
            }
        }

        /// <summary>Gets or sets a shared explicit prediction interval.</summary>
        /// <value>Finite nonnegative seconds; zero selects automatic age-based timing.</value>
        /// <remarks>
        /// With a clock reference this replaces packet age. Without one it adds lead to aligned or receipt-based age.
        /// </remarks>
        /// <exception cref="ArgumentOutOfRangeException">The interval is negative or not finite.</exception>
        public float PredictionTime
        {
            get => _predictionTime;
            set
            {
                if (!SpatialMath.IsFinite(value) || value < 0)
                {
                    throw new ArgumentOutOfRangeException(nameof(value));
                }
                _predictionTime = value;
            }
        }

        /// <summary>Gets or sets optional presentation-time selection.</summary>
        /// <value>A shared playback strategy, or null for no deliberate buffering.</value>
        public IPlaybackStrategy Playback
        {
            get; set;
        }
    }
}
