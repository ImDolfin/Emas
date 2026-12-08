using System.Collections.Generic;

namespace Emas
{
    // Spatial owns accepted SDK motion and history even without a prediction component.
    internal sealed class MotionData
    {
        private Double3 _velocity;
        private Double3 _acceleration;
        private Double3 _angularVelocity;
        private bool _angularVelocityIsWorld;
        private bool _hasVelocity;
        private bool _hasAcceleration;
        private bool _hasAngularVelocity;
        private Timestamp? _velocityTime;
        private Timestamp? _accelerationTime;
        private Timestamp? _angularVelocityTime;
        private long _motionVersion;
        private readonly PoseHistory _history;

        internal Double3 Velocity => _velocity;

        internal Double3 Acceleration => _acceleration;

        internal Double3 AngularVelocity => _angularVelocity;

        internal bool AngularVelocityIsWorld => _angularVelocityIsWorld;

        internal bool HasVelocity => _hasVelocity;

        internal bool HasAcceleration => _hasAcceleration;

        internal bool HasAngularVelocity => _hasAngularVelocity;

        internal Timestamp? VelocityTime => _velocityTime;

        internal Timestamp? AccelerationTime => _accelerationTime;

        internal Timestamp? AngularVelocityTime => _angularVelocityTime;

        internal long Version => _motionVersion;

        internal MotionData(PoseHistory history)
        {
            _history = history;
        }

        internal void ApplyFilter(FilterState state)
        {
            bool velocityChanged = _hasVelocity != state.Velocity.HasValue || _velocity != state.Velocity.GetValueOrDefault()
                || !EqualityComparer<Timestamp?>.Default.Equals(_velocityTime, state.VelocityTime);
            if (velocityChanged)
            {
                _motionVersion++;
            }

            _hasVelocity = state.Velocity.HasValue;
            _velocity = state.Velocity.GetValueOrDefault();
            _velocityTime = state.VelocityTime;
            if (velocityChanged && _hasVelocity && state.VelocityTime.HasValue)
            {
                _history.UpdateVelocity(_velocity, state.VelocityTime.Value);
            }
            else if (velocityChanged)
            {
                _history.ClearVelocity();
            }

            bool accelerationChanged = _hasAcceleration != state.Acceleration.HasValue
                || _acceleration != state.Acceleration.GetValueOrDefault()
                || !EqualityComparer<Timestamp?>.Default.Equals(_accelerationTime, state.AccelerationTime);
            if (accelerationChanged)
            {
                _motionVersion++;
            }

            _hasAcceleration = state.Acceleration.HasValue;
            _acceleration = state.Acceleration.GetValueOrDefault();
            _accelerationTime = state.AccelerationTime;
            if (accelerationChanged && _hasAcceleration && state.AccelerationTime.HasValue)
            {
                _history.UpdateAcceleration(_acceleration, state.AccelerationTime.Value);
            }
            else if (accelerationChanged)
            {
                _history.ClearAcceleration();
            }

            bool angularVelocityChanged = _hasAngularVelocity != state.AngularVelocity.HasValue
                || _angularVelocity != state.AngularVelocity.GetValueOrDefault()
                || !EqualityComparer<Timestamp?>.Default.Equals(_angularVelocityTime, state.AngularVelocityTime)
                || _angularVelocityIsWorld != state.AngularVelocityIsWorld;
            if (angularVelocityChanged)
            {
                if (_angularVelocityIsWorld != state.AngularVelocityIsWorld)
                {
                    _history.ClearAngularVelocity();
                }

                _motionVersion++;
            }

            _hasAngularVelocity = state.AngularVelocity.HasValue;
            _angularVelocity = state.AngularVelocity.GetValueOrDefault();
            _angularVelocityTime = state.AngularVelocityTime;
            if (angularVelocityChanged && _hasAngularVelocity && state.AngularVelocityTime.HasValue)
            {
                _history.UpdateAngularVelocity(_angularVelocity, state.AngularVelocityTime.Value);
            }
            else if (angularVelocityChanged)
            {
                _history.ClearAngularVelocity();
            }

            _angularVelocityIsWorld = state.AngularVelocityIsWorld;
        }

        internal void ClearVelocity()
        {
            if (_hasVelocity)
            {
                _motionVersion++;
            }

            _hasVelocity = false;
            _velocity = default(Double3);
            _velocityTime = null;
            _history.ClearVelocity();
        }

        internal void ClearAcceleration()
        {
            if (_hasAcceleration)
            {
                _motionVersion++;
            }

            _hasAcceleration = false;
            _acceleration = default(Double3);
            _accelerationTime = null;
            _history.ClearAcceleration();
        }

        internal void ClearAngularVelocity()
        {
            if (_hasAngularVelocity)
            {
                _motionVersion++;
            }

            _hasAngularVelocity = false;
            _angularVelocity = default(Double3);
            _angularVelocityIsWorld = false;
            _angularVelocityTime = null;
            _history.ClearAngularVelocity();
        }

