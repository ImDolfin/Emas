using System;
using System.Collections.Generic;
using System.Threading;

namespace Emas
{
    /// <summary>Transfers incremental input to one exclusively owned spatial engine.</summary>
    internal sealed class SpatialWorker : IDisposable
    {
        private const int PendingCapacity = 4;

        private readonly object _gate = new object();
        private readonly Queue<SpatialWork> _pending = new Queue<SpatialWork>();
        private readonly Queue<SpatialWork> _free = new Queue<SpatialWork>();
        private readonly AutoResetEvent _wake = CreateWake();
        private readonly SpatialWorkerEngine _engine = new SpatialWorkerEngine();
        private Thread _thread;
        private SpatialWork _producing;
        private SpatialWork _active;
        private SpatialWork _completed;
        private int _nextEntity;
        private bool _stop;
        private bool _disposed;
        private bool _synchronous;
        private bool _producerOnMain;
        private bool _executing;
        private long _nextSequence;
        private long _startedSequence;
        private long _completedSequence;
        private long _droppedThrough;

        /// <summary>Gets the number of oldest pending cycles discarded on overflow.</summary>
        internal long DroppedPackets
        {
            get; private set;
        }

        /// <summary>Stops outstanding work before releasing the private engine.</summary>
        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }
                Volatile.Write(ref _disposed, true);
                Monitor.PulseAll(_gate);
            }
            StopThread();
            _wake?.Dispose();
            ReleaseQueuedWork();
            if (!_executing)
            {
                DisposeEngine();
            }
        }

        /// <summary>Acquires a packet that neither the worker nor the result consumer owns.</summary>
        /// <returns>The packet exclusively owned by the main thread.</returns>
        internal SpatialWork Acquire()
        {
            SpatialWork work;
            lock (_gate)
            {
                work = _free.Count > 0 ? _free.Dequeue() : new SpatialWork();
            }
            work.Begin();
            work.Sequence = ++_nextSequence;
            return work;
        }

        /// <summary>Publishes the immutable header of one incremental cycle.</summary>
        /// <param name="work">The owned header with reserved entity slots.</param>
        internal void Begin(SpatialWork work)
        {
            CheckProducerIdle();
            _producing = work;
            work.IsIncremental = true;
            if (!_disposed)
            {
                _producerOnMain = Enqueue(work);
                Schedule(_producerOnMain);
            }
        }

        /// <summary>Publishes the next complete entity body in header order.</summary>
        /// <param name="work">The cycle currently being published.</param>
        internal void PublishEntity(SpatialWork work)
        {
            CheckProducer(work);
            int index = work.PublishedCount;
            if (index >= work.EntityCount)
            {
                throw new InvalidOperationException("The spatial cycle has no unpublished entities.");
            }
            SpatialWork.Entity entity = work.Entities[index];
            if (!_disposed && !entity.Skipped && entity.Input.RequiresMainThread)
            {
                // Stop at an operation boundary before the application callback becomes visible to the engine.
                StopThread();
                _producerOnMain = true;
                _synchronous = true;
            }
            work.PublishEntity();
            if (!_disposed)
            {
                Schedule(_producerOnMain);
            }
        }

        /// <summary>Closes this cycle and marks any unpublished entity bodies as skipped.</summary>
        /// <param name="work">The cycle currently being published.</param>
        internal void Seal(SpatialWork work)
        {
            CheckProducer(work);
            _producing = null;
            work.Seal(skipRemaining: true);
            if (_disposed)
            {
                // A reentrant disposal can seal the active cycle while a callback still uses its packet.
                if (!ReferenceEquals(work, _active))
                {
                    Return(work);
                }
                return;
            }
            Schedule(_producerOnMain);
        }

        /// <summary>Publishes a complete input for a direct, non-incremental pass.</summary>
        /// <param name="work">The fully written packet transferring to the processor.</param>
        internal void Submit(SpatialWork work)
        {
            CheckProducerIdle();
            if (_disposed)
            {
                Return(work);
                return;
            }
            work.Seal(skipRemaining: false);
            Schedule(Enqueue(work));
        }

        /// <summary>Waits for a sealed sequence to settle without advancing input or invoking application code.</summary>
        /// <param name="sequence">The published cycle sequence to await.</param>
        /// <returns>True when a completion at this sequence or later was produced.</returns>
        internal bool WaitForCompletion(long sequence)
        {
            lock (_gate)
            {
                while (!_disposed && _completedSequence < sequence)
                {
                    if (sequence <= _droppedThrough && sequence != _startedSequence)
                    {
                        return false;
                    }
                    Monitor.Wait(_gate);
                }
                return !_disposed;
            }
        }

        /// <summary>Acquires the newest complete output without waiting for processing.</summary>
        /// <returns>The owned result packet, or null when no new result exists.</returns>
        internal SpatialWork TakeCompleted()
        {
            lock (_gate)
            {
                SpatialWork work = _completed;
                _completed = null;
                return work;
            }
        }

        /// <summary>Returns a packet after its last reader has finished.</summary>
        /// <param name="work">The packet becoming free.</param>
        internal void Return(SpatialWork work)
        {
            lock (_gate)
            {
                Release(work);
            }
        }

        private static AutoResetEvent CreateWake()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            return null;
