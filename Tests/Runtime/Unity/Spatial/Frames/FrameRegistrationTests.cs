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

        private sealed class Detector : PresenceDetector
        {
            /// <summary>Publishes a root whose source port follows this identity.</summary>
            /// <param name="id">The entity identity within the resource-test Kind.</param>
            /// <returns>The current root, including a replacement after removal.</returns>
            internal Ghost Arrive(string id)
            {
                return GetOrCreate<Ghost>(id, new Kind("source-port"));
            }

            /// <summary>Removes the current root without retaining its port through tracking.</summary>
            /// <param name="id">The published entity identity.</param>
            internal void Leave(string id)
            {
                Disappear(new Kind("source-port"), id);
            }
        }

        /// <summary>
        /// Runtime disposal invalidates registrations created by a source callback before their queued publication.
        /// </summary>
        /// <param name="check">The observed result to verify.</param>
        [TestCase("SourceSampledOnce")]
        [TestCase("ExistingFrameInactive")]
        [TestCase("PendingFrameInactive")]
        [TestCase("PendingFrameUnavailable")]
        [TestCase("LaterUpdateRejected")]
        public void DisposeDuringSampling_InvalidatesPendingFrameRegistration(string check)
        {
            // Arrange
            using (SpatialRuntime runtime = new SpatialRuntime(new TimeSource()))
            {
                Source source = new Source();
                FrameRegistration existing = runtime.RegisterFrame(
                    new ReferenceFrame { Source = source },
                    SpatialInputBasis.Shared);
                FrameRegistration pending = null;
                source.Sampled = () =>
                {
                    pending = runtime.RegisterFrame(new ReferenceFrame(), SpatialInputBasis.FrameLocal);
                    runtime.Dispose();
                };

                // Act
                runtime.Update();
                bool? pendingWasActive = pending?.IsActive;
                bool? pendingWasAvailable = pending?.IsAvailable;
                pending?.Dispose();

                // Assert
                switch (check)
                {
                    case "SourceSampledOnce":
                        Assert.That(source.Samples, Is.EqualTo(1));
                        break;
                    case "ExistingFrameInactive":
                        Assert.That(existing.IsActive, Is.False);
                        break;
                    case "PendingFrameInactive":
                        Assert.That(pendingWasActive, Is.False);
                        break;
                    case "PendingFrameUnavailable":
                        Assert.That(pendingWasAvailable, Is.False);
                        break;
                    case "LaterUpdateRejected":
                        Assert.Throws<ObjectDisposedException>(() => runtime.Update());
                        break;
                    default:
                        throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
                }
            }
        }

        /// <summary>
        /// A retained disposed runtime releases captured frame sources instead of keeping application providers alive.
        /// </summary>
        [Test]
        public void Dispose_ReleasesCapturedFrameSources()
        {
            // Arrange
            using (SpatialRuntime runtime = new SpatialRuntime(new TimeSource()))
            {
                WeakReference source = CaptureAndDispose(runtime);

                // Act. Collect the source after disposal.
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();

                // Assert
                Assert.That(source.IsAlive, Is.False);
                GC.KeepAlive(runtime);
            }
        }

        /// <summary>A connection from a queued reset callback supersedes an older pending parent assignment.</summary>
        /// <param name="check">The observed result to verify.</param>
        [TestCase("ResetRuns")]
        [TestCase("NestedUpdateRejected")]
        [TestCase("TwoCompletedTicks")]
        [TestCase("TwoSamples")]
        [TestCase("FrameAvailable")]
        [TestCase("NewestParentWins")]
        public void ResetCallback_PreservesTheLatestRequestedParentConnection(string check)
        {
            // Arrange
            using (SpatialRuntime runtime = new SpatialRuntime(new TimeSource()))
            {
                Source source = new Source();
                FrameRegistration a = runtime.RegisterFrame(
                    new ReferenceFrame { Source = source },
                    SpatialInputBasis.FrameLocal);
                FrameRegistration b = runtime.RegisterFrame(
                    new ReferenceFrame { Position = default(Double3) },
                    SpatialInputBasis.FrameLocal);
                FrameRegistration c = runtime.RegisterFrame(
                    new ReferenceFrame { Position = default(Double3) },
                    SpatialInputBasis.FrameLocal);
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

                // Act
                runtime.Update();
                runtime.Update();

                // Assert
                switch (check)
                {
                    case "ResetRuns":
                        Assert.That(resetCalled, Is.True);
                        break;
                    case "NestedUpdateRejected":
                        Assert.That(nestedUpdateRejected, Is.True);
                        break;
                    case "TwoCompletedTicks":
                        Assert.That(runtime.Tick.Number, Is.EqualTo(2));
                        break;
                    case "TwoSamples":
                        Assert.That(source.Samples, Is.EqualTo(2));
                        break;
                    case "FrameAvailable":
                        Assert.That(a.IsAvailable, Is.True);
                        break;
                    case "NewestParentWins":
                        Assert.That(a.Context.Value.Source.Context.FrameId, Is.EqualTo(c.Id));
                        break;
                    default:
                        throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
                }
            }
        }

        /// <summary>
        /// Removed source ports collect while active inputs and held frame/clock ports keep identity through root replacement.
        /// </summary>
        /// <param name="check">The observed result to verify.</param>
        [TestCase("InitialObservation")]
        [TestCase("RemovedPortUnavailable")]
        [TestCase("RemovedPortCollected")]
        [TestCase("ActivePortRetained")]
        [TestCase("HeldPortReused")]
        [TestCase("ReplacementAvailable")]
        [TestCase("ReplacementPosition")]
        public void TrackingSources_ReleaseRemovedPortsAndReuseLivePorts(string check)
        {
            // Arrange
            using (Realm realm = new Realm(new TimeSource()))
            {
                Detector detector = new Detector();
                realm.GetOrCreateAnchor("ports", detector);
                Key heldKey = new Key("ports", new Kind("source-port"), "held");
                ISpatialSource held = SpatialSetup.Source(realm, heldKey);
                realm.ReferenceFrame = new ReferenceFrame { Source = held };
                SpatialSetup.For(realm).Timing.ClockReference = held;

                // Act. Remove and republish the held observation around a collection.
                PublishPosition(detector, "held", 10);
                realm.Update();
                SpatialSource beforeRemoval = held.Observe();

                detector.Leave("held");
                realm.Update();
                bool availableAfterRemoval = held.Observe().IsAvailable;

                WeakReference removed = CaptureRemovedPort(realm, detector);
                WeakReference active = CaptureActivePort(realm, detector);
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();

                object activeAfterCollection = active.Target;
                bool removedCollected = !removed.IsAlive;
                ISpatialSource activePort = SpatialSetup.Source(realm, new Key("ports", new Kind("source-port"), "active"));
                realm.Update();
                PublishPosition(detector, "held", 20);
                realm.Update();
                SpatialSource republished = held.Observe();

                // Assert
                switch (check)
                {
                    case "InitialObservation":
                        Assert.That(beforeRemoval.Position.X, Is.EqualTo(10));
                        break;
                    case "RemovedPortUnavailable":
                        Assert.That(availableAfterRemoval, Is.False);
                        break;
                    case "RemovedPortCollected":
                        Assert.That(removedCollected, Is.True);
                        break;
                    case "ActivePortRetained":
                        Assert.That(activePort, Is.SameAs(activeAfterCollection).And.Not.Null);
                        break;
                    case "HeldPortReused":
                        Assert.That(SpatialSetup.Source(realm, heldKey), Is.SameAs(held));
                        break;
                    case "ReplacementAvailable":
                        Assert.That(republished.IsAvailable, Is.True);
                        break;
                    case "ReplacementPosition":
                        Assert.That(republished.Position.X, Is.EqualTo(20));
                        break;
                    default:
                        throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
                }
                GC.KeepAlive(held);
                GC.KeepAlive(realm);
            }
        }

        private static Ghost PublishPosition(Detector detector, string id, double position)
        {
            Ghost root = detector.Arrive(id);
            root.gameObject.AddComponent<Spatial>().SetCartesianPosition(new Double3(position, 0, 0));
            return root;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static WeakReference CaptureRemovedPort(Realm realm, Detector detector)
        {
            Ghost root = PublishPosition(detector, "removed", 1);
            realm.Update();
            ISpatialSource source = SpatialSetup.Source(realm, root.Key);
            WeakReference reference = new WeakReference(source);
            detector.Leave("removed");
            realm.Update();
            GC.KeepAlive(source);
            return reference;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static WeakReference CaptureActivePort(Realm realm, Detector detector)
        {
            Ghost root = PublishPosition(detector, "active", 2);
            realm.Update();
            ISpatialSource source = SpatialSetup.Source(realm, root.Key);
            GC.KeepAlive(source);
            return new WeakReference(source);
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
            if (source.Samples != 1)
            {
                throw new InvalidOperationException("The runtime did not capture the source before disposal.");
            }
            runtime.Dispose();
            GC.KeepAlive(source);
            return new WeakReference(source);
        }
    }
}
