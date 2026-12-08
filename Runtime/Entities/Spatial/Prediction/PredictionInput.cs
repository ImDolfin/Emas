using System;
using System.Collections.Generic;
using UnityEngine;

namespace Emas
{
    // Keeps filtered observations and their history separate from accepted SDK inputs.
    internal sealed class PredictionInput
    {
        private readonly struct Observation
        {
            internal readonly int Channel;
            internal readonly Timestamp Time;
            internal readonly Double3 Vector;
            internal readonly Quaternion Rotation;

            internal Observation(int channel, Timestamp time, Double3 vector, Quaternion rotation)
            {
                Channel = channel;
                Time = time;
                Vector = vector;
                Rotation = rotation;
            }
        }

        private const int PositionChannel = 0;
        private const int RotationChannel = 1;
        private const int VelocityChannel = 2;
        private const int AccelerationChannel = 3;
        private const int AngularVelocityChannel = 4;
        private const int ObservationChannelCount = 5;

        private const long UnseenSourceVersion = -1;

        private static readonly Comparison<Observation> _compare = Compare;
        private readonly List<Observation> _pending = new List<Observation>();
        private readonly Timestamp?[] _seen = new Timestamp?[ObservationChannelCount];
        private FilterState _source;
        private bool _initialized;
        private readonly Spatial _spatial;
        private readonly List<Filter> _filters = new List<Filter>();
        private PoseHistory _history;
        private MotionData _motion;
        private FilterState _state;
        private bool _filtering;
        private int _signature;
        private long _positionVersion;
        private long _rotationVersion;
        private long _rawPositionVersion = UnseenSourceVersion;
        private long _rawRotationVersion = UnseenSourceVersion;
        private long _packetHistoryVersion;
        private Timestamp? _packetTime;
        private double? _positionReceivedTime;
        private double? _rotationReceivedTime;

        internal Spatial Spatial => _spatial;
        internal Ghost Ghost => _spatial.Ghost;
        internal RotationSpace RotationSpace => _spatial.InputRotationSpace;
        internal CoordinateSystem? EarthCenteredBodyAxes => _spatial.EarthCenteredBodyAxes;
        internal bool HasPosition => _filtering ? _state.Position.HasValue : _spatial.HasInputPosition;
        internal bool HasRotation => _filtering ? _state.Rotation.HasValue : _spatial.HasInputRotation;
        internal Double3 Position => _filtering ? _state.Position.GetValueOrDefault() : _spatial.Position;
        internal Quaternion Rotation => _filtering ? _state.Rotation ?? Quaternion.identity : _spatial.Rotation;
        internal Timestamp? PositionTime => _filtering ? _state.PositionTime
            : _spatial.HasInputPosition ? _spatial.PositionTime : null;
        internal Timestamp? RotationTime => _filtering ? _state.RotationTime
            : _spatial.HasInputRotation ? _spatial.RotationTime : null;
        internal double PositionReceivedTime => _filtering && !_spatial.HasInputPosition
            ? _positionReceivedTime.GetValueOrDefault() : _spatial.PositionReceivedTime;
        internal double RotationReceivedTime => _filtering && !_spatial.HasInputRotation
            ? _rotationReceivedTime.GetValueOrDefault() : _spatial.RotationReceivedTime;
        internal long PositionVersion => _filtering ? _positionVersion : _spatial.PositionVersion;
        internal long RotationVersion => _filtering ? _rotationVersion : _spatial.RotationVersion;
        internal PoseHistory History => _filtering ? _history : _spatial.History;
        internal MotionData Motion => _filtering ? _motion : _spatial.Motion;

        /// <summary>Gets whether velocity is available in this prediction input's source basis.</summary>
        internal bool HasVelocity => _filtering ? _motion.HasVelocity : _spatial.HasInputVelocity;

        /// <summary>Gets whether acceleration is available in this prediction input's source basis.</summary>
        internal bool HasAcceleration => _filtering ? _motion.HasAcceleration : _spatial.HasInputAcceleration;

