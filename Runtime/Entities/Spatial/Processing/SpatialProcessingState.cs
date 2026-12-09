using System;
using System.Collections.Generic;
using UnityEngine;
using Channel = Emas.SpatialInputUpdate.Channel;
using Representation = Emas.SpatialInputUpdate.Representation;

namespace Emas
{
    /// <summary>Owns converted observations and presentation state for one source.</summary>
    internal sealed class SpatialProcessingState
    {
        private readonly PoseData _data = new PoseData();
        private readonly PoseHistory _history = new PoseHistory();
        private readonly PosePresenter _presenter = new PosePresenter();
        private bool _directPose;
        private RotationSpace _rotationSpace;
        private CoordinateSystem? _earthCenteredBodyAxes;
        private readonly GeographicInput _geographic = new GeographicInput();
        private MotionData _motion;
        private MotionProcessor _processor;
        private readonly GeographicPoint _rawGeography = new GeographicPoint();
        private readonly GeographicPoint _sampledGeography = new GeographicPoint();
        private SpatialInputContext _inputContext = SpatialInputContext.Identity;
        private bool _contextInitialized;
        private long _contextRevision;
        private long _positionContext;
        private long _rotationContext;
        private long _velocityContext;
        private long _accelerationContext;
        private long _angularVelocityContext;
        private ReferenceSpace _positionSpace;
        private ReferenceSpace _sourceAttitudeSpace;
        private ReferenceSpace _velocitySpace;
        private ReferenceSpace _accelerationSpace;
        private ReferenceSpace _angularVelocitySpace;
        private long _appliedRevision;
        private long _appliedContextRevision;
        private long _appliedClockRevision;
        private double _receiptOffset;
        private bool _enabled = true;
        private bool _attached;
        private bool _hasExtrapolation;
        private float _maximumExtrapolation;
        private int _strategyRevision;
        private IExtrapolationStrategy _strategy;
        private readonly List<SpatialFilterProcessor> _filters = new List<SpatialFilterProcessor>();
        private readonly List<SpatialFilterProcessor> _nextFilters = new List<SpatialFilterProcessor>();

        /// <summary>Gets the latest accepted position sample time, or null for arrival-timed input.</summary>
        /// <value>
        /// The original SDK timestamp for the stored position; null before timed input or after a spatial clock reset.
        /// </value>
        internal Timestamp? PositionTime => _data.PositionTime;

        /// <summary>Gets the latest accepted orientation sample time, or null for untimestamped input.</summary>
        /// <value>
        /// The original SDK timestamp for the stored rotation; null before timed input or after a spatial clock reset.
        /// </value>
        internal Timestamp? RotationTime => _data.RotationTime;

        /// <summary>
        /// Gets the last Cartesian source position or absolute ECEF metres after geographic/ECEF input; valid after HasPosition
        /// is true.
        /// </summary>
        /// <value>The raw accepted position, unaffected by extrapolation, smoothing or the projected Unity transform.</value>
        internal Double3 Position
        {
            get
            {
                return _data.Position;
            }
        }

        /// <summary>Gets the last normalized quaternion in RotationSpace; meaningful after HasRotation becomes true.</summary>
        /// <value>The raw accepted orientation, unaffected by smoothing or reference-frame alignment.</value>
        internal Quaternion Rotation
        {
            get
            {
                return _data.Rotation;
            }
        }

        /// <summary>Gets the basis of Rotation: configured source axes, local east/up/north, or body-to-ECEF.</summary>
        /// <value>The representation selected by the last accepted rotation setter.</value>
        internal RotationSpace RotationSpace => _rotationSpace;

        /// <summary>Gets whether a Cartesian or geographic position has been supplied.</summary>
        /// <value>True after the first accepted position input; remains true while attached or temporarily unavailable.</value>
        internal bool HasPosition
        {
            get
            {
                return _data.HasPosition;
            }
        }

        /// <summary>Gets whether absolute source orientation has been supplied.</summary>
        /// <value>True after the first accepted rotation input, independently of position availability.</value>
        /// <remarks>Filters can supply presentation orientation separately, without changing this raw-input flag.</remarks>
        internal bool HasRotation
        {
            get
            {
                return _data.HasRotation;
            }
        }

