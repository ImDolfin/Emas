using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace Emas
{
    /// <summary>Captures worker-owned input and applies new completed spatial results.</summary>
    internal sealed partial class TrackingSpatialAdapter
    {
        private sealed class SourceComparer : IEqualityComparer<ISpatialSource>
        {
            /// <summary>Compares source port identity without invoking application equality.</summary>
            /// <param name="left">The first source.</param>
            /// <param name="right">The second source.</param>
            /// <returns>True when both values identify the same port.</returns>
            public bool Equals(ISpatialSource left, ISpatialSource right)
            {
                return ReferenceEquals(left, right);
            }

            /// <summary>Gets the runtime identity hash of a source port.</summary>
            /// <param name="source">The source port.</param>
            /// <returns>The identity hash, or zero for null.</returns>
            public int GetHashCode(ISpatialSource source)
            {
                return source != null ? RuntimeHelpers.GetHashCode(source) : 0;
            }
        }

        private sealed class SourceIdentity
        {
            /// <summary>Stores the stable local identity assigned to a source port.</summary>
            internal long Value;
            /// <summary>Stores the tracked root lifetime represented by this source identity.</summary>
            internal long Lifetime;
            /// <summary>Stores its source ownership revision.</summary>
            internal long Version;
            /// <summary>Stores the tracked root instance even when it has no Spatial component.</summary>
            internal int RootInstance;

            /// <summary>Creates a source identity without retaining the source.</summary>
            /// <param name="value">The new local identity.</param>
            internal SourceIdentity(long value)
            {
                Value = value;
            }
        }

        private readonly struct CompletedDependency
        {
            private readonly Entry _entry;
            private readonly long _lifetime;
            private readonly long _version;
            private readonly long _controlRevision;
            private readonly long _parentId;

            /// <summary>Retains the controls and ownership used by one completed source.</summary>
            /// <param name="entry">The main-thread source owner.</param>
            /// <param name="entity">The completed source metadata.</param>
            internal CompletedDependency(Entry entry, SpatialWork.Entity entity)
            {
                _entry = entry;
                _lifetime = entity.Lifetime;
                _version = entity.Version;
                _controlRevision = entity.ControlRevision;
                _parentId = entity.ParentId;
            }

            /// <summary>Checks that this source still supplies the same dependency state.</summary>
            /// <param name="owner">The main-thread adapter resolving live attachment identities.</param>
            /// <returns>True while ownership, controls and attachment still match.</returns>
            internal bool IsCurrent(TrackingSpatialAdapter owner)
            {
                return owner.IsCurrent(_entry, _lifetime, _version, _controlRevision, _parentId,
                    owner._completedFailures);
            }
        }

        private readonly struct ReportedFailure
        {
            private readonly Entry _entry;
            private readonly TrackedRoot.FailureToken _token;
            private readonly long _controlRevision;

            /// <summary>Gets the numeric source identity used by the completed computation.</summary>
            internal long Id
            {
                get;
            }

            /// <summary>Gets whether the reported failure and its post-failure controls still match.</summary>
            internal bool IsCurrent => _token.IsCurrent && _entry.Spatial != null
                && _entry.Spatial.ProcessingRevision == _controlRevision;

            /// <summary>Retains the exact reported failure as an unavailable dependency.</summary>
            /// <param name="entry">The source's main-thread entry.</param>
            /// <param name="id">The source identity used when computing the result.</param>
            /// <param name="token">The confirmed post-failure attachment.</param>
            internal ReportedFailure(Entry entry, long id, TrackedRoot.FailureToken token)
            {
                _entry = entry;
                Id = id;
                _token = token;
                _controlRevision = entry.Spatial.ProcessingRevision;
            }
        }

        private readonly struct PendingApplication
        {
            /// <summary>Stores the parent-first output adapter.</summary>
            internal readonly ISpatialOutput Output;
            /// <summary>Stores the completed world result.</summary>
            internal readonly SpatialResult Result;
            /// <summary>Stores the captured scene depth.</summary>
            internal readonly int Depth;
            /// <summary>Stores the entity whose attachment must still match, or null for a group.</summary>
            internal readonly Entry Entity;
            /// <summary>Stores the attachment source used by the completed computation.</summary>
            internal readonly long ParentId;
            /// <summary>Stores the input controls used by this result.</summary>
            internal readonly long ControlRevision;
            /// <summary>Stores the completed frame configuration revision.</summary>
            internal readonly long GraphRevision;
            /// <summary>Stores the completed frame reset revision.</summary>
            internal readonly long ResetRevision;
            /// <summary>Stores the complete dependency snapshot owning this result.</summary>
            internal readonly long Sequence;

            /// <summary>Captures one guarded main-thread application.</summary>
            /// <param name="output">The live output adapter.</param>
            /// <param name="result">The completed pose.</param>
            /// <param name="entity">The guarded entity, or null for a frame group.</param>
            /// <param name="parentId">The captured attachment source identity.</param>
            /// <param name="controlRevision">The captured input controls.</param>
            /// <param name="graphRevision">The completed frame configuration.</param>
            /// <param name="resetRevision">The completed frame reset.</param>
            /// <param name="sequence">The completed dependency snapshot.</param>
            internal PendingApplication(
                ISpatialOutput output, SpatialResult result, Entry entity = null, long parentId = 0,
                long controlRevision = 0, long graphRevision = 0, long resetRevision = 0, long sequence = 0)
            {
                Output = output;
                Result = result;
                Depth = output.SceneDepth;
                Entity = entity;
                ParentId = parentId;
                ControlRevision = controlRevision;
                GraphRevision = graphRevision;
                ResetRevision = resetRevision;
                Sequence = sequence;
            }
        }

        private static readonly TrackedRoot.Callback<(Spatial Spatial, SpatialInputPacket Packet, long Version), bool>
            _copyInput = CopyInput;
        private static readonly TrackedRoot.Callback<(Spatial Spatial, SpatialObservation Observation), bool>
            _acceptObservation = AcceptObservation;
        private static readonly TrackedRoot.Callback<(Spatial Spatial, SpatialInputPacket Packet), bool>
            _refreshSettings = RefreshSettings;
        private static readonly Comparison<PendingApplication> _compareApplications = CompareApplications;
        private readonly SpatialWorker _worker = new SpatialWorker();
        private readonly ConditionalWeakTable<ISpatialSource, SourceIdentity> _sourceIdentities =
            new ConditionalWeakTable<ISpatialSource, SourceIdentity>();
        private readonly HashSet<ISpatialSource> _capturedSources = new HashSet<ISpatialSource>(new SourceComparer());
        private readonly Dictionary<long, Entry> _capturedEntries = new Dictionary<long, Entry>();
        private readonly Dictionary<long, TrackingGroupOutput> _groupOutputs = new Dictionary<long, TrackingGroupOutput>();
        private readonly List<PendingApplication> _applications = new List<PendingApplication>();
        private readonly List<CompletedDependency> _completedDependencies = new List<CompletedDependency>();
        private readonly List<TrackedRoot> _directRoots = new List<TrackedRoot>();
        private readonly List<TrackedRoot> _validationRoots = new List<TrackedRoot>();
        private readonly Func<ISpatialSource, long> _sourceNumber;
        private readonly Func<ISpatialSource, long> _sourceNumberAfterFailures;
        private readonly ConditionalWeakTable<ISpatialSource, SourceIdentity>.CreateValueCallback _allocateSourceIdentity;
        private Dictionary<Key, ReportedFailure> _reportedFailures = new Dictionary<Key, ReportedFailure>();
        private Dictionary<Key, ReportedFailure> _completedFailures = new Dictionary<Key, ReportedFailure>();
        private long _nextSourceIdentity;
        private long _nextLifetime;
        private long _completedSequence;
        private SpatialGraphSnapshot _currentGraph;
        private bool _processing;

        /// <summary>Applies completed output, optionally waiting for the last sealed cycle.</summary>
        /// <param name="waitForCycle">Whether to finish the current frame before applying its poses.</param>
        internal void CollectCompleted(bool waitForCycle = true)
        {
            if (_disposed || _processing || _producerWork != null)
            {
                return;
            }
            if (waitForCycle && _lastSubmittedSequence != 0)
            {
                _worker.WaitForCompletion(_lastSubmittedSequence);
            }
            SpatialWork completed = _worker.TakeCompleted();
            if (completed == null)
            {
                return;
            }
            _processing = true;
            IReadOnlyList<TrackedRoot> previous = _phaseRoots;
            try
            {
                _realm.CopyTrackedRoots(_directRoots);
                _phaseRoots = _directRoots;
                _rootLookupReady = false;
                _trackedRoots.Clear();
                RefreshProcessingRevisions(completed);
                if (_disposed)
                {
                    return;
                }
                SynchronizeFrames();
                _currentGraph = Runtime.CaptureGraph(SourceNumberForCycle);
                ApplyCompleted(completed, _currentGraph);
            }
            finally
            {
                _phaseRoots = previous;
                _directRoots.Clear();
                _rootLookupReady = false;
                _trackedRoots.Clear();
                _worker.Return(completed);
                _processing = false;
            }
        }

        private void CompleteProcessing(double elapsedTime, Timestamp utcTime)
        {
            if (_processing || _producerWork != null)
            {
                throw new InvalidOperationException("Spatial updates cannot be reentrant.");
            }
            _processing = true;
            try
            {
                CompleteProcessingNow(elapsedTime, utcTime);
            }
            finally
            {
                _processing = false;
            }
        }

        private void CompleteDirect()
        {
            if (_processing || _producerWork != null)
            {
                throw new InvalidOperationException("Spatial updates cannot be reentrant.");
            }
            if (_disposed)
            {
                return;
            }
            _realm.CopyTrackedRoots(_directRoots);
            IReadOnlyList<TrackedRoot> previous = _phaseRoots;
            _phaseRoots = _directRoots;
            _rootLookupReady = false;
            _trackedRoots.Clear();
            try
            {
                SynchronizeFrames();
                SynchronizeInputs(_directRoots);
                CompleteProcessing(_timeSource.ElapsedTime, _timeSource.UtcTime);
            }
            finally
            {
                _phaseRoots = previous;
                _directRoots.Clear();
                _rootLookupReady = false;
                _trackedRoots.Clear();
            }
        }

        private void CompleteProcessingNow(double elapsedTime, Timestamp utcTime)
        {
            SpatialWork input = CaptureWork(elapsedTime, utcTime);
            _lastSubmittedSequence = input.Sequence;
            SpatialGraphSnapshot currentGraph = input.Graph;
            bool applicationCallbacks = input.RequiresMainThread;
            _worker.Submit(input);
            if (_disposed)
            {
                return;
            }
            if (applicationCallbacks)
            {
                SynchronizeFrames();
                currentGraph = Runtime.CaptureGraph(_sourceNumber);
                _currentGraph = currentGraph;
            }
            SpatialWork completed = _worker.TakeCompleted();
            if (completed == null)
            {
                return;
            }
            try
            {
                ApplyCompleted(completed, currentGraph);
            }
            finally
            {
                _worker.Return(completed);
            }
        }

        private SpatialWork CaptureWork(double elapsedTime, Timestamp utcTime)
        {
            SpatialWork work = _worker.Acquire();
            work.ElapsedTime = elapsedTime;
            work.UtcTime = utcTime;
            _capturedSources.Clear();
            _capturedEntries.Clear();
            CaptureEntities(work);
            CaptureGroups(work);
            work.Graph = Runtime.CaptureGraph(_sourceNumber);
            _currentGraph = work.Graph;
            work.RequiresMainThread |= work.Graph.RequiresMainThread;
            CaptureExternalSources(work);
            return work;
        }

        private void CaptureEntities(SpatialWork work)
        {
            foreach (KeyValuePair<Key, Entry> item in _entries)
            {
                Entry entry = item.Value;
                if (!entry.Root.IsCurrent || entry.Spatial == null)
                {
                    continue;
                }
                SpatialWork.Entity entity = work.AddEntity();
                entity.Id = SourceNumber(Source(item.Key));
                entity.Lifetime = entry.Lifetime;
                entity.Version = entry.Root.Version;
                entity.Depth = entry.Output.SceneDepth;
                ISpatialSource parent = entry.Output.AttachmentParent;
                entity.ParentId = parent != null ? SourceNumber(parent) : 0;
                entity.SceneParent = entry.Output.AttachmentWorldPose;
                entity.AttachmentPosition = entry.Output.AttachmentPosition;
                entity.AttachmentRotation = entry.Output.AttachmentRotation;
                bool ignored;
                if (!entry.Root.TryInvoke((entry.Spatial, entity.Input, entity.Version), _copyInput,
                    out ignored, ConfigureInputOperation))
                {
                    work.EntityCount--;
                    continue;
                }
                entity.ControlRevision = entity.Input.ControlRevision;
                entry.ControlRevision = entity.ControlRevision;
                work.RequiresMainThread |= entity.Input.RequiresMainThread;
                _capturedEntries[entity.Id] = entry;
            }
        }

        private void CaptureGroups(SpatialWork work)
        {
            _groupOutputs.Clear();
            foreach (KeyValuePair<Anchor, FrameRegistration> item in _anchorFrames)
            {
                if (!item.Value.IsActive || item.Key.Transform == null)
                {
                    continue;
                }
                TrackingGroupOutput output = new TrackingGroupOutput(item.Key, item.Value);
                SpatialWork.Group group = work.AddGroup();
                group.Id = item.Value.Id;
                group.Depth = output.SceneDepth;
                _groupOutputs.Add(group.Id, output);
            }
        }

        private void CaptureExternalSources(SpatialWork work)
        {
            foreach (ISpatialSource source in _capturedSources)
            {
                long id = _sourceIdentities.GetValue(source, _allocateSourceIdentity).Value;
                if (_capturedEntries.ContainsKey(id))
                {
                    continue;
                }
                SpatialWork.External external = work.AddExternal();
                external.Id = id;
                if (!(source is SourcePort port) || !port.IsOwnedBy(this))
                {
                    external.Source = source;
                    work.RequiresMainThread = true;
                }
            }
        }

        private long SourceNumber(ISpatialSource source)
        {
            _capturedSources.Add(source);
            SourceIdentity identity = _sourceIdentities.GetValue(source, _allocateSourceIdentity);
            if (source is SourcePort port && port.IsOwnedBy(this))
            {
                bool current = _entries.TryGetValue(port.Key, out Entry entry);
                long lifetime = current ? entry.Lifetime : 0;
                long version = current ? entry.Root.Version : 0;
                int rootInstance = 0;
                if (_realm.TryGetTrackedRoot(port.Key, out TrackedRoot tracked) && tracked.Root != null)
                {
                    rootInstance = tracked.Root.GetInstanceID();
                    version = tracked.Version;
                }
                if (identity.Lifetime != lifetime || identity.Version != version || identity.RootInstance != rootInstance)
                {
                    identity.Value = ++_nextSourceIdentity;
                    identity.Lifetime = lifetime;
                    identity.Version = version;
                    identity.RootInstance = rootInstance;
                }
            }
            return identity.Value;
        }

        private SourceIdentity NewSourceIdentity(ISpatialSource source)
        {
            return new SourceIdentity(++_nextSourceIdentity);
        }

        private long SourceNumberAfterFailures(ISpatialSource source)
        {
            return SourceNumber(source, _reportedFailures);
        }

        private long SourceNumber(ISpatialSource source, Dictionary<Key, ReportedFailure> failures)
        {
            if (failures != null && failures.Count != 0 && source is SourcePort port && port.IsOwnedBy(this)
                && failures.TryGetValue(port.Key, out ReportedFailure failure) && failure.IsCurrent)
            {
                return failure.Id;
            }
            return SourceNumberForCycle(source);
        }

        private void ApplyCompleted(SpatialWork work, SpatialGraphSnapshot currentGraph)
        {
            if (work.Graph.Revision != currentGraph.Revision || work.Graph.ResetRevision != currentGraph.ResetRevision)
            {
                return;
            }
            if (!IsCurrent(work))
            {
                return;
            }
            _applications.Clear();
            bool failureCallbacks = ReportFailures(work);
            if (_disposed)
            {
                _reportedFailures.Clear();
                return;
            }
            if (failureCallbacks)
            {
                SynchronizeFrames();
                currentGraph = Runtime.CaptureGraph(_sourceNumberAfterFailures);
                _currentGraph = currentGraph;
            }
            if (work.Graph.Revision != currentGraph.Revision || work.Graph.ResetRevision != currentGraph.ResetRevision
                || !IsCurrent(work, allowReportedFailures: true)
                || (failureCallbacks && !HasSameLiveMembership(
                    work.EntityCount - _reportedFailures.Count - _unavailableEntities.Count)))
            {
                _reportedFailures.Clear();
                return;
            }
            CollectEntityApplications(work);
            CollectGroupApplications(work);
            if (work.Completed != null)
            {
                Runtime.ApplyCompleted(work.Completed);
            }
            CaptureCompletedDependencies(work);
            _applications.Sort(_compareApplications);
            foreach (PendingApplication application in _applications)
            {
                if (_disposed)
                {
                    break;
                }
                Apply(application);
            }
            _applications.Clear();
        }

        private void CollectEntityApplications(SpatialWork work)
        {
            for (int index = 0; index < work.EntityCount; index++)
            {
                SpatialWork.Entity entity = work.Entities[index];
                if (!_capturedEntries.TryGetValue(entity.Id, out Entry entry) || !entry.Root.IsCurrent
                    || entry.Lifetime != entity.Lifetime || entry.Root.Version != entity.Version
                    || entry.ControlRevision != entity.ControlRevision
                    || CurrentParentId(entry, _reportedFailures) != entity.ParentId
                    || entry.ControlRevision != entry.Spatial.ProcessingRevision
                    || entry.AppliedSequence >= work.Sequence)
                {
                    continue;
                }
                entry.AppliedSequence = work.Sequence;
                Exception error = entity.Error ?? work.Error;
                if (error != null)
                {
                    continue;
                }
                bool ignored;
                if (!entry.Root.TryInvoke((entry.Spatial, entity.Observation), _acceptObservation,
                    out ignored, ApplyOutputOperation))
                {
                    continue;
                }
                if (entity.Result.HasValue)
                {
                    _applications.Add(new PendingApplication(
                        entry.Output, entity.Result.Value, entry, entity.ParentId, entity.ControlRevision,
                        work.Graph.Revision, work.Graph.ResetRevision, work.Sequence));
                }
                else
                {
                    entry.Spatial.CompleteInput(entity.Version);
                }
            }
        }

        private void CollectGroupApplications(SpatialWork work)
        {
            for (int index = 0; index < work.GroupCount; index++)
            {
                SpatialWork.Group group = work.Groups[index];
                if (!_groupOutputs.TryGetValue(group.Id, out TrackingGroupOutput output))
                {
                    continue;
                }
                if (group.Error == null && group.Result.HasValue)
                {
                    _applications.Add(new PendingApplication(output, group.Result.Value));
                }
            }
        }

        private void RefreshCompletedVisibility()
        {
            if (!CompletedDependenciesAreCurrent())
            {
                return;
            }
            foreach (Entry entry in _entries.Values)
            {
                if (entry.Root.IsCurrent && entry.CompletedResult.HasValue && _currentGraph != null
                    && entry.CompletedGraphRevision == _currentGraph.Revision
                    && entry.CompletedResetRevision == _currentGraph.ResetRevision
                    && entry.CompletedVersion == entry.Root.Version
                    && entry.CompletedControlRevision == entry.Spatial.ProcessingRevision
                    && CurrentParentId(entry, _completedFailures) == entry.CompletedParentId
                    && entry.CompletedSequence == _completedSequence)
                {
                    entry.Output.RefreshVisibility(entry.CompletedResult.Value.Visible);
                }
            }
        }

        private static bool CopyInput(Ghost root, in (Spatial Spatial, SpatialInputPacket Packet, long Version) input)
        {
            input.Spatial.CopyInput(input.Packet, input.Version);
            return true;
        }

        private static bool AcceptObservation(Ghost root, in (Spatial Spatial, SpatialObservation Observation) input)
        {
            input.Spatial.ApplyObservation(in input.Observation);
            return true;
        }

        private static bool RefreshSettings(Ghost root, in (Spatial Spatial, SpatialInputPacket Packet) input)
        {
            input.Spatial.RefreshProcessingRevision(input.Packet);
            return true;
        }

        private void RefreshProcessingRevisions(SpatialWork work)
        {
            for (int index = 0; index < work.EntityCount && !_disposed; index++)
            {
                SpatialWork.Entity entity = work.Entities[index];
                if (!_capturedEntries.TryGetValue(entity.Id, out Entry entry) || entry.Spatial == null)
                {
                    continue;
                }
                bool ignored;
                entry.Root.TryInvoke((entry.Spatial, entity.Input), _refreshSettings, out ignored, ConfigureInputOperation);
            }
        }

        private static int CompareApplications(PendingApplication left, PendingApplication right)
        {
            return left.Depth.CompareTo(right.Depth);
        }

        private void Apply(PendingApplication application)
        {
            if (!IsCurrent(application))
            {
                return;
            }
            try
            {
                application.Output.Apply(application.Result);
                if (application.Entity != null && application.Output.IsCurrent(application.Result.SourceVersion))
                {
                    // Range handling may stage a reset after this valid first pose was applied.
                    application.Entity.Spatial.CompleteInput(application.Result.SourceVersion);
                }
                if (application.Entity != null && IsCurrent(application))
                {
                    Entry entry = application.Entity;
                    entry.CompletedResult = application.Result;
                    entry.CompletedGraphRevision = application.GraphRevision;
                    entry.CompletedResetRevision = application.ResetRevision;
                    entry.CompletedVersion = application.Result.SourceVersion;
                    entry.CompletedControlRevision = application.ControlRevision;
                    entry.CompletedParentId = application.ParentId;
                    entry.CompletedSequence = application.Sequence;
                }
            }
            catch (Exception exception)
            {
                application.Output.ProcessingFailed(exception, ApplyOutputOperation);
            }
        }

        private bool IsCurrent(PendingApplication application)
        {
            if (!application.Output.IsCurrent(application.Result.SourceVersion))
            {
                return false;
            }
            Entry entry = application.Entity;
            return entry == null || (entry.Spatial != null
                && entry.Spatial.ProcessingRevision == application.ControlRevision
                && CurrentParentId(entry, _completedFailures) == application.ParentId);
        }

        private long CurrentParentId(Entry entry, Dictionary<Key, ReportedFailure> failures = null)
        {
            ISpatialSource parent = entry.Output.AttachmentParent;
            return parent != null ? SourceNumber(parent, failures) : 0;
        }

        private bool IsCurrent(SpatialWork work, bool allowReportedFailures = false)
        {
            if (_capturedEntries.Count != work.EntityCount)
            {
                return false;
            }
            for (int index = 0; index < work.EntityCount; index++)
            {
                SpatialWork.Entity entity = work.Entities[index];
                if (!_capturedEntries.TryGetValue(entity.Id, out Entry entry))
                {
                    return false;
                }
                if (entity.Skipped)
                {
                    if (!_unavailableEntities.TryGetValue(entity.Id, out UnavailableDependency unavailable)
                        || !unavailable.IsCurrent(_realm))
                    {
                        return false;
                    }
                    continue;
                }
                if (allowReportedFailures && (entity.Error != null || work.Error != null))
                {
                    if (entry.Root.Root == null
                        || !_reportedFailures.TryGetValue(entry.Root.Root.Key, out ReportedFailure failure)
                        || failure.Id != entity.Id || !failure.IsCurrent)
                    {
                        return false;
                    }
                    continue;
                }
                if (!IsCurrent(entry, entity.Lifetime, entity.Version, entity.ControlRevision, entity.ParentId,
                    allowReportedFailures ? _reportedFailures : null))
                {
                    return false;
                }
            }
            return true;
        }

        private bool IsCurrent(Entry entry, long lifetime, long version, long controlRevision, long parentId,
            Dictionary<Key, ReportedFailure> failures = null)
        {
            return entry.Root.IsCurrent && entry.Spatial != null && entry.Lifetime == lifetime
                && _entries.TryGetValue(entry.Root.Root.Key, out Entry live) && ReferenceEquals(live, entry)
                && entry.Root.Version == version && entry.ControlRevision == controlRevision
                && entry.Spatial.ProcessingRevision == controlRevision && CurrentParentId(entry, failures) == parentId;
        }

        private void CaptureCompletedDependencies(SpatialWork work)
        {
            _completedSequence = work.Sequence;
            _completedDependencies.Clear();
            for (int index = 0; index < work.EntityCount; index++)
            {
                SpatialWork.Entity entity = work.Entities[index];
                Entry entry = _capturedEntries[entity.Id];
                if (!entity.Skipped && entity.Error == null && work.Error == null)
                {
                    _completedDependencies.Add(new CompletedDependency(entry, entity));
                }
            }
            Dictionary<Key, ReportedFailure> previous = _completedFailures;
            _completedFailures = _reportedFailures;
            _reportedFailures = previous;
            _reportedFailures.Clear();
        }

        private bool CompletedDependenciesAreCurrent()
        {
            if (_completedDependencies.Count + _completedFailures.Count + _unavailableEntities.Count != _capturedEntries.Count)
            {
                return false;
            }
            foreach (UnavailableDependency unavailable in _unavailableEntities.Values)
            {
                if (!unavailable.IsCurrent(_realm))
                {
                    return false;
                }
            }
            foreach (ReportedFailure failure in _completedFailures.Values)
            {
                if (!failure.IsCurrent)
                {
                    return false;
                }
            }
            foreach (CompletedDependency dependency in _completedDependencies)
            {
                if (!dependency.IsCurrent(this))
                {
                    return false;
                }
            }
            return true;
        }

        private bool ReportFailures(SpatialWork work)
        {
            bool callbacks = false;
            _reportedFailures.Clear();
            for (int index = 0; index < work.EntityCount && !_disposed; index++)
            {
                SpatialWork.Entity entity = work.Entities[index];
                Exception failure = entity.Error ?? work.Error;
                if (failure == null || !_capturedEntries.TryGetValue(entity.Id, out Entry entry)
                    || !IsCurrent(entry, entity.Lifetime, entity.Version, entity.ControlRevision, entity.ParentId,
                        _reportedFailures))
                {
                    continue;
                }
                callbacks = true;
                Key key = entry.Root.Root.Key;
                if (entry.Root.TryReportFailure(failure, entity.Operation ?? PrepareSourceOperation,
                    out TrackedRoot.FailureToken token) && entry.Spatial != null)
                {
                    _reportedFailures.Add(key, new ReportedFailure(entry, entity.Id, token));
                }
            }
            for (int index = 0; index < work.GroupCount && !_disposed; index++)
            {
                SpatialWork.Group group = work.Groups[index];
                if (group.Error != null && _groupOutputs.TryGetValue(group.Id, out TrackingGroupOutput output))
                {
                    callbacks = true;
                    output.ProcessingFailed(group.Error, group.Operation);
                }
            }
            return callbacks;
        }

        private bool HasSameLiveMembership(int expected)
        {
            _validationRoots.Clear();
            _realm.CopyTrackedRoots(_validationRoots);
            int count = 0;
            foreach (TrackedRoot tracked in _validationRoots)
            {
                if (!tracked.IsCurrent || tracked.Root.GetComponent<Spatial>() == null)
                {
                    continue;
                }
                long id = SourceNumber(Source(tracked.Root.Key));
                if (!_capturedEntries.TryGetValue(id, out Entry entry) || !ReferenceEquals(entry.Root.Root, tracked.Root))
                {
                    _validationRoots.Clear();
                    return false;
                }
                count++;
            }
            _validationRoots.Clear();
            return count == expected;
        }
    }
}
