using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Tests
{
    /// <summary>Exercises the public observation-filter extension and its prediction boundary.</summary>
    public sealed class FilterTests
    {
        /// <summary>Identifies the automatic processing-reset boundary exercised by a consumer scenario.</summary>
        public enum ResetBoundary
        {
            /// <summary>Raw input leaves the presentation radius during projection.</summary>
            Range,
            /// <summary>The integrator explicitly restarts the SDK clock.</summary>
            Clock,
            /// <summary>A completion pass discovers a changed shared/local input role.</summary>
            InputBasis,
            /// <summary>A detector supplies new data after its input role changes.</summary>
            InputBasisSetter
        }

        private sealed class Detector : PresenceDetector
        {
            /// <summary>Stores an application action for the next source update.</summary>
            internal Action NextUpdate;

            internal Presence Report(string id)
            {
                return Detect(id, new Kind("filtered"));
            }

            internal Ghost Publish(string id)
            {
                return GetOrCreate<Ghost>(id, new Kind("filtered"));
            }

            /// <summary>Runs a queued SDK-style update callback once.</summary>
            protected override void OnUpdate()
            {
                Action update = NextUpdate;
                NextUpdate = null;
                update?.Invoke();
            }
        }

        private sealed class Offset : Filter
        {
            internal int Calls;
            internal Timestamp? BodySample;
            internal bool SawRelabeledBodyRate;

            /// <summary>Demonstrates a source-coordinate observation correction.</summary>
            /// <param name="input">The preceding observation estimate.</param>
            /// <param name="context">The filter's clock and axes.</param>
            /// <returns>A translated estimate without changing the raw Spatial channel.</returns>
            protected override FilterState Process(FilterState input, FilterContext context)
            {
                Calls++;
                if (input.AngularVelocityIsWorld && input.AngularVelocity.HasValue && BodySample.HasValue
                    && Nullable.Equals(input.AngularVelocityTime, BodySample))
                {
                    SawRelabeledBodyRate = true;
                }

                if (input.Position.HasValue)
                {
                    input.Position += new Double3(100, 0, 0);
                }

                return input;
            }
        }

        private sealed class Scale : Filter
        {
            /// <summary>Demonstrates a second estimator operating on the first estimator's result.</summary>
            /// <param name="input">The preceding observation estimate.</param>
            /// <param name="context">The filter's clock and axes.</param>
            /// <returns>A scaled pose and any supplied linear motion.</returns>
            protected override FilterState Process(FilterState input, FilterContext context)
            {
                input.Position *= 2d;
                input.Velocity *= 2d;
                input.Acceleration *= 2d;
                return input;
            }
        }

        private sealed class AngularProbe : Filter
        {
            internal Double3 Rate;

            /// <summary>Reads the public quaternion-world angular conversion used by custom estimators.</summary>
            /// <param name="input">The preceding filtered pose and SDK angular motion.</param>
            /// <param name="context">Source coordinate and orientation conventions.</param>
            /// <returns>The unchanged estimate.</returns>
            protected override FilterState Process(FilterState input, FilterContext context)
            {
                Rate = context.WorldAngularVelocity(input);
                return input;
            }
        }

        private sealed class RecoveringFilter : Filter
        {
            internal bool Invalid = true;
            internal int Resets;

            /// <summary>Demonstrates an estimator that first produces an invalid attitude and later recovers.</summary>
            /// <param name="input">Accepted observations.</param>
            /// <param name="context">Filter timing and coordinates.</param>
            /// <returns>An invalid first output or a finite translated estimate after recovery.</returns>
            protected override FilterState Process(FilterState input, FilterContext context)
            {
                if (Invalid)
                {
                    input.Rotation = new Quaternion(0, 0, 0, 0);
                }
                else if (input.Position.HasValue)
                {
                    input.Position += new Double3(10, 0, 0);
                }

                return input;
            }

            /// <summary>Records the framework discarding invalid estimator state.</summary>
            protected override void OnReset()
            {
                Resets++;
            }
        }

        private sealed class PoseEstimate : Filter
        {
            internal Double3? Position;
            internal Quaternion? Rotation;
            internal bool DropPosition;
            internal bool DropRotation;
            internal double Time;

            /// <summary>Supplies or withdraws independent estimated channels without editing accepted SDK input.</summary>
            /// <param name="input">The preceding pose estimate.</param>
            /// <param name="context">Source coordinate conventions and filter timing.</param>
            /// <returns>The estimate with the configured channels supplied or unavailable.</returns>
            protected override FilterState Process(FilterState input, FilterContext context)
            {
                Time = context.Time;
                input.Position = DropPosition ? null : Position ?? input.Position;
                input.Rotation = DropRotation ? null : Rotation ?? input.Rotation;
                return input;
            }
        }

        private sealed class Probe : IExtrapolationStrategy
        {
            internal Exception Failure;
            internal IExtrapolationStrategy Model = new ConstantAccelerationExtrapolation();
            internal int Calls;
            internal PredictionRequest Request;
            internal Prediction Result;
            internal Double3 HistoryPosition;

            /// <summary>Captures the exact state/history visible to an application predictor.</summary>
            /// <param name="request">Filtered observations and independent bounded horizons.</param>
            /// <returns>The delegated full prediction.</returns>
            public Prediction Predict(PredictionRequest request)
            {
                if (Failure != null)
                {
                    throw Failure;
                }
                Calls++;
                Request = request;
                request.PositionContext.TryGetPositionSample(0, out _, out HistoryPosition);
                Result = Model.Predict(request);
                return Result;
            }
        }

        private sealed class FailingFilter : Filter
        {
            internal bool Fail;
            internal bool FailProcessing = true;
            internal Action Resetting;

            /// <summary>Fails processing on demand to exercise the entity boundary.</summary>
            /// <param name="input">Accepted observation state.</param>
            /// <param name="context">Source coordinates and processing timing.</param>
            /// <returns>The unchanged input while healthy.</returns>
            protected override FilterState Process(FilterState input, FilterContext context)
            {
                if (Fail && FailProcessing)
                {
                    throw new InvalidOperationException("filter calculation failed");
                }
                return input;
            }

            /// <summary>Fails cleanup too so it cannot hide the primary error or stop cleanup of other roots.</summary>
            protected override void OnReset()
            {
                if (Fail)
                {
                    Resetting?.Invoke();
                    throw new InvalidOperationException("filter cleanup failed");
                }
            }
        }

        private sealed class Capture : Filter
        {
            internal readonly Dictionary<Timestamp, FilterState> Samples = new Dictionary<Timestamp, FilterState>();
            /// <summary>Stores processing order, including repeated held-input calls.</summary>
            internal readonly List<Timestamp> Times = new List<Timestamp>();
            /// <summary>Runs a one-shot SDK-style callback during processing.</summary>
            internal Action Processing;

            /// <summary>Records the observation estimates visible to the next filter.</summary>
            /// <param name="input">The preceding filter's corrected observations.</param>
            /// <param name="context">Source coordinates and local processing time.</param>
            /// <returns>The unchanged observations.</returns>
            protected override FilterState Process(FilterState input, FilterContext context)
            {
                if (input.PositionTime.HasValue)
                {
                    Samples[input.PositionTime.Value] = input;
                    Times.Add(input.PositionTime.Value);
                }
                Action processing = Processing;
                Processing = null;
                processing?.Invoke();
                return input;
            }
        }

        private Realm _realm;
        private Detector _source;

        /// <summary>Creates an isolated Cartesian consumer with synchronous spatial computation.</summary>
        [SetUp]
        public void SetUp()
        {
            _realm = new Realm { ReferenceFrame = new ReferenceFrame { Position = default(Double3) } };
            SpatialSetup.For(_realm).Timing.Playback = new SynchronousPlayback();
            _source = new Detector();
            _realm.GetOrCreateAnchor("filters", _source);
        }

        /// <summary>Releases all filter instances and their Ghosts.</summary>
        [TearDown]
        public void TearDown()
        {
            _realm.Dispose();
        }

        /// <summary>
        /// Filter and strategy exceptions isolate a followed entity, freeze its reference and retain the primary error even if
        /// cleanup fails.
        /// </summary>
        /// <param name="failInStrategy">True to fail a prediction strategy; false to fail filter processing and cleanup.</param>
        [TestCase(false)]
        [TestCase(true)]
        public void ProcessingFailure_IsolatesReferenceAndPreservesPrimaryError(bool failInStrategy)
        {
            Ghost reference = _source.Publish("reference");
            Spatial spatial = reference.gameObject.AddComponent<Spatial>();
            spatial.SetCartesianPosition(new Double3(10, 0, 0));
            FailingFilter filter = null;
            Probe strategy = null;
            if (failInStrategy)
            {
                strategy = new Probe();
                reference.gameObject.AddComponent<Extrapolation>().Strategy = strategy;
            }
            else
            {
                filter = reference.gameObject.AddComponent<FailingFilter>();
            }
            Ghost healthy = _source.Publish("healthy");
            Spatial peer = healthy.gameObject.AddComponent<Spatial>();
            peer.SetCartesianPosition(new Double3(12, 0, 0));
            _realm.ReferenceFrame.Source = SpatialSetup.Source(_realm, reference.Key);
            SpatialSetup.For(_realm).Timing.ClockReference = _realm.ReferenceFrame.Source;
            _realm.Update();
            Assert.That(healthy.transform.position.x, Is.EqualTo(2).Within(0.001f));

            if (failInStrategy)
            {
                strategy.Failure = new InvalidOperationException("strategy calculation failed");
            }
            else
            {
                filter.Fail = true;
                // A nested report from a failing reset hook must not reach the detector failure handler.
                filter.Resetting = () => _source.Report("reference");
            }
            spatial.SetCartesianPosition(new Double3(20, 0, 0));
            peer.SetCartesianPosition(new Double3(22, 0, 0));
            if (failInStrategy)
            {
                ExpectedErrors.Verify(_realm.Update, "Prepare spatial source.*strategy calculation failed");
            }
            else
            {
                ExpectedErrors.Verify(
                    _realm.Update,
                    "Prepare spatial source.*filter calculation failed",
                    "Clear trait bindings.*Cannot report an entity while its initializer or binding cleanup is running");
            }
            Assert.That(_source.IsActive, Is.True);
            Assert.That(reference.IsAvailable, Is.False);
            Assert.That(reference.LastError.Message, Does.Contain("calculation failed"));
            Assert.That(ProjectionTestValues.Source(_realm).IsAvailable, Is.False);
            Assert.That(healthy.IsAvailable, Is.True);
            Assert.That(healthy.transform.position.x, Is.EqualTo(12).Within(0.001f));
            _realm.Update();

            if (failInStrategy)
            {
                strategy.Failure = null;
            }
            else
            {
                filter.Fail = false;
            }
            _realm.Update();
            Assert.That(reference.IsAvailable, Is.False);
            Assert.That(reference.LastError, Is.Not.Null);
            Assert.That(healthy.transform.position.x, Is.EqualTo(12).Within(0.001f));
        }

        /// <summary>
        /// Automatic reset-hook failures preserve the primary error and isolate the entity across range, clock and source-basis
        /// changes.
        /// </summary>
        /// <param name="boundary">The automatic reset entry point.</param>
        [TestCase(ResetBoundary.Range)]
        [TestCase(ResetBoundary.Clock)]
        [TestCase(ResetBoundary.InputBasis)]
        [TestCase(ResetBoundary.InputBasisSetter)]
        public void ResetFailure_IsolatesEntityAndCompletesOtherClockResets(ResetBoundary boundary)
        {
            bool basisReset = boundary == ResetBoundary.InputBasis || boundary == ResetBoundary.InputBasisSetter;
            Anchor anchor = _realm.GetOrCreateAnchor("filters", _source);
            if (basisReset)
            {
                anchor.ReferenceFrame = new ReferenceFrame { Position = default(Double3) };
            }
            Ghost bad = _source.Publish("bad reset");
            Spatial spatial = bad.gameObject.AddComponent<Spatial>();
            FailingFilter filter = bad.gameObject.AddComponent<FailingFilter>();
            filter.FailProcessing = false;
            spatial.SetCartesianPosition(new Double3(2, 0, 0), new Timestamp(10, 0));
            Ghost healthy = _source.Publish("healthy");
            Spatial peer = healthy.gameObject.AddComponent<Spatial>();
            peer.SetCartesianPosition(new Double3(1, 0, 0), new Timestamp(10, 0));
            _realm.ReferenceFrame.MaxDistance = 5;
            _realm.Update();

            int resetCalls = 0;
            filter.Resetting = () => resetCalls++;
            filter.Fail = true;
            if (boundary == ResetBoundary.Clock)
            {
                ExpectedErrors.Verify(
                    () =>
                    {
                        SpatialSetup.For(_realm).ResetTime();
                        _realm.Update();
                    },
                    "Accept spatial input.*filter cleanup failed",
                    "Clear trait bindings.*filter cleanup failed");
                Assert.That(peer.PositionTime, Is.Null, "The failed reset must not skip later entities.");
            }
            else if (basisReset)
            {
                anchor.ReferenceFrame = null;
                if (boundary == ResetBoundary.InputBasisSetter)
                {
                    _source.NextUpdate = () =>
                    {
                        spatial.SetCartesianPosition(new Double3(3, 0, 0), new Timestamp(11, 0));
                        peer.SetCartesianPosition(new Double3(2, 0, 0), new Timestamp(11, 0));
                    };
                }
                ExpectedErrors.Verify(
                    _realm.Update,
                    "Accept spatial input.*filter cleanup failed",
                    "Clear trait bindings.*filter cleanup failed");
            }
            else
            {
                spatial.SetCartesianPosition(new Double3(20, 0, 0), new Timestamp(11, 0));
                // Committing the out-of-range pose stages the reset for the next update.
                _realm.Update();
                Assert.That(spatial.IsInRange, Is.False);
                ExpectedErrors.Verify(
                    _realm.Update,
                    "Accept spatial input.*filter cleanup failed",
                    "Clear trait bindings.*filter cleanup failed");
            }
            Assert.That(_source.IsActive, Is.True);
            Assert.That(_source.LastError, Is.Null);
            Assert.That(bad.LastError.Message, Is.EqualTo("filter cleanup failed"));
            Assert.That(bad.IsAvailable, Is.False);
            Assert.That(bad.gameObject.activeSelf, Is.False);
            Assert.That(healthy.IsAvailable, Is.True);
            Assert.That(_realm.Query().Single(), Is.SameAs(healthy));
            int completedResets = resetCalls;
            filter.Fail = false;
            if (basisReset)
            {
                anchor.ReferenceFrame = new ReferenceFrame { Position = default(Double3) };
            }
            _realm.Update();
            Assert.That(
                resetCalls,
                Is.EqualTo(completedResets),
                "Failed roots must not retry application resets on later scope changes.");
            Assert.That(bad.IsAvailable, Is.False);
            Assert.That(bad.LastError, Is.Not.Null);
        }

        /// <summary>
        /// Pose-only packet correction preserves steady movement and blends an isolated correction at the automatic target,
        /// while supplied zero motion remains authoritative and reset starts a new trajectory.
        /// </summary>
        [Test]
        public void PacketCorrection_PreservesEstimatedMotionAndBlendsMeasurementJumps()
        {
            Spatial inferred = Create("estimated packet motion", out Probe model);
            SpatialSetup.For(_realm).Timing.PredictionTime = 0;
            inferred.gameObject.AddComponent<PacketCorrection>().Duration = 0.1f;
            Capture capture = inferred.gameObject.AddComponent<Capture>();
            Spatial stopped = Create("explicit zero packet motion", out Probe stoppedModel);
            SpatialSetup.For(_realm).Timing.PredictionTime = 0;
            stopped.gameObject.AddComponent<PacketCorrection>().Duration = 0.1f;
            stopped.SetCartesianVelocity(default(Double3), new Timestamp(1000, 0));
            stopped.SetBodyAngularVelocity(default(Double3), sampleTime: new Timestamp(1000, 0));
            Vector3 axis = new Vector3(1, 2, -1).normalized;

            // Replay a complete stream in one update so packet cadence and the correction curve are deterministic.
            for (int index = 0; index < 48; index++)
            {
                double seconds = index * 0.05d;
                double positionJump = index >= 32 ? 10d : 0;
                float rotationJump = index >= 32 ? 20f : 0;
                Timestamp time = Timestamp.FromSeconds(1000d + seconds);
                Double3 position = new Double3(10d * seconds + positionJump, 0, 0);
                Quaternion rotation = Quaternion.AngleAxis((float)(45d * seconds) + rotationJump, axis);
                inferred.SetCartesianPosition(position, time);
                inferred.SetSourceRotation(rotation, time);
                stopped.SetCartesianPosition(position, time);
                stopped.SetSourceRotation(rotation, time);
            }
            _realm.Update();

            // Correction must preserve sustained movement before and after the measurement jump.
            FilterState before = capture.Samples[Timestamp.FromSeconds(1001.55d)];
            Assert.That(before.Position.Value.X, Is.EqualTo(15.5d).Within(0.002d));
            Assert.That(Quaternion.Angle(before.Rotation.Value, Quaternion.AngleAxis(69.75f, axis)), Is.LessThan(0.03f));
            Assert.That(model.Request.Position.X, Is.EqualTo(inferred.Position.X).Within(0.002d));
            Assert.That(Quaternion.Angle(model.Request.Rotation, inferred.Rotation), Is.LessThan(0.03f));
            Assert.That(model.Request.PositionContext.PositionTime, Is.EqualTo(inferred.PositionTime));
            Assert.That(model.Request.RotationContext.RotationTime, Is.EqualTo(inferred.RotationTime));
            Assert.That(
                model.Result.Position.X,
                Is.EqualTo(inferred.Position.X + 10d * model.Request.PositionSeconds).Within(0.005d));
            Assert.That(inferred.HasVelocity || inferred.HasAngularVelocity, Is.False);
            Assert.That(inferred.Position.X - stoppedModel.Request.Position.X, Is.GreaterThan(0.3d));
            Assert.That(Quaternion.Angle(stoppedModel.Request.Rotation, stopped.Rotation), Is.GreaterThan(1f));

            // A single correction must not create a speed spike that overshoots on the next packet.
            FilterState arrival = capture.Samples[Timestamp.FromSeconds(1001.6d)];
            FilterState next = capture.Samples[Timestamp.FromSeconds(1001.65d)];
            Assert.That(arrival.Position.Value.X, Is.EqualTo(16d).Within(0.002d));
            Assert.That(Quaternion.Angle(arrival.Rotation.Value, Quaternion.AngleAxis(72f, axis)), Is.LessThan(0.03f));
            Assert.That(26.5d - next.Position.Value.X, Is.InRange(2d, 8d));
            Assert.That(Quaternion.Angle(next.Rotation.Value, Quaternion.AngleAxis(74.25f, axis)), Is.InRange(4f, 16f));

            inferred.SetCartesianPosition(new Double3(500, 0, 0), new Timestamp(1003, 0));
            inferred.SetSourceRotation(Quaternion.identity, new Timestamp(1003, 0));
            inferred.ResetPresentation();
            _realm.Update();
            Assert.That(model.Request.Position.X, Is.EqualTo(500d));
            Assert.That(Quaternion.Angle(model.Request.Rotation, Quaternion.identity), Is.LessThan(0.01f));
        }

        /// <summary>
        /// Untimed observations preserve estimated movement through packet correction without manual prediction lead or invented
        /// SDK motion.
        /// </summary>
        /// <returns>An iterator delivering untimed observations at real packet intervals.</returns>
        [UnityTest]
        public IEnumerator PacketCorrection_PreservesUntimedMovementAtAutomaticTarget()
        {
            Spatial spatial = Create("untimed estimated motion", out Probe model);
            model.Model = new ConstantVelocityExtrapolation();
            SpatialSetup.For(_realm).Timing.PredictionTime = 0;
            spatial.gameObject.AddComponent<PacketCorrection>().Duration = 0.1f;
            double started = Time.realtimeSinceStartupAsDouble;
            double elapsed;
            int checkedPackets = 0;
            do
            {
                elapsed = Time.realtimeSinceStartupAsDouble - started;
                Double3 position = new Double3(10d * elapsed, 0, 0);
                Quaternion rotation = Quaternion.AngleAxis((float)(45d * elapsed), Vector3.up);
                spatial.SetCartesianPosition(position);
                spatial.SetSourceRotation(rotation);
                _realm.Update();
                if (elapsed > 0.4d)
                {
                    Assert.That(model.Request.Position.X, Is.EqualTo(position.X).Within(0.03d));
                    Assert.That(Quaternion.Angle(model.Request.Rotation, rotation), Is.LessThan(0.15f));
                    Assert.That(spatial.transform.position.x, Is.EqualTo(position.X).Within(0.04d));
                    checkedPackets++;
                }
                yield return new WaitForSecondsRealtime(0.025f);
            }
            while (elapsed < 0.65d);
            Assert.That(checkedPackets, Is.GreaterThan(2));
            Assert.That(spatial.HasVelocity || spatial.HasAngularVelocity, Is.False);
        }

        /// <summary>
        /// Ordered custom filters feed pose and fitting history to one prediction without changing SDK values; attachments and
        /// distance bypass them.
        /// </summary>
        [Test]
        public void Filters_ChainBeforePredictionWithSeparateHistoryAndLifecycle()
        {
            Spatial first = Create("offset then scale", out Probe firstModel);
            Offset firstOffset = first.gameObject.AddComponent<Offset>();
            first.gameObject.AddComponent<Scale>();
            Spatial second = Create("scale then offset", out Probe secondModel);
            second.gameObject.AddComponent<Scale>();
            second.gameObject.AddComponent<Offset>();
            for (int index = 0; index < 2; index++)
            {
                Timestamp time = new Timestamp(1000 + index, 0);
                first.SetCartesianPosition(new Double3(10 + index, 0, 0), time);
                second.SetCartesianPosition(new Double3(10 + index, 0, 0), time);
                firstModel.Calls = secondModel.Calls = 0;
                _realm.Update();
                Assert.That(firstModel.Calls, Is.EqualTo(1));
                Assert.That(secondModel.Calls, Is.EqualTo(1));
            }

            Assert.That(firstModel.HistoryPosition.X, Is.EqualTo(222));
            Assert.That(secondModel.HistoryPosition.X, Is.EqualTo(122));
            Assert.That(firstModel.Result.Velocity.X, Is.EqualTo(2).Within(0.0001d));
            Assert.That(firstModel.Result.Position.X, Is.EqualTo(222 + 2 * firstModel.Request.PositionSeconds).Within(0.0001d));
            Assert.That(first.Position.X, Is.EqualTo(11));
            Assert.That(first.PositionTime, Is.EqualTo(new Timestamp(1001, 0)));

            first.Attach(second.GetComponent<Ghost>().Key, Vector3.zero);
            firstOffset.Calls = firstModel.Calls = 0;
            _realm.Update();
            Assert.That(firstOffset.Calls, Is.Zero);
            Assert.That(firstModel.Calls, Is.Zero);
            first.Detach();
            _realm.Update();
            Assert.That(firstOffset.Calls, Is.EqualTo(1));
            SpatialSetup.For(_realm).ProcessingDistance = 1;
            firstOffset.Calls = firstModel.Calls = 0;
            _realm.Update();
            Assert.That(firstOffset.Calls, Is.Zero);
            Assert.That(firstModel.Calls, Is.Zero);
            Assert.That(first.transform.position.x, Is.EqualTo(11).Within(0.0001f));
        }

        /// <summary>Complete packets, queued batches and SDK writes from filter callbacks retain observation order.
        /// Held input still advances filters.</summary>
        [Test]
        public void Filters_ReplayPacketsPublishedDuringProcessingWithoutDroppingChannels()
        {
            Spatial spatial = Create("coherent packets", out _);
            Capture capture = spatial.gameObject.AddComponent<Capture>();
            for (int index = 0; index < 3; index++)
            {
                PublishCompletePacket(spatial, index);
                _realm.Update();
            }

            // This packet arrives after input collection and must survive the next ordinary packet.
            capture.Processing = () => PublishCompletePacket(spatial, 4);
            PublishCompletePacket(spatial, 3);
            _realm.Update();
            PublishCompletePacket(spatial, 5);
            _realm.Update();

            PublishCompletePacket(spatial, 6);
            PublishCompletePacket(spatial, 7);
            _realm.Update();
            AssertCompletePackets(capture, 8);

            _realm.Update();
            Assert.That(capture.Times.Count, Is.EqualTo(9));
            Assert.That(capture.Times[8], Is.EqualTo(capture.Times[7]));
            Assert.That(_source.LastError, Is.Null);
        }

        /// <summary>
        /// Live processing observes filters and prediction components added, disabled or replaced after earlier projections.
        /// </summary>
        [Test]
        public void ProcessingComponents_ObserveLateAdditionDisablingAndReplacement()
        {
            Spatial spatial = _source.Publish("live processing").gameObject.AddComponent<Spatial>();
            spatial.SetCartesianPosition(new Double3(1, 0, 0));
            _realm.Update();

            // Filters must also work when prediction is absent, including after a
            // missing lookup or replacement of the component used to check presence.
            Offset filter = spatial.gameObject.AddComponent<Offset>();
            _realm.Update();
            Assert.That(filter.Calls, Is.EqualTo(1));
            filter.enabled = false;
            _realm.Update();
            Assert.That(filter.Calls, Is.EqualTo(1));
            UnityEngine.Object.DestroyImmediate(filter);
            filter = spatial.gameObject.AddComponent<Offset>();
            _realm.Update();
            Assert.That(filter.Calls, Is.EqualTo(1));

            // A cached prediction component must retain live enabled state and
            // release its place to a replacement without discarding the filter.
            Extrapolation extrapolation = spatial.gameObject.AddComponent<Extrapolation>();
            Probe first = new Probe();
            extrapolation.Strategy = first;
            _realm.Update();
            Assert.That(first.Calls, Is.EqualTo(1));
            Assert.That(first.Request.PositionContext.Position.Value.X, Is.EqualTo(101));
            extrapolation.enabled = false;
            _realm.Update();
            Assert.That(first.Calls, Is.EqualTo(1));
            extrapolation.enabled = true;
            _realm.Update();
            Assert.That(first.Calls, Is.EqualTo(2));
            UnityEngine.Object.DestroyImmediate(extrapolation);
            _realm.Update();
            Assert.That(first.Calls, Is.EqualTo(2));

            Probe replacement = new Probe();
            spatial.gameObject.AddComponent<Extrapolation>().Strategy = replacement;
            _realm.Update();
            Assert.That(replacement.Calls, Is.EqualTo(1));
            Assert.That(replacement.Request.PositionContext.Position.Value.X, Is.EqualTo(101));
            Assert.That(spatial.Position.X, Is.EqualTo(1));
        }

        /// <summary>
        /// Filters can supply missing pose channels, withdraw them and resume after disable/reset without changing raw SDK
        /// availability.
        /// </summary>
        [Test]
        public void Filters_SupplyMissingChannelsAndRetainIndependentAvailability()
        {
            Spatial positionOnly = Create("estimated heading", out Probe headingModel);
            positionOnly.SetCartesianPosition(new Double3(10, 0, 0));
            PoseEstimate heading = positionOnly.gameObject.AddComponent<PoseEstimate>();
            heading.Rotation = Quaternion.AngleAxis(90, Vector3.up);
            Spatial rotationOnly = Create("estimated position", out Probe positionModel);
            Quaternion rawRotation = Quaternion.AngleAxis(20, Vector3.forward);
            rotationOnly.SetSourceRotation(rawRotation);
            PoseEstimate position = rotationOnly.gameObject.AddComponent<PoseEstimate>();
            position.Position = new Double3(5, 6, 7);
            _realm.Update();

            Assert.That(headingModel.Request.RotationContext.Rotation.HasValue, Is.True);
            Assert.That(positionModel.Request.PositionContext.Position, Is.EqualTo(position.Position));
            Assert.That(Quaternion.Angle(positionOnly.transform.rotation, heading.Rotation.Value), Is.LessThan(0.01f));
            Assert.That(rotationOnly.transform.position, Is.EqualTo(new Vector3(5, 6, 7)));
            Assert.That(rotationOnly.IsInRange, Is.True);
            Assert.That(positionOnly.HasRotation, Is.False);
            Assert.That(rotationOnly.HasPosition, Is.False);
            Assert.That(positionOnly.Position, Is.EqualTo(new Double3(10, 0, 0)));
            Assert.That(Quaternion.Angle(rotationOnly.Rotation, rawRotation), Is.LessThan(0.01f));
            Assert.That(rotationOnly.TryGetObservedUnityPose(out _), Is.False,
                "An estimated position must not become a raw observation.");

            // Withdrawal stops writing that channel without invalidating the independent one.
            heading.DropRotation = true;
            position.DropPosition = true;
            _realm.Update();
            Assert.That(
                Quaternion.Angle(positionOnly.transform.rotation, Quaternion.AngleAxis(90, Vector3.up)),
                Is.LessThan(0.01f));
            Assert.That(positionOnly.IsInRange, Is.True);
            Assert.That(rotationOnly.IsInRange, Is.False);

            // Recovered estimates start from their valid output, rather than a missing channel's default pose.
            heading.DropRotation = false;
            heading.Rotation = Quaternion.AngleAxis(180, Vector3.up);
            position.DropPosition = false;
            position.Position = new Double3(7, 8, 9);
            _realm.Update();
            Assert.That(Quaternion.Angle(positionOnly.transform.rotation, heading.Rotation.Value), Is.LessThan(0.01f));
            Assert.That(rotationOnly.transform.position, Is.EqualTo(new Vector3(7, 8, 9)));

            heading.enabled = false;
            position.enabled = false;
            _realm.Update();
            Assert.That(positionOnly.IsInRange, Is.True);
            Assert.That(rotationOnly.IsInRange, Is.False);
            heading.Rotation = Quaternion.AngleAxis(45, Vector3.up);
            position.Position = new Double3(9, 10, 11);
            heading.enabled = true;
            position.enabled = true;
            _realm.Update();
            Assert.That(Quaternion.Angle(positionOnly.transform.rotation, heading.Rotation.Value), Is.LessThan(0.01f));
            Assert.That(rotationOnly.transform.position, Is.EqualTo(new Vector3(9, 10, 11)));

            positionOnly.ResetPresentation();
            rotationOnly.ResetPresentation();
            SpatialSetup.For(_realm).ResetTime();
            _realm.Update();
            Assert.That(Quaternion.Angle(positionOnly.transform.rotation, heading.Rotation.Value), Is.LessThan(0.01f));
            Assert.That(rotationOnly.transform.position, Is.EqualTo(new Vector3(9, 10, 11)));
            Assert.That(positionOnly.HasRotation || rotationOnly.HasPosition, Is.False);
        }

        /// <summary>
        /// An estimated pose can supply a followed reference; estimated-only positions use their own range while raw positions
        /// retain observation-based limits.
        /// </summary>
        [Test]
        public void Filters_SupplyFollowedReferenceAndPreserveObservationRange()
        {
            Spatial reference = Create("estimated reference", out _);
            PoseEstimate referenceEstimate = reference.gameObject.AddComponent<PoseEstimate>();
            referenceEstimate.Position = new Double3(100, 0, 0);
            referenceEstimate.Rotation = Quaternion.AngleAxis(90, Vector3.up);
            Spatial peer = Create("raw peer", out _);
            peer.SetCartesianPosition(new Double3(110, 0, 0));
            peer.SetSourceRotation(Quaternion.identity);
            Spatial estimated = Create("estimated peer", out _);
            PoseEstimate estimatedPose = estimated.gameObject.AddComponent<PoseEstimate>();
            estimatedPose.Position = new Double3(140, 0, 0);
            Spatial rawOutside = Create("raw outside", out _);
            rawOutside.SetCartesianPosition(new Double3(160, 0, 0));
            rawOutside.gameObject.AddComponent<PoseEstimate>().Position = new Double3(110, 0, 0);
            _realm.ReferenceFrame.Source = SpatialSetup.Source(_realm, reference.GetComponent<Ghost>().Key);
            SpatialSetup.For(_realm).Timing.ClockReference = _realm.ReferenceFrame.Source;
            _realm.ReferenceFrame.MaxDistance = 20;
            _realm.Update();

            Assert.That(ProjectionTestValues.Source(_realm).Position, Is.EqualTo(referenceEstimate.Position.Value));
            Assert.That(reference.transform.position, Is.EqualTo(Vector3.zero));
            Assert.That(Quaternion.Angle(reference.transform.rotation, Quaternion.identity), Is.LessThan(0.01f));
            Assert.That(Vector3.Distance(peer.transform.position, new Vector3(0, 0, 10)), Is.LessThan(0.0001f));
            Assert.That(peer.IsInRange, Is.True);
            Assert.That(estimated.IsInRange, Is.False);
            Assert.That(rawOutside.IsInRange, Is.False,
                "A filter must not pull an out-of-range raw observation into view.");
            Assert.That(reference.HasPosition || reference.HasRotation, Is.False);
            Assert.That(reference.TryGetObservedUnityPose(out _), Is.False);

            estimatedPose.Position = new Double3(120, 0, 0);
            _realm.Update();
            Assert.That(estimated.IsInRange, Is.True);
            Assert.That(Vector3.Distance(estimated.transform.position, new Vector3(0, 0, 20)), Is.LessThan(0.0001f));
            referenceEstimate.DropPosition = true;
            _realm.Update();
            Assert.That(reference.IsInRange, Is.False);
            Assert.That(ProjectionTestValues.Source(_realm).IsAvailable, Is.False);
            Assert.That(peer.IsInRange, Is.True, "Reference loss preserves the last valid frame for peers.");
            Assert.That(Vector3.Distance(peer.transform.position, new Vector3(0, 0, 10)), Is.LessThan(0.0001f));
            referenceEstimate.DropPosition = false;
            _realm.Update();
            Assert.That(reference.IsInRange && peer.IsInRange, Is.True);
            Assert.That(Vector3.Distance(peer.transform.position, new Vector3(0, 0, 10)), Is.LessThan(0.0001f));
        }

        /// <summary>
        /// Moving filter-only channels start arrival timing at their estimate, retain held age and independently refresh changed
        /// or recovered output.
        /// </summary>
        /// <returns>An iterator that advances the filter's unscaled receipt clock.</returns>
        [UnityTest]
        public IEnumerator Filters_MissingChannelsUseEstimateReceiptTimes()
        {
            // Let application uptime advance before the estimator supplies its first pose.
            yield return new WaitForSecondsRealtime(0.03f);
            Spatial spatial = Create("moving estimate", out Probe model);
            model.Model = new ConstantVelocityExtrapolation();
            spatial.SetCartesianVelocity(new Double3(10, 0, 0));
            spatial.SetBodyAngularVelocity(new Double3(0, 1, 0), CoordinateSystem.Unity);
            PoseEstimate estimate = spatial.gameObject.AddComponent<PoseEstimate>();
            estimate.Position = new Double3(5, 0, 0);
            estimate.Rotation = Quaternion.identity;
            _realm.Update();
            double firstReceipt = estimate.Time;
            Assert.That(model.Request.PositionSeconds, Is.EqualTo(0.2d).Within(0.00001d));
            Assert.That(model.Request.RotationSeconds, Is.EqualTo(0.2d).Within(0.00001d));
            Assert.That(spatial.transform.position.x, Is.EqualTo(7f).Within(0.0001f));
            Assert.That(Quaternion.Angle(spatial.transform.rotation,
                Quaternion.AngleAxis((float)(0.2d * 180d / Math.PI), Vector3.up)), Is.LessThan(0.01f));

            // Equal held estimates age normally instead of being marked fresh at every projection.
            yield return new WaitForSecondsRealtime(0.03f);
            _realm.Update();
            double heldAge = estimate.Time - firstReceipt;
            Assert.That(model.Request.PositionSeconds, Is.EqualTo(0.2d + heldAge).Within(0.00001d));
            Assert.That(model.Request.RotationSeconds, Is.EqualTo(0.2d + heldAge).Within(0.00001d));

            estimate.Position = new Double3(20, 0, 0);
            _realm.Update();
            double positionReceipt = estimate.Time;
            Assert.That(model.Request.PositionSeconds, Is.EqualTo(0.2d).Within(0.00001d));
            Assert.That(model.Request.RotationSeconds, Is.EqualTo(0.2d + positionReceipt - firstReceipt).Within(0.00001d));
            estimate.DropRotation = true;
            _realm.Update();
            yield return new WaitForSecondsRealtime(0.03f);
            estimate.DropRotation = false;
            estimate.Rotation = Quaternion.AngleAxis(45, Vector3.up);
            _realm.Update();
            Assert.That(model.Request.PositionSeconds, Is.EqualTo(0.2d + estimate.Time - positionReceipt).Within(0.00001d));
            Assert.That(model.Request.RotationSeconds, Is.EqualTo(0.2d).Within(0.00001d));

            spatial.ResetPresentation();
            SpatialSetup.For(_realm).ResetTime();
            SpatialSetup.For(_realm).Timing.PredictionTime = 0;
            _realm.Update();
            Assert.That(model.Request.PositionSeconds, Is.EqualTo(0d).Within(0.00001d));
            Assert.That(model.Request.RotationSeconds, Is.EqualTo(0d).Within(0.00001d));
            Assert.That(spatial.transform.position.x, Is.EqualTo(20f).Within(0.0001f));
            Assert.That(Quaternion.Angle(spatial.transform.rotation, estimate.Rotation.Value), Is.LessThan(0.01f));
            Assert.That(spatial.HasPosition || spatial.HasRotation, Is.False);
            Assert.That(spatial.PositionTime.HasValue || spatial.RotationTime.HasValue, Is.False);
        }

        /// <summary>
        /// Pose-only smoothing declares its effective age, so filtered-history prediction recovers sustained translation and
        /// bank without manual extra lead.
        /// </summary>
        /// <returns>An iterator that supplies observations across real filter updates.</returns>
        [UnityTest]
        public IEnumerator Smoothing_PredictsFromTheFilteredStateTime()
        {
            Spatial spatial = Create("smooth before predict", out Probe model);
            model.Model = new ConstantVelocityExtrapolation();
            Smoothing smoothing = spatial.gameObject.AddComponent<Smoothing>();
            smoothing.PositionHalfLife = 0.2f;
            smoothing.RotationHalfLife = 0.15f;
            spatial.SetCartesianPosition(default(Double3), new Timestamp(1000, 0));
            spatial.SetSourceRotation(Quaternion.identity, new Timestamp(1000, 0));
            _realm.Update();
            yield return new WaitForSecondsRealtime(0.03f);
            Timestamp creation = new Timestamp(1000, 100000000);
            spatial.SetCartesianPosition(new Double3(1, 0, 0), creation);
            spatial.SetSourceRotation(Quaternion.AngleAxis(9, Vector3.forward), creation);
            for (int frame = 0; frame < 4; frame++)
            {
                model.Calls = 0;
                _realm.Update();
                Assert.That(model.Calls, Is.EqualTo(1));
                double positionDelay = creation.ElapsedSince(model.Request.PositionContext.PositionTime.Value);
                double rotationDelay = creation.ElapsedSince(model.Request.RotationContext.RotationTime.Value);
                Assert.That(positionDelay, Is.GreaterThan(0));
                Assert.That(rotationDelay, Is.EqualTo(0));
                Assert.That(spatial.HasAngularVelocity, Is.False, "Filter-derived motion must remain separate from SDK data.");
                Assert.That(model.Request.Position.X, Is.InRange(0d, 1d));
                Assert.That(model.Result.Position.X,
                    Is.EqualTo(1 + 10 * (model.Request.PositionSeconds - positionDelay)).Within(0.001d));
                Quaternion expected = Quaternion.AngleAxis(
                    (float)(9 + 90 * (model.Request.RotationSeconds - rotationDelay)),
                    Vector3.forward);
                Assert.That(Quaternion.Angle(model.Result.Rotation, expected), Is.LessThan(0.05f));
                Assert.That(spatial.Position.X, Is.EqualTo(1));
                Assert.That(spatial.PositionTime, Is.EqualTo(creation));
                yield return null;
            }
        }

        /// <summary>
        /// Changing the supplied angular frame preserves independent creation times and never labels an older body rate as ECEF
        /// world motion.
        /// </summary>
        /// <param name="sourceRotation">Whether to use source quaternions with NED axes instead of geographic attitudes.</param>
        [TestCase(false)]
        [TestCase(true)]
        public void Filters_AngularFrameChangesExcludeFutureRates(bool sourceRotation)
        {
            GeoPosition origin = new GeoPosition(52, 13, 1000);
            _realm.ReferenceFrame = new ReferenceFrame
            {
                Space = ReferenceSpace.Geographic,
                GeographicPosition = origin,
                Coordinates = sourceRotation ? CoordinateSystem.NorthEastDown : CoordinateSystem.Unity
            };
            Spatial spatial = Create("angular frame", out Probe model);
            model.Model = new ConstantVelocityExtrapolation();
            Offset filter = spatial.gameObject.AddComponent<Offset>();
            AngularProbe angular = spatial.gameObject.AddComponent<AngularProbe>();
            Timestamp bodyTime = new Timestamp(1000, 0);
            spatial.SetGeographicPosition(origin, bodyTime);
            if (sourceRotation)
            {
                spatial.SetSourceRotation(Quaternion.identity, bodyTime);
            }
            else
            {
                spatial.SetGeographicRotation(0, 0, 0, bodyTime);
            }

            spatial.SetBodyAngularVelocity(new Double3(0, 1, 0), CoordinateSystem.Unity, bodyTime);
            _realm.Update();
            filter.BodySample = bodyTime;
            Timestamp attitudeTime = new Timestamp(1000, 100000000);
            Timestamp worldTime = new Timestamp(1000, 200000000);
            if (sourceRotation)
            {
                spatial.SetSourceRotation(Quaternion.AngleAxis(5, Vector3.up), attitudeTime);
            }
            else
            {
                spatial.SetGeographicRotation(0.1d * 180d / Math.PI, 0, 0, attitudeTime);
            }

            spatial.SetEarthCenteredAngularVelocity(default(Double3), worldTime);
            _realm.Update();
            Assert.That(filter.SawRelabeledBodyRate, Is.False);
            Assert.That(model.Request.RotationContext.ObservationTime, Is.EqualTo(attitudeTime));
            Assert.That(model.Request.RotationContext.LatestAngularVelocityTime, Is.EqualTo(worldTime));
            Assert.That(model.Request.RotationContext.AngularVelocityIsEstimated, Is.True,
                "The future-only zero world rate must not override motion at the older attitude.");
            Assert.That(spatial.AngularVelocity, Is.EqualTo(default(Double3)));
            Assert.That(spatial.RotationTime, Is.EqualTo(attitudeTime));
            spatial.SetEarthCenteredAngularVelocity(new Double3(0.3, -0.2, 0.1), new Timestamp(1000, 250000000));
            Timestamp nextAttitude = new Timestamp(1000, 300000000);
            if (sourceRotation)
            {
                spatial.SetSourceRotation(Quaternion.AngleAxis(15, Vector3.up), nextAttitude);
            }
            else
            {
                spatial.SetGeographicRotation(20, 0, 0, nextAttitude);
            }

            _realm.Update();
            Assert.That(model.Request.RotationContext.AngularVelocityIsWorld, Is.True);
            Assert.That(Double3.Distance(model.Result.AngularVelocity, angular.Rate), Is.LessThan(0.00001d),
                "Filter motion and prediction must use the same quaternion world axes, including mirrored source axes.");
        }

        /// <summary>
        /// An invalid custom estimate falls back to valid observations and can recover without corrupting SDK input or skipping
        /// prediction.
        /// </summary>
        [Test]
        public void Filters_InvalidOutputRetainsValidStateAndCanRecover()
        {
            Spatial spatial = Create("recovering filter", out Probe model);
            spatial.SetCartesianPosition(default(Double3), new Timestamp(1000, 0));
            RecoveringFilter filter = spatial.gameObject.AddComponent<RecoveringFilter>();
            _realm.Update();
            Assert.That(filter.Resets, Is.GreaterThanOrEqualTo(1));
            Assert.That(model.Calls, Is.EqualTo(1));
            Assert.That(spatial.transform.position, Is.EqualTo(Vector3.zero));
            Assert.That(spatial.HasRotation, Is.False);
            filter.Invalid = false;
            _realm.Update();
            Assert.That(model.Calls, Is.EqualTo(2));
            Assert.That(spatial.transform.position.x, Is.EqualTo(10).Within(0.0001f));
            Assert.That(spatial.Position, Is.EqualTo(default(Double3)));
            Assert.That(spatial.HasRotation, Is.False);
        }

        private Spatial Create(string id, out Probe model)
        {
            Spatial spatial = _source.Publish(id).gameObject.AddComponent<Spatial>();
            Extrapolation extrapolation = spatial.gameObject.AddComponent<Extrapolation>();
            model = new Probe();
            extrapolation.Strategy = model;
            SpatialSetup.For(_realm).Timing.PredictionTime = 0.2f;
            extrapolation.MaximumExtrapolation = 1;
            return spatial;
        }

        private static void PublishCompletePacket(Spatial spatial, int index)
        {
            Timestamp time = new Timestamp(1000, (uint)(index * 100000000));
            spatial.SetCartesianPosition(new Double3(index, 0, 0), time);
            spatial.SetSourceRotation(Quaternion.AngleAxis(index, Vector3.up), time);
            spatial.SetCartesianVelocity(new Double3(index + 1, 0, 0), time);
            spatial.SetCartesianAcceleration(new Double3(index * 0.1, 0, 0), time);
            spatial.SetBodyAngularVelocity(new Double3(0, (index + 1) * 0.1, 0), CoordinateSystem.Unity, time);
        }

        private static void AssertCompletePackets(Capture capture, int count)
        {
            Assert.That(capture.Times.Count, Is.EqualTo(count));
            for (int index = 0; index < count; index++)
            {
                Timestamp time = new Timestamp(1000, (uint)(index * 100000000));
                Assert.That(capture.Times[index], Is.EqualTo(time));
                FilterState sample = capture.Samples[time];
                Assert.That(sample.Position.Value.X, Is.EqualTo(index));
                Assert.That(sample.Velocity.Value.X, Is.EqualTo(index + 1));
                Assert.That(sample.Acceleration.Value.X, Is.EqualTo(index * 0.1));
                Assert.That(sample.AngularVelocity.Value.Y, Is.EqualTo((index + 1) * 0.1));
                Assert.That(sample.RotationTime, Is.EqualTo(time));
                Assert.That(sample.VelocityTime, Is.EqualTo(time));
                Assert.That(sample.AccelerationTime, Is.EqualTo(time));
                Assert.That(sample.AngularVelocityTime, Is.EqualTo(time));
            }
        }
    }
}