        /// <summary>
        /// Gets the last supplied Cartesian velocity or ECEF metres per second, also available to Smoothing with extrapolation
        /// disabled.
        /// </summary>
        /// <value>
        /// The accepted SDK velocity, meaningful while <see cref="HasVelocity"/> is true; estimated velocity is not exposed
        /// here.
        /// </value>
        internal Double3 Velocity => _motion != null ? _motion.Velocity : default(Double3);

        /// <summary>Gets whether SDK velocity is available; otherwise timestamped positions may estimate it.</summary>
        /// <value>True after a velocity setter accepts a sample, until supplied velocity is cleared.</value>
        internal bool HasVelocity => _motion != null && _motion.HasVelocity;

        /// <summary>Gets the last supplied Cartesian acceleration or ECEF metres per second squared.</summary>
        /// <value>The accepted SDK linear acceleration, meaningful while <see cref="HasAcceleration"/> is true.</value>
        internal Double3 Acceleration => _motion != null ? _motion.Acceleration : default(Double3);

        /// <summary>Gets whether optional SDK linear acceleration is available.</summary>
        /// <value>True after an acceleration setter accepts a sample, until acceleration is cleared.</value>
        internal bool HasAcceleration => _motion != null && _motion.HasAcceleration;

        /// <summary>Gets the accepted angular velocity in radians per second.</summary>
        /// <value>
        /// Converted Unity-body quaternion rates or right-handed ECEF XYZ rates; meaningful while HasAngularVelocity is true.
        /// </value>
        /// <remarks>Body input uses X right, Y up and Z forward with Quaternion.AngleAxis signs; default aircraft input becomes
        /// (-pitch rate, yaw rate, -roll rate). Geographic ENU input is converted to ECEF. These are angular vectors, not
        /// Euler-angle derivatives.</remarks>
        internal Double3 AngularVelocity => _motion != null ? _motion.AngularVelocity : default(Double3);

        /// <summary>Gets whether optional SDK angular velocity is available for orientation extrapolation.</summary>
        /// <value>True after an angular velocity setter accepts a sample, until the channel is cleared.</value>
        internal bool HasAngularVelocity => _motion != null && _motion.HasAngularVelocity;

        /// <summary>Gets the accepted source context.</summary>
        internal SpatialInputContext InputContext => new SpatialInputContext(_inputContext.Basis, InputSpace,
            _inputContext.Coordinates, _inputContext.FrameId, _contextRevision);

        /// <summary>Gets the latest converted raw observation.</summary>
        internal SpatialObservation Observation => new SpatialObservation(this);

        /// <summary>Gets the retained processors in component order.</summary>
        internal List<SpatialFilterProcessor> Filters => _filters;

        /// <summary>Gets whether prediction or filtering has an associated configuration.</summary>
        internal bool HasProcessing => _hasExtrapolation || _filters.Count > 0;

        /// <summary>Gets whether processing bypass is active.</summary>
        internal bool IsDirect => _directPose;

        /// <summary>Gets whether a position has been prepared for presentation.</summary>
        internal bool HasPreparedPosition => _presenter.HasPosition;

        /// <summary>Gets the monotonic position receipt time in seconds.</summary>
        internal double PositionReceivedTime => _data.PositionReceivedTime;

        /// <summary>Gets the monotonic rotation receipt time in seconds.</summary>
        internal double RotationReceivedTime => _data.RotationReceivedTime;

        /// <summary>Gets whether motion channel state has been created.</summary>
        internal bool HasMotionData => _motion != null;

        /// <summary>Gets the retained independent source motion channels.</summary>
        internal MotionData Motion
        {
            get
            {
                if (_motion == null)
                {
                    _motion = new MotionData(_history);
                }

                return _motion;
            }
        }

        /// <summary>Gets the prediction and filtering state for this source.</summary>
        internal MotionProcessor Processor
        {
            get
            {
                if (_processor == null)
                {
                    _processor = new MotionProcessor(this);
                }

                return _processor;
            }
        }

        /// <summary>Gets the accepted source history owned by this processor.</summary>
        internal PoseHistory History => _history;

        /// <summary>Gets the pure conversion cache for accepted geographic observations.</summary>
        internal GeographicInput Geographic => _geographic;

        /// <summary>Gets the accepted position revision.</summary>
        internal long PositionVersion => _data.PositionVersion;

        /// <summary>Gets the accepted rotation revision.</summary>
        internal long RotationVersion => _data.RotationVersion;

