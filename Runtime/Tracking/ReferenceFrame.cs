using System;
using UnityEngine;

namespace Emas
{
    /// <summary>Maps double-precision Cartesian or WGS84 Earth-centered positions to a nearby Unity world pose.</summary>
    /// <remarks>
    /// Assign to Realm.ReferenceFrame to customize spatial projection; null uses an identity frame.
    /// Cartesian space uses shared units and axes. Geographic space uses ECEF metres with local or body-to-ECEF attitudes,
    /// projecting around the reference's current WGS84 tangent frame. Supply channels independently or follow a Ghost by key.
    /// All configuration and conversion calls require Unity's main thread.
    /// </remarks>
    public sealed class ReferenceFrame
    {
        // Save pose, axes and range once per update so every root uses the same reference during callbacks.
        internal readonly struct Projection
        {
            internal readonly Quaternion Alignment;
            private readonly bool _hasPosition;
            private readonly ReferenceSpace _space;
            private readonly GeographicBasis _geographicBasis;
            private readonly CoordinateSystem _coordinates;
            private readonly CoordinateSystem.Mapping _mapping;
            private readonly Double3 _position;
            private readonly Vector3 _unityPosition;
            private readonly double? _maxDistance;

            internal CoordinateSystem Coordinates => _coordinates;

            internal bool IsGeographic => _space == ReferenceSpace.Geographic;

            internal Projection(bool hasPosition, Double3 position, Vector3 unityPosition, Quaternion alignment, CoordinateSystem coordinates, double? maxDistance,
                ReferenceSpace space = ReferenceSpace.Cartesian, GeographicBasis? geographicBasis = null)
            {
                _hasPosition = hasPosition;
                _space = space;
                _geographicBasis = space == ReferenceSpace.Geographic && hasPosition
                    ? geographicBasis ?? new GeographicBasis(GeoPosition.FromEarthCentered(position)) : default;
                _coordinates = coordinates;
                _mapping = coordinates.Prepared;
                _position = position;
                _unityPosition = unityPosition;
                Alignment = alignment;
                _maxDistance = maxDistance;
            }

            internal bool IsWithinDistance(Double3 position, double distance)
            {
                // Compare source coordinates before float conversion or scene alignment changes their precision.
                return _hasPosition && Double3.Distance(_position, position) <= distance;
            }

            internal bool TryToUnityPosition(Double3 position, out Vector3 result)
            {
                result = default(Vector3);
                if (!_hasPosition || (_space == ReferenceSpace.Geographic && position == default(Double3))
                    || (_maxDistance.HasValue && Double3.Distance(_position, position) > _maxDistance.Value))
                {
                    return false;
                }

                try
                {
                    // Subtract the large origin using doubles, then convert the small offset into local Unity axes.
                    Double3 displacement = position - _position;
                    Double3 local = _space == ReferenceSpace.Geographic
                        ? _geographicBasis.ToLocal(displacement) : _mapping.ToUnity(displacement);
                    Double3 offset = SpatialMath.Rotate(Alignment, local);
                    return SpatialMath.TryToVector3(offset + new Double3(_unityPosition.x, _unityPosition.y, _unityPosition.z), out result);
                }
                catch (ArgumentOutOfRangeException)
                {
                    // Two valid coordinates can still be too far apart to store their distance.
                    return false;
                }
            }

            internal bool TryUnityPlacement(Double3 position, out Vector3 result)
            {
                result = default(Vector3);
                // Attachment offsets already use Unity axes. Scene rotation does not change their distance.
                return _hasPosition && (!_maxDistance.HasValue
                    || Double3.Distance(position, new Double3(_unityPosition.x, _unityPosition.y, _unityPosition.z)) <= _maxDistance.Value)
                    && SpatialMath.TryToVector3(position, out result);
            }

            internal Double3 ToSimulationPosition(Vector3 unityPosition)
            {
                // Undo the scene offset and rotation, then restore source axes and the large origin.
                Double3 offset = new Double3((double)unityPosition.x - _unityPosition.x,
                    (double)unityPosition.y - _unityPosition.y, (double)unityPosition.z - _unityPosition.z);
                Double3 local = SpatialMath.Rotate(Quaternion.Inverse(Alignment), offset);
                return _position + (_space == ReferenceSpace.Geographic
                    ? _geographicBasis.ToEarthCentered(local) : _mapping.ToSource(local));
            }

            internal Quaternion ToUnityRotation(Quaternion rotation, Double3 position)
            {
                return _space == ReferenceSpace.Geographic
                    ? ToUnityRotation(rotation, GeoPosition.FromEarthCentered(position)) : ToUnityRotation(rotation);
            }

            internal Quaternion ToUnityRotation(Quaternion rotation, GeoPosition position)
            {
                // Convert the entity's axes, rotate from its local geographic axes to the reference axes, then apply scene rotation.
                return SpatialMath.NormalizeRotation(Alignment * _geographicBasis.RotationFrom(position)
                    * _mapping.ToUnityRotation(rotation), nameof(rotation));
            }

            internal Quaternion ToUnityRotation(Quaternion rotation, in GeographicBasis basis)
            {
                return SpatialMath.NormalizeRotation(Alignment * _geographicBasis.RotationFrom(basis)
                    * _mapping.ToUnityRotation(rotation), nameof(rotation));
            }

            internal Quaternion ToUnityGeographicRotation(Quaternion rotation, in GeographicBasis basis)
            {
                return SpatialMath.NormalizeRotation(Alignment * _geographicBasis.RotationFrom(basis) * rotation, nameof(rotation));
            }

            internal Quaternion ToUnityGeographicRotation(Quaternion rotation, Double3 position)
            {
                if (_space != ReferenceSpace.Geographic)
                {
                    throw new InvalidOperationException("Geographic yaw/pitch/roll requires a Geographic reference frame.");
                }

                // Yaw, pitch and roll already use east/up/north. Apply only the geographic and scene rotations.
                return SpatialMath.NormalizeRotation(Alignment
                    * _geographicBasis.RotationFrom(GeoPosition.FromEarthCentered(position)) * rotation, nameof(rotation));
            }

            internal Quaternion ToUnityEarthCenteredRotation(Quaternion rotation, CoordinateSystem bodyAxes)
            {
                if (_space != ReferenceSpace.Geographic)
                {
                    throw new InvalidOperationException("ECEF attitudes require a Geographic reference frame.");
                }

                return SpatialMath.NormalizeRotation(Alignment
                    * _geographicBasis.ToLocalEarthCenteredRotation(rotation, bodyAxes), nameof(rotation));
            }

            internal Quaternion ToEarthCenteredRotation(Quaternion rotation, CoordinateSystem bodyAxes)
            {
                return _geographicBasis.ToEarthCenteredRotation(Quaternion.Inverse(Alignment) * rotation, bodyAxes);
            }

            internal Quaternion ToGeographicRotation(Quaternion rotation, GeoPosition position)
            {
                Quaternion local = Quaternion.Inverse(_geographicBasis.RotationFrom(position))
                    * Quaternion.Inverse(Alignment) * rotation;
                return SpatialMath.NormalizeRotation(_mapping.ToSourceRotation(local), nameof(rotation));
            }

            internal Quaternion ToUnityRotation(Quaternion rotation)
            {
                return SpatialMath.NormalizeRotation(Alignment * _mapping.ToUnityRotation(rotation), nameof(rotation));
            }
        }

