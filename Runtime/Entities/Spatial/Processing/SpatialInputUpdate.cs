using UnityEngine;

namespace Emas
{
    /// <summary>Stores an immutable raw observation or processing control by revision.</summary>
    internal readonly struct SpatialInputUpdate
    {
        /// <summary>Identifies an independently retained channel or control.</summary>
        internal enum Channel
        {
            /// <summary>Automatic source context.</summary>
            Context,
            /// <summary>Explicitly reinterpreted source context.</summary>
            ExplicitContext,
            /// <summary>Position.</summary>
            Position,
            /// <summary>Orientation.</summary>
            Rotation,
            /// <summary>Linear velocity.</summary>
            Velocity,
            /// <summary>Linear acceleration.</summary>
            Acceleration,
            /// <summary>Angular velocity.</summary>
            AngularVelocity,
            /// <summary>Linear velocity clear.</summary>
            ClearVelocity,
            /// <summary>Linear acceleration clear.</summary>
            ClearAcceleration,
            /// <summary>Angular velocity clear.</summary>
            ClearAngularVelocity,
            /// <summary>Playback and presentation reset.</summary>
            ResetPresentation,
            /// <summary>Prediction and estimation reset.</summary>
            ResetPrediction,
            /// <summary>Live settings transition reset.</summary>
            ResetTuning,
            /// <summary>SDK timestamp ordering reset.</summary>
            ResetClock,
            /// <summary>Number of retained channels and controls.</summary>
            Count
        }

        /// <summary>Identifies the representation passed by the source.</summary>
        internal enum Representation
        {
            /// <summary>A Cartesian vector or source-axis quaternion.</summary>
            Source,
            /// <summary>Earth-centered values.</summary>
            EarthCentered,
            /// <summary>WGS84 position, tangent vector or geographic Euler angles.</summary>
            Geographic,
            /// <summary>Body angular rates.</summary>
            Body
        }

        /// <summary>Gets the updated channel.</summary>
        internal readonly Channel Kind;
        /// <summary>Gets the input representation.</summary>
        internal readonly Representation Form;
        /// <summary>Gets the Cartesian/ECEF vector, tangent vector or geographic Euler angles.</summary>
        internal readonly Double3 Vector;
        /// <summary>Gets the geographic position or tangent origin.</summary>
        internal readonly GeoPosition Geographic;
        /// <summary>Gets the raw attitude quaternion.</summary>
        internal readonly Quaternion Rotation;
        /// <summary>Gets the source body axes for the applicable attitude or rate.</summary>
        internal readonly CoordinateSystem Axes;
        /// <summary>Gets the optional SDK timestamp.</summary>
        internal readonly Timestamp? Time;
        /// <summary>Gets the receipt time relative to the original provider origin.</summary>
        internal readonly double ReceivedTime;
        /// <summary>Gets the source-wide order of this update.</summary>
        internal readonly long Revision;
        /// <summary>Gets the supplied context for a basis control.</summary>
        internal readonly SpatialInputContext Context;
        /// <summary>Gets the revision of the context active when a raw observation arrived.</summary>
        internal readonly long ContextRevision;
        /// <summary>Gets whether that context explicitly reinterpreted retained observations.</summary>
        internal readonly bool ReinterpretContext;
        /// <summary>Gets the latest clock reset before this raw observation.</summary>
        internal readonly long ClockRevision;
        /// <summary>Gets that reset's receipt time relative to the original provider origin.</summary>
        internal readonly double ClockReceivedTime;
        /// <summary>Gets the effective reference space at receipt.</summary>
        internal readonly ReferenceSpace InputSpace;
        /// <summary>Gets whether this position entered a different compatible space.</summary>
        internal readonly bool PositionSpaceChanged;

        /// <summary>Captures an observation or control with its original representation.</summary>
        /// <param name="kind">The retained channel or control.</param>
        /// <param name="revision">Its source-wide capture order.</param>
        /// <param name="receivedTime">Receipt seconds relative to the original provider origin.</param>
        /// <param name="form">The input representation.</param>
        /// <param name="time">The optional SDK sample time.</param>
        /// <param name="vector">The raw vector or geographic Euler angles.</param>
        /// <param name="geographic">The raw position or tangent origin.</param>
        /// <param name="rotation">The raw attitude.</param>
        /// <param name="axes">The input body axes.</param>
        /// <param name="context">The context active at capture.</param>
        /// <param name="contextRevision">The active context's revision.</param>
        /// <param name="reinterpretContext">Whether that context reinterprets retained input.</param>
        /// <param name="clockRevision">The preceding clock reset's revision.</param>
        /// <param name="clockReceivedTime">That reset's receipt seconds.</param>
        /// <param name="inputSpace">The effective space of this channel at capture.</param>
        /// <param name="positionSpaceChanged">Whether this position invalidates incompatible channels and history.</param>
        internal SpatialInputUpdate(Channel kind, long revision, double receivedTime,
            Representation form = Representation.Source, Timestamp? time = null, Double3 vector = default(Double3),
            GeoPosition geographic = default(GeoPosition), Quaternion rotation = default(Quaternion),
            CoordinateSystem axes = default(CoordinateSystem), SpatialInputContext context = default(SpatialInputContext),
            long contextRevision = 0, bool reinterpretContext = false, long clockRevision = 0, double clockReceivedTime = 0,
            ReferenceSpace inputSpace = ReferenceSpace.Cartesian, bool positionSpaceChanged = false)
        {
            Kind = kind;
            Revision = revision;
            ReceivedTime = receivedTime;
            Form = form;
            Time = time;
            Vector = vector;
            Geographic = geographic;
            Rotation = rotation;
            Axes = axes;
            Context = context;
            ContextRevision = contextRevision;
            ReinterpretContext = reinterpretContext;
            ClockRevision = clockRevision;
            ClockReceivedTime = clockReceivedTime;
            InputSpace = inputSpace;
            PositionSpaceChanged = positionSpaceChanged;
        }
    }
}
