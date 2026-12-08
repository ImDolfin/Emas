using UnityEngine;

namespace Emas.RelativeWorld
{
    /// <summary>Supplies SDK yaw, pitch and roll for the entity's tangent plane.</summary>
    [RequireComponent(typeof(Spatial))]
    public sealed class GeoOrientationTrait : Trait<GeoPoseReading>
    {
        /// <summary>Updates the Ghost's local geographic attitude.</summary>
        /// <param name="value">A reading with clockwise heading from north, nose-up pitch and right-wing-down roll.</param>
        /// <remarks>Spatial uses the capture timestamp to reject repeated or older timed attitudes.</remarks>
        public override void Apply(GeoPoseReading value)
        {
            Ghost.GetRequired<Spatial>().SetGeographicRotation(
                value.YawDegrees, value.PitchDegrees, value.RollDegrees, value.SampleTime);
        }
    }
}
