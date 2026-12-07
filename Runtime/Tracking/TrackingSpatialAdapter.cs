using System;
using System.Collections.Generic;
using UnityEngine;

namespace Emas
{
    /// <summary>Translates locally owned tracking state into spatial source and output contracts.</summary>
    internal sealed class TrackingSpatialAdapter : IDisposable
    {
        private sealed class Entry
        {
            /// <summary>Stores the guarded tracking owner.</summary>
            internal readonly TrackedRoot Root;
            /// <summary>Stores the currently composed root component.</summary>
            internal readonly Spatial Spatial;
            /// <summary>Stores the generation-specific input registration.</summary>
            internal readonly IDisposable Registration;

            /// <summary>Retains one current input and its tracking guard.</summary>
            /// <param name="root">The current tracked root.</param>
            /// <param name="spatial">The locally owned observation component.</param>
            /// <param name="registration">The runtime input registration.</param>
            internal Entry(TrackedRoot root, Spatial spatial, IDisposable registration)
            {
                Root = root;
                Spatial = spatial;
                Registration = registration;
            }
        }

        private sealed class SourcePort : ISpatialSource
        {
            private readonly WeakReference<TrackingSpatialAdapter> _owner;
            private readonly Key _key;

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
                return entry.Spatial.CaptureSource(entry.Root.Version, false)
                    .WithAvailability(entry.Root.IsCurrent && entry.Spatial.enabled);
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
                bool current = entry.Root.TryInvoke(root =>
                {
                    entry.Spatial.PreparePresentation(evaluation, evaluation.Tick.ElapsedTime,
                        evaluation.PlaybackDelay, evaluation.Input.Coordinates, evaluation.BypassProcessing);
                    return entry.Spatial.CaptureSource(entry.Root.Version, true);
                }, out result, "Prepare spatial source");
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
                entry.Root.TryInvoke(root =>
                {
                    if (reason == SpatialResetReason.Clock)
                    {
                        entry.Spatial.ResetTime(owner._timeSource.ElapsedTime);
                    }
                    else
                    {
                        entry.Spatial.ResetPresentation();
                    }
                    return true;
                }, out ignored, "Reset spatial processing");
            }
        }

        private readonly Realm _realm;
        private readonly ITimeSource _timeSource;
        private readonly IDisposable _phase;
        private readonly Func<SpatialSource, Pose?> _observePose;
        private readonly Dictionary<Key, Entry> _entries = new Dictionary<Key, Entry>();
        private readonly Dictionary<Key, TrackedRoot> _trackedRoots = new Dictionary<Key, TrackedRoot>();
        private readonly Dictionary<Key, SourcePort> _sources = new Dictionary<Key, SourcePort>();
        private readonly Dictionary<Anchor, FrameRegistration> _anchorFrames = new Dictionary<Anchor, FrameRegistration>();
        private FrameRegistration _outer;
        private bool _disposed;

        /// <summary>Gets the independent spatial runtime owned by this composition.</summary>
        /// <value>The shared frame graph and timing API.</value>
        internal SpatialRuntime Runtime { get; }

        /// <summary>Constructs one tracking-to-spatial composition.</summary>
        /// <param name="realm">The Core tracking owner.</param>
        /// <param name="timeSource">The shared clock provider.</param>
        internal TrackingSpatialAdapter(Realm realm, ITimeSource timeSource)
        {
            _realm = realm;
            _timeSource = timeSource;
            Runtime = new SpatialRuntime(timeSource);
            _observePose = ProjectObservation;
            _phase = realm.RegisterPhase(Complete);
        }

        /// <summary>Gets a stable source port for a tracking identity.</summary>
        /// <param name="key">The identity, including one that has not appeared yet.</param>
        /// <returns>A source port that is rebound by each tracking completion boundary.</returns>
        internal ISpatialSource Source(Key key)
        {
            SourcePort source;
            if (!_sources.TryGetValue(key, out source))
            {
                source = new SourcePort(this, key);
                _sources.Add(key, source);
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
            spatial.BindComposition(ContextFor(spatial.Ghost, spatial), _timeSource, _observePose);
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
            HashSet<Anchor> current = new HashSet<Anchor>();
            foreach (Anchor anchor in _realm.Anchors)
            {
                current.Add(anchor);
                FrameRegistration registration;
                _anchorFrames.TryGetValue(anchor, out registration);
                if (registration != null && (!registration.IsActive || !ReferenceEquals(registration.Frame, anchor.ReferenceFrame)))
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
            foreach (Anchor anchor in new List<Anchor>(_anchorFrames.Keys))
            {
                if (!current.Contains(anchor))
                {
                    _anchorFrames[anchor].Dispose();
                    _anchorFrames.Remove(anchor);
                }
            }
        }

        /// <summary>Disconnects source/output adapters and the shared runtime.</summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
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
            _trackedRoots.Clear();
            _sources.Clear();
            _anchorFrames.Clear();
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
            if (context.Phase == RealmPhase.ActivationComplete)
            {
                Runtime.RefreshVisibility();
                return;
            }
            SynchronizeFrames();
            SynchronizeInputs(context.Roots);
            if (context.Phase == RealmPhase.DataReady)
            {
                Runtime.CompletePass(context.ElapsedTime, context.UtcTime);
            }
            else if (context.Phase == RealmPhase.ViewRequested && context.Requested.Root != null)
            {
                Runtime.RefreshOutput(Source(context.Requested.Root.Key), context.UseCaptured);
            }
        }

        private void SynchronizeInputs(IReadOnlyList<TrackedRoot> roots)
        {
            _trackedRoots.Clear();
            foreach (TrackedRoot root in roots)
            {
                if (root.Root != null)
                {
                    _trackedRoots[root.Root.Key] = root;
                }
            }
            HashSet<Key> current = new HashSet<Key>();
            foreach (TrackedRoot root in roots)
            {
                Ghost ghost = root.Root;
                if (ghost == null)
                {
                    continue;
                }
                Spatial spatial = ghost.GetComponent<Spatial>();
                if (spatial == null)
                {
                    continue;
                }
                Key key = ghost.Key;
                current.Add(key);
                SpatialInputContext input = ContextFor(ghost, spatial);
                spatial.BindComposition(input, _timeSource, _observePose);
                Entry entry;
                if (_entries.TryGetValue(key, out entry) && entry.Spatial == spatial
                    && ReferenceEquals(entry.Root.Root, ghost))
                {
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
                IDisposable registration = Runtime.RegisterInput(source, new TrackingSpatialOutput(root, spatial, Source, SceneParent));
                _entries[key] = new Entry(root, spatial, registration);
            }
            foreach (Key key in new List<Key>(_entries.Keys))
            {
                if (!current.Contains(key))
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
        }

        private Pose? SceneParent(Key key)
        {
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
            Spatial current = entry.Root.Root.GetComponent<Spatial>();
            if (ReferenceEquals(current, entry.Spatial))
            {
                return entry;
            }
            entry.Registration.Dispose();
            if (current == null)
            {
                _entries.Remove(key);
                return null;
            }
            current.BindComposition(ContextFor(entry.Root.Root, current), _timeSource, _observePose);
            IDisposable registration = Runtime.RegisterInput(Source(key), new TrackingSpatialOutput(entry.Root, current, Source, SceneParent));
            Entry replacement = new Entry(entry.Root, current, registration);
            _entries[key] = replacement;
            return replacement;
        }

        private Pose? ProjectObservation(SpatialSource observation)
        {
            Pose pose;
            return Runtime.TryProjectObservation(observation, out pose) ? pose : (Pose?)null;
        }
    }
}