#else
            return new AutoResetEvent(false);
#endif
        }

        private void CheckProducerIdle()
        {
            if (_producing != null)
            {
                throw new InvalidOperationException("A spatial cycle is already being published.");
            }
        }

        private void CheckProducer(SpatialWork work)
        {
            if (!ReferenceEquals(work, _producing))
            {
                throw new InvalidOperationException("This spatial cycle is not being published.");
            }
        }

        private bool Enqueue(SpatialWork work)
        {
            bool synchronous = work.RequiresMainThread;
#if UNITY_WEBGL && !UNITY_EDITOR
            synchronous = true;
#endif
            if (synchronous)
            {
                StopThread();
            }
            bool onMain = synchronous || _synchronous;
            _synchronous = synchronous;
            lock (_gate)
            {
                if (_pending.Count == PendingCapacity)
                {
                    SpatialWork oldest = _pending.Dequeue();
                    _droppedThrough = oldest.Sequence;
                    Release(oldest);
                    DroppedPackets++;
                    Monitor.PulseAll(_gate);
                }
                _pending.Enqueue(work);
            }
            return onMain;
        }

        private void Schedule(bool onMain)
        {
            if (onMain)
            {
                ExecuteSynchronously();
                return;
            }
            EnsureThread();
            _wake.Set();
        }

        private void EnsureThread()
        {
            if (_thread != null)
            {
                return;
            }
            Volatile.Write(ref _stop, false);
            _thread = new Thread(Run)
            {
                IsBackground = true,
                Name = "Emas spatial processing"
            };
            _thread.Start();
        }

        private void StopThread()
        {
            Thread thread = _thread;
            if (thread == null)
            {
                return;
            }
            Volatile.Write(ref _stop, true);
            _wake.Set();
            thread.Join();
            _thread = null;
        }

        private bool StartNext()
        {
            lock (_gate)
            {
                if (_pending.Count == 0)
                {
                    return false;
                }
                _active = _pending.Dequeue();
                _startedSequence = _active.Sequence;
            }
            _nextEntity = 0;
            try
            {
                _engine.Begin(_active);
            }
            catch (Exception exception)
            {
                Fail(exception);
            }
            return true;
        }

        private bool Advance()
        {
            if (_active == null)
            {
                return StartNext();
            }

            // Read the seal before the count, since sealing can publish the final skipped bodies.
            bool sealedCycle = _active.IsSealed;
            if (_active.Error == null && _nextEntity < _active.PublishedCount)
            {
                try
                {
                    _engine.AcceptEntity(_active, _nextEntity++);
                }
                catch (Exception exception)
                {
                    Fail(exception);
                }
                return true;
            }
            if (!sealedCycle)
            {
                return false;
            }

            FinishActive();
            return true;
        }

        private void Fail(Exception exception)
        {
            _active.Error = exception;
            _engine.Cancel();
        }

        private void FinishActive()
        {
            if (_active.Error == null)
            {
                try
                {
                    _engine.Complete(_active);
                }
                catch (Exception exception)
                {
                    Fail(exception);
                }
            }

            _engine.Detach();
            lock (_gate)
            {
                if (_disposed)
                {
                    Release(_active);
                }
                else
                {
                    Release(_completed);
                    _completed = _active;
                    _completedSequence = _active.Sequence;
                }
                _active = null;
                Monitor.PulseAll(_gate);
            }
        }

        private void Run()
        {
            while (!Volatile.Read(ref _stop))
            {
                _wake.WaitOne();
                while (!Volatile.Read(ref _stop) && !Volatile.Read(ref _disposed) && Advance())
                {
                    // A wake always drains published work until no entity body is ready.
                }
            }
        }

        private void ExecuteSynchronously()
        {
            _executing = true;
            try
            {
                while (!_disposed && Advance())
                {
                    // Application callbacks stay on the main thread while it owns the engine.
                }
            }
            finally
            {
                _executing = false;
                if (_disposed)
                {
                    DisposeEngine();
                }
            }
        }

        private void DisposeEngine()
        {
            _engine.Cancel();
            _engine.Dispose();
            if (_active != null && _active.IsSealed)
            {
                Return(_active);
            }
            _active = null;
        }

        private void ReleaseQueuedWork()
        {
            lock (_gate)
            {
                foreach (SpatialWork work in _pending)
                {
                    if (work.IsSealed)
                    {
                        Release(work);
                    }
                }
                _pending.Clear();
                _free.Clear();
                Release(_completed);
                _completed = null;
            }
        }

        private void Release(SpatialWork work)
        {
            if (work == null)
            {
                return;
            }
            work.Release();
            if (!_disposed)
            {
                _free.Enqueue(work);
            }
        }
    }
}
