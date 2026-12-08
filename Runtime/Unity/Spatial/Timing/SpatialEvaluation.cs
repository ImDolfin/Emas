using System;

namespace Emas
{
    /// <summary>Provides one immutable requested playback time and precise source-clock conversion.</summary>
    public readonly struct SpatialEvaluation
    {
        private readonly Timestamp? _anchor;
        private readonly double _localAnchor;
        private readonly double _alignmentOffset;
        private readonly double _forwardTime;

        /// <summary>Gets the shared aligned clock capture.</summary>
        /// <value>The same tick for every source in one presentation pass.</value>
        public SpatialTick Tick
        {
            get;
        }

        /// <summary>Gets the requested source timestamp after playback selection.</summary>
        /// <value>The common presentation timestamp, or null before timed input.</value>
        public Timestamp? RequestedTime
        {
            get;
        }

        /// <summary>Gets the source coordinate conventions for this evaluation.</summary>
        /// <value>The input's declared basis, independent of any tracking host.</value>
        public SpatialInputContext Input
        {
            get;
        }

        /// <summary>Gets the deliberate buffered playback interval.</summary>
        /// <value>Nonnegative seconds selected by a playback strategy; zero for immediate playback.</value>
        public float PlaybackDelay
        {
            get;
        }

        /// <summary>Gets whether source-clock alignment is available.</summary>
        /// <value>True when timed observations establish a shared source target.</value>
        public bool HasReference => _anchor.HasValue;

        /// <summary>Gets whether explicit playback selection can require sampling older peer history.</summary>
        /// <value>True for buffered or explicitly retargeted playback.</value>
        public bool HasManualPrediction
        {
            get;
        }

        /// <summary>Gets whether this input should copy raw data outside the processing radius.</summary>
        /// <value>True bypasses filtering, buffering, prediction and smoothing for this input.</value>
        public bool BypassProcessing
        {
            get;
        }

        /// <summary>Creates an evaluation from an already aligned source tick.</summary>
        /// <param name="tick">The captured clock tick.</param>
        /// <param name="requestedTime">The requested playback time.</param>
        /// <param name="input">The input coordinate conventions.</param>
        public SpatialEvaluation(SpatialTick tick, Timestamp? requestedTime, SpatialInputContext input)
            : this(tick, requestedTime, input, tick.SourceTime, tick.ElapsedTime, 0,
                Math.Max(0d, TargetShift(tick, requestedTime)), TargetShift(tick, requestedTime) != 0,
                playbackDelay: (float)Math.Max(0d, -TargetShift(tick, requestedTime)))
        {
        }

        /// <summary>Captures clock alignment without retaining a live clock object.</summary>
        /// <param name="tick">The shared clock capture.</param>
        /// <param name="requestedTime">The selected playback target.</param>
        /// <param name="input">The input basis.</param>
        /// <param name="anchor">The source alignment timestamp.</param>
        /// <param name="localAnchor">The paired monotonic alignment seconds.</param>
        /// <param name="alignmentOffset">The source-to-local alignment offset.</param>
        /// <param name="forwardTime">The selected forward interval.</param>
        /// <param name="manualPrediction">Whether shared forward timing was explicitly selected.</param>
        /// <param name="bypassProcessing">Whether this source must copy accepted input outside the processing radius.</param>
        /// <param name="playbackDelay">The selected buffered interval, applied once by history sampling.</param>
        internal SpatialEvaluation(SpatialTick tick, Timestamp? requestedTime, SpatialInputContext input,
            Timestamp? anchor, double localAnchor, double alignmentOffset, double forwardTime, bool manualPrediction,
            bool bypassProcessing = false, float playbackDelay = 0)
        {
            Tick = tick;
            RequestedTime = requestedTime;
            Input = input;
            _anchor = anchor;
            _localAnchor = localAnchor;
            _alignmentOffset = alignmentOffset;
            PlaybackDelay = playbackDelay;
            _forwardTime = forwardTime;
            HasManualPrediction = manualPrediction;
            BypassProcessing = bypassProcessing;
        }

        /// <summary>Gets the nonnegative age of an observation at the requested processing time.</summary>
        /// <param name="sampleTime">The SDK sample timestamp, when available.</param>
        /// <param name="receivedTime">Monotonic receipt seconds.</param>
        /// <param name="localTime">Monotonic evaluation seconds.</param>
        /// <returns>Seconds after the observation; zero for a future sample.</returns>
        public double Age(Timestamp? sampleTime, double receivedTime, double localTime)
        {
            double age = sampleTime.HasValue && _anchor.HasValue
                ? localTime - _localAnchor - _alignmentOffset - sampleTime.Value.ElapsedSince(_anchor.Value)
                : localTime - receivedTime;
            return Math.Max(0d, age);
        }

        /// <summary>Gets the signed offset from a timestamp to a playback target.</summary>
        /// <param name="sampleTime">The SDK sample timestamp.</param>
        /// <param name="localTime">Monotonic target seconds.</param>
        /// <param name="delay">The deliberate playback delay in seconds.</param>
        /// <returns>Signed seconds; negative values request retained history.</returns>
        public double OffsetFrom(Timestamp sampleTime, double localTime, double delay)
        {
            return (_anchor.HasValue ? localTime - _localAnchor - _alignmentOffset
                - sampleTime.ElapsedSince(_anchor.Value) : 0d) - delay;
        }

        /// <summary>Gets the monotonic target including shared forward selection.</summary>
        /// <param name="localTime">The captured monotonic seconds.</param>
        /// <returns>The forward-adjusted target in the same local clock domain.</returns>
        public double PredictionTimestamp(double localTime)
        {
            return localTime + _forwardTime;
        }

        /// <summary>Copies the evaluation for another input coordinate context.</summary>
        /// <param name="input">The other input's basis.</param>
        /// <param name="bypassProcessing">Whether this input must bypass presentation processing.</param>
        /// <returns>The same clock and requested time with the supplied basis.</returns>
        internal SpatialEvaluation WithInput(SpatialInputContext input, bool bypassProcessing = false)
        {
            return new SpatialEvaluation(Tick, RequestedTime, input, _anchor, _localAnchor, _alignmentOffset,
                _forwardTime, HasManualPrediction, bypassProcessing, PlaybackDelay);
        }

        private static double TargetShift(SpatialTick tick, Timestamp? requestedTime)
        {
            return requestedTime.HasValue && tick.SourceTime.HasValue
                ? requestedTime.Value.ElapsedSince(tick.SourceTime.Value) : 0;
        }
    }
}
