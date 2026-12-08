using UnityEngine;

namespace Emas.Sample
{
    /// <summary>Supplies the car detector and demonstrates replacing its SDK without replacing its ghosts.</summary>
    [RequireComponent(typeof(AnchorSetup))]
    public sealed class CarSource : PresenceDetectorComponent
    {
        [Tooltip("Seconds before switching from SDK One to SDK Two.")]
        [Min(0f)]
        [SerializeField]
        private float _replacementDelay = 4f;

        private float _elapsed;

        private readonly SdkOneVehicleFeed _firstFeed = new SdkOneVehicleFeed();
        private readonly SdkTwoVehicleFeed _secondFeed = new SdkTwoVehicleFeed();

        /// <summary>Gets whether the current attachment has switched to SDK Two.</summary>
        /// <value>True after replacement; false when a new attachment starts with SDK One.</value>
        public bool IsUsingSecondSdk
        {
            get;

            private set;
        }

        /// <summary>Switches to SDK Two once, retaining compatible car ghosts and their consumers.</summary>
        /// <remarks>Does nothing while detached or after replacement has already occurred.</remarks>
        public void ReplaceCarSource()
        {
            Anchor anchor = Anchor;

            if (anchor == null || !Detector.IsAttached || IsUsingSecondSdk)
            {
                return;
            }

            IsUsingSecondSdk = true;

            // Fill SDK Two's feed before replacement so retained readers can resolve it immediately.
            _secondFeed.ReadVehicles(Time.time);
            anchor.ReplaceDetector(Detector, new SdkTwoCarDetector(_secondFeed) { Name = "SDK Two cars" });
        }

        /// <summary>Restarts the replacement timer and publishes the permanent car population from SDK One.</summary>
        protected override void OnStart()
        {
            // Report identities once; readers use the feed's changing values.
            _elapsed = 0f;
            IsUsingSecondSdk = false;

            foreach (SdkOneVehicleProxy proxy in _firstFeed.ReadVehicles(Time.time))
            {
                Variant variant = proxy.TypeCode == CarVariants.SmallCarCode ? CarVariants.SmallCar
                    : proxy.TypeCode == CarVariants.LargeCarCode ? CarVariants.LargeCar : CarVariants.Truck;
                Detect(proxy.Identifier, SampleKinds.Car, "Car " + proxy.Identifier, variant, source: _firstFeed);
            }
        }

        private void Update()
        {
            ReadProxies();

            if (!Detector.IsAttached || IsUsingSecondSdk)
            {
                return;
            }

            _elapsed += Time.deltaTime;

            if (_elapsed >= _replacementDelay)
            {
                ReplaceCarSource();
            }
        }

        private void ReadProxies()
        {
            // Readers keep using the selected application's feed after detector replacement.
            if (IsUsingSecondSdk)
            {
                _secondFeed.ReadVehicles(Time.time);
            }
            else
            {
                _firstFeed.ReadVehicles(Time.time);
            }
        }
    }
}
