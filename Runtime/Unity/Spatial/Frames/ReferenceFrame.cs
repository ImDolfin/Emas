using System;
using UnityEngine;

namespace Emas
{
    /// <summary>Maps double-precision Cartesian or WGS84 Earth-centered positions to a nearby Unity world pose.</summary>
    /// <remarks>
    /// Configure a source and projection settings; registration and conversion belong to the spatial runtime.
    /// Cartesian space uses shared units and axes. Geographic space uses ECEF metres with local or body-to-ECEF attitudes,
    /// projecting around the reference's WGS84 tangent frame. Source providers expose host-independent pose values.
    /// All configuration and conversion calls require Unity's main thread.
    /// </remarks>
    public sealed class ReferenceFrame
    {

        private Double3 _position;
        private ReferenceSpace _space;
        private CoordinateSystem _coordinates = CoordinateSystem.Unity;
        private Quaternion _rotation = Quaternion.identity;
        private RotationSpace _rotationSpace;
        private CoordinateSystem? _earthCenteredBodyAxes;
        private Vector3 _unityPosition;
        private Quaternion _unityRotation = Quaternion.identity;
        private double? _maxDistance;
        private bool _hasPosition;
        private ISpatialSource _source;

        /// <summary>Gets or sets the independently known source establishing this frame.</summary>
        /// <value>A main-thread source provider, or null to use the configured manual origin.</value>
        public ISpatialSource Source
        {
            get => _source;
            set => _source = value;
        }

        /// <summary>Gets or sets Cartesian or WGS84 geographic projection; defaults to Cartesian.</summary>
        /// <value>The coordinate space used to interpret stored positions and construct the local frame.</value>
        /// <remarks>
        /// Geographic positions are stored as ECEF metres. Geographic rotations accept local tangent or body-to-ECEF input.
        /// Changing space reinterprets stored positions without converting them. Assign Rotation to clear geographic/ECEF
        /// attitude mode
        /// before projecting in Cartesian space.
        /// </remarks>
        /// <exception cref="ArgumentOutOfRangeException">
        /// The space is unknown, or a stored position cannot define a geographic frame.
        /// </exception>
        public ReferenceSpace Space
        {
            get
            {
                return _space;
            }
            set
            {
                if (value != ReferenceSpace.Cartesian && value != ReferenceSpace.Geographic)
                {
                    throw new ArgumentOutOfRangeException(nameof(value), "Unknown reference space.");
                }

                if (value == ReferenceSpace.Geographic && _hasPosition)
                {
                    GeoPosition.FromEarthCentered(_position);
                }

                _space = value;
            }
        }

        /// <summary>Gets or sets the reference's WGS84 position in Geographic space.</summary>
        /// <value>The cached geodetic latitude, longitude and ellipsoidal height of the reference.</value>
        /// <remarks>
        /// Source providers override manual origin values during evaluation. Position stores the configured ECEF point.
        /// </remarks>
        /// <exception cref="InvalidOperationException">
        /// The space is not Geographic, or the getter has no reference position yet.
        /// </exception>
        /// <exception cref="ArgumentOutOfRangeException">
        /// The supplied position is invalid, overflows ECEF coordinates, or cannot define a geographic tangent frame.
        /// </exception>
        public GeoPosition GeographicPosition
        {
            get
            {
                RequireGeographic();
                RequirePosition();
                return GeoPosition.FromEarthCentered(_position);
            }
            set
            {
                RequireGeographic();
                Position = value.ToEarthCentered();
            }
        }

        /// <summary>
        /// Gets or sets the axes and handedness for Cartesian poses or geographic local attitudes; defaults to Unity.
        /// </summary>
        /// <value>A valid signed permutation of the source X, Y and Z axes.</value>
        /// <remarks>
        /// Cartesian poses use this convention. In Geographic space it describes local attitude axes:
        /// Unity means east/up/north; ENU and NED have their geographic meanings. ECEF positions,
        /// named geographic yaw/pitch/roll and body-to-ECEF inputs are unaffected; ECEF attitude supplies its own body-axis
        /// mapping.
        /// Changing it reinterprets stored source poses
        /// on the next spatial evaluation. UnityPosition and UnityRotation stay in Unity space.
        /// </remarks>
        /// <exception cref="ArgumentException">The mapping contains undefined or repeated source axes.</exception>
        public CoordinateSystem Coordinates
        {
            get
            {
                return _coordinates;
            }
            set
            {
                string error = value.GetConfigurationError();
                if (error != null)
                {
                    throw new ArgumentException(error, nameof(value));
                }

                _coordinates = value;
            }
        }