        /// <summary>Accepts one velocity observation and updates its source-basis history.</summary>
        /// <param name="velocity">The source-space velocity.</param>
        /// <param name="sampleTime">The SDK timestamp, or null for untimed input.</param>
        /// <param name="representationChanged">Whether equal untimed data starts a new source basis.</param>
        /// <returns>False for older or duplicate timed input.</returns>
        internal bool StoreVelocity(Double3 velocity, Timestamp? sampleTime, bool representationChanged = false)
        {
            // Store timestamped motion for playback. Clear that history when input has no timestamp.
            SpatialMath.ValidatePosition(velocity, nameof(velocity));
            if (_hasVelocity
                && !sampleTime.HasValue && !_velocityTime.HasValue && _velocity == velocity && !representationChanged)
            {
                return true;
            }

            if (PoseData.Accepts(_velocityTime, sampleTime))
            {
                if (!_hasVelocity
                    || _velocity != velocity || sampleTime.HasValue || _velocityTime.HasValue || representationChanged)
                {
                    _motionVersion++;
                }

                _velocity = velocity;
                _velocityTime = sampleTime;
                _hasVelocity = true;
                PoseHistory history = _history;
                if (representationChanged)
                {
                    history.ClearVelocity();
                }
                if (sampleTime.HasValue)
                {
                    history.AddVelocity(velocity, sampleTime.Value);
                }
                else
                {
                    history.ClearVelocity();
                }
                return true;
            }
            return false;
        }

        /// <summary>Accepts one acceleration observation without mixing different source bases.</summary>
        /// <param name="acceleration">The source-space acceleration.</param>
        /// <param name="sampleTime">The SDK timestamp, or null for untimed input.</param>
        /// <param name="representationChanged">Whether equal untimed data starts a new source basis.</param>
        /// <returns>False for older or duplicate timed input.</returns>
        internal bool StoreAcceleration(Double3 acceleration, Timestamp? sampleTime, bool representationChanged = false)
        {
            // Store acceleration separately so later acceleration cannot change predictions from older poses.
            SpatialMath.ValidatePosition(acceleration, nameof(acceleration));
            if (_hasAcceleration && !sampleTime.HasValue
                && !_accelerationTime.HasValue && _acceleration == acceleration && !representationChanged)
            {
                return true;
            }

            if (PoseData.Accepts(_accelerationTime, sampleTime))
            {
                if (!_hasAcceleration || _acceleration != acceleration
                    || sampleTime.HasValue || _accelerationTime.HasValue || representationChanged)
                {
                    _motionVersion++;
                }

                _acceleration = acceleration;
                _accelerationTime = sampleTime;
                _hasAcceleration = true;
                PoseHistory history = _history;
                if (representationChanged)
                {
                    history.ClearAcceleration();
                }
                if (sampleTime.HasValue)
                {
                    history.AddAcceleration(acceleration, sampleTime.Value);
                }
                else
                {
                    history.ClearAcceleration();
                }
                return true;
            }
            return false;
        }

        /// <summary>Accepts one angular observation in its declared body or ECEF basis.</summary>
        /// <param name="angularVelocity">The angular vector in radians per second.</param>
        /// <param name="world">Whether rates use ECEF world axes.</param>
        /// <param name="sampleTime">The SDK timestamp, or null for untimed input.</param>
        /// <param name="representationChanged">Whether equal untimed data starts a new source basis.</param>
        /// <returns>False for older or duplicate timed input.</returns>
        internal bool StoreAngularVelocity(
            Double3 angularVelocity, bool world, Timestamp? sampleTime, bool representationChanged = false)
        {
            // Check angular-rate times separately so an old rate cannot replace a newer one.
            if (!PoseData.Accepts(_angularVelocityTime, sampleTime))
            {
                return false;
            }

            if (_hasAngularVelocity && !sampleTime.HasValue && !_angularVelocityTime.HasValue
                && _angularVelocity == angularVelocity && _angularVelocityIsWorld == world && !representationChanged)
            {
                return true;
            }

            PoseHistory history = _history;
            if (!_hasAngularVelocity || _angularVelocity != angularVelocity || _angularVelocityIsWorld != world
                || sampleTime.HasValue || _angularVelocityTime.HasValue || representationChanged)
            {
                _motionVersion++;
            }

            // Clear stored samples when switching between body and world axes or when a timestamp is missing.
            if (_angularVelocityIsWorld != world || !sampleTime.HasValue || representationChanged)
            {
                history.ClearAngularVelocity();
            }

            _angularVelocity = angularVelocity;
            _angularVelocityIsWorld = world;
            _angularVelocityTime = sampleTime;
            _hasAngularVelocity = true;
            if (sampleTime.HasValue)
            {
                history.AddAngularVelocity(angularVelocity, sampleTime.Value);
            }
            return true;
        }

        internal void ResetTime()
        {
            // Keep supplied values across a clock restart, but accept fresh timestamps.
            _velocityTime = null;
            _accelerationTime = null;
            _angularVelocityTime = null;
            _motionVersion++;
        }
    }
}
