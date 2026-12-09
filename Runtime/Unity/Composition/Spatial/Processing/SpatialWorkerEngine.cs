using System;
using System.Collections.Generic;
using UnityEngine;

namespace Emas
{
    /// <summary>Owns detached entity processing and a private spatial computation runtime.</summary>
    internal sealed class SpatialWorkerEngine : IDisposable
    {
        private sealed class CapturedTime : ITimeSource
        {
            /// <summary>Gets the main-thread elapsed capture.</summary>
            public double ElapsedTime
            {
                get; set;
            }
            /// <summary>Gets its matching UTC capture.</summary>
            public Timestamp UtcTime
            {
                get; set;
            }
        }

        private sealed class Source : ISpatialSource, ISpatialOutput
        {
            private readonly SpatialWorkerEngine _owner;
            private SpatialProcessingState _state;
            private IDisposable _registration;
            private SpatialWork.Entity _entity;
            private ISpatialSource _external;
            private long _lifetime;
            private long _version;
            private Exception _failure;
            private string _failureOperation;

            /// <summary>Gets the captured scene depth.</summary>
            public int SceneDepth => _entity != null ? _entity.Depth : 0;
            /// <summary>Gets the captured attachment dependency.</summary>
            public ISpatialSource AttachmentParent => _entity != null && _entity.ParentId != 0
                ? _owner.Resolve(_entity.ParentId) : null;
            /// <summary>Gets a copied unprocessed parent's world pose.</summary>
            public Pose? AttachmentWorldPose => _entity?.SceneParent;
            /// <summary>Gets the copied local attachment translation.</summary>
            public Double3 AttachmentPosition => _entity != null ? _entity.AttachmentPosition : default(Double3);
            /// <summary>Gets the copied local attachment rotation.</summary>
            public Quaternion AttachmentRotation => _entity != null ? _entity.AttachmentRotation : Quaternion.identity;
            /// <summary>Gets the current complete-membership marker.</summary>
            internal long Seen
            {
                get; private set;
            }

            /// <summary>Gets whether this source has published input or is known to be unavailable.</summary>
            internal bool IsReady { get; private set; } = true;

            /// <summary>Retains the exclusively owned computation engine.</summary>
            /// <param name="owner">The engine resolving numeric source identities.</param>
            internal Source(SpatialWorkerEngine owner)
            {
                _owner = owner;
            }

            /// <summary>Captures accepted converted values without advancing processing.</summary>
            /// <returns>The current observation or an unavailable value.</returns>
            public SpatialSource Observe()
            {
                if (_entity != null && (_entity.Error != null || _entity.Skipped))
                {
                    return default(SpatialSource);
                }
                return _entity != null ? _state.Observe(_version)
                    : _external != null ? _external.Observe() : default(SpatialSource);
            }

            /// <summary>Evaluates the captured entity at the shared target.</summary>
            /// <param name="evaluation">The computation runtime's coherent evaluation.</param>
            /// <returns>The processed source pose.</returns>
            public SpatialSource Sample(SpatialEvaluation evaluation)
            {
                if (_entity != null && (_entity.Error != null || _entity.Skipped))
                {
                    return default(SpatialSource);
                }
                return _entity != null ? _state.Sample(in evaluation, _version)
                    : _external != null ? _external.Sample(evaluation) : default(SpatialSource);
            }

            /// <summary>Resets exclusively owned state at a timeline boundary.</summary>
            /// <param name="reason">The requested reset.</param>
            public void Reset(SpatialResetReason reason)
            {
                if (_entity != null && !_entity.Skipped)
                {
                    _state.Reset(reason, _owner._time.ElapsedTime);
                }
                else
                {
                    _external?.Reset(reason);
                }
            }

            /// <summary>Checks the captured entity's source ownership revision.</summary>
            /// <param name="sourceVersion">The sampled revision.</param>
            /// <returns>True while the captured source remains selected.</returns>
            public bool IsCurrent(long sourceVersion)
            {
                return _entity != null && !_entity.Skipped && sourceVersion == _version;
            }

            /// <summary>Records a completed world pose without touching Unity objects.</summary>
            /// <param name="result">The composed pose.</param>
            public void Apply(SpatialResult result)
            {
                _entity.Result = result;
            }

            /// <summary>Keeps visibility changes in completed result values.</summary>
            /// <param name="visible">The unused separate visibility request.</param>
            public void RefreshVisibility(bool visible)
            {
            }

            /// <summary>Records an isolated failure for later main-thread delivery.</summary>
            /// <param name="error">The processing exception.</param>
            /// <param name="operation">The failed operation.</param>
            public void ProcessingFailed(Exception error, string operation)
            {
                _failure = _failure ?? error;
                _failureOperation = _failureOperation ?? operation;
                if (_entity != null)
                {
                    _entity.Error = _failure;
                    _entity.Operation = _failureOperation;
                }
            }

