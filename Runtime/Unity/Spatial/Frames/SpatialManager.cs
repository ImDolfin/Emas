using System;
using UnityEngine;

namespace Emas
{
    /// <summary>Resolves one frame from immutable source values without tracking-host access.</summary>
    internal sealed class SpatialManager
    {
        /// <summary>Copies completed projection state without the frame definition or its source port.</summary>
        internal readonly struct Completed
        {
            private readonly LocalProjection _projection;
            private readonly SpatialSource _lastSource;
            private readonly bool _hasSource;
            private readonly FrameSnapshot _settings;
            private readonly Quaternion _sourceRotation;
            private readonly Double3 _sourcePosition;
            private readonly ReferenceSpace _sourceSpace;
            private readonly GeographicBasis _geographicBasis;
            private readonly bool _isAvailable;
            private readonly ProjectionContext? _context;

            /// <summary>Gets the identity of the completed frame.</summary>
            internal long Id
            {
                get;
            }

            /// <summary>Copies the values needed for completed projection.</summary>
            /// <param name="manager">The evaluated frame.</param>
            internal Completed(SpatialManager manager)
            {
                Id = manager.Id;
                _projection = manager._projection;
                _lastSource = manager._lastSource;
                _hasSource = manager._hasSource;
                _settings = manager._settings;
                _sourceRotation = manager._sourceRotation;
                _sourcePosition = manager._sourcePosition;
                _sourceSpace = manager._sourceSpace;
                _geographicBasis = manager._geographicBasis;
                _isAvailable = manager.IsAvailable;
                _context = manager.Context;
            }

            /// <summary>Imports completed values without changing the registered definition.</summary>
            /// <param name="manager">The facade frame with the same identity.</param>
            internal void ApplyTo(SpatialManager manager)
            {
                manager._projection = _projection;
                manager._lastSource = _lastSource;
                manager._hasSource = _hasSource;
                manager._settings = _settings;
                manager._sourceRotation = _sourceRotation;
                manager._sourcePosition = _sourcePosition;
                manager._sourceSpace = _sourceSpace;
                manager._geographicBasis = _geographicBasis;
                manager.IsAvailable = _isAvailable;
                manager.Context = _context;
            }
        }

        private LocalProjection _projection;
        private SpatialSource _lastSource;
        private bool _hasSource;
        private FrameSnapshot _settings;
        private Quaternion _sourceRotation = Quaternion.identity;
        private Double3 _sourcePosition;
        private ReferenceSpace _sourceSpace;
        private GeographicBasis _geographicBasis;
        private ISpatialSource _source;

        /// <summary>Gets the active registration identity.</summary>
        internal long Id
        {
            get;
        }
        /// <summary>Gets the live definition, or null for a computation frame.</summary>
        internal ReferenceFrame Frame
        {
            get;
        }
        /// <summary>Gets the declared input interpretation.</summary>
        internal SpatialInputBasis InputBasis
        {
            get;
        }
        /// <summary>Gets or sets the connected outer manager.</summary>
        internal SpatialManager Parent
        {
            get; set;
        }
        /// <summary>Gets or sets whether this registration is live.</summary>
        internal bool Active { get; set; } = true;
        /// <summary>Gets whether the current source supplied a usable pose.</summary>
        internal bool IsAvailable
        {
            get; private set;
        }
        /// <summary>Gets the immutable most recent local context.</summary>
        internal ProjectionContext? Context
        {
            get; private set;
        }
        /// <summary>Gets the source captured before processing callbacks.</summary>
        internal ISpatialSource Source => _source;

        /// <summary>Creates one frame graph node.</summary>
        /// <param name="id">The registration identity.</param>
        /// <param name="frame">The referenced definition.</param>
        /// <param name="inputBasis">The registered input interpretation.</param>
        internal SpatialManager(long id, ReferenceFrame frame, SpatialInputBasis inputBasis)
        {
            Id = id;
            Frame = frame;
            InputBasis = inputBasis;
        }

        /// <summary>Copies frame settings before any source callback can edit them.</summary>
        internal void CaptureSettings()
        {
            if (Frame != null)
            {
                SetSettings(new FrameSnapshot(Frame), Frame.Source);
            }
        }

        /// <summary>Installs copied settings and a source port owned by this runtime.</summary>
        /// <param name="settings">The copied settings.</param>
        /// <param name="source">The resolved source port, or null for a manual origin.</param>
        internal void SetSettings(FrameSnapshot settings, ISpatialSource source)
        {
            _settings = settings;
            _source = source;
        }

