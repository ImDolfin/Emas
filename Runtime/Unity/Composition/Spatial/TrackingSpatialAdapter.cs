using System;
using System.Collections.Generic;
using UnityEngine;

namespace Emas
{
    /// <summary>Translates locally owned tracking state into spatial source and output contracts.</summary>
    internal sealed partial class TrackingSpatialAdapter : IDisposable
    {
        private sealed class Entry
        {
            /// <summary>Stores the guarded tracking owner.</summary>
            internal readonly TrackedRoot Root;
            /// <summary>Stores the currently composed root component.</summary>
            internal readonly Spatial Spatial;
            /// <summary>Stores the generation-specific input registration.</summary>
            internal readonly IDisposable Registration;
            /// <summary>Stores the main-thread scene output adapter.</summary>
            internal readonly TrackingSpatialOutput Output;
            /// <summary>Stores the component lifetime used to reject late output.</summary>
            internal readonly long Lifetime;
            /// <summary>Stores the newest captured reset and configuration revision.</summary>
            internal long ControlRevision;
            /// <summary>Stores the last applied computed result identifier.</summary>
            internal long AppliedSequence;
            /// <summary>Stores the graph configuration owning cached visibility.</summary>
            internal long CompletedGraphRevision;
            /// <summary>Stores the clock reset owning cached visibility.</summary>
            internal long CompletedResetRevision;
            /// <summary>Stores the source ownership owning cached visibility.</summary>
            internal long CompletedVersion;
            /// <summary>Stores the processing settings owning cached visibility.</summary>
            internal long CompletedControlRevision;
            /// <summary>Stores the attachment source used by the applied result.</summary>
            internal long CompletedParentId;
            /// <summary>Stores the completed dependency snapshot owning cached visibility.</summary>
            internal long CompletedSequence;
            /// <summary>Stores completed presentation for newly activated views.</summary>
            internal SpatialResult? CompletedResult;
            private readonly TrackedRoot.Callback<SpatialEvaluation, SpatialSource> _prepare;
            private readonly TrackingSpatialAdapter _owner;
            private readonly Anchor _anchor;
            private readonly Func<bool> _contextIsCurrent;
            private FrameRegistration _outerRegistration;
            private FrameRegistration _localRegistration;
            private SpatialInputContext _context;

            /// <summary>Retains one current input and its tracking guard.</summary>
            /// <param name="root">The current tracked root.</param>
            /// <param name="spatial">The locally owned observation component.</param>
            /// <param name="registration">The runtime input registration.</param>
            /// <param name="owner">The locally composed tracking adapter.</param>
            /// <param name="context">The automatic defaults applied to this input.</param>
            internal Entry(TrackedRoot root, Spatial spatial, IDisposable registration,
                TrackingSpatialAdapter owner, SpatialInputContext context)
            {
                Root = root;
                Spatial = spatial;
                Registration = registration;
                Output = new TrackingSpatialOutput(root, spatial, owner.Source, owner.SceneParent);
                Lifetime = ++owner._nextLifetime;
                _prepare = Prepare;
                _owner = owner;
                _anchor = root.Root.Anchor;
                _contextIsCurrent = ContextIsCurrent;
                RefreshContext(context);
            }

            /// <summary>Captures the applied host registrations without retaining callback-local state.</summary>
            /// <param name="context">The automatic defaults applied to this input.</param>
            internal void RefreshContext(SpatialInputContext context)
            {
                _context = context;
                _outerRegistration = _owner._outer;
                _owner._anchorFrames.TryGetValue(_anchor, out _localRegistration);
                Spatial.SetCompositionGuard(_contextIsCurrent);
                Spatial.SetDeferredProcessing(true);
            }

            /// <summary>Checks whether the same live registrations still provide these input defaults.</summary>
            /// <returns>True while no host reference, space or axis convention needs synchronization.</returns>
            internal bool ContextIsCurrent()
            {
                if (_owner._disposed)
                {
                    return false;
                }
                ReferenceFrame outer = _outerRegistration != null ? _outerRegistration.Frame : null;
                ReferenceFrame local = _localRegistration != null ? _localRegistration.Frame : null;
                if (!ReferenceEquals(outer, _owner._realm.ReferenceFrame)
                    || !ReferenceEquals(local, _anchor.ReferenceFrame)
                    || (_outerRegistration != null && !_outerRegistration.IsActive)
                    || (_localRegistration != null
                        && (!_localRegistration.IsActive || _localRegistration.Id != _context.FrameId)))
                {
                    return false;
                }
                ReferenceFrame frame = local ?? outer;
                if (frame == null)
                {
                    return _context.Space == Spatial.InputContext.Space;
                }
                CoordinateSystem axes = frame.Coordinates;
                return (local != null || _context.Space == frame.Space)
                    && _context.Coordinates.Right == axes.Right && _context.Coordinates.Up == axes.Up
                    && _context.Coordinates.Forward == axes.Forward;
            }