        /// <summary>Gets the body mapping for a compatible ECEF attitude.</summary>
        internal CoordinateSystem? EarthCenteredBodyAxes => InputRotationSpace == RotationSpace.EarthCentered
            ? _earthCenteredBodyAxes : null;

        /// <summary>Gets whether accepted position belongs to the current source basis.</summary>
        internal bool HasInputPosition => HasPosition && _positionContext == _contextRevision;

        /// <summary>Gets whether accepted attitude belongs to the current position representation.</summary>
        internal bool HasInputRotation => HasRotation && _rotationContext == _contextRevision
            && (_rotationSpace == RotationSpace.Source
                ? _sourceAttitudeSpace == InputSpace
                : InputSpace == ReferenceSpace.Geographic);

        /// <summary>Gets whether supplied velocity belongs to the current source basis.</summary>
        internal bool HasInputVelocity => HasVelocity && _velocityContext == _contextRevision && _velocitySpace == InputSpace;

        /// <summary>Gets whether supplied acceleration belongs to the current source basis.</summary>
        internal bool HasInputAcceleration
            => HasAcceleration && _accelerationContext == _contextRevision
            && _accelerationSpace == InputSpace;

        /// <summary>Gets whether supplied angular motion belongs to the current source basis.</summary>
        internal bool HasInputAngularVelocity => HasAngularVelocity && _angularVelocityContext == _contextRevision
            && _angularVelocitySpace == InputSpace;

        /// <summary>Gets the attitude representation used by compatible input or filter estimates.</summary>
        internal RotationSpace InputRotationSpace => HasInputRotation ? _rotationSpace : RotationSpace.Source;

        private Double3 PresentationPosition => _presenter.HasPose ? _presenter.Position : Position;

        private Quaternion PresentationRotation => _presenter.HasPose ? _presenter.Rotation : Rotation;

        private bool HasPresentationPosition => _presenter.HasPose ? _presenter.HasPosition : HasInputPosition;

        private bool HasPresentationRotation => _presenter.HasPose ? _presenter.HasRotation : HasInputRotation;

        private ReferenceSpace InputSpace => HasInputPosition ? _positionSpace
            : HasRotation && _rotationContext == _contextRevision
                ? (_rotationSpace == RotationSpace.Source ? _sourceAttitudeSpace : ReferenceSpace.Geographic)
                : _inputContext.Space;

        /// <summary>Accepts a completed snapshot without retaining pooled storage.</summary>
        /// <param name="packet">The main-thread capture for this source.</param>
        internal void Accept(SpatialInputPacket packet)
        {
            _enabled = packet.Enabled;
            _attached = packet.Attached;
            RebaseTime(packet.ReceiptOffset);
            ConfigureProcessing(packet);
            foreach (SpatialInputUpdate update in packet.Updates)
            {
                AcceptUpdate(update);
            }
        }

        /// <summary>Restores detached input history, skipping raw observations that fail conversion.</summary>
        /// <param name="packet">The previously staged values of a source leaving its Realm.</param>
        /// <returns>True when all retained observations could be restored.</returns>
        internal bool RestoreDetachedInput(SpatialInputPacket packet)
        {
            RebaseTime(packet.ReceiptOffset);
            bool complete = true;
            foreach (SpatialInputUpdate update in packet.Updates)
            {
                try
                {
                    AcceptUpdate(update);
                }
                catch (ArgumentOutOfRangeException) when (IsObservation(update.Kind))
                {
                    complete = false;
                }
            }
            return complete;
        }

        /// <summary>Accepts a staged update by revision, leaving earlier observations untouched.</summary>
        /// <param name="update">One raw channel or control in capture order.</param>
        internal void AcceptUpdate(in SpatialInputUpdate update)
        {
            if (update.Revision <= _appliedRevision)
            {
                return;
            }

            _appliedRevision = update.Revision;
            if (IsObservation(update.Kind))
            {
                // A newer reset or context can replace the control that originally preceded this retained sample.
                ApplyContext(update.Context, update.ReinterpretContext, update.ContextRevision);
                ApplyClockReset(update.ClockRevision, update.ClockReceivedTime);
                AcceptChannel(update);
            }
            else
            {
                AcceptControl(update);
            }
        }

        /// <summary>Gets the raw compatible source for composition.</summary>
        /// <param name="version">The guarded tracking ownership revision.</param>
        /// <returns>A value snapshot of the accepted source.</returns>
        internal SpatialSource Observe(long version)
        {
            SpatialSource source = CaptureSource(version, false);
            return _enabled ? source : source.WithAvailability(false);
        }

