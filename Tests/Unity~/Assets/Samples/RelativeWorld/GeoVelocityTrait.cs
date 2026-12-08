using UnityEngine;

namespace Emas.RelativeWorld
{
    /// <summary>Optionally supplies timestamped SDK ENU velocity to Spatial.</summary>
    [RequireComponent(typeof(Spatial))]
    public sealed class GeoVelocityTrait : Trait<GeoPoseReading>
    {
        /// <summary>Applies or clears ENU velocity in metres per second.</summary>
        /// <param name="value">An observation with optional velocity and its tangent origin. Null clears velocity.</param>
        public override void Apply(GeoPoseReading value)
        {
            Spatial spatial = Ghost.GetRequired<Spatial>();

            // Use the packet's geographic origin so conversion does not depend on which reader runs first.
            if (value != null && value.EastNorthUpVelocity.HasValue)
            {
                spatial.SetGeographicVelocity(value.EastNorthUpVelocity.Value, value.Position, value.SampleTime);
            }
            else
            {
                // Clear missing velocity. A supplied zero velocity would mean the object is stationary.
                spatial.ClearVelocity();
            }
        }
    }
}