        /// <summary>
        /// Gets or sets the shared Cartesian position mapped to UnityPosition; Geographic space uses ECEF metres.
        /// </summary>
        /// <value>The cached Cartesian or ECEF position in doubles; zero before a position has been supplied.</value>
        /// <remarks>
        /// Setting this supplies the manual origin. Clear Source to select manual input.
        /// The getter returns the configured value, independently of sampled runtime sources.
        /// </remarks>
        /// <exception cref="ArgumentOutOfRangeException">
        /// The position is not finite or cannot define a Geographic tangent frame.
        /// </exception>
        public Double3 Position
        {
            get
            {
                return _position;
            }
            set
            {
                SpatialMath.ValidatePosition(value, nameof(value));
                if (_space == ReferenceSpace.Geographic)
                {
                    GeoPosition.FromEarthCentered(value);
                }

                _position = value;
                _hasPosition = true;
            }
        }

        /// <summary>
        /// Gets the cached reference quaternion, or sets local/source attitude with RotationSpace.Source.
        /// Use RotationSpace to identify the cached representation.
        /// </summary>
        /// <value>The normalized reference orientation; assigning this property selects source-axis rotation.</value>
        /// <remarks>
        /// Local geographic attitude uses Coordinates at the reference location. Finite nonzero quaternions are normalized.
        /// </remarks>
        /// <exception cref="ArgumentOutOfRangeException">
        /// A component is not finite or the quaternion has zero length.
        /// </exception>
        public Quaternion Rotation
        {
            get
            {
                return _rotation;
            }
            set
            {
                _rotation = SpatialMath.NormalizeRotation(value, nameof(value));
                _rotationSpace = Emas.RotationSpace.Source;
                _earthCenteredBodyAxes = null;
            }
        }

        /// <summary>Gets the source, local east/up/north, or body-to-ECEF basis of the cached Rotation.</summary>
        /// <value>The representation selected by the latest manual attitude input.</value>
        public RotationSpace RotationSpace => _rotationSpace;

        /// <summary>Gets or sets the desired Unity world position of the reference, normally near zero.</summary>
        /// <value>A finite Unity world position; zero by default.</value>
        /// <exception cref="ArgumentOutOfRangeException">An assigned position component is NaN or infinite.</exception>
        public Vector3 UnityPosition
        {
            get
            {
                return _unityPosition;
            }
            set
            {
                if (!SpatialMath.IsFinite(value))
                {
                    throw new ArgumentOutOfRangeException(nameof(value), "The Unity reference position must be finite.");
                }

                _unityPosition = value;
            }
        }

        /// <summary>Gets or sets the desired Unity world orientation of the reference.</summary>
        /// <value>A normalized scene-alignment quaternion; identity by default.</value>
        /// <exception cref="ArgumentOutOfRangeException">
        /// An assigned quaternion component is nonfinite, or the quaternion has zero length.
        /// </exception>
        public Quaternion UnityRotation
        {
            get
            {
                return _unityRotation;
            }
            set
            {
                _unityRotation = SpatialMath.NormalizeRotation(value, nameof(value));
            }
        }

        /// <summary>Gets or sets whether the reference rotation is cancelled, keeping its Unity heading fixed.</summary>
        /// <value>True to cancel reference attitude before scene alignment; false to follow only position.</value>
        /// <remarks>
        /// True by default. False follows position only, while UnityRotation still defines the scene alignment.
        /// Sampled source orientation participates only when enabled. Source processing and playback
        /// are selected independently by the spatial runtime.
        /// </remarks>
        public bool FollowRotation
        {
            get;
            set;
        } = true;

