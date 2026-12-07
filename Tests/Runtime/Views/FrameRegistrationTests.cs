using System;
using System.Runtime.CompilerServices;
using NUnit.Framework;

namespace Emas.Tests
{
    /// <summary>Protects frame registration ownership and released source lifetimes.</summary>
    public sealed class FrameRegistrationTests
    {
        private sealed class TimeSource : ITimeSource
        {
            /// <summary>Gets a deterministic monotonic clock.</summary>
            /// <value>One hundred elapsed seconds.</value>
            public double ElapsedTime => 100;

            /// <summary>Gets the paired UTC time without reading Unity clocks.</summary>
            /// <value>A fixed Unix timestamp paired with the monotonic sample.</value>
            public Timestamp UtcTime => new Timestamp(1800000100, 0);
        }

        private sealed class Source : ISpatialSource
        {
            /// <summary>Runs once during source processing when supplied.</summary>
            internal Action Sampled;

            /// <summary>Runs once during a clock reset when supplied.</summary>
            internal Action Resetting;

            /// <summary>Counts completed sampling calls.</summary>
            internal int Samples;

            /// <summary>Stores the copied observation available to processing.</summary>
            internal SpatialSource Observation = new SpatialSource(null, null, SpatialInputContext.Identity);

            /// <summary>Copies the provider's current observation.</summary>
            /// <returns>An available source, which can still be waiting for its first pose.</returns>
            public SpatialSource Observe()
            {
                return Observation;
            }

            /// <summary>Invokes the consumer callback at the runtime's processing boundary.</summary>
            /// <param name="evaluation">The copied shared clock and requested source time.</param>
            /// <returns>The current observation without inventing a pose.</returns>
            public SpatialSource Sample(SpatialEvaluation evaluation)
            {
                Samples++;
                Action callback = Sampled;
                Sampled = null;
                callback?.Invoke();
                return Observe();
            }

            /// <summary>Invokes a one-shot consumer reset callback without retaining history.</summary>
            /// <param name="reason">The discontinuity that caused the reset.</param>
            public void Reset(SpatialResetReason reason)
            {
                Action callback = Resetting;
                Resetting = null;
                callback?.Invoke();
            }
        }

        /// <summary>Runtime disposal invalidates registrations created by a source callback before their queued publication.</summary>
        [Test]
        public void DisposeDuringSampling_InvalidatesPendingFrameRegistration()
        {
            using (SpatialRuntime runtime = new SpatialRuntime(new TimeSource()))
            {
                Source source = new Source();
                FrameRegistration existing = runtime.RegisterFrame(new ReferenceFrame { Source = source }, SpatialInputBasis.Shared);
                FrameRegistration pending = null;
                source.Sampled = () =>
                {
                    pending = runtime.RegisterFrame(new ReferenceFrame(), SpatialInputBasis.FrameLocal);
                    runtime.Dispose();
                };

                runtime.Update();

                Assert.That(source.Samples, Is.EqualTo(1));
                Assert.That(pending, Is.Not.Null);
                Assert.That(existing.IsActive, Is.False);
                Assert.That(pending.IsActive, Is.False);
                Assert.That(pending.IsAvailable, Is.False);
                Assert.Throws<ObjectDisposedException>(() => runtime.Update());
                Assert.DoesNotThrow(() => pending.Dispose());
            }
        }

        /// <summary>A retained disposed runtime releases captured frame sources instead of keeping application providers alive.</summary>
        [Test]
        public void Dispose_ReleasesCapturedFrameSources()
        {
            using (SpatialRuntime runtime = new SpatialRuntime(new TimeSource()))
            {
                WeakReference source = CaptureAndDispose(runtime);

                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();

                Assert.That(source.IsAlive, Is.False);
                GC.KeepAlive(runtime);
            }
        }

        /// <summary>A newer connection from a queued reset callback supersedes an older unpublished parent assignment.</summary>
        [Test]
        public void ResetCallback_PreservesTheLatestRequestedParentConnection()
        {
            using (SpatialRuntime runtime = new SpatialRuntime(new TimeSource()))
            {
                Source source = new Source();
                FrameRegistration a = runtime.RegisterFrame(new ReferenceFrame { Source = source }, SpatialInputBasis.FrameLocal);
                FrameRegistration b = runtime.RegisterFrame(new ReferenceFrame { Position = default(Double3) }, SpatialInputBasis.FrameLocal);
                FrameRegistration c = runtime.RegisterFrame(new ReferenceFrame { Position = default(Double3) }, SpatialInputBasis.FrameLocal);
                source.Observation = LocalObservation(b.Id);
                bool resetCalled = false;
                bool nestedUpdateRejected = false;
                source.Resetting = () =>
                {
                    resetCalled = true;
                    try
                    {
                        runtime.Update();
                    }
                    catch (InvalidOperationException)
                    {
                        nestedUpdateRejected = true;
                    }
                    runtime.Connect(a, c);
                    source.Observation = LocalObservation(c.Id);
                };
                source.Sampled = () =>
                {
                    runtime.ResetTime();
                    runtime.Connect(a, b);
                };

                runtime.Update();
                runtime.Update();

                Assert.That(resetCalled, Is.True);
                Assert.That(nestedUpdateRejected, Is.True);
                Assert.That(runtime.Tick.Number, Is.EqualTo(2));
                Assert.That(source.Samples, Is.EqualTo(2));
                Assert.That(a.IsAvailable, Is.True);
                Assert.That(a.Context.Value.Source.Context.FrameId, Is.EqualTo(c.Id));
            }
        }

        private static SpatialSource LocalObservation(long frameId)
        {
            return new SpatialSource(new Double3(2, 0, 0), null,
                new SpatialInputContext(SpatialInputBasis.FrameLocal, ReferenceSpace.Cartesian,
                    CoordinateSystem.Unity, frameId));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static WeakReference CaptureAndDispose(SpatialRuntime runtime)
        {
            Source source = new Source();
            runtime.RegisterFrame(new ReferenceFrame { Source = source }, SpatialInputBasis.Shared);
            runtime.Update();
            Assert.That(source.Samples, Is.EqualTo(1));
            runtime.Dispose();
            GC.KeepAlive(source);
            return new WeakReference(source);
        }
    }
}
