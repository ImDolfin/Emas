using System;
using UnityEngine;

namespace Emas
{
    /// <summary>Writes composed values through the owning tracking callback boundary.</summary>
    internal sealed class TrackingSpatialOutput : ISpatialOutput
    {
        private const string ApplyOutputOperation = "Apply spatial output";
        private const string RefreshVisibilityOperation = "Refresh spatial visibility";

        private readonly TrackedRoot.Callback<SpatialResult, bool> _apply;
        private readonly TrackedRoot.Callback<bool, bool> _refreshVisibility;
        private readonly TrackedRoot _root;
        private readonly Spatial _spatial;
        private readonly Func<Key, ISpatialSource> _resolve;
        private readonly Func<Key, Pose?> _sceneParent;

        /// <summary>Gets the actual scene ancestor count.</summary>
        public int SceneDepth => Depth(_spatial != null ? _spatial.transform : null);
        /// <summary>Gets the tracked attachment source when configured.</summary>
        public ISpatialSource AttachmentParent => _spatial != null && _spatial.AttachedTo.HasValue
            ? _resolve(_spatial.AttachedTo.Value) : null;
        /// <summary>Gets a current unprocessed parent's existing scene pose.</summary>
        /// <value>A copied world pose, or null for missing or spatially processed parents.</value>
        public Pose? AttachmentWorldPose => _spatial != null && _spatial.AttachedTo.HasValue
            ? _sceneParent(_spatial.AttachedTo.Value) : null;
        /// <summary>Gets the retained local attachment translation.</summary>
        public Double3 AttachmentPosition => _spatial != null ? _spatial.AttachmentPosition : default(Double3);
        /// <summary>Gets the retained local attachment rotation.</summary>
        public Quaternion AttachmentRotation => _spatial != null ? _spatial.AttachmentRotation : Quaternion.identity;

        /// <summary>Creates a guarded output adapter for a root.</summary>
        /// <param name="root">The locally owned tracking entry.</param>
        /// <param name="spatial">The authored spatial component.</param>
        /// <param name="resolve">The local attachment identity resolver.</param>
        /// <param name="sceneParent">
        /// Resolves current parents without enabled spatial processing into copied world poses.
        /// </param>
        internal TrackingSpatialOutput(
            TrackedRoot root, Spatial spatial, Func<Key, ISpatialSource> resolve, Func<Key, Pose?> sceneParent)
        {
            _root = root;
            _spatial = spatial;
            _resolve = resolve;
            _sceneParent = sceneParent;
            _apply = Apply;
            _refreshVisibility = RefreshVisibility;
        }

        /// <summary>Checks that the sampled source still owns this output.</summary>
        /// <param name="sourceVersion">The sampled ownership revision.</param>
        /// <returns>True while the same root and source remain current.</returns>
        public bool IsCurrent(long sourceVersion)
        {
            return _spatial != null && _root.IsCurrent && _root.Version == sourceVersion;
        }

        /// <summary>Writes one final world pose after ancestor transforms.</summary>
        /// <param name="result">The fully composed value.</param>
        public void Apply(SpatialResult result)
        {
            bool ignored;
            _root.TryInvoke(result, _apply, out ignored, ApplyOutputOperation);
        }

        /// <summary>Suppresses newly activated view components without writing the pose again.</summary>
        /// <param name="visible">The completed pose's presentation validity.</param>
        public void RefreshVisibility(bool visible)
        {
            if (_spatial == null)
            {
                return;
            }
            bool ignored;
            _root.TryInvoke(visible, _refreshVisibility, out ignored, RefreshVisibilityOperation);
        }

        /// <summary>Reports a callback failure to tracking without stopping healthy siblings.</summary>
        /// <param name="error">The original error.</param>
        /// <param name="operation">The failed operation.</param>
        public void ProcessingFailed(Exception error, string operation)
        {
            _root.Fail(error, operation);
        }

        /// <summary>Counts actual Unity ancestors for ordered world writes.</summary>
        /// <param name="transform">The output transform.</param>
        /// <returns>The current ancestor count, or zero for a missing object.</returns>
        internal static int Depth(Transform transform)
        {
            int depth = 0;
            while (transform != null)
            {
                depth++;
                transform = transform.parent;
            }
            return depth;
        }

        private bool Apply(Ghost root, in SpatialResult result)
        {
            _spatial.ApplyComposed(result);
            _root.SetPresentationVisible(!_spatial.enabled || _spatial.IsInRange);
            return true;
        }

        private bool RefreshVisibility(Ghost root, in bool visible)
        {
            _spatial.SetInRange(!_spatial.enabled || visible);
            return true;
        }
    }
}