        private Double3 _position;
        private ReferenceSpace _space;
        private CoordinateSystem _coordinates = CoordinateSystem.Unity;
        private Quaternion _rotation = Quaternion.identity;
        private RotationSpace _rotationSpace;
        private CoordinateSystem? _earthCenteredBodyAxes;
        private Vector3 _unityPosition;
        private Quaternion _unityRotation = Quaternion.identity;
        private double? _maxDistance;
        private Key? _followedGhost;
        private bool _hasPosition;
        private bool _isReferenceAvailable;
        private GeographicPoint _geography;
        private TimestampClock _timestampClock;
        private double _clockOffset;
        private float _predictionTime;

        /// <summary>Gets or sets Cartesian or WGS84 geographic projection; defaults to Cartesian.</summary>
        /// <value>The coordinate space used to interpret stored positions and construct the local frame.</value>
        /// <remarks>
        /// Geographic positions are stored as ECEF metres. Geographic rotations accept local tangent or body-to-ECEF input.
        /// Changing space reinterprets stored positions without converting them. Assign Rotation to clear geographic/ECEF attitude mode
        /// before projecting in Cartesian space.
        /// </remarks>
        /// <exception cref="ArgumentOutOfRangeException">The space is unknown, or a stored position cannot define a geographic frame.</exception>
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
        /// <remarks>A followed Ghost replaces it on the next update. Position exposes the same point in ECEF metres.</remarks>
        /// <exception cref="InvalidOperationException">The space is not Geographic, or the getter has no reference position yet.</exception>
        /// <exception cref="ArgumentOutOfRangeException">The supplied position is invalid, overflows ECEF coordinates, or cannot define a geographic tangent frame.</exception>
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

