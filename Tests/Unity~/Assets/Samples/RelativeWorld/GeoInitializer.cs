using System;

namespace Emas.RelativeWorld
{
    /// <summary>Maps the SDK source to the traits authored on this Anchor's Ghosts.</summary>
    public sealed class GeoInitializer : GhostInitializer
    {
        /// <summary>Binds the authored traits to the latest delivered SDK reading.</summary>
        /// <param name="presence">The entity identity and simulated SDK source supplying complete observation snapshots.</param>
        /// <param name="root">The authored Ghost whose readers are configured for this identity.</param>
        protected override void Initialize(Presence presence, Ghost root)
        {
            string id = presence.Key.EntityId;

            // Look up the latest delivered reading each time. The Presence owns the source reference.
            Func<GeoPoseReading> read = () => ((SimulatedGeoSdk)presence.Source).Current[id];
            root.GetRequired<GeoPositionTrait>().Bind(read);
            root.GetRequired<GeoOrientationTrait>().Bind(read);

            // The prefab decides which additional channels the Ghost reads.
            if (root.TryGet<GeoVelocityTrait>(out GeoVelocityTrait velocity))
            {
                velocity.Bind(read);
            }

            if (root.TryGet<GeoAccelerationTrait>(out GeoAccelerationTrait acceleration))
            {
                acceleration.Bind(read);
            }

            if (root.TryGet<GeoAngularVelocityTrait>(out GeoAngularVelocityTrait angularVelocity))
            {
                angularVelocity.Bind(read);
            }

            if (root.TryGet<GeoAttachmentTrait>(out GeoAttachmentTrait attachment))
            {
                attachment.Bind(read);
            }
        }
    }
}