            /// <summary>Prepares this entry under its ownership guard using per-call value state.</summary>
            /// <param name="evaluation">The shared clock and source conventions.</param>
            /// <param name="result">The prepared source values.</param>
            /// <returns>True while this root still owns the result.</returns>
            internal bool TrySample(in SpatialEvaluation evaluation, out SpatialSource result)
            {
                return Root.TryInvoke(evaluation, _prepare, out result, PrepareSourceOperation);
            }

            private SpatialSource Prepare(Ghost root, in SpatialEvaluation evaluation)
            {
                Spatial.PreparePresentation(evaluation, evaluation.Tick.ElapsedTime,
                    evaluation.PlaybackDelay, evaluation.Input.Coordinates, evaluation.BypassProcessing);
                return Spatial.CaptureSource(Root.Version, true);
            }
        }

        private sealed class InputBuffer
        {
            /// <summary>Stores input membership for one synchronization callback.</summary>
            internal readonly HashSet<Key> Current = new HashSet<Key>();
            /// <summary>Stores keys before registration cleanup can modify the map.</summary>
            internal readonly List<Key> Keys = new List<Key>();
        }

        private sealed class SourcePort : ISpatialSource
        {
            private static readonly TrackedRoot.Callback<(Entry Entry, SpatialResetReason Reason, double Time), bool>
                _resetCallback = Reset;
            private readonly WeakReference<TrackingSpatialAdapter> _owner;
            private readonly Key _key;

            /// <summary>Gets the tracked identity resolved by this source port.</summary>
            internal Key Key => _key;

            /// <summary>Creates a weak, stable resolver for a tracking identity.</summary>
            /// <param name="owner">The locally composed tracking adapter.</param>
            /// <param name="key">The source identity, which may appear later.</param>
            internal SourcePort(TrackingSpatialAdapter owner, Key key)
            {
                _owner = new WeakReference<TrackingSpatialAdapter>(owner);
                _key = key;
            }

            /// <summary>Copies accepted observations without advancing processing.</summary>
            /// <returns>Current raw values, or an unavailable snapshot.</returns>
            public SpatialSource Observe()
            {
                TrackingSpatialAdapter owner;
                Entry entry;
                if (!_owner.TryGetTarget(out owner) || owner._disposed || (entry = owner.RefreshEntry(_key)) == null
                    || entry.Spatial == null)
                {
                    return default(SpatialSource);
                }
                SpatialSource snapshot = entry.Spatial.CaptureSource(entry.Root.Version, false);
                return snapshot.WithAvailability(snapshot.IsAvailable && entry.Root.IsCurrent && entry.Spatial.enabled);
            }

            /// <summary>Processes the current component once under its tracking callback guard.</summary>
            /// <param name="evaluation">The shared clock and source-basis evaluation.</param>
            /// <returns>Prepared source values, or an unavailable snapshot after failure.</returns>
            public SpatialSource Sample(SpatialEvaluation evaluation)
            {
                TrackingSpatialAdapter owner;
                Entry entry;
                if (!_owner.TryGetTarget(out owner) || owner._disposed || (entry = owner.RefreshEntry(_key)) == null
                    || entry.Spatial == null || !entry.Spatial.enabled)
                {
                    return Observe();
                }
                SpatialSource result;
                bool current = entry.TrySample(evaluation, out result);
                Entry replacement = owner.RefreshEntry(_key);
                if (current && replacement != null && !ReferenceEquals(replacement.Spatial, entry.Spatial))
                {
                    return replacement.Spatial.CaptureSource(replacement.Root.Version, false);
                }
                return current ? result : result.WithAvailability(false);
            }

            /// <summary>Resets processing or SDK timestamp ordering without discarding accepted values.</summary>
            /// <param name="reason">The reset boundary selected by the runtime.</param>
            public void Reset(SpatialResetReason reason)
            {
                TrackingSpatialAdapter owner;
                Entry entry;
                if (!_owner.TryGetTarget(out owner) || owner._disposed || !owner._entries.TryGetValue(_key, out entry)
                    || entry.Spatial == null)
                {
                    return;
                }
                bool ignored;
                entry.Root.TryInvoke((entry, reason, owner._timeSource.ElapsedTime), _resetCallback,
                    out ignored, ResetProcessingOperation);
            }

