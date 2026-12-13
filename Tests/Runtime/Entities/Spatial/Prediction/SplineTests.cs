using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Exercises spline prediction through timestamped input and public Realm projection.</summary>
    public sealed class SplineTests
    {
        private sealed class Detector : PresenceDetector
        {
            internal Ghost Publish(string id)
            {
                return GetOrCreate<Ghost>(id, new Kind("spline"));
            }
        }

        private Realm _realm;
        private Detector _source;

        /// <summary>Creates a population with a fixed reference and a large source origin.</summary>
        [SetUp]
        public void SetUp()
        {
            _realm = new Realm
            {
                ReferenceFrame = new ReferenceFrame
                {
                    Position = new Double3(1e9, -2e9, 3e9),
                    Coordinates = CoordinateSystem.NorthEastDown
                }
            };
            SpatialSetup.For(_realm).Timing.Playback = new SynchronousPlayback();
            _source = new Detector();
            _realm.GetOrCreateAnchor("splines", _source);
        }

        /// <summary>Releases all roots and their retained observations.</summary>
        [TearDown]
        public void TearDown()
        {
            _realm.Dispose();
        }

        /// <summary>
        /// Irregular pose and SDK velocity histories extend cubic motion, remain isolated on shared instances and exclude
        /// future-only derivatives.
        /// </summary>
        /// <param name="check">The behavior to verify.</param>
        [TestCase("FitsRecentPoses")]
        [TestCase("ExcludesFutureRates")]
        [TestCase("UsesSdkRates")]
        [TestCase("RespectsSdkConstraints")]
        [TestCase("AlignsEarlierRates")]
        public void CubicMotion_UsesTimestampedHistoryAndHonorsSdkDerivatives(string check)
        {
            // Arrange
            SplineExtrapolation strategy = new SplineExtrapolation();
            Spatial poses = Create("poses", strategy, out Extrapolation poseMotion);
            Spatial rates = Create("velocities", strategy, out Extrapolation rateMotion);
            Spatial future = Create("future derivative", strategy, out Extrapolation futureMotion);
            Double3 origin = ProjectionTestValues.Source(_realm).Position;
            Double3 velocity = new Double3(3, -2, 1);
            Double3 acceleration = new Double3(4, 2, -1);
            Double3 jerk = new Double3(-8, 6, 3);
            foreach (double time in new[] { 0d, 0.025d, 0.06d, 0.095d, 0.135d, 0.17d, 0.215d, 0.25d })
            {
                Double3 position = Path(origin, velocity, acceleration, jerk, time);
                poses.SetCartesianPosition(position, Stamp(time));
                future.SetCartesianPosition(position, Stamp(time));
                // SDK velocity is authoritative even when the observed pose follows a
                // different path. Its own quadratic history defines the future curvature.
                rates.SetCartesianPosition(origin, Stamp(time));
                rateMotion.GetComponent<Spatial>().SetCartesianVelocity(
                    velocity + acceleration * time + jerk * (0.5d * time * time),
                    Stamp(time));
            }

            futureMotion.GetComponent<Spatial>().SetCartesianVelocity(new Double3(10000, 0, 0), Stamp(0.8d));
            AdvanceClock();

            // Act. Extend the observed curves, constrain one with acceleration and advance the velocity-fed pose.
            _realm.Update();

            Double3 predicted = Path(origin, velocity, acceleration, jerk, 0.45d);
            Double3 current = Path(origin, velocity, acceleration, jerk, 0.25d);
            double poseError = SourceError(poses, predicted);
            double futureRateError = SourceError(future, predicted);
            double sdkRateError = SourceError(rates, origin + predicted - current);

            // Zero acceleration constrains the current curvature without discarding the measured rate change.
            poseMotion.GetComponent<Spatial>().SetCartesianAcceleration(default(Double3), Stamp(0.25d));
            _realm.Update();

            Double3 endpointVelocity = velocity + acceleration * 0.25d + jerk * (0.5d * 0.25d * 0.25d);
            Double3 constrained = current + endpointVelocity * 0.2d + jerk * (0.2d * 0.2d * 0.2d / 6d);
            double constrainedError = SourceError(poses, constrained);

            rates.SetCartesianPosition(origin, Stamp(0.3d));
            _realm.Update();

            // Assert
            Double3 aligned = Path(origin, velocity, acceleration, jerk, 0.5d)
                - Path(origin, velocity, acceleration, jerk, 0.3d);
            double alignedError = SourceError(rates, origin + aligned);
            switch (check)
            {
                case "FitsRecentPoses":
                    Assert.That(poseError, Is.LessThan(0.001d));
                    break;
                case "ExcludesFutureRates":
                    Assert.That(futureRateError, Is.LessThan(0.001d));
                    break;
                case "UsesSdkRates":
                    Assert.That(sdkRateError, Is.LessThan(0.001d));
                    break;
                case "RespectsSdkConstraints":
                    Assert.That(constrainedError, Is.LessThan(0.001d));
                    break;
                case "AlignsEarlierRates":
                    Assert.That(alignedError, Is.LessThan(0.001d));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
            }
        }

        /// <summary>A spline without observations preserves the request's starting pose.</summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("PreservesPosition")]
        [TestCase("PreservesRotation")]
        public void Spline_WithoutObservationsPreservesTheRequestedPose(string observation)
        {
            // Arrange
            SplineExtrapolation strategy = new SplineExtrapolation();
            Double3 position = new Double3(10, -5, 2);
            Quaternion rotation = Quaternion.AngleAxis(30, Vector3.up);

            // Act
            Prediction prediction = strategy.Predict(new PredictionRequest(
                default(ExtrapolationContext), default(ExtrapolationContext), position, rotation, 0, 0));

            // Assert
            switch (observation)
            {
                case "PreservesPosition":
                    Assert.That(prediction.Position, Is.EqualTo(position));
                    break;
                case "PreservesRotation":
                    Assert.That(Quaternion.Angle(prediction.Rotation, rotation), Is.LessThan(0.01f));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>
        /// Sparse streams upgrade from held to linear and quadratic motion; teleports and untimed input discard old curve
        /// estimates.
        /// </summary>
        /// <param name="check">The behavior to verify.</param>
        [TestCase("HoldsSingleObservation")]
        [TestCase("UsesLinearFit")]
        [TestCase("UsesQuadraticFit")]
        [TestCase("ClearsHistoryOnReset")]
        [TestCase("RecoversFitAfterReset")]
        [TestCase("UntimedInputClearsTimedFit")]
        public void SparseHistory_FallsBackAndRestartsAfterDiscontinuities(string check)
        {
            // Arrange
            Spatial spatial = Create("sparse", new SplineExtrapolation(), out Extrapolation motion);
            Double3 origin = ProjectionTestValues.Source(_realm).Position;
            spatial.SetCartesianPosition(origin, Stamp(0));
            motion.GetComponent<Spatial>().SetCartesianAcceleration(new Double3(100, 0, 0), Stamp(0));
            AdvanceClock();

            // Act. Build the first curve, then replace it with a new trajectory and untimed motion.
            _realm.Update();
            double heldError = SourceError(spatial, origin);

            motion.GetComponent<Spatial>().ClearAcceleration();

            spatial.SetCartesianPosition(origin + new Double3(1, 0, 0), Stamp(0.1d));
            _realm.Update();
            double linearError = SourceError(spatial, origin + new Double3(3, 0, 0));

            spatial.SetCartesianPosition(origin + new Double3(4, 0, 0), Stamp(0.2d));
            _realm.Update();
            double quadraticError = SourceError(spatial, origin + new Double3(16, 0, 0));

            spatial.SetCartesianPosition(origin + new Double3(1000, 0, 0), Stamp(0.3d));
            spatial.ResetPresentation();
            _realm.Update();
            double resetError = SourceError(spatial, origin + new Double3(1000, 0, 0));

            spatial.SetCartesianPosition(origin + new Double3(1001, 0, 0), Stamp(0.4d));
            _realm.Update();
            double recoveredError = SourceError(spatial, origin + new Double3(1003, 0, 0));

            spatial.SetCartesianPosition(origin);
            SpatialSetup.For(_realm).Timing.PredictionTime = 0.2f;
            motion.GetComponent<Spatial>().SetCartesianVelocity(new Double3(2, 0, 0));
            motion.GetComponent<Spatial>().SetCartesianAcceleration(new Double3(3, 0, 0));
            spatial.ResetPresentation();
            _realm.Update();

            // Assert
            double untimedError = SourceError(spatial, origin + new Double3(0.46d, 0, 0));
            switch (check)
            {
                case "HoldsSingleObservation":
                    Assert.That(heldError, Is.LessThan(0.001d));
                    break;
                case "UsesLinearFit":
                    Assert.That(linearError, Is.LessThan(0.001d));
                    break;
                case "UsesQuadraticFit":
                    Assert.That(quadraticError, Is.LessThan(0.001d));
                    break;
                case "ClearsHistoryOnReset":
                    Assert.That(resetError, Is.LessThan(0.001d));
                    break;
                case "RecoversFitAfterReset":
                    Assert.That(recoveredError, Is.LessThan(0.001d));
                    break;
                case "UntimedInputClearsTimedFit":
                    Assert.That(untimedError, Is.LessThan(0.001d));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
            }
        }

        /// <summary>
        /// Quaternion-log curves predict accelerating bank through angle wrapping in source, geographic and ECEF
        /// representations.
        /// </summary>
        /// <param name="space">The orientation representation supplied by the integration.</param>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase(RotationSpace.Source, "EstimatedDerivative")]
        [TestCase(RotationSpace.Geographic, "EstimatedDerivative")]
        [TestCase(RotationSpace.EarthCentered, "EstimatedDerivative")]
        [TestCase(RotationSpace.Source, "SuppliedDerivative")]
        [TestCase(RotationSpace.Geographic, "SuppliedDerivative")]
        [TestCase(RotationSpace.EarthCentered, "SuppliedDerivative")]
        [TestCase(RotationSpace.Source, "RecoversAfterDerivativeReset")]
        [TestCase(RotationSpace.Geographic, "RecoversAfterDerivativeReset")]
        [TestCase(RotationSpace.EarthCentered, "RecoversAfterDerivativeReset")]
        public void RotationHistory_ExtendsCurvesAcrossRotationSpaces(RotationSpace space, string observation)
        {
            // Arrange
            GeoPosition origin = new GeoPosition(48, 11, 1200);
            ReferenceFrame frame = new ReferenceFrame
            {
                Space = ReferenceSpace.Geographic,
                GeographicPosition = origin,
                Coordinates = CoordinateSystem.NorthEastDown
            };
            _realm.ReferenceFrame = frame;
            Spatial spatial = Create("bank", new SplineExtrapolation(), out Extrapolation motion);
            foreach (double time in new[] { 0d, 0.025d, 0.06d, 0.095d, 0.135d, 0.17d, 0.215d, 0.25d })
            {
                spatial.SetEarthCenteredPosition(origin.ToEarthCentered(), Stamp(time));
                double angle = Bank(time) * Mathf.Rad2Deg;
                Quaternion local = Quaternion.AngleAxis((float)angle, Vector3.forward);
                if (space == RotationSpace.Source)
                {
                    spatial.SetSourceRotation(
                        ProjectionTestValues.Local(_realm, frame).ToSimulationRotation(local, origin),
                        Stamp(time));
                }
                else if (space == RotationSpace.Geographic)
                {
                    spatial.SetGeographicRotation(0, 0, -angle, Stamp(time));
                }
                else
                {
                    spatial.SetEarthCenteredRotation(
                        ProjectionTestValues.Local(_realm, frame).ToEarthCenteredRotation(local, CoordinateSystem.NorthEastDown),
                        CoordinateSystem.NorthEastDown,
                        Stamp(time));
                }
            }

            AdvanceClock();

            // Act. Project pose-derived and supplied angular rates, then align a newer attitude with older rates.
            _realm.Update();
            Quaternion estimated = spatial.transform.rotation;

            foreach (double time in new[] { 0d, 0.05d, 0.1d, 0.15d, 0.2d, 0.25d })
            {
                motion.GetComponent<Spatial>().SetBodyAngularVelocity(new Double3(0, 0, 1.2d + 4d * time + 9d * time * time),
                    CoordinateSystem.Unity, Stamp(time));
            }

            _realm.Update();
            Quaternion supplied = spatial.transform.rotation;

            Quaternion later = Quaternion.AngleAxis((float)(Bank(0.3d) * Mathf.Rad2Deg), Vector3.forward);
            if (space == RotationSpace.Source)
            {
                spatial.SetSourceRotation(
                    ProjectionTestValues.Local(_realm, frame).ToSimulationRotation(later, origin),
                    Stamp(0.3d));
            }
            else if (space == RotationSpace.Geographic)
            {
                spatial.SetGeographicRotation(0, 0, -Bank(0.3d) * Mathf.Rad2Deg, Stamp(0.3d));
            }
            else
            {
                spatial.SetEarthCenteredRotation(
                    ProjectionTestValues.Local(_realm, frame).ToEarthCenteredRotation(later, CoordinateSystem.NorthEastDown),
                    CoordinateSystem.NorthEastDown,
                    Stamp(0.3d));
            }

            _realm.Update();

            // Assert
            Quaternion predicted = Quaternion.AngleAxis((float)(Bank(0.45d) * Mathf.Rad2Deg), Vector3.forward);
            switch (observation)
            {
                case "EstimatedDerivative":
                    Assert.That(Quaternion.Angle(estimated, predicted), Is.LessThan(0.08f));
                    break;
                case "SuppliedDerivative":
                    Assert.That(Quaternion.Angle(supplied, predicted), Is.LessThan(0.05f));
                    break;
                case "RecoversAfterDerivativeReset":
                    Assert.That(Quaternion.Angle(spatial.transform.rotation,
                        Quaternion.AngleAxis((float)(Bank(0.5d) * Mathf.Rad2Deg), Vector3.forward)), Is.LessThan(0.05f));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>
        /// Curved SDK angular rates retain noncommuting body/world composition instead of exponentiating their sum.
        /// </summary>
        /// <param name="world">Whether the SDK rates use world ECEF axes rather than model body axes.</param>
        /// <param name="localWorld">
        /// Whether world rates drive a tangent-space source orientation instead of an ECEF orientation.
        /// </param>
        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void AngularRateHistory_IntegratesChangingAxes(bool world, bool localWorld)
        {
            // Arrange
            GeoPosition origin = new GeoPosition(52, 13, 1000);
            ReferenceFrame frame = new ReferenceFrame { Space = ReferenceSpace.Geographic, GeographicPosition = origin };
            _realm.ReferenceFrame = frame;
            Spatial spatial = Create("changing axes", new SplineExtrapolation(), out Extrapolation motion);
            motion.MaximumExtrapolation = 0.4f;
            Quaternion observed = Quaternion.Euler(20, 30, 40);
            spatial.SetEarthCenteredPosition(origin.ToEarthCentered(), Stamp(0.2d));
            if (localWorld)
            {
                Quaternion local = ProjectionTestValues.Local(_realm, frame).ToUnityEarthCenteredRotation(
                    observed,
                    CoordinateSystem.NorthEastDown);
                spatial.SetSourceRotation(
                    ProjectionTestValues.Local(_realm, frame).ToSimulationRotation(local, origin),
                    Stamp(0.2d));
            }
            else
            {
                spatial.SetEarthCenteredRotation(observed, CoordinateSystem.NorthEastDown, Stamp(0.2d));
            }
            foreach (double time in new[] { 0d, 0.05d, 0.1d, 0.15d, 0.2d })
            {
                Double3 rate = new Double3(2, 1, 1.5) + new Double3(8, -4, 6) * (time - 0.2d);
                if (world)
                {
                    motion.GetComponent<Spatial>().SetEarthCenteredAngularVelocity(rate, Stamp(time));
                }
                else
                {
                    motion.GetComponent<Spatial>().SetBodyAngularVelocity(rate, CoordinateSystem.Unity, Stamp(time));
                }
            }

            AdvanceClock();

            // Act
            _realm.Update();
            // Independent quaternion RK4 reference at 10 us steps; step halving agrees
            // to 13 decimal places. These values also protect the acceleration model.
            Quaternion increment = world
                ? new Quaternion(0.5959129153f, 0.0307934963f, 0.5080088183f, 0.6211816147f)
                : new Quaternion(0.6545440819f, 0.0307934963f, 0.4298339296f, 0.6211816147f);
            ReferenceFrame axes = new ReferenceFrame
            {
                Position = default(Double3),
                Coordinates = CoordinateSystem.NorthEastDown
            };
            Quaternion raw = world
                ? increment * observed
                : observed * ProjectionTestValues.Local(_realm, axes).ToSimulationRotation(increment);
            Quaternion expected = ProjectionTestValues.Local(_realm, frame).ToUnityEarthCenteredRotation(
                raw,
                CoordinateSystem.NorthEastDown);

            // Assert
            Assert.That(Quaternion.Angle(spatial.transform.rotation, expected), Is.LessThan(0.05f));
        }

        private Spatial Create(string id, SplineExtrapolation strategy, out Extrapolation motion)
        {
            Ghost ghost = _source.Publish(id);
            Spatial spatial = ghost.gameObject.AddComponent<Spatial>();
            motion = ghost.gameObject.AddComponent<Extrapolation>();
            motion.Strategy = strategy;
            motion.MaximumExtrapolation = 0.2f;
            return spatial;
        }

        private void AdvanceClock()
        {
            _source.Publish("clock").gameObject.AddComponent<Spatial>()
                .SetCartesianPosition(ProjectionTestValues.Source(_realm).Position, Stamp(2d));
        }

        private double SourceError(Spatial spatial, Double3 expected)
        {
            Double3 presented = ProjectionTestValues.Local(_realm).ToSimulationPosition(spatial.transform.position);
            return Double3.Distance(presented, expected);
        }

        private static Double3 Path(Double3 origin, Double3 velocity, Double3 acceleration, Double3 jerk, double time)
        {
            return origin + velocity * time + acceleration * (0.5d * time * time) + jerk * (time * time * time / 6d);
        }

        private static double Bank(double seconds)
        {
            return 6d + 1.2d * seconds + 2d * seconds * seconds + 3d * seconds * seconds * seconds;
        }

        private static Timestamp Stamp(double seconds)
        {
            Timestamp offset = Timestamp.FromSeconds(seconds);
            return new Timestamp(1000000000000L + offset.Seconds, offset.Nanoseconds);
        }
    }
}
