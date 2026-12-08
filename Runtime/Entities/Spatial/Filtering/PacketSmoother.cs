using System.Collections.Generic;
using System;
using UnityEngine;

namespace Emas
{
    // Keep packet corrections separate from the prediction strategy and raw SDK samples.
    // Use a Hermite curve for position error and a spherical Bezier curve for rotation error.
    internal struct PacketSmoother
    {
        private struct MotionEstimate
        {
            private const int MedianSampleCount = 3;

            private Double3 _first;
            private Double3 _second;
            private Double3 _third;
            private int _count;
            private int _next;

            internal Double3 Value
            {
                get; private set;
            }

            internal void Observe(Double3 rate)
            {
                if (_next == 0)
                {
                    _first = rate;
                }
                else if (_next == 1)
                {
                    _second = rate;
                }
                else
                {
                    _third = rate;
                }
                _next = (_next + 1) % MedianSampleCount;
                _count = Math.Min(MedianSampleCount, _count + 1);

                // One packet may correct the pose without changing its motion. Reject that single rate spike.
                Value = _count < MedianSampleCount ? _first : new Double3(
                    Median(_first.X, _second.X, _third.X),
                    Median(_first.Y, _second.Y, _third.Y),
                    Median(_first.Z, _second.Z, _third.Z));
            }

            private static double Median(double first, double second, double third)
            {
                return Math.Max(Math.Min(first, second), Math.Min(Math.Max(first, second), third));
            }
        }

        private const double RotationTangentProgressOffset = 0.001d;

        private Double3 _targetPosition;
        private Double3 _targetVelocity;
        private Quaternion _targetRotation;
        private Double3 _targetAngularVelocity;
        private Double3 _positionOffset;
        private Double3 _positionTangent;
        private Quaternion _rotationOffset;
        private Quaternion _rotationControl;
        private Double3 _rotationTangent;
        private double _positionStarted;
        private double _rotationStarted;
        private long _positionVersion;
        private long _rotationVersion;
        private bool _hasPosition;
        private bool _hasRotation;
        private FilterState _input;
        private double _positionChangedAt;
        private double _rotationChangedAt;
        private MotionEstimate _positionMotion;
        private MotionEstimate _rotationMotion;

        internal FilterState Apply(FilterState input, FilterContext context, float duration)
        {
            if (duration <= 0)
            {
                this = default(PacketSmoother);
                return input;
            }

            FilterState output = input;
            try
            {
                bool positionChanged = !EqualityComparer<Double3?>.Default.Equals(input.Position, _input.Position)
                    || !EqualityComparer<Timestamp?>.Default.Equals(input.PositionTime, _input.PositionTime);
                bool rotationChanged = !EqualityComparer<Quaternion?>.Default.Equals(input.Rotation, _input.Rotation)
                    || !EqualityComparer<Timestamp?>.Default.Equals(input.RotationTime, _input.RotationTime);
                if (input.Position.HasValue)
                {
                    double step = input.PositionTime.HasValue && _input.PositionTime.HasValue
                        ? input.PositionTime.Value.ElapsedSince(_input.PositionTime.Value)
                        : positionChanged ? context.Time - _positionChangedAt : 0;
                    Double3 velocity = PositionMotion(input, positionChanged, step);
                    output.Position = Position(input.Position.Value, velocity, _positionVersion + (positionChanged ? 1 : 0),
                        Math.Max(0d, step), context.Time, duration);
                }
                else
                {
                    _hasPosition = false;
                    _positionMotion = default(MotionEstimate);
                }

                if (input.Rotation.HasValue)
                {
                    double step = input.RotationTime.HasValue && _input.RotationTime.HasValue
                        ? input.RotationTime.Value.ElapsedSince(_input.RotationTime.Value)
                        : rotationChanged ? context.Time - _rotationChangedAt : 0;
                    Double3 rate = RotationMotion(input, context, rotationChanged, step);
                    output.Rotation = Rotation(input.Rotation.Value, rate, _rotationVersion + (rotationChanged ? 1 : 0),
                        Math.Max(0d, step), context.Time, duration);
                }
                else
                {
                    _hasRotation = false;
                    _rotationMotion = default(MotionEstimate);
                }

                // Advance by observation time only on a new sample. Render-time motion is
                // added later by prediction, so holding a packet cannot count it twice.
                if (positionChanged)
                {
                    _positionVersion++;
                    _positionChangedAt = context.Time;
                }

                if (rotationChanged)
                {
                    _rotationVersion++;
                    _rotationChangedAt = context.Time;
                }

                _input = input;
                return output;
            }
            catch (ArgumentOutOfRangeException)
            {
                this = default(PacketSmoother);
                return input;
            }
        }

        private static bool Eligible(Timestamp? motionTime, Timestamp? poseTime)
        {
            return !motionTime.HasValue || !poseTime.HasValue || motionTime.Value.CompareTo(poseTime.Value) <= 0;
        }

        private Double3 PositionMotion(FilterState input, bool changed, double elapsed)
        {
            if (changed && elapsed < 0)
            {
                // A retimed estimate starts a new trajectory instead of using motion from its future.
                _hasPosition = false;
                _positionMotion = default(MotionEstimate);
            }

            // Supplied zero is an explicit stop. Skip pose fitting whenever SDK motion is usable.
            if (input.Velocity.HasValue && Eligible(input.VelocityTime, input.PositionTime))
            {
                _positionMotion = default(MotionEstimate);
                return input.Velocity.Value;
            }

            if (changed && elapsed > 0 && _input.Position.HasValue)
            {
                // Estimate from the incoming observations, before correction can introduce apparent lag.
                _positionMotion.Observe((input.Position.Value - _input.Position.Value) * (1d / elapsed));
            }

            return _positionMotion.Value;
        }