        /// <summary>Resolves one source and retains the last valid origin during temporary loss.</summary>
        /// <param name="source">The source sampled at the shared target.</param>
        internal void Resolve(SpatialSource source)
        {
            if (_source == null)
            {
                source = _settings.Manual;
            }
            bool independent = source.Context.Basis == SpatialInputBasis.Shared
                || (Parent != null && Parent.InputBasis == SpatialInputBasis.FrameLocal
                    && source.Context.Basis == SpatialInputBasis.FrameLocal && source.Context.FrameId == Parent.Id);
            IsAvailable = source.IsAvailable && source.HasPosition && independent
                && (source.Context.Space != ReferenceSpace.Geographic || source.Position != default(Double3))
                && (!source.HasRotation || source.Context.Space == ReferenceSpace.Geographic
                    || source.RotationSpace == RotationSpace.Source);
            if (IsAvailable && source.Context.Space == ReferenceSpace.Geographic)
            {
                try
                {
                    GeoPosition.FromEarthCentered(source.Position);
                }
                catch (ArgumentOutOfRangeException)
                {
                    IsAvailable = false;
                }
            }
            if (!IsAvailable && !_hasSource)
            {
                Context = null;
                return;
            }

            SpatialSource captured = IsAvailable ? source : _lastSource;
            _sourceSpace = captured.Context.Space;
            _sourcePosition = _sourceSpace == ReferenceSpace.Geographic
                ? captured.Position : captured.Context.Coordinates.ToUnity(captured.Position);
            _geographicBasis = _sourceSpace == ReferenceSpace.Geographic
                ? new GeographicBasis(GeoPosition.FromEarthCentered(_sourcePosition)) : default(GeographicBasis);
            _sourceRotation = SourceRotation(captured);
            _lastSource = captured;
            _hasSource = true;
            Quaternion alignment = InputBasis == SpatialInputBasis.FrameLocal
                ? _settings.Rotation : _settings.Rotation * (_settings.FollowRotation
                    ? Quaternion.Inverse(_sourceRotation) : Quaternion.identity);
            CoordinateSystem axes = InputBasis == SpatialInputBasis.FrameLocal ? _settings.Coordinates : CoordinateSystem.Unity;
            LocalProjection local = new LocalProjection(true, _sourcePosition, _settings.Position,
                SpatialMath.NormalizeRotation(alignment, nameof(alignment)), axes, _settings.MaxDistance,
                _sourceSpace, _sourceSpace == ReferenceSpace.Geographic ? _geographicBasis : (GeographicBasis?)null,
                InputBasis);
            _projection = local;
            SpatialSource descriptor = new SpatialSource(
                captured.Position,
                captured.HasRotation ? captured.Rotation : (Quaternion?)null,
                captured.Context, captured.PositionTime, captured.RotationTime, captured.PositionReceivedTime,
                captured.RotationReceivedTime, captured.Version, captured.RotationSpace, captured.EarthCenteredBodyAxes,
                IsAvailable, captured.ObservationPosition);
            Context = new ProjectionContext(local, descriptor);
        }

