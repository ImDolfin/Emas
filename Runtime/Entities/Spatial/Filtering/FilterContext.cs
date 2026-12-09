using UnityEngine;

namespace Emas
{
    /// <summary>Provides timing and coordinate conventions for a pre-prediction observation filter.</summary>
    public readonly struct FilterContext
    {
        private readonly GeographicPoint _geography;
        private readonly GeographicInput _geographicInput;
        /// <summary>Gets the local processing time.</summary>
        /// <value>The injected provider's monotonic seconds, separate from the SDK sample clock.</value>
        public double Time
        {
            get;
        }

        /// <summary>Gets elapsed processing time for this filter.</summary>
        /// <value>Nonnegative unscaled seconds; zero on the first evaluation after reset.</value>
        public double DeltaTime
        {
            get;
        }

        /// <summary>Gets the Cartesian source coordinate convention.</summary>
        /// <value>This input's source-to-Unity axis mapping.</value>
        public CoordinateSystem SourceCoordinates
        {
            get;
        }

        /// <summary>Gets the orientation representation.</summary>
        /// <value>Source axes, geographic east/up/north, or body-to-ECEF.</value>
        public RotationSpace RotationSpace
        {
            get;
        }

        /// <summary>Gets the position reference space.</summary>
        /// <value>Cartesian source coordinates or geographic ECEF metres.</value>
        public ReferenceSpace Space
        {
            get;
        }

        /// <summary>Gets the body-axis convention for ECEF attitudes.</summary>
        /// <value>The accepted right-handed mapping, or null for other representations.</value>
        public CoordinateSystem? EarthCenteredBodyAxes
        {
            get;
        }

        /// <summary>Copies the input's rotation and time conventions before filtering.</summary>
        /// <param name="spatial">The locally owned observation source.</param>
        /// <param name="sourceCoordinates">The input's axis mapping.</param>
        /// <param name="time">Monotonic evaluation seconds.</param>
        /// <param name="deltaTime">Elapsed seconds since the previous filter evaluation.</param>
        internal FilterContext(SpatialProcessingState spatial, CoordinateSystem sourceCoordinates, double time, double deltaTime)
        {
            SourceCoordinates = sourceCoordinates;
            Time = time;
            DeltaTime = deltaTime;
            Space = spatial.InputContext.Space;
            RotationSpace = spatial.InputRotationSpace;
            EarthCenteredBodyAxes = spatial.EarthCenteredBodyAxes;
            _geography = spatial.GeographyFor(spatial.Position);
            _geographicInput = spatial.Geographic;
        }

        /// <summary>Converts stored SDK angular motion to the world axes of an orientation quaternion.</summary>
        /// <param name="state">The pose and angular motion at the observation being filtered.</param>
        /// <returns>Radians per second with Quaternion.AngleAxis signs; zero if orientation or motion is unavailable.</returns>
        /// <exception cref="System.ArgumentOutOfRangeException">Conversion overflows.</exception>
        public Double3 WorldAngularVelocity(FilterState state)
        {
            if (!state.AngularVelocity.HasValue || !state.Rotation.HasValue)
            {
                return default(Double3);
            }

            Double3 rate = state.AngularVelocity.Value;
            if (state.AngularVelocityIsWorld)
            {
                Double3 worldRate = RotationSpace == RotationSpace.EarthCentered ? rate
                    : state.Position.HasValue ? BasisAt(state.Position.Value)
                        .ToLocal(rate) * -1d : default(Double3);
                return RotationSpace == RotationSpace.Source ? SourceCoordinates.ToSourceAngularVelocity(worldRate) : worldRate;
            }

            if (RotationSpace == RotationSpace.Source)
            {
                rate = SourceCoordinates.ToSourceAngularVelocity(rate);
            }
            else if (RotationSpace == RotationSpace.EarthCentered)
            {
                rate = EarthCenteredBodyAxes.Value.ToSourceAngularVelocity(rate);
            }

            return SpatialMath.Rotate(state.Rotation.Value, rate);
        }

        /// <summary>Converts a source-world rate into the attitude's model-body convention.</summary>
        /// <param name="rotation">The source attitude.</param>
        /// <param name="worldRate">Quaternion-sign angular rates in source-world axes.</param>
        /// <returns>Model-body rates in radians per second.</returns>
        internal Double3 BodyAngularVelocity(Quaternion rotation, Double3 worldRate)
        {
            Double3 rate = SpatialMath.Rotate(Quaternion.Inverse(rotation), worldRate);
            if (RotationSpace == RotationSpace.Source)
            {
                return SourceCoordinates.ToUnityAngularVelocity(rate);
            }

            return RotationSpace == RotationSpace.EarthCentered
                ? EarthCenteredBodyAxes.Value.ToUnityAngularVelocity(rate)
                : rate;
        }

        private GeographicBasis BasisAt(Double3 position)
        {
            return _geography != null ? _geography.Get(position, _geographicInput)
                : new GeographicBasis(GeoPosition.FromEarthCentered(position));
        }
    }
}
