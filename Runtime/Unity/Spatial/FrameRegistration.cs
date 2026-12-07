using System;

namespace Emas
{
    /// <summary>Owns one active registration without exposing its spatial manager.</summary>
    public sealed class FrameRegistration : IDisposable
    {
        private readonly SpatialRuntime _runtime;
        private readonly SpatialManager _manager;

        /// <summary>Gets the registration identity.</summary>
        /// <value>A positive identity that changes when a frame is registered again.</value>
        public long Id => _manager.Id;

        /// <summary>Gets the registered definition.</summary>
        /// <value>The mutable source and projection configuration.</value>
        public ReferenceFrame Frame => _manager.Frame;

        /// <summary>Gets how registered inputs relate to this frame.</summary>
        /// <value>Shared source positions or already-local group offsets.</value>
        public SpatialInputBasis InputBasis => _manager.InputBasis;

        /// <summary>Gets the last completed local projection context.</summary>
        /// <value>A snapshot, or null until a usable origin exists.</value>
        public ProjectionContext? Context => _manager.Context;

        /// <summary>Gets whether the configured source was available in the last pass.</summary>
        /// <value>False during source loss even when a previous valid origin is retained.</value>
        public bool IsAvailable => _manager.Active && _manager.IsAvailable;

        /// <summary>Gets whether this registration still owns its manager.</summary>
        /// <value>False after disposal or runtime shutdown.</value>
        public bool IsActive => _manager.Active;

        /// <summary>Gets the owned manager for local runtime wiring.</summary>
        /// <value>The private graph node represented by this handle.</value>
        internal SpatialManager Manager => _manager;

        /// <summary>Gets the runtime that owns this registration identity.</summary>
        /// <value>The owning runtime, including while registration awaits a pass boundary.</value>
        internal SpatialRuntime Owner => _runtime;

        /// <summary>Creates a generation-specific registration handle.</summary>
        /// <param name="runtime">The owning runtime.</param>
        /// <param name="manager">The newly registered manager.</param>
        internal FrameRegistration(SpatialRuntime runtime, SpatialManager manager)
        {
            _runtime = runtime;
            _manager = manager;
        }

        /// <summary>Disconnects this registration at the next update boundary.</summary>
        /// <remarks>Repeated disposal is safe and cannot disconnect a replacement registration.</remarks>
        public void Dispose()
        {
            _runtime.Unregister(_manager);
        }
    }
}
