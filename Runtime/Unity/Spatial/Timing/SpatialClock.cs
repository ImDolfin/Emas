using System;

namespace Emas
{
    /// <summary>Aligns Unix packet ages or an arbitrary source epoch with monotonic presentation time.</summary>
    internal sealed class SpatialClock
    {
        private const int OffsetCapacity = 31;
        private const double AutomaticUnixClockWindowSeconds = 86400d;

        private readonly double[] _offsets = new double[OffsetCapacity];
        private readonly double[] _ages = new double[OffsetCapacity];
        private readonly double[] _sortedOffsets = new double[OffsetCapacity];
        private ISpatialSource _reference;
        private bool _hasAnchor;
        private Timestamp _sourceAnchor;
        private double _localAnchor;
        private Timestamp? _referenceSample;
        private int _offsetCount;
        private int _offsetIndex;
        private double _medianOffset;
        private double _medianAge;
        private TimestampClock _clockMode;
        private double _clockOffset;
        private bool _hasClockKind;
        private bool _usingUnixTime;
        private double _continuityOffset;
        private double? _previousProjection;

        /// <summary>Gets whether an independent clock source was selected.</summary>
        internal bool HasReference => !ReferenceEquals(_reference, null);

        /// <summary>Gets whether the selected source is aligned to UTC.</summary>
        internal bool HasUnixClock => HasReference && _usingUnixTime;

        /// <summary>Gets the aligned source target before optional buffered playback.</summary>
        internal Timestamp? ProjectedTime
        {
            get; private set;
        }

        /// <summary>Gets median packet creation age in seconds for the selected Unix clock.</summary>
        internal double? EstimatedPacketAge => HasUnixClock && _offsetCount > 0
            ? _medianAge + _clockOffset : (double?)null;

        private double AlignmentOffset => _medianOffset - (_usingUnixTime ? _medianAge + _clockOffset : 0d);

        /// <summary>Selects an independent clock source and resets changed alignment policy.</summary>
        /// <param name="reference">The source port, or null for relative alignment.</param>
        /// <param name="clockMode">UTC, simulation or automatically detected timestamps.</param>
        /// <param name="clockOffset">Signed UTC calibration seconds.</param>
        internal void SetReference(ISpatialSource reference, TimestampClock clockMode, double clockOffset)
        {
            if (!ReferenceEquals(_reference, reference) || _clockMode != clockMode || _clockOffset != clockOffset)
            {
                // A new reference or calibration starts fresh alignment. Reset the timeline floor
                // too, so a negative calibration edit can take effect on the next pass.
                Reset();
                _reference = reference;
                _clockMode = clockMode;
                _clockOffset = clockOffset;
            }
        }

        /// <summary>Advances relative epoch alignment from one timed receipt.</summary>
        /// <param name="sampleTime">The SDK creation timestamp.</param>
        /// <param name="receivedTime">Monotonic receipt seconds.</param>
        internal void Observe(Timestamp sampleTime, double receivedTime)
        {
            if (HasUnixClock)
            {
                return;
            }

            // A smaller arrival-minus-source offset can only advance the estimated SDK clock.
            // Slower packets must not move that clock backwards or reset every entity's extrapolation age.
            if (!_hasAnchor || sampleTime.ElapsedSince(_sourceAnchor) > receivedTime - _localAnchor)
            {
                _sourceAnchor = sampleTime;
                _localAnchor = receivedTime;
                _hasAnchor = true;
            }
        }

        /// <summary>Captures aligned source time without presentation lead or buffering.</summary>
        /// <param name="localTime">Monotonic pass time.</param>
        internal void Capture(double localTime)
        {
            ProjectedTime = null;
            if (!_hasAnchor)
            {
                _previousProjection = null;
                return;
            }
            double aligned = localTime - _localAnchor - AlignmentOffset;
            double continuous = HasUnixClock && _previousProjection.HasValue
                ? Math.Max(aligned, _previousProjection.Value) : aligned;
            _continuityOffset = continuous - aligned;
            _previousProjection = continuous;
            try
            {
                ProjectedTime = _sourceAnchor.OffsetBy(continuous);
            }
            catch (OverflowException)
            {
                // Extreme timestamps can still be sampled using relative differences.
            }
        }

