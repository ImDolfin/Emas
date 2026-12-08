using System;
using UnityEngine;

namespace Emas
{
    /// <summary>Converts values in Coordinates through one immutable local origin.</summary>
    /// <remarks>
    /// Runtime Shared Cartesian contexts use canonical Unity axes. Their Source retains the original input axes.
    /// </remarks>
    public readonly struct LocalProjection
    {
        /// <summary>Stores the captured scene and reference rotation alignment.</summary>
        internal readonly Quaternion Alignment;
        private readonly bool _hasPosition;
        private readonly ReferenceSpace _space;
        private readonly GeographicBasis _geographicBasis;
        private readonly CoordinateSystem _coordinates;
        private readonly Double3 _position;
        private readonly Vector3 _unityPosition;
        private readonly double? _maxDistance;
        private readonly SpatialInputBasis _inputBasis;

        /// <summary>Gets the interpretation of input positions.</summary>
        /// <value>Shared positions subtract Origin; frame-local positions are offsets from zero.</value>
        public SpatialInputBasis InputBasis => _inputBasis;

        /// <summary>Gets whether a usable origin has been captured.</summary>
        /// <value>True after a manual or sampled source defines the local projection.</value>
        public bool HasPosition => _hasPosition;

        /// <summary>Gets the captured source origin.</summary>
        /// <value>The double-precision Cartesian or ECEF origin.</value>
        public Double3 Origin => _position;

        /// <summary>Gets the captured source coordinate convention.</summary>
        /// <value>The mapping accepted by this stage; Shared Cartesian runtime stages use Unity axes.</value>
        public CoordinateSystem Coordinates => _coordinates;

        /// <summary>Gets whether the origin uses Earth-centered metres.</summary>
        /// <value>True when the captured origin defines a WGS84 tangent basis.</value>
        public bool IsGeographic => _space == ReferenceSpace.Geographic;

        /// <summary>Captures immutable origin, placement and axis-conversion values.</summary>
        /// <param name="hasPosition">Whether a usable origin has been captured.</param>
        /// <param name="position">The Cartesian origin in coordinates, or the ECEF origin in metres.</param>
        /// <param name="unityPosition">The finite local placement offset in Unity units.</param>
        /// <param name="alignment">The finite nonzero local alignment, normalized on capture.</param>
        /// <param name="coordinates">The source-to-Unity axis mapping.</param>
        /// <param name="maxDistance">The positive visibility radius in source units, or null for unlimited distance.</param>
        /// <param name="space">Cartesian origin units or geographic ECEF metres.</param>
        /// <param name="inputBasis">Whether inputs are shared positions or already-local offsets.</param>
        /// <exception cref="ArgumentException">The axis mapping is invalid.</exception>
        /// <exception cref="ArgumentOutOfRangeException">A numeric value or enum is invalid.</exception>
        public LocalProjection(
            bool hasPosition, Double3 position, Vector3 unityPosition, Quaternion alignment,
            CoordinateSystem coordinates, double? maxDistance,
            ReferenceSpace space = ReferenceSpace.Cartesian, SpatialInputBasis inputBasis = SpatialInputBasis.Shared)
            : this(hasPosition, position, unityPosition, alignment, coordinates, maxDistance, space, null, inputBasis)
        {
        }

        /// <summary>Captures conversion values while reusing an existing geographic basis.</summary>
        /// <param name="hasPosition">Whether the origin is usable.</param>
        /// <param name="position">The source origin.</param>
        /// <param name="unityPosition">The local placement offset.</param>
        /// <param name="alignment">The normalized local alignment.</param>
        /// <param name="coordinates">The source axes.</param>
        /// <param name="maxDistance">The optional visibility distance.</param>
        /// <param name="space">The source origin representation.</param>
        /// <param name="geographicBasis">The cached tangent basis.</param>
        /// <param name="inputBasis">The input coordinate interpretation.</param>
        internal LocalProjection(bool hasPosition, Double3 position, Vector3 unityPosition, Quaternion alignment,
            CoordinateSystem coordinates, double? maxDistance, ReferenceSpace space, GeographicBasis? geographicBasis,
            SpatialInputBasis inputBasis)
        {
            if (space != ReferenceSpace.Cartesian && space != ReferenceSpace.Geographic)
            {
                throw new ArgumentOutOfRangeException(nameof(space));
            }
            if (inputBasis != SpatialInputBasis.Shared && inputBasis != SpatialInputBasis.FrameLocal)
            {
                throw new ArgumentOutOfRangeException(nameof(inputBasis));
            }
            string error = coordinates.GetConfigurationError();
            if (error != null)
            {
                throw new ArgumentException(error, nameof(coordinates));
            }
            SpatialMath.ValidatePosition(position, nameof(position));
            if (!SpatialMath.IsFinite(unityPosition) || (maxDistance.HasValue
                && (!SpatialMath.IsFinite(maxDistance.Value) || maxDistance.Value <= 0)))
            {
                throw new ArgumentOutOfRangeException(
                    nameof(unityPosition), "Placement and optional positive distance must be finite.");
            }
            _hasPosition = hasPosition;
            _space = space;
            _geographicBasis = space == ReferenceSpace.Geographic && hasPosition
                ? geographicBasis ?? new GeographicBasis(GeoPosition.FromEarthCentered(position)) : default;
            _coordinates = coordinates;
            _position = position;
            _unityPosition = unityPosition;
            Alignment = SpatialMath.NormalizeRotation(alignment, nameof(alignment));
            _maxDistance = maxDistance;
            _inputBasis = inputBasis;
        }

        /// <summary>Checks a source-space distance using double precision.</summary>
        /// <param name="position">The shared position or declared frame-local offset.</param>
        /// <param name="distance">The inclusive radius in source units, or ECEF chord metres.</param>
        /// <returns>True when an origin exists and the position lies within the radius.</returns>
        public bool IsWithinDistance(Double3 position, double distance)
        {
            // Compare source coordinates before float conversion or scene alignment changes their precision.
            return _hasPosition && Double3.Distance(_inputBasis == SpatialInputBasis.FrameLocal ? default(Double3) : _position,
                position) <= distance;
        }

        /// <summary>Converts an absolute source position to a finite Unity position.</summary>
        /// <param name="position">The shared position or declared frame-local offset.</param>
        /// <param name="result">The finite local Unity position on success.</param>
        /// <returns>True when the origin, visibility range and float placement are usable.</returns>
        public bool TryToUnityPosition(Double3 position, out Vector3 result)
        {
            result = default(Vector3);
            Double3 precise;
            return TryProjectPosition(position, out precise) && SpatialMath.TryToVector3(precise, out result);
        }

        /// <summary>Converts a WGS84 point through a shared geographic projection.</summary>
        /// <param name="position">The geographic latitude, longitude and ellipsoidal height.</param>
        /// <param name="result">The finite local Unity position on success.</param>
        /// <returns>True when the origin, range and conversion are usable.</returns>
        /// <exception cref="InvalidOperationException">The projection is not a shared geographic reference.</exception>
        public bool TryToUnityPosition(GeoPosition position, out Vector3 result)
        {
            if (_space != ReferenceSpace.Geographic || _inputBasis != SpatialInputBasis.Shared)
            {
                throw new InvalidOperationException("This conversion requires a shared Geographic reference.");
            }
            return TryToUnityPosition(position.ToEarthCentered(), out result);
        }

        /// <summary>Gets the source-space distance from this origin.</summary>
        /// <param name="position">A shared-source position or already-local offset.</param>
        /// <returns>Distance in source units, or ECEF chord metres.</returns>
        /// <exception cref="InvalidOperationException">No origin was captured.</exception>
        /// <exception cref="ArgumentOutOfRangeException">The position is not finite.</exception>
        public double DistanceTo(Double3 position)
        {
            if (!_hasPosition)
            {
                throw new InvalidOperationException("The reference position has not been supplied yet.");
            }
            SpatialMath.ValidatePosition(position, nameof(position));
            return Double3.Distance(_inputBasis == SpatialInputBasis.FrameLocal ? default(Double3) : _position, position);
        }

        /// <summary>Converts a position without reducing intermediate translation precision.</summary>
        /// <param name="position">The shared position or declared frame-local offset.</param>
        /// <param name="result">The local projected position on success.</param>
        /// <returns>True when the origin, distance and conversion are valid.</returns>
        public bool TryProjectPosition(Double3 position, out Double3 result)
        {
            result = default(Double3);
            Double3 origin = _inputBasis == SpatialInputBasis.FrameLocal ? default(Double3) : _position;
            if (!_hasPosition || (_inputBasis == SpatialInputBasis.Shared && _space == ReferenceSpace.Geographic
                && position == default(Double3))
                || (_maxDistance.HasValue && Double3.Distance(origin, position) > _maxDistance.Value))
            {
                return false;
            }

            try
            {
                // Subtract the large origin using doubles, then convert the small offset into local Unity axes.
                Double3 displacement = position - origin;
                Double3 local = _space == ReferenceSpace.Geographic && _inputBasis == SpatialInputBasis.Shared
                    ? _geographicBasis.ToLocal(displacement) : _coordinates.Prepared.ToUnity(displacement);
                Double3 offset = SpatialMath.Rotate(Alignment, local);
                result = offset + new Double3(_unityPosition.x, _unityPosition.y, _unityPosition.z);
                return SpatialMath.IsFinite(result);
            }
            catch (ArgumentOutOfRangeException)
            {
                // Two valid coordinates can still be too far apart to store their distance.
                return false;
            }
        }

        /// <summary>Checks final scene placement and its distance limit.</summary>
        /// <param name="position">The already composed position in Unity axes.</param>
        /// <param name="result">The finite float placement on success.</param>
        /// <returns>True when the position fits the captured radius and Unity's float representation.</returns>
        public bool TryUnityPlacement(Double3 position, out Vector3 result)
        {
            result = default(Vector3);
            // Attachment offsets already use Unity axes. Scene rotation does not change their distance.
            return ContainsUnityPosition(position) && SpatialMath.TryToVector3(position, out result);
        }

        /// <summary>Checks a composed placement using double-precision distance.</summary>
        /// <param name="position">The composed Unity-space position.</param>
        /// <returns>True when the position and its distance are valid.</returns>
        public bool ContainsUnityPosition(Double3 position)
        {
            return _hasPosition && SpatialMath.IsFinite(position) && (!_maxDistance.HasValue
                || Double3.Distance(position, new Double3(_unityPosition.x, _unityPosition.y, _unityPosition.z))
                    <= _maxDistance.Value);
        }

        /// <summary>Converts a Unity position back to the captured source basis.</summary>
        /// <param name="unityPosition">The finite position in this stage's local Unity output.</param>
        /// <returns>The Cartesian source position, ECEF metres, or frame-local offset.</returns>
        /// <exception cref="InvalidOperationException">No origin was captured.</exception>
        /// <exception cref="ArgumentOutOfRangeException">The position is not finite or conversion overflows.</exception>
        public Double3 ToSimulationPosition(Vector3 unityPosition)
        {
            RequirePosition();
            if (!SpatialMath.IsFinite(unityPosition))
            {
                throw new ArgumentOutOfRangeException(nameof(unityPosition));
            }
            // Undo the scene offset and rotation, then restore source axes and the large origin.
            Double3 offset = new Double3((double)unityPosition.x - _unityPosition.x,
                (double)unityPosition.y - _unityPosition.y, (double)unityPosition.z - _unityPosition.z);
            Double3 local = SpatialMath.Rotate(Quaternion.Inverse(Alignment), offset);
            return (_inputBasis == SpatialInputBasis.FrameLocal ? default(Double3) : _position)
                + (_space == ReferenceSpace.Geographic && _inputBasis == SpatialInputBasis.Shared
                    ? _geographicBasis.ToEarthCentered(local) : _coordinates.Prepared.ToSource(local));
        }

        /// <summary>Converts a local Unity position back to a WGS84 point.</summary>
        /// <param name="unityPosition">The local Unity position.</param>
        /// <returns>The geographic point at the captured reference.</returns>
        /// <exception cref="InvalidOperationException">The projection is not shared geographic.</exception>
        public GeoPosition ToGeographicPosition(Vector3 unityPosition)
        {
            RequireSharedGeographic();
            return GeoPosition.FromEarthCentered(ToSimulationPosition(unityPosition));
        }

        /// <summary>Converts a Unity attitude back to the captured Cartesian source axes.</summary>
        /// <param name="unityRotation">The finite nonzero Unity orientation.</param>
        /// <returns>A normalized source-axis quaternion.</returns>
        /// <exception cref="ArgumentOutOfRangeException">The quaternion is invalid.</exception>
        public Quaternion ToSimulationRotation(Quaternion unityRotation)
        {
            RequirePosition();
            Quaternion normalized = SpatialMath.NormalizeRotation(unityRotation, nameof(unityRotation));
            return SpatialMath.NormalizeRotation(_coordinates.Prepared.ToSourceRotation(
                Quaternion.Inverse(Alignment) * normalized), nameof(unityRotation));
        }

        /// <summary>Converts a Unity attitude back to local source axes at a geographic point.</summary>
        /// <param name="unityRotation">The Unity orientation.</param>
        /// <param name="position">The geographic point defining its local tangent plane.</param>
        /// <returns>The normalized source attitude at that point.</returns>
        public Quaternion ToSimulationRotation(Quaternion unityRotation, GeoPosition position)
        {
            RequireSharedGeographic();
            return ToGeographicRotation(unityRotation, position);
        }

        /// <summary>Converts a source attitude into the captured local Unity basis.</summary>
        /// <param name="rotation">The finite nonzero attitude in the representation named by this overload.</param>
        /// <param name="position">The source point defining the local displacement or geographic tangent basis.</param>
        /// <returns>The normalized attitude in the requested output representation.</returns>
        public Quaternion ToUnityRotation(Quaternion rotation, Double3 position)
        {
            return _space == ReferenceSpace.Geographic
                ? ToUnityRotation(rotation, GeoPosition.FromEarthCentered(position)) : ToUnityRotation(rotation);
        }

        /// <summary>Converts a source attitude into the captured local Unity basis.</summary>
        /// <param name="rotation">The finite nonzero attitude in the representation named by this overload.</param>
        /// <param name="position">The source point defining the local displacement or geographic tangent basis.</param>
        /// <returns>The normalized attitude in the requested output representation.</returns>
        public Quaternion ToUnityRotation(Quaternion rotation, GeoPosition position)
        {
            RequireSharedGeographic();
            rotation = SpatialMath.NormalizeRotation(rotation, nameof(rotation));
            // Convert the entity's axes, rotate from its local geographic axes to the reference axes, then apply scene rotation.
            return SpatialMath.NormalizeRotation(Alignment * _geographicBasis.RotationFrom(position)
                * _coordinates.Prepared.ToUnityRotation(rotation), nameof(rotation));
        }

        /// <summary>Converts a source attitude into the captured local Unity basis.</summary>
        /// <param name="rotation">The finite nonzero attitude in the representation named by this overload.</param>
        /// <param name="basis">The captured tangent basis at the source position.</param>
        /// <returns>The normalized attitude in the requested output representation.</returns>
        internal Quaternion ToUnityRotation(Quaternion rotation, in GeographicBasis basis)
        {
            return SpatialMath.NormalizeRotation(Alignment * _geographicBasis.RotationFrom(basis)
                * _coordinates.Prepared.ToUnityRotation(rotation), nameof(rotation));
        }

        /// <summary>Converts a geographic attitude into the captured local Unity basis.</summary>
        /// <param name="rotation">The finite nonzero attitude in the representation named by this overload.</param>
        /// <param name="basis">The captured tangent basis at the source position.</param>
        /// <returns>The normalized attitude in the requested output representation.</returns>
        internal Quaternion ToUnityGeographicRotation(Quaternion rotation, in GeographicBasis basis)
        {
            return SpatialMath.NormalizeRotation(Alignment * _geographicBasis.RotationFrom(basis) * rotation, nameof(rotation));
        }

        /// <summary>Converts a geographic attitude into the captured local Unity basis.</summary>
        /// <param name="rotation">The finite nonzero attitude in the representation named by this overload.</param>
        /// <param name="position">The source point defining the local displacement or geographic tangent basis.</param>
        /// <returns>The normalized attitude in the requested output representation.</returns>
        public Quaternion ToUnityGeographicRotation(Quaternion rotation, Double3 position)
        {
            RequireSharedGeographic();
            rotation = SpatialMath.NormalizeRotation(rotation, nameof(rotation));

            // Yaw, pitch and roll already use east/up/north. Apply only the geographic and scene rotations.
            return SpatialMath.NormalizeRotation(Alignment
                * _geographicBasis.RotationFrom(GeoPosition.FromEarthCentered(position)) * rotation, nameof(rotation));
        }

        /// <summary>Converts a body-to-ECEF attitude into the captured local Unity basis.</summary>
        /// <param name="rotation">The finite nonzero attitude in the representation named by this overload.</param>
        /// <param name="bodyAxes">The right-handed source body-axis mapping.</param>
        /// <returns>The normalized attitude in the requested output representation.</returns>
        public Quaternion ToUnityEarthCenteredRotation(Quaternion rotation, CoordinateSystem bodyAxes)
        {
            RequireSharedGeographic();
            rotation = SpatialMath.NormalizeRotation(rotation, nameof(rotation));
            bodyAxes = CoordinateSystem.RequireRightHandedBodyAxes(bodyAxes);

            return SpatialMath.NormalizeRotation(Alignment
                * _geographicBasis.ToLocalEarthCenteredRotation(rotation, bodyAxes), nameof(rotation));
        }

        /// <summary>Converts a local Unity attitude into a body-to-ECEF attitude.</summary>
        /// <param name="rotation">The finite nonzero attitude in the representation named by this overload.</param>
        /// <param name="bodyAxes">The right-handed source body-axis mapping.</param>
        /// <returns>The normalized attitude in the requested output representation.</returns>
        public Quaternion ToEarthCenteredRotation(Quaternion rotation, CoordinateSystem bodyAxes)
        {
            RequireSharedGeographic();
            rotation = SpatialMath.NormalizeRotation(rotation, nameof(rotation));
            bodyAxes = CoordinateSystem.RequireRightHandedBodyAxes(bodyAxes);
            return _geographicBasis.ToEarthCenteredRotation(Quaternion.Inverse(Alignment) * rotation, bodyAxes);
        }

        /// <summary>Converts a Unity attitude back to local geographic source axes.</summary>
        /// <param name="rotation">The finite nonzero attitude in the representation named by this overload.</param>
        /// <param name="position">The source point defining the local displacement or geographic tangent basis.</param>
        /// <returns>The normalized attitude in the requested output representation.</returns>
        public Quaternion ToGeographicRotation(Quaternion rotation, GeoPosition position)
        {
            RequireSharedGeographic();
            rotation = SpatialMath.NormalizeRotation(rotation, nameof(rotation));
            Quaternion local = Quaternion.Inverse(_geographicBasis.RotationFrom(position))
                * Quaternion.Inverse(Alignment) * rotation;
            return SpatialMath.NormalizeRotation(_coordinates.Prepared.ToSourceRotation(local), nameof(rotation));
        }

        /// <summary>Converts a source attitude into the captured local Unity basis.</summary>
        /// <param name="rotation">The finite nonzero attitude in the representation named by this overload.</param>
        /// <returns>The normalized attitude in the requested output representation.</returns>
        public Quaternion ToUnityRotation(Quaternion rotation)
        {
            RequirePosition();
            rotation = SpatialMath.NormalizeRotation(rotation, nameof(rotation));
            return SpatialMath.NormalizeRotation(Alignment * _coordinates.Prepared.ToUnityRotation(rotation), nameof(rotation));
        }

        private void RequireSharedGeographic()
        {
            RequirePosition();
            if (_space != ReferenceSpace.Geographic || _inputBasis != SpatialInputBasis.Shared)
            {
                throw new InvalidOperationException("This conversion requires a shared Geographic reference.");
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