        /// <summary>Evaluates playback and prediction at the common spatial tick.</summary>
        /// <param name="evaluation">The requested time, source coordinates and optional bypass.</param>
        /// <param name="version">The guarded tracking ownership revision.</param>
        /// <returns>The source pose for composition.</returns>
        internal SpatialSource Sample(in SpatialEvaluation evaluation, long version)
        {
            if (!_enabled || _attached)
            {
                return Observe(version);
            }

            PreparePresentation(evaluation, evaluation.Tick.ElapsedTime, evaluation.PlaybackDelay,
                evaluation.Input.Coordinates, evaluation.BypassProcessing);
            return CaptureSource(version, true);
        }

        /// <summary>Restarts timing or presentation for a source control.</summary>
        /// <param name="reason">The reset requested by the spatial runtime.</param>
        /// <param name="timestamp">Monotonic receipt time in seconds.</param>
        internal void Reset(SpatialResetReason reason, double timestamp)
        {
            if (reason == SpatialResetReason.Clock)
            {
                ResetTime(timestamp);
                return;
            }
            ResetPresentation();
        }

        /// <summary>Adjusts stored receipt times when the source adopts another monotonic provider.</summary>
        /// <param name="offset">The cumulative difference from the original provider origin.</param>
        internal void RebaseTime(double offset)
        {
            if (offset.Equals(_receiptOffset))
            {
                return;
            }

            _data.RebaseTime(offset - _receiptOffset);
            _receiptOffset = offset;
            ResetTuning();
        }

        /// <summary>Captures active settings for the presentation transition.</summary>
        /// <param name="filters">The active filter configuration signature.</param>
        /// <param name="interpolationDelay">Playback delay in seconds.</param>
        /// <returns>The current tuning values.</returns>
        internal PresentationSettings GetSettings(int filters, float interpolationDelay)
        {
            return new PresentationSettings(_strategy, _maximumExtrapolation, filters, interpolationDelay);
        }

        /// <summary>Copies accepted or prepared pose values without exporting this component.</summary>
        /// <param name="version">The guarded tracking ownership revision.</param>
        /// <param name="presentation">True selects the already prepared presentation pose.</param>
        /// <returns>A host-independent source snapshot.</returns>
        internal SpatialSource CaptureSource(long version, bool presentation)
        {
            bool incompatibleAttitude = HasRotation && _rotationContext == _contextRevision && !HasInputRotation;
            bool position = presentation ? HasPresentationPosition : HasInputPosition;
            bool rotation = presentation ? HasPresentationRotation : HasInputRotation || incompatibleAttitude;
            return new SpatialSource(position ? (presentation ? PresentationPosition : Position) : (Double3?)null,
                rotation ? (presentation ? PresentationRotation : Rotation) : (Quaternion?)null, InputContext,
                position ? PositionTime : null, rotation ? RotationTime : null,
                PositionReceivedTime, RotationReceivedTime, version,
                incompatibleAttitude ? _rotationSpace : InputRotationSpace,
                incompatibleAttitude ? _earthCenteredBodyAxes : EarthCenteredBodyAxes, !incompatibleAttitude,
                presentation && _presenter.HasPose ? _presenter.Observation : Position);
        }

        /// <summary>Prepares this source's presentation without changing its raw observations.</summary>
        /// <param name="clock">The shared playback evaluation.</param>
        /// <param name="timestamp">Monotonic presentation seconds.</param>
        /// <param name="interpolationDelay">The playback delay in seconds.</param>
        /// <param name="sourceAxes">The current source coordinate conventions.</param>
        /// <param name="directPose">Whether range handling bypasses processing.</param>
        internal void PreparePresentation(
            in SpatialEvaluation clock, double timestamp, float interpolationDelay,
            CoordinateSystem sourceAxes,
            bool directPose = false)
        {
            // Attach/Detach reset once at the state transition. Attached roots only
            // inherit their parent; do not update or repeatedly reset their filters.
            if (!_enabled || _attached)
            {
                return;
            }

            if (directPose)
            {
                // Discard old corrections once on entry. Repeated distant updates only copy accepted input.
                if (!_directPose)
                {
                    ResetPresentation();
                    _directPose = true;
                }

                _presenter.Observe(this);
                return;
            }

            if (_directPose)
            {
                // Returning to processed presentation must start from current input, not a stale nearby filter.
                ResetPresentation();
            }

            _presenter.Prepare(this, clock, timestamp, interpolationDelay, sourceAxes);
        }

