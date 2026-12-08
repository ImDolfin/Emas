using System;

namespace Emas
{
    /// <summary>Describes a pose's coordinate basis without referring to a tracking host.</summary>
    public readonly struct SpatialInputContext
    {
        /// <summary>Gets the identity Cartesian input context.</summary>
        /// <value>Shared Unity axes and units with no local-frame registration.</value>
        public static SpatialInputContext Identity => new SpatialInputContext(SpatialInputBasis.Shared,
            ReferenceSpace.Cartesian, CoordinateSystem.Unity);

        /// <summary>Gets whether the pose is shared-source or already frame-local.</summary>
        /// <value>The interpretation of the supplied position and orientation.</value>
        public SpatialInputBasis Basis
        {
            get;
        }

        /// <summary>Gets the position representation.</summary>
        /// <value>Cartesian source units or absolute Earth-centered metres.</value>
        public ReferenceSpace Space
        {
            get;
        }

        /// <summary>Gets the declared source axes.</summary>
        /// <value>The mapping into local Unity right/up/forward axes.</value>
        public CoordinateSystem Coordinates
        {
            get;
        }

        /// <summary>Gets the local-frame registration identity.</summary>
        /// <value>A positive registration identity for frame-local input, otherwise zero.</value>
        public long FrameId
        {
            get;
        }

        /// <summary>Gets the input-basis revision.</summary>
        /// <value>A caller-supplied revision identifying coordinate reinterpretation.</value>
        public long Version
        {
            get;
        }

        /// <summary>Creates a coordinate description for an observation.</summary>
        /// <param name="basis">Shared or already-local input.</param>
        /// <param name="space">The position representation.</param>
        /// <param name="coordinates">The source axis convention.</param>
        /// <param name="frameId">The registered local frame, or zero for shared input.</param>
        /// <param name="version">The input-basis revision.</param>
        /// <exception cref="ArgumentException">The axes, basis or frame identity are invalid.</exception>
        public SpatialInputContext(SpatialInputBasis basis, ReferenceSpace space, CoordinateSystem coordinates,
            long frameId = 0, long version = 0)
        {
            if (basis != SpatialInputBasis.Shared && basis != SpatialInputBasis.FrameLocal)
            {
                throw new ArgumentException("Unknown spatial input basis.", nameof(basis));
            }
            if (space != ReferenceSpace.Cartesian && space != ReferenceSpace.Geographic)
            {
                throw new ArgumentException("Unknown spatial reference space.", nameof(space));
            }
            string error = coordinates.GetConfigurationError();
            if (error != null || (basis == SpatialInputBasis.FrameLocal && frameId <= 0))
            {
                throw new ArgumentException(error ?? "Frame-local input requires a live frame identity.", nameof(coordinates));
            }

            Basis = basis;
            Space = space;
            Coordinates = coordinates;
            FrameId = basis == SpatialInputBasis.FrameLocal ? frameId : 0;
            Version = version;
        }
    }
}
