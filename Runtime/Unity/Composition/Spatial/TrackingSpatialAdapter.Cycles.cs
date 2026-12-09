using System;
using System.Collections.Generic;

namespace Emas
{
    /// <summary>Publishes reference-first entity packets within one frame computation cycle.</summary>
    internal sealed partial class TrackingSpatialAdapter
    {
        private readonly struct UnavailableDependency
        {
            private readonly TrackedRoot _root;
            private readonly long _version;
            private readonly Key _key;
            private readonly Ghost _ghost;

            /// <summary>Gets the unavailable source identity used by the cycle.</summary>
            internal long Id
            {
                get;
            }

            /// <summary>Captures a source that became unavailable before publication.</summary>
            /// <param name="root">The unavailable tracking record.</param>
            /// <param name="id">Its immutable cycle source identity.</param>
            internal UnavailableDependency(TrackedRoot root, long id)
            {
                _root = root;
                _version = root.Version;
                _ghost = root.Root;
                _key = _ghost.Key;
                Id = id;
            }

            /// <summary>Checks that unavailable ownership was neither recovered nor replaced.</summary>
            /// <param name="realm">The live tracking owner.</param>
            /// <returns>True while the captured record remains unavailable with no replacement.</returns>
            internal bool IsCurrent(Realm realm)
            {
                if (_root.IsCurrent || _root.Version != _version || !ReferenceEquals(_root.Root, _ghost))
                {
                    return false;
                }
                return !realm.TryGetTrackedRoot(_key, out TrackedRoot live) || live.RefersTo(_root);
            }
        }

        private readonly Dictionary<Key, int> _producerSlots = new Dictionary<Key, int>();
        private readonly Dictionary<Key, UnavailableDependency> _unavailableSources =
            new Dictionary<Key, UnavailableDependency>();
        private readonly Dictionary<long, UnavailableDependency> _unavailableEntities =
            new Dictionary<long, UnavailableDependency>();
        private readonly List<TrackedRoot> _cycleRoots = new List<TrackedRoot>();
        private SpatialWork _producerWork;
        private bool _producerStarted;
        private long _lastSubmittedSequence;

        /// <summary>Copies owned frame and clock identities in their required update order.</summary>
        /// <param name="destination">Receives the primary reference first, followed by other frame dependencies.</param>
        internal void CopyPriorityKeys(List<Key> destination)
        {
            destination.Clear();
            AddPriority(_realm.ReferenceFrame?.Source, destination);
            AddPriority(Runtime.Timing.ClockReference, destination);
            _realm.CopyAnchors(_anchorSnapshot);
            foreach (Anchor anchor in _anchorSnapshot)
            {
                AddPriority(anchor.ReferenceFrame?.Source, destination);
            }
            _anchorSnapshot.Clear();
        }

        private void AddPriority(ISpatialSource source, List<Key> destination)
        {
            if (source is SourcePort port && port.IsOwnedBy(this) && !destination.Contains(port.Key))
            {
                destination.Add(port.Key);
            }
        }

        private void BeginEntityCycle(IReadOnlyList<TrackedRoot> roots)
        {
            SpatialWork work = _worker.Acquire();
            _producerWork = work;
            _producerStarted = false;
            _producerSlots.Clear();
            _unavailableSources.Clear();
            _unavailableEntities.Clear();
            _cycleRoots.Clear();
            _cycleRoots.AddRange(roots);
            _capturedSources.Clear();
            _capturedEntries.Clear();
            foreach (TrackedRoot root in roots)
            {
                if (root.Root == null || !_entries.TryGetValue(root.Root.Key, out Entry entry)
                    || !entry.Root.IsCurrent || entry.Spatial == null)
                {
                    continue;
                }
                _producerSlots.Add(root.Root.Key, work.EntityCount);
                SpatialWork.Entity entity = work.AddEntity();
                entity.Id = SourceNumber(Source(root.Root.Key));
                entity.Lifetime = entry.Lifetime;
                entity.Version = entry.Root.Version;
                _capturedEntries.Add(entity.Id, entry);
                ISpatialSource parent = entry.Output.AttachmentParent;
                if (parent != null)
                {
                    SourceNumber(parent);
                }
            }
            CaptureGroups(work);
            ISpatialSource reference = _realm.ReferenceFrame?.Source;
            work.ReferenceId = reference != null ? SourceNumber(reference) : 0;
            work.Graph = Runtime.CaptureGraph(_sourceNumber);
            work.RequiresMainThread = work.Graph.RequiresMainThread;
            _currentGraph = work.Graph;
            CaptureExternalSources(work);
        }