            /// <summary>Checks whether this port belongs to the current composition.</summary>
            /// <param name="owner">The composition capturing source identities.</param>
            /// <returns>True when the same live owner created this port.</returns>
            internal bool IsOwnedBy(TrackingSpatialAdapter owner)
            {
                return _owner.TryGetTarget(out TrackingSpatialAdapter current) && ReferenceEquals(current, owner);
            }

            private static bool Reset(Ghost root, in (Entry Entry, SpatialResetReason Reason, double Time) state)
            {
                if (state.Reason == SpatialResetReason.Clock)
                {
                    state.Entry.Spatial.ResetTime(state.Time);
                }
                else
                {
                    state.Entry.Spatial.ResetPresentation();
                }
                return true;
            }
        }

        private const string PrepareSourceOperation = "Prepare spatial source";
        private const string ResetProcessingOperation = "Reset spatial processing";
        private const string ConfigureInputOperation = "Configure spatial input";
        private const string ApplyOutputOperation = "Apply spatial output";

        private readonly Realm _realm;
        private readonly ITimeSource _timeSource;
        private readonly IDisposable _phase;
        private readonly Func<SpatialSource, Pose?> _observePose;
        private readonly TrackedRoot.Callback<(Spatial Spatial, SpatialInputContext Context), bool> _bindInput;
        private readonly Dictionary<Key, Entry> _entries = new Dictionary<Key, Entry>();
        private readonly Dictionary<Key, TrackedRoot> _trackedRoots = new Dictionary<Key, TrackedRoot>();
        private readonly Dictionary<Key, WeakReference<SourcePort>> _sources = new Dictionary<Key, WeakReference<SourcePort>>();
        private readonly List<Key> _deadSources = new List<Key>();
        private readonly Dictionary<Anchor, FrameRegistration> _anchorFrames = new Dictionary<Anchor, FrameRegistration>();
        private readonly HashSet<Anchor> _currentAnchors = new HashSet<Anchor>();
        private readonly List<Anchor> _anchorSnapshot = new List<Anchor>();
        private readonly List<Anchor> _anchorKeys = new List<Anchor>();
        private readonly Stack<InputBuffer> _inputBuffers = new Stack<InputBuffer>();
        private IReadOnlyList<TrackedRoot> _phaseRoots;
        private bool _rootLookupReady;
        private FrameRegistration _outer;
        private bool _disposed;

        /// <summary>Gets the independent spatial runtime owned by this composition.</summary>
        /// <value>The shared frame graph and timing API.</value>
        internal SpatialRuntime Runtime
        {
            get;
        }

        /// <summary>Constructs one tracking-to-spatial composition.</summary>
        /// <param name="realm">The Core tracking owner.</param>
        /// <param name="timeSource">The shared clock provider.</param>
        internal TrackingSpatialAdapter(Realm realm, ITimeSource timeSource)
        {
            _realm = realm;
            _timeSource = timeSource;
            Runtime = new SpatialRuntime(timeSource);
            _observePose = ProjectObservation;
            _bindInput = ConfigureInput;
            _sourceNumber = SourceNumber;
            _sourceNumberAfterFailures = SourceNumberAfterFailures;
            _allocateSourceIdentity = NewSourceIdentity;
            Runtime.SetUpdateHandler(CompleteDirect);
            _phase = realm.RegisterPhase(Complete);
        }

        /// <summary>Gets a source port without retaining identities beyond their consumers.</summary>
        /// <param name="key">The identity, including one that has not appeared yet.</param>
        /// <returns>The same live port while held by an input or consumer, including across root replacement.</returns>
        internal ISpatialSource Source(Key key)
        {
            WeakReference<SourcePort> reference;
            SourcePort source;
            if (!_sources.TryGetValue(key, out reference) || !reference.TryGetTarget(out source))
            {
                source = new SourcePort(this, key);
                _sources[key] = new WeakReference<SourcePort>(source);
            }
            return source;
        }

