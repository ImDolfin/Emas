namespace Emas.Tests
{
    /// <summary>Runs the spatial computation synchronously for tests that assert per-update results.</summary>
    public sealed class SynchronousPlayback : IPlaybackStrategy
    {
        private readonly BufferedInterpolation _buffered;

        /// <summary>Preserves the unbuffered presentation time.</summary>
        public SynchronousPlayback()
        {
        }

        /// <summary>Uses the built-in buffered presentation policy on the synchronous path.</summary>
        /// <param name="delay">Finite nonnegative playback delay in seconds.</param>
        public SynchronousPlayback(float delay)
        {
            _buffered = new BufferedInterpolation(delay);
        }

        /// <inheritdoc />
        public Timestamp? SelectTime(SpatialTick tick)
        {
            return _buffered != null ? _buffered.SelectTime(tick) : tick.SourceTime;
        }
    }
}
