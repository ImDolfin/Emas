using System.Collections.Generic;

namespace Emas
{
    /// <summary>Captures a tracking completion boundary for locally composed adapters.</summary>
    internal readonly struct RealmPhaseContext
    {
        /// <summary>Gets the completed boundary.</summary>
        /// <value>The stage being finalized.</value>
        internal RealmPhase Phase
        {
            get;
        }

        /// <summary>Gets a copied membership snapshot of tracked roots.</summary>
        /// <value>Guarded root entries valid during this synchronous callback, including unavailable roots.</value>
        internal IReadOnlyList<TrackedRoot> Roots
        {
            get;
        }

        /// <summary>Gets the captured monotonic time.</summary>
        /// <value>Unscaled seconds from the Realm's time provider.</value>
        internal double ElapsedTime
        {
            get;
        }

        /// <summary>Gets the paired UTC time.</summary>
        /// <value>The UTC sample captured with ElapsedTime.</value>
        internal Timestamp UtcTime
        {
            get;
        }

        /// <summary>Gets the explicitly requested root.</summary>
        /// <value>A guarded entry for ViewRequested, otherwise a default entry.</value>
        internal TrackedRoot Requested
        {
            get;
        }

        /// <summary>Gets whether presentation must reuse a completed capture.</summary>
        /// <value>True during query notification; callbacks cannot advance the update.</value>
        internal bool UseCaptured
        {
            get;
        }

        /// <summary>Creates a fixed completion-boundary snapshot.</summary>
        /// <param name="phase">The completed boundary.</param>
        /// <param name="roots">The tracked root membership snapshot.</param>
        /// <param name="elapsedTime">Monotonic seconds.</param>
        /// <param name="utcTime">The paired UTC timestamp.</param>
        /// <param name="requested">An optional requested root entry.</param>
        /// <param name="useCaptured">Whether processing must reuse captured results.</param>
        internal RealmPhaseContext(RealmPhase phase, IReadOnlyList<TrackedRoot> roots, double elapsedTime,
            Timestamp utcTime, TrackedRoot requested = default(TrackedRoot), bool useCaptured = false)
        {
            Phase = phase;
            Roots = roots;
            ElapsedTime = elapsedTime;
            UtcTime = utcTime;
            Requested = requested;
            UseCaptured = useCaptured;
        }
    }
}
