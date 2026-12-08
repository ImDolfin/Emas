using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace Emas
{
    /// <summary>Owns frame managers and evaluates source poses before committing composed output.</summary>
    /// <remarks>All registration, processing and disposal require Unity's main thread.</remarks>
    public sealed class SpatialRuntime : IDisposable
    {
        private sealed class SourceComparer : IEqualityComparer<ISpatialSource>
        {
            /// <summary>Compares source ports by identity so user equality cannot merge sources.</summary>
            /// <param name="left">The first source.</param>
            /// <param name="right">The second source.</param>
            /// <returns>True when both references identify one port.</returns>
            public bool Equals(ISpatialSource left, ISpatialSource right)
            {
                return ReferenceEquals(left, right);
            }

            /// <summary>Hashes the source object's identity.</summary>
            /// <param name="value">The non-null source.</param>
            /// <returns>The runtime reference hash.</returns>
            public int GetHashCode(ISpatialSource value)
            {
                return RuntimeHelpers.GetHashCode(value);
            }
        }

        private sealed class SourceCapture
        {
            /// <summary>Stores the pass that captured these values.</summary>
            internal long Tick;
            /// <summary>Stores the copied accepted observation.</summary>
            internal SpatialSource Raw;
            /// <summary>Stores the copied processed value at the shared target.</summary>
            internal SpatialSource Sampled;
            /// <summary>Stores whether processing already ran in this pass.</summary>
            internal bool HasSample;
        }

        private sealed class InputRegistration : IDisposable
        {
            private readonly SpatialRuntime _runtime;
            /// <summary>Stores the source contract for this registration.</summary>
            internal readonly ISpatialSource Source;
            /// <summary>Stores the guarded scene-output contract.</summary>
            internal readonly ISpatialOutput Output;
            /// <summary>Stores whether the registration still owns its input.</summary>
            internal bool Active = true;
            /// <summary>Stores this input's copied source state for the current pass.</summary>
            internal SourceCapture Capture;

            /// <summary>Connects one input to its guarded output.</summary>
            /// <param name="runtime">The registration owner.</param>
            /// <param name="source">The value-producing port.</param>
            /// <param name="output">The output guard and writer.</param>
            internal InputRegistration(SpatialRuntime runtime, ISpatialSource source, ISpatialOutput output)
            {
                _runtime = runtime;
                Source = source;
                Output = output;
            }

            /// <summary>Releases only this input generation.</summary>
            public void Dispose()
            {
                Active = false;
                _runtime.RemoveInput(this);
            }
        }

        private readonly struct PendingOutput
        {
            /// <summary>Stores scene depth captured before any output writes.</summary>
            internal readonly int Depth;
            /// <summary>Stores the output guarded until the write phase.</summary>
            internal readonly ISpatialOutput Output;
            /// <summary>Stores the fully composed value.</summary>
            internal readonly SpatialResult Result;

            /// <summary>Defers one composed write until scene parents have been placed.</summary>
            /// <param name="output">The guarded scene writer.</param>
            /// <param name="result">The copied final placement.</param>
            internal PendingOutput(ISpatialOutput output, SpatialResult result)
            {
                Output = output;
                Result = result;
                Depth = output.SceneDepth;
            }
        }

        private const string ResolveReferenceOperation = "Resolve reference frame";
        private const string ApplyOutputOperation = "Apply spatial output";
        private const string ObserveSourceOperation = "Observe spatial source";
        private const string PrepareSourceOperation = "Prepare spatial source";
        private const string ResetTimeOperation = "Reset spatial time";

        private static readonly SourceComparer Comparer = new SourceComparer();
        private static readonly Comparison<PendingOutput> _compareOutputs = CompareOutputs;
        private readonly ITimeSource _timeSource;
        private readonly SpatialClock _clock = new SpatialClock();
        private readonly Dictionary<long, SpatialManager> _managers = new Dictionary<long, SpatialManager>();
        private readonly Dictionary<ReferenceFrame, SpatialManager> _definitions =
            new Dictionary<ReferenceFrame, SpatialManager>();
        private readonly Dictionary<SpatialManager, SpatialManager> _connections =
            new Dictionary<SpatialManager, SpatialManager>();
        private readonly List<InputRegistration> _inputs = new List<InputRegistration>();
        private readonly Dictionary<SpatialManager, ISpatialOutput> _groups = new Dictionary<SpatialManager, ISpatialOutput>();
        private readonly Dictionary<ISpatialSource, SourceCapture> _sources =
            new Dictionary<ISpatialSource, SourceCapture>(Comparer);
        private readonly Dictionary<ISpatialSource, InputRegistration> _currentInputs =
            new Dictionary<ISpatialSource, InputRegistration>(Comparer);
        private readonly Dictionary<ISpatialSource, SpatialResult> _results =
            new Dictionary<ISpatialSource, SpatialResult>(Comparer);
        private readonly HashSet<ISpatialSource> _referenced = new HashSet<ISpatialSource>(Comparer);
        private readonly List<PendingOutput> _writes = new List<PendingOutput>();
        private readonly List<Action> _pending = new List<Action>();
        private readonly List<SpatialManager> _passManagers = new List<SpatialManager>();
        private readonly List<InputRegistration> _passInputs = new List<InputRegistration>();
        private readonly List<ISpatialSource> _passKeys = new List<ISpatialSource>();
        private readonly HashSet<ISpatialSource> _passSources = new HashSet<ISpatialSource>(Comparer);
        private readonly List<ISpatialSource> _chain = new List<ISpatialSource>();
        private readonly HashSet<ISpatialSource> _visiting = new HashSet<ISpatialSource>(Comparer);
        private readonly Stack<List<InputRegistration>> _visibilitySnapshots = new Stack<List<InputRegistration>>();
        private readonly Action _applyOuter;
        private SpatialManager _outer;
        private SpatialManager _requestedOuter;
        private SpatialEvaluation _evaluation;
        private long _nextFrame;
        private long _tick;
        private bool _updating;
        private bool _applyingPending;
        private bool _resettingTime;
        private bool _disposed;
        private double? _processingDistance;

        /// <summary>Gets the timing policy independent of geometric frame selection.</summary>
        /// <value>Clock alignment and optional shared playback selection.</value>
        public SpatialTiming Timing { get; } = new SpatialTiming();

        /// <summary>Gets the selected timestamp from the last completed pass.</summary>
        /// <value>The requested source time, or null before timed input or after disposal.</value>
        public Timestamp? ProjectedTime
        {
            get; private set;
        }

        /// <summary>Gets calibrated median packet creation age for an independent Unix clock source.</summary>
        /// <value>Signed receipt-age seconds, or null without an aligned Unix clock reference.</value>
        public double? EstimatedPacketAge => _disposed ? (double?)null : _clock.EstimatedPacketAge;

        /// <summary>Gets the most recent aligned clock tick before optional buffering.</summary>
        /// <value>The immutable clock sample used by the last pass.</value>
        public SpatialTick Tick
        {
            get; private set;
        }

        /// <summary>Gets or sets the radius within which inputs use processing.</summary>
        /// <value>Positive source units, or null to process all inputs. Frame-local inputs measure local offsets.</value>
        /// <exception cref="ArgumentOutOfRangeException">The radius is nonpositive or not finite.</exception>
        /// <exception cref="ObjectDisposedException">The runtime was disposed.</exception>
        public double? ProcessingDistance
        {
            get => _processingDistance;
            set
            {
                ThrowIfDisposed();
                if (value.HasValue && (!SpatialMath.IsFinite(value.Value) || value.Value <= 0))
                {
                    throw new ArgumentOutOfRangeException(nameof(value));
                }
                _processingDistance = value;
            }
        }

        /// <summary>Creates a spatial runtime using Unity's clocks.</summary>
        public SpatialRuntime()
            : this(UnityTimeSource.Default)
        {
        }

        /// <summary>Creates a spatial runtime with a supplied clock provider.</summary>
        /// <param name="timeSource">The monotonic and UTC provider shared with its input adapters.</param>
        /// <exception cref="ArgumentNullException">The provider is null.</exception>
        public SpatialRuntime(ITimeSource timeSource)
        {
            _timeSource = timeSource ?? throw new ArgumentNullException(nameof(timeSource));
            _applyOuter = ApplyOuter;
        }

        /// <summary>Registers one definition and creates its manager.</summary>
        /// <param name="frame">The frame source/settings definition.</param>
        /// <param name="inputBasis">Shared-source reference or already-local group input.</param>
        /// <returns>A generation-specific registration handle.</returns>
        /// <exception cref="ArgumentNullException">The definition is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">The input basis is unknown.</exception>
        /// <exception cref="InvalidOperationException">The same definition already has an active registration.</exception>
        /// <exception cref="ObjectDisposedException">The runtime was disposed.</exception>
        public FrameRegistration RegisterFrame(ReferenceFrame frame, SpatialInputBasis inputBasis)
        {
            ThrowIfDisposed();
            if (frame == null)
            {
                throw new ArgumentNullException(nameof(frame));
            }
            if (inputBasis != SpatialInputBasis.Shared && inputBasis != SpatialInputBasis.FrameLocal)
            {
                throw new ArgumentOutOfRangeException(nameof(inputBasis));
            }
            SpatialManager existing;
            if (_definitions.TryGetValue(frame, out existing) && existing.Active)
            {
                throw new InvalidOperationException("A frame definition already has an active registration.");
            }
            SpatialManager manager = new SpatialManager(++_nextFrame, frame, inputBasis);
            _definitions[frame] = manager;
            _connections[manager] = null;
            Mutate(() =>
            {
                if (manager.Active)
                {
                    _managers[manager.Id] = manager;
                    _definitions[frame] = manager;
                }
            });
            return new FrameRegistration(this, manager);
        }

        /// <summary>Connects a local frame to a parent conversion stage.</summary>
        /// <param name="child">The local frame registration.</param>
        /// <param name="parent">The outer registration, or null for identity outer output.</param>
        /// <exception cref="InvalidOperationException">A registration is foreign, inactive or would form a cycle.</exception>
        /// <exception cref="ObjectDisposedException">The runtime was disposed.</exception>
        public void Connect(FrameRegistration child, FrameRegistration parent)
        {
            ThrowIfDisposed();
            SpatialManager childManager = Require(child);
            SpatialManager parentManager = parent != null ? Require(parent) : null;
            SpatialManager existing;
            if (_connections.TryGetValue(childManager, out existing) && ReferenceEquals(existing, parentManager)
                && ReferenceEquals(childManager.Parent, parentManager))
            {
                return;
            }
            for (SpatialManager current = parentManager; current != null; current = _connections[current])
            {
                if (ReferenceEquals(current, childManager))
                {
                    throw new InvalidOperationException("Spatial frame connections cannot form a cycle.");
                }
            }
            _connections[childManager] = parentManager;
            Mutate(() =>
            {
                SpatialManager requested;
                if (childManager.Active && _connections.TryGetValue(childManager, out requested))
                {
                    childManager.Parent = requested != null && requested.Active ? requested : null;
                }
            });
        }

        /// <summary>Selects the shared-source reference for direct inputs.</summary>
        /// <param name="frame">A shared-source registration, or null for identity output.</param>
        /// <exception cref="InvalidOperationException">The registration is foreign, inactive or frame-local.</exception>
        public void SetOuterFrame(FrameRegistration frame)
        {
            ThrowIfDisposed();
            SpatialManager manager = frame != null ? Require(frame) : null;
            if (manager != null && manager.InputBasis != SpatialInputBasis.Shared)
            {
                throw new InvalidOperationException("The outer reference requires shared-source input.");
            }
            if (ReferenceEquals(_requestedOuter, manager) && ReferenceEquals(_outer, manager))
            {
                return;
            }
            _requestedOuter = manager;
            Mutate(_applyOuter);
        }

        /// <summary>Reads the most recently completed local context for a registered definition.</summary>
        /// <param name="frame">The frame definition.</param>
        /// <param name="context">The copied context when available.</param>
        /// <returns>True when a live registration has captured a usable origin.</returns>
        public bool TryGetFrameContext(ReferenceFrame frame, out ProjectionContext context)
        {
            context = default(ProjectionContext);
            SpatialManager manager;
            if (!_disposed && frame != null && _definitions.TryGetValue(frame, out manager)
                && manager.Active && manager.Context.HasValue)
            {
                context = manager.Context.Value;
                return true;
            }
            return false;
        }

        /// <summary>Advances a standalone spatial runtime using its configured time provider.</summary>
        /// <remarks>Realm compositions invoke their runtime at the ordered data-completion boundary automatically.</remarks>
        /// <exception cref="InvalidOperationException">Called recursively from source processing.</exception>
        /// <exception cref="ObjectDisposedException">The runtime was disposed.</exception>
        public void Update()
        {
            ThrowIfDisposed();
            if (_updating || _applyingPending || _resettingTime)
            {
                throw new InvalidOperationException("Spatial updates cannot be reentrant.");
            }
            CompletePass(_timeSource.ElapsedTime, _timeSource.UtcTime);
        }

        /// <summary>Resets source-clock alignment and processing after an SDK clock restart.</summary>
        /// <remarks>Accepted values and configuration remain; sources reset their timestamp ordering and history.</remarks>
        /// <exception cref="ObjectDisposedException">The runtime was disposed.</exception>
        public void ResetTime()
        {
            ThrowIfDisposed();
            if (_updating || _applyingPending || _resettingTime)
            {
                _pending.Add(ResetTimeNow);
                return;
            }
            ResetTimeNow();
        }

        /// <summary>Disconnects all managers and output registrations.</summary>
        /// <remarks>Repeated disposal is safe; input sources remain application-owned.</remarks>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            foreach (SpatialManager manager in _definitions.Values)
            {
                manager.Active = false;
            }
            _managers.Clear();
            _definitions.Clear();
            _connections.Clear();
            _groups.Clear();
            _inputs.Clear();
            _currentInputs.Clear();
            _sources.Clear();
            _results.Clear();
            _referenced.Clear();
            _writes.Clear();
            _pending.Clear();
            _outer = null;
            _requestedOuter = null;
            _clock.Reset();
            Timing.ClockReference = null;
            Timing.Playback = null;
            Tick = default(SpatialTick);
            _evaluation = default(SpatialEvaluation);
            ProjectedTime = null;
        }

        /// <summary>Registers a source and its guarded output adapter.</summary>
        /// <param name="source">The value-producing source port.</param>
        /// <param name="output">The guarded scene-output port.</param>
        /// <returns>An input registration that cannot remove a replacement.</returns>
        internal IDisposable RegisterInput(ISpatialSource source, ISpatialOutput output)
        {
            ThrowIfDisposed();
            InputRegistration registration = new InputRegistration(this, source, output);
            if (_updating && _currentInputs.ContainsKey(source))
            {
                registration.Capture = CaptureFor(source);
                _currentInputs[source] = registration;
            }
            Mutate(() => _inputs.Add(registration));
            return registration;
        }

        /// <summary>Registers the scene transform representing a local group.</summary>
        /// <param name="frame">The frame-local group registration.</param>
        /// <param name="output">The guarded group scene-output port.</param>
        internal void RegisterGroup(FrameRegistration frame, ISpatialOutput output)
        {
            SpatialManager manager = Require(frame);
            Mutate(() => _groups[manager] = output);
        }

        /// <summary>Disconnects exactly the manager owned by a registration.</summary>
        /// <param name="manager">The generation-specific manager.</param>
        internal void Unregister(SpatialManager manager)
        {
            if (!manager.Active)
            {
                return;
            }
            manager.Active = false;
            if (ReferenceEquals(_requestedOuter, manager))
            {
                _requestedOuter = null;
            }
            _connections.Remove(manager);
            foreach (SpatialManager child in new List<SpatialManager>(_connections.Keys))
            {
                if (ReferenceEquals(_connections[child], manager))
                {
                    _connections[child] = null;
                }
            }
            Mutate(() =>
            {
                SpatialManager current;
                if (_managers.TryGetValue(manager.Id, out current) && ReferenceEquals(current, manager))
                {
                    _managers.Remove(manager.Id);
                    _groups.Remove(manager);
                }
                if (_definitions.TryGetValue(manager.Frame, out current) && ReferenceEquals(current, manager))
                {
                    _definitions.Remove(manager.Frame);
                }
                if (ReferenceEquals(_outer, manager))
                {
                    _outer = null;
                }
                foreach (SpatialManager child in _managers.Values)
                {
                    if (ReferenceEquals(child.Parent, manager))
                    {
                        child.Parent = null;
                    }
                }
            });
        }

        /// <summary>Samples inputs once, resolves frames, then writes final poses in scene-parent order.</summary>
        /// <param name="elapsedTime">The captured monotonic seconds.</param>
        /// <param name="utcTime">The paired UTC sample.</param>
        internal void CompletePass(double elapsedTime, Timestamp utcTime)
        {
            if (_disposed || _updating || _applyingPending || _resettingTime)
            {
                return;
            }
            ApplyPending();
            if (_disposed)
            {
                return;
            }
            _updating = true;
            try
            {
                _tick++;
                _results.Clear();
                _writes.Clear();
                _referenced.Clear();
                _currentInputs.Clear();
                List<SpatialManager> managers = _passManagers;
                managers.AddRange(_managers.Values);
                foreach (SpatialManager manager in managers)
                {
                    manager.CaptureSettings();
                    if (manager.Source != null)
                    {
                        _referenced.Add(manager.Source);
                    }
                }
                if (Timing.ClockReference != null)
                {
                    _referenced.Add(Timing.ClockReference);
                }
                _passInputs.AddRange(_inputs);
                foreach (InputRegistration input in _passInputs)
                {
                    if (input.Active)
                    {
                        input.Capture = CaptureFor(input.Source);
                        _currentInputs[input.Source] = input;
                    }
                }
                HashSet<ISpatialSource> sources = CollectSources(managers, _passSources);
                foreach (ISpatialSource source in sources)
                {
                    Observe(source);
                }
                if (_disposed)
                {
                    return;
                }
                CaptureClock(elapsedTime, utcTime);
                foreach (ISpatialSource source in _referenced)
                {
                    Sample(source, true);
                    if (_disposed)
                    {
                        return;
                    }
                }
                if (_disposed)
                {
                    return;
                }
                foreach (SpatialManager manager in managers)
                {
                    if (manager.Active)
                    {
                        SpatialSource sampled = manager.Source != null ? Sample(manager.Source, true) : default(SpatialSource);
                        InputRegistration sourceInput;
                        if (manager.Source != null && _currentInputs.TryGetValue(manager.Source, out sourceInput)
                            && sourceInput.Output.AttachmentParent != null)
                        {
                            sampled = sampled.WithAvailability(false);
                        }
                        try
                        {
                            manager.Resolve(sampled);
                        }
                        catch (Exception exception)
                        {
                            manager.Resolve(default(SpatialSource));
                            if (manager.Source != null)
                            {
                                Report(manager.Source, exception, ResolveReferenceOperation);
                            }
                        }
                    }
                }
                _passInputs.Clear();
                _passInputs.AddRange(_currentInputs.Values);
                foreach (InputRegistration input in _passInputs)
                {
                    Sample(input.Source, false, input.Capture);
                }
                foreach (InputRegistration input in _passInputs)
                {
                    InputRegistration current;
                    SourceCapture capture = input.Capture;
                    if (input.Active && capture != null && capture.Tick == _tick && capture.HasSample
                        && input.Output.AttachmentParent == null
                        && _currentInputs.TryGetValue(input.Source, out current) && ReferenceEquals(current, input))
                    {
                        _results[input.Source] = Compose(capture.Sampled);
                    }
                    else
                    {
                        ResolveChain(input.Source);
                    }
                }
                if (_disposed)
                {
                    return;
                }
                foreach (KeyValuePair<ISpatialSource, InputRegistration> item in _currentInputs)
                {
                    SpatialResult result;
                    if (item.Value.Active && _results.TryGetValue(item.Key, out result))
                    {
                        _writes.Add(new PendingOutput(item.Value.Output, result));
                    }
                }
                QueueGroups();
                // Ordinary sibling roots are already ordered. Sort only when a shallower output follows one.
                if (!WritesAreOrdered())
                {
                    _writes.Sort(_compareOutputs);
                }
                foreach (PendingOutput write in _writes)
                {
                    if (_disposed)
                    {
                        break;
                    }
                    if (write.Output.IsCurrent(write.Result.SourceVersion))
                    {
                        try
                        {
                            write.Output.Apply(write.Result);
                        }
                        catch (Exception exception)
                        {
                            write.Output.ProcessingFailed(exception, ApplyOutputOperation);
                        }
                    }
                    if (_disposed)
                    {
                        return;
                    }
                }
                _passKeys.Clear();
                _passKeys.AddRange(_sources.Keys);
                foreach (ISpatialSource source in _passKeys)
                {
                    if (!sources.Contains(source))
                    {
                        _sources.Remove(source);
                    }
                }
            }
            finally
            {
                _passManagers.Clear();
                _passInputs.Clear();
                _passKeys.Clear();
                _passSources.Clear();
                _chain.Clear();
                _visiting.Clear();
                _updating = false;
            }
        }

        /// <summary>Refreshes presentation while respecting a completed notification-time capture.</summary>
        /// <param name="source">The requested source.</param>
        /// <param name="useCaptured">True reuses existing poses without advancing processing.</param>
        internal void RefreshOutput(ISpatialSource source, bool useCaptured)
        {
            if (!useCaptured)
            {
                CompletePass(_timeSource.ElapsedTime, _timeSource.UtcTime);
            }
        }

        /// <summary>Reapplies cached visibility after views add renderers or colliders.</summary>
        internal void RefreshVisibility()
        {
            List<InputRegistration> snapshot = _visibilitySnapshots.Count > 0
                ? _visibilitySnapshots.Pop() : new List<InputRegistration>();
            snapshot.AddRange(_inputs);
            try
            {
                foreach (InputRegistration input in snapshot)
                {
                    SpatialResult result;
                    if (input.Active && _results.TryGetValue(input.Source, out result)
                        && input.Output.IsCurrent(result.SourceVersion))
                    {
                        input.Output.RefreshVisibility(result.Visible);
                    }
                }
            }
            finally
            {
                snapshot.Clear();
                _visibilitySnapshots.Push(snapshot);
            }
        }

        /// <summary>Projects an observation through completed frame contexts without sampling or processing.</summary>
        /// <param name="source">The copied accepted observation.</param>
        /// <param name="pose">The finite observed Unity pose on success.</param>
        /// <returns>True when the currently captured path permits the observation.</returns>
        internal bool TryProjectObservation(SpatialSource source, out Pose pose)
        {
            pose = default(Pose);
            SpatialSource projected = Project(source);
            Vector3 position;
            if (!projected.IsAvailable || !projected.HasPosition || projected.Context.Space != ReferenceSpace.Cartesian
                || !SpatialMath.TryToVector3(projected.Position, out position))
            {
                return false;
            }
            pose = new Pose(position, projected.HasRotation ? projected.Rotation : Quaternion.identity);
            return true;
        }

        private void CaptureClock(double elapsedTime, Timestamp utcTime)
        {
            ISpatialSource reference = Timing.ClockReference;
            _clock.SetReference(reference, Timing.ClockMode, Timing.ClockOffset);
            SpatialSource raw = reference != null ? Observe(reference) : default(SpatialSource);
            if (reference != null && !ParticipatesInClock(reference))
            {
                raw = raw.WithAvailability(false);
            }
            Timestamp? sample = NewestTime(raw, out double received);
            if (reference != null && sample.HasValue)
            {
                _clock.ObserveReference(sample.Value, received, elapsedTime, utcTime);
            }
            if (!_clock.HasUnixClock)
            {
                foreach (KeyValuePair<ISpatialSource, SourceCapture> item in _sources)
                {
                    SourceCapture source = item.Value;
                    if (source.Tick == _tick && source.Raw.IsAvailable && ParticipatesInClock(item.Key))
                    {
                        if (source.Raw.PositionTime.HasValue)
                        {
                            _clock.Observe(source.Raw.PositionTime.Value, source.Raw.PositionReceivedTime);
                        }
                        if (source.Raw.RotationTime.HasValue)
                        {
                            _clock.Observe(source.Raw.RotationTime.Value, source.Raw.RotationReceivedTime);
                        }
                    }
                }
            }
            _clock.Capture(elapsedTime);
            Tick = new SpatialTick(_tick, elapsedTime, utcTime, _clock.ProjectedTime);
            Timestamp? target = Tick.SourceTime;
            double forwardTime = 0;
            bool explicitTarget = Timing.PredictionTime > 0
                && (reference == null || sample.HasValue || !target.HasValue);
            if (explicitTarget)
            {
                forwardTime = reference != null && sample.HasValue
                    ? elapsedTime - received + Timing.PredictionTime - _clock.TimeSince(sample.Value, elapsedTime)
                    : Timing.PredictionTime;
                if (target.HasValue)
                {
                    try
                    {
                        target = target.Value.OffsetBy(forwardTime);
                    }
                    catch (OverflowException)
                    {
                        // Relative evaluation still works when the requested absolute epoch is not representable.
                        target = null;
                    }
                }
            }
            SpatialTick playback = new SpatialTick(Tick.Number, Tick.ElapsedTime, Tick.UtcTime, target);
            Timestamp? selected = Timing.Playback != null ? Timing.Playback.SelectTime(playback) : target;
            if (_disposed)
            {
                return;
            }
            ProjectedTime = selected;
            double playbackShift = target.HasValue && selected.HasValue
                ? selected.Value.ElapsedSince(target.Value) : 0;
            forwardTime += Math.Max(0d, playbackShift);
            _evaluation = _clock.Evaluation(Tick, ProjectedTime, SpatialInputContext.Identity, forwardTime,
                (float)Math.Max(0d, -playbackShift), explicitTarget || playbackShift != 0);
        }

        private SourceCapture CaptureFor(ISpatialSource source)
        {
            SourceCapture capture;
            if (!_sources.TryGetValue(source, out capture))
            {
                capture = new SourceCapture();
                _sources.Add(source, capture);
            }
            return capture;
        }

        private SpatialSource Observe(ISpatialSource source, SourceCapture capture = null)
        {
            if (_disposed)
            {
                return default(SpatialSource);
            }
            capture = capture ?? CaptureFor(source);
            if (capture.Tick != _tick)
            {
                capture.Tick = _tick;
                capture.HasSample = false;
                capture.Sampled = default(SpatialSource);
                try
                {
                    capture.Raw = source.Observe();
                }
                catch (Exception exception)
                {
                    capture.Raw = default(SpatialSource);
                    Report(source, exception, ObserveSourceOperation);
                }
            }
            return capture.Raw;
        }

        private SpatialSource Sample(ISpatialSource source, bool forceProcessing, SourceCapture capture = null)
        {
            if (_disposed)
            {
                return default(SpatialSource);
            }
            capture = capture ?? CaptureFor(source);
            if (capture.Tick == _tick && capture.HasSample)
            {
                return capture.Sampled;
            }
            SpatialSource raw = Observe(source, capture);
            if (_disposed)
            {
                return default(SpatialSource);
            }
            if (!capture.HasSample)
            {
                capture.HasSample = true;
                try
                {
                    capture.Sampled = raw.IsAvailable ? source.Sample(_evaluation.WithInput(raw.Context,
                        !forceProcessing && !_referenced.Contains(source) && IsDistant(raw))) : raw;
                }
                catch (Exception exception)
                {
                    capture.Sampled = default(SpatialSource);
                    Report(source, exception, PrepareSourceOperation);
                }
            }
            return capture.Sampled;
        }

        private bool IsDistant(SpatialSource source)
        {
            if (!_processingDistance.HasValue || !source.HasPosition)
            {
                return false;
            }
            SpatialManager manager = ManagerFor(source);
            if (manager != null && manager.Context.HasValue)
            {
                Double3 position = source.Context.Basis == SpatialInputBasis.Shared
                    && source.Context.Space == ReferenceSpace.Cartesian
                    ? source.Context.Coordinates.ToUnity(source.Position) : source.Position;
                return !manager.Context.Value.Local.IsWithinDistance(position, _processingDistance.Value);
            }
            return Double3.Distance(default(Double3), source.Position) > _processingDistance.Value;
        }

        private void ResolveChain(ISpatialSource first)
        {
            if (_results.ContainsKey(first))
            {
                return;
            }
            InputRegistration direct;
            SourceCapture prepared;
            if (_currentInputs.TryGetValue(first, out direct) && direct.Active && direct.Output.AttachmentParent == null
                && _sources.TryGetValue(first, out prepared) && prepared.Tick == _tick && prepared.HasSample)
            {
                _results[first] = Compose(prepared.Sampled);
                return;
            }
            List<ISpatialSource> chain = _chain;
            HashSet<ISpatialSource> visiting = _visiting;
            chain.Clear();
            visiting.Clear();
            ISpatialSource current = first;
            bool cycle = false;
            while (current != null && !_results.ContainsKey(current))
            {
                if (!visiting.Add(current))
                {
                    cycle = true;
                    break;
                }
                chain.Add(current);
                InputRegistration input;
                if (!_currentInputs.TryGetValue(current, out input) || !input.Active)
                {
                    break;
                }
                current = input.Output.AttachmentParent;
            }
            for (int index = chain.Count - 1; index >= 0; index--)
            {
                ISpatialSource source = chain[index];
                SpatialSource sampled = Sample(source, false);
                InputRegistration input;
                if (cycle || !_currentInputs.TryGetValue(source, out input) || !input.Active)
                {
                    _results[source] = Hidden(sampled.Version);
                    continue;
                }
                ISpatialSource parent = input.Output.AttachmentParent;
                if (parent == null)
                {
                    _results[source] = Compose(sampled);
                    continue;
                }
                SpatialResult parentResult;
                if (!_results.TryGetValue(parent, out parentResult) || !parentResult.Visible)
                {
                    Pose? sceneParent = input.Output.AttachmentWorldPose;
                    if (!sceneParent.HasValue)
                    {
                        _results[source] = Hidden(sampled.Version);
                        continue;
                    }
                    Vector3 scenePosition = sceneParent.Value.position;
                    Double3 precise = new Double3(scenePosition.x, scenePosition.y, scenePosition.z);
                    parentResult = new SpatialResult(precise, sceneParent.Value.rotation, true, true, true, 0);
                }
                Double3 position = parentResult.Position + SpatialMath.Rotate(
                    parentResult.Rotation, input.Output.AttachmentPosition);
                Quaternion rotation = parentResult.Rotation * input.Output.AttachmentRotation;
                SpatialManager parentManager = ManagerFor(Sample(parent, false));
                bool visible = parentManager == null || parentManager.IsWithinOutputRange(position);
                Vector3 ignored;
                visible &= SpatialMath.TryToVector3(position, out ignored);
                _results[source] = new SpatialResult(position, rotation, true, true, visible, sampled.Version);
            }
        }

        private SpatialResult Compose(SpatialSource sampled)
        {
            SpatialSource projected = Project(sampled);
            bool hasPose = projected.IsAvailable && projected.HasPosition
                && projected.Context.Space == ReferenceSpace.Cartesian;
            SpatialSource rangeInput = new SpatialSource(sampled.ObservationPosition,
                sampled.HasRotation ? sampled.Rotation : (Quaternion?)null, sampled.Context,
                sampled.PositionTime, sampled.RotationTime, sampled.PositionReceivedTime,
                sampled.RotationReceivedTime, sampled.Version, sampled.RotationSpace, sampled.EarthCenteredBodyAxes);
            SpatialSource rangeObservation = Project(rangeInput, false);
            Vector3 ignored;
            bool observationVisible = rangeObservation.IsAvailable && rangeObservation.HasPosition
                && SpatialMath.TryToVector3(rangeObservation.Position, out ignored);
            bool visible = hasPose && observationVisible && SpatialMath.TryToVector3(projected.Position, out ignored);
            return new SpatialResult(projected.Position, projected.Rotation, hasPose, projected.HasRotation,
                visible, sampled.Version, observationVisible);
        }

        private SpatialSource Project(SpatialSource source, bool includeRotation = true)
        {
            if (source.HasRotation && source.Context.Space == ReferenceSpace.Cartesian
                && source.RotationSpace != RotationSpace.Source)
            {
                return default(SpatialSource);
            }
            try
            {
                return ProjectValue(source, includeRotation);
            }
            catch (ArgumentOutOfRangeException)
            {
                // Finite source coordinates can overflow while composing a group. Hide only that input.
                return default(SpatialSource);
            }
        }

        private SpatialSource ProjectValue(SpatialSource source, bool includeRotation)
        {
            SpatialManager manager = ManagerFor(source);
            if (manager != null)
            {
                return manager.Project(source, includeRotation: includeRotation);
            }
            if (source.Context.Basis == SpatialInputBasis.FrameLocal || !source.IsAvailable
                || !source.HasPosition || source.Context.Space != ReferenceSpace.Cartesian
                || (source.HasRotation && source.RotationSpace != RotationSpace.Source))
            {
                return default(SpatialSource);
            }
            return new SpatialSource(source.Context.Coordinates.ToUnity(source.Position),
                includeRotation && source.HasRotation ? source.Context.Coordinates.ToUnityRotation(source.Rotation)
                    : (Quaternion?)null,
                SpatialInputContext.Identity, source.PositionTime, source.RotationTime,
                source.PositionReceivedTime, source.RotationReceivedTime, source.Version);
        }

        private SpatialManager ManagerFor(SpatialSource source)
        {
            if (source.Context.Basis == SpatialInputBasis.FrameLocal)
            {
                SpatialManager manager;
                return _managers.TryGetValue(source.Context.FrameId, out manager) && manager.Active ? manager : null;
            }
            return _outer;
        }

        private void QueueGroups()
        {
            foreach (KeyValuePair<SpatialManager, ISpatialOutput> group in _groups)
            {
                SpatialManager manager = group.Key;
                if (!manager.Active)
                {
                    continue;
                }
                SpatialSource source = manager.Project(new SpatialSource(default(Double3), Quaternion.identity,
                    new SpatialInputContext(SpatialInputBasis.FrameLocal, ReferenceSpace.Cartesian,
                        CoordinateSystem.Unity, manager.Id)), true);
                _writes.Add(new PendingOutput(group.Value, new SpatialResult(source.Position, source.Rotation,
                    source.HasPosition, source.HasRotation,
                    source.IsAvailable && source.Context.Space == ReferenceSpace.Cartesian,
                    manager.Id)));
            }
        }

        private HashSet<ISpatialSource> CollectSources(List<SpatialManager> managers, HashSet<ISpatialSource> sources)
        {
            sources.Clear();
            foreach (InputRegistration input in _inputs)
            {
                if (input.Active)
                {
                    sources.Add(input.Source);
                }
            }
            foreach (SpatialManager manager in managers)
            {
                if (manager.Active)
                {
                    manager.CaptureSettings();
                    if (manager.Source != null)
                    {
                        sources.Add(manager.Source);
                    }
                }
            }
            if (Timing.ClockReference != null)
            {
                sources.Add(Timing.ClockReference);
            }
            return sources;
        }

        private SpatialManager Require(FrameRegistration registration)
        {
            if (registration == null || !registration.IsActive)
            {
                throw new InvalidOperationException("A live frame registration is required.");
            }
            if (!ReferenceEquals(registration.Owner, this))
            {
                throw new InvalidOperationException("The frame belongs to another spatial runtime.");
            }
            return registration.Manager;
        }

        private void RemoveInput(InputRegistration registration)
        {
            Mutate(() => _inputs.Remove(registration));
        }

        private bool ParticipatesInClock(ISpatialSource source)
        {
            InputRegistration input;
            return !_currentInputs.TryGetValue(source, out input) || input.Output.AttachmentParent == null;
        }

        private void Report(ISpatialSource source, Exception error, string operation)
        {
            InputRegistration input;
            if (_currentInputs.TryGetValue(source, out input) && input.Active)
            {
                input.Output.ProcessingFailed(error, operation);
            }
        }

        private void Mutate(Action action)
        {
            if (_disposed)
            {
                return;
            }
            if (_updating)
            {
                _pending.Add(action);
            }
            else
            {
                action();
            }
        }

        private void ResetTimeNow()
        {
            if (_disposed)
            {
                return;
            }
            _resettingTime = true;
            try
            {
                _clock.Reset();
                ProjectedTime = null;
                HashSet<ISpatialSource> sources = CollectSources(new List<SpatialManager>(_managers.Values),
                    new HashSet<ISpatialSource>(Comparer));
                foreach (ISpatialSource source in sources)
                {
                    try
                    {
                        source.Reset(SpatialResetReason.Clock);
                    }
                    catch (Exception exception)
                    {
                        Report(source, exception, ResetTimeOperation);
                    }
                    if (_disposed)
                    {
                        return;
                    }
                }
                _sources.Clear();
                _results.Clear();
            }
            finally
            {
                _resettingTime = false;
            }
        }

        private void ApplyPending()
        {
            if (_pending.Count == 0)
            {
                return;
            }
            Action[] pending = _pending.ToArray();
            _pending.Clear();
            _applyingPending = true;
            try
            {
                foreach (Action action in pending)
                {
                    if (_disposed)
                    {
                        break;
                    }
                    action();
                }
            }
            finally
            {
                _applyingPending = false;
            }
        }

        private void ApplyOuter()
        {
            _outer = _requestedOuter != null && _requestedOuter.Active ? _requestedOuter : null;
        }

        private bool WritesAreOrdered()
        {
            int previous = int.MinValue;
            for (int index = 0; index < _writes.Count; index++)
            {
                int depth = _writes[index].Depth;
                if (depth < previous)
                {
                    return false;
                }
                previous = depth;
            }
            return true;
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(SpatialRuntime));
            }
        }

        private static Timestamp? NewestTime(SpatialSource source, out double received)
        {
            bool rotation = source.RotationTime.HasValue && (!source.PositionTime.HasValue
                || source.RotationTime.Value.CompareTo(source.PositionTime.Value) > 0);
            received = rotation ? source.RotationReceivedTime : source.PositionReceivedTime;
            if (source.PositionTime.HasValue
                && EqualityComparer<Timestamp?>.Default.Equals(source.PositionTime, source.RotationTime))
            {
                received = Math.Min(source.PositionReceivedTime, source.RotationReceivedTime);
            }
            return source.IsAvailable ? (rotation ? source.RotationTime : source.PositionTime) : null;
        }

        private static SpatialResult Hidden(long version)
        {
            return new SpatialResult(default(Double3), Quaternion.identity, false, false, false,
                version, observationVisible: false);
        }

        private static int CompareOutputs(PendingOutput left, PendingOutput right)
        {
            return left.Depth.CompareTo(right.Depth);
        }
    }
}
