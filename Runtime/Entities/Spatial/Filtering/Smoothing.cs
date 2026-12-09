using System;
using UnityEngine;

namespace Emas
{
    /// <summary>Observation filter that smooths source pose before extrapolation.</summary>
    /// <remarks>
    /// Place beside Spatial; no reader binding is required. Position and rotation filter independently, using
    /// buffered poses when configured. Timed SDK velocity supplied through Spatial compensates linear motion
    /// between observations even when gap extrapolation is disabled.
    /// </remarks>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Spatial))]
    [AddComponentMenu("Emas/Smoothing")]
    public sealed class Smoothing : Filter
    {
        private const float MaximumInspectorHalfLife = 0.5f;

        [Tooltip("Seconds to halve position correction error. Zero applies immediately; start at 0.08 s. "
            + "Larger values remove more jitter but increase lag without SDK motion.")]
        [Range(0, MaximumInspectorHalfLife)]
        [SerializeField]
        private float _positionHalfLife = 0.08f;

        [Tooltip("Seconds to halve angular correction error. Zero applies immediately (default). "
            + "Larger values smooth more but delay turns, including scene movement when following this Ghost's orientation.")]
        [Range(0, MaximumInspectorHalfLife)]
        [SerializeField]
        private float _rotationHalfLife;

        private SmoothingModel _model;

        /// <summary>
        /// Gets or sets seconds to halve position error; zero applies the incoming presentation position directly.
        /// </summary>
        /// <value>A finite, nonnegative half-life in seconds; the default is 0.08 seconds.</value>
        /// <remarks>
        /// Timed SDK motion compensates movement while measurement error remains filtered; without it, moving inputs
        /// trail. Live edits, including zero and enabled changes, retain history and blend their presentation difference
        /// over 0.25 unscaled seconds. The Inspector offers 0-0.5 seconds; code also accepts larger finite values.
        /// </remarks>
        /// <exception cref="ArgumentOutOfRangeException">The assigned half-life is negative, NaN or infinite.</exception>
        public float PositionHalfLife
        {
            get => _positionHalfLife;
            set
            {
                ValidateTime(value, nameof(value));
                _positionHalfLife = value;
            }
        }

        /// <summary>Gets or sets seconds to halve angular error; zero applies orientation immediately (the default).</summary>
        /// <value>A finite, nonnegative rotation half-life in seconds.</value>
        /// <remarks>Controls reference orientation and scene repositioning when this Ghost is followed with FollowRotation
        /// enabled.
        /// Supplied angular motion advances the observation estimate. Without supplied motion, the effective
        /// filtered timestamp records its age so prediction can compensate using filtered pose history.
        /// Live edits retain history and blend the setting-induced rotation over 0.25 seconds of real time,
        /// independently of position. Zero applies orientation directly after this transition.</remarks>
        /// <exception cref="ArgumentOutOfRangeException">The assigned half-life is negative, NaN or infinite.</exception>
        public float RotationHalfLife
        {
            get => _rotationHalfLife;
            set
            {
                ValidateTime(value, nameof(value));
                _rotationHalfLife = value;
            }
        }

        /// <summary>Gets the current half-life configuration for live filter transitions.</summary>
        /// <value>A hash of the two channel half-lives.</value>
        protected override int ConfigurationVersion =>
            unchecked(_positionHalfLife.GetHashCode() * 397 ^ _rotationHalfLife.GetHashCode());

        internal static void ValidateTime(float value, string parameter)
        {
            if (!SpatialMath.IsFinite(value) || value < 0)
            {
                throw new ArgumentOutOfRangeException(parameter, "The time must be finite and nonnegative.");
            }
        }

        /// <summary>Filters observation error before prediction, preserving each estimate's effective SDK time.</summary>
        /// <param name="input">Accepted source data or the preceding filter's estimate.</param>
        /// <param name="context">Processing time and source conventions.</param>
        /// <returns>Smoothed pose observations with original motion inputs and coherent sample times.</returns>
        protected override FilterState Process(FilterState input, FilterContext context)
        {
            if (_model == null)
            {
                _model = new SmoothingModel();
            }
            return _model.Process(input, context, _positionHalfLife, _rotationHalfLife);
        }

        /// <summary>Clears pose estimates and their timestamps.</summary>
        protected override void OnReset()
        {
            _model?.Reset();
        }
    }
}
