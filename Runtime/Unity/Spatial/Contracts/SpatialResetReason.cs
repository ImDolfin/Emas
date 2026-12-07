namespace Emas
{
    /// <summary>Identifies the processing state that a spatial source must restart.</summary>
    public enum SpatialResetReason
    {
        /// <summary>The SDK clock restarted; reset timestamp ordering and processing history.</summary>
        Clock,

        /// <summary>The input coordinate basis changed; restart affected processing history.</summary>
        InputBasis,

        /// <summary>The input teleported; restart presentation while retaining accepted data.</summary>
        Presentation
    }
}
