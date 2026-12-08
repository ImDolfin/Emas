using System;
using UnityEngine;

namespace Emas
{
    /// <summary>Copies a source pose, coordinate basis and observation timing without host references.</summary>
    public readonly struct SpatialSource
    {
        /// <summary>Gets the input or ownership revision.</summary>
        /// <value>A revision used to reject stale output and invalidate sampled poses.</value>
        public long Version
        {
            get;
        }

        /// <summary>Gets whether this source is currently usable.</summary>
        /// <value>False for missing, removed or failed source data.</value>
        public bool IsAvailable
        {
            get;
        }

        /// <summary>Gets whether a position channel exists.</summary>
        /// <value>True when Position represents supplied or estimated data.</value>
        public bool HasPosition
        {
            get;
        }

        /// <summary>Gets whether an orientation channel exists.</summary>
        /// <value>True when Rotation represents supplied or estimated data.</value>
        public bool HasRotation
        {
            get;
        }

        /// <summary>Gets the source position.</summary>
        /// <value>Double-precision coordinates in Context, valid when HasPosition is true.</value>
        public Double3 Position
        {
            get;
        }

        /// <summary>Gets the source orientation.</summary>
        /// <value>A normalized quaternion in RotationSpace, valid when HasRotation is true.</value>
        public Quaternion Rotation
        {
            get;
        }

        /// <summary>Gets the input coordinate context.</summary>
        /// <value>Source space, axis mapping and an optional local-frame identity.</value>
        public SpatialInputContext Context
        {
            get;
        }

        /// <summary>Gets the orientation representation.</summary>
        /// <value>Source axes, local geographic axes or body-to-ECEF.</value>
        public RotationSpace RotationSpace
        {
            get;
        }

        /// <summary>Gets the body-axis mapping for ECEF attitudes.</summary>
        /// <value>The right-handed body mapping, or null for other orientation representations.</value>
        public CoordinateSystem? EarthCenteredBodyAxes
        {
            get;
        }

        /// <summary>Gets the time represented by Position.</summary>
        /// <value>The SDK timestamp, or null for untimed input.</value>
        public Timestamp? PositionTime
        {
            get;
        }

        /// <summary>Gets the time represented by Rotation.</summary>
        /// <value>The independently sampled SDK timestamp, or null for untimed input.</value>
        public Timestamp? RotationTime
        {
            get;
        }

        /// <summary>Gets the position receipt time.</summary>
        /// <value>Monotonic seconds from the source's time provider.</value>
        public double PositionReceivedTime
        {
            get;
        }

        /// <summary>Gets the orientation receipt time.</summary>
        /// <value>Monotonic seconds from the source's time provider.</value>
        public double RotationReceivedTime
        {
            get;
        }

        /// <summary>Gets the position used for observation-based visibility.</summary>
        /// <value>The raw or playback-sampled observation, or Position when no separate value was supplied.</value>
        public Double3 ObservationPosition
        {
            get;
        }

        /// <summary>Creates a source-space snapshot.</summary>
        /// <param name="position">The position, or null when unavailable.</param>
        /// <param name="rotation">The orientation, or null when unavailable.</param>
        /// <param name="context">The coordinate basis.</param>
        /// <param name="positionTime">The position's SDK timestamp.</param>
        /// <param name="rotationTime">The orientation's SDK timestamp.</param>
        /// <param name="positionReceivedTime">Monotonic position receipt seconds.</param>
        /// <param name="rotationReceivedTime">Monotonic orientation receipt seconds.</param>
        /// <param name="version">The input and ownership revision.</param>
        /// <param name="rotationSpace">The quaternion representation.</param>
        /// <param name="earthCenteredBodyAxes">Body axes for ECEF quaternions.</param>
        /// <param name="isAvailable">Whether this source can currently be used.</param>
        /// <param name="observationPosition">The separate visibility observation, when available.</param>
        /// <exception cref="ArgumentOutOfRangeException">A supplied pose or receipt time is not finite.</exception>
        public SpatialSource(Double3? position, Quaternion? rotation, SpatialInputContext context,
            Timestamp? positionTime = null, Timestamp? rotationTime = null,
            double positionReceivedTime = 0, double rotationReceivedTime = 0, long version = 0,
            RotationSpace rotationSpace = RotationSpace.Source, CoordinateSystem? earthCenteredBodyAxes = null,
            bool isAvailable = true, Double3? observationPosition = null)
        {
            if ((position.HasValue && !SpatialMath.IsFinite(position.Value))
                || !SpatialMath.IsFinite(positionReceivedTime) || !SpatialMath.IsFinite(rotationReceivedTime))
            {
                throw new ArgumentOutOfRangeException(nameof(position), "Source poses and receipt times must be finite.");
            }
            Version = version;
            IsAvailable = isAvailable;
            HasPosition = position.HasValue;
            HasRotation = rotation.HasValue;
            Position = position.GetValueOrDefault();
            Rotation = rotation.HasValue ? SpatialMath.NormalizeRotation(rotation.Value, nameof(rotation)) : Quaternion.identity;
            Context = context;
            PositionTime = positionTime;
            RotationTime = rotationTime;
            PositionReceivedTime = positionReceivedTime;
            RotationReceivedTime = rotationReceivedTime;
            RotationSpace = rotationSpace;
            EarthCenteredBodyAxes = earthCenteredBodyAxes;
            ObservationPosition = observationPosition ?? Position;
        }

        /// <summary>Copies the snapshot with a different availability flag.</summary>
        /// <param name="available">Whether the same retained values can currently be used.</param>
        /// <returns>The copied values and revision with the requested validity.</returns>
        public SpatialSource WithAvailability(bool available)
        {
            if (IsAvailable == available)
            {
                return this;
            }
            return new SpatialSource(HasPosition ? Position : (Double3?)null,
                HasRotation ? Rotation : (Quaternion?)null, Context, PositionTime, RotationTime,
                PositionReceivedTime, RotationReceivedTime, Version, RotationSpace, EarthCenteredBodyAxes,
                available, ObservationPosition);
        }
    }
}
