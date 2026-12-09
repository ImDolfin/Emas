using System.Collections.Generic;

namespace Emas
{
    /// <summary>Stores one complete source snapshot and its captures since the previous snapshot.</summary>
    internal sealed class SpatialInputPacket
    {
        /// <summary>Gets or sets the tracking ownership version.</summary>
        internal long Version;
        /// <summary>Gets or sets the captured control and configuration revision.</summary>
        internal long ControlRevision;
        /// <summary>Gets or sets whether this snapshot has application callbacks.</summary>
        internal bool RequiresMainThread;
        /// <summary>Gets or sets whether the spatial component is enabled.</summary>
        internal bool Enabled;
        /// <summary>Gets or sets whether the source inherits an attachment pose.</summary>
        internal bool Attached;
        /// <summary>Gets or sets the declared context for frame registration.</summary>
        internal SpatialInputContext InputContext;
        /// <summary>Gets or sets the cumulative adjustment to receipt times.</summary>
        internal double ReceiptOffset;
        /// <summary>Gets or sets the explicit strategy identity revision.</summary>
        internal int StrategyRevision;
        /// <summary>Gets or sets the captured strategy configuration.</summary>
        internal SpatialStrategySettings Strategy;
        /// <summary>Gets or sets the active extrapolation limit in seconds.</summary>
        internal float MaximumExtrapolation;
        /// <summary>Gets the filters in Unity component order.</summary>
        internal readonly List<SpatialFilterSettings> Filters = new List<SpatialFilterSettings>();
        /// <summary>Gets the retained updates in capture order.</summary>
        internal readonly List<SpatialInputUpdate> Updates = new List<SpatialInputUpdate>();
    }
}
