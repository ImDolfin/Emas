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
        /// A local-to-shared transition excludes old pose and motion from prediction while retaining raw observations.
        /// </summary>
        /// <param name="filtered">Whether an observation filter owns the prediction-history window.</param>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase(false, "SuppressesIncompatiblePosition")]
        [TestCase(true, "SuppressesIncompatiblePosition")]
        [TestCase(false, "SkipsPredictionUntilFreshPosition")]
        [TestCase(true, "SkipsPredictionUntilFreshPosition")]
        [TestCase(false, "RetainsRawVelocity")]
        [TestCase(true, "RetainsRawVelocity")]
        [TestCase(true, "ExcludesIncompatibleFilterInput")]
        [TestCase(false, "FreshPositionRestoresRange")]
        [TestCase(true, "FreshPositionRestoresRange")]
        [TestCase(false, "FreshPositionProjects")]
        [TestCase(true, "FreshPositionProjects")]
        [TestCase(false, "ExcludesIncompatibleVelocity")]
        [TestCase(true, "ExcludesIncompatibleVelocity")]
        [TestCase(false, "ExcludesIncompatibleRotation")]
        [TestCase(true, "ExcludesIncompatibleRotation")]
        [TestCase(false, "ExcludesIncompatiblePositionHistory")]
        [TestCase(false, "ExcludesIncompatibleVelocityHistory")]
        [TestCase(true, "ExcludesIncompatiblePositionHistory")]
        [TestCase(true, "ExcludesIncompatibleVelocityHistory")]
        public void BasisTransition_UsesOnlyCompatiblePoseMotionAndHistory(bool filtered, string observation)
        {
            bool checkedObservation = false;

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

            _realm.Update();

            // Act. Leave the local basis, then publish the first position in shared coordinates.
            anchor.ReferenceFrame = null;
            probe.Calls = 0;
            _realm.Update();
            bool wasInRange = spatial.IsInRange;
            int callsBeforeFreshInput = probe.Calls;
            Double3 retainedVelocity = spatial.Velocity;
            FilterState incompatibleInput = capture == null ? default : capture.Input;

            spatial.SetCartesianPosition(new Double3(100, 0, 0), new Timestamp(1001, 0));
            _realm.Update();

            // Assert. Compatible position recovers without reviving the earlier motion or history.
            switch (observation)
            {
                case "SuppressesIncompatiblePosition":
                    checkedObservation = true;
                    Assert.That(wasInRange, Is.False);
                    break;
                case "SkipsPredictionUntilFreshPosition":
                    checkedObservation = true;
                    Assert.That(callsBeforeFreshInput, Is.Zero);
                    break;
                case "RetainsRawVelocity":
                    checkedObservation = true;
                    Assert.That(retainedVelocity, Is.EqualTo(new Double3(4, 0, 0)));
                    break;
            }
            if (observation == "ExcludesIncompatibleFilterInput")
            {
                checkedObservation = true;
                Assert.That(incompatibleInput.Position.HasValue || incompatibleInput.Rotation.HasValue ||
                    incompatibleInput.Velocity.HasValue || incompatibleInput.Acceleration.HasValue ||
                    incompatibleInput.AngularVelocity.HasValue, Is.False);
            }

            switch (observation)
            {
                case "FreshPositionRestoresRange":
                    checkedObservation = true;
                    Assert.That(spatial.IsInRange, Is.True);
                    break;
                case "FreshPositionProjects":
                    checkedObservation = true;
                    Assert.That(root.transform.position.x, Is.EqualTo(100).Within(0.001));
                    break;
                case "ExcludesIncompatibleVelocity":
                    checkedObservation = true;
                    Assert.That(probe.Request.PositionContext.Velocity, Is.Null);
                    break;
                case "ExcludesIncompatibleRotation":
                    checkedObservation = true;
                    Assert.That(probe.Request.RotationContext.Rotation, Is.Null);
                    break;
                case "ExcludesIncompatiblePositionHistory":
                    checkedObservation = true;
                    Assert.That(probe.HasOlderPosition, Is.False);
                    break;
                case "ExcludesIncompatibleVelocityHistory":
                    checkedObservation = true;
                    Assert.That(probe.HasVelocityHistory, Is.False);
                    break;
            }

            if (!checkedObservation)
            {
                throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>Editing a local frame's mapping preserves the observation filter's history.</summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("DoesNotResetFilter")]
        [TestCase("RetainsFilterPositionTime")]
        [TestCase("RetainsFilterVelocity")]
        public void LocalFrameMappingEdit_DoesNotResetTheFilter(string observation)
        {
            // Arrange. Establish a local observation before changing its projection.
            Source source = new Source();
            Anchor anchor = _realm.GetOrCreateAnchor("source", source);
            ReferenceFrame frame = new ReferenceFrame { Position = new Double3(100, 0, 0) };
            anchor.ReferenceFrame = frame;
            Ghost root = source.Arrive();
            Spatial spatial = root.gameObject.AddComponent<Spatial>();
            Capture capture = root.gameObject.AddComponent<Capture>();
            Timestamp sample = new Timestamp(1000, 0);
            spatial.SetCartesianPosition(new Double3(1, 0, 0), sample);
            spatial.SetCartesianVelocity(new Double3(4, 0, 0), sample);
            _realm.Update();
            int previousResets = capture.Resets;

            // Act. Edit the existing frame without changing the observation basis.
            frame.Position = new Double3(200, 0, 0);
            frame.Coordinates = CoordinateSystem.NorthEastDown;
            _realm.Update();

            // Assert
            switch (observation)
            {
                case "DoesNotResetFilter":
                    Assert.That(capture.Resets, Is.EqualTo(previousResets));
                    break;
                case "RetainsFilterPositionTime":
                    Assert.That(capture.Input.PositionTime, Is.EqualTo(sample));
                    break;
                case "RetainsFilterVelocity":
                    Assert.That(capture.Input.Velocity, Is.EqualTo(new Double3(4, 0, 0)));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>A fresh Cartesian position can recover from geographic input before attitude arrives.</summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("RestoresRange")]
        [TestCase("RestoresPosition")]
        [TestCase("RestoresOrientation")]
        [TestCase("RetainsRotationSpace")]
        [TestCase("RetainsRawVelocity")]
        public void PositionSpaceTransition_RecoversChannelsIndependently(string observation)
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
            switch (observation)
            {
                case "RestoresRange":
                    Assert.That(spatial.IsInRange, Is.True);
                    break;
                case "RestoresPosition":
                    Assert.That(Vector3.Distance(root.transform.position, new Vector3(3, 4, 5)), Is.LessThan(0.001));
                    break;
                case "RestoresOrientation":
                    Assert.That(Quaternion.Angle(root.transform.rotation, retained), Is.LessThan(0.04));
                    break;
                case "RetainsRotationSpace":
                    Assert.That(spatial.RotationSpace, Is.EqualTo(RotationSpace.Geographic));
                    break;
                case "RetainsRawVelocity":
                    Assert.That(spatial.Velocity, Is.EqualTo(rawVelocity));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }

        }

        /// <summary>
        /// Prediction retains relative precision when lead and elapsed time exceed the absolute SDK timestamp range.
        /// </summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("TickHasNoSourceTime")]
        [TestCase("NoAbsoluteProjectedTime")]
        [TestCase("PreservesRelativeDuration")]
        [TestCase("ProjectsRelativeMotion")]
        [TestCase("RetainsInputTime")]
        [TestCase("RemainsAvailable")]
        public void ExtremeEpoch_PreservesRelativePredictionWhenAbsoluteTargetOverflows(string observation)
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

            _realm.Update();

            // Act. Advance the clock beyond the representable SDK epoch.
            _time.ElapsedTime += 0.25;
            _realm.Update();

            // Assert. Absolute overflow must not change the relative prediction interval.
            switch (observation)
            {
                case "TickHasNoSourceTime":
                    Assert.That(runtime.Tick.SourceTime, Is.Null);
                    break;
                case "NoAbsoluteProjectedTime":
                    Assert.That(runtime.ProjectedTime, Is.Null);
                    break;
                case "PreservesRelativeDuration":
                    Assert.That(probe.Request.PositionSeconds, Is.EqualTo(0.45).Within(1e-7));
                    break;
                case "ProjectsRelativeMotion":
                    Assert.That(root.transform.position.x, Is.EqualTo(11.8).Within(0.001));
                    break;
                case "RetainsInputTime":
                    Assert.That(spatial.PositionTime, Is.EqualTo(time));
                    break;
                case "RemainsAvailable":
                    Assert.That(root.IsAvailable, Is.True);
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>Removing buffering does not advance a cached pose held before the earliest sample.</summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("StartsAtHeldPosition")]
        [TestCase("ReachesNewPrediction")]
        public void BufferedTuning_PreservesTheHeldTrajectoryBeforeHistoryBegins(string observation)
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
            runtime.Timing.Playback = new SynchronousPlayback();
            _time.ElapsedTime += 0.01;
            probe.Calls = 0;

            // Act. Disable buffering and allow the tuning transition to complete.
            _realm.Update();
            float firstTunedPosition = root.transform.position.x;
            _time.ElapsedTime += 0.3;
            _realm.Update();

            // Assert. The transition starts at the held pose before reaching the newly predicted position.
            switch (observation)
            {
                case "StartsAtHeldPosition":
                    Assert.That(firstTunedPosition, Is.EqualTo(10).Within(0.001));
                    break;
                case "ReachesNewPrediction":
                    Assert.That(root.transform.position.x, Is.EqualTo(20).Within(0.001));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }
    }
}
