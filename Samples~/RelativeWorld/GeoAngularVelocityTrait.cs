using UnityEngine;

namespace Emas.RelativeWorld
{
    /// <summary>Optionally supplies timestamped SDK world ENU or aircraft body angular velocity to Spatial.</summary>
    [RequireComponent(typeof(Spatial))]
    public sealed class GeoAngularVelocityTrait : Trait<GeoPoseReading>
    {
        /// <summary>Applies world ENU angular velocity or falls back to true aircraft body rates.</summary>
        /// <param name="value">Angular rates in radians per second. Null or missing rates clear angular velocity.</param>
        /// <remarks>World ENU uses the reading's tangent origin. Body rates use X forward, Y right and Z down.</remarks>
        public override void Apply(GeoPoseReading value)
        {
            Spatial spatial = Ghost.GetRequired<Spatial>();

            if (value != null && value.EastNorthUpAngularVelocity.HasValue)
            {
                spatial.SetGeographicAngularVelocity(value.EastNorthUpAngularVelocity.Value, value.Position, value.SampleTime);
            }
            else if (value != null && value.BodyAngularVelocity.HasValue)
            {
                spatial.SetBodyAngularVelocity(
                    value.BodyAngularVelocity.Value, CoordinateSystem.NorthEastDown, value.SampleTime);
            }
            else
            {
                // Clear a missing rate so Emas estimates it from poses rather than keeping the old supplied value.
                spatial.ClearAngularVelocity();
            }
        }
    }
}
