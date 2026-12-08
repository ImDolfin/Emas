namespace Emas
{
    /// <summary>Captures one frame's local projection and sampled source values.</summary>
    public readonly struct ProjectionContext
    {
        /// <summary>Gets the immutable conversion for this local stage.</summary>
        /// <value>The local projection without parent or tracking-host references.</value>
        public LocalProjection Local
        {
            get;
        }

        /// <summary>Gets the copied source establishing this stage in its parent basis.</summary>
        /// <value>Pose, input basis, time, validity and source revision.</value>
        public SpatialSource Source
        {
            get;
        }

        /// <summary>Creates a host-independent local context.</summary>
        /// <param name="local">The captured local conversion.</param>
        /// <param name="source">The sampled source descriptor.</param>
        public ProjectionContext(LocalProjection local, SpatialSource source)
        {
            Local = local;
            Source = source;
        }
    }
}
