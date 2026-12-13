namespace Emas.Testing
{
    /// <summary>Reports test entities through the normal detector lifecycle.</summary>
    public class TestDetector : PresenceDetector
    {
        /// <summary>Reports or refreshes an entity on this detector's attached Anchor.</summary>
        /// <param name="entityId">The source entity ID within its Kind.</param>
        /// <param name="kind">The Kind used to choose the Ghost definition.</param>
        /// <param name="source">Optional source data. Keep it alive while the Presence reads it.</param>
        /// <param name="variant">The optional appearance. Null retains the current variant.</param>
        /// <returns>The Realm-owned Presence, which may await data and activation.</returns>
        /// <exception cref="System.InvalidOperationException">
        /// The detector is detached or cannot claim the identity.
        /// </exception>
        public Presence Publish(string entityId, Kind kind, object source = null, Variant? variant = null)
        {
            return Detect(entityId, kind, variant: variant, source: source);
        }

        /// <summary>Marks an owned entity unavailable and applies the detector's disappearance policy.</summary>
        /// <param name="kind">The reported entity's Kind.</param>
        /// <param name="entityId">The source entity ID within its Kind.</param>
        public void Remove(Kind kind, string entityId)
        {
            Disappear(kind, entityId);
        }
    }
}
