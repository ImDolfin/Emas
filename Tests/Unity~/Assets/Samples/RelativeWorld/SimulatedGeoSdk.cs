using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace Emas.RelativeWorld
{
    /// <summary>Captures and delivers mock geodetic readings for the cars, bird and feet.</summary>
    /// <remarks>The last delivered snapshot stays available while packets are in transit.</remarks>
    internal sealed class SimulatedGeoSdk
    {
        private sealed class Packet
        {
            /// <summary>The SDK time when the observations were captured, in seconds.</summary>
            internal readonly double CaptureTime;

            /// <summary>The SDK time when the packet becomes available, in seconds.</summary>
            internal readonly double DeliveryTime;

            /// <summary>The readings keyed by entity ID at capture time.</summary>
            internal readonly Dictionary<string, GeoPoseReading> Readings;

            /// <summary>Schedules a captured snapshot for delivery.</summary>
            /// <param name="captureTime">The observation time in seconds.</param>
            /// <param name="deliveryTime">The delivery time in seconds.</param>
            /// <param name="readings">The complete snapshot owned by this packet.</param>
            internal Packet(double captureTime, double deliveryTime, Dictionary<string, GeoPoseReading> readings)
            {
                CaptureTime = captureTime;
                DeliveryTime = deliveryTime;
                Readings = readings;
            }
        }

        private const double ParkingSpacingMeters = 80.0;
        private const double FirstParkingNorthMeters = 24.0;

        private const double OrbitRadiansPerSecond = Math.PI / 4.0;

        private const int MaximumCapturesPerAdvance = 8;
        private const double CaptureNoiseFrequency = 61.0;
        private const double CaptureNoiseOffset = 11.0;
        private const double PositionNoisePhaseOffset = 7.0;
        private const double HeadingNoisePhaseOffset = 19.0;
        private const double DegreesPerHalfTurn = 180.0;
        private const double KilometersPerHourPerMetersPerSecond = 3.6;
        private const double AttachmentStateTimestampStepSeconds = 0.000001;
        private const double BirdOrbitRadiusMeters = 4.0;
        private const double BirdAltitudeMeters = 1.5;
        private const double BirdBodyHeightMeters = 3.2;
        private const double ParkingSearchBehindMeters = 22.0;
        private const double ParkingSearchAheadMeters = 38.0;
        private const double ParkingLateralOffsetMeters = 4.5;
        private const string ParkedCarIdPrefix = "parked-";
        private const float LocalFeetOffsetForwardMeters = 0.02f;
        private const float LocalFeetOffsetDownMeters = 0.085f;
        private const float LocalFeetOffsetRightMeters = 0.09f;
        private const double NoisePhaseMultiplier = 12.9898;
        private const double NoisePhaseOffset = 78.233;
        private const double NoiseOutputMultiplier = 43758.5453;

        #region Simulation state

        private double _elapsed;

        private double _speedMetersPerSecond = 100.0;
        private double _speedSegmentTime;
        private double _speedSegmentNorth;

        private Dictionary<string, GeoPoseReading> _current = new Dictionary<string, GeoPoseReading>();
        private readonly Dictionary<string, GeoPoseReading> _releasedFeet = new Dictionary<string, GeoPoseReading>();

        private readonly List<Packet> _pending = new List<Packet>();

        private bool _birdFeetAttached = true;

        #endregion

        #region Packet timing and noise

        private bool _simulateJitterAndDelay;
        private double _captureInterval = 1.0 / 60.0;

        private double _delay;
        private double _delayJitter;

        private double _positionJitter;
        private double _yawJitter;

        private double _nextCapture;
        private double _lastDeliveredCaptureTime = double.NegativeInfinity;

        #endregion

        /// <summary>Gets the readings from the most recent delivered packet.</summary>
        /// <value>One complete snapshot keyed by entity ID, empty before the first delivery.</value>
        internal IReadOnlyDictionary<string, GeoPoseReading> Current => _current;

        /// <summary>Applies capture and transport settings while preserving distance travelled.</summary>
        /// <param name="simulateJitterAndDelay">Whether to add noise and queue captures for delivery.</param>
        /// <param name="speedKilometersPerHour">The finite, nonnegative northward speed in kilometres per hour.</param>
        /// <param name="packetsPerSecond">The capture rate, clamped to 1–120 Hz.</param>
        /// <param name="delay">Base delivery delay in seconds, clamped to 0–0.5.</param>
        /// <param name="delayJitter">Delivery delay variation in seconds, clamped to 0–0.5.</param>
        /// <param name="positionJitter">Maximum horizontal error in metres, clamped to 0–2.</param>
        /// <param name="yawJitter">Maximum heading error in degrees, clamped to 0–5.</param>
        /// <exception cref="ArgumentOutOfRangeException">The speed is negative or non-finite.</exception>
        internal void Configure(bool simulateJitterAndDelay, float speedKilometersPerHour, float packetsPerSecond, float delay,
            float delayJitter, float positionJitter, float yawJitter)
        {
            if (float.IsNaN(speedKilometersPerHour) || float.IsInfinity(speedKilometersPerHour) || speedKilometersPerHour < 0f)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(speedKilometersPerHour), "The speed must be finite and nonnegative.");
            }

            double speed = speedKilometersPerHour / KilometersPerHourPerMetersPerSecond;

            if (_speedMetersPerSecond != speed)
            {
                // Start a new path segment. Pending packets keep the old pose and velocity.
                _speedSegmentNorth = NorthAt(_elapsed);
                _speedSegmentTime = _elapsed;
                _speedMetersPerSecond = speed;
                _nextCapture = Math.Max(_nextCapture, _elapsed);
            }

            double interval = 1.0 / Mathf.Clamp(packetsPerSecond,
                GeoSource.MinimumPacketsPerSecond, GeoSource.MaximumPacketsPerSecond);

            // Start a changed sample rate or transport mode at the current SDK time.
            if (_simulateJitterAndDelay != simulateJitterAndDelay || _captureInterval != interval)
            {
                _pending.Clear();
                _nextCapture = _elapsed;
            }

            _simulateJitterAndDelay = simulateJitterAndDelay;
            _captureInterval = interval;
            _delay = Mathf.Clamp(delay, 0f, GeoSource.MaximumPacketDelaySeconds);
            _delayJitter = Mathf.Clamp(delayJitter, 0f, GeoSource.MaximumPacketDelaySeconds);
            _positionJitter = Mathf.Clamp(positionJitter, 0f, GeoSource.MaximumPositionJitterMeters);
            _yawJitter = Mathf.Clamp(yawJitter, 0f, GeoSource.MaximumYawJitterDegrees);
        }

        /// <summary>Publishes an attachment change immediately and clears packets still in transit.</summary>
        /// <param name="attached">Whether the feet follow the bird or stay at their release poses.</param>
        internal void SetBirdFeetAttached(bool attached)
        {
            if (_birdFeetAttached == attached)
            {
                return;
            }

            // Give the change a fresh timestamp even while manual time is paused.
            _elapsed += AttachmentStateTimestampStepSeconds;

            if (!attached)
            {
                SaveReleasedFeet();
            }

            _birdFeetAttached = attached;

            // Old packets carry the previous attachment state.
            _pending.Clear();
            _current = Capture(_elapsed);
            _lastDeliveredCaptureTime = _elapsed;
            _nextCapture = _elapsed + _captureInterval;
        }

        /// <summary>Advances the SDK clock and publishes the latest snapshot due for delivery.</summary>
        /// <param name="seconds">Additional elapsed time in seconds.</param>
        /// <exception cref="ArgumentOutOfRangeException">The step is negative or non-finite.</exception>
        internal void Advance(double seconds)
        {
            if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0.0)
            {
                throw new ArgumentOutOfRangeException(nameof(seconds));
            }

            _elapsed += seconds;

            if (!_simulateJitterAndDelay)
            {
                _current = Capture(_elapsed);
                _lastDeliveredCaptureTime = _elapsed;
                return;
            }

            QueueDueCaptures();
            DeliverDuePackets();
        }

        private void QueueDueCaptures()
        {
            // Skip old capture times after a pause or large time jump to avoid a long catch-up loop.
            double due = Math.Floor((_elapsed - _nextCapture) / _captureInterval) + 1.0;

            if (due > MaximumCapturesPerAdvance)
            {
                _nextCapture += (due - MaximumCapturesPerAdvance) * _captureInterval;
            }

            for (int index = 0; index < MaximumCapturesPerAdvance && _nextCapture <= _elapsed; index++)
            {
                double captureTime = _nextCapture;

                // Delivery time schedules availability. The reading keeps its capture time.
                double delay = Math.Max(0.0, _delay + _delayJitter
                    * Noise(captureTime * CaptureNoiseFrequency + CaptureNoiseOffset));
                _pending.Add(new Packet(captureTime, captureTime + delay, Capture(captureTime)));
                _nextCapture += _captureInterval;
            }
        }

        private void DeliverDuePackets()
        {
            // Packets may arrive out of order. Choose the newest capture time, regardless of list order.
            Packet newest = null;

            for (int index = _pending.Count - 1; index >= 0; index--)
            {
                Packet packet = _pending[index];

                if (packet.DeliveryTime <= _elapsed)
                {
                    if (packet.CaptureTime > _lastDeliveredCaptureTime
                        && (newest == null || packet.CaptureTime > newest.CaptureTime))
                    {
                        newest = packet;
                    }

                    _pending.RemoveAt(index);
                }
            }

            if (newest != null)
            {
                // Replace all delivered samples and object membership together so readers see one complete set.
                _current = newest.Readings;
                _lastDeliveredCaptureTime = newest.CaptureTime;
            }

            // Varying delay can reorder packets. Ignore old samples so they cannot restore old objects or motion.
            for (int index = _pending.Count - 1; index >= 0; index--)
            {
                if (_pending[index].CaptureTime <= _lastDeliveredCaptureTime)
                {
                    _pending.RemoveAt(index);
                }
            }
        }

        private Dictionary<string, GeoPoseReading> Capture(double sampleTime)
        {
            // Sample all objects at the same time before adding them to the delivery queue.
            Dictionary<string, GeoPoseReading> captured = new Dictionary<string, GeoPoseReading>();
            double north = NorthAt(sampleTime);
            Add(captured, sampleTime, GeoSource.OriginEntityId, "Driving origin", GeoSource.Kind,
                new Variant(GeoSource.OriginVariantId), BirdAltitudeMeters, north, 0.0,
                new Double3(0.0, _speedMetersPerSecond, 0.0));

            GeoPoseReading bird = CaptureBird(sampleTime, north);

            // Report the feet first to demonstrate attachment before parent discovery.
            AddFoot(captured, GeoSource.LeftFootEntityId, "Bird left foot", bird,
                new Vector3(LocalFeetOffsetForwardMeters, -LocalFeetOffsetDownMeters, LocalFeetOffsetRightMeters));
            AddFoot(captured, GeoSource.RightFootEntityId, "Bird right foot", bird,
                new Vector3(LocalFeetOffsetForwardMeters, LocalFeetOffsetDownMeters, LocalFeetOffsetRightMeters));
            captured.Add(bird.Id, bird);

            AddParkedCars(captured, sampleTime, north);

            return captured;
        }

        private GeoPoseReading CaptureBird(double sampleTime, double north)
        {
            double orbit = sampleTime * OrbitRadiansPerSecond;
            const double birdRollDegrees = -20.0;
            double rollRadians = birdRollDegrees * Math.PI / DegreesPerHalfTurn;

            // A banked turn rotates around both the bird's pitch and yaw axes.
            Double3 bodyRates = new Double3(0,
                -OrbitRadiansPerSecond * Math.Sin(rollRadians), -OrbitRadiansPerSecond * Math.Cos(rollRadians));

            // Decreasing clockwise heading gives positive rotation around ENU up.
            Double3 worldRates = new Double3(0, 0, OrbitRadiansPerSecond);
            Double3 velocity = new Double3(-BirdOrbitRadiusMeters * OrbitRadiansPerSecond * Math.Sin(orbit),
                _speedMetersPerSecond + BirdOrbitRadiusMeters * OrbitRadiansPerSecond * Math.Cos(orbit), 0.0);

            return CreateReading(sampleTime, GeoSource.BirdEntityId, "Circling bird", GeoSource.BirdKind,
                new Variant(GeoSource.BirdVariantId),
                BirdAltitudeMeters + BirdOrbitRadiusMeters * Math.Cos(orbit),
                north + BirdOrbitRadiusMeters * Math.Sin(orbit), -orbit * DegreesPerHalfTurn / Math.PI,
                velocity, BirdBodyHeightMeters, birdRollDegrees, bodyRates, worldRates);
        }

        private void AddParkedCars(Dictionary<string, GeoPoseReading> captured, double sampleTime, double north)
        {
            // Select nearby bays. Each index always produces the same ID and base pose.
            long first = Math.Max(0L, (long)Math.Ceiling((north - ParkingSearchBehindMeters
                - FirstParkingNorthMeters) / ParkingSpacingMeters));
            long last = (long)Math.Floor((north + ParkingSearchAheadMeters
                - FirstParkingNorthMeters) / ParkingSpacingMeters);

            for (long index = first; index <= last; index++)
            {
                bool left = index % 2 == 0;
                string id = ParkedCarIdPrefix + index.ToString(CultureInfo.InvariantCulture);
                Add(captured, sampleTime, id, left ? "Parked left" : "Parked right", GeoSource.Kind,
                    new Variant(GeoSource.TargetVariantId),
                    left ? -ParkingLateralOffsetMeters : ParkingLateralOffsetMeters,
                    FirstParkingNorthMeters + index * ParkingSpacingMeters, left ? 180.0 : 0.0, default(Double3));
            }
        }

        private void SaveReleasedFeet()
        {
            // Capture before changing attachment state to save the feet's current absolute poses.
            Dictionary<string, GeoPoseReading> captured = Capture(_elapsed);
            _releasedFeet.Clear();

            foreach (GeoPoseReading reading in captured.Values)
            {
                if (reading.Kind == GeoSource.BirdFootKind)
                {
                    _releasedFeet.Add(reading.Id, StationaryFoot(reading, reading.SampleTime));
                }
            }
        }

        private double NorthAt(double sampleTime)
        {
            return _speedSegmentNorth + (sampleTime - _speedSegmentTime) * _speedMetersPerSecond;
        }

        private void Add(Dictionary<string, GeoPoseReading> captured, double sampleTime, string id, string label,
            Kind kind, Variant variant, double east, double north, double yaw, Double3 velocity)
        {
            captured.Add(id, CreateReading(sampleTime, id, label, kind, variant, east, north, yaw, velocity));
        }

        private void AddFoot(Dictionary<string, GeoPoseReading> captured, string id, string label,
            GeoPoseReading bird, Vector3 bodyOffset)
        {
            if (!_birdFeetAttached)
            {
                // Keep released feet at their release pose, but give each stationary sample a new timestamp.
                captured.Add(id, StationaryFoot(_releasedFeet[id], bird.SampleTime));
                return;
            }

            // Supply the absolute pose alongside the attachment so Emas can cache both.
            GeoPosition position = AttachedFootPosition(bird, bodyOffset);
            captured.Add(id, new GeoPoseReading(id, label, GeoSource.BirdFootKind,
                new Variant(GeoSource.BirdFootVariantId),
                position.LatitudeDegrees, position.LongitudeDegrees, position.HeightMeters,
                bird.YawDegrees, bird.PitchDegrees, bird.RollDegrees, bird.Id, bird.Kind, bodyOffset,
                eastNorthUpVelocity: bird.EastNorthUpVelocity, sampleTime: bird.SampleTime,
                bodyAngularVelocity: bird.BodyAngularVelocity, eastNorthUpAngularVelocity: bird.EastNorthUpAngularVelocity));
        }

        private static GeoPoseReading StationaryFoot(GeoPoseReading pose, Timestamp? sampleTime)
        {
            return new GeoPoseReading(pose.Id, pose.Label, pose.Kind, pose.Variant,
                pose.LatitudeDegrees, pose.LongitudeDegrees, pose.AltitudeMeters,
                pose.YawDegrees, pose.PitchDegrees, pose.RollDegrees,
                eastNorthUpVelocity: default(Double3), sampleTime: sampleTime, bodyAngularVelocity: default(Double3));
        }

        private static GeoPosition AttachedFootPosition(GeoPoseReading bird, Vector3 bodyOffset)
        {
            Vector3 local = GeoPoseReading.ToUnityLocalOffset(bodyOffset);

            // Convert heading, nose-up pitch and right-wing-down roll to Unity rotations.
            Quaternion attitude = Quaternion.AngleAxis((float)(bird.YawDegrees % 360.0), Vector3.up)
                * Quaternion.AngleAxis(-(float)(bird.PitchDegrees % 360.0), Vector3.right)
                * Quaternion.AngleAxis(-(float)(bird.RollDegrees % 360.0), Vector3.forward);
            Vector3 tangent = attitude * local; // East, up, north at the bird's WGS84 position.

            // Rotate the tangent offset into Earth-centered axes at the bird's latitude and longitude.
            double latitude = bird.LatitudeDegrees * Math.PI / DegreesPerHalfTurn;
            double longitude = bird.LongitudeDegrees * Math.PI / DegreesPerHalfTurn;
            double sinLatitude = Math.Sin(latitude);
            double cosLatitude = Math.Cos(latitude);
            double sinLongitude = Math.Sin(longitude);
            double cosLongitude = Math.Cos(longitude);
            Double3 offset = new Double3(
                -sinLongitude * tangent.x + cosLatitude * cosLongitude * tangent.y - sinLatitude * cosLongitude * tangent.z,
                cosLongitude * tangent.x + cosLatitude * sinLongitude * tangent.y - sinLatitude * sinLongitude * tangent.z,
                sinLatitude * tangent.y + cosLatitude * tangent.z);

            return GeoPosition.FromEarthCentered(bird.Position.ToEarthCentered() + offset);
        }

        private GeoPoseReading CreateReading(double sampleTime, string id, string label, Kind kind, Variant variant,
            double east, double north, double yaw, Double3 velocity, double up = 0.0, double roll = 0.0,
            Double3? bodyAngularVelocity = null, Double3? eastNorthUpAngularVelocity = null)
        {
            if (_simulateJitterAndDelay)
            {
                ApplyObservationNoise(sampleTime, id, ref east, ref north, ref yaw);
            }

            // Use this location to start the mock road. Emas itself has no fixed geographic origin.
            const double startLatitude = 52.520008;
            const double startLongitude = 13.404954;
            const double roadHeight = 40.0;
            const double semiMajorAxis = 6378137.0;
            const double flattening = 1.0 / 298.257223563;
            const double eccentricitySquared = flattening * (2.0 - flattening);
            const double radiansPerDegree = Math.PI / 180.0;

            // Use Earth's curvature to estimate short road offsets in the mock SDK. Emas handles projection separately.
            double sinStart = Math.Sin(startLatitude * radiansPerDegree);
            double meridianRadius = semiMajorAxis * (1.0 - eccentricitySquared)
                / Math.Pow(1.0 - eccentricitySquared * sinStart * sinStart, 1.5);
            double latitude = startLatitude + north / (meridianRadius + roadHeight) / radiansPerDegree;
            double sin = Math.Sin(latitude * radiansPerDegree);
            double radius = semiMajorAxis / Math.Sqrt(1.0 - eccentricitySquared * sin * sin);
            double longitude = startLongitude + east / ((radius + roadHeight)
                * Math.Cos(latitude * radiansPerDegree)) / radiansPerDegree;
            double altitude = roadHeight + up;

            return new GeoPoseReading(id, label, kind, variant, latitude, longitude, altitude, yaw, 0.0, roll,
                eastNorthUpVelocity: velocity, sampleTime: Timestamp.FromSeconds(sampleTime),
                bodyAngularVelocity: bodyAngularVelocity ?? default(Double3),
                eastNorthUpAngularVelocity: eastNorthUpAngularVelocity);
        }

        private void ApplyObservationNoise(double sampleTime, string id, ref double east, ref double north, ref double yaw)
        {
            // Use the ID and capture time to repeat the same random values without changing Unity's random state.
            double phase = sampleTime * CaptureNoiseFrequency;

            for (int index = 0; index < id.Length; index++)
            {
                phase += id[index] * (index + 1);
            }

            // Keep horizontal error within the chosen radius. Place the feet from the same noisy bird pose.
            east += _positionJitter / Math.Sqrt(2.0) * Noise(phase);
            north += _positionJitter / Math.Sqrt(2.0) * Noise(phase + PositionNoisePhaseOffset);
            yaw += _yawJitter * Noise(phase + HeadingNoisePhaseOffset);
        }

        private static double Noise(double phase)
        {
            double value = Math.Sin(phase * NoisePhaseMultiplier + NoisePhaseOffset) * NoiseOutputMultiplier;

            return 2.0 * (value - Math.Floor(value)) - 1.0;
        }
    }
}