        /// <summary>
        /// Gets or sets the maximum presentation distance in shared coordinate units, or null for no distance limit.
        /// </summary>
        /// <value>A positive finite distance, or null to disable distance-based suppression.</value>
        /// <remarks>
        /// A configured limit must be positive and finite. Geographic space measures ECEF chord distance in metres.
        /// Outside it, ghosts remain available and their views
        /// are suppressed without cancelling requests. Returning into range restores requested presentation.
        /// Choose a local range suitable for Unity float precision; data and distance calculations remain doubles.
        /// </remarks>
        /// <exception cref="ArgumentOutOfRangeException">The limit is nonpositive or not finite.</exception>
        public double? MaxDistance
        {
            get
            {
                return _maxDistance;
            }
            set
            {
                if (value.HasValue && (!SpatialMath.IsFinite(value.Value) || value.Value <= 0))
                {
                    throw new ArgumentOutOfRangeException(
                        nameof(value), "The presentation distance must be positive and finite, or null.");
                }

                _maxDistance = value;
            }
        }

        /// <summary>Gets whether any valid reference position has been supplied, in the manual configuration.</summary>
        /// <value>True after a manual position has been supplied; sampled-source validity belongs to its registration.</value>
        public bool HasPosition
        {
            get
            {
                return _hasPosition;
            }
        }

        /// <summary>Sets manual geographic reference attitude from yaw, pitch and roll in degrees.</summary>
        /// <param name="yawDegrees">Heading clockwise from true north.</param>
        /// <param name="pitchDegrees">Nose-up pitch after heading.</param>
        /// <param name="rollDegrees">Right-wing-down bank after pitch.</param>
        /// <remarks>
        /// Uses the same intrinsic angle convention as Spatial.SetGeographicRotation, independently of Coordinates.
        /// Stores Rotation in local east/up/north with RotationSpace.Geographic. A sampled source can override it during
        /// evaluation.
        /// </remarks>
        /// <exception cref="InvalidOperationException">The reference space is not Geographic.</exception>
        /// <exception cref="ArgumentOutOfRangeException">An angle is not finite.</exception>
        public void SetGeographicRotation(double yawDegrees, double pitchDegrees, double rollDegrees)
        {
            RequireGeographic();
            Quaternion rotation = SpatialMath.GeographicRotation(yawDegrees, pitchDegrees, rollDegrees);
            _rotation = rotation;
            _rotationSpace = Emas.RotationSpace.Geographic;
            _earthCenteredBodyAxes = null;
        }

        /// <summary>Sets manual reference attitude from a body-to-ECEF quaternion in Geographic space.</summary>
        /// <param name="rotation">Active rotation mapping source body XYZ vectors into ECEF XYZ.</param>
        /// <param name="bodyAxes">Body axes mapped to Unity directions; null uses forward/right/down (NED mapping).</param>
        /// <remarks>Normalizes the quaternion. A configured Source overrides manual attitude during evaluation.</remarks>
        /// <exception cref="InvalidOperationException">The reference space is not Geographic.</exception>
        /// <exception cref="ArgumentException">The body axes are invalid or not right-handed.</exception>
        /// <exception cref="ArgumentOutOfRangeException">The quaternion is not finite or has zero length.</exception>
        public void SetEarthCenteredRotation(Quaternion rotation, CoordinateSystem? bodyAxes = null)
        {
            RequireGeographic();
            Quaternion normalized = SpatialMath.NormalizeRotation(rotation, nameof(rotation));
            CoordinateSystem axes = CoordinateSystem.RequireRightHandedBodyAxes(bodyAxes);
            _rotation = normalized;
            _rotationSpace = Emas.RotationSpace.EarthCentered;
            _earthCenteredBodyAxes = axes;
        }

        /// <summary>Copies the manual source configuration without evaluating a provider.</summary>
        /// <value>The configured origin, orientation and coordinate basis.</value>
        internal SpatialSource ManualSource => new SpatialSource(_hasPosition ? _position : (Double3?)null,
            _rotation, new SpatialInputContext(SpatialInputBasis.Shared, _space, _coordinates),
            rotationSpace: _rotationSpace, earthCenteredBodyAxes: _earthCenteredBodyAxes);

        private void RequireGeographic()
        {
            if (_space != ReferenceSpace.Geographic)
            {
                throw new InvalidOperationException("This conversion requires Geographic reference space.");
            }
        }

        private void RequirePosition()
        {
            if (!_hasPosition)
            {
                throw new InvalidOperationException("The reference position has not been supplied yet.");
            }
        }
    }
}
