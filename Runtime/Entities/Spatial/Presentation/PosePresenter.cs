using System;
using UnityEngine;

namespace Emas
{
    // Builds the displayed source pose without feeding filtered values back into observations.
    internal sealed class PosePresenter
    {
        private readonly PresentationTuning _tuning = new PresentationTuning();
        private Double3 _position;
        private Double3 _observation;
        private Quaternion _rotation = Quaternion.identity;
        private bool _hasPose;
        private bool _hasPosition;
        private bool _hasRotation;
        private PresentationPose _filtered;
        private PresentationPose _target;
        private Double3 _velocity;
        private Double3 _angularVelocity;
        private double? _timestamp;
        private Timestamp? _positionTime;
        private Timestamp? _rotationTime;
        private double _positionReceivedTime;
        private double _rotationReceivedTime;
        private double _positionOffset;
        private double _rotationOffset;
        private double _positionMinimumOffset;
        private double _rotationMinimumOffset;

        internal Double3 Position => _position;
        internal Double3 Observation => _observation;
        internal Quaternion Rotation => _rotation;
        internal bool HasPose => _hasPose;
        internal bool HasPosition => _hasPosition;
        internal bool HasRotation => _hasRotation;

        internal void Prepare(
            Spatial spatial, in SpatialEvaluation clock, double timestamp, float interpolationDelay, CoordinateSystem sourceAxes)
        {
            Extrapolation extrapolation = spatial.Extrapolation;
            MotionProcessor processor = extrapolation != null || spatial.HasFilters ? spatial.Processor : null;
            if (processor != null)
            {
                // All observation filters finish before contexts or prediction history are read.
                processor.Prepare(spatial, timestamp, sourceAxes);
            }

            PresentationSettings settings = new PresentationSettings(extrapolation,
                processor != null ? processor.Input.Signature : 0, interpolationDelay);
            Prediction prediction;
            if (processor != null)
            {
                prediction = processor.Predict(clock, timestamp, sourceAxes, settings, out _observation);
            }
            else
            {
                Double3 position = spatial.Position;
                Quaternion rotation = spatial.Rotation;
                double target = clock.PredictionTimestamp(timestamp);
                if (spatial.PositionTime.HasValue && (interpolationDelay > 0 || clock.HasManualPrediction))
                {
                    spatial.History.SamplePosition(
                        clock.OffsetFrom(spatial.PositionTime.Value, target, interpolationDelay), out position);
                }

                if (spatial.RotationTime.HasValue)
                {
                    double offset = interpolationDelay > 0 || clock.HasManualPrediction
                        ? clock.OffsetFrom(spatial.RotationTime.Value, target, interpolationDelay)
                        : clock.Age(spatial.RotationTime, spatial.RotationReceivedTime, target);
                    spatial.History.SampleRotation(offset, out rotation);
                }

                _observation = position;
                prediction = new Prediction(position, rotation);
            }

            bool hasPosition = processor != null ? processor.Input.HasPosition : spatial.HasInputPosition;
            bool hasRotation = processor != null ? processor.Input.HasRotation : spatial.HasInputRotation;
            Timestamp? positionTime = !spatial.HasInputPosition && processor != null
                ? processor.Input.PositionTime
                : spatial.PositionTime;
            Timestamp? rotationTime = !spatial.HasInputRotation && processor != null
                ? processor.Input.RotationTime
                : spatial.RotationTime;
            double positionReceivedTime = processor != null
                ? processor.Input.PositionReceivedTime
                : spatial.PositionReceivedTime;
            double rotationReceivedTime = processor != null
                ? processor.Input.RotationReceivedTime
                : spatial.RotationReceivedTime;
            PresentationPose current = new PresentationPose(prediction.Position, prediction.Rotation);
            PresentationPose previous = _filtered;
            double elapsed = _timestamp.HasValue ? Math.Max(0d, timestamp - _timestamp.Value) : 0;
            if (_tuning.Changed(settings))
            {
                try
                {
                    double positionStep = TargetStep(positionTime,
                        _positionTime, positionReceivedTime, _positionReceivedTime,
                        _positionOffset, elapsed, _positionMinimumOffset, _tuning.Settings.MaximumExtrapolation);
                    double rotationStep = TargetStep(rotationTime,
                        _rotationTime, rotationReceivedTime, _rotationReceivedTime,
                        _rotationOffset, elapsed, _rotationMinimumOffset, _tuning.Settings.MaximumExtrapolation);
                    // Live configuration edits blend from a cached trajectory. They never run
                    // filters or either strategy again and never feed this offset into observations.
                    previous = new PresentationPose(_target.Position + _velocity * positionStep,
                        SpatialMath.AngularDisplacement(_angularVelocity, rotationStep) * _target.Rotation);
                }
                catch (ArgumentOutOfRangeException)
                {
                    previous = _filtered;
                }
            }

            _target = current;
            _filtered = current;
            _velocity = processor != null ? processor.Trajectory.Velocity : prediction.Velocity;
            _angularVelocity = processor != null ? processor.Trajectory.AngularVelocity : prediction.AngularVelocity;
            _positionOffset = processor != null ? processor.PositionOffset : 0;
            _rotationOffset = processor != null ? processor.RotationOffset : 0;
            PoseHistory history = processor != null ? processor.Input.History : spatial.History;
            _positionMinimumOffset = MinimumOffset(positionTime, history.OldestPositionTime);
            _rotationMinimumOffset = MinimumOffset(rotationTime, history.OldestRotationTime);
            _positionTime = positionTime;
            _rotationTime = rotationTime;
            _positionReceivedTime = positionReceivedTime;
            _rotationReceivedTime = rotationReceivedTime;
            _timestamp = timestamp;
            // A newly available channel must not blend from an unavailable default pose.
            current = _tuning.Apply(previous, current, settings, timestamp,
                _hasPosition != hasPosition, _hasRotation != hasRotation);
            _position = current.Position;
            _rotation = current.Rotation;
            _hasPosition = hasPosition;
            _hasRotation = hasRotation;
            _hasPose = true;
        }