        /// <summary>Gets a cached tangent basis for a raw or sampled ECEF point.</summary>
        /// <param name="position">The Earth-centered position in metres.</param>
        /// <returns>The pure tangent conversion at that point.</returns>
        internal GeographicBasis BasisAt(Double3 position)
        {
            // The observed point is sampled repeatedly by model preparation. Keep it
            // separate from interpolated/presented points to avoid evicting it on previews.
            return position == Position ? _rawGeography.Get(position, _geographic)
                : _sampledGeography.Get(position, _geographic);
        }

        /// <summary>Gets a pure tangent cache without retaining the root or its tracking host.</summary>
        /// <param name="position">The Earth-centered point selecting raw or sampled storage.</param>
        /// <returns>The cache shared by filters and prediction at that point.</returns>
        internal GeographicPoint GeographyFor(Double3 position)
        {
            return position == Position ? _rawGeography : _sampledGeography;
        }

        private void ResetPrediction()
        {
            if (_processor != null)
            {
                _processor.Reset();
            }
            else
            {
                _history.RestartEstimation();
            }
        }

        private void ResetTuning()
        {
            _presenter.ResetTuning();
        }

        private void ResetTime(double timestamp)
        {
            _data.ResetTime(timestamp);
            _history.Clear();
            _motion?.ResetTime();
            ResetPresentation();
        }

        private static bool IsObservation(Channel channel)
        {
            return channel >= Channel.Position && channel <= Channel.AngularVelocity;
        }

        private void ConfigureProcessing(SpatialInputPacket packet)
        {
            _hasExtrapolation = packet.Strategy.IsConfigured;
            _maximumExtrapolation = packet.MaximumExtrapolation;
            if (packet.StrategyRevision != _strategyRevision)
            {
                _strategy = packet.Strategy.Create();
                _strategyRevision = packet.StrategyRevision;
            }
            packet.Strategy.Configure(_strategy);

            foreach (SpatialFilterSettings settings in packet.Filters)
            {
                SpatialFilterProcessor processor = null;
                foreach (SpatialFilterProcessor candidate in _filters)
                {
                    if (candidate.Id == settings.Id)
                    {
                        processor = candidate;
                        break;
                    }
                }

                if (processor == null)
                {
                    processor = new SpatialFilterProcessor(settings);
                }
                else
                {
                    processor.Configure(settings);
                }
                _nextFilters.Add(processor);
            }
            _filters.Clear();
            _filters.AddRange(_nextFilters);
            _nextFilters.Clear();
        }

        private void AcceptChannel(in SpatialInputUpdate update)
        {
            bool geographic = update.Form == Representation.Geographic;
            bool earthCentered = geographic || update.Form == Representation.EarthCentered;
            ReferenceSpace space = update.InputSpace;
            double receivedTime = update.ReceivedTime + _receiptOffset;
            switch (update.Kind)
            {
                case Channel.Position:
                    StorePosition(geographic ? _geographic.Position(update.Geographic) : update.Vector,
                        update.Time, receivedTime, space, update.PositionSpaceChanged);
                    break;
                case Channel.Rotation:
                    StoreRotation(update, receivedTime);
                    break;
                case Channel.Velocity:
                    StoreVelocity(geographic ? _geographic.Velocity(update.Geographic, update.Vector) : update.Vector,
                        update.Time, space);
                    break;
                case Channel.Acceleration:
                    StoreAcceleration(geographic ? _geographic.Acceleration(update.Geographic, update.Vector) : update.Vector,
                        update.Time, space);
                    break;
                case Channel.AngularVelocity:
                    Double3 rate = geographic ? _geographic.AngularVelocity(update.Geographic, update.Vector)
                        : earthCentered ? update.Vector : update.Axes.ToUnityAngularVelocity(update.Vector);
                    StoreAngularVelocity(rate, earthCentered, update.Time, space);
                    break;
            }
        }