        /// <summary>Connects an attached component before first data, including OnPrepared and late additions.</summary>
        /// <param name="spatial">The locally owned source component.</param>
        internal void Initialize(Spatial spatial)
        {
            if (_disposed || spatial == null || spatial.Ghost == null)
            {
                return;
            }
            Anchor anchor = spatial.Ghost.Anchor;
            FrameRegistration local;
            _anchorFrames.TryGetValue(anchor, out local);
            bool outerMatches = _outer != null
                ? _outer.IsActive && ReferenceEquals(_outer.Frame, _realm.ReferenceFrame)
                : _realm.ReferenceFrame == null;
            bool localMatches = local != null
                ? local.IsActive && ReferenceEquals(local.Frame, anchor.ReferenceFrame)
                : anchor.ReferenceFrame == null;
            if (!outerMatches || !localMatches)
            {
                SynchronizeFrames();
            }
            TrackedRoot root;
            Entry existing;
            if (_entries.TryGetValue(spatial.Ghost.Key, out existing) && ReferenceEquals(existing.Spatial, spatial)
                && ReferenceEquals(existing.Root.Root, spatial.Ghost))
            {
                SpatialInputContext context = ContextFor(spatial.Ghost, spatial);
                if (BindInput(existing.Root, spatial, context))
                {
                    existing.RefreshContext(context);
                }
            }
            else if (_realm.TryGetTrackedRoot(spatial.Ghost.Key, out root) && ReferenceEquals(root.Root, spatial.Ghost))
            {
                BindInput(root, spatial, ContextFor(spatial.Ghost, spatial));
            }
            else
            {
                spatial.BindTimeSource(_timeSource);
            }
        }

        /// <summary>Synchronizes optional references without placing conversion code on hosts.</summary>
        internal void SynchronizeFrames()
        {
            if (_disposed)
            {
                return;
            }
            ReferenceFrame outer = _realm.ReferenceFrame;
            if (_outer != null && (!_outer.IsActive || !ReferenceEquals(_outer.Frame, outer)))
            {
                _outer.Dispose();
                _outer = null;
            }
            if (_outer == null && outer != null)
            {
                _outer = Runtime.RegisterFrame(outer, SpatialInputBasis.Shared);
            }
            Runtime.SetOuterFrame(_outer);
            _currentAnchors.Clear();
            _realm.CopyAnchors(_anchorSnapshot);
            foreach (Anchor anchor in _anchorSnapshot)
            {
                _currentAnchors.Add(anchor);
                FrameRegistration registration;
                _anchorFrames.TryGetValue(anchor, out registration);
                if (registration != null
                    && (!registration.IsActive || !ReferenceEquals(registration.Frame, anchor.ReferenceFrame)))
                {
                    registration.Dispose();
                    _anchorFrames.Remove(anchor);
                    registration = null;
                }
                if (registration == null && anchor.ReferenceFrame != null)
                {
                    registration = Runtime.RegisterFrame(anchor.ReferenceFrame, SpatialInputBasis.FrameLocal);
                    _anchorFrames.Add(anchor, registration);
                    Runtime.RegisterGroup(registration, new TrackingGroupOutput(anchor, registration));
                }
                if (registration != null)
                {
                    Runtime.Connect(registration, _outer);
                }
            }
            _anchorKeys.Clear();
            _anchorKeys.AddRange(_anchorFrames.Keys);
            foreach (Anchor anchor in _anchorKeys)
            {
                if (!_currentAnchors.Contains(anchor))
                {
                    _anchorFrames[anchor].Dispose();
                    _anchorFrames.Remove(anchor);
                }
            }
            _anchorSnapshot.Clear();
            _anchorKeys.Clear();
            _currentAnchors.Clear();
        }

        /// <summary>Disconnects source/output adapters and the shared runtime.</summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _worker.Dispose();
            SealEntityCycle();
            _phase.Dispose();
            foreach (Entry entry in _entries.Values)
            {
                entry.Registration.Dispose();
                if (entry.Spatial != null)
                {
                    entry.Spatial.UnbindComposition();
                }
            }
            _entries.Clear();
            _completedDependencies.Clear();
            _completedFailures.Clear();
            _reportedFailures.Clear();
            _capturedEntries.Clear();
            _capturedSources.Clear();
            _groupOutputs.Clear();
            _directRoots.Clear();
            _validationRoots.Clear();
            _currentGraph = null;
            _trackedRoots.Clear();
            _sources.Clear();
            _deadSources.Clear();
            _anchorFrames.Clear();
            _currentAnchors.Clear();
            _anchorSnapshot.Clear();
            _anchorKeys.Clear();
            Runtime.Dispose();
            SpatialSetup.Disconnect(_realm);
        }