        private void PublishEntity(TrackedRoot root)
        {
            SpatialWork work = _producerWork;
            if (work == null || root.Root == null || !_producerSlots.TryGetValue(root.Root.Key, out int index))
            {
                return;
            }
            if (index < work.PublishedCount)
            {
                throw new InvalidOperationException("Spatial entities must publish in cycle order.");
            }
            while (work.PublishedCount < index)
            {
                MarkSkipped(work.Entities[work.PublishedCount]);
                StartEntityCycle(work);
                _worker.PublishEntity(work);
            }
            SpatialWork.Entity entity = work.Entities[index];
            Entry entry = _capturedEntries[entity.Id];
            entity.Skipped = !CaptureEntityBody(entry, entity);
            if (entity.Skipped)
            {
                MarkSkipped(entity);
            }
            if (_disposed)
            {
                return;
            }
            StartEntityCycle(work);
            _processing = true;
            try
            {
                _worker.PublishEntity(work);
            }
            finally
            {
                _processing = false;
            }
        }

        private bool CaptureEntityBody(Entry entry, SpatialWork.Entity entity)
        {
            if (!entry.Root.IsCurrent || entry.Root.Version != entity.Version || entry.Spatial == null)
            {
                return false;
            }
            entity.Depth = entry.Output.SceneDepth;
            ISpatialSource parent = entry.Output.AttachmentParent;
            if (parent != null && !_capturedSources.Contains(parent))
            {
                // A new dependency needs a fresh immutable graph in the next cycle.
                return false;
            }
            entity.ParentId = parent != null ? SourceNumberForCycle(parent) : 0;
            entity.SceneParent = entry.Output.AttachmentWorldPose;
            entity.AttachmentPosition = entry.Output.AttachmentPosition;
            entity.AttachmentRotation = entry.Output.AttachmentRotation;
            if (!entry.Root.TryInvoke((entry.Spatial, entity.Input, entity.Version), _copyInput,
                out bool ignored, ConfigureInputOperation))
            {
                return false;
            }
            entity.ControlRevision = entity.Input.ControlRevision;
            entry.ControlRevision = entity.ControlRevision;
            return true;
        }

        private void StartEntityCycle(SpatialWork work)
        {
            if (_producerStarted)
            {
                return;
            }
            work.ElapsedTime = _timeSource.ElapsedTime;
            work.UtcTime = _timeSource.UtcTime;
            _producerStarted = true;
            _worker.Begin(work);
        }

        private void SealEntityCycle()
        {
            SpatialWork work = _producerWork;
            if (work == null)
            {
                return;
            }
            if (!_disposed)
            {
                for (int index = work.PublishedCount; index < work.EntityCount; index++)
                {
                    MarkSkipped(work.Entities[index]);
                }
                StartEntityCycle(work);
            }
            _producerWork = null;
            _producerSlots.Clear();
            _cycleRoots.Clear();
            if (!_producerStarted)
            {
                _worker.Return(work);
                return;
            }
            _lastSubmittedSequence = work.Sequence;
            _processing = true;
            try
            {
                _worker.Seal(work);
            }
            finally
            {
                _processing = false;
            }
        }

        private void MarkSkipped(SpatialWork.Entity entity)
        {
            entity.Skipped = true;
            Entry entry = _capturedEntries[entity.Id];
            if (entry.Root.IsCurrent)
            {
                return;
            }
            UnavailableDependency unavailable = new UnavailableDependency(entry.Root, entity.Id);
            _unavailableEntities[entity.Id] = unavailable;
            Ghost root = entry.Root.Root;
            if (!ReferenceEquals(root, null))
            {
                _unavailableSources[root.Key] = unavailable;
            }
        }

        private long SourceNumberForCycle(ISpatialSource source)
        {
            if (source is SourcePort port && port.IsOwnedBy(this)
                && _unavailableSources.TryGetValue(port.Key, out UnavailableDependency unavailable)
                && unavailable.IsCurrent(_realm))
            {
                return unavailable.Id;
            }
            return SourceNumber(source);
        }
    }
}
