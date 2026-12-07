using UnityEngine;

namespace Emas
{
    /// <summary>Supplies Unity's unscaled monotonic clock and the host UTC clock.</summary>
    public sealed class UnityTimeSource : ITimeSource
    {
        /// <summary>Gets the shared default time source.</summary>
        /// <value>The stateless Unity clock provider.</value>
        public static UnityTimeSource Default { get; } = new UnityTimeSource();

        /// <summary>Gets Unity's elapsed realtime.</summary>
        /// <value>Unscaled seconds since Unity started.</value>
        public double ElapsedTime => Time.realtimeSinceStartupAsDouble;

        /// <summary>Gets the host UTC timestamp.</summary>
        /// <value>The current Unix-epoch UTC time.</value>
        public Timestamp UtcTime => Timestamp.UtcNow();
    }
}
