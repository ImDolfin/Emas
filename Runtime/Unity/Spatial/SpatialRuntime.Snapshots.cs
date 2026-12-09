using System;
using System.Collections.Generic;

namespace Emas
{
    public sealed partial class SpatialRuntime
    {
        private SpatialGraphSnapshot _capturedGraph;
        private SpatialGraphSnapshot _appliedGraph;
        private long _resetRevision;

        /// <summary>Routes explicit updates through the owning main-thread composition.</summary>
        /// <param name="handler">The input publication and completion handler.</param>
        internal void SetUpdateHandler(Action handler)
        {
            _updateHandler = handler;
        }

        /// <summary>Copies the live graph before handing it to the computation owner.</summary>
        /// <param name="resolveSource">Maps each reference and clock port to its stable nonzero identity.</param>
        /// <returns>The current graph snapshot, reused when settings and reset state match.</returns>
        internal SpatialGraphSnapshot CaptureGraph(Func<ISpatialSource, long> resolveSource)
        {
            ThrowIfDisposed();
            ApplyPending();
            SpatialGraphSnapshot.Frame[] frames = new SpatialGraphSnapshot.Frame[_managers.Count];
            int index = 0;
            foreach (SpatialManager manager in _managers.Values)
            {
                frames[index++] = new SpatialGraphSnapshot.Frame(manager, resolveSource);
            }
            ISpatialSource clock = Timing.ClockReference;
            long clockSourceId = clock != null ? resolveSource(clock) : 0;
            SpatialGraphSnapshot graph = new SpatialGraphSnapshot(frames, (_capturedGraph?.Revision ?? 0) + 1,
                _resetRevision, _outer?.Id ?? 0, clockSourceId, _processingDistance, Timing);
            if (!graph.Matches(_capturedGraph))
            {
                _capturedGraph = graph;
            }
            return _capturedGraph;
        }

        /// <summary>Installs a graph in the exclusively owned computation runtime.</summary>
        /// <param name="graph">The configuration to evaluate.</param>
        /// <param name="resolveSource">Resolves captured identities to computation-owned source ports.</param>
        internal void ApplyGraph(SpatialGraphSnapshot graph, Func<long, ISpatialSource> resolveSource)
        {
            ThrowIfDisposed();
            ISpatialSource clock = graph.ClockSourceId != 0 ? resolveSource(graph.ClockSourceId) : null;
            if (ReferenceEquals(graph, _appliedGraph))
            {
                Timing.ClockReference = clock;
                ApplyFrameSources(graph, resolveSource);
                return;
            }

            ApplyFrameGraph(graph);
            ApplyFrameSources(graph, resolveSource);
            graph.ApplyTiming(Timing, clock);
            _processingDistance = graph.ProcessingDistance;
            if (graph.ResetRevision != (_appliedGraph?.ResetRevision ?? 0))
            {
                // Source resets are staged before accepting new observations for this pass.
                _clock.Reset();
                ProjectedTime = null;
                EstimatedPacketAge = null;
                _sources.Clear();
                _results.Clear();
            }
            _appliedGraph = graph;
        }

        /// <summary>Registers or replaces a computation output for an imported frame.</summary>
        /// <param name="frameId">The captured frame registration identity.</param>
        /// <param name="output">The computation-owned group output port.</param>
        internal void RegisterGroup(long frameId, ISpatialOutput output)
        {
            _groups[_managers[frameId]] = output;
        }

        /// <summary>Copies completed projection and timing values from the computation runtime.</summary>
        /// <returns>The completed state without source ports or live frame definitions.</returns>
        internal SpatialRuntimeSnapshot CaptureCompleted()
        {
            SpatialManager.Completed[] frames = new SpatialManager.Completed[_managers.Count];
            int index = 0;
            foreach (SpatialManager manager in _managers.Values)
            {
                frames[index++] = new SpatialManager.Completed(manager);
            }
            return new SpatialRuntimeSnapshot(frames, _appliedGraph?.Revision ?? 0,
                _appliedGraph?.ResetRevision ?? _resetRevision, Tick, ProjectedTime, EstimatedPacketAge);
        }

        /// <summary>Imports a validated completed pass into the live runtime's read state.</summary>
        /// <param name="completed">The completed state for the current graph and reset revisions.</param>
        internal void ApplyCompleted(SpatialRuntimeSnapshot completed)
        {
            Tick = completed.Tick;
            _tick = Math.Max(_tick, Tick.Number);
            ProjectedTime = completed.ProjectedTime;
            EstimatedPacketAge = completed.EstimatedPacketAge;
            for (int index = 0; index < completed.FrameCount; index++)
            {
                SpatialManager.Completed frame = completed[index];
                if (_managers.TryGetValue(frame.Id, out SpatialManager manager) && manager.Active)
                {
                    frame.ApplyTo(manager);
                }
            }
        }

        private void ApplyFrameGraph(SpatialGraphSnapshot graph)
        {
            HashSet<long> ids = new HashSet<long>();
            for (int index = 0; index < graph.FrameCount; index++)
            {
                SpatialGraphSnapshot.Frame frame = graph[index];
                ids.Add(frame.Id);
                if (!_managers.ContainsKey(frame.Id))
                {
                    _managers.Add(frame.Id, new SpatialManager(frame.Id, null, frame.InputBasis));
                }
            }

            foreach (long id in new List<long>(_managers.Keys))
            {
                if (!ids.Contains(id))
                {
                    _groups.Remove(_managers[id]);
                    _managers.Remove(id);
                }
            }
            for (int index = 0; index < graph.FrameCount; index++)
            {
                SpatialGraphSnapshot.Frame frame = graph[index];
                _managers[frame.Id].Parent = frame.ParentId != 0 ? _managers[frame.ParentId] : null;
            }
            _outer = graph.OuterId != 0 ? _managers[graph.OuterId] : null;
        }

        private void ApplyFrameSources(SpatialGraphSnapshot graph, Func<long, ISpatialSource> resolveSource)
        {
            for (int index = 0; index < graph.FrameCount; index++)
            {
                SpatialGraphSnapshot.Frame frame = graph[index];
                ISpatialSource source = frame.SourceId != 0 ? resolveSource(frame.SourceId) : null;
                _managers[frame.Id].SetSettings(frame.Settings, source);
            }
        }
    }
}
