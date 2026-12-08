using System;
using UnityEngine;

namespace Emas.RelativeWorld
{
    /// <summary>Connects the simulated geodetic SDK to the Inspector-configured anchor.</summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("Emas/Examples/Geo Source")]
    public sealed class GeoSource : PresenceDetectorComponent
    {
        /// <summary>The entity category configured by this sample.</summary>
        public static readonly Kind Kind = new Kind("relative.car");

        /// <summary>The circling bird's category, with its own blueprint.</summary>
        public static readonly Kind BirdKind = new Kind("relative.bird");

        /// <summary>The bird's independently tracked, attachable feet.</summary>
        public static readonly Kind BirdFootKind = new Kind("relative.bird-foot");

        /// <summary>The driving reference entity ID.</summary>
        internal const string OriginEntityId = "origin";

        /// <summary>The driving reference variant ID.</summary>
        internal const string OriginVariantId = "origin";

        /// <summary>The circling bird entity ID.</summary>
        internal const string BirdEntityId = "bird";

        /// <summary>The circling bird variant ID.</summary>
        internal const string BirdVariantId = "bird";

        /// <summary>The left foot entity ID.</summary>
        internal const string LeftFootEntityId = "bird-left-foot";

        /// <summary>The right foot entity ID.</summary>
        internal const string RightFootEntityId = "bird-right-foot";

        /// <summary>The variant ID assigned to parked cars.</summary>
        internal const string TargetVariantId = "target";

        /// <summary>The variant ID assigned to bird feet.</summary>
        internal const string BirdFootVariantId = "foot";

        /// <summary>The lower capture-rate limit in packets per second.</summary>
        internal const int MinimumPacketsPerSecond = 1;

        /// <summary>The upper capture-rate limit in packets per second.</summary>
        internal const int MaximumPacketsPerSecond = 120;

        /// <summary>The upper packet delay limit in seconds.</summary>
        internal const float MaximumPacketDelaySeconds = 0.5f;

        /// <summary>The upper horizontal position error limit in metres.</summary>
        internal const float MaximumPositionJitterMeters = 2f;

        /// <summary>The upper heading error limit in degrees.</summary>
        internal const float MaximumYawJitterDegrees = 5f;

        #region Inspector settings

        [Tooltip("Advance the SDK using real elapsed time. Disable for manual stepping.")]
        [SerializeField]
        private bool _automaticAdvance = true;

        [Tooltip("Simulate noisy observations and delayed packets. Disable to compare immediate, clean SDK input.")]
        [SerializeField]
        private bool _simulateJitterAndDelay = true;

        [Tooltip("Northward speed in kilometres per hour. Changing speed preserves the distance travelled.")]
        [Min(0)]
        [SerializeField]
        private float _speedKilometersPerHour = 360f;

        [Tooltip("SDK observations captured per simulated second, independently of Realm updates.")]
        [Range(MinimumPacketsPerSecond, MaximumPacketsPerSecond)]
        [SerializeField]
        private float _sourcePacketsPerSecond = 60f;

        [Tooltip("Base packet delivery delay in seconds. Observation timestamps remain the original capture times.")]
        [Range(0, MaximumPacketDelaySeconds)]
        [SerializeField]
        private float _packetDelay = 0.08f;

        [Tooltip("Maximum variation around the delivery delay, in seconds.")]
        [Range(0, MaximumPacketDelaySeconds)]
        [SerializeField]
        private float _packetDelayJitter = 0.04f;

        [Tooltip("Maximum horizontal observation error in metres. Noise is applied once per captured packet.")]
        [Range(0, MaximumPositionJitterMeters)]
        [SerializeField]
        private float _positionJitter = 2f;

        [Tooltip("Maximum heading observation error in degrees, applied once per captured packet.")]
        [Range(0, MaximumYawJitterDegrees)]
        [SerializeField]
        private float _yawJitter = 1f;

        #endregion

        private SimulatedGeoSdk _sdk;

        private bool _appliedAutomaticAdvance;
        private double _lastArrivalTime;

        #region Source properties

        /// <summary>Gets or sets whether Realm updates advance the mock SDK using real elapsed time.</summary>
        /// <value>True by default. Set false to advance time with <see cref="Advance"/>.</value>
        /// <remarks>
        /// Changing modes resets the Realm's time baseline and preserves travel and queued timestamps.
        /// While stopped, the mode applies at the next start.
        /// </remarks>
        public bool AutomaticAdvance
        {
            get => _automaticAdvance;

            set
            {
                _automaticAdvance = value;

                if (_sdk != null && Detector.IsActive)
                {
                    SynchronizeClockMode(Time.realtimeSinceStartupAsDouble);
                    Advance(0.0);
                }
            }
        }

        /// <summary>Enables deterministic observation noise and packet delay.</summary>
        /// <value>True for packet simulation, or false for immediate clean observations; defaults to true.</value>
        /// <remarks>
        /// Changing the setting while active clears queued packets. While stopped, it applies at the next start.
        /// </remarks>
        public bool SimulateJitterAndDelay
        {
            get => _simulateJitterAndDelay;

            set
            {
                _simulateJitterAndDelay = value;
                Advance(0.0);
            }
        }

