using System;
using UnityEngine;

namespace Emas
{
    /// <summary>
    /// Optional Ghost trait that extrapolates pose using timestamped observations and optional SDK linear and angular motion.
    /// </summary>
    /// <remarks>
    /// Place beside Spatial; no reader binding is required. Supply all pose and motion observations to Spatial.
    /// They share the spatial runtime's selected source-clock presentation time. Missing rates can be estimated from timed
    /// poses.
    /// Disabling this trait stops gap prediction; Spatial inputs remain available to Smoothing.
    /// </remarks>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Spatial))]
    [AddComponentMenu("Emas/Extrapolation")]
    public sealed class Extrapolation : Trait
    {
        private const float MaximumInspectorPredictionLimit = 0.5f;

        // Round one 144 Hz frame upward to a practical millisecond limit.
        private const float MinimumPredictionLimit = 0.007f;

        [Tooltip(
            "Gap extrapolation model. Change at runtime to compare methods without losing observations or supplied motion.")]
        [SerializeReference]
        private IExtrapolationStrategy _strategy = new ConstantAccelerationExtrapolation();

        [Tooltip("Maximum total prediction beyond a recorded pose, including automatic age-based prediction and manual lead. "
            + "Minimum: 0.007 seconds (7 ms, rounded up from one 144 Hz frame). This cap does not force a prediction interval. "
            + "Disable this trait to stop extrapolation.")]
        [Range(MinimumPredictionLimit, MaximumInspectorPredictionLimit)]
        [SerializeField]
        private float _maximumExtrapolation = 0.15f;

        /// <summary>Gets or sets the linear and angular gap extrapolation model on Unity's main thread.</summary>
        /// <value>A non-null strategy; defaults to <see cref="ConstantAccelerationExtrapolation"/>.</value>
        /// <remarks>Replacing the instance blends the presentation difference over 0.25 seconds without
        /// clearing observations, supplied motion or smoothing. Strategies may be shared when immutable;
        /// packet correction duration edits also blend. Other in-place configuration changes
        /// require assigning a new instance to start that transition.
        /// Serializable implementations persist with the component; ordinary implementations can be assigned at
        /// runtime.</remarks>
        /// <exception cref="ArgumentNullException">The assigned strategy is null.</exception>
        public IExtrapolationStrategy Strategy
        {
            get
            {
                // Use the default if Unity cannot load the saved strategy or the saved value is null.
                if (_strategy == null)
                {
                    _strategy = new ConstantAccelerationExtrapolation();
                }

                return _strategy;
            }
            set => _strategy = value ?? throw new ArgumentNullException(nameof(value));
        }

        /// <summary>
        /// Gets or sets the maximum prediction gap after the latest accepted SDK observation; defaults to 0.15 seconds.
        /// </summary>
        /// <value>A finite horizon of at least 0.007 seconds (7 ms, rounded up from one 144 Hz frame).
        /// Nonnegative assignments below this minimum, including zero, clamp to 0.007 seconds.</value>
        /// <remarks>Observation filters remain independent when prediction is disabled. Returning an older filtered
        /// estimate to the accepted observation time is included in the strategy interval without spending this gap budget.
        /// Saved values below the minimum also use 0.007 seconds. The minimum is a cap floor, not a forced forward interval.
        /// Live edits blend the setting-induced displacement over 0.25 seconds of real time, including enabled
        /// changes, with or without Smoothing. Filter history, raw input, timestamps and motion remain intact.
        /// During that transition presentation can retain some of the previous limit's lead. Reaching the limit
        /// stops motion from held observations, while new timed observations retain supplied SDK motion assistance.
        /// This is a cap; SpatialSetup.For(realm).Timing.PredictionTime selects a shared forward interval.</remarks>
        /// <exception cref="ArgumentOutOfRangeException">The assigned horizon is negative, NaN or infinite.</exception>
        public float MaximumExtrapolation
        {
            get => ClampPredictionLimit(_maximumExtrapolation);
            set
            {
                Smoothing.ValidateTime(value, nameof(value));
                _maximumExtrapolation = ClampPredictionLimit(value);
            }
        }

        internal override bool NeedsRefresh => false;

        /// <summary>Restarts filtered observation history and motion estimation while retaining SDK data and settings.</summary>
        /// <remarks>
        /// Use <see cref="Spatial.ResetPresentation"/> after a teleport to restart playback and presentation as well.
        /// </remarks>
        public void Reset()
        {
            Spatial spatial = GetComponent<Spatial>();
            if (spatial != null)
            {
                spatial.ResetPrediction();
            }
        }

        internal override void Refresh()
        {
        }

        /// <summary>Resets prediction after input readers have all been released.</summary>
        internal override void ResetProcessing()
        {
            Reset();
        }

        private void OnValidate()
        {
            // Serialized edits bypass the API setter. Normalize saved values here, and
            // keep the getter safe for existing prefabs loaded directly in a player.
            _maximumExtrapolation = ClampPredictionLimit(_maximumExtrapolation);
        }

        private static float ClampPredictionLimit(float value)
        {
            return SpatialMath.IsFinite(value) && value >= MinimumPredictionLimit ? value : MinimumPredictionLimit;
        }
    }
}
