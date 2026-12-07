namespace Emas
{
    /// <summary>Selects the colocated tracking host receiving a scene-authored reference frame.</summary>
    public enum ReferenceFrameTarget
    {
        /// <summary>Selects RealmSetup when present; otherwise selects AnchorSetup.</summary>
        Automatic,

        /// <summary>Selects the colocated RealmSetup.</summary>
        Realm,

        /// <summary>Selects the colocated AnchorSetup, including beside a RealmSetup.</summary>
        Anchor
    }
}
