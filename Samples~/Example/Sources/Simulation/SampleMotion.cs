using UnityEngine;

namespace Emas.Sample
{
    /// <summary>Provides matching paths for the sample's simulated SDK feeds.</summary>
    internal static class SampleMotion
    {
        /// <summary>Gets the fixed number of simulated cars.</summary>
        internal const int CarCount = 3;

        private const float CarRadiusX = 7.0f;
        private const float CarRadiusZ = 2.2f;
        private const float CarOrbitRateRadiansPerSecond = 0.55f;
        private const float MaximumSteeringMagnitude = 0.8f;

        /// <summary>Gets one car's anchor-local position at the supplied source time.</summary>
        /// <param name="index">The car's zero-based position in the population.</param>
        /// <param name="elapsedSeconds">Elapsed source time, in seconds.</param>
        /// <returns>The car's position in Unity local coordinates.</returns>
        internal static Vector3 GetCarPosition(int index, float elapsedSeconds)
        {
            // Start each car at a different point on the same ellipse in both mock SDKs.
            float phase = elapsedSeconds * CarOrbitRateRadiansPerSecond + index * (Mathf.PI * 2.0f / CarCount);

            return new Vector3(
                Mathf.Sin(phase) * CarRadiusX,
                0.30f,
                Mathf.Cos(phase) * CarRadiusZ);
        }

        /// <summary>Gets one car's normalized steering at the supplied source time.</summary>
        /// <param name="index">The car's zero-based position in the population.</param>
        /// <param name="elapsedSeconds">Elapsed source time, in seconds.</param>
        /// <returns>The car's steering value.</returns>
        internal static float GetCarSteering(int index, float elapsedSeconds)
        {
            float phase = elapsedSeconds * CarOrbitRateRadiansPerSecond + index * (Mathf.PI * 2.0f / CarCount);

            return Mathf.Sin(phase) * MaximumSteeringMagnitude;
        }
    }
}
