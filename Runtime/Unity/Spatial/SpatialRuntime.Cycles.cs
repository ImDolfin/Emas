using System;
using System.Collections.Generic;

namespace Emas
{
    public sealed partial class SpatialRuntime
    {
        private Func<ISpatialSource, bool> _cycleIsReady;
        private ISpatialSource _cycleReference;
        private double _cycleElapsedTime;
        private Timestamp _cycleUtcTime;
        private bool _cycleEvaluationFrozen;

        /// <summary>Starts one computation cycle before detached input packets are published.</summary>
        /// <param name="elapsedTime">The monotonic capture in seconds.</param>
        /// <param name="utcTime">The UTC sample paired with the monotonic capture.</param>
        /// <param name="primaryReference">The frame source used when no separate clock is configured.</param>
        /// <param name="isReady">Checks whether a port can be read in this cycle.</param>
        /// <exception cref="ArgumentNullException">The readiness check is null.</exception>
        /// <exception cref="InvalidOperationException">Another pass is active.</exception>
        /// <exception cref="ObjectDisposedException">The runtime has been disposed.</exception>
        internal void BeginCycle(double elapsedTime, Timestamp utcTime, ISpatialSource primaryReference,
            Func<ISpatialSource, bool> isReady)
        {
            ThrowIfDisposed();
            if (isReady == null)
            {
                throw new ArgumentNullException(nameof(isReady));
            }
            if (_updating || _applyingPending || _resettingTime)
            {
                throw new InvalidOperationException("Spatial updates cannot be reentrant.");
            }

            ApplyPending();
            ThrowIfDisposed();
            _updating = true;
            _cycleIsReady = isReady;
            _cycleElapsedTime = elapsedTime;
            _cycleUtcTime = utcTime;
            _cycleReference = Timing.ClockReference ?? primaryReference;
            try
            {
                InitializePass();
                if (_cycleReference != null)
                {
                    _passSources.Add(_cycleReference);
                    _referenced.Add(_cycleReference);
                }
            }
            catch
            {
                CancelCycle();
                throw;
            }
        }

        /// <summary>Observes a published input and processes it once the common evaluation is known.</summary>
        /// <param name="source">The port whose cycle packet is ready.</param>
        internal void ProcessSource(ISpatialSource source)
        {
            if (_cycleIsReady == null || source == null || !_passSources.Contains(source) || !_cycleIsReady(source))
            {
                return;
            }

            Observe(source);
            if (_cycleEvaluationFrozen)
            {
                PrepareCycleSource(source);
                return;
            }

            if (HasUsableCycleReference() && ReferencesAreReady() && PrepareCycle(alignOnlyWithReference: true))
            {
                foreach (InputRegistration input in _currentInputs.Values)
                {
                    if (_cycleIsReady(input.Source))
                    {
                        PrepareCycleSource(input.Source);
                    }
                }
            }
        }

        /// <summary>Seals input, fills any remaining samples and completes the cycle's composed output.</summary>
        internal void FinishCycle()
        {
            if (_cycleIsReady == null)
            {
                return;
            }

            try
            {
                if (!_cycleEvaluationFrozen)
                {
                    foreach (ISpatialSource source in _passSources)
                    {
                        Observe(source);
                    }
                    if (!PrepareCycle(alignOnlyWithReference: HasUsableCycleReference()))
                    {
                        return;
                    }
                }
                CompletePreparedPass();
            }
            finally
            {
                EndPass();
            }
        }

        /// <summary>Ends an unfinished cycle without writing output. Accepted observations remain in history.</summary>
        internal void CancelCycle()
        {
            if (_cycleIsReady == null)
            {
                return;
            }

            _results.Clear();
            _writes.Clear();
            if (!_disposed)
            {
                PruneSourceCaptures();
            }
            EndPass();
        }