        /// <summary>Gets whether angular motion is available in this prediction input's source basis.</summary>
        internal bool HasAngularVelocity => _filtering ? _motion.HasAngularVelocity : _spatial.HasInputAngularVelocity;
        internal int Signature => _signature;

        internal PredictionInput(Spatial spatial)
        {
            _spatial = spatial;
        }

        /// <summary>Updates the filtered input from accepted observations.</summary>
        /// <param name="axes">The source coordinate axes.</param>
        /// <param name="timestamp">The time of this update in monotonic seconds.</param>
        /// <returns>Whether the active filter configuration changed.</returns>
        internal bool Refresh(CoordinateSystem axes, double timestamp)
        {
            _spatial.GetComponents(_filters);
            int signature = 0;
            bool filtering = false;
            for (int index = 0; index < _filters.Count; index++)
            {
                Filter filter = _filters[index];
                if (Enabled(filter))
                {
                    filtering = true;
                    signature = unchecked((signature * 397 ^ filter.GetInstanceID()) * 397 ^ filter.SettingsVersion);
                }
            }

            bool changed = filtering != _filtering || signature != _signature;
            if (changed)
            {
                _positionReceivedTime = null;
                _rotationReceivedTime = null;
                if (_history != null)
                {
                    // Do not fit across a change of estimator, order or configuration.
                    _history.Clear();
                    _motion = new MotionData(_history);
                }
            }

            _signature = signature;
            _filtering = filtering;
            if (!filtering)
            {
                for (int index = 0; index < _filters.Count; index++)
                {
                    _filters[index].Deactivate();
                }

                _initialized = false;
                _source = default(FilterState);
                _packetTime = null;
                Array.Clear(_seen, 0, _seen.Length);
                return changed;
            }

            InitializeFiltering();
            RefreshObservations(axes, timestamp, changed);
            return changed;
        }

        internal GeographicBasis BasisAt(Double3 position)
        {
            return _spatial.BasisAt(position);
        }

        /// <summary>Discards accepted-input estimates and resets the filters.</summary>
        internal void Reset()
        {
            _history?.Clear();
            if (_history != null)
            {
                _motion = new MotionData(_history);
            }

            _state = default(FilterState);
            _source = default(FilterState);
            _initialized = false;
            _packetTime = null;
            Array.Clear(_seen, 0, _seen.Length);
            _rawPositionVersion = UnseenSourceVersion;
            _rawRotationVersion = UnseenSourceVersion;
            _positionReceivedTime = null;
            _rotationReceivedTime = null;

            // Reset application estimators only after the accepted-input caches are consistent.
            System.Runtime.ExceptionServices.ExceptionDispatchInfo failure = null;
            for (int index = 0; index < _filters.Count; index++)
            {
                Filter filter = _filters[index];
                if (filter == null)
                {
                    continue;
                }

                try
                {
                    filter.ClearState();
                }
                catch (Exception exception)
                {
                    if (failure == null)
                    {
                        failure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(exception);
                    }
                }
            }

            failure?.Throw();
        }

        private void InitializeFiltering()
        {
            if (_history == null)
            {
                _history = new PoseHistory();
                _motion = new MotionData(_history);
            }

            if (_initialized)
            {
                return;
            }

            // Replaying accepted batches preserves interpolation and derivative history.
            // Samples with the same SDK timestamp enter the filters as one coherent state.
            for (int index = 0; index < _filters.Count; index++)
            {
                _filters[index].ClearState();
            }

            _initialized = true;
        }