        private void AcceptControl(in SpatialInputUpdate update)
        {
            switch (update.Kind)
            {
                case Channel.Context:
                case Channel.ExplicitContext:
                    ApplyContext(update.Context, update.Kind == Channel.ExplicitContext, update.Revision);
                    break;
                case Channel.ClearVelocity:
                    Motion.ClearVelocity();
                    break;
                case Channel.ClearAcceleration:
                    Motion.ClearAcceleration();
                    break;
                case Channel.ClearAngularVelocity:
                    Motion.ClearAngularVelocity();
                    break;
                case Channel.ResetPresentation:
                    ResetPresentation();
                    break;
                case Channel.ResetPrediction:
                    ResetPrediction();
                    break;
                case Channel.ResetTuning:
                    ResetTuning();
                    break;
                case Channel.ResetClock:
                    ApplyClockReset(update.Revision, update.ReceivedTime);
                    break;
            }
        }

        private void ApplyContext(SpatialInputContext context, bool reinterpret, long revision)
        {
            if (revision > _appliedContextRevision)
            {
                _appliedContextRevision = revision;
                ConfigureInput(context, reinterpret);
            }
        }

        private void ApplyClockReset(long revision, double relativeReceivedTime)
        {
            if (revision > _appliedClockRevision)
            {
                _appliedClockRevision = revision;
                ResetTime(relativeReceivedTime + _receiptOffset);
            }
        }

        private void StoreRotation(in SpatialInputUpdate update, double receivedTime)
        {
            RotationSpace space = update.Form == Representation.Geographic ? RotationSpace.Geographic
                : update.Form == Representation.EarthCentered ? RotationSpace.EarthCentered : RotationSpace.Source;
            ReferenceSpace attitudeSpace = update.InputSpace;
            CoordinateSystem? axes = space == RotationSpace.EarthCentered ? update.Axes : (CoordinateSystem?)null;
            Quaternion rotation = space == RotationSpace.Geographic
                ? SpatialMath.GeographicRotation(update.Vector.X, update.Vector.Y, update.Vector.Z)
                : SpatialMath.NormalizeRotation(update.Rotation, nameof(update.Rotation));
            bool changed = _rotationSpace != space || _rotationContext != _contextRevision
                || (space == RotationSpace.Source && _sourceAttitudeSpace != attitudeSpace)
                || !_earthCenteredBodyAxes.Equals(axes);
            if (!_data.SetRotation(rotation, update.Time, receivedTime, changed))
            {
                return;
            }

            if (changed)
            {
                ResetRotationSmoothing();
            }
            _rotationSpace = space;
            _sourceAttitudeSpace = attitudeSpace;
            _earthCenteredBodyAxes = axes;
            StoreRotationHistory(update.Time);
        }

        private void ResetPresentation()
        {
            _presenter.Reset();
            _directPose = false;
            ResetPoseHistory();
            ResetPrediction();
        }

        private void ConfigureInput(SpatialInputContext context, bool reinterpret)
        {
            bool roleChanged = _inputContext.Basis != context.Basis;
            bool spaceChanged = _inputContext.Space != context.Space;
            ReferenceSpace rotationSpace = _rotationSpace == RotationSpace.Source
                ? _sourceAttitudeSpace : ReferenceSpace.Geographic;
            bool positionChanged = roleChanged || (spaceChanged && HasPosition && _positionSpace != context.Space);
            bool rotationChanged = roleChanged || (spaceChanged && HasRotation && rotationSpace != context.Space);
            bool velocityChanged = roleChanged || (spaceChanged && HasVelocity && _velocitySpace != context.Space);
            bool accelerationChanged = roleChanged || (spaceChanged && HasAcceleration && _accelerationSpace != context.Space);
            bool angularChanged = roleChanged || (spaceChanged && HasAngularVelocity && _angularVelocitySpace != context.Space);
            bool reset = _contextInitialized
                && (positionChanged || rotationChanged || velocityChanged || accelerationChanged || angularChanged);
            _inputContext = context;
            if (reset)
            {
                long previous = _contextRevision;
                _contextRevision++;
                if (!positionChanged && _positionContext == previous)
                {
                    _positionContext = _contextRevision;
                }
                if (!rotationChanged && _rotationContext == previous)
                {
                    _rotationContext = _contextRevision;
                }
                if (!roleChanged && _velocityContext == previous && _velocitySpace == context.Space)
                {
                    _velocityContext = _contextRevision;
                }
                if (!roleChanged && _accelerationContext == previous && _accelerationSpace == context.Space)
                {
                    _accelerationContext = _contextRevision;
                }
                if (!roleChanged && _angularVelocityContext == previous && _angularVelocitySpace == context.Space)
                {
                    _angularVelocityContext = _contextRevision;
                }
                ClearIncompatibleMotionHistory();
                ResetPresentation();
            }
            if (!_contextInitialized || reinterpret)
            {
                _positionContext = _contextRevision;
                _rotationContext = _contextRevision;
                _velocityContext = _contextRevision;
                _accelerationContext = _contextRevision;
                _angularVelocityContext = _contextRevision;
                if (reinterpret)
                {
                    _positionSpace = context.Space;
                    _sourceAttitudeSpace = context.Space;
                    _velocitySpace = context.Space;
                    _accelerationSpace = context.Space;
                    _angularVelocitySpace = _motion != null && _motion.AngularVelocityIsWorld
                        ? ReferenceSpace.Geographic : context.Space;
                }
                if (reinterpret && reset)
                {
                    ResetPoseHistory();
                }
            }
            _contextInitialized = true;
        }

