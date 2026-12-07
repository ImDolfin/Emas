namespace Emas
{
    /// <summary>Captures one aligned spatial clock tick before optional playback selection.</summary>
    public readonly struct SpatialTick
    {
        /// <summary>Gets the pass identity.</summary>
        /// <value>A monotonically increasing spatial-runtime pass number.</value>
        public long Number { get; }

        /// <summary>Gets the captured monotonic time.</summary>
        /// <value>Elapsed seconds from the runtime's time provider.</value>
        public double ElapsedTime { get; }

        /// <summary>Gets the captured UTC time.</summary>
        /// <value>The UTC sample paired with ElapsedTime.</value>
        public Timestamp UtcTime { get; }

        /// <summary>Gets the aligned source time before deliberate buffering.</summary>
        /// <value>The estimated SDK time, or null until timestamped input establishes a clock.</value>
        public Timestamp? SourceTime { get; }

        /// <summary>Creates a fixed clock capture.</summary>
        /// <param name="number">The pass identity.</param>
        /// <param name="elapsedTime">Monotonic seconds.</param>
        /// <param name="utcTime">The paired UTC timestamp.</param>
        /// <param name="sourceTime">The aligned SDK timestamp, when available.</param>
        public SpatialTick(long number, double elapsedTime, Timestamp utcTime, Timestamp? sourceTime)
        {
            Number = number;
            ElapsedTime = elapsedTime;
            UtcTime = utcTime;
            SourceTime = sourceTime;
        }
    }
}