        private void RefreshObservations(CoordinateSystem axes, double timestamp, bool changed)
        {
            MotionData rawMotion = _spatial.HasMotionData ? _spatial.Motion : null;
            bool hasAngularVelocity = _spatial.HasInputAngularVelocity;
            bool angularFrameChanged = UpdateAngularFrame(hasAngularVelocity && rawMotion.AngularVelocityIsWorld);

            long historyVersion = _spatial.History.Version;
            Timestamp? packetTime = GetCompletePacketTime(rawMotion, hasAngularVelocity);
            bool canUsePacket = !changed && !angularFrameChanged && _packetTime.HasValue && packetTime.HasValue;
            // Each newer timed channel accounts for one history write. Extra writes require replay.
            bool freshPacket = canUsePacket
                && historyVersion == _packetHistoryVersion + _seen.Length
                && packetTime.Value.CompareTo(_packetTime.Value) > 0;
            bool heldPacket = canUsePacket && historyVersion == _packetHistoryVersion
                && packetTime.Value.Equals(_packetTime.Value);

            _packetTime = null;
            if (freshPacket)
            {
                CollectCompletePacket(rawMotion, packetTime.Value);
                // Replay adds zero elapsed seconds for the newest sample.
                Apply(_source, axes, timestamp + 0d);
            }
            else if (heldPacket)
            {
                // Held observations keep their SDK values while filter time advances.
                Apply(_source, axes, timestamp);
            }
            else
            {
                CollectPendingObservations(rawMotion);
                ReplayPendingObservations(axes, timestamp);
            }

            // A callback can change the raw history while the filters run.
            if (packetTime.HasValue && _initialized && _spatial.History.Version == historyVersion
                && (freshPacket || heldPacket || SawCompletePacket(packetTime.Value)))
            {
                _packetHistoryVersion = historyVersion;
                _packetTime = packetTime;
            }
        }

        private bool UpdateAngularFrame(bool angularWorld)
        {
            bool changed = _source.AngularVelocityIsWorld != angularWorld;
            if (changed)
            {
                // A newly selected angular frame cannot relabel an older value while
                // replaying pose samples that precede the new rate's creation time.
                _source.AngularVelocity = null;
                _source.AngularVelocityTime = null;
                _seen[AngularVelocityChannel] = null;
            }

            _source.AngularVelocityIsWorld = angularWorld;
            return changed;
        }

        private Timestamp? GetCompletePacketTime(MotionData rawMotion, bool hasAngularVelocity)
        {
            Timestamp? positionTime = _spatial.PositionTime;
            if (!positionTime.HasValue || !hasAngularVelocity || !_spatial.HasInputPosition
                || !_spatial.HasInputRotation || !_spatial.HasInputVelocity || !_spatial.HasInputAcceleration)
            {
                return null;
            }

            Timestamp time = positionTime.Value;
            return IsAtTime(_spatial.RotationTime, time) && IsAtTime(rawMotion.VelocityTime, time)
                && IsAtTime(rawMotion.AccelerationTime, time) && IsAtTime(rawMotion.AngularVelocityTime, time)
                ? positionTime : null;
        }

        private static bool IsAtTime(Timestamp? sampleTime, Timestamp time)
        {
            return sampleTime.HasValue && sampleTime.GetValueOrDefault().Equals(time);
        }

        private bool SawCompletePacket(Timestamp time)
        {
            for (int channel = 0; channel < _seen.Length; channel++)
            {
                if (!IsAtTime(_seen[channel], time))
                {
                    return false;
                }
            }

            return true;
        }

        private void CollectCompletePacket(MotionData rawMotion, Timestamp time)
        {
            _source.Position = _spatial.Position;
            _source.PositionTime = time;
            _source.Rotation = _spatial.Rotation;
            _source.RotationTime = time;
            _source.Velocity = rawMotion.Velocity;
            _source.VelocityTime = time;
            _source.Acceleration = rawMotion.Acceleration;
            _source.AccelerationTime = time;
            _source.AngularVelocity = rawMotion.AngularVelocity;
            _source.AngularVelocityTime = time;
            for (int channel = 0; channel < _seen.Length; channel++)
            {
                _seen[channel] = time;
            }
        }

