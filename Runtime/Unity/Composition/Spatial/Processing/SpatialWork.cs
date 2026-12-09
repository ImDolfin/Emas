using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace Emas
{
    /// <summary>Transfers one complete realm input and its exclusively owned completion buffers.</summary>
    internal sealed class SpatialWork
    {
        /// <summary>Retains one entity's input and completed values without a Unity object.</summary>
        internal sealed class Entity
        {
            /// <summary>Stores the stable spatial source identity.</summary>
            internal long Id;
            /// <summary>Stores the root component lifetime.</summary>
            internal long Lifetime;
            /// <summary>Stores the accepted source ownership revision.</summary>
            internal long Version;
            /// <summary>Stores whether the source lost ownership before publishing its input.</summary>
            internal bool Skipped;
            /// <summary>Stores captured reset and configuration state.</summary>
            internal long ControlRevision;
            /// <summary>Stores the scene ancestor count for ordered output.</summary>
            internal int Depth;
            /// <summary>Stores the tracked attachment source identity, or zero.</summary>
            internal long ParentId;
            /// <summary>Stores a copied world pose for an unprocessed attachment parent.</summary>
            internal Pose? SceneParent;
            /// <summary>Stores the local attachment translation.</summary>
            internal Double3 AttachmentPosition;
            /// <summary>Stores the local attachment attitude.</summary>
            internal Quaternion AttachmentRotation;
            /// <summary>Owns the full retained raw input and copied settings.</summary>
            internal readonly SpatialInputPacket Input = new SpatialInputPacket();
            /// <summary>Stores completed converted observations independently of presentation.</summary>
            internal SpatialObservation Observation;
            /// <summary>Stores the completed world presentation, if evaluated.</summary>
            internal SpatialResult? Result;
            /// <summary>Stores an isolated entity processing failure.</summary>
            internal Exception Error;
            /// <summary>Stores the operation that failed.</summary>
            internal string Operation;
        }

        /// <summary>Copies one scene group's output metadata and result.</summary>
        internal sealed class Group
        {
            /// <summary>Stores the frame registration identity.</summary>
            internal long Id;
            /// <summary>Stores the scene ancestor count.</summary>
            internal int Depth;
            /// <summary>Stores the completed world placement.</summary>
            internal SpatialResult? Result;
            /// <summary>Stores a group computation failure.</summary>
            internal Exception Error;
            /// <summary>Stores the failed operation.</summary>
            internal string Operation;
        }

        /// <summary>Describes a non-entity source used by the frame graph.</summary>
        internal sealed class External
        {
            /// <summary>Stores the stable source identity.</summary>
            internal long Id;
            /// <summary>Stores a main-thread-only application source, or null for a missing entity.</summary>
            internal ISpatialSource Source;
        }

        /// <summary>Stores the publication and computation sequence.</summary>
        internal long Sequence;
        /// <summary>Stores the primary reference source identity, or zero when absent.</summary>
        internal long ReferenceId;
        /// <summary>Stores main-thread elapsed time for this input.</summary>
        internal double ElapsedTime;
        /// <summary>Stores the matching main-thread UTC capture.</summary>
        internal Timestamp UtcTime;
        /// <summary>Stores complete graph and timing configuration.</summary>
        internal SpatialGraphSnapshot Graph;
        /// <summary>Stores whether this pass must invoke application code on the main thread.</summary>
        internal bool RequiresMainThread;
        /// <summary>Stores the number of active entity slots.</summary>
        internal int EntityCount;
        /// <summary>Stores the number of active frame group slots.</summary>
        internal int GroupCount;
        /// <summary>Stores the number of active external source slots.</summary>
        internal int ExternalCount;
        /// <summary>Owns reusable entity input and output slots.</summary>
        internal readonly List<Entity> Entities = new List<Entity>();
        /// <summary>Owns reusable group output slots.</summary>
        internal readonly List<Group> Groups = new List<Group>();
        /// <summary>Owns reusable main-thread source slots.</summary>
        internal readonly List<External> Externals = new List<External>();
        /// <summary>Stores completed frame and timing state.</summary>
        internal SpatialRuntimeSnapshot Completed;
        /// <summary>Stores an unexpected pass failure for main-thread reporting.</summary>
        internal Exception Error;

        private int _publishedCount;
        private int _sealed;

        /// <summary>Gets the contiguous entity bodies currently visible to the processor.</summary>
        internal int PublishedCount => Volatile.Read(ref _publishedCount);

        /// <summary>Gets whether the producer has released all remaining slots for this cycle.</summary>
        internal bool IsSealed => Volatile.Read(ref _sealed) != 0;

        /// <summary>Gets or sets whether to advance sampling as entity bodies arrive.</summary>
        internal bool IsIncremental
        {
            get; set;
        }

        /// <summary>Clears completion flags before the main thread fills this owned packet.</summary>
        internal void Begin()
        {
            EntityCount = 0;
            ReferenceId = 0;
            GroupCount = 0;
            ExternalCount = 0;
            RequiresMainThread = false;
            Completed = null;
            Error = null;
            _publishedCount = 0;
            _sealed = 0;
            IsIncremental = false;
        }

        /// <summary>Gets the next reusable entity input slot.</summary>
        /// <returns>A slot exclusively owned by this work packet.</returns>
        internal Entity AddEntity()
        {
            if (EntityCount == Entities.Count)
            {
                Entities.Add(new Entity());
            }
            Entity entity = Entities[EntityCount++];
            entity.Skipped = false;
            entity.Result = null;
            entity.Error = null;
            entity.Operation = null;
            return entity;
        }

        /// <summary>Releases one fully written entity body to the processor.</summary>
        internal void PublishEntity()
        {
            Volatile.Write(ref _publishedCount, _publishedCount + 1);
        }

        /// <summary>Releases the rest of the entity bodies and closes this cycle.</summary>
        /// <param name="skipRemaining">Whether remaining bodies were never populated by the producer.</param>
        internal void Seal(bool skipRemaining)
        {
            if (skipRemaining)
            {
                for (int index = _publishedCount; index < EntityCount; index++)
                {
                    Entities[index].Skipped = true;
                }
            }
            Volatile.Write(ref _publishedCount, EntityCount);
            Volatile.Write(ref _sealed, 1);
        }

        /// <summary>Gets the next reusable frame group slot.</summary>
        /// <returns>A slot exclusively owned by this work packet.</returns>
        internal Group AddGroup()
        {
            if (GroupCount == Groups.Count)
            {
                Groups.Add(new Group());
            }
            Group group = Groups[GroupCount++];
            group.Result = null;
            group.Error = null;
            group.Operation = null;
            return group;
        }

        /// <summary>Gets the next reusable external source slot.</summary>
        /// <returns>A slot exclusively owned by this work packet.</returns>
        internal External AddExternal()
        {
            if (ExternalCount == Externals.Count)
            {
                Externals.Add(new External());
            }
            External external = Externals[ExternalCount++];
            external.Source = null;
            return external;
        }

        /// <summary>Releases main-thread callback references before returning to the free pool.</summary>
        internal void Release()
        {
            foreach (Entity entity in Entities)
            {
                entity.Input.Filters.Clear();
                entity.Input.Updates.Clear();
                entity.Input.Strategy = default(SpatialStrategySettings);
                entity.Observation = default(SpatialObservation);
                entity.Error = null;
                entity.Operation = null;
            }
            for (int index = 0; index < Externals.Count; index++)
            {
                Externals[index].Source = null;
            }
            Graph = null;
            Completed = null;
        }
    }
}
