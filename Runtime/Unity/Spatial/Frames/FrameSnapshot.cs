using UnityEngine;

namespace Emas
{
    /// <summary>Copies mutable frame configuration before source callbacks run.</summary>
    internal readonly struct FrameSnapshot
    {
        /// <summary>Gets the selected source port.</summary>
        internal ISpatialSource Source
        {
            get;
        }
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
            Source = frame.Source;
            Manual = frame.ManualSource;
            Coordinates = frame.Coordinates;
            Position = frame.UnityPosition;
            Rotation = frame.UnityRotation;
            FollowRotation = frame.FollowRotation;
            MaxDistance = frame.MaxDistance;
        }
    }
}