        private void CollectPendingObservations(MotionData rawMotion)
        {
            _pending.Clear();
            CollectPosition(_spatial.HasInputPosition, _spatial.PositionTime,
                _spatial.HasInputPosition ? _spatial.Position : default(Double3));
            CollectRotation(_spatial.HasInputRotation, _spatial.RotationTime,
                _spatial.HasInputRotation ? _spatial.Rotation : default(Quaternion));
            CollectVelocity(_spatial.HasInputVelocity, rawMotion?.VelocityTime,
                _spatial.HasInputVelocity ? rawMotion.Velocity : default(Double3));
            CollectAcceleration(_spatial.HasInputAcceleration, rawMotion?.AccelerationTime,
                _spatial.HasInputAcceleration ? rawMotion.Acceleration : default(Double3));
            CollectAngularVelocity(_spatial.HasInputAngularVelocity, rawMotion?.AngularVelocityTime,
                _spatial.HasInputAngularVelocity ? rawMotion.AngularVelocity : default(Double3));
        }

        private void ReplayPendingObservations(CoordinateSystem axes, double timestamp)
        {
            if (!PendingIsOrdered())
            {
                _pending.Sort(_compare);
            }
            int cursor = 0;
            Timestamp? newest = _pending.Count > 0 ? _pending[_pending.Count - 1].Time : (Timestamp?)null;
            while (cursor < _pending.Count)
            {
                Timestamp time = _pending[cursor].Time;
                do
                {
                    Observation sample = _pending[cursor++];
                    switch (sample.Channel)
                    {
                        case PositionChannel:
                            _source.Position = sample.Vector;
                            _source.PositionTime = time;
                            break;
                        case RotationChannel:
                            _source.Rotation = sample.Rotation;
                            _source.RotationTime = time;
                            break;
                        case VelocityChannel:
                            _source.Velocity = sample.Vector;
                            _source.VelocityTime = time;
                            break;
                        case AccelerationChannel:
                            _source.Acceleration = sample.Vector;
                            _source.AccelerationTime = time;
                            break;
                        case AngularVelocityChannel:
                            _source.AngularVelocity = sample.Vector;
                            _source.AngularVelocityTime = time;
                            break;
                    }

                    _seen[sample.Channel] = time;
                }
                while (cursor < _pending.Count && _pending[cursor].Time.Equals(time));

                Apply(_source, axes, timestamp + time.ElapsedSince(newest.Value));
            }

            if (!newest.HasValue)
            {
                // Held packets still allow correction error to decay, without adding model motion.
                Apply(_source, axes, timestamp);
            }
        }

