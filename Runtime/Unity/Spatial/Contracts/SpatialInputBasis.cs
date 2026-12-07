namespace Emas
{
    /// <summary>Identifies how an input pose relates to its registered frame.</summary>
    public enum SpatialInputBasis
    {
        /// <summary>The pose uses the shared Cartesian or Earth-centered source basis.</summary>
        Shared,

        /// <summary>The pose is already a local offset inside its registered frame.</summary>
        FrameLocal
    }
}