        internal void Observe(Spatial spatial)
        {
            _position = spatial.Position;
            _observation = spatial.Position;
            _rotation = spatial.Rotation;
            _hasPosition = spatial.HasInputPosition;
            _hasRotation = spatial.HasInputRotation;
            _hasPose = true;
        }

        internal void Reset()
        {
            _hasPose = false;
            _hasPosition = false;
            _hasRotation = false;
            ResetTuning();
        }

        internal void ResetTuning()
        {
            _tuning.Reset();
            _timestamp = null;
            _velocity = default(Double3);
            _angularVelocity = default(Double3);
        }

        internal void ResetRotation()
        {
            _tuning.ResetRotation();
            _angularVelocity = default(Double3);
        }

        private static double TargetStep(Timestamp? sampleTime, Timestamp? previousSampleTime,
            double receivedTime, double previousReceivedTime, double offset, double elapsed, double minimum, double limit)
        {
            double sourceAdvance = sampleTime.HasValue && previousSampleTime.HasValue
                ? sampleTime.Value.ElapsedSince(previousSampleTime.Value) : receivedTime - previousReceivedTime;
            // Buffered targets before the oldest observation remain held, just like targets beyond the prediction cap.
            return sourceAdvance + Math.Min(Math.Max(offset + elapsed - sourceAdvance, minimum - sourceAdvance), limit)
                - Math.Min(Math.Max(offset, minimum), limit);
        }

        private static double MinimumOffset(Timestamp? sampleTime, Timestamp? oldestTime)
        {
            return sampleTime.HasValue && oldestTime.HasValue ? oldestTime.Value.ElapsedSince(sampleTime.Value) : 0;
        }
    }
}
