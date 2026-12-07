namespace Emas
{
    /// <summary>Selects a common presentation time before source poses are evaluated.</summary>
    public interface IPlaybackStrategy
    {
        /// <summary>Selects a source timestamp from one aligned clock capture.</summary>
        /// <param name="tick">The shared source and local clock sample.</param>
        /// <returns>The requested SDK time, or null when timed playback is unavailable.</returns>
        Timestamp? SelectTime(SpatialTick tick);
    }
}