        /// <summary>Transforms one input through this local stage and its connected outer stages.</summary>
        /// <param name="source">The source-space input.</param>
        /// <param name="ignoreRange">True composes a group origin independently of entity visibility limits.</param>
        /// <param name="includeRotation">False converts only position for observation-range checks.</param>
        /// <returns>The transformed value, or an unavailable snapshot when the path cannot resolve.</returns>
        internal SpatialSource Project(SpatialSource source, bool ignoreRange = false, bool includeRotation = true)
        {
            if (!Active || !Context.HasValue || !source.IsAvailable || !source.HasPosition)
            {
                return default(SpatialSource);
            }
            LocalProjection projection = _projection;
            if (ignoreRange)
            {
                projection = new LocalProjection(true, _sourcePosition, _settings.Position,
                    projection.Alignment, projection.Coordinates, null, _sourceSpace,
                    _sourceSpace == ReferenceSpace.Geographic ? _geographicBasis : (GeographicBasis?)null, InputBasis);
            }
            Double3 position;
            Quaternion rotation;
            if (InputBasis == SpatialInputBasis.FrameLocal)
            {
                if (source.Context.Basis != SpatialInputBasis.FrameLocal || source.Context.FrameId != Id
                    || source.Context.Space != ReferenceSpace.Cartesian
                    || (source.HasRotation && source.RotationSpace != RotationSpace.Source))
                {
                    return default(SpatialSource);
                }
                Double3 declaredLocal = _settings.Coordinates.ToSource(source.Context.Coordinates.ToUnity(source.Position));
                if (!projection.TryProjectPosition(declaredLocal, out position))
                {
                    return default(SpatialSource);
                }
                rotation = includeRotation && source.HasRotation ? _settings.Rotation
                    * source.Context.Coordinates.ToUnityRotation(source.Rotation) : Quaternion.identity;
                Quaternion groupRotation = _settings.FollowRotation ? _sourceRotation : Quaternion.identity;
                Double3 groupOffset = SpatialMath.Rotate(groupRotation, position);
                position = _sourcePosition + (_sourceSpace == ReferenceSpace.Geographic
                    ? _geographicBasis.ToEarthCentered(groupOffset) : groupOffset);
                rotation = groupRotation * rotation;
                RotationSpace rotationSpace = RotationSpace.Source;
                CoordinateSystem? bodyAxes = null;
                if (_sourceSpace == ReferenceSpace.Geographic)
                {
                    if (includeRotation && source.HasRotation)
                    {
                        rotation = _geographicBasis.ToEarthCenteredRotation(rotation, CoordinateSystem.NorthEastDown);
                    }
                    rotationSpace = RotationSpace.EarthCentered;
                    bodyAxes = CoordinateSystem.NorthEastDown;
                }
                source = new SpatialSource(position, includeRotation && source.HasRotation ? rotation : (Quaternion?)null,
                    new SpatialInputContext(_lastSource.Context.Basis, _sourceSpace, CoordinateSystem.Unity,
                        _lastSource.Context.FrameId),
                    source.PositionTime, source.RotationTime, source.PositionReceivedTime, source.RotationReceivedTime,
                    source.Version, rotationSpace, bodyAxes);
                return Parent != null ? Parent.Project(source, ignoreRange, includeRotation) : source;
            }

            if (source.Context.Basis != SpatialInputBasis.Shared || source.Context.Space != _sourceSpace)
            {
                return default(SpatialSource);
            }
            Double3 canonical = _sourceSpace == ReferenceSpace.Geographic ? source.Position
                : source.Context.Coordinates.ToUnity(source.Position);
            if (!projection.TryProjectPosition(canonical, out position))
            {
                return default(SpatialSource);
            }
            rotation = includeRotation ? ProjectRotation(projection, source) : Quaternion.identity;
            return new SpatialSource(position, includeRotation && source.HasRotation ? rotation : (Quaternion?)null,
                SpatialInputContext.Identity, source.PositionTime, source.RotationTime,
                source.PositionReceivedTime, source.RotationReceivedTime, source.Version);
        }

        /// <summary>Checks the active output path's visibility limits for an attachment.</summary>
        /// <param name="position">The fully composed Unity-space position.</param>
        /// <returns>True when all relevant limits permit the final placement.</returns>
        internal bool IsWithinOutputRange(Double3 position)
        {
            if (!Context.HasValue)
            {
                return false;
            }
            if (InputBasis == SpatialInputBasis.Shared)
            {
                return _projection.ContainsUnityPosition(position);
            }
            if (_settings.MaxDistance.HasValue)
            {
                SpatialSource origin = Project(new SpatialSource(default(Double3), Quaternion.identity,
                    new SpatialInputContext(SpatialInputBasis.FrameLocal, ReferenceSpace.Cartesian,
                        CoordinateSystem.Unity, Id)), true);
                if (!origin.IsAvailable || Double3.Distance(origin.Position, position) > _settings.MaxDistance.Value)
                {
                    return false;
                }
            }
            return Parent == null || Parent.IsWithinOutputRange(position);
        }

        private Quaternion SourceRotation(SpatialSource source)
        {
            if (!source.HasRotation)
            {
                return Quaternion.identity;
            }
            if (_sourceSpace == ReferenceSpace.Geographic)
            {
                if (source.RotationSpace == RotationSpace.EarthCentered)
                {
                    return _geographicBasis.ToLocalEarthCenteredRotation(source.Rotation,
                        source.EarthCenteredBodyAxes ?? CoordinateSystem.NorthEastDown);
                }
                return source.RotationSpace == RotationSpace.Geographic ? source.Rotation
                    : source.Context.Coordinates.ToUnityRotation(source.Rotation);
            }
            if (source.RotationSpace != RotationSpace.Source)
            {
                throw new InvalidOperationException("Geographic attitudes require an Earth-centered source basis.");
            }
            return source.Context.Coordinates.ToUnityRotation(source.Rotation);
        }

        private static Quaternion ProjectRotation(LocalProjection projection, SpatialSource source)
        {
            if (!source.HasRotation)
            {
                return Quaternion.identity;
            }
            if (source.Context.Space == ReferenceSpace.Geographic)
            {
                if (source.RotationSpace == RotationSpace.EarthCentered)
                {
                    return projection.ToUnityEarthCenteredRotation(source.Rotation,
                        source.EarthCenteredBodyAxes ?? CoordinateSystem.NorthEastDown);
                }
                Quaternion local = source.RotationSpace == RotationSpace.Geographic ? source.Rotation
                    : source.Context.Coordinates.ToUnityRotation(source.Rotation);
                return projection.ToUnityGeographicRotation(local, source.Position);
            }
            return projection.ToUnityRotation(source.Context.Coordinates.ToUnityRotation(source.Rotation));
        }
    }
}
