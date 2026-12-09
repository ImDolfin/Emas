namespace Emas
{
    /// <summary>Copies a completed pass's public timing and projection values.</summary>
    internal sealed class SpatialRuntimeSnapshot
    {
        private readonly SpatialManager.Completed[] _frames;

        /// <summary>Gets the evaluated graph revision.</summary>
        internal long Revision
        {
            get;
        }

        /// <summary>Gets the evaluated timeline reset revision.</summary>
        internal long ResetRevision
        {
            get;
        }

        /// <summary>Gets the completed clock tick.</summary>
        internal SpatialTick Tick
        {
            get;
        }

        /// <summary>Gets the requested source time.</summary>
        internal Timestamp? ProjectedTime
        {
            get;
        }

        /// <summary>Gets the calibrated packet age, if available.</summary>
        internal double? EstimatedPacketAge
        {
            get;
        }

        /// <summary>Gets the number of completed frames.</summary>
        internal int FrameCount => _frames.Length;

        /// <summary>Gets one completed frame's projection state.</summary>
        /// <param name="index">Its index in the snapshot.</param>
        internal SpatialManager.Completed this[int index] => _frames[index];

        /// <summary>Takes ownership of copied frame states and records the completed timing values.</summary>
        /// <param name="frames">The completed states, transferred to this snapshot.</param>
        /// <param name="revision">The evaluated graph revision.</param>
        /// <param name="resetRevision">The evaluated timeline reset revision.</param>
        /// <param name="tick">The completed clock tick.</param>
        /// <param name="projectedTime">The requested source time.</param>
        /// <param name="estimatedPacketAge">The calibrated packet age, if available.</param>
        internal SpatialRuntimeSnapshot(SpatialManager.Completed[] frames, long revision, long resetRevision,
            SpatialTick tick, Timestamp? projectedTime, double? estimatedPacketAge)
        {
            _frames = frames;
            Revision = revision;
            ResetRevision = resetRevision;
            Tick = tick;
            ProjectedTime = projectedTime;
            EstimatedPacketAge = estimatedPacketAge;
        }
    }
}
