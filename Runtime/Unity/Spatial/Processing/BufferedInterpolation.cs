using System;
using UnityEngine;

namespace Emas
{
    /// <summary>Selects buffered playback so timestamped inputs can interpolate retained observations.</summary>
    [Serializable]
    public sealed class BufferedInterpolation : IPlaybackStrategy
    {
        [SerializeField, Min(0)]
        private float _delay = 0.1f;

        /// <summary>Gets or sets the deliberate playback delay.</summary>
        /// <value>Finite nonnegative seconds; defaults to 0.1 seconds.</value>
        /// <exception cref="ArgumentOutOfRangeException">The delay is negative or not finite.</exception>
        public float Delay
        {
            get => _delay;
            set
            {
                if (!SpatialMath.IsFinite(value) || value < 0)
                {
                    throw new ArgumentOutOfRangeException(nameof(value), "Playback delay must be finite and nonnegative.");
                }
                _delay = value;
            }
        }

        /// <summary>Creates buffered playback with the default delay.</summary>
        public BufferedInterpolation()
        {
        }

        /// <summary>Creates buffered playback with an explicit delay.</summary>
        /// <param name="delay">Finite nonnegative seconds.</param>
        /// <exception cref="ArgumentOutOfRangeException">The delay is invalid.</exception>
        public BufferedInterpolation(float delay)
        {
            Delay = delay;
        }

        /// <summary>Selects a past source timestamp while preserving the original aligned tick.</summary>
        /// <param name="tick">The target after shared prediction lead and before deliberate buffering.</param>
        /// <returns>The pre-playback target minus Delay, or null before timed input.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Serialized delay is invalid.</exception>
        public Timestamp? SelectTime(SpatialTick tick)
        {
            if (!SpatialMath.IsFinite(_delay) || _delay < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(Delay), "Playback delay must be finite and nonnegative.");
            }
            return tick.SourceTime.HasValue ? tick.SourceTime.Value.OffsetBy(-_delay) : (Timestamp?)null;
        }
    }
}