        /// <summary>Gets or sets northward travel speed in kilometres per hour without changing the current position.</summary>
        /// <value>A finite, nonnegative speed; zero stops northward travel while the bird continues its orbit.</value>
        /// <remarks>
        /// Defaults to 360 km/h (100 m/s). Queued packets keep their captured velocity.
        /// While stopped, the speed applies at the next start.
        /// </remarks>
        /// <exception cref="ArgumentOutOfRangeException">The speed is negative or non-finite.</exception>
        public float SpeedKilometersPerHour
        {
            get => _speedKilometersPerHour;

            set
            {
                if (float.IsNaN(value) || float.IsInfinity(value) || value < 0f)
                {
                    throw new ArgumentOutOfRangeException(nameof(value), "The speed must be finite and nonnegative.");
                }

                _speedKilometersPerHour = value;
                Advance(0.0);
            }
        }

        #endregion

        /// <summary>Advances capture and delivery. The next Realm update reads the latest delivered snapshot.</summary>
        /// <param name="seconds">Additional simulated time in seconds.</param>
        /// <remarks>
        /// Disable <see cref="AutomaticAdvance"/> for deterministic manual stepping. Does nothing while stopped or detached.
        /// Large jumps discard missed captures instead of replaying an unbounded backlog.
        /// </remarks>
        /// <exception cref="ArgumentOutOfRangeException">The time step is negative or non-finite while active.</exception>
        public void Advance(double seconds)
        {
            if (_sdk == null || !Detector.IsActive)
            {
                return;
            }

            ConfigureSimulation();
            _sdk.Advance(seconds);
            RefreshPresence();
        }

        /// <summary>Publishes attachment state for both bird feet for the next Realm update.</summary>
        /// <param name="attached">True to follow the bird; false to hold each foot's current absolute world pose.</param>
        /// <remarks>
        /// State changes clear queued packets and advance capture time by one microsecond.
        /// Does nothing while stopped or detached.
        /// </remarks>
        public void SetBirdFeetAttached(bool attached)
        {
            if (_sdk == null || !Detector.IsActive)
            {
                return;
            }

            ConfigureSimulation();
            _sdk.SetBirdFeetAttached(attached);
            RefreshPresence();
        }

        /// <summary>Restarts the sample's shared SDK clock and initializes the configured packet simulation.</summary>
        protected override void OnStart()
        {
            SpatialRuntime spatial = SpatialSetup.For(Realm);

            // The origin supplies the Realm's SDK clock. Every new SDK starts at time zero.
            spatial.Timing.ClockReference = SpatialSetup.Source(Realm,
                new Key(Anchor.Id, Kind, OriginEntityId));
            spatial.ResetTime();

            _appliedAutomaticAdvance = _automaticAdvance;
            _lastArrivalTime = Time.realtimeSinceStartupAsDouble;
            _sdk = new SimulatedGeoSdk();
            Advance(0.0);
        }

        /// <summary>Advances the SDK with real elapsed time, or applies settings while manual time is held.</summary>
        protected override void OnUpdate()
        {
            double arrivalTime = Time.realtimeSinceStartupAsDouble;

            // Inspector edits bypass the property setter.
            SynchronizeClockMode(arrivalTime);
            double seconds = _automaticAdvance ? arrivalTime - _lastArrivalTime : 0.0;
            _lastArrivalTime = arrivalTime;

            // Real elapsed time matches the Realm's clock through time-scale changes and slow frames.
            Advance(seconds);
        }

        /// <summary>Releases the stopped attachment's simulation while retaining configuration for the next start.</summary>
        protected override void OnStop()
        {
            _sdk = null;
        }

        [ContextMenu("Attach bird feet")]
        private void AttachBirdFeet()
        {
            SetBirdFeetAttached(true);
        }

        [ContextMenu("Detach bird feet")]
        private void DetachBirdFeet()
        {
            SetBirdFeetAttached(false);
        }

        private void RefreshPresence()
        {
            // Report membership from the last delivered snapshot, even while waiting for a new packet.
            foreach (GeoPoseReading reading in _sdk.Current.Values)
            {
                Detect(reading.Id, reading.Kind, reading.Label, reading.Variant, source: _sdk);
            }

            foreach (Presence presence in OwnedPresences)
            {
                if (!_sdk.Current.ContainsKey(presence.Key.EntityId))
                {
                    Disappear(presence.Key.Kind, presence.Key.EntityId);
                }
            }
        }

        private void ConfigureSimulation()
        {
            _sdk.Configure(_simulateJitterAndDelay, _speedKilometersPerHour, _sourcePacketsPerSecond, _packetDelay,
                _packetDelayJitter, _positionJitter, _yawJitter);
        }

        private void SynchronizeClockMode(double arrivalTime)
        {
            if (_appliedAutomaticAdvance == _automaticAdvance)
            {
                return;
            }

            // Rebase both clocks so manual pauses and jumps do not affect resumed automatic time.
            _appliedAutomaticAdvance = _automaticAdvance;
            _lastArrivalTime = arrivalTime;
            SpatialSetup.For(Realm).ResetTime();
        }
    }
}