        private void ResetPoseHistory()
        {
            // After a reset, start the new history with the samples we still have.
            _history.ClearPosition();
            _history.ClearRotation();
            if (HasInputPosition && PositionTime.HasValue)
            {
                _history.AddPosition(Position, PositionTime.Value);
            }

            if (HasInputRotation && RotationTime.HasValue)
            {
                _history.AddRotation(Rotation, RotationTime.Value);
            }
        }

        private void ResetRotationSmoothing()
        {
            // Clear corrections that were calculated using the old rotation axes.
            _presenter.ResetRotation();
            _history.ClearRotation();
            _processor?.ResetRotationFilters();

        }

        private void StorePosition(Double3 position, Timestamp? sampleTime, double receivedTime, ReferenceSpace space,
            bool positionSpaceChanged)
        {
            // Check packet times first. Add only accepted samples with timestamps to playback history.
            long previousVersion = _data.PositionVersion;
            bool changedSpace = HasPosition && _positionSpace != space;
            if (!_data.SetPosition(position, sampleTime, receivedTime,
                changedSpace || _positionContext != _contextRevision))
            {
                return;
            }

            _positionSpace = space;
            if (_data.PositionVersion != previousVersion)
            {
                _positionContext = _contextRevision;
            }
            if (positionSpaceChanged)
            {
                ReferenceSpace attitudeSpace = _rotationSpace == RotationSpace.Source
                    ? _sourceAttitudeSpace : ReferenceSpace.Geographic;
                if (attitudeSpace != space)
                {
                    _rotationContext = _contextRevision - 1;
                }
                ClearIncompatibleMotionHistory();
                ResetPresentation();
            }
            if (sampleTime.HasValue)
            {
                _history.AddPosition(position, sampleTime.Value);
            }
            else
            {
                _history.ClearPosition();
            }
        }

        private void StoreRotationHistory(Timestamp? sampleTime)
        {
            _rotationContext = _contextRevision;
            if (sampleTime.HasValue)
            {
                _history.AddRotation(Rotation, sampleTime.Value);
            }
            else
            {
                _history.ClearRotation();
            }
        }

        private void StoreVelocity(Double3 velocity, Timestamp? sampleTime, ReferenceSpace space)
        {
            if (Motion.StoreVelocity(velocity, sampleTime, _velocityContext != _contextRevision || _velocitySpace != space))
            {
                _velocityContext = _contextRevision;
                _velocitySpace = space;
            }
        }

        private void ClearIncompatibleMotionHistory()
        {
            if (!HasInputVelocity)
            {
                _history.ClearVelocity();
            }
            if (!HasInputAcceleration)
            {
                _history.ClearAcceleration();
            }
            if (!HasInputAngularVelocity)
            {
                _history.ClearAngularVelocity();
            }
        }

        private void StoreAcceleration(Double3 acceleration, Timestamp? sampleTime, ReferenceSpace space)
        {
            if (Motion.StoreAcceleration(acceleration, sampleTime,
                _accelerationContext != _contextRevision || _accelerationSpace != space))
            {
                _accelerationContext = _contextRevision;
                _accelerationSpace = space;
            }
        }

        private void StoreAngularVelocity(Double3 angularVelocity, bool world, Timestamp? sampleTime, ReferenceSpace space)
        {
            if (Motion.StoreAngularVelocity(angularVelocity, world, sampleTime,
                _angularVelocityContext != _contextRevision || _angularVelocitySpace != space))
            {
                _angularVelocityContext = _contextRevision;
                _angularVelocitySpace = space;
            }
        }

    }
}
