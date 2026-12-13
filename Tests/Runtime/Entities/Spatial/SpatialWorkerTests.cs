using System;
using System.Collections;
using System.Threading;
using Emas.Testing;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Tests
{
    /// <summary>Verifies asynchronous spatial processing through Realm and Spatial consumer contracts.</summary>
    public sealed class SpatialWorkerTests
    {
        private sealed class Detector : TestDetector
        {
            /// <summary>Publishes a pipeline Ghost under this test's entity kind.</summary>
            /// <param name="entityId">The source entity identity.</param>
            /// <returns>The tracked test Ghost.</returns>
            internal PipelineGhost Publish(string entityId)
            {
                return GetOrCreate<PipelineGhost>(entityId, TestKind);
            }

            /// <summary>Removes a published entity from the source.</summary>
            /// <param name="entityId">The source entity identity.</param>
            internal void Lose(string entityId)
            {
                Remove(TestKind, entityId);
            }
        }

        private sealed class SimulatedTimeSource : ITimeSource
        {
            /// <summary>Stores the elapsed test time in seconds.</summary>
            internal double Seconds;

            /// <summary>Gets the test's monotonic clock.</summary>
            /// <value>Elapsed seconds advanced once per yielded Unity frame.</value>
            public double ElapsedTime => Seconds;

            /// <summary>Gets UTC paired with the test's monotonic clock.</summary>
            /// <value>A stable Unix epoch advanced with elapsed seconds.</value>
            public Timestamp UtcTime => Timestamp.FromSeconds(1800000000 + Seconds);
        }

        private sealed class ThreadRecordingStrategy : IExtrapolationStrategy
        {
            /// <summary>Counts calls made by the spatial presentation phase.</summary>
            internal int Calls;

            /// <summary>Stores the thread identifier used by the latest prediction.</summary>
            internal int ThreadId;
            /// <summary>Runs a one-shot consumer change while an older captured pass is being computed.</summary>
            internal Action Predicting;

            /// <summary>Returns the sampled pose and records the thread used for prediction.</summary>
            /// <param name="request">The sampled pose and bounded prediction durations.</param>
            /// <returns>The request's unchanged pose.</returns>
            public Prediction Predict(PredictionRequest request)
            {
                Calls++;
                ThreadId = Thread.CurrentThread.ManagedThreadId;
                Action callback = Predicting;
                Predicting = null;
                callback?.Invoke();
                return request.CreatePrediction(default(Double3), Quaternion.identity);
            }
        }

        private static readonly Kind TestKind = new Kind("tests.spatial.worker");
        private SimulatedTimeSource _time;
        private Realm _realm;
        private Detector _detector;

        /// <summary>Creates an isolated Realm and detector for each worker scenario.</summary>
        [SetUp]
        public void SetUp()
        {
            _time = new SimulatedTimeSource();
            _detector = new Detector();
            _realm = new TestRealmBuilder()
                .WithTimeSource(_time)
                .AddAnchor("sdk", _detector)
                .Build();
        }

        /// <summary>Releases the Realm and all of its tracked entities.</summary>
        [TearDown]
        public void TearDown()
        {
            _realm.Dispose();
        }

        /// <summary>Ghost hook input is captured in the same worker packet without repeating the hook.</summary>
        [UnityTest]
        public IEnumerator OnUpdate_WritesJoinTheCurrentWorkerPacket()
        {
            // Arrange. Stage a new position from inside the Ghost update hook.
            PipelineGhost ghost = _detector.Publish("moving");
            Spatial spatial = ghost.GetComponent<Spatial>();
            Timestamp nextTime = Timestamp.FromSeconds(1800000010);
            Double3 stagedPosition = new Double3(17, 0, 0);
            int mainThread = Thread.CurrentThread.ManagedThreadId;
            int callbackThread = 0;
            Double3? valueInsideSetter = null;
            Double3 valueBeforeSetter = default(Double3);
            bool staged = false;
            ghost.Updating = () =>
            {
                callbackThread = Thread.CurrentThread.ManagedThreadId;
                if (!staged)
                {
                    valueBeforeSetter = spatial.Position;
                    spatial.SetCartesianPosition(stagedPosition, nextTime);
                    valueInsideSetter = spatial.Position;
                    staged = true;
                }
            };

            // Act. Advance the Realm once without waiting for worker completion.
            _realm.Update();

            // Assert. The hook runs on the main thread while public observations still show the previous packet.
            Assert.That(callbackThread, Is.EqualTo(mainThread));
            Assert.That(valueInsideSetter, Is.EqualTo(valueBeforeSetter));
            Assert.That(ghost.UpdateCount, Is.EqualTo(1));

            // Act. Let Unity collect the already submitted result.
            yield return WaitForSpatialCompletion(() => spatial.PositionTime.HasValue
                && spatial.PositionTime.Value.Equals(nextTime));

            // Assert. The same packet includes the hook's position write.
            Assert.That(spatial.Position, Is.EqualTo(stagedPosition));
            Assert.That(ghost.transform.position.x, Is.EqualTo((float)stagedPosition.X).Within(0.01f));
            Assert.That(spatial.PositionTime, Is.EqualTo(nextTime));
            Assert.That(ghost.UpdateCount, Is.EqualTo(1));
            Assert.That(callbackThread, Is.EqualTo(mainThread));
        }

        /// <summary>Automatic common time follows the reference observation instead of a newer peer sample.</summary>
        /// <returns>Frames used for late collection of the single captured spatial cycle.</returns>
        [UnityTest]
        public IEnumerator AutomaticClock_UsesReferenceTimeForEveryOutput()
        {
            // Arrange. Give the followed reference an older timestamp than its peer.
            PipelineGhost reference = _detector.Publish("clock reference");
            PipelineGhost peer = _detector.Publish("newer peer");
            Timestamp referenceTime = Timestamp.FromSeconds(1000);
            Timestamp peerTime = Timestamp.FromSeconds(1002);
            reference.GetComponent<Spatial>().SetCartesianPosition(default(Double3), referenceTime);
            Spatial peerSpatial = peer.GetComponent<Spatial>();
            peerSpatial.SetCartesianPosition(new Double3(20, 0, 0), peerTime);
            _realm.ReferenceFrame = new ReferenceFrame
            {
                Coordinates = CoordinateSystem.Unity,
                Source = SpatialSetup.Source(_realm, reference.Key)
            };
            SpatialRuntime runtime = SpatialSetup.For(_realm);
            Assert.That(runtime.Timing.ClockReference, Is.Null);

            // Act. Advance the Realm and collect the first clock result.
            _realm.Update();
            yield return WaitForSpatialCompletion(() => runtime.Tick.SourceTime.HasValue);

            // Assert. The clock chooses reference time while both roots retain their raw timestamps.
            Assert.That(runtime.Tick.SourceTime, Is.EqualTo(referenceTime));
            Assert.That(reference.GetComponent<Spatial>().PositionTime, Is.EqualTo(referenceTime));
            Assert.That(peerSpatial.PositionTime, Is.EqualTo(peerTime));
            Assert.That(reference.transform.position, Is.EqualTo(Vector3.zero));
            Assert.That(peer.transform.position.x, Is.EqualTo(20).Within(0.01f));
        }

        /// <summary>Burst updates retain the latest position, earlier velocity, and followed-reference placement.</summary>
        [UnityTest]
        public IEnumerator BurstInputs_KeepLatestPositionAndEarlierMotionWithFollowedReference()
        {
            // Arrange. Warm up a followed reference and a target with a retained velocity.
            PipelineGhost clock = _detector.Publish("clock");
            PipelineGhost target = _detector.Publish("target");
            Spatial clockSpatial = clock.GetComponent<Spatial>();
            Spatial targetSpatial = target.GetComponent<Spatial>();
            Timestamp sampleTime = Timestamp.FromSeconds(1800000010);
            clockSpatial.SetCartesianPosition(new Double3(2000, 0, 0), sampleTime);
            targetSpatial.SetCartesianPosition(new Double3(2010, 0, 0), sampleTime);
            targetSpatial.SetCartesianVelocity(new Double3(3, 0, 0), sampleTime);
            Key clockKey = new Key("sdk", TestKind, "clock");
            _realm.ReferenceFrame = new ReferenceFrame { Source = SpatialSetup.Source(_realm, clockKey) };
            SpatialSetup.For(_realm).Timing.ClockReference = _realm.ReferenceFrame.Source;

            _realm.Update();
            yield return WaitUntil(() => Mathf.Abs(target.transform.position.x - 10f) < 0.01f);

            Double3 latestPosition = default(Double3);
            Timestamp latestTime = sampleTime;

            // Act. Publish a burst of position-only packets before collecting the worker result.
            for (int index = 1; index <= 64; index++)
            {
                latestTime = Timestamp.FromSeconds(1800000010 + index / 60d);
                latestPosition = new Double3(2020 + index, 0, 0);
                targetSpatial.SetCartesianPosition(latestPosition, latestTime);
                _realm.Update();
            }
            clockSpatial.SetCartesianPosition(new Double3(2000, 0, 0), latestTime);
            _realm.Update();

            yield return WaitUntil(() => targetSpatial.PositionTime.HasValue
                && targetSpatial.PositionTime.Value.Equals(latestTime)
                && targetSpatial.Position == latestPosition
                && clockSpatial.PositionTime.HasValue
                && clockSpatial.PositionTime.Value.Equals(latestTime)
                && Mathf.Abs(target.transform.position.x - 84f) < 0.01f);

            // Assert. The latest position wins while the earlier velocity survives.
            Assert.That(targetSpatial.Position, Is.EqualTo(latestPosition));
            Assert.That(targetSpatial.Velocity, Is.EqualTo(new Double3(3, 0, 0)));
            Assert.That(target.transform.position.x, Is.EqualTo(84).Within(0.01f));
        }

        /// <summary>Reset controls and old lifetime work cannot replace a recreated entity's lower-time observation.</summary>
        [UnityTest]
        public IEnumerator ResetAndReplacement_RejectOldWorkAndAcceptLowerTimestamp()
        {
            // Arrange. Warm up an original Ghost before racing a reset and replacement against pending work.
            PipelineGhost original = _detector.Publish("reused");
            Spatial oldSpatial = original.GetComponent<Spatial>();
            Timestamp oldTime = Timestamp.FromSeconds(100);
            oldSpatial.SetCartesianPosition(new Double3(100, 0, 0), oldTime);
            _realm.Update();
            yield return WaitUntil(() => oldSpatial.PositionTime.HasValue
                && oldSpatial.PositionTime.Value.Equals(oldTime)
                && Mathf.Abs(original.transform.position.x - 100f) < 0.01f);

            SpatialRuntime runtime = SpatialSetup.For(_realm);

            // Act. Queue newer packets and reset the original observation.
            for (int index = 0; index < 48; index++)
            {
                runtime.ResetTime();
                oldSpatial.SetCartesianPosition(
                    new Double3(1000 + index, 0, 0), Timestamp.FromSeconds(1 + index));
                runtime.ResetTime();
            }

            _realm.Update();
            yield return WaitUntil(() => !oldSpatial.PositionTime.HasValue);
            Timestamp acceptedTime = Timestamp.FromSeconds(1);
            Double3 acceptedPosition = new Double3(5, 0, 0);
            oldSpatial.SetCartesianPosition(acceptedPosition, acceptedTime);

            // Act. Publish a lower timestamp into the reset state.
            _realm.Update();
            yield return WaitUntil(() => oldSpatial.PositionTime.HasValue
                && oldSpatial.PositionTime.Value.Equals(acceptedTime));

            // Assert. The reset keeps the newly accepted lower timestamp.
            Assert.That(oldSpatial.Position, Is.EqualTo(acceptedPosition));

            // Act. Queue another burst, then replace the root under the same identity.
            for (int index = 0; index < 48; index++)
            {
                oldSpatial.SetCartesianPosition(
                    new Double3(1000 + index, 0, 0), Timestamp.FromSeconds(2 + index));
            }

            _detector.Lose("reused");
            _realm.Update();
            PipelineGhost replacement = _detector.Publish("reused");
            Assert.That(replacement, Is.Not.SameAs(original));
            Spatial newSpatial = replacement.GetComponent<Spatial>();
            Timestamp restartedTime = Timestamp.FromSeconds(1);
            Double3 restartedPosition = new Double3(7, 0, 0);
            newSpatial.SetCartesianPosition(restartedPosition, restartedTime);
            _realm.Update();

            yield return WaitUntil(() => newSpatial.PositionTime.HasValue
                && newSpatial.PositionTime.Value.Equals(restartedTime)
                && Mathf.Abs(replacement.transform.position.x - (float)restartedPosition.X) < 0.01f);

            // Assert. Results for the old root cannot overwrite the replacement.
            Assert.That(newSpatial.Position, Is.EqualTo(restartedPosition));
            Assert.That(newSpatial.Position, Is.Not.EqualTo(new Double3(100, 0, 0)));
            Assert.That(replacement.IsAvailable, Is.True);
        }

        /// <summary>Custom prediction uses the main-thread fallback and switching back preserves raw observations.</summary>
        [UnityTest]
        public IEnumerator CustomStrategy_UsesMainThreadFallbackAndPreservesObservation()
        {
            // Arrange. Warm up the worker path and record its accepted observation.
            PipelineGhost ghost = _detector.Publish("custom");
            Spatial spatial = ghost.GetComponent<Spatial>();
            Timestamp sampleTime = Timestamp.FromSeconds(1800000010);
            Double3 observation = new Double3(11, 0, 0);
            spatial.SetCartesianPosition(observation, sampleTime);
            _realm.Update();
            yield return WaitUntil(() => spatial.PositionTime.HasValue
                && spatial.PositionTime.Value.Equals(sampleTime)
                && Mathf.Abs(ghost.transform.position.x - (float)observation.X) < 0.01f);

            Extrapolation extrapolation = ghost.gameObject.AddComponent<Extrapolation>();
            ThreadRecordingStrategy custom = new ThreadRecordingStrategy();
            extrapolation.Strategy = custom;

            // Act. Switch to an application prediction strategy and advance the Realm.
            _realm.Update();

            // Assert. The application strategy runs on the main thread.
            Assert.That(custom.Calls, Is.GreaterThan(0));
            Assert.That(custom.ThreadId, Is.EqualTo(Thread.CurrentThread.ManagedThreadId));

            extrapolation.Strategy = new ConstantAccelerationExtrapolation();

            // Act and assert. Switching back to a built-in model preserves the observation.
            _realm.Update();
            Assert.That(spatial.Position, Is.EqualTo(observation));
            Assert.That(spatial.PositionTime, Is.EqualTo(sampleTime));
        }

        /// <summary>A custom prediction callback can dispose its Realm while processing timed reference input.</summary>
        [Test]
        public void CustomPrediction_CanDisposeRealmDuringTimedReferenceProcessing()
        {
            // Arrange. Have the prediction callback dispose the Realm during reference processing.
            PipelineGhost reference = _detector.Publish("dispose reference");
            PipelineGhost target = _detector.Publish("dispose target");
            Timestamp sampleTime = Timestamp.FromSeconds(1800000010);
            reference.GetComponent<Spatial>().SetCartesianPosition(default(Double3), sampleTime);
            target.GetComponent<Spatial>().SetCartesianPosition(new Double3(10, 0, 0), sampleTime);
            _realm.ReferenceFrame = new ReferenceFrame
            {
                Source = SpatialSetup.Source(_realm, reference.Key)
            };
            SpatialSetup.For(_realm).Timing.ClockReference = _realm.ReferenceFrame.Source;
            ThreadRecordingStrategy strategy = new ThreadRecordingStrategy
            {
                Predicting = _realm.Dispose
            };
            target.gameObject.AddComponent<Extrapolation>().Strategy = strategy;

            // Act. Advance the Realm through the disposing callback.
            Assert.DoesNotThrow(() => _realm.Update());

            // Assert. The callback runs once and disposal releases all tracking state.
            Assert.That(strategy.Calls, Is.EqualTo(1));
            Assert.That(_realm.Ghosts.Count, Is.Zero);
            Assert.That(_realm.Anchors.Count, Is.Zero);
        }

        /// <summary>Hook and worker failures remain isolated while a healthy sibling applies its same-cycle pose.</summary>
        [Test]
        public void HookAndWorkerFailures_KeepHealthySiblingOutput()
        {
            // Arrange. Combine a failing Ghost hook, a failing processor, and a healthy sibling.
            SpatialSetup.For(_realm).Timing.Playback = new SynchronousPlayback();
            PipelineGhost hookFailure = _detector.Publish("hook failure");
            PipelineGhost workerFailure = _detector.Publish("worker failure");
            PipelineGhost healthy = _detector.Publish("healthy sibling");
            hookFailure.Updating = () =>
            {
                throw new InvalidOperationException("hook callback failed");
            };
            workerFailure.gameObject.AddComponent<Extrapolation>().Strategy = new ThreadRecordingStrategy
            {
                Predicting = () =>
                {
                    throw new InvalidOperationException("worker processing failed");
                }
            };
            workerFailure.GetComponent<Spatial>().SetCartesianPosition(
                new Double3(3, 0, 0), Timestamp.FromSeconds(1800000010));
            healthy.GetComponent<Spatial>().SetCartesianPosition(new Double3(9, 0, 0));

            // Act. Run one update and capture both independent failures.
            ExpectedErrors.Verify(
                _realm.Update,
                "operation 'Ghost.OnUpdate'.*entity 'hook failure'.*hook callback failed",
                "Prepare spatial source.*worker processing failed");

            // Assert. The source stays active and the healthy sibling still receives its pose.
            Assert.That(_detector.IsActive, Is.True);
            Assert.That(hookFailure.IsAvailable, Is.False);
            Assert.That(hookFailure.UpdateCount, Is.EqualTo(1));
            Assert.That(workerFailure.IsAvailable, Is.False);
            Assert.That(workerFailure.LastError.Message, Does.Contain("worker processing failed"));
            Assert.That(workerFailure.UpdateCount, Is.EqualTo(1));
            Assert.That(healthy.IsAvailable, Is.True);
            Assert.That(healthy.UpdateCount, Is.EqualTo(1));
            Assert.That(healthy.transform.position.x, Is.EqualTo(9).Within(0.01f));
        }

        /// <summary>A parent control change rejects the whole old pose batch, including transitive attached children.</summary>
        [UnityTest]
        public IEnumerator ParentControlChange_RejectsDependentBatchBeforeApplyingAnyPose()
        {
            // Arrange. Warm up a three-level attachment chain.
            PipelineGhost grandparent = _detector.Publish("grandparent");
            PipelineGhost parent = _detector.Publish("parent");
            PipelineGhost child = _detector.Publish("child");
            Spatial grandSpatial = grandparent.GetComponent<Spatial>();
            Spatial parentSpatial = parent.GetComponent<Spatial>();
            Key grandKey = new Key("sdk", TestKind, "grandparent");
            grandSpatial.SetCartesianPosition(new Double3(10, 0, 0), Timestamp.FromSeconds(1));
            parentSpatial.Attach(grandKey, new Vector3(1, 0, 0));
            child.GetComponent<Spatial>().Attach(new Key("sdk", TestKind, "parent"), new Vector3(2, 0, 0));
            _realm.Update();
            yield return WaitUntil(() => Mathf.Abs(child.transform.position.x - 13f) < 0.01f);

            Extrapolation prediction = grandparent.gameObject.AddComponent<Extrapolation>();
            prediction.Strategy = new ThreadRecordingStrategy
            {
                Predicting = () => parentSpatial.Attach(grandKey, new Vector3(5, 0, 0))
            };
            grandSpatial.SetCartesianPosition(new Double3(20, 0, 0), Timestamp.FromSeconds(2));

            // Act. Change the parent control while a dependent batch still uses the old attachment.
            _realm.Update();

            // Assert. The invalid batch leaves every old pose intact.
            Assert.That(grandparent.transform.position.x, Is.EqualTo(10).Within(0.01f));
            Assert.That(parent.transform.position.x, Is.EqualTo(11).Within(0.01f));
            Assert.That(child.transform.position.x, Is.EqualTo(13).Within(0.01f));
            Assert.That(grandSpatial.Position, Is.EqualTo(new Double3(10, 0, 0)));

            // Act and assert. The next compatible batch updates the entire chain.
            yield return WaitUntil(() => Mathf.Abs(child.transform.position.x - 27f) < 0.01f);
            Assert.That(grandparent.transform.position.x, Is.EqualTo(20).Within(0.01f));
            Assert.That(parent.transform.position.x, Is.EqualTo(25).Within(0.01f));
            Assert.That(child.transform.position.x, Is.EqualTo(27).Within(0.01f));
        }

        /// <summary>A deferred conversion failure remains observable when newer work replaces completed packets.</summary>
        [UnityTest]
        public IEnumerator ConversionFailure_RemainsObservableThroughBurstUpdates()
        {
            // Arrange. Start with an available Ghost to observe the conversion failure.
            var origin = new GeoPosition(0, 45, 0);
            _realm.ReferenceFrame = new ReferenceFrame { Space = ReferenceSpace.Geographic, GeographicPosition = origin };
            PipelineGhost ghost = _detector.Publish("conversion failure");
            Spatial spatial = ghost.GetComponent<Spatial>();
            spatial.SetGeographicPosition(origin, Timestamp.FromSeconds(1));
            _realm.Update();
            yield return WaitUntil(() => ghost.IsAvailable);

            // Act. Queue an invalid conversion and send enough packets to overflow the pending buffer.
            LogAssert.Expect(LogType.Exception, new System.Text.RegularExpressions.Regex("Accept spatial input"));
            spatial.SetGeographicVelocity(new Double3(double.MaxValue, 0, double.MaxValue), origin,
                Timestamp.FromSeconds(2));
            for (int index = 0; index < 64; index++)
            {
                _realm.Update();
            }
            yield return WaitUntil(() => ghost.LastError != null);

            // Assert. The original error remains observable and the root becomes unavailable.
            Assert.That(ghost.LastError, Is.TypeOf<ArgumentOutOfRangeException>());
            Assert.That(ghost.IsAvailable, Is.False);
        }

        private IEnumerator WaitUntil(Func<bool> condition)
        {
            for (int frame = 0; frame < 120 && !condition(); frame++)
            {
                yield return null;
                _time.Seconds += 1d / 60d;
                _realm.Update();
            }

            Assert.That(condition(), Is.True, "The expected spatial result was not applied within the frame bound.");
        }

        private IEnumerator WaitForSpatialCompletion(Func<bool> condition)
        {
            for (int frame = 0; frame < 120 && !condition(); frame++)
            {
                yield return null;
            }

            Assert.That(condition(), Is.True, "The current worker packet did not complete within the frame bound.");
        }
    }
}
