using System;

namespace Emas
{
    /// <summary>Owns one filter's processing state for the lifetime of a spatial source.</summary>
    internal sealed class SpatialFilterProcessor
    {
        private readonly SmoothingModel _smoothing;
        private PacketSmoother _correction;
        private SpatialFilterSettings _settings;
        private double? _time;

        /// <summary>Gets the component identity.</summary>
        internal int Id => _settings.Id;
        /// <summary>Gets whether the captured settings activate this filter.</summary>
        internal bool Enabled => _settings.Enabled;
        /// <summary>Gets the combined settings and reset revision.</summary>
        internal int SettingsVersion => _settings.SettingsVersion;

        /// <summary>Creates persistent state for the captured filter.</summary>
        /// <param name="settings">Main-thread settings for this component.</param>
        internal SpatialFilterProcessor(SpatialFilterSettings settings)
        {
            _settings = settings;
            if (settings.Kind == SpatialFilterSettings.FilterKind.Smoothing)
            {
                _smoothing = new SmoothingModel();
            }
        }

        /// <summary>Updates settings and applies any explicit reset to local built-in state.</summary>
        /// <param name="settings">The latest settings of the same filter.</param>
        internal void Configure(SpatialFilterSettings settings)
        {
            if (_settings.ResetVersion != settings.ResetVersion && ReferenceEquals(settings.Custom, null))
            {
                ClearState();
            }
            _settings = settings;
        }

        /// <summary>Processes the accepted observation or prior filter's estimate.</summary>
        /// <param name="input">The current source observation.</param>
        /// <param name="state">The local processing owner.</param>
        /// <param name="axes">The current source axes.</param>
        /// <param name="timestamp">Monotonic evaluation seconds.</param>
        /// <returns>The filtered estimate.</returns>
        internal FilterState Apply(FilterState input, SpatialProcessingState state, CoordinateSystem axes, double timestamp)
        {
            if (!ReferenceEquals(_settings.Custom, null))
            {
                return _settings.Custom.Apply(input, state, axes, timestamp);
            }

            var context = new FilterContext(state, axes, timestamp,
                _time.HasValue ? Math.Max(0d, timestamp - _time.Value) : 0d);
            FilterState output = _smoothing != null
                ? _smoothing.Process(input, context, _settings.Duration, _settings.RotationHalfLife)
                : _correction.Apply(input, context, _settings.Duration);
            output.Validate();
            _time = timestamp;
            return output;
        }

        /// <summary>Clears the filter's estimates and elapsed processing time.</summary>
        internal void ClearState()
        {
            if (!ReferenceEquals(_settings.Custom, null))
            {
                _settings.Custom.ClearState();
                return;
            }

            _time = null;
            _smoothing?.Reset();
            _correction = default(PacketSmoother);
        }

        /// <summary>Discards state when an already running filter is disabled.</summary>
        internal void Deactivate()
        {
            if (!ReferenceEquals(_settings.Custom, null))
            {
                _settings.Custom.Deactivate();
            }
            else if (_time.HasValue)
            {
                ClearState();
            }
        }
    }
}
