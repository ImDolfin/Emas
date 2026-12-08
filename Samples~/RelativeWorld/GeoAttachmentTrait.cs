using UnityEngine;

namespace Emas.RelativeWorld
{
    /// <summary>Applies SDK attachment state and converts forward/right/down body offsets into Unity local axes.</summary>
    [RequireComponent(typeof(Ghost), typeof(Spatial))]
    public sealed class GeoAttachmentTrait : Trait<GeoPoseReading>
    {
        /// <summary>Attaches by parent identity, including before discovery, or resumes cached absolute placement.</summary>
        /// <param name="value">A non-null SDK snapshot, including optional parent identity and local body offset.</param>
        /// <remarks>The parent shares this Ghost's Anchor. Detaching resumes the supplied absolute pose.</remarks>
        public override void Apply(GeoPoseReading value)
        {
            Spatial spatial = Ghost.GetRequired<Spatial>();

            if (value.ParentId == null)
            {
                spatial.Detach();
                return;
            }

            // Emas resolves the full parent Key once the parent becomes available.
            Key parent = new Key(Ghost.Key.AnchorId, value.ParentKind, value.ParentId);
            spatial.Attach(parent, GeoPoseReading.ToUnityLocalOffset(value.BodyOffset));
        }
    }
}