        private Double3 RotationMotion(FilterState input, FilterContext context, bool changed, double elapsed)
        {
            if (changed && elapsed < 0)
            {
                _hasRotation = false;
                _rotationMotion = default(MotionEstimate);
            }

            if (input.AngularVelocity.HasValue && Eligible(input.AngularVelocityTime, input.RotationTime))
            {
                _rotationMotion = default(MotionEstimate);
                return context.WorldAngularVelocity(input);
            }

            if (changed && elapsed > 0 && _input.Rotation.HasValue)
            {
                // Quaternion differences already use the world axes required by the correction curve.
                _rotationMotion.Observe(SpatialMath.RotationRate(_input.Rotation.Value, input.Rotation.Value, elapsed));
            }

            return _rotationMotion.Value;
        }

        private Double3 Position(Double3 target, Double3 velocity, long version,
            double elapsed, double timestamp, double duration)
        {
            if (!_hasPosition)
            {
                _targetPosition = target;
                _targetVelocity = velocity;
                _positionOffset = default(Double3);
                _positionTangent = default(Double3);
                _positionStarted = timestamp;
                _hasPosition = true;
                return target;
            }

            Double3 offset = PositionCorrection(timestamp, duration, out Double3 tangent);
            if (version != _positionVersion)
            {
                // Update the old correction curve to the current time before starting the new correction.
                // Otherwise, frequent packets could keep restarting the curve and preserve movement that should have stopped.
                _positionOffset = _targetPosition + _targetVelocity * elapsed + offset - target;
                _positionTangent = _targetVelocity + tangent - velocity;
                _positionStarted = timestamp;
                offset = _positionOffset;
            }

            _targetPosition = target;
            _targetVelocity = velocity;
            return target + offset;
        }

        private Double3 PositionCorrection(double timestamp, double duration, out Double3 tangent)
        {
            // The Hermite curve ends with zero position correction and zero correction velocity.
            double u = Math.Min(1d, Math.Max(0d, (timestamp - _positionStarted) / duration));
            double squared = u * u;
            double h00 = 2d * squared * u - 3d * squared + 1d;
            double h10 = squared * u - 2d * squared + u;
            tangent = _positionOffset * ((6d * squared - 6d * u) / duration)
                + _positionTangent * (3d * squared - 4d * u + 1d);
            return _positionOffset * h00 + _positionTangent * (duration * h10);
        }

        private Quaternion Rotation(Quaternion target, Double3 angularVelocity, long version,
            double elapsed, double timestamp, double duration)
        {
            if (!_hasRotation)
            {
                _targetRotation = target;
                _targetAngularVelocity = angularVelocity;
                _rotationOffset = Quaternion.identity;
                _rotationControl = Quaternion.identity;
                _rotationTangent = default(Double3);
                _rotationStarted = timestamp;
                _hasRotation = true;
                return target;
            }

            double u = Math.Min(1d, Math.Max(0d, (timestamp - _rotationStarted) / duration));
            Quaternion correction = Curve(u);
            if (version != _rotationVersion)
            {
                Quaternion continuedTarget = SpatialMath.AngularDisplacement(_targetAngularVelocity, elapsed) * _targetRotation;
                Quaternion continued = correction * continuedTarget;
                Double3 continuedRate = RotationCorrectionRate(u, duration)
                    + SpatialMath.Rotate(correction, _targetAngularVelocity);
                _rotationOffset = SpatialMath.NormalizeRotation(continued * Quaternion.Inverse(target), nameof(target));
                // For Q = E*T, world angular velocity is omega_E + E*omega_T. Evaluate the old
                // correction's current rotation rate so frequent packets still let its error fade away.
                _rotationTangent = continuedRate - SpatialMath.Rotate(_rotationOffset, angularVelocity);
                _rotationControl = SpatialMath.AngularDisplacement(_rotationTangent, duration / 3d) * _rotationOffset;
                _rotationStarted = timestamp;
                correction = _rotationOffset;
            }

            _targetRotation = target;
            _targetAngularVelocity = angularVelocity;
            return SpatialMath.NormalizeRotation(correction * target, nameof(target));
        }

        private Double3 RotationCorrectionRate(double u, double duration)
        {
            // Use the exact rotation rate at each end. Estimate the rate only inside the curve.
            if (u <= 0)
            {
                return _rotationTangent;
            }
            else if (u < 1)
            {
                double before = Math.Max(0d, u - RotationTangentProgressOffset);
                double after = Math.Min(1d, u + RotationTangentProgressOffset);
                return SpatialMath.RotationRate(Curve(before), Curve(after), (after - before) * duration);
            }

            return default(Double3);
        }

        private Quaternion Curve(double u)
        {
            // Spherical de Casteljau blends rotations on the sphere and handles q and -q as the same rotation.
            // The last two control rotations are identity, so rotation error and its rate end at zero.
            float amount = (float)u;
            Quaternion first = Quaternion.Slerp(_rotationOffset, _rotationControl, amount);
            Quaternion second = Quaternion.Slerp(_rotationControl, Quaternion.identity, amount);
            Quaternion left = Quaternion.Slerp(first, second, amount);
            Quaternion right = Quaternion.Slerp(second, Quaternion.identity, amount);
            return Quaternion.Slerp(left, right, amount);
        }
    }
}