        /// <summary>Gets or sets the axes and handedness for Cartesian poses or geographic local attitudes; defaults to Unity.</summary>
        /// <value>A valid signed permutation of the source X, Y and Z axes.</value>
        /// <remarks>
        /// Cartesian poses use this convention. In Geographic space it describes local attitude axes:
        /// Unity means east/up/north; ENU and NED have their geographic meanings. ECEF positions,
        /// named geographic yaw/pitch/roll and body-to-ECEF inputs are unaffected; ECEF attitude supplies its own body-axis mapping.
        /// Changing it reinterprets stored source poses
        /// on the next realm update; conversion methods use it immediately. UnityPosition and UnityRotation stay in Unity space.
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

        /// <summary>Gets or sets the shared Cartesian position mapped to UnityPosition; Geographic space uses ECEF metres.</summary>
        /// <value>The cached Cartesian or ECEF position in doubles; zero before a position has been supplied.</value>
        /// <remarks>
        /// Setting this supplies a usable reference immediately but does not clear FollowedGhost.
        /// A followed ghost overwrites it during realm projection. The getter returns zero before HasPosition becomes true.
        /// </remarks>
        /// <exception cref="ArgumentOutOfRangeException">The position is not finite or cannot define a Geographic tangent frame.</exception>
        public Double3 Position
        {
            get
            {
                return _position;
            }
            set
            {
                ValidatePosition(value, nameof(value));
                if (_space == ReferenceSpace.Geographic)
                {
                    GeoPosition.FromEarthCentered(value);
                }

                _position = value;
                _hasPosition = true;
                _isReferenceAvailable = true;
            }
        }

        /// <summary>
        /// Gets the cached reference quaternion, or sets local/source attitude with RotationSpace.Source.
        /// Use RotationSpace to identify the cached representation.
        /// </summary>
        /// <value>The normalized reference orientation; assigning this property selects source-axis rotation.</value>
        /// <remarks>Local geographic attitude uses Coordinates at the reference location. Finite nonzero quaternions are normalized.</remarks>
        /// <exception cref="ArgumentOutOfRangeException">A component is not finite or the quaternion has zero length.</exception>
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
        /// <value>The representation selected by the latest manual attitude input or followed Ghost.</value>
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
        /// <exception cref="ArgumentOutOfRangeException">An assigned quaternion component is nonfinite, or the quaternion has zero length.</exception>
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
        /// When true and following a Ghost, that Ghost's optional Smoothing.RotationHalfLife controls how quickly
        /// its reference orientation repositions other Ghosts. Zero bypasses that filter; Realm.InterpolationDelay
        /// and strategy packet correction can still delay the reference attitude.
        /// </remarks>
        public bool FollowRotation
        {
            get;
            set;
        } = true;

        /// <summary>Gets or sets the maximum presentation distance in shared coordinate units, or null for no distance limit.</summary>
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
                    throw new ArgumentOutOfRangeException(nameof(value), "The presentation distance must be positive and finite, or null.");
                }

