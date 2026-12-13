using System;
using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Verifies frame graph ownership and cycle rejection during registration and sampling.</summary>
    public sealed class FrameGraphMutationTests
    {
        private sealed class FrameSource : ISpatialSource
        {
            /// <summary>Stores an application callback invoked during sampling.</summary>
            internal Action Sampled;

            /// <summary>Copies one independent Cartesian origin.</summary>
            /// <returns>A valid origin with no tracking host.</returns>
            public SpatialSource Observe()
            {
                return new SpatialSource(default(Double3), Quaternion.identity, SpatialInputContext.Identity);
            }

            /// <summary>Allows a graph edit while the runtime is evaluating its captured graph.</summary>
            /// <param name="evaluation">The immutable shared evaluation.</param>
            /// <returns>The same source origin.</returns>
            public SpatialSource Sample(SpatialEvaluation evaluation)
            {
                Sampled?.Invoke();
                return Observe();
            }

            /// <summary>Keeps this stateless source unchanged at reset boundaries.</summary>
            /// <param name="reason">The requested reset.</param>
            public void Reset(SpatialResetReason reason)
            {
            }
        }

        /// <summary>Connecting a reverse edge rejects a frame cycle.</summary>
        [Test]
        public void Connect_RejectsCycle()
        {
            using (SpatialRuntime runtime = new SpatialRuntime(new FrameCompositionTestFixture.TestClock()))
            {
                FrameRegistration first = RegisterLocal(runtime);
                FrameRegistration second = RegisterLocal(runtime);
                runtime.Connect(first, second);

                Assert.Throws<InvalidOperationException>(() => runtime.Connect(second, first));
            }
        }

        /// <summary>Connecting a disposed frame fails even when a replacement uses the same definition.</summary>
        [Test]
        public void Connect_RejectsReplacedHandle()
        {
            using (SpatialRuntime runtime = new SpatialRuntime(new FrameCompositionTestFixture.TestClock()))
            {
                ReferenceFrame definition = new ReferenceFrame { Position = new Double3(1, 2, 3) };
                FrameRegistration first = runtime.RegisterFrame(definition, SpatialInputBasis.FrameLocal);
                first.Dispose();
                FrameRegistration replacement = runtime.RegisterFrame(definition, SpatialInputBasis.FrameLocal);

                Assert.Throws<InvalidOperationException>(() => runtime.Connect(first, replacement));
            }
        }

        /// <summary>Disposing a registration deactivates its handle.</summary>
        [Test]
        public void Dispose_DeactivatesFrameHandle()
        {
            using (SpatialRuntime runtime = new SpatialRuntime(new FrameCompositionTestFixture.TestClock()))
            {
                FrameRegistration frame = RegisterLocal(runtime);

                frame.Dispose();

                Assert.That(frame.IsActive, Is.False);
            }
        }

        /// <summary>Disposing a stale handle keeps the replacement registered and available.</summary>
        /// <param name="availability">Whether to observe frame availability after updating.</param>
        [TestCase(false, TestName = "DisposeStaleHandle_LeavesReplacementActive")]
        [TestCase(true, TestName = "DisposeStaleHandle_LeavesReplacementAvailable")]
        public void DisposeStaleHandle_PreservesReplacement(bool availability)
        {
            using (SpatialRuntime runtime = new SpatialRuntime(new FrameCompositionTestFixture.TestClock()))
            {
                ReferenceFrame definition = new ReferenceFrame { Position = new Double3(1, 2, 3) };
                FrameRegistration first = runtime.RegisterFrame(definition, SpatialInputBasis.FrameLocal);
                first.Dispose();
                FrameRegistration replacement = runtime.RegisterFrame(definition, SpatialInputBasis.FrameLocal);

                first.Dispose();
                runtime.Update();

                Assert.That(availability ? replacement.IsAvailable : replacement.IsActive, Is.True);
            }
        }

        /// <summary>A replacement registration receives a distinct frame ID.</summary>
        [Test]
        public void RegisterReplacement_AssignsNewFrameId()
        {
            using (SpatialRuntime runtime = new SpatialRuntime(new FrameCompositionTestFixture.TestClock()))
            {
                ReferenceFrame definition = new ReferenceFrame { Position = new Double3(1, 2, 3) };
                FrameRegistration first = runtime.RegisterFrame(definition, SpatialInputBasis.FrameLocal);
                first.Dispose();

                FrameRegistration replacement = runtime.RegisterFrame(definition, SpatialInputBasis.FrameLocal);

                Assert.That(replacement.Id, Is.Not.EqualTo(first.Id));
            }
        }

        /// <summary>A source callback rejects the reverse edge of a queued connection.</summary>
        [Test]
        public void SourceCallback_RejectsQueuedCycle()
        {
            using (SpatialRuntime runtime = new SpatialRuntime(new FrameCompositionTestFixture.TestClock()))
            {
                bool rejected = false;
                OnFirstSample(runtime, (first, second) =>
                {
                    runtime.Connect(first, second);
                    rejected = RejectsReverseConnection(runtime, first, second);
                });

                runtime.Update();
                runtime.Update();

                Assert.That(rejected, Is.True);
            }
        }

        /// <summary>An accepted callback connection becomes visible to ordinary graph edits.</summary>
        [Test]
        public void SourceCallback_PublishesAcceptedConnection()
        {
            using (SpatialRuntime runtime = new SpatialRuntime(new FrameCompositionTestFixture.TestClock()))
            {
                FrameRegistration first = null;
                FrameRegistration second = null;
                OnFirstSample(runtime, (child, parent) =>
                {
                    first = child;
                    second = parent;
                    runtime.Connect(child, parent);
                    RejectsReverseConnection(runtime, child, parent);
                });

                runtime.Update();
                runtime.Update();

                Assert.Throws<InvalidOperationException>(() => runtime.Connect(second, first));
            }
        }

        private static bool RejectsReverseConnection(
            SpatialRuntime runtime, FrameRegistration first, FrameRegistration second)
        {
            try
            {
                runtime.Connect(second, first);
                return false;
            }
            catch (InvalidOperationException)
            {
                return true;
            }
        }

        private static FrameRegistration RegisterLocal(SpatialRuntime runtime)
        {
            return runtime.RegisterFrame(new ReferenceFrame { Position = new Double3(1, 2, 3) },
                SpatialInputBasis.FrameLocal);
        }

        private static void OnFirstSample(SpatialRuntime runtime, Action<FrameRegistration, FrameRegistration> connect)
        {
            FrameSource source = new FrameSource();
            runtime.RegisterFrame(new ReferenceFrame { Source = source }, SpatialInputBasis.Shared);
            FrameRegistration first = RegisterLocal(runtime);
            FrameRegistration second = RegisterLocal(runtime);
            source.Sampled = () =>
            {
                source.Sampled = null;
                connect(first, second);
            };
        }
    }
}
