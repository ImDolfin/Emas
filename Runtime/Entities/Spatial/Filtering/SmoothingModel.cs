using System;
using System.Collections.Generic;
using UnityEngine;

namespace Emas
{
    /// <summary>Owns the independent position and rotation smoothing histories.</summary>
    internal sealed class SmoothingModel
    {
        private PoseSmoother _smoother;
        private FilterState _previous;
        private FilterState _input;
        private double _positionChangedAt;
        private double _rotationChangedAt;
        private Double3 _estimatedWorldRate;
        private bool _hasEstimatedWorldRate;

        /// <summary>Filters observation error before prediction, preserving each estimate's effective SDK time.</summary>
        /// <param name="input">Accepted source data or the preceding filter's estimate.</param>
        /// <param name="context">Processing time and source conventions.</param>
        /// <param name="positionHalfLife">Position half-life in seconds.</param>
        /// <param name="rotationHalfLife">Rotation half-life in seconds.</param>
        /// <returns>Smoothed pose observations with original motion inputs and coherent sample times.</returns>
        internal FilterState Process(FilterState input, FilterContext context, float positionHalfLife, float rotationHalfLife)
        {
            _smoother.Prepare(context.Time);
            FilterState output = input;
            if (input.Position.HasValue)
            {
                bool changed = !EqualityComparer<Double3?>.Default.Equals(input.Position, _input.Position)
                    || !EqualityComparer<Timestamp?>.Default.Equals(input.PositionTime, _input.PositionTime);
                bool motionAvailable = Eligible(input.Velocity, input.VelocityTime, input.PositionTime);
                double step = Interval(input.PositionTime, _previous.PositionTime, changed, context.Time - _positionChangedAt);
                Double3 velocity = input.Velocity.GetValueOrDefault();
                if (motionAvailable && Eligible(_input.Velocity, _input.VelocityTime, _input.PositionTime))
                {
                    // A supplied change of velocity describes a maneuver, not measurement error.
                    // Trapezoidal integration is exact for constant inertial acceleration.
                    velocity = (velocity + _input.Velocity.Value) * 0.5d;
                }
                else if (motionAvailable && Eligible(input.Acceleration, input.AccelerationTime, input.PositionTime))
                {
                    velocity -= input.Acceleration.Value * (0.5d * step);
                }

                Double3 motion = motionAvailable && _previous.Position.HasValue ? velocity * step : default(Double3);
                output.Position = _smoother.Position(input.Position.Value, positionHalfLife, motion);
                output.PositionTime = motionAvailable ? input.PositionTime : EstimateTime(_previous.PositionTime,
                    input.PositionTime, Weight(context.DeltaTime, positionHalfLife), _previous.Position.HasValue);
                if (changed)
                {
                    _positionChangedAt = context.Time;
                }
            }

            if (input.Rotation.HasValue)
            {
                bool changed = !EqualityComparer<Quaternion?>.Default.Equals(input.Rotation, _input.Rotation)
                    || !EqualityComparer<Timestamp?>.Default.Equals(input.RotationTime, _input.RotationTime);
                bool motionAvailable = Eligible(input.AngularVelocity, input.AngularVelocityTime, input.RotationTime);
                if (motionAvailable || rotationHalfLife <= 0)
                {
                    _hasEstimatedWorldRate = false;
                }

                bool estimatedMotion = rotationHalfLife > 0
                    && !motionAvailable && input.RotationTime.HasValue && _input.RotationTime.HasValue
                    && _input.Rotation.HasValue && input.RotationTime.Value.CompareTo(_input.RotationTime.Value) > 0;
                if (estimatedMotion)
                {
                    double sampleStep = input.RotationTime.Value.ElapsedSince(_input.RotationTime.Value);
                    Double3 rate = SpatialMath.RotationRate(_input.Rotation.Value, input.Rotation.Value, sampleStep);
                    double weight = Weight(sampleStep, rotationHalfLife);
                    // Estimate and filter angular motion together with attitude. Backdating a
                    // low-pass attitude alone would amplify a measurement step into turn acceleration.
                    _estimatedWorldRate = _hasEstimatedWorldRate
                        ? _estimatedWorldRate * (1d - weight) + rate * weight : rate;
                    _hasEstimatedWorldRate = true;
                }

                bool useEstimate = rotationHalfLife > 0 && !motionAvailable && _hasEstimatedWorldRate;
                double step = Interval(input.RotationTime, _previous.RotationTime, changed, context.Time - _rotationChangedAt);
                FilterState angular = input;
                angular.Rotation = _previous.Rotation ?? input.Rotation;
                Quaternion motion = (motionAvailable || useEstimate) && _previous.Rotation.HasValue
                    ? SpatialMath.AngularDisplacement(
                        useEstimate ? _estimatedWorldRate : context.WorldAngularVelocity(angular),
                        step)
                    : Quaternion.identity;
                output.Rotation = _smoother.Rotation(input.Rotation.Value, rotationHalfLife, motion);
                output.RotationTime = motionAvailable || useEstimate ? input.RotationTime : EstimateTime(_previous.RotationTime,
                    input.RotationTime, Weight(context.DeltaTime, rotationHalfLife), _previous.Rotation.HasValue);
                if (useEstimate)
                {
                    output.AngularVelocity = context.BodyAngularVelocity(output.Rotation.Value, _estimatedWorldRate);
                    output.AngularVelocityIsWorld = false;
                    output.AngularVelocityTime = output.RotationTime;
                }

                if (changed)
                {
                    _rotationChangedAt = context.Time;
                }
            }

            // A low-pass pose without measured motion represents an older point on the path.
            // Keep that effective time so prediction includes the filter's age automatically.
            _input = input;
            _previous = output;
            return output;
        }

        /// <summary>Clears both pose estimates and their timestamp histories.</summary>
        internal void Reset()
        {
            _smoother.Reset();
            _previous = default(FilterState);
            _input = default(FilterState);
            _positionChangedAt = 0;
            _rotationChangedAt = 0;
            _hasEstimatedWorldRate = false;
            _estimatedWorldRate = default(Double3);
        }

        private static bool Eligible(Double3? motion, Timestamp? motionTime, Timestamp? poseTime)
        {
            return motion.HasValue
                && (!motionTime.HasValue || !poseTime.HasValue || motionTime.Value.CompareTo(poseTime.Value) <= 0);
        }

        private static double Interval(Timestamp? current, Timestamp? previous, bool changed, double elapsed)
        {
            return current.HasValue && previous.HasValue ? Math.Max(0d, current.Value.ElapsedSince(previous.Value))
                : changed ? Math.Max(0d, elapsed) : 0;
        }

        private static double Weight(double elapsed, double halfLife)
        {
            return halfLife > 0 ? 1d - Math.Exp(-PoseSmoother.LogTwo * elapsed / halfLife) : 1d;
        }

        private static Timestamp? EstimateTime(Timestamp? previous, Timestamp? current, double weight, bool initialized)
        {
            return initialized && previous.HasValue && current.HasValue
                ? previous.Value.OffsetBy(current.Value.ElapsedSince(previous.Value) * weight) : current;
        }
    }
}
