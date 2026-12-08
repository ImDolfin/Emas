using UnityEngine;

namespace Emas.Minimal
{
    /// <summary>Maps the SDK source to the traits authored on this Anchor's Ghosts.</summary>
    public sealed class MarkerInitializer : GhostInitializer
    {
        /// <summary>Binds the marker's position reader and retains its last pose while the weak source is unavailable.</summary>
        /// <param name="presence">The tracked marker identity and its current source reference.</param>
        /// <param name="root">The authored marker Ghost whose position trait receives the reader.</param>
        protected override void Initialize(Presence presence, Ghost root)
        {
            // Resolve the weak source on each read instead of keeping the SDK object alive in a closure.
            Reader<Vector3> position = presence.Read<MarkerSource, Vector3>((source, key) =>
                ReadResult<Vector3>.FromValue(source.ReadPosition()));

            presence.Bind(root.GetRequired<MarkerPositionTrait>(), position, MissingData.Retain);
        }
    }
}