            /// <summary>Registers a source from header metadata before its input body is published.</summary>
            /// <param name="lifetime">The captured root lifetime.</param>
            /// <param name="version">The captured source ownership revision.</param>
            /// <param name="sequence">The membership revision.</param>
            internal void Prepare(long lifetime, long version, long sequence)
            {
                if (_state == null || _lifetime != lifetime || _version != version)
                {
                    _state = new SpatialProcessingState();
                    _lifetime = lifetime;
                    _version = version;
                    _failure = null;
                    _failureOperation = null;
                }
                Seen = sequence;
                _entity = null;
                _external = null;
                IsReady = false;
                if (_registration == null)
                {
                    _registration = _owner._runtime.RegisterInput(this, this);
                }
            }

            /// <summary>Ingests the released input body while retaining private history.</summary>
            /// <param name="entity">The published entity slot.</param>
            internal void Accept(SpatialWork.Entity entity)
            {
                _entity = entity;
                IsReady = true;
                if (!entity.Skipped)
                {
                    AcceptInput(entity);
                }
            }

            /// <summary>Selects a main-thread-only source or an unavailable placeholder.</summary>
            /// <param name="external">The captured external source.</param>
            /// <param name="sequence">The membership revision.</param>
            internal void Accept(SpatialWork.External external, long sequence)
            {
                Seen = sequence;
                _entity = null;
                _external = external.Source;
                IsReady = true;
                _registration?.Dispose();
                _registration = null;
            }

            /// <summary>Copies converted observations into this work packet's completion slot.</summary>
            internal void Complete()
            {
                if (_entity != null && !_entity.Skipped)
                {
                    _entity.Observation = _state.Observation;
                }
            }

            /// <summary>Releases captured packet references before their buffer is reused.</summary>
            internal void Detach()
            {
                _entity = null;
                _external = null;
                IsReady = true;
            }

            /// <summary>Unregisters a source no longer present in complete membership.</summary>
            internal void Remove()
            {
                _registration?.Dispose();
                _registration = null;
                Detach();
            }

            private void AcceptInput(SpatialWork.Entity entity)
            {
                if (_failure != null)
                {
                    entity.Error = _failure;
                    entity.Operation = _failureOperation;
                    return;
                }
                try
                {
                    _state.Accept(entity.Input);
                }
                catch (Exception exception)
                {
                    // Keep the failure observable even when a newer completion replaces this output before main polls it.
                    ProcessingFailed(exception, "Accept spatial input");
                }
            }
        }

        private sealed class GroupOutput : ISpatialOutput
        {
            /// <summary>Stores the currently owned group result slot.</summary>
            internal SpatialWork.Group Group;
            /// <summary>Stores the latest complete membership containing this group.</summary>
            internal long Seen;
            /// <summary>Gets the captured scene depth.</summary>
            public int SceneDepth => Group.Depth;
            /// <summary>Gets no entity attachment for a frame group.</summary>
            public ISpatialSource AttachmentParent => null;
            /// <summary>Gets no scene-parent fallback.</summary>
            public Pose? AttachmentWorldPose => null;
            /// <summary>Gets the zero local offset.</summary>
            public Double3 AttachmentPosition => default(Double3);
            /// <summary>Gets the identity local attitude.</summary>
            public Quaternion AttachmentRotation => Quaternion.identity;

            /// <summary>Checks the captured frame identity.</summary>
            /// <param name="sourceVersion">The registration identity.</param>
            /// <returns>True for the selected group.</returns>
            public bool IsCurrent(long sourceVersion)
            {
                return Group != null && sourceVersion == Group.Id;
            }

            /// <summary>Records group placement without a Unity write.</summary>
            /// <param name="result">The composed group pose.</param>
            public void Apply(SpatialResult result)
            {
                Group.Result = result;
            }

            /// <summary>Keeps group activity independent of presentation visibility.</summary>
            /// <param name="visible">The unused visibility flag.</param>
            public void RefreshVisibility(bool visible)
            {
            }

            /// <summary>Records a group computation error.</summary>
            /// <param name="error">The processing error.</param>
            /// <param name="operation">The operation that failed.</param>
            public void ProcessingFailed(Exception error, string operation)
            {
                Group.Error = error;
                Group.Operation = operation;
            }
        }

        private readonly CapturedTime _time = new CapturedTime();
        private readonly SpatialRuntime _runtime;
        private readonly Dictionary<long, Source> _sources = new Dictionary<long, Source>();
        private readonly Dictionary<long, GroupOutput> _groups = new Dictionary<long, GroupOutput>();
        private readonly List<long> _removed = new List<long>();
        private readonly Func<long, ISpatialSource> _resolve;
        private readonly Func<ISpatialSource, bool> _ready;

