using UnityEngine;

namespace Emas
{
    /// <summary>Copies converted raw channel values, validity and presentation status to the main thread.</summary>
    internal readonly struct SpatialObservation
    {
        /// <summary>Gets the independently retained raw position, even if its context became incompatible.</summary>
        internal readonly Double3? Position;
        /// <summary>Gets the independently retained raw rotation, even if its context became incompatible.</summary>
        internal readonly Quaternion? Rotation;
        /// <summary>Gets the representation of the retained raw rotation.</summary>
        internal readonly RotationSpace RotationSpace;
        /// <summary>Gets the accepted position timestamp.</summary>
        internal readonly Timestamp? PositionTime;
        /// <summary>Gets the accepted rotation timestamp.</summary>
        internal readonly Timestamp? RotationTime;
        /// <summary>Gets the raw supplied velocity.</summary>
        internal readonly Double3? Velocity;
        /// <summary>Gets the raw supplied acceleration.</summary>
        internal readonly Double3? Acceleration;
        /// <summary>Gets the raw supplied angular velocity.</summary>
        internal readonly Double3? AngularVelocity;
        /// <summary>Gets the raw source available to passive composition.</summary>
        internal readonly SpatialSource Source;
        /// <summary>Gets whether presentation bypassed processing.</summary>
        internal readonly bool IsDirect;
        /// <summary>Gets whether a position was prepared for presentation.</summary>
        internal readonly bool HasPreparedPosition;

        /// <summary>Copies state without retaining any mutable cache.</summary>
        /// <param name="state">The current owner of the source state.</param>
        internal SpatialObservation(SpatialProcessingState state)
        {
            Position = state.HasPosition ? state.Position : (Double3?)null;
            Rotation = state.HasRotation ? state.Rotation : (Quaternion?)null;
            RotationSpace = state.RotationSpace;
            PositionTime = state.PositionTime;
            RotationTime = state.RotationTime;
            Velocity = state.HasVelocity ? state.Velocity : (Double3?)null;
            Acceleration = state.HasAcceleration ? state.Acceleration : (Double3?)null;
            AngularVelocity = state.HasAngularVelocity ? state.AngularVelocity : (Double3?)null;
            Source = state.CaptureSource(0, false);
            IsDirect = state.IsDirect;
            HasPreparedPosition = state.HasPreparedPosition;
        }
    }
}
