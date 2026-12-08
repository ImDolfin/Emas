namespace Emas
{
    /// <summary>Selects a common presentation time before source poses are evaluated.</summary>
    public interface IPlaybackStrategy
    {
        /// <summary>Selects a presentation timestamp after shared prediction lead.</summary>
        /// <param name="tick">The shared pre-playback target capture; SourceTime includes selected prediction lead.</param>
        /// <returns>The requested SDK time, or null when timed playback is unavailable.</returns>
        Timestamp? SelectTime(SpatialTick tick);
    }
}
