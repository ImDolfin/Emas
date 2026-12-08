using System;
using UnityEngine;

namespace Emas
{
    /// <summary>Applies composed presentation results without exposing host state to conversion.</summary>
    internal interface ISpatialOutput
    {
        /// <summary>Gets the actual scene ancestor count.</summary>
        /// <value>The depth used to commit parent transforms before their descendants.</value>
        int SceneDepth
        {
            get;
        }

        /// <summary>Gets the resolved attachment parent source.</summary>
        /// <value>The parent's source port, or null for ordinary frame projection.</value>
        ISpatialSource AttachmentParent
        {
            get;
        }

        /// <summary>Gets an existing world pose for a parent without an enabled spatial source.</summary>
        /// <value>A copied scene pose, or null when the dependency is missing, inactive or spatially processed.</value>
        Pose? AttachmentWorldPose
        {
            get;
        }

        /// <summary>Gets the authored attachment offset.</summary>
        /// <value>Local Unity distance units, independent of source frame routing.</value>
        Double3 AttachmentPosition
        {
            get;
        }

        /// <summary>Gets the authored attachment attitude.</summary>
        /// <value>A local normalized quaternion.</value>
        Quaternion AttachmentRotation
        {
            get;
        }

        /// <summary>Checks that the sampled input still belongs to this output.</summary>
        /// <param name="sourceVersion">The sampled ownership revision.</param>
        /// <returns>True while the same output remains current.</returns>
        bool IsCurrent(long sourceVersion);

        /// <summary>Writes one completed pose and its presentation validity.</summary>
        /// <param name="result">The composed result using double-precision translation.</param>
        void Apply(SpatialResult result);

        /// <summary>Applies presentation validity to components created after the pose write.</summary>
        /// <param name="visible">The validity of the already completed pose.</param>
        void RefreshVisibility(bool visible);

        /// <summary>Reports a source processing failure through its owning callback boundary.</summary>
        /// <param name="error">The original error.</param>
        /// <param name="operation">The failed processing operation.</param>
        void ProcessingFailed(Exception error, string operation);
    }
}
