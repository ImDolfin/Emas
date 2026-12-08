namespace Emas
{
    /// <summary>Defines the observation history used by motion fits.</summary>
    internal static class HistoryFitSettings
    {
        /// <summary>The sample lookback limit for motion fits.</summary>
        internal const int MaximumSamples = 8;

        /// <summary>The target lookback window in seconds when enough samples are available.</summary>
        internal const double WindowSeconds = 0.25d;

        /// <summary>The minimum time span in seconds for distinct observations.</summary>
        internal const double MinimumIntervalSeconds = 0.0001d;
    }
}