        /// <summary>Creates a private computation runtime without starting a thread.</summary>
        internal SpatialWorkerEngine()
        {
            _runtime = new SpatialRuntime(_time);
            _resolve = Resolve;
            _ready = IsReady;
        }

        /// <summary>Releases all private registrations and processing state.</summary>
        public void Dispose()
        {
            _runtime.Dispose();
            _sources.Clear();
            _groups.Clear();
        }

        /// <summary>Installs the immutable header before accepting any entity bodies.</summary>
        /// <param name="work">The work packet whose header is published.</param>
        internal void Begin(SpatialWork work)
        {
            _time.ElapsedTime = work.ElapsedTime;
            _time.UtcTime = work.UtcTime;
            for (int index = 0; index < work.EntityCount; index++)
            {
                SpatialWork.Entity entity = work.Entities[index];
                ResolveOwned(entity.Id).Prepare(entity.Lifetime, entity.Version, work.Sequence);
            }
            for (int index = 0; index < work.ExternalCount; index++)
            {
                SpatialWork.External external = work.Externals[index];
                ResolveOwned(external.Id).Accept(external, work.Sequence);
            }
            RemoveMissingSources(work.Sequence);
            _runtime.ApplyGraph(work.Graph, _resolve);
            RegisterGroups(work);
            if (work.IsIncremental)
            {
                ISpatialSource reference = work.ReferenceId == 0 ? null : ResolveOwned(work.ReferenceId);
                _runtime.BeginCycle(work.ElapsedTime, work.UtcTime, reference, _ready);
            }
        }

        /// <summary>Ingests one published entity and advances incremental sampling.</summary>
        /// <param name="work">The active cycle.</param>
        /// <param name="index">The released entity body index.</param>
        internal void AcceptEntity(SpatialWork work, int index)
        {
            SpatialWork.Entity entity = work.Entities[index];
            Source source = ResolveOwned(entity.Id);
            source.Accept(entity);
            if (work.IsIncremental)
            {
                _runtime.ProcessSource(source);
            }
        }

        /// <summary>Evaluates and completes a sealed spatial cycle.</summary>
        /// <param name="work">The cycle receiving completed observations and poses.</param>
        internal void Complete(SpatialWork work)
        {
            if (work.IsIncremental)
            {
                _runtime.FinishCycle();
            }
            else
            {
                _runtime.CompletePass(work.ElapsedTime, work.UtcTime);
            }
            foreach (Source source in _sources.Values)
            {
                source.Complete();
            }
            work.Completed = _runtime.CaptureCompleted();
        }

        /// <summary>Cancels unfinished sampling without invalidating accepted source history.</summary>
        internal void Cancel()
        {
            _runtime.CancelCycle();
            Detach();
        }

        /// <summary>Releases packet references after ingestion or completion.</summary>
        internal void Detach()
        {
            foreach (Source source in _sources.Values)
            {
                source.Detach();
            }
            foreach (GroupOutput output in _groups.Values)
            {
                output.Group = null;
            }
        }

        private ISpatialSource Resolve(long id)
        {
            return ResolveOwned(id);
        }

        private static bool IsReady(ISpatialSource source)
        {
            return !(source is Source owned) || owned.IsReady;
        }

        private Source ResolveOwned(long id)
        {
            if (!_sources.TryGetValue(id, out Source source))
            {
                source = new Source(this);
                _sources.Add(id, source);
            }
            return source;
        }

        private void RemoveMissingSources(long sequence)
        {
            _removed.Clear();
            foreach (KeyValuePair<long, Source> item in _sources)
            {
                if (item.Value.Seen != sequence)
                {
                    item.Value.Remove();
                    _removed.Add(item.Key);
                }
            }
            foreach (long id in _removed)
            {
                _sources.Remove(id);
            }
        }

        private void RegisterGroups(SpatialWork work)
        {
            for (int index = 0; index < work.GroupCount; index++)
            {
                SpatialWork.Group group = work.Groups[index];
                if (!_groups.TryGetValue(group.Id, out GroupOutput output))
                {
                    output = new GroupOutput();
                    _groups.Add(group.Id, output);
                }
                output.Group = group;
                output.Seen = work.Sequence;
                _runtime.RegisterGroup(group.Id, output);
            }
            _removed.Clear();
            foreach (KeyValuePair<long, GroupOutput> item in _groups)
            {
                if (item.Value.Seen != work.Sequence)
                {
                    _removed.Add(item.Key);
                }
            }
            foreach (long id in _removed)
            {
                _groups.Remove(id);
            }
        }
    }
}
