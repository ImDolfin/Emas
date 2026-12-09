using System;

namespace Emas
{
    /// <summary>Copies the frame graph and timing policy for a spatial pass.</summary>
    internal sealed class SpatialGraphSnapshot
    {
        /// <summary>Identifies a frame with its copied projection and connection settings.</summary>
        internal readonly struct Frame
        {
            /// <summary>Gets the registration identity shared by both runtimes.</summary>
            internal long Id
            {
                get;
            }

            /// <summary>Gets the parent registration identity, or zero for no parent.</summary>
            internal long ParentId
            {
                get;
            }

            /// <summary>Gets the source identity, or zero for a manual origin.</summary>
            internal long SourceId
            {
                get;
            }

            /// <summary>Gets the registered input interpretation.</summary>
            internal SpatialInputBasis InputBasis
            {
                get;
            }

            /// <summary>Gets the copied projection settings.</summary>
            internal FrameSnapshot Settings
            {
                get;
            }

            /// <summary>Copies a live frame without retaining its definition or source port.</summary>
            /// <param name="manager">The live frame manager.</param>
            /// <param name="resolveSource">Maps each source port to its stable identity.</param>
            internal Frame(SpatialManager manager, Func<ISpatialSource, long> resolveSource)
            {
                Id = manager.Id;
                ParentId = manager.Parent?.Id ?? 0;
                ReferenceFrame definition = manager.Frame;
                ISpatialSource source = definition.Source;
                SourceId = source != null ? resolveSource(source) : 0;
                InputBasis = manager.InputBasis;
                Settings = new FrameSnapshot(definition);
            }

            /// <summary>Compares the values that determine this graph node.</summary>
            /// <param name="other">The other node.</param>
            /// <returns>True when the nodes have identical settings and identities.</returns>
            internal bool Matches(Frame other)
            {
                return Id == other.Id && ParentId == other.ParentId && SourceId == other.SourceId
                    && InputBasis == other.InputBasis && Settings.HasSameSettings(other.Settings);
            }
        }

        private readonly Frame[] _frames;
        private readonly TimestampClock _clockMode;
        private readonly double _clockOffset;
        private readonly float _predictionTime;
        private readonly float? _playbackDelay;
        private readonly IPlaybackStrategy _customPlayback;

        /// <summary>Gets the configuration revision for completion validation.</summary>
        internal long Revision
        {
            get;
        }

        /// <summary>Gets the timeline reset revision for completion validation.</summary>
        internal long ResetRevision
        {
            get;
        }

        /// <summary>Gets whether presentation timing invokes a custom strategy.</summary>
        internal bool RequiresMainThread => _customPlayback != null;

        /// <summary>Gets the captured outer frame identity, or zero for no outer frame.</summary>
        internal long OuterId
        {
            get;
        }

        /// <summary>Gets the independent clock source identity, or zero for relative timing.</summary>
        internal long ClockSourceId
        {
            get;
        }

        /// <summary>Gets the captured radius within which inputs use processing.</summary>
        internal double? ProcessingDistance
        {
            get;
        }

        /// <summary>Gets the number of registered frames.</summary>
        internal int FrameCount => _frames.Length;

        /// <summary>Gets one captured frame.</summary>
        /// <param name="index">Its index in the snapshot.</param>
        internal Frame this[int index] => _frames[index];

        /// <summary>Takes ownership of copied frames and captures the runtime's timing values.</summary>
        /// <param name="frames">The copied frames, transferred to this snapshot.</param>
        /// <param name="revision">The candidate configuration revision.</param>
        /// <param name="resetRevision">The latest timeline reset revision.</param>
        /// <param name="outerId">The outer frame identity, or zero for no outer frame.</param>
        /// <param name="clockSourceId">The independent clock source identity, or zero for relative timing.</param>
        /// <param name="processingDistance">The processing radius, if set.</param>
        /// <param name="timing">The live timing policy to copy.</param>
        internal SpatialGraphSnapshot(Frame[] frames, long revision, long resetRevision, long outerId,
            long clockSourceId, double? processingDistance, SpatialTiming timing)
        {
            _frames = frames;
            Revision = revision;
            ResetRevision = resetRevision;
            OuterId = outerId;
            ClockSourceId = clockSourceId;
            ProcessingDistance = processingDistance;
            _clockMode = timing.ClockMode;
            _clockOffset = timing.ClockOffset;
            _predictionTime = timing.PredictionTime;
            if (timing.Playback is BufferedInterpolation buffered)
            {
                _playbackDelay = buffered.Delay;
            }
            else
            {
                _customPlayback = timing.Playback;
            }
        }

        /// <summary>Applies the copied timing values to an exclusively owned runtime.</summary>
        /// <param name="timing">The destination timing policy.</param>
        /// <param name="clockSource">The resolved independent clock port, if configured.</param>
        internal void ApplyTiming(SpatialTiming timing, ISpatialSource clockSource)
        {
            timing.ClockReference = clockSource;
            timing.ClockMode = _clockMode;
            timing.ClockOffset = _clockOffset;
            timing.PredictionTime = _predictionTime;
            timing.Playback = _playbackDelay.HasValue ? new BufferedInterpolation(_playbackDelay.Value) : _customPlayback;
        }

        /// <summary>Compares the configuration and reset revisions by their captured values.</summary>
        /// <param name="other">The previous graph capture, if any.</param>
        /// <returns>True when both captures describe the same graph and reset state.</returns>
        internal bool Matches(SpatialGraphSnapshot other)
        {
            if (other == null || ResetRevision != other.ResetRevision || OuterId != other.OuterId
                || ClockSourceId != other.ClockSourceId || ProcessingDistance != other.ProcessingDistance
                || _clockMode != other._clockMode || _clockOffset != other._clockOffset
                || _predictionTime != other._predictionTime || !Nullable.Equals(_playbackDelay, other._playbackDelay)
                || !ReferenceEquals(_customPlayback, other._customPlayback) || FrameCount != other.FrameCount)
            {
                return false;
            }
            for (int index = 0; index < _frames.Length; index++)
            {
                if (!_frames[index].Matches(other._frames[index]))
                {
                    return false;
                }
            }
            return true;
        }
    }
}