        private bool HasUsableCycleReference()
        {
            ISpatialSource reference = _cycleReference;
            return reference != null && _cycleIsReady(reference) && ParticipatesInClock(reference)
                && NewestTime(Observe(reference), out _).HasValue;
        }

        private bool ReferencesAreReady()
        {
            foreach (ISpatialSource reference in _referenced)
            {
                if (!_cycleIsReady(reference))
                {
                    return false;
                }
            }
            return true;
        }

        private bool PrepareCycle(bool alignOnlyWithReference)
        {
            // A missing or untimed packet does not change the selected reference's identity.
            CaptureClock(_cycleElapsedTime, _cycleUtcTime, _cycleReference, alignOnlyWithReference);
            _cycleEvaluationFrozen = PrepareFrames();
            return _cycleEvaluationFrozen;
        }

        private void PrepareCycleSource(ISpatialSource source)
        {
            SpatialSource sampled = Sample(source, false);
            if (_currentInputs.TryGetValue(source, out InputRegistration input) && input.Active
                && input.Output.AttachmentParent == null && !_results.ContainsKey(source))
            {
                _results[source] = Compose(sampled);
            }
        }

        private void InitializePass()
        {
            _tick++;
            _results.Clear();
            _writes.Clear();
            _referenced.Clear();
            _currentInputs.Clear();
            _passManagers.AddRange(_managers.Values);
            foreach (SpatialManager manager in _passManagers)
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
            CollectSources(_passManagers, _passSources);
        }

        private bool PrepareFrames()
        {
            foreach (ISpatialSource source in _referenced)
            {
                Sample(source, true);
                if (_disposed)
                {
                    return false;
                }
            }
            if (_disposed)
            {
                return false;
            }
            foreach (SpatialManager manager in _passManagers)
            {
                if (manager.Active)
                {
                    ResolveFrame(manager);
                }
            }
            return true;
        }

        private void ResolveFrame(SpatialManager manager)
        {
            ISpatialSource source = manager.Source;
            SpatialSource sampled = source != null ? Sample(source, true) : default;
            if (source != null && _currentInputs.TryGetValue(source, out InputRegistration input)
                && input.Output.AttachmentParent != null)
            {
                sampled = sampled.WithAvailability(false);
            }
            try
            {
                manager.Resolve(sampled);
            }
            catch (Exception exception)
            {
                manager.Resolve(default);
                if (source != null)
                {
                    Report(source, exception, ResolveReferenceOperation);
                }
            }
        }

        private void SampleCurrentInputs()
        {
            _passInputs.Clear();
            _passInputs.AddRange(_currentInputs.Values);
            foreach (InputRegistration input in _passInputs)
            {
                Sample(input.Source, false, input.Capture);
            }
        }

        private void CompletePreparedPass()
        {
            SampleCurrentInputs();
            foreach (InputRegistration input in _passInputs)
            {
                if (_cycleIsReady != null && _results.ContainsKey(input.Source))
                {
                    continue;
                }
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
            WritePass();
            if (!_disposed)
            {
                PruneSourceCaptures();
            }
        }

        private void WritePass()
        {
            foreach (KeyValuePair<ISpatialSource, InputRegistration> item in _currentInputs)
            {
                if (item.Value.Active && _results.TryGetValue(item.Key, out SpatialResult result))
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
                    return;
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
        }

        private void PruneSourceCaptures()
        {
            _passKeys.Clear();
            _passKeys.AddRange(_sources.Keys);
            foreach (ISpatialSource source in _passKeys)
            {
                if (!_passSources.Contains(source))
                {
                    _sources.Remove(source);
                }
            }
        }

        private void EndPass()
        {
            _passManagers.Clear();
            _passInputs.Clear();
            _passKeys.Clear();
            _passSources.Clear();
            _chain.Clear();
            _visiting.Clear();
            _cycleReference = null;
            _cycleIsReady = null;
            _cycleEvaluationFrozen = false;
            _updating = false;
        }
    }
}