        private void Apply(FilterState state, CoordinateSystem axes, double timestamp)
        {
            for (int index = 0; index < _filters.Count; index++)
            {
                Filter filter = _filters[index];
                if (Enabled(filter))
                {
                    try
                    {
                        state = filter.Apply(state, _spatial, axes, timestamp);
                    }
                    catch (ArgumentOutOfRangeException)
                    {
                        filter.ClearState();
                    }
                }
                else
                {
                    filter.Deactivate();
                }
            }

            bool positionChanged = _rawPositionVersion != _spatial.PositionVersion
                || (state.Position.HasValue && state.PositionTime.HasValue && !_history.NewestPositionTime.HasValue)
                || !EqualityComparer<Double3?>.Default.Equals(_state.Position, state.Position)
                || !EqualityComparer<Timestamp?>.Default.Equals(_state.PositionTime, state.PositionTime);
            bool rotationChanged = _rawRotationVersion != _spatial.RotationVersion
                || (state.Rotation.HasValue && state.RotationTime.HasValue && !_history.NewestRotationTime.HasValue)
                || !EqualityComparer<Quaternion?>.Default.Equals(_state.Rotation, state.Rotation)
                || !EqualityComparer<Timestamp?>.Default.Equals(_state.RotationTime, state.RotationTime);
            // Filter-only channels have no SDK receipt. Start their arrival age when an estimate
            // first appears or changes, and preserve that age while an equal estimate is held.
            if (!_spatial.HasInputPosition)
            {
                if (!state.Position.HasValue)
                {
                    _positionReceivedTime = null;
                }
                else if (positionChanged || !_positionReceivedTime.HasValue)
                {
                    _positionReceivedTime = timestamp;
                }
            }

            if (!_spatial.HasInputRotation)
            {
                if (!state.Rotation.HasValue)
                {
                    _rotationReceivedTime = null;
                }
                else if (rotationChanged || !_rotationReceivedTime.HasValue)
                {
                    _rotationReceivedTime = timestamp;
                }
            }

            if (positionChanged)
            {
                _positionVersion++;
                if (state.Position.HasValue && state.PositionTime.HasValue)
                {
                    if (_history.NewestPositionTime.HasValue
                        && state.PositionTime.Value.CompareTo(_history.NewestPositionTime.Value) < 0)
                    {
                        // A retimed estimate restarts its channel instead of mixing future history into it.
                        _history.ClearPosition();
                    }

                    _history.UpdatePosition(state.Position.Value, state.PositionTime.Value);
                }
                else
                {
                    _history.ClearPosition();
                }
            }

            if (rotationChanged)
            {
                _rotationVersion++;
                if (state.Rotation.HasValue && state.RotationTime.HasValue)
                {
                    if (_history.NewestRotationTime.HasValue
                        && state.RotationTime.Value.CompareTo(_history.NewestRotationTime.Value) < 0)
                    {
                        _history.ClearRotation();
                    }

                    _history.UpdateRotation(state.Rotation.Value, state.RotationTime.Value);
                }
                else
                {
                    _history.ClearRotation();
                }
            }

            _motion.ApplyFilter(state);
            _state = state;
            _rawPositionVersion = _spatial.PositionVersion;
            _rawRotationVersion = _spatial.RotationVersion;
        }

        private void CollectPosition(bool available, Timestamp? time, Double3 value)
        {
            if (!available || !time.HasValue)
            {
                _source.Position = available ? value : (Double3?)null;
                _source.PositionTime = null;
                _seen[PositionChannel] = null;
                return;
            }

            bool found = false;
            for (int lookback = 0;
                _spatial.History.ReadPosition(lookback, null, out Timestamp sampleTime, out Double3 sample);
                lookback++)
            {
                if (_seen[PositionChannel].HasValue && sampleTime.CompareTo(_seen[PositionChannel].Value) <= 0)
                {
                    break;
                }

                found = true;
                _pending.Add(new Observation(PositionChannel, sampleTime, sample, Quaternion.identity));
            }

            if (!found && (!_seen[PositionChannel].HasValue || time.Value.CompareTo(_seen[PositionChannel].Value) > 0))
            {
                _pending.Add(new Observation(PositionChannel, time.Value, value, Quaternion.identity));
            }
        }

        private void CollectRotation(bool available, Timestamp? time, Quaternion value)
        {
            if (!available || !time.HasValue)
            {
                _source.Rotation = available ? value : (Quaternion?)null;
                _source.RotationTime = null;
                _seen[RotationChannel] = null;
                return;
            }

            bool found = false;
            for (int lookback = 0;
                _spatial.History.ReadRotation(lookback, null, out Timestamp sampleTime, out Quaternion sample);
                lookback++)
            {
                if (_seen[RotationChannel].HasValue && sampleTime.CompareTo(_seen[RotationChannel].Value) <= 0)
                {
                    break;
                }

                found = true;
                _pending.Add(new Observation(RotationChannel, sampleTime, default(Double3), sample));
            }

            if (!found && (!_seen[RotationChannel].HasValue || time.Value.CompareTo(_seen[RotationChannel].Value) > 0))
            {
                _pending.Add(new Observation(RotationChannel, time.Value, default(Double3), value));
            }
        }

