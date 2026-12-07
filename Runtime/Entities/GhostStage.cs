namespace Emas
{
    /// <summary>Identifies the tracked lifecycle stage of a Ghost root.</summary>
    public enum GhostStage
    {
        /// <summary>The component has not been registered with a realm.</summary>
        Untracked,

        /// <summary>Identity and authored components are ready; initialized data is not yet available.</summary>
        Prepared,

        /// <summary>Initialized source data is available, independently of views or spatial visibility.</summary>
        Available,

        /// <summary>Source data is unavailable while the root is retained or completing removal.</summary>
        Unavailable,

        /// <summary>The tracked lifetime has permanently ended.</summary>
        Removed
    }
}
