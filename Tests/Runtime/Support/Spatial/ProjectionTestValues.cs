using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Reads copied public projection state for consumer assertions.</summary>
    internal static class ProjectionTestValues
    {
        /// <summary>Gets sampled source state, or configured manual values when no source has resolved.</summary>
        /// <param name="realm">The tracking owner whose update captured the state.</param>
        /// <param name="frame">The frame, or null to use the realm reference.</param>
        /// <returns>The copied sampled source.</returns>
        internal static SpatialSource Source(Realm realm, ReferenceFrame frame = null)
        {
            frame = frame ?? realm.ReferenceFrame;
            if (frame == null)
            {
                return default(SpatialSource);
            }
            ProjectionContext context;
            if (frame.Source != null && SpatialSetup.For(realm).TryGetFrameContext(frame, out context))
            {
                return context.Source;
            }
            return new SpatialSource(frame.HasPosition ? frame.Position : (Double3?)null, frame.Rotation,
                new SpatialInputContext(SpatialInputBasis.Shared, frame.Space, frame.Coordinates),
                rotationSpace: frame.RotationSpace, isAvailable: frame.Source == null && frame.HasPosition);
        }

        /// <summary>Gets a completed projection accepting the captured source's coordinate convention.</summary>
        /// <param name="realm">The tracking owner whose update captured the state.</param>
        /// <param name="frame">The frame, or null to use the realm reference.</param>
        /// <returns>A copied source-coordinate projection.</returns>
        internal static LocalProjection Local(Realm realm, ReferenceFrame frame = null)
        {
            frame = frame ?? realm.ReferenceFrame;
            ProjectionContext context;
            if (SpatialSetup.For(realm).TryGetFrameContext(frame, out context))
            {
                return InSourceCoordinates(frame, context);
            }

            return frame != null && frame.Source == null ? Manual(frame)
                : new LocalProjection(false, default(Double3), Vector3.zero, Quaternion.identity,
                    frame != null ? frame.Coordinates : CoordinateSystem.Unity, null);
        }

        /// <summary>Captures a manually configured frame through the standalone public runtime.</summary>
        /// <param name="frame">The manual frame definition.</param>
        /// <returns>A copied source-coordinate projection.</returns>
        internal static LocalProjection Manual(ReferenceFrame frame)
        {
            using (SpatialRuntime runtime = new SpatialRuntime())
            {
                FrameRegistration registration = runtime.RegisterFrame(frame, SpatialInputBasis.Shared);
                runtime.Update();
                return registration.Context.HasValue ? InSourceCoordinates(frame, registration.Context.Value)
                    : new LocalProjection(false, default(Double3), frame.UnityPosition, Quaternion.identity,
                        frame.Coordinates, frame.MaxDistance, frame.Space);
            }
        }

        private static LocalProjection InSourceCoordinates(ReferenceFrame frame, ProjectionContext context)
        {
            // The runtime's local context accepts canonical coordinates; these assertions use raw source axes.
            return new LocalProjection(context.Local.HasPosition, context.Source.Position, frame.UnityPosition,
                context.Local.ToUnityRotation(Quaternion.identity), context.Source.Context.Coordinates,
                frame.MaxDistance, frame.Space);
        }
    }
}