        private void CollectVelocity(bool available, Timestamp? time, Double3 value)
        {
            if (!available || !time.HasValue)
            {
                _source.Velocity = available ? value : (Double3?)null;
                _source.VelocityTime = null;
                _seen[VelocityChannel] = null;
                return;
            }

            bool found = false;
            for (int lookback = 0;
                _spatial.History.ReadVelocity(lookback, null, out Timestamp sampleTime, out Double3 sample);
                lookback++)
            {
                if (_seen[VelocityChannel].HasValue && sampleTime.CompareTo(_seen[VelocityChannel].Value) <= 0)
                {
                    break;
                }

                found = true;
                _pending.Add(new Observation(VelocityChannel, sampleTime, sample, Quaternion.identity));
            }

            if (!found && (!_seen[VelocityChannel].HasValue || time.Value.CompareTo(_seen[VelocityChannel].Value) > 0))
            {
                _pending.Add(new Observation(VelocityChannel, time.Value, value, Quaternion.identity));
            }
        }

        private void CollectAcceleration(bool available, Timestamp? time, Double3 value)
        {
            if (!available || !time.HasValue)
            {
                _source.Acceleration = available ? value : (Double3?)null;
                _source.AccelerationTime = null;
                _seen[AccelerationChannel] = null;
                return;
            }

            bool found = false;
            for (int lookback = 0;
                _spatial.History.ReadAcceleration(lookback, null, out Timestamp sampleTime, out Double3 sample);
                lookback++)
            {
                if (_seen[AccelerationChannel].HasValue && sampleTime.CompareTo(_seen[AccelerationChannel].Value) <= 0)
                {
                    break;
                }

                found = true;
                _pending.Add(new Observation(AccelerationChannel, sampleTime, sample, Quaternion.identity));
            }

            if (!found && (!_seen[AccelerationChannel].HasValue || time.Value.CompareTo(_seen[AccelerationChannel].Value) > 0))
            {
                _pending.Add(new Observation(AccelerationChannel, time.Value, value, Quaternion.identity));
            }
        }

        private void CollectAngularVelocity(bool available, Timestamp? time, Double3 value)
        {
            if (!available || !time.HasValue)
            {
                _source.AngularVelocity = available ? value : (Double3?)null;
                _source.AngularVelocityTime = null;
                _seen[AngularVelocityChannel] = null;
                return;
            }

            bool found = false;
            for (int lookback = 0;
                _spatial.History.ReadAngularVelocity(lookback, null, out Timestamp sampleTime, out Double3 sample);
                lookback++)
            {
                if (_seen[AngularVelocityChannel].HasValue && sampleTime.CompareTo(_seen[AngularVelocityChannel].Value) <= 0)
                {
                    break;
                }

                found = true;
                _pending.Add(new Observation(AngularVelocityChannel, sampleTime, sample, Quaternion.identity));
            }

            if (!found && (!_seen[AngularVelocityChannel].HasValue
                || time.Value.CompareTo(_seen[AngularVelocityChannel].Value) > 0))
            {
                _pending.Add(new Observation(AngularVelocityChannel, time.Value, value, Quaternion.identity));
            }
        }

        private static int Compare(Observation first, Observation second)
        {
            int time = first.Time.CompareTo(second.Time);
            return time != 0 ? time : first.Channel.CompareTo(second.Channel);
        }

        private bool PendingIsOrdered()
        {
            for (int index = 1; index < _pending.Count; index++)
            {
                if (Compare(_pending[index - 1], _pending[index]) > 0)
                {
                    return false;
                }
            }
            return true;
        }

        private static bool Enabled(Filter filter)
        {
            if (!filter.enabled)
            {
                return false;
            }

            Smoothing smoothing = filter as Smoothing;
            if (smoothing != null)
            {
                return smoothing.PositionHalfLife > 0 || smoothing.RotationHalfLife > 0;
            }

            PacketCorrection correction = filter as PacketCorrection;
            return correction == null || correction.Duration > 0;
        }
    }
}