        /// <summary>Copies alignment and the runtime's selected presentation policy into one value.</summary>
        /// <param name="tick">The aligned clock capture.</param>
        /// <param name="requestedTime">The requested source timestamp.</param>
        /// <param name="input">The input coordinate conventions.</param>
        /// <param name="forwardTime">Signed lead from the aligned tick, before deliberate buffering.</param>
        /// <param name="playbackDelay">The deliberate buffered interval in seconds.</param>
        /// <param name="manualPrediction">Whether the requested time overrides automatic age.</param>
        /// <returns>A copied evaluation without a live clock reference.</returns>
        internal SpatialEvaluation Evaluation(SpatialTick tick, Timestamp? requestedTime, SpatialInputContext input,
            double forwardTime, float playbackDelay, bool manualPrediction)
        {
            return new SpatialEvaluation(tick, requestedTime, input, _hasAnchor ? _sourceAnchor : (Timestamp?)null,
                _localAnchor, AlignmentOffset, _continuityOffset + forwardTime, manualPrediction, playbackDelay: playbackDelay);
        }

        /// <summary>Measures signed source-clock age without constructing an absolute target timestamp.</summary>
        /// <param name="sampleTime">The source timestamp to compare.</param>
        /// <param name="localTime">Monotonic capture seconds.</param>
        /// <returns>Seconds from the source timestamp to the captured aligned clock.</returns>
        internal double TimeSince(Timestamp sampleTime, double localTime)
        {
            return localTime - _localAnchor - AlignmentOffset + _continuityOffset
                - sampleTime.ElapsedSince(_sourceAnchor);
        }

        /// <summary>Clears alignment and packet-age calibration after a clock restart.</summary>
        internal void Reset()
        {
            _hasAnchor = false;
            _reference = null;
            _referenceSample = null;
            _offsetCount = 0;
            _offsetIndex = 0;
            _medianOffset = 0;
            _medianAge = 0;
            _hasClockKind = false;
            _usingUnixTime = false;
            _clockOffset = 0;
            _continuityOffset = 0;
            _previousProjection = null;
            ProjectedTime = null;
        }

        /// <summary>Calibrates an independent clock using the paired monotonic and UTC capture.</summary>
        /// <param name="sampleTime">The newest reference creation timestamp.</param>
        /// <param name="receivedTime">Its monotonic receipt seconds.</param>
        /// <param name="localTime">The paired current monotonic seconds.</param>
        /// <param name="utcTime">The UTC sample captured with localTime.</param>
        internal void ObserveReference(Timestamp sampleTime, double receivedTime, double localTime, Timestamp utcTime)
        {
            if (!_hasClockKind)
            {
                // Epoch-free simulation clocks remain supported. The explicit modes avoid
                // ambiguity for old recordings or simulation values that resemble current UTC.
                _usingUnixTime = _clockMode == TimestampClock.Unix
                    || (_clockMode == TimestampClock.Automatic
                        && Math.Abs(utcTime.ElapsedSince(sampleTime) + _clockOffset) <= AutomaticUnixClockWindowSeconds);
                _hasClockKind = true;
            }

            if (!_usingUnixTime)
            {
                Observe(sampleTime, receivedTime);
                return;
            }

            // Repeated reads, view requests and duplicate channels must not reweight one packet.
            if (_referenceSample.HasValue && sampleTime.CompareTo(_referenceSample.Value) <= 0)
            {
                return;
            }

            if (!_hasAnchor)
            {
                _sourceAnchor = sampleTime;
                _localAnchor = receivedTime;
                _hasAnchor = true;
            }

            _referenceSample = sampleTime;
            // Subtract timestamp parts first. Large simulation epochs retain their fractional precision.
            _offsets[_offsetIndex] = (receivedTime - _localAnchor) - sampleTime.ElapsedSince(_sourceAnchor);
            // Pair UTC with the monotonic capture time, then recover UTC at the actual setter receipt.
            // The two medians share packets: subtracting median age removes transport delay from alignment.
            _ages[_offsetIndex] = utcTime.ElapsedSince(sampleTime) + receivedTime - localTime;
            _offsetIndex = (_offsetIndex + 1) % OffsetCapacity;
            _offsetCount = Math.Min(_offsetCount + 1, OffsetCapacity);
            _medianOffset = Median(_offsets);
            _medianAge = Median(_ages);
        }

        private double Median(double[] values)
        {
            Array.Copy(values, _sortedOffsets, _offsetCount);
            // The window is small and fixed. Insertion sort avoids comparer/delegate
            // allocations made by Mono's generic array-sort path on every received packet.
            for (int index = 1; index < _offsetCount; index++)
            {
                double value = _sortedOffsets[index];
                int before = index - 1;
                while (before >= 0 && _sortedOffsets[before] > value)
                {
                    _sortedOffsets[before + 1] = _sortedOffsets[before];
                    before--;
                }

                _sortedOffsets[before + 1] = value;
            }
            int middle = _offsetCount / 2;
            return _offsetCount % 2 == 0
                ? _sortedOffsets[middle - 1] * 0.5d + _sortedOffsets[middle] * 0.5d : _sortedOffsets[middle];
        }
    }
}
