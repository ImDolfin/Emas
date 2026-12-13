using System;
using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Exercises history-based acceleration through public source, strategy and projection APIs.</summary>
    public sealed class ConstantAccelerationTests
    {
        private sealed class Detector : PresenceDetector
        {
            internal Ghost Publish(string id)
            {
                return GetOrCreate<Ghost>(id, new Kind("acceleration"));
            }
        }

        private sealed class Probe : IExtrapolationStrategy
        {
            internal readonly ConstantAccelerationExtrapolation Model = new ConstantAccelerationExtrapolation();
            internal Action<ExtrapolationContext> Observed;

            /// <summary>Reads history during a complete prediction before delegating to the built-in model.</summary>
            /// <param name="request">The complete independently timed prediction request.</param>
            /// <returns>The acceleration model's full prediction.</returns>
            public Prediction Predict(PredictionRequest request)
            {
                Observed?.Invoke(request.PositionContext);
                return Model.Predict(request);
            }
        }

        private Realm _realm;
        private Detector _source;

        /// <summary>Creates an isolated Realm with a manually positioned Cartesian reference.</summary>
        [SetUp]
        public void SetUp()
        {
            _realm = new Realm { ReferenceFrame = new ReferenceFrame { Position = default(Double3) } };
            SpatialSetup.For(_realm).Timing.Playback = new SynchronousPlayback();
            _source = new Detector();
            _realm.GetOrCreateAnchor("samples", _source);
        }

        /// <summary>Releases the population after each consumer scenario.</summary>
        [TearDown]
        public void TearDown()
        {
            _realm.Dispose();
        }

        /// <summary>
        /// Irregular noisy position observations recover endpoint velocity and acceleration, while shared models, explicit SDK
        /// motion and resets stay isolated.
        /// </summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("EstimatesAcceleration")]
        [TestCase("EstimatesWithNoise")]
        [TestCase("NoAccelerationControl")]
        [TestCase("ZeroAccelerationOverridesFit")]
        [TestCase("SuppliedAccelerationOverridesFit")]
        [TestCase("ResumesAccelerationFit")]
        public void PositionHistory_EstimatesAccelerationAndRetainsSdkOverrides(string observation)
        {
            // Arrange
            ConstantAccelerationExtrapolation model = new ConstantAccelerationExtrapolation();
            Double3 origin = new Double3(1e9, -2e9, 3e9);
            _realm.ReferenceFrame.Position = origin;
            Spatial first = Create("first", model, 0.2f, out Extrapolation firstMotion);
            Spatial second = Create("second", model, 0.2f, out _);
            Spatial control = Create("constant velocity", new ConstantVelocityExtrapolation(), 0.2f, out _);
            Double3 velocity = new Double3(3, 1, -2);
            Double3 acceleration = new Double3(4, -2, 1);
            Double3 secondAcceleration = new Double3(-6, 3, 2);
            double[] times = { 0, 0.02, 0.055, 0.095, 0.14, 0.2 };
            for (int index = 0; index < times.Length; index++)
            {
                double time = times[index];
                Timestamp stamp = Stamp(time);
                first.SetCartesianPosition(Trajectory(origin, velocity, acceleration, time), stamp);
                control.SetCartesianPosition(Trajectory(origin, velocity, acceleration, time), stamp);
                // Deterministic millimetre noise must not become an unbounded second difference.
                double noise = index % 2 == 0 ? 0.001d : -0.001d;
                second.SetCartesianPosition(
                    Trajectory(origin, velocity, secondAcceleration, time) + new Double3(noise, 0, 0),
                    stamp);
                if (index == 0)
                {
                    _realm.Update();
                }
            }

            // Act. Compare estimated trajectories, then supply motion overrides and restart the clock.
            AdvanceClock(1.2d);
            _realm.Update();

            double fitError = SourceError(first, Trajectory(origin, velocity, acceleration, 0.4d));
            double noisyFitError = SourceError(second, Trajectory(origin, velocity, secondAcceleration, 0.4d));
            double controlError = SourceError(control, Trajectory(origin, velocity, acceleration, 0.4d));

            // Zero acceleration keeps the endpoint velocity estimate while replacing the fitted acceleration.
            Double3 endpoint = Trajectory(origin, velocity, acceleration, 0.2d);
            Double3 endpointVelocity = velocity + acceleration * 0.2d;
            firstMotion.GetComponent<Spatial>().SetCartesianAcceleration(default(Double3), Stamp(0.2d));
            _realm.Update();

            double zeroAccelerationError = SourceError(first, endpoint + endpointVelocity * 0.2d);

            firstMotion.GetComponent<Spatial>().ClearAcceleration();
            firstMotion.GetComponent<Spatial>().SetCartesianAcceleration(new Double3(8, 0, 0), Stamp(0.2d));
            firstMotion.GetComponent<Spatial>().SetCartesianVelocity(new Double3(17, 0, 0), Stamp(0.2d));
            _realm.Update();

            Double3 supplied = endpoint + new Double3(17d * 0.2d + 4d * 0.2d * 0.2d, 0, 0);
            double suppliedError = SourceError(first, supplied);

            // Restart with a single observation and the same strategy.
            SpatialSetup.For(_realm).ResetTime();
            firstMotion.GetComponent<Spatial>().ClearVelocity();
            firstMotion.GetComponent<Spatial>().ClearAcceleration();
            first.SetCartesianPosition(origin + new Double3(5, 0, 0), new Timestamp(1, 0));
            _source.Publish("restart clock").gameObject.AddComponent<Spatial>()
                .SetCartesianPosition(origin, new Timestamp(2, 0));
            _realm.Update();

            // Assert
            switch (observation)
            {
                case "EstimatesAcceleration":
                    Assert.That(fitError, Is.LessThan(0.001d));
                    break;
                case "EstimatesWithNoise":
                    Assert.That(noisyFitError, Is.LessThan(0.03d));
                    break;
                case "NoAccelerationControl":
                    Assert.That(controlError, Is.GreaterThan(0.05d));
                    break;
                case "ZeroAccelerationOverridesFit":
                    Assert.That(zeroAccelerationError, Is.LessThan(0.001d));
                    break;
                case "SuppliedAccelerationOverridesFit":
                    Assert.That(suppliedError, Is.LessThan(0.001d));
                    break;
                case "ResumesAccelerationFit":
                    Assert.That(SourceError(first, origin + new Double3(5, 0, 0)), Is.LessThan(0.001d));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>
        /// SDK velocity history supplies missing acceleration, excludes future-only fit samples and yields to explicit
        /// acceleration without changing other strategies.
        /// </summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("PredictsFromHistory")]
        [TestCase("LatestHistorySampleAvailable")]
        [TestCase("PreviousHistorySampleAvailable")]
        [TestCase("NewestHistoryTime")]
        [TestCase("NewestHistoryVelocity")]
        [TestCase("PreviousHistoryTime")]
        [TestCase("FutureVelocityExcluded")]
        [TestCase("FutureAccelerationExcluded")]
        [TestCase("ZeroAccelerationRetained")]
        public void VelocityHistory_RespectsObservationTimeAndExplicitAcceleration(string observation)
        {
            // Arrange
            Probe probe = new Probe();
            Spatial spatial = Create("velocity samples", probe, 0.1f, out Extrapolation motion);
            spatial.SetCartesianPosition(default(Double3), Stamp(0.2d));
            foreach (double time in new[] { 0d, 0.03d, 0.07d, 0.11d, 0.16d })
            {
                motion.GetComponent<Spatial>().SetCartesianVelocity(new Double3(2d + 6d * time, 0, 0), Stamp(time));
            }
            AdvanceClock(1.2d);

            Double3 currentVelocity = default(Double3);
            bool foundNewest = false;
            Timestamp newest = default(Timestamp);
            Double3 newestVelocity = default(Double3);
            bool foundPrevious = false;
            Timestamp previous = default(Timestamp);
            probe.Observed = context =>
            {
                foundNewest = context.TryGetVelocitySample(0, out newest, out newestVelocity);
                foundPrevious = context.TryGetVelocitySample(1, out previous, out _);
                currentVelocity = context.Velocity.Value;
            };

            // Act. Project the velocity fit with successive future samples and an eligible override.
            _realm.Update();
            float initialPrediction = spatial.transform.position.x;
            motion.GetComponent<Spatial>().SetCartesianVelocity(new Double3(1000, 0, 0), Stamp(0.5d));
            _realm.Update();
            double futureVelocityError = spatial.transform.position.x - (currentVelocity.X * 0.1d + 0.03d);

            motion.GetComponent<Spatial>().SetCartesianAcceleration(new Double3(1000, 0, 0), Stamp(0.5d));
            _realm.Update();
            double futureAccelerationError = spatial.transform.position.x - (currentVelocity.X * 0.1d + 0.03d);

            motion.GetComponent<Spatial>().ClearAcceleration();
            motion.GetComponent<Spatial>().SetCartesianAcceleration(default(Double3), Stamp(0.1d));
            _realm.Update();
            double zeroAccelerationError = spatial.transform.position.x - currentVelocity.X * 0.1d;

            // Assert
            switch (observation)
            {
                case "PredictsFromHistory":
                    Assert.That(initialPrediction, Is.EqualTo(3.2d * 0.1d + 3d * 0.01d).Within(0.0001d));
                    break;
                case "LatestHistorySampleAvailable":
                    Assert.That(foundNewest, Is.True);
                    break;
                case "PreviousHistorySampleAvailable":
                    Assert.That(foundPrevious, Is.True);
                    break;
                case "NewestHistoryTime":
                    Assert.That(newest, Is.EqualTo(Stamp(0.16d)));
                    break;
                case "NewestHistoryVelocity":
                    Assert.That(newestVelocity.X, Is.EqualTo(2.96d).Within(1e-9));
                    break;
                case "PreviousHistoryTime":
                    Assert.That(previous, Is.EqualTo(Stamp(0.11d)));
                    break;
                case "FutureVelocityExcluded":
                    Assert.That(futureVelocityError, Is.EqualTo(0).Within(0.0001d));
                    break;
                case "FutureAccelerationExcluded":
                    Assert.That(futureAccelerationError, Is.EqualTo(0).Within(0.0001d));
                    break;
                case "ZeroAccelerationRetained":
                    Assert.That(zeroAccelerationError, Is.EqualTo(0).Within(0.0001d));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>
        /// A reset requested by a strategy preserves the current prediction context and restarts estimation on the next pass.
        /// </summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("StrategyReadsHistory")]
        [TestCase("PredictionBeforeReset")]
        [TestCase("ResetLeavesCurrentPassIntact")]
        [TestCase("ResetChangesNextPass")]
        [TestCase("FreshHistoryRestoresFit")]
        public void StrategyComposition_AppliesHistoryResetOnNextPass(string observation)
        {
            // Arrange
            Probe probe = new Probe();
            Spatial spatial = Create("live history", probe, 0.1f, out Extrapolation motion);
            foreach (double time in new[] { 0d, 0.1d, 0.2d })
            {
                spatial.SetCartesianPosition(new Double3(time * time, 0, 0), Stamp(time));
            }

            bool checkedHistory = false;
            Double3 beforeReset = default(Double3);
            Double3 afterReset = default(Double3);
            probe.Observed = context =>
            {
                if (checkedHistory)
                {
                    return;
                }

                beforeReset = probe.Model.Predict(
                    new PredictionRequest(
                        context,
                        default(ExtrapolationContext),
                        default(Double3),
                        Quaternion.identity,
                        0.1d,
                        0)).Position;

                // Queue a reset without changing the context already passed to the strategy.
                motion.Reset();
                afterReset = probe.Model.Predict(
                    new PredictionRequest(
                        context,
                        default(ExtrapolationContext),
                        default(Double3),
                        Quaternion.identity,
                        0.1d,
                        0)).Position;

                checkedHistory = true;
            };
            AdvanceClock(1.2d);

            // Act. Project across the reset request, then rebuild the fit from fresh positions.
            _realm.Update();
            _realm.Update();
            float firstAfterReset = spatial.transform.position.x;

            spatial.SetCartesianPosition(new Double3(0.09d, 0, 0), Stamp(0.3d));
            spatial.SetCartesianPosition(new Double3(0.16d, 0, 0), Stamp(0.4d));
            _realm.Update();

            // Assert
            switch (observation)
            {
                case "StrategyReadsHistory":
                    Assert.That(checkedHistory, Is.True);
                    break;
                case "PredictionBeforeReset":
                    Assert.That(beforeReset.X, Is.EqualTo(0.05d).Within(0.00001d));
                    break;
                case "ResetLeavesCurrentPassIntact":
                    Assert.That(afterReset, Is.EqualTo(beforeReset));
                    break;
                case "ResetChangesNextPass":
                    Assert.That(firstAfterReset, Is.EqualTo(0.04d).Within(0.00001d));
                    break;
                case "FreshHistoryRestoresFit":
                    Assert.That(spatial.transform.position.x, Is.EqualTo(0.25d).Within(0.00001d));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>
        /// Accelerating bank is recovered from orientation or body/world rate histories across axis conventions, including
        /// quaternion wrap and zero-rate/reset recovery.
        /// </summary>
        /// <param name="space">The source attitude representation used by the SDK mapping.</param>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase(RotationSpace.Source, "PredictsAcceleratingBank")]
        [TestCase(RotationSpace.Geographic, "PredictsAcceleratingBank")]
        [TestCase(RotationSpace.EarthCentered, "PredictsAcceleratingBank")]
        [TestCase(RotationSpace.Source, "ResetHoldsObservation")]
        [TestCase(RotationSpace.Geographic, "ResetHoldsObservation")]
        [TestCase(RotationSpace.EarthCentered, "ResetHoldsObservation")]
        [TestCase(RotationSpace.Source, "ResetKeepsSuppliedRate")]
        [TestCase(RotationSpace.Geographic, "ResetKeepsSuppliedRate")]
        [TestCase(RotationSpace.EarthCentered, "ResetKeepsSuppliedRate")]
        [TestCase(RotationSpace.Source, "ResetKeepsWorldRate")]
        [TestCase(RotationSpace.Geographic, "ResetKeepsWorldRate")]
        [TestCase(RotationSpace.EarthCentered, "ResetKeepsWorldRate")]
        public void AngularHistory_PredictsAcceleratingBankAcrossRotationSpaces(RotationSpace space, string observation)
        {
            bool checkedObservation = false;

            // Arrange
            GeoPosition origin = new GeoPosition(52, 13, 1000);
            ReferenceFrame frame = new ReferenceFrame
            {
                Space = ReferenceSpace.Geographic,
                GeographicPosition = origin,
                Coordinates = CoordinateSystem.NorthEastDown
            };
            _realm.ReferenceFrame = frame;
            ConstantAccelerationExtrapolation model = new ConstantAccelerationExtrapolation();
            Spatial observed = Create("observed bank", model, 0.15f, out _);
            Spatial supplied = Create("body rates", model, 0.15f, out Extrapolation body);
            Spatial world = Create("world rates", model, 0.15f, out Extrapolation earth);
            foreach (double time in new[] { 0d, 0.02d, 0.05d, 0.09d, 0.14d, 0.2d })
            {
                Timestamp stamp = Stamp(time);
                double angle = 350d + 40d * time + 60d * time * time;
                double bodyAngle = 20d + 50d * time - 35d * time * time;
                SetAttitude(observed, frame, origin, space, angle, stamp);
                SetAttitude(supplied, frame, origin, space, bodyAngle, stamp);
                SetAttitude(world, frame, origin, space, angle, stamp);
                body.GetComponent<Spatial>().SetBodyAngularVelocity(
                    new Double3(0, 0, (50d - 70d * time) * Math.PI / 180d),
                    CoordinateSystem.Unity,
                    stamp);
                earth.GetComponent<Spatial>().SetGeographicAngularVelocity(
                    new Double3(0, -(40d + 120d * time) * Math.PI / 180d, 0),
                    origin,
                    stamp);
            }

            double future = 0.35d;
            Quaternion expected = Quaternion.AngleAxis((float)(350d + 40d * future + 60d * future * future), Vector3.forward);
            Quaternion suppliedExpected = Quaternion.AngleAxis(
                (float)(20d + 50d * future - 35d * future * future),
                Vector3.forward);

            // Act
            AdvanceClock(1.2d);
            _realm.Update();

            float[] initialErrors =
            {
                Quaternion.Angle(observed.transform.rotation, expected),
                Quaternion.Angle(world.transform.rotation, expected),
                Quaternion.Angle(supplied.transform.rotation, suppliedExpected)
            };

            // Override fitted motion and reset the other histories.
            body.GetComponent<Spatial>().ClearAngularVelocity();
            body.GetComponent<Spatial>().SetBodyAngularVelocity(default(Double3), CoordinateSystem.Unity, Stamp(0.2d));
            observed.ResetPresentation();
            world.ResetPresentation();
            _realm.Update();

            // Assert
            if (observation == "PredictsAcceleratingBank")
            {
                checkedObservation = true;
                Assert.That(initialErrors, Is.All.LessThan(0.1f));
            }
            Quaternion held = Quaternion.AngleAxis((float)(350d + 40d * 0.2d + 60d * 0.04d), Vector3.forward);
            Quaternion suppliedHeld = Quaternion.AngleAxis((float)(20d + 50d * 0.2d - 35d * 0.04d), Vector3.forward);
            switch (observation)
            {
                case "ResetHoldsObservation":
                    checkedObservation = true;
                    Assert.That(Quaternion.Angle(observed.transform.rotation, held), Is.LessThan(0.1f));
                    break;
                case "ResetKeepsSuppliedRate":
                    checkedObservation = true;
                    Assert.That(Quaternion.Angle(supplied.transform.rotation, suppliedHeld), Is.LessThan(0.1f));
                    break;
            }
            Quaternion worldHeldRate = Quaternion.AngleAxis(
                (float)(350d + 40d * 0.2d + 60d * 0.04d + 64d * 0.15d),
                Vector3.forward);
            if (observation == "ResetKeepsWorldRate")
            {
                checkedObservation = true;
                Assert.That(Quaternion.Angle(world.transform.rotation, worldHeldRate), Is.LessThan(0.1f),
                    "SDK angular rate survives reset, but its earlier acceleration-fitting window does not.");
            }

            if (!checkedObservation)
            {
                throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>
        /// Changing angular axes integrate in body or world order instead of using a single averaged rotation vector.
        /// </summary>
        /// <param name="world">True to supply ECEF world rates; false to supply model body rates.</param>
        /// <param name="small">True to check the small-angle noncommuting path against numerical integration.</param>
        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        [TestCase(true, true)]
        public void AngularAcceleration_IntegratesChangingAxesInTheSelectedFrame(bool world, bool small)
        {
            // Arrange
            GeoPosition origin = new GeoPosition(52, 13, 1000);
            ReferenceFrame frame = new ReferenceFrame { Space = ReferenceSpace.Geographic, GeographicPosition = origin };
            _realm.ReferenceFrame = frame;
            Spatial spatial = Create("mixed axes", new ConstantAccelerationExtrapolation(), 0.4f, out Extrapolation motion);
            Quaternion observed = Quaternion.Euler(20, 30, 40);
            spatial.SetEarthCenteredPosition(origin.ToEarthCentered(), Stamp(0.2d));
            spatial.SetEarthCenteredRotation(observed, CoordinateSystem.NorthEastDown, Stamp(0.2d));
            Double3 endpointRate = small ? new Double3(0.1, 0.05, 0.075) : new Double3(2, 1, 1.5);
            Double3 acceleration = small ? new Double3(8e-6, -4e-6, 6e-6) : new Double3(8, -4, 6);
            foreach (double time in new[] { 0d, 0.05d, 0.1d, 0.15d, 0.2d })
            {
                Double3 rate = endpointRate + acceleration * (time - 0.2d);
                if (world)
                {
                    motion.GetComponent<Spatial>().SetEarthCenteredAngularVelocity(rate, Stamp(time));
                }
                else
                {
                    motion.GetComponent<Spatial>().SetBodyAngularVelocity(rate, CoordinateSystem.Unity, Stamp(time));
                }
            }

            // Act
            AdvanceClock(1.2d);
            _realm.Update();

            // Independent quaternion RK4 reference, integrating q'=q*omega/2 or omega*q/2
            // for 0.4 s at 10 us steps; step halving agrees to 13 decimal places.
            Quaternion increment = world
                ? new Quaternion(0.5959129153f, 0.0307934963f, 0.5080088183f, 0.6211816147f)
                : new Quaternion(0.6545440819f, 0.0307934963f, 0.4298339296f, 0.6211816147f);
            if (small)
            {
                increment = world
                    ? new Quaternion(0.01999790173f, 0.00999863170f, 0.01499842963f, 0.9996375135f)
                    : new Quaternion(0.01999790493f, 0.00999863170f, 0.01499842536f, 0.9996375135f);
            }
            ReferenceFrame bodyAxes = new ReferenceFrame
            {
                Position = default(Double3),
                Coordinates = CoordinateSystem.NorthEastDown
            };
            Quaternion raw = world
                ? increment * observed
                : observed * ProjectionTestValues.Manual(bodyAxes).ToSimulationRotation(increment);
            Quaternion expected = ProjectionTestValues.Local(_realm, frame).ToUnityEarthCenteredRotation(
                raw,
                CoordinateSystem.NorthEastDown);

            // Assert
            Assert.That(Quaternion.Angle(spatial.transform.rotation, expected), Is.LessThan(0.05f));
        }

        private Spatial Create(string id, IExtrapolationStrategy strategy, float horizon, out Extrapolation motion)
        {
            Ghost ghost = _source.Publish(id);
            Spatial spatial = ghost.gameObject.AddComponent<Spatial>();
            motion = ghost.gameObject.AddComponent<Extrapolation>();
            motion.Strategy = strategy;
            motion.MaximumExtrapolation = horizon;
            return spatial;
        }

        private void AdvanceClock(double time)
        {
            Spatial clock = _source.Publish("delivery clock").gameObject.AddComponent<Spatial>();
            if (_realm.ReferenceFrame.Space == ReferenceSpace.Geographic)
            {
                clock.SetEarthCenteredPosition(_realm.ReferenceFrame.Position, Stamp(time));
            }
            else
            {
                clock.SetCartesianPosition(default(Double3), Stamp(time));
            }
        }

        private double SourceError(Spatial spatial, Double3 expected)
        {
            Double3 presented = ProjectionTestValues.Local(_realm).ToSimulationPosition(spatial.transform.position);
            return Double3.Distance(presented, expected);
        }

        private static Double3 Trajectory(Double3 origin, Double3 velocity, Double3 acceleration, double time)
        {
            return origin + velocity * time + acceleration * (0.5d * time * time);
        }

        private static Timestamp Stamp(double time)
        {
            Timestamp relative = Timestamp.FromSeconds(time);
            return new Timestamp(1000000000000L + relative.Seconds, relative.Nanoseconds);
        }

        private static void SetAttitude(
            Spatial spatial,
            ReferenceFrame frame,
            GeoPosition origin,
            RotationSpace space,
            double angle,
            Timestamp time)
        {
            spatial.SetEarthCenteredPosition(origin.ToEarthCentered(), time);
            Quaternion local = Quaternion.AngleAxis((float)angle, Vector3.forward);
            if (space == RotationSpace.Source)
            {
                spatial.SetSourceRotation(ProjectionTestValues.Manual(frame).ToSimulationRotation(local, origin), time);
            }
            else if (space == RotationSpace.Geographic)
            {
                spatial.SetGeographicRotation(0, 0, -angle, time);
            }
            else
            {
                spatial.SetEarthCenteredRotation(
                    ProjectionTestValues.Manual(frame).ToEarthCenteredRotation(local, CoordinateSystem.NorthEastDown),
                    CoordinateSystem.NorthEastDown,
                    time);
            }
        }
    }
}
