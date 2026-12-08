namespace Emas
{
    /// <summary>Supplies source observations and evaluates them at a requested presentation time.</summary>
    /// <remarks>Called on Unity's main thread. Returned snapshots contain values, never tracking-host handles.</remarks>
    public interface ISpatialSource
    {
        /// <summary>Reads accepted source data without advancing processing.</summary>
        /// <returns>A copied observation, or an unavailable snapshot.</returns>
        SpatialSource Observe();

        /// <summary>Evaluates source data at a fixed requested time.</summary>
        /// <param name="evaluation">The shared clock, selected playback time and input basis.</param>
        /// <returns>A copied source-space presentation pose with its input validity.</returns>
        SpatialSource Sample(SpatialEvaluation evaluation);

        /// <summary>Restarts the processing state affected by a discontinuity.</summary>
        /// <param name="reason">The clock, basis or presentation discontinuity.</param>
        void Reset(SpatialResetReason reason);
    }
}
