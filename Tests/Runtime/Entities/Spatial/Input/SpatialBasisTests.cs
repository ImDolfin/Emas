using System;
using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Protects source-basis processing and independent pose-channel recovery.</summary>
    public sealed class SpatialBasisTests
    {
        private sealed class Source : PresenceDetector
        {
            /// <summary>Publishes a root whose Spatial is added by the integrator.</summary>
            /// <returns>The tracked root.</returns>
            internal Ghost Arrive()
            {
                return GetOrCreate<Ghost>("entity", new Kind("processing.basis"));
            }
        }

        private sealed class TimeSource : ITimeSource
        {
            /// <summary>Gets the deterministic receipt clock.</summary>
            public double ElapsedTime { get; set; } = 100;

            /// <summary>Gets UTC paired with the receipt clock.</summary>
            public Timestamp UtcTime => Timestamp.FromSeconds(1800000000 + ElapsedTime);
        }

        private sealed class Probe : IExtrapolationStrategy
        {
            /// <summary>Stores the number of complete-pose evaluations.</summary>
            internal int Calls;
            /// <summary>Stores copied scalar values from the last request.</summary>
            internal PredictionRequest Request;
            /// <summary>Stores whether the strategy could read a preceding position.</summary>
            internal bool HasOlderPosition;
            /// <summary>Stores whether compatible velocity history exists.</summary>
            internal bool HasVelocityHistory;

            /// <summary>Reads history during the call and predicts source-space linear motion.</summary>
            /// <param name="request">The independently timed pose channels.</param>
            /// <returns>The predicted source pose.</returns>
            public Prediction Predict(PredictionRequest request)
            {
                Calls++;
                Request = request;
                Timestamp time;
                Double3 value;
                HasOlderPosition = request.PositionContext.TryGetPositionSample(1, out time, out value);
                HasVelocityHistory = request.PositionContext.TryGetVelocitySample(0, out time, out value);
                Double3 velocity = request.PositionContext.Velocity.GetValueOrDefault();
                return request.CreatePrediction(velocity * request.PositionSeconds, Quaternion.identity, velocity);
            }
        }

        private sealed class Capture : Filter
        {
            /// <summary>Stores the last source-state copy received by the filter.</summary>
            internal FilterState Input;
            /// <summary>Counts estimator reset boundaries.</summary>
            internal int Resets;

            /// <summary>Observes source input without changing its values or timestamps.</summary>
            /// <param name="input">The compatible source-state copy.</param>
            /// <param name="context">The copied input conventions and processing time.</param>
            /// <returns>The unchanged state.</returns>
            protected override FilterState Process(FilterState input, FilterContext context)
            {
                Input = input;
                return input;
            }

            /// <summary>Records a processing-history reset.</summary>
            protected override void OnReset()
            {
                Resets++;
            }
        }

        private Realm _realm;
        private TimeSource _time;

        /// <summary>Creates one Realm with a deterministic main-thread provider.</summary>
        [SetUp]
        public void SetUp()
        {
            _time = new TimeSource();
            _realm = new Realm(_time);
            SpatialSetup.For(_realm).Timing.Playback = new SynchronousPlayback();
        }

        /// <summary>Releases source and processing lifetimes.</summary>
        [TearDown]
        public void TearDown()
        {
            _realm.Dispose();
        }

        /// <summary>
        /// Mapping edits preserve history; a local-to-shared transition excludes earlier pose and motion without changing raw
        /// getters.
        /// </summary>
        /// <param name="filtered">Whether an observation filter owns the prediction-history window.</param>
        [TestCase(false)]
        [TestCase(true)]
        public void BasisTransition_UsesOnlyCompatiblePoseMotionAndHistory(bool filtered)
        {
            // Arrange. Establish shared Cartesian pose and motion before changing how the source is interpreted.
            Source source = new Source();
            Anchor anchor = _realm.GetOrCreateAnchor("source", source);
            ReferenceFrame frame = new ReferenceFrame { Position = new Double3(100, 0, 0) };
            anchor.ReferenceFrame = frame;
            Ghost root = source.Arrive();
            Spatial spatial = root.gameObject.AddComponent<Spatial>();
            Capture capture = filtered ? root.gameObject.AddComponent<Capture>() : null;
            Probe probe = new Probe();
            Extrapolation prediction = root.gameObject.AddComponent<Extrapolation>();
            prediction.Strategy = probe;
            prediction.MaximumExtrapolation = 1;
            SpatialRuntime runtime = SpatialSetup.For(_realm);
            runtime.Timing.ClockReference = SpatialSetup.Source(_realm, root.Key);
            runtime.Timing.ClockMode = TimestampClock.Simulation;
            runtime.Timing.PredictionTime = 0.2f;
            Timestamp first = new Timestamp(1000, 0);
            spatial.SetCartesianPosition(new Double3(1, 0, 0), first);
            spatial.SetSourceRotation(Quaternion.AngleAxis(30, Vector3.up), first);
            spatial.SetCartesianVelocity(new Double3(4, 0, 0), first);
            spatial.SetCartesianAcceleration(new Double3(2, 0, 0), first);
            spatial.SetBodyAngularVelocity(new Double3(0, 1, 0), CoordinateSystem.Unity, first);

            // Act. Project the initial packet at the configured prediction time.
            _realm.Update();

            // Assert. The presentation uses the supplied motion on the shared clock.
            Assert.That(root.transform.position.x, Is.EqualTo(101.8).Within(0.001));
            Assert.That(runtime.Tick.SourceTime.Value, Is.EqualTo(first), "Clock capture must contain no presentation lead.");
            Assert.That(runtime.ProjectedTime.Value.ElapsedSince(first), Is.EqualTo(0.2).Within(1e-7));

            int resets = capture != null ? capture.Resets : 0;
            frame.Position = new Double3(200, 0, 0);
            frame.Coordinates = CoordinateSystem.NorthEastDown;

            // Act and assert. An unchanged basis retains the initial motion and time.
            _realm.Update();
            if (capture != null)
            {
                Assert.That(capture.Resets, Is.EqualTo(resets));
            }
            Assert.That(probe.Request.PositionContext.PositionTime, Is.EqualTo(first));
            Assert.That(probe.Request.PositionContext.Velocity, Is.EqualTo(new Double3(4, 0, 0)));
            Assert.That(runtime.Tick.SourceTime.Value, Is.EqualTo(first));
            Quaternion retainedRotation = root.transform.rotation;

            anchor.ReferenceFrame = null;
            probe.Calls = 0;

            // Act. Switch to an incompatible basis without supplying replacement data.
            _realm.Update();

            // Assert. Old pose and motion remain readable but cannot drive prediction.
            Assert.That(spatial.IsInRange, Is.False);
            Assert.That(probe.Calls, Is.Zero, "Old-basis channels must not enter the prediction model.");
            Assert.That(spatial.Position, Is.EqualTo(new Double3(1, 0, 0)));
            Assert.That(spatial.HasVelocity, Is.True);
            Assert.That(spatial.Velocity, Is.EqualTo(new Double3(4, 0, 0)));
            if (capture != null)
            {
                Assert.That(capture.Input.Position, Is.Null);
                Assert.That(capture.Input.Rotation, Is.Null);
                Assert.That(capture.Input.Velocity, Is.Null);
                Assert.That(capture.Input.Acceleration, Is.Null);
                Assert.That(capture.Input.AngularVelocity, Is.Null);
            }

            spatial.SetCartesianPosition(new Double3(100, 0, 0), new Timestamp(1001, 0));

            // Act and assert. Compatible position recovers placement before a compatible rotation arrives.
            _realm.Update();
            Assert.That(spatial.IsInRange, Is.True);
            Assert.That(root.transform.position.x, Is.EqualTo(100).Within(0.001));
            Assert.That(Quaternion.Angle(root.transform.rotation, retainedRotation), Is.LessThan(0.04));
            Assert.That(probe.Request.PositionContext.Velocity, Is.Null);
            Assert.That(probe.Request.PositionContext.Acceleration, Is.Null);
            Assert.That(probe.Request.RotationContext.Rotation, Is.Null);
            Assert.That(probe.Request.RotationContext.RotationTime, Is.Null);
            Assert.That(probe.Request.RotationContext.AngularVelocity, Is.Null);
            Assert.That(probe.HasOlderPosition, Is.False);
            Assert.That(probe.HasVelocityHistory, Is.False);

            Timestamp next = new Timestamp(1002, 0);
            spatial.SetCartesianPosition(new Double3(102, 0, 0), next);
            _realm.Update();
            Assert.That(probe.Request.PositionContext.Velocity.Value.X, Is.EqualTo(2).Within(1e-8));
            Assert.That(probe.Request.PositionContext.VelocityIsEstimated, Is.True);
            Assert.That(root.transform.position.x, Is.EqualTo(102.4).Within(0.001));
            spatial.SetCartesianVelocity(new Double3(3, 0, 0), next);
            spatial.SetBodyAngularVelocity(default(Double3), CoordinateSystem.Unity, next);
            _realm.Update();
            Assert.That(probe.Request.PositionContext.Velocity, Is.EqualTo(new Double3(3, 0, 0)));
            Assert.That(probe.Request.PositionContext.VelocityIsEstimated, Is.False);
            Assert.That(root.transform.position.x, Is.EqualTo(102.6).Within(0.001));

            runtime.ResetTime();
            _realm.Update();
            Assert.That(runtime.Tick.SourceTime, Is.Null);
            Assert.That(spatial.PositionTime, Is.Null);
            Assert.That(spatial.Velocity, Is.EqualTo(new Double3(3, 0, 0)));
            Assert.That(probe.Request.PositionContext.Velocity, Is.EqualTo(new Double3(3, 0, 0)));
            Assert.That(probe.Request.PositionContext.Acceleration, Is.Null);
            Assert.That(root.transform.position.x, Is.EqualTo(102.6).Within(0.001));
        }

        /// <summary>A fresh Cartesian position can recover from geographic input before attitude arrives.</summary>
        [Test]
        public void PositionSpaceTransition_RecoversChannelsIndependently()
        {
            // Arrange. Supply geographic position and rotation with separate motion timestamps.
            GeoPosition origin = new GeoPosition(52, 13, 1000);
            _realm.ReferenceFrame = new ReferenceFrame { Space = ReferenceSpace.Geographic, GeographicPosition = origin };
            Source source = new Source();
            _realm.GetOrCreateAnchor("source", source);
            Ghost root = source.Arrive();
            Spatial spatial = root.gameObject.AddComponent<Spatial>();
            spatial.SetGeographicPosition(origin);
            spatial.SetGeographicRotation(25, 10, 5);
            spatial.SetGeographicVelocity(new Double3(1, 2, 3), origin);
            _realm.Update();
            Quaternion retained = root.transform.rotation;
            Double3 rawVelocity = spatial.Velocity;

            _realm.ReferenceFrame = null;
            spatial.SetCartesianPosition(new Double3(3, 4, 5));

            // Act. Project a new Cartesian position after removing the geographic reference.
            _realm.Update();

            // Assert. Position recovers without discarding the retained raw motion and attitude.
            Assert.That(spatial.IsInRange, Is.True);
            Assert.That(Vector3.Distance(root.transform.position, new Vector3(3, 4, 5)), Is.LessThan(0.001));
            Assert.That(Quaternion.Angle(root.transform.rotation, retained), Is.LessThan(0.04));
            Assert.That(spatial.RotationSpace, Is.EqualTo(RotationSpace.Geographic));
            Assert.That(spatial.Velocity, Is.EqualTo(rawVelocity));

            Quaternion rotation = Quaternion.Euler(7, 40, 3);
            spatial.SetSourceRotation(rotation);

            // Act and assert. A compatible replacement attitude now controls rotation.
            _realm.Update();
            Assert.That(Quaternion.Angle(root.transform.rotation, rotation), Is.LessThan(0.04));
        }

        /// <summary>
        /// Prediction retains relative precision when lead and elapsed time exceed the absolute SDK timestamp range.
        /// </summary>
        [Test]
        public void ExtremeEpoch_PreservesRelativePredictionWhenAbsoluteTargetOverflows()
        {
            // Arrange. Use an epoch whose absolute prediction target cannot be represented.
            Source source = new Source();
            _realm.GetOrCreateAnchor("source", source);
            Ghost root = source.Arrive();
            Spatial spatial = root.gameObject.AddComponent<Spatial>();
            Probe probe = new Probe();
            Extrapolation prediction = root.gameObject.AddComponent<Extrapolation>();
            prediction.Strategy = probe;
            prediction.MaximumExtrapolation = 1;
            SpatialRuntime runtime = SpatialSetup.For(_realm);
            runtime.Timing.ClockReference = SpatialSetup.Source(_realm, root.Key);
            runtime.Timing.ClockMode = TimestampClock.Simulation;
            runtime.Timing.PredictionTime = 0.2f;
            Timestamp time = new Timestamp(long.MaxValue, 900000000);
            spatial.SetCartesianPosition(new Double3(10, 0, 0), time);
            spatial.SetCartesianVelocity(new Double3(4, 0, 0), time);

            // Act. Advance the Realm with an explicit prediction interval.
            _realm.Update();

            // Assert. The available source time and relative prediction survive absolute overflow.
            Assert.That(runtime.Tick.SourceTime, Is.EqualTo(time));
            Assert.That(runtime.ProjectedTime, Is.Null);
            Assert.That(probe.Request.PositionSeconds, Is.EqualTo(0.2).Within(1e-7));
            Assert.That(root.transform.position.x, Is.EqualTo(10.8).Within(0.001));

            _time.ElapsedTime += 0.25;

            // Act and assert. Even an unrepresentable source target retains the relative pose evaluation.
            _realm.Update();
            Assert.That(runtime.Tick.SourceTime, Is.Null);
            Assert.That(runtime.ProjectedTime, Is.Null);
            Assert.That(probe.Request.PositionSeconds, Is.EqualTo(0.45).Within(1e-7));
            Assert.That(root.transform.position.x, Is.EqualTo(11.8).Within(0.001));
            Assert.That(spatial.PositionTime, Is.EqualTo(time));
            Assert.That(root.IsAvailable, Is.True);
        }

        /// <summary>Removing buffering does not advance a cached pose held before the earliest sample.</summary>
        [Test]
        public void BufferedTuning_PreservesTheHeldTrajectoryBeforeHistoryBegins()
        {
            // Arrange. Buffer playback before the oldest recorded pose.
            Source source = new Source();
            _realm.GetOrCreateAnchor("source", source);
            Ghost root = source.Arrive();
            Spatial spatial = root.gameObject.AddComponent<Spatial>();
            Probe probe = new Probe();
            Extrapolation prediction = root.gameObject.AddComponent<Extrapolation>();
            prediction.Strategy = probe;
            prediction.MaximumExtrapolation = 0.1f;
            SpatialRuntime runtime = SpatialSetup.For(_realm);
            runtime.Timing.ClockReference = SpatialSetup.Source(_realm, root.Key);
            runtime.Timing.ClockMode = TimestampClock.Simulation;
            runtime.Timing.Playback = new SynchronousPlayback(2);
            Timestamp time = new Timestamp(1000, 0);
            spatial.SetCartesianPosition(new Double3(10, 0, 0), time);
            spatial.SetCartesianVelocity(new Double3(100, 0, 0), time);
            _realm.Update();
            _time.ElapsedTime += 0.5;
            _realm.Update();
            Assert.That(root.transform.position.x, Is.EqualTo(10).Within(0.001));

            runtime.Timing.Playback = new SynchronousPlayback();
            _time.ElapsedTime += 0.01;
            probe.Calls = 0;

            // Act. Change the prediction model while playback still precedes retained history.
            _realm.Update();

            // Assert. The held position stays fixed during live tuning.
            Assert.That(probe.Calls, Is.EqualTo(1));
            Assert.That(probe.Request.PositionContext.Velocity, Is.EqualTo(new Double3(100, 0, 0)));
            Assert.That(root.transform.position.x, Is.EqualTo(10).Within(0.001),
                "A held historical target has no elapsed movement to carry into the new tuning transition.");
            _time.ElapsedTime += 0.3;

            // Act and assert. The tuned trajectory advances as playback reaches the earlier estimate.
            _realm.Update();
            Assert.That(root.transform.position.x, Is.EqualTo(20).Within(0.001));
            Assert.That(spatial.Position, Is.EqualTo(new Double3(10, 0, 0)));
            Assert.That(spatial.PositionTime, Is.EqualTo(time));
        }
    }
}
