using System.Collections.Generic;

namespace Emas.Sample
{
    /// <summary>Acts as SDK Two's polling client and produces a different proxy shape.</summary>
    public sealed class SdkTwoVehicleFeed
    {
        private readonly Dictionary<string, SdkTwoVehicleProxy> _current =
            new Dictionary<string, SdkTwoVehicleProxy>();

        /// <summary>
        /// Gets the live read-only dictionary updated by ReadVehicles, keyed by string entity ID.
        /// </summary>
        /// <value>A live population view whose entries are replaced on each call to <see cref="ReadVehicles"/>.</value>
        public IReadOnlyDictionary<string, SdkTwoVehicleProxy> Current => _current;

        /// <summary>Reads the current SDK Two vehicle population.</summary>
        /// <param name="elapsedSeconds">Elapsed source time, in seconds.</param>
        /// <returns>The current SDK Two proxies.</returns>
        /// <remarks>Refreshes the dictionary immediately. Enumerate the returned values before calling again.</remarks>
        public IEnumerable<SdkTwoVehicleProxy> ReadVehicles(float elapsedSeconds)
        {
            // Use SDK One's cars and paths, but return their data in a different format.
            for (int index = 0; index < SampleMotion.CarCount; index++)
            {
                SdkTwoVehicleProxy proxy = new SdkTwoVehicleProxy(
                    id: index,
                    modelCode: index % CarVariants.AppearanceCount,
                    coordinates: SampleMotion.GetCarPosition(index, elapsedSeconds),
                    wheelAngle: SampleMotion.GetCarSteering(index, elapsedSeconds));
                _current[proxy.Id.ToString()] = proxy;
            }

            return _current.Values;
        }
    }
}
