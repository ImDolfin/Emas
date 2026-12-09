using UnityEngine;

namespace Emas
{
    /// <summary>Copies mutable frame configuration before source callbacks run.</summary>
    internal readonly struct FrameSnapshot
    {
        /// <summary>Gets the configured manual origin.</summary>
        internal SpatialSource Manual
        {
            get;
        }
        /// <summary>Gets the local input axes.</summary>
        internal CoordinateSystem Coordinates
        {
            get;
        }
        /// <summary>Gets the local placement position.</summary>
        internal Vector3 Position
        {
            get;
        }
        /// <summary>Gets the local placement rotation.</summary>
        internal Quaternion Rotation
        {
            get;
        }
        /// <summary>Gets whether source orientation participates in the frame.</summary>
        internal bool FollowRotation
        {
            get;
        }
        /// <summary>Gets the optional local visibility radius.</summary>
        internal double? MaxDistance
        {
            get;
        }

        /// <summary>Copies the definition's current settings.</summary>
        /// <param name="frame">The frame definition.</param>
        internal FrameSnapshot(ReferenceFrame frame)
        {
            Manual = frame.ManualSource;
            Coordinates = frame.Coordinates;
            Position = frame.UnityPosition;
            Rotation = frame.UnityRotation;
            FollowRotation = frame.FollowRotation;
            MaxDistance = frame.MaxDistance;
        }

        /// <summary>Compares the values that determine the frame's projection.</summary>
        /// <param name="other">The other capture.</param>
        /// <returns>True when both captures have the same settings.</returns>
        internal bool HasSameSettings(FrameSnapshot other)
        {
            return Manual.HasPosition == other.Manual.HasPosition && Manual.Position == other.Manual.Position
                && Manual.Context.Space == other.Manual.Context.Space && Manual.Rotation.Equals(other.Manual.Rotation)
                && Manual.RotationSpace == other.Manual.RotationSpace
                && System.Nullable.Equals(Manual.EarthCenteredBodyAxes, other.Manual.EarthCenteredBodyAxes)
                && Coordinates.Equals(other.Coordinates) && Position.Equals(other.Position) && Rotation.Equals(other.Rotation)
                && FollowRotation == other.FollowRotation && MaxDistance == other.MaxDistance;
        }
    }
}
