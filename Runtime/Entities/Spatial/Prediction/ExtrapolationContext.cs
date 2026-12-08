using System;
using UnityEngine;

namespace Emas
{
    /// <summary>Provides pose, motion, timing and coordinate information for one channel's extrapolation.</summary>
    /// <remarks>Created by Emas on the main thread. Motion is sampled at ObservationTime independently
    /// for position and rotation extrapolation; future-only motion is unavailable. Pose properties retain
    /// the latest filtered observations and their own timestamps, which may differ from ObservationTime.
    /// Null motion means unavailable; a supplied zero remains available and overrides estimation.
    /// History readers expose the current estimation window: filtered observations when filters are active,
    /// raw observations otherwise. They are valid during the strategy call. Presentation/estimator
    /// resets restart that window while older SDK motion may remain available for playback and interpolation.</remarks>
    public readonly struct ExtrapolationContext
    {
        private readonly PoseHistory _history;
        private readonly PredictionCache _predictions;
        private readonly long _predictionContext;
        private readonly GeographicPoint _geography;
        private readonly GeographicInput _geographicInput;

        /// <summary>Gets the latest accepted source position.</summary>
        /// <value>Cartesian source distance units or ECEF metres; null before position input.</value>
        public Double3? Position
        {
            get;
        }

        /// <summary>Gets the latest accepted orientation.</summary>
        /// <value>A normalized quaternion represented by RotationSpace; null before orientation input.</value>
        public Quaternion? Rotation
        {
            get;
        }

        /// <summary>Gets the SDK-clock time represented by Position.</summary>
        /// <value>Shared SDK time, or null for an untimed or unavailable position.</value>
        public Timestamp? PositionTime
        {
            get;
        }

        /// <summary>Gets the SDK-clock time represented by Rotation.</summary>
        /// <value>Shared SDK time, or null for an untimed or unavailable orientation.</value>
        public Timestamp? RotationTime
        {
            get;
        }

        /// <summary>Gets the timestamp from which this channel is being extrapolated.</summary>
        /// <value>
        /// PositionTime for linear extrapolation, RotationTime for angular extrapolation, or null for untimed input.
        /// </value>
        public Timestamp? ObservationTime
        {
            get;
        }

        /// <summary>Gets position sampled at ObservationTime for body-frame and geographic calculations.</summary>
        /// <value>
        /// A buffered position, the newest position when no later observation exists, or null when only future positions are
        /// available.
        /// </value>
        public Double3? ObservationPosition
        {
            get;
        }

        /// <summary>Gets orientation sampled at ObservationTime for coupled body-frame models.</summary>
        /// <value>
        /// An interpolated or held orientation in RotationSpace, or null when only future orientations are available.
        /// </value>
        /// <remarks>
        /// Unlike Rotation, this property excludes future-only timed attitude. Untimed attitude is treated as current.
        /// </remarks>
        public Quaternion? ObservationRotation
        {
            get;
        }

        /// <summary>Gets velocity sampled at ObservationTime, or the available position-derived estimate.</summary>
        /// <value>Source distance units per second, or ECEF metres per second; null when unavailable.</value>
        public Double3? Velocity
        {
            get;
        }

        /// <summary>Gets SDK or filter-provided acceleration sampled at ObservationTime.</summary>
        /// <value>
        /// Source distance units per second squared, or ECEF metres per second squared; null when no eligible input or filter
        /// estimate exists.
        /// </value>
        /// <remarks>
        /// Strategies can estimate missing acceleration using the filtered history readers without changing this value.
        /// </remarks>
        public Double3? Acceleration
        {
            get;
        }

        /// <summary>Gets angular velocity sampled at ObservationTime, or an observed rotation-arc estimate.</summary>
        /// <value>Radians per second with Quaternion.AngleAxis signs; null when unavailable.</value>
        /// <remarks>Body rates use model right/up/forward axes. World rates use ECEF axes for EarthCentered
        /// rotation, otherwise local east/up/north axes. Emas converts the returned offset into RotationSpace.</remarks>
        public Double3? AngularVelocity
        {
            get;
        }

        /// <summary>
        /// Gets whether Velocity was estimated from timed positions rather than supplied by the SDK or a filter.
        /// </summary>
        /// <value>True only when a position-derived velocity is available.</value>
        public bool VelocityIsEstimated
        {
            get;
        }

        /// <summary>
        /// Gets whether AngularVelocity was estimated from timed rotations rather than supplied by the SDK or a filter.
        /// </summary>
        /// <value>True only when an observed-arc rate is available.</value>
        public bool AngularVelocityIsEstimated
        {
            get;
        }

        /// <summary>Gets whether angular velocity is expressed in world axes.</summary>
        /// <value>True for world rates composed before attitude; false for body rates composed after attitude.</value>
        public bool AngularVelocityIsWorld
        {
            get;
        }

        /// <summary>Gets the newest filtered velocity timestamp, independently of the sampling time.</summary>
        /// <value>The supplied channel's latest timestamp; null when no timed SDK velocity is retained.
        /// May be later than ObservationTime; Velocity still excludes future-only observations.</value>
        public Timestamp? LatestVelocityTime
        {
            get;
        }

        /// <summary>Gets the newest filtered acceleration timestamp, independently of the sampling time.</summary>
        /// <value>The supplied channel's latest timestamp, or null for untimed or cleared acceleration.</value>
        public Timestamp? LatestAccelerationTime
        {
            get;
        }

        /// <summary>Gets the newest filtered angular-velocity timestamp, independently of the sampling time.</summary>
        /// <value>The supplied channel's latest timestamp, or null when no timed SDK angular velocity is retained.</value>
        public Timestamp? LatestAngularVelocityTime
        {
            get;
        }

        /// <summary>Gets the representation of the observed orientation.</summary>
        /// <value>Source axes, local east/up/north or body-to-ECEF.</value>
        public RotationSpace RotationSpace
        {
            get;
        }

        /// <summary>Gets this input's position reference space.</summary>
        /// <value>
        /// Cartesian for shared source axes and units, or Geographic for ECEF positions and linear motion in metres.
        /// </value>
        public ReferenceSpace Space
        {
            get;
        }

        /// <summary>Gets the configured source-to-Unity coordinate convention.</summary>
        /// <value>Source axis directions used for Cartesian input and Source rotations.</value>
        public CoordinateSystem SourceCoordinates
        {
            get;
        }

        /// <summary>Gets the body-axis mapping for an EarthCentered orientation.</summary>
        /// <value>The accepted right-handed body mapping, or null for other rotation representations.</value>
        public CoordinateSystem? EarthCenteredBodyAxes
        {
            get;
        }

        /// <summary>Gets the tangent basis at this channel's sampled position.</summary>
        internal GeographicBasis GeographicBasis => _geography.Get(ObservationPosition.Value, _geographicInput);

        internal ExtrapolationContext(PredictionInput spatial, CoordinateSystem sourceCoordinates, Timestamp? observationTime,
            Double3? velocity, Double3? acceleration, Double3? angularVelocity, bool velocityIsEstimated,
            bool angularVelocityIsEstimated, bool angularVelocityIsWorld, Timestamp? latestVelocityTime,
            Timestamp? latestAccelerationTime,
            Timestamp? latestAngularVelocityTime, PredictionCache predictions, long predictionContext)
        {
            _history = spatial.History;
            _predictions = predictions;
            _predictionContext = predictionContext;
            // Keep the latest raw values separate from the pose at the time being predicted.
            Position = spatial.HasPosition ? spatial.Position : (Double3?)null;
            Rotation = spatial.HasRotation ? spatial.Rotation : (Quaternion?)null;
            PositionTime = spatial.PositionTime;
            RotationTime = spatial.RotationTime;
            ObservationTime = observationTime;
            ObservationPosition = SamplePosition(spatial, observationTime);
            _geography = spatial.Spatial.GeographyFor(ObservationPosition.GetValueOrDefault());
            _geographicInput = spatial.Spatial.Geographic;
            ObservationRotation = SampleRotation(spatial, observationTime);
            Velocity = velocity;
            Acceleration = acceleration;
            AngularVelocity = angularVelocity;
            VelocityIsEstimated = velocityIsEstimated;
            AngularVelocityIsEstimated = angularVelocityIsEstimated;
            AngularVelocityIsWorld = angularVelocityIsWorld;
            LatestVelocityTime = latestVelocityTime;
            LatestAccelerationTime = latestAccelerationTime;
            LatestAngularVelocityTime = latestAngularVelocityTime;
            RotationSpace = spatial.RotationSpace;
            Space = spatial.Spatial.InputContext.Space;
            SourceCoordinates = sourceCoordinates;
            EarthCenteredBodyAxes = spatial.EarthCenteredBodyAxes;
        }

        /// <summary>Reads a retained timestamped source position for strategy-specific motion estimation.</summary>
        /// <param name="lookback">Zero for the newest eligible sample, one for its predecessor, and so on.</param>
        /// <param name="time">The SDK-clock time represented by the sample, or default when unavailable.</param>
        /// <param name="position">Cartesian source coordinates or ECEF metres, or default when unavailable.</param>
        /// <returns>True when a sample is in the current estimation window at or before ObservationTime.</returns>
        /// <remarks>Use on the main thread during the strategy call. This reads the entity's live bounded history;
        /// do not retain it as a snapshot. Untimed contexts have no cutoff. No interpolation, allocation or mutation
        /// occurs.</remarks>
        /// <exception cref="ArgumentOutOfRangeException">Lookback is negative.</exception>
        public bool TryGetPositionSample(int lookback, out Timestamp time, out Double3 position)
        {
            ValidateLookback(lookback);
            time = default(Timestamp);
            position = default(Double3);
            return _history != null && _history.ReadPosition(lookback, ObservationTime, out time, out position);
        }

        /// <summary>Reads a retained timestamped velocity for strategy-specific acceleration estimation.</summary>
        /// <param name="lookback">Zero for the newest eligible sample; positive values read earlier samples.</param>
        /// <param name="time">The SDK-clock time represented by the sample, or default when unavailable.</param>
        /// <param name="velocity">Source units per second or ECEF metres per second; default when unavailable.</param>
        /// <returns>True when a sample is in the current estimation window at or before ObservationTime.</returns>
        /// <remarks>Use only during the strategy call on the main thread. Strategy estimates do not replace these observations.
        /// Untimed contexts have no cutoff. Reading the bounded live history allocates no memory and changes no state.</remarks>
        /// <exception cref="ArgumentOutOfRangeException">Lookback is negative.</exception>
        public bool TryGetVelocitySample(int lookback, out Timestamp time, out Double3 velocity)
        {
            ValidateLookback(lookback);
            time = default(Timestamp);
            velocity = default(Double3);
            return _history != null && _history.ReadVelocity(lookback, ObservationTime, out time, out velocity);
        }

        /// <summary>Reads a retained timestamped orientation for strategy-specific angular-motion estimation.</summary>
        /// <param name="lookback">Zero for the newest eligible orientation; positive values read earlier ones.</param>
        /// <param name="time">The SDK-clock time represented by the sample, or default when unavailable.</param>
        /// <param name="rotation">The quaternion in RotationSpace, or identity when unavailable.</param>
        /// <returns>True when an orientation is in the current estimation window at or before ObservationTime.</returns>
        /// <remarks>Use only during the strategy call on the main thread. Untimed contexts have no cutoff.
        /// This is a bounded live history view, not a retained snapshot; reads neither interpolate nor mutate samples.</remarks>
        /// <exception cref="ArgumentOutOfRangeException">Lookback is negative.</exception>
        public bool TryGetRotationSample(int lookback, out Timestamp time, out Quaternion rotation)
        {
            ValidateLookback(lookback);
            time = default(Timestamp);
            rotation = Quaternion.identity;
            return _history != null && _history.ReadRotation(lookback, ObservationTime, out time, out rotation);
        }

        /// <summary>Reads a retained timestamped angular rate for strategy-specific angular-acceleration estimation.</summary>
        /// <param name="lookback">Zero for the newest eligible rate; positive values read earlier rates.</param>
        /// <param name="time">The SDK-clock time represented by the sample, or default when unavailable.</param>
        /// <param name="angularVelocity">Body rates in model right/up/forward axes, or world rates in right-handed ECEF XYZ;
        /// units are radians per second. Default when unavailable.</param>
        /// <returns>True when a rate is in the current estimation window at or before ObservationTime.</returns>
        /// <remarks>Use only during the strategy call on the main thread. World SDK samples remain ECEF even when
        /// AngularVelocity has been converted to local tangent axes. Frame changes clear the channel's history.
        /// Untimed contexts have no cutoff. This bounded live view allocates no memory and excludes rates estimated only inside
        /// a strategy.</remarks>
        /// <exception cref="ArgumentOutOfRangeException">Lookback is negative.</exception>
        public bool TryGetAngularVelocitySample(int lookback, out Timestamp time, out Double3 angularVelocity)
        {
            ValidateLookback(lookback);
            time = default(Timestamp);
            angularVelocity = default(Double3);
            return _history != null && _history.ReadAngularVelocity(lookback, ObservationTime, out time, out angularVelocity);
        }

        internal bool TryPrediction<T>(object model, int options, float parameter, out T value) where T : struct
        {
            if (_predictions != null)
            {
                return _predictions.TryGet(_predictionContext, _history.Version, model, options, parameter, out value);
            }

            value = default(T);
            return false;
        }

        internal void StorePrediction<T>(object model, int options, float parameter, T value) where T : struct
        {
            if (_predictions != null)
            {
                _predictions.Store(_predictionContext, _history.Version, model, options, parameter, value);
            }
        }

        internal static Double3? SamplePosition(PredictionInput spatial, Timestamp? time)
        {
            // Treat input without a timestamp as current. Otherwise, require a sample at or before the requested time.
            if (!spatial.HasPosition)
            {
                return null;
            }

            if (!time.HasValue || !spatial.PositionTime.HasValue)
            {
                return spatial.Position;
            }

            if (!spatial.History.OldestPositionTime.HasValue
                || time.Value.CompareTo(spatial.History.OldestPositionTime.Value) < 0)
            {
                return null;
            }

            spatial.History.SamplePosition(
                time.Value.ElapsedSince(spatial.History.NewestPositionTime.Value), out Double3 position);
            return position;
        }

        private static void ValidateLookback(int lookback)
        {
            if (lookback < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(lookback));
            }
        }

        private static Quaternion? SampleRotation(PredictionInput spatial, Timestamp? time)
        {
            // A rotation from a later time must not change how we predict an older position.
            if (!spatial.HasRotation)
            {
                return null;
            }

            if (!time.HasValue || !spatial.RotationTime.HasValue)
            {
                return spatial.Rotation;
            }

            if (!spatial.History.OldestRotationTime.HasValue
                || time.Value.CompareTo(spatial.History.OldestRotationTime.Value) < 0)
            {
                return null;
            }

            spatial.History.SampleRotation(
                time.Value.ElapsedSince(spatial.History.NewestRotationTime.Value), out Quaternion rotation);
            return rotation;
        }
    }
}
