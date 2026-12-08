using UnityEngine;

namespace Emas
{
    // Stores raw channels independently of presentation; duplicate and older timed packets are idempotent.
    internal sealed class PoseData
    {
        internal Double3 Position
        {
            get; private set;
        }
        internal Quaternion Rotation { get; private set; } = Quaternion.identity;
        internal bool HasPosition
        {
            get; private set;
        }
        internal bool HasRotation
        {
            get; private set;
        }
        internal Timestamp? PositionTime
        {
            get; private set;
        }
        internal Timestamp? RotationTime
        {
            get; private set;
        }
        internal double PositionReceivedTime
        {
            get; private set;
        }
        internal double RotationReceivedTime
        {
            get; private set;
        }
        internal long PositionVersion
        {
            get; private set;
        }
        internal long RotationVersion
        {
            get; private set;
        }

        /// <summary>Accepts one source position while preserving independent SDK timestamp ordering.</summary>
        /// <param name="position">The finite source point.</param>
        /// <param name="sampleTime">The SDK timestamp, or null for untimed input.</param>
        /// <param name="receivedTime">Monotonic receipt seconds.</param>
        /// <param name="representationChanged">Whether equal untimed coordinates have a new source interpretation.</param>
        /// <returns>False for older or duplicate timed input.</returns>
        internal bool SetPosition(
            Double3 position, Timestamp? sampleTime, double receivedTime, bool representationChanged = false)
        {
            SpatialMath.ValidatePosition(position, nameof(position));
            if (!Accepts(PositionTime, sampleTime))
            {
                return false;
            }

            // Fresh stationary observations refresh extrapolation age. Re-reading an unchanged untimed cache does not.
            if (!HasPosition || Position != position || sampleTime.HasValue || PositionTime.HasValue || representationChanged)
            {
                PositionReceivedTime = receivedTime;
                PositionVersion++;
            }

            Position = position;
            PositionTime = sampleTime;
            HasPosition = true;
            return true;
        }

        internal bool SetRotation(Quaternion rotation, Timestamp? sampleTime, double receivedTime, bool representationChanged)
        {
            // Check rotation times separately from position. An old rotation must not reset correction or sample age.
            if (!Accepts(RotationTime, sampleTime))
            {
                return false;
            }

            // An unchanged untimed cache is not a new observation. Compare components exactly:
            // Unity's approximate quaternion equality can hide small, real attitude updates.
            if (!HasRotation
                || !Rotation.Equals(rotation) || representationChanged || sampleTime.HasValue || RotationTime.HasValue)
            {
                RotationReceivedTime = receivedTime;
                RotationVersion++;
            }

            Rotation = rotation;
            RotationTime = sampleTime;
            HasRotation = true;
            return true;
        }

        internal void ResetTime(double receivedTime)
        {
            PositionTime = null;
            RotationTime = null;
            PositionReceivedTime = receivedTime;
            RotationReceivedTime = receivedTime;
            PositionVersion++;
            RotationVersion++;
        }

        /// <summary>Rebases receipt seconds when a root adopts another monotonic provider.</summary>
        /// <param name="offset">The new clock's current time minus the previous clock's current time.</param>
        internal void RebaseTime(double offset)
        {
            PositionReceivedTime += offset;
            RotationReceivedTime += offset;
        }

        internal static bool Accepts(Timestamp? previous, Timestamp? incoming)
        {
            // Ordering applies only within a timed channel; callers may intentionally switch to or from untimed input.
            return !previous.HasValue || !incoming.HasValue || incoming.Value.CompareTo(previous.Value) > 0;
        }
    }
}
