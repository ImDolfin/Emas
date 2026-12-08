using UnityEngine;

namespace Emas
{
    /// <summary>Copies one fully composed world pose before final Unity writes.</summary>
    internal readonly struct SpatialResult
    {
        /// <summary>Gets the desired world translation.</summary>
        /// <value>Double-precision Unity-space coordinates.</value>
        internal Double3 Position { get; }

        /// <summary>Gets the desired world attitude.</summary>
        /// <value>The composed normalized quaternion.</value>
        internal Quaternion Rotation { get; }

        /// <summary>Gets whether a position channel exists.</summary>
        /// <value>True when the source supplies a position.</value>
        internal bool HasPosition { get; }

        /// <summary>Gets whether orientation should be written.</summary>
        /// <value>False preserves the existing scene orientation.</value>
        internal bool HasRotation { get; }

        /// <summary>Gets whether presentation is permitted.</summary>
        /// <value>False for missing sources, invalid bases, cycles or out-of-range poses.</value>
        internal bool Visible { get; }

        /// <summary>Gets whether the buffered observation satisfies the current projection and range.</summary>
        /// <value>False resets processing whose accepted input cannot currently be presented.</value>
        internal bool ObservationVisible { get; }

        /// <summary>Gets the sampled ownership revision.</summary>
        /// <value>The revision checked again immediately before writing.</value>
        internal long SourceVersion { get; }

        /// <summary>Gets the composed raw-observation position.</summary>
        /// <value>The cached observed pose used by passive diagnostics.</value>
        internal Double3 ObservedPosition { get; }

        /// <summary>Gets the composed raw-observation orientation.</summary>
        /// <value>The passive observed attitude at the captured reference.</value>
        internal Quaternion ObservedRotation { get; }

        /// <summary>Creates a completed presentation result.</summary>
        /// <param name="position">The composed world position.</param>
        /// <param name="rotation">The composed world orientation.</param>
        /// <param name="hasPosition">Whether position is available.</param>
        /// <param name="hasRotation">Whether orientation is available.</param>
        /// <param name="visible">Whether the pose is presentable.</param>
        /// <param name="sourceVersion">The sampled ownership revision.</param>
        /// <param name="observedPosition">The separately composed raw observation.</param>
        /// <param name="observedRotation">The separately composed raw attitude, or the final attitude.</param>
        /// <param name="observationVisible">Whether the observation permits retaining presentation history.</param>
        internal SpatialResult(Double3 position, Quaternion rotation, bool hasPosition, bool hasRotation,
            bool visible, long sourceVersion, Double3 observedPosition, Quaternion? observedRotation = null, bool observationVisible = true)
        {
            Position = position;
            Rotation = rotation;
            HasPosition = hasPosition;
            HasRotation = hasRotation;
            Visible = visible;
            ObservationVisible = observationVisible;
            SourceVersion = sourceVersion;
            ObservedPosition = observedPosition;
            ObservedRotation = observedRotation ?? rotation;
        }
    }
}
