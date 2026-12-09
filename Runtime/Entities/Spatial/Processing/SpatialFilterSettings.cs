namespace Emas
{
    /// <summary>Copies a filter's enabled state and settings without retaining built-in components.</summary>
    internal readonly struct SpatialFilterSettings
    {
        /// <summary>Identifies the processing implementation.</summary>
        internal enum FilterKind
        {
            /// <summary>Application-defined Unity callback.</summary>
            Custom,
            /// <summary>Independent position and rotation smoothing.</summary>
            Smoothing,
            /// <summary>Packet discontinuity correction.</summary>
            PacketCorrection
        }

        /// <summary>Gets the stable Unity component identity.</summary>
        internal readonly int Id;
        /// <summary>Gets the combined settings and reset revision.</summary>
        internal readonly int SettingsVersion;
        /// <summary>Gets the explicit reset revision.</summary>
        internal readonly int ResetVersion;
        /// <summary>Gets whether the filter should run.</summary>
        internal readonly bool Enabled;
        /// <summary>Gets the implementation to use.</summary>
        internal readonly FilterKind Kind;
        /// <summary>Gets the position half-life or correction duration in seconds.</summary>
        internal readonly float Duration;
        /// <summary>Gets the rotation half-life in seconds.</summary>
        internal readonly float RotationHalfLife;
        /// <summary>Gets the callback reserved for main-thread processing.</summary>
        internal readonly Filter Custom;

        /// <summary>Captures the live component settings on the Unity main thread.</summary>
        /// <param name="filter">The filter in authoring order.</param>
        internal SpatialFilterSettings(Filter filter)
        {
            Id = filter.GetInstanceID();
            SettingsVersion = filter.SettingsVersion;
            ResetVersion = filter.ResetVersion;
            Enabled = filter.enabled;
            Kind = FilterKind.Custom;
            Duration = 0;
            RotationHalfLife = 0;
            Custom = null;
            if (filter is Smoothing smoothing)
            {
                Kind = FilterKind.Smoothing;
                Duration = smoothing.PositionHalfLife;
                RotationHalfLife = smoothing.RotationHalfLife;
                Enabled &= Duration > 0 || RotationHalfLife > 0;
            }
            else if (filter is PacketCorrection correction)
            {
                Kind = FilterKind.PacketCorrection;
                Duration = correction.Duration;
                Enabled &= Duration > 0;
            }
            else
            {
                Custom = filter;
            }
        }

        /// <summary>Compares the settings of two captures in the filter order.</summary>
        /// <param name="other">The previous captured filter settings.</param>
        /// <returns>True when the component, enabled state and captured options match.</returns>
        internal bool Matches(in SpatialFilterSettings other)
        {
            return Id == other.Id && Enabled == other.Enabled && Kind == other.Kind
                && SettingsVersion == other.SettingsVersion && ResetVersion == other.ResetVersion
                && Duration.Equals(other.Duration) && RotationHalfLife.Equals(other.RotationHalfLife);
        }
    }
}