                _maxDistance = value;
            }
        }

        /// <summary>Gets or sets the spatial ghost to follow in the owning realm, or null for manual reference updates.</summary>
        /// <value>A complete same-realm identity, or null to retain manual control of the cached pose.</value>
        /// <remarks>
        /// Assign or replace the key when the target identity becomes known at runtime.
        /// The key is resolved again on each projection, including after source replacement or entity recreation.
        /// Loss freezes the last valid pose and sets IsReferenceAvailable to false. Before the first reference
        /// position arrives, spatial presentation is suppressed. Clearing this key keeps the last pose as a manual reference.
        /// </remarks>
        /// <exception cref="ArgumentException">The assigned key has an empty anchor or entity ID, or an invalid kind.</exception>
        public Key? FollowedGhost
        {
            get
            {
                return _followedGhost;
            }
            set
            {
                if (value.HasValue && (string.IsNullOrEmpty(value.Value.AnchorId)
                    || !value.Value.Kind.IsValid || string.IsNullOrEmpty(value.Value.EntityId)))
                {
                    throw new ArgumentException("A valid ghost identity is required.", nameof(value));
                }

                _followedGhost = value;
                _isReferenceAvailable = !value.HasValue && _hasPosition;
            }
        }

        /// <summary>Gets or sets the creation-timestamp clock used by this reference's followed Ghost.</summary>
        /// <value>Automatic by default; recognizes Unix timestamps within one day of calibrated host UTC.</value>
        /// <remarks>
        /// Configure through this API on Unity's main thread. Unix input measures packet age against calibrated
        /// host UTC. Simulation uses an arbitrary shared epoch and cannot reveal absolute delivery delay.
        /// Changing the mode resets shared clock alignment on the next projection pass. Ghosts supply raw
        /// timestamped data; they do not own clock configuration. With no timed followed Ghost, relative alignment is used.
        /// </remarks>
        /// <exception cref="ArgumentOutOfRangeException">The value is not a defined timestamp clock.</exception>
        public TimestampClock TimestampClock
        {
            get => _timestampClock;
            set
            {
                if (value != Emas.TimestampClock.Automatic && value != Emas.TimestampClock.Simulation && value != Emas.TimestampClock.Unix)
                {
                    throw new ArgumentOutOfRangeException(nameof(value));
                }

                _timestampClock = value;
            }
        }

        /// <summary>Gets or sets the signed correction from host UTC to simulation UTC for the shared Realm clock.</summary>
        /// <value>Finite seconds added to host UTC; zero by default. Positive means the simulation clock is ahead.</value>
        /// <remarks>
        /// Simulation UTC equals host UTC plus this offset. Negative values correct a simulation clock that is behind.
        /// Configure through this API on Unity's main thread. Applies once across the Realm when this reference follows
        /// timed Unix data. Simulation-relative mode ignores it because alignment already absorbs clock origins.
        /// Changes reset alignment on the next projection pass, allowing corrections in either direction while retaining
        /// raw creation timestamps, source bindings, filters and strategy settings. Calibrate independently of packet latency.
        /// </remarks>
        /// <exception cref="ArgumentOutOfRangeException">The value is NaN or infinite.</exception>
        public double ClockOffset
        {
            get => _clockOffset;
            set
            {
                if (!SpatialMath.IsFinite(value))
                {
                    throw new ArgumentOutOfRangeException(nameof(value));
                }

                _clockOffset = value;
            }
        }

        /// <summary>Gets or sets the requested forward interval from the followed observation for the shared Realm timeline.</summary>
        /// <value>Finite nonnegative seconds; zero by default uses automatic packet-age compensation.</value>
        /// <remarks>
        /// Configure through this API on Unity's main thread. Known age at receipt counts toward the interval, and time
        /// after receipt keeps advancing. All entities target the resulting Realm.ProjectedTime using their own strategy
        /// and prediction cap. A positive PredictionTime on the followed Ghost's enabled Extrapolation trait overrides
        /// automatic timing and this interval with a manual receipt-based target for the whole Realm. Returning that
        /// override to zero or disabling/removing the trait restores this reference policy. Peer intervals do not add lead.
        /// Without a timed followed Ghost, individual manual intervals remain active. Raw input is unchanged.
        /// </remarks>
        /// <exception cref="ArgumentOutOfRangeException">The value is negative, NaN or infinite.</exception>
        public float PredictionTime
        {
            get => _predictionTime;
            set
            {
                Smoothing.ValidateTime(value, nameof(value));
                _predictionTime = value;
            }
        }

        /// <summary>Gets whether any valid reference position has been supplied, including a frozen last-known position.</summary>
        /// <value>True after a manual or followed position has defined this reference, even if its source later disappears.</value>
        public bool HasPosition
        {
            get
            {
                return _hasPosition;
            }
        }

        /// <summary>Gets whether the manual reference is defined or the followed ghost was available at the last projection.</summary>
        /// <value>True for a defined manual reference or a currently usable followed Spatial pose; false while a followed identity is unresolved.</value>
        public bool IsReferenceAvailable
        {
            get
            {
                return _isReferenceAvailable;
            }
        }

        /// <summary>Sets manual geographic reference attitude from yaw, pitch and roll in degrees.</summary>
        /// <param name="yawDegrees">Heading clockwise from true north.</param>
        /// <param name="pitchDegrees">Nose-up pitch after heading.</param>
        /// <param name="rollDegrees">Right-wing-down bank after pitch.</param>
        /// <remarks>
        /// Uses the same intrinsic angle convention as Spatial.SetGeographicRotation, independently of Coordinates.
        /// Stores Rotation in local east/up/north with RotationSpace.Geographic. A followed Ghost can replace it on projection.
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
        /// <remarks>Normalizes the quaternion. A followed Ghost with rotation data replaces this attitude during projection.</remarks>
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

        /// <summary>Converts a shared Cartesian position, or ECEF metres in Geographic space, into Unity world space.</summary>
        /// <param name="position">The finite position in this frame's source space.</param>
        /// <param name="unityPosition">The projected world point on success; zero on failure.</param>
        /// <returns>
        /// False if no reference position exists, the point exceeds MaxDistance, the point is Earth's center in
        /// Geographic space, or the result cannot fit in Vector3.
        /// </returns>
        /// <remarks>Subtracts the reference in double precision before converting to floats. Uses the cached pose without resolving FollowedGhost.</remarks>
        /// <exception cref="ArgumentOutOfRangeException">An input coordinate is not finite.</exception>
        public bool TryToUnityPosition(Double3 position, out Vector3 unityPosition)
        {
            ValidatePosition(position, nameof(position));
            return Capture().TryToUnityPosition(position, out unityPosition);
        }

        /// <summary>Projects a WGS84 position using a Geographic reference and its range limit.</summary>
        /// <param name="position">The WGS84 position to project.</param>
        /// <param name="unityPosition">The projected world point on success; zero on failure.</param>
        /// <returns>True if the position can be shown with the cached reference pose and range limit.</returns>
        /// <exception cref="InvalidOperationException">The reference space is not Geographic.</exception>
        /// <exception cref="ArgumentOutOfRangeException">The geographic input is invalid or its ECEF coordinates overflow.</exception>
        public bool TryToUnityPosition(GeoPosition position, out Vector3 unityPosition)
        {
            RequireGeographic();
            return TryToUnityPosition(position.ToEarthCentered(), out unityPosition);
        }

        /// <summary>Converts a Unity world point back into WGS84 coordinates using a Geographic reference.</summary>
        /// <param name="unityPosition">The finite Unity world point.</param>
        /// <returns>The WGS84 position, including ellipsoidal height in metres.</returns>
        /// <remarks>The inverse conversion does not apply MaxDistance.</remarks>
        /// <exception cref="InvalidOperationException">The space is not Geographic or no reference position has been supplied.</exception>
        /// <exception cref="ArgumentOutOfRangeException">The input or resulting geographic position is invalid.</exception>
        public GeoPosition ToGeographicPosition(Vector3 unityPosition)
        {
            RequireGeographic();
            return GeoPosition.FromEarthCentered(ToSimulationPosition(unityPosition));
        }

        /// <summary>Converts a Unity world position back into double-precision Cartesian coordinates, or ECEF metres in Geographic space.</summary>
        /// <param name="unityPosition">The finite Unity world point.</param>
        /// <returns>The point in this frame's source space.</returns>
        /// <remarks>Does not apply MaxDistance or restore precision already lost in the Unity input.</remarks>
        /// <exception cref="InvalidOperationException">No reference position has been supplied.</exception>
        /// <exception cref="ArgumentOutOfRangeException">The input is not finite or the converted coordinates overflow.</exception>
        public Double3 ToSimulationPosition(Vector3 unityPosition)
        {
            RequirePosition();
            if (!SpatialMath.IsFinite(unityPosition))
            {
                throw new ArgumentOutOfRangeException(nameof(unityPosition), "The Unity position must be finite.");
            }

            return Capture().ToSimulationPosition(unityPosition);
        }

        /// <summary>
        /// Converts an orientation to Unity. In Geographic space this overload uses the reference location
        /// as the attitude origin; use the GeoPosition overload for an entity at another location.
        /// </summary>
        /// <param name="rotation">A local/source quaternion in Coordinates, even when the reference itself uses ECEF attitude.</param>
        /// <returns>The normalized Unity world orientation.</returns>
        /// <exception cref="InvalidOperationException">No reference position has been supplied.</exception>
        /// <exception cref="ArgumentOutOfRangeException">The quaternion is not finite or has zero length.</exception>
        public Quaternion ToUnityRotation(Quaternion rotation)
        {
            RequirePosition();
            return Capture().ToUnityRotation(SpatialMath.NormalizeRotation(rotation, nameof(rotation)));
        }

        /// <summary>
        /// Converts Unity orientation back into the source axes. Geographic space uses the reference location;
        /// use the GeoPosition overload for attitude at another location.
        /// </summary>
        /// <param name="unityRotation">The Unity world orientation.</param>
        /// <returns>A normalized local/source quaternion in Coordinates.</returns>
        /// <exception cref="InvalidOperationException">No reference position has been supplied.</exception>
        /// <exception cref="ArgumentOutOfRangeException">The quaternion is not finite or has zero length.</exception>
        public Quaternion ToSimulationRotation(Quaternion unityRotation)
        {
            RequirePosition();
            Quaternion rotation = SpatialMath.NormalizeRotation(unityRotation, nameof(unityRotation));
            return SpatialMath.NormalizeRotation(_coordinates.ToSourceRotation(Quaternion.Inverse(Capture().Alignment) * rotation), nameof(unityRotation));
        }

        /// <summary>Converts an entity's local geographic attitude to Unity, including its tangent-frame orientation.</summary>
        /// <param name="rotation">Local attitude in Coordinates at the entity's position.</param>
        /// <param name="position">The entity's WGS84 position, which determines its local east/up/north axes.</param>
        /// <returns>The normalized Unity world orientation.</returns>
        /// <exception cref="InvalidOperationException">The space is not Geographic or no reference position has been supplied.</exception>
        /// <exception cref="ArgumentOutOfRangeException">The position or quaternion is invalid.</exception>
        public Quaternion ToUnityRotation(Quaternion rotation, GeoPosition position)
        {
            RequireGeographic();
            RequirePosition();
            return Capture().ToUnityRotation(SpatialMath.NormalizeRotation(rotation, nameof(rotation)), position);
        }

        /// <summary>Converts Unity orientation back into local attitude at the supplied geographic position.</summary>
        /// <param name="unityRotation">The Unity world orientation.</param>
        /// <param name="position">The entity's WGS84 position, which determines its local tangent axes.</param>
        /// <returns>A normalized local attitude quaternion in Coordinates.</returns>
        /// <exception cref="InvalidOperationException">The space is not Geographic or no reference position has been supplied.</exception>
        /// <exception cref="ArgumentOutOfRangeException">The position or quaternion is invalid.</exception>
        public Quaternion ToSimulationRotation(Quaternion unityRotation, GeoPosition position)
        {
            RequireGeographic();
            RequirePosition();
            Quaternion rotation = SpatialMath.NormalizeRotation(unityRotation, nameof(unityRotation));
            return Capture().ToGeographicRotation(rotation, position);
        }

        /// <summary>Converts body-to-ECEF attitude into Unity orientation using this Geographic reference.</summary>
        /// <param name="rotation">Active body-to-ECEF quaternion.</param>
        /// <param name="bodyAxes">Body axes mapped to Unity directions; null uses forward/right/down.</param>
        /// <returns>The normalized Unity world orientation.</returns>
        /// <exception cref="InvalidOperationException">The space is not Geographic or no reference position has been supplied.</exception>
        /// <exception cref="ArgumentException">The body axes are invalid or not right-handed.</exception>
        /// <exception cref="ArgumentOutOfRangeException">The quaternion is not finite or has zero length.</exception>
        public Quaternion ToUnityEarthCenteredRotation(Quaternion rotation, CoordinateSystem? bodyAxes = null)
        {
            RequireGeographic();
            RequirePosition();
            return Capture().ToUnityEarthCenteredRotation(SpatialMath.NormalizeRotation(rotation, nameof(rotation)),
                CoordinateSystem.RequireRightHandedBodyAxes(bodyAxes));
        }

        /// <summary>Converts Unity orientation back into a body-to-ECEF quaternion using this Geographic reference.</summary>
        /// <param name="unityRotation">Unity world orientation.</param>
        /// <param name="bodyAxes">Body axes mapped to Unity directions; null uses forward/right/down.</param>
        /// <returns>The normalized active rotation from body XYZ into ECEF XYZ.</returns>
        /// <exception cref="InvalidOperationException">The space is not Geographic or no reference position has been supplied.</exception>
        /// <exception cref="ArgumentException">The body axes are invalid or not right-handed.</exception>
        /// <exception cref="ArgumentOutOfRangeException">The quaternion is not finite or has zero length.</exception>
        public Quaternion ToEarthCenteredRotation(Quaternion unityRotation, CoordinateSystem? bodyAxes = null)
        {
            RequireGeographic();
            RequirePosition();
            return Capture().ToEarthCenteredRotation(SpatialMath.NormalizeRotation(unityRotation, nameof(unityRotation)),
                CoordinateSystem.RequireRightHandedBodyAxes(bodyAxes));
        }

        /// <summary>Calculates Cartesian distance in doubles; Geographic space measures the ECEF chord in metres, not surface distance.</summary>
        /// <param name="position">The finite Cartesian or ECEF point in this frame's source space.</param>
        /// <returns>The distance from the cached reference, or positive infinity if it exceeds double range.</returns>
        /// <exception cref="InvalidOperationException">No reference position has been supplied.</exception>
        /// <exception cref="ArgumentOutOfRangeException">An input coordinate is not finite.</exception>
        public double DistanceTo(Double3 position)
        {
            RequirePosition();
            ValidatePosition(position, nameof(position));
            return Double3.Distance(_position, position);
        }

        internal void UpdateFollowedPose(Spatial spatial)
        {
            // Check geographic input before replacing the last valid saved reference pose.
            _isReferenceAvailable = spatial != null && spatial.enabled && spatial.HasPresentationPosition;
            if (_isReferenceAvailable && _space == ReferenceSpace.Geographic)
            {
                try
                {
                    if (spatial.HasPosition)
                    {
                        spatial.BasisAt(spatial.Position);
                    }
                    spatial.BasisAt(spatial.PresentationPosition);
                }
                catch (ArgumentOutOfRangeException)
                {
                    // Keep the last usable geographic axes if the source position cannot define new ones.
                    _isReferenceAvailable = false;
                }
            }

            if (!_isReferenceAvailable)
            {
                return;
            }

            // Follow the predicted and smoothed pose so the reference matches its displayed root.
            _position = spatial.PresentationPosition;
            _hasPosition = true;
            if (_space == ReferenceSpace.Geographic)
            {
                _geography.Set(_position, spatial.BasisAt(_position));
            }

            // Position-only updates keep the previous rotation and whether it uses local or ECEF axes.
            if (spatial.HasPresentationRotation)
            {
                _rotation = spatial.PresentationRotation;
                _rotationSpace = spatial.RotationSpace;
                _earthCenteredBodyAxes = spatial.EarthCenteredBodyAxes;
            }
        }

        internal Projection Capture()
        {
            GeographicBasis basis = _space == ReferenceSpace.Geographic && _hasPosition
                ? _geography.Get(_position) : default(GeographicBasis);
            // Convert the saved rotation from its source, local or ECEF axes into local Unity axes.
            Quaternion referenceRotation = _rotationSpace == Emas.RotationSpace.Geographic
                ? _rotation : _coordinates.ToUnityRotation(_rotation);
            if (_rotationSpace == Emas.RotationSpace.Geographic)
            {
                RequireGeographic();
            }

            if (_earthCenteredBodyAxes.HasValue)
            {
                RequireGeographic();
                referenceRotation = _hasPosition
                    ? basis.ToLocalEarthCenteredRotation(_rotation, _earthCenteredBodyAxes.Value)
                    : Quaternion.identity;
            }

            // Remove the reference rotation, then apply the desired Unity scene rotation.
            Quaternion alignment = _unityRotation * (FollowRotation ? Quaternion.Inverse(referenceRotation) : Quaternion.identity);
            return new Projection(_hasPosition, _position, _unityPosition,
                SpatialMath.NormalizeRotation(alignment, nameof(Rotation)), _coordinates, _maxDistance, _space, basis);
        }

        internal static void ValidatePosition(Double3 position, string parameter)
        {
            if (!SpatialMath.IsFinite(position.X) || !SpatialMath.IsFinite(position.Y) || !SpatialMath.IsFinite(position.Z))
            {
                throw new ArgumentOutOfRangeException(parameter, "Spatial positions must be finite.");
            }
        }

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