        private void Complete(RealmPhaseContext context)
        {
            if (context.Phase == RealmPhase.Disposed)
            {
                Dispose();
                return;
            }
            if (_disposed)
            {
                return;
            }
            if (context.Phase == RealmPhase.EntityReady)
            {
                PublishEntity(context.Requested);
                return;
            }
            if (context.Phase == RealmPhase.DataReady)
            {
                SealEntityCycle();
                CollectCompleted(waitForCycle: false);
                return;
            }
            if (context.Phase == RealmPhase.ActivationComplete)
            {
                RefreshCompletedVisibility();
                return;
            }
            IReadOnlyList<TrackedRoot> previousRoots = _phaseRoots;
            _phaseRoots = context.Roots;
            _rootLookupReady = false;
            _trackedRoots.Clear();
            try
            {
                SynchronizeFrames();
                SynchronizeInputs(context.Roots);
                if (context.Phase == RealmPhase.BeforeData)
                {
                    CollectCompleted(waitForCycle: false);
                    BeginEntityCycle(context.Roots);
                }
                else if (context.Phase == RealmPhase.ViewRequested && context.Requested.Root != null)
                {
                    if (!context.UseCaptured)
                    {
                        CompleteProcessing(context.ElapsedTime, context.UtcTime);
                    }
                    RefreshCompletedVisibility();
                }
            }
            finally
            {
                _phaseRoots = previousRoots;
                _rootLookupReady = false;
                _trackedRoots.Clear();
            }
        }

        private void SynchronizeInputs(IReadOnlyList<TrackedRoot> roots)
        {
            if (InputsAreCurrent(roots))
            {
                PruneSources();
                return;
            }
            InputBuffer buffer = _inputBuffers.Count > 0 ? _inputBuffers.Pop() : new InputBuffer();
            try
            {
                buffer.Current.Clear();
                for (int index = 0; index < roots.Count; index++)
                {
                    TrackedRoot root = roots[index];
                    Ghost ghost = root.Root;
                    if (ghost == null)
                    {
                        continue;
                    }
                    Entry entry;
                    _entries.TryGetValue(ghost.Key, out entry);
                    Spatial spatial = entry != null && ReferenceEquals(entry.Root.Root, ghost) && entry.Spatial != null
                        ? entry.Spatial : ghost.GetComponent<Spatial>();
                    if (spatial == null)
                    {
                        continue;
                    }
                    Key key = ghost.Key;
                    buffer.Current.Add(key);
                    if (entry != null && ReferenceEquals(entry.Spatial, spatial)
                        && ReferenceEquals(entry.Root.Root, ghost) && entry.ContextIsCurrent())
                    {
                        continue;
                    }
                    SpatialInputContext input = ContextFor(ghost, spatial);
                    if (!BindInput(root, spatial, input))
                    {
                        continue;
                    }
                    _entries.TryGetValue(key, out entry);
                    if (entry != null && entry.Spatial == spatial
                        && ReferenceEquals(entry.Root.Root, ghost))
                    {
                        entry.RefreshContext(input);
                        continue;
                    }
                    if (entry != null)
                    {
                        entry.Registration.Dispose();
                        if (entry.Spatial != null)
                        {
                            entry.Spatial.UnbindComposition();
                        }
                    }
                    ISpatialSource source = Source(key);
                    IDisposable registration = Runtime.RegisterInput(
                        source, new TrackingSpatialOutput(root, spatial, Source, SceneParent));
                    _entries[key] = new Entry(root, spatial, registration, this, input);
                }
                buffer.Keys.Clear();
                buffer.Keys.AddRange(_entries.Keys);
                foreach (Key key in buffer.Keys)
                {
                    if (!buffer.Current.Contains(key))
                    {
                        Entry entry = _entries[key];
                        entry.Registration.Dispose();
                        entry.Root.SetPresentationVisible(true);
                        if (entry.Spatial != null)
                        {
                            entry.Spatial.UnbindComposition();
                        }
                        _entries.Remove(key);
                    }
                }
                buffer.Keys.Clear();
                buffer.Current.Clear();
                PruneSources();
            }
            finally
            {
                buffer.Current.Clear();
                buffer.Keys.Clear();
                _inputBuffers.Push(buffer);
            }
        }

