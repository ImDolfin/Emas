using UnityEngine;

namespace Emas.RelativeWorld
{
    /// <summary>Optionally supplies timestamped SDK ENU linear acceleration to Spatial.</summary>
    [RequireComponent(typeof(Spatial))]
    public sealed class GeoAccelerationTrait : Trait<GeoPoseReading>
    {
        /// <summary>Applies or clears gravity-free ENU acceleration in metres per second squared.</summary>
        /// <param name="value">The observed acceleration and tangent origin. Null clears acceleration.</param>
        /// <remarks>Uses the reading's own tangent origin and timestamp.</remarks>
        public override void Apply(GeoPoseReading value)
        {
            Spatial spatial = Ghost.GetRequired<Spatial>();

            if (value != null && value.EastNorthUpAcceleration.HasValue)
            {
                spatial.SetGeographicAcceleration(value.EastNorthUpAcceleration.Value, value.Position, value.SampleTime);
            }
            else
            {
                spatial.ClearAcceleration();
            }
        }
    }
}
