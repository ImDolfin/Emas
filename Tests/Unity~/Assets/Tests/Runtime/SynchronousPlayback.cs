namespace Emas.Tests.Samples
{
    /// <summary>Forwards playback selection while selecting the Realm's synchronous spatial engine.</summary>
    internal sealed class SynchronousPlayback : IPlaybackStrategy
    {
        private readonly IPlaybackStrategy _inner;

        /// <summary>Creates a wrapper for the current playback selection.</summary>
        /// <param name="inner">The playback strategy to preserve, or null for direct source time.</param>
        public SynchronousPlayback(IPlaybackStrategy inner)
        {
            _inner = inner;
        }

        /// <summary>Selects the same presentation time as the wrapped strategy.</summary>
        /// <param name="tick">The shared pre-playback target capture.</param>
        /// <returns>The wrapped selection, or the source time when playback is null.</returns>
        public Timestamp? SelectTime(SpatialTick tick)
        {
            return _inner == null ? tick.SourceTime : _inner.SelectTime(tick);
        }
    }
}