        private bool InputsAreCurrent(IReadOnlyList<TrackedRoot> roots)
        {
            if (roots.Count != _entries.Count)
            {
                return false;
            }
            for (int index = 0; index < roots.Count; index++)
            {
                Ghost root = roots[index].Root;
                Entry entry;
                if (root == null || !_entries.TryGetValue(root.Key, out entry)
                    || !ReferenceEquals(entry.Root.Root, root) || entry.Spatial == null || !entry.ContextIsCurrent())
                {
                    return false;
                }
            }
            return true;
        }

        private void PruneSources()
        {
            // Every input retains its source port. Only extra ports can have expired consumers.
            if (_sources.Count == _entries.Count)
            {
                return;
            }
            foreach (KeyValuePair<Key, WeakReference<SourcePort>> item in _sources)
            {
                SourcePort source;
                if (!item.Value.TryGetTarget(out source))
                {
                    _deadSources.Add(item.Key);
                }
            }
            foreach (Key key in _deadSources)
            {
                _sources.Remove(key);
            }
            _deadSources.Clear();
        }

        private Pose? SceneParent(Key key)
        {
            IReadOnlyList<TrackedRoot> roots = _producerWork != null ? _cycleRoots : _phaseRoots;
            if (!_rootLookupReady && roots != null)
            {
                // Most populations have no attachments. Build the captured parent lookup only on demand.
                for (int index = 0; index < roots.Count; index++)
                {
                    TrackedRoot captured = roots[index];
                    if (captured.Root != null)
                    {
                        _trackedRoots[captured.Root.Key] = captured;
                    }
                }
                _rootLookupReady = true;
            }
            TrackedRoot root;
            if (!_trackedRoots.TryGetValue(key, out root) || !root.IsCurrent)
            {
                return null;
            }
            Spatial spatial = root.Root.GetComponent<Spatial>();
            if (spatial != null && spatial.enabled)
            {
                return null;
            }
            Transform transform = root.Root.transform;
            return new Pose(transform.position, transform.rotation);
        }

        private SpatialInputContext ContextFor(Ghost root, Spatial spatial)
        {
            FrameRegistration registration;
            if (root.Anchor != null && _anchorFrames.TryGetValue(root.Anchor, out registration) && registration.IsActive)
            {
                return new SpatialInputContext(SpatialInputBasis.FrameLocal, ReferenceSpace.Cartesian,
                    registration.Frame.Coordinates, registration.Id);
            }
            return new SpatialInputContext(SpatialInputBasis.Shared,
                _outer != null ? _outer.Frame.Space : spatial.InputContext.Space,
                _outer != null ? _outer.Frame.Coordinates : CoordinateSystem.Unity);
        }

        private Entry RefreshEntry(Key key)
        {
            Entry entry;
            if (!_entries.TryGetValue(key, out entry) || entry.Root.Root == null)
            {
                return null;
            }
            // Spatial is sealed and disallows duplicates; a live cached component cannot be replaced.
            if (entry.Spatial != null)
            {
                return entry;
            }
            Spatial current = entry.Root.Root.GetComponent<Spatial>();
            entry.Registration.Dispose();
            if (current == null)
            {
                _entries.Remove(key);
                return null;
            }
            if (!BindInput(entry.Root, current, ContextFor(entry.Root.Root, current)))
            {
                _entries.Remove(key);
                return null;
            }
            IDisposable registration = Runtime.RegisterInput(
                Source(key), new TrackingSpatialOutput(entry.Root, current, Source, SceneParent));
            Entry replacement = new Entry(entry.Root, current, registration, this, ContextFor(entry.Root.Root, current));
            _entries[key] = replacement;
            return replacement;
        }

        private Pose? ProjectObservation(SpatialSource observation)
        {
            Pose pose;
            return Runtime.TryProjectObservation(observation, out pose) ? pose : (Pose?)null;
        }

        private bool BindInput(TrackedRoot root, Spatial spatial, SpatialInputContext context)
        {
            if (!root.IsCurrent)
            {
                spatial.BindTimeSource(_timeSource);
                if (!spatial.ChangesInputBasis(context))
                {
                    spatial.BindComposition(context, _timeSource, _observePose);
                }
                return false;
            }
            if (!spatial.ChangesInputBasis(context))
            {
                spatial.BindComposition(context, _timeSource, _observePose);
                return true;
            }
            bool ignored;
            return root.TryInvoke((spatial, context), _bindInput, out ignored, ConfigureInputOperation);
        }

        private bool ConfigureInput(Ghost root, in (Spatial Spatial, SpatialInputContext Context) state)
        {
            state.Spatial.BindComposition(state.Context, _timeSource, _observePose);
            return true;
        }
    }
}
