using System;
using UnityEngine;

namespace Emas
{
    /// <summary>Writes a framed scene group without exposing its Anchor to conversion.</summary>
    internal sealed class TrackingGroupOutput : ISpatialOutput
    {
        private readonly Anchor _anchor;
        private readonly FrameRegistration _registration;

        /// <summary>Gets the actual group scene depth.</summary>
        public int SceneDepth => TrackingSpatialOutput.Depth(_anchor.Transform);
        /// <summary>Gets no entity attachment for a frame group.</summary>
        public ISpatialSource AttachmentParent => null;
        /// <summary>Gets no scene attachment fallback for a frame group.</summary>
        /// <value>Null because frame groups resolve their own origin.</value>
        public Pose? AttachmentWorldPose => null;
        /// <summary>Gets the zero attachment offset.</summary>
        public Double3 AttachmentPosition => default(Double3);
        /// <summary>Gets the identity attachment attitude.</summary>
        public Quaternion AttachmentRotation => Quaternion.identity;

        /// <summary>Creates an output adapter for a local frame group.</summary>
        /// <param name="anchor">The scene group owner.</param>
        /// <param name="registration">The generation-specific frame registration.</param>
        internal TrackingGroupOutput(Anchor anchor, FrameRegistration registration)
        {
            _anchor = anchor;
            _registration = registration;
        }

        /// <summary>Checks that this group still owns its frame registration.</summary>
        /// <param name="sourceVersion">The frame registration identity.</param>
        /// <returns>True for the live matching registration and scene object.</returns>
        public bool IsCurrent(long sourceVersion)
        {
            return _registration.IsActive && _registration.Id == sourceVersion && _anchor.Transform != null
                && ReferenceEquals(_anchor.ReferenceFrame, _registration.Frame);
        }

        /// <summary>Writes the group's completed world pose without affecting tracking activity.</summary>
        /// <param name="result">The composed group pose.</param>
        public void Apply(SpatialResult result)
        {
            Vector3 position;
            if (result.Visible && result.HasPosition && SpatialMath.TryToVector3(result.Position, out position))
            {
                _anchor.Transform.SetPositionAndRotation(position, result.Rotation);
            }
        }

        /// <summary>Keeps group activity independent of presentation visibility.</summary>
        /// <param name="visible">The unused presentation flag.</param>
        public void RefreshVisibility(bool visible)
        {
        }

        /// <summary>Reports a group output failure without removing detector identities.</summary>
        /// <param name="error">The original error.</param>
        /// <param name="operation">The failed operation.</param>
        public void ProcessingFailed(Exception error, string operation)
        {
            PresenceDetector.LogError(error, operation);
        }
    }
}
