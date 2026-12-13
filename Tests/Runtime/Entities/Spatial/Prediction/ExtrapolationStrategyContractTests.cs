using System;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Checks the full-pose prediction contract and the history supplied to custom strategies.</summary>
    public sealed class ExtrapolationStrategyContractTests : SpatialTestFixture
    {
        private sealed class VelocityHeadingExtrapolation : IExtrapolationStrategy
        {
            private readonly ConstantAccelerationExtrapolation _linear = new ConstantAccelerationExtrapolation();

            /// <summary>Combines built-in linear prediction with an application-specific heading.</summary>
            /// <param name="request">Both pose channels and their independent prediction durations.</param>
            /// <returns>A complete pose oriented along velocity when available.</returns>
            public Prediction Predict(PredictionRequest request)
            {
                Prediction linear = _linear.Predict(request);
                ExtrapolationContext context = request.RotationContext;
                if (request.RotationSeconds <= 0 || !context.Velocity.HasValue || !context.Rotation.HasValue)
                {
                    return linear;
                }

                Double3 velocity = context.Velocity.Value;
                Quaternion heading = Quaternion.LookRotation(
                    new Vector3((float)velocity.X, (float)velocity.Y, (float)velocity.Z));
                return new Prediction(linear.Position, heading, linear.Velocity);
            }
        }

        /// <summary>Application strategies receive estimated rates unless the source supplies explicit motion.</summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("PredictsFromEstimatedVelocity")]
        [TestCase("PredictsFromEstimatedAngularVelocity")]
        [TestCase("SelectsLinearRateByAvailability")]
        [TestCase("SelectsAngularRateByAvailability")]
        [TestCase("EstimatedLinearRate")]
        [TestCase("EstimatedAngularRate")]
        [TestCase("SuppliedZeroVelocity")]
        [TestCase("SuppliedZeroAngularVelocity")]
        public void ExtrapolationStrategies_UseEstimatedRatesUntilTheSourceSuppliesMotion(string observation)
        {
            // Arrange
            ReplaceRealmWithSimulatedClock();

            // Use two timestamped poses to estimate motion. Check the application strategy at the prediction limit.
            TestGhost ghost = _source.Publish("estimated-strategy");
            Spatial spatial = ghost.gameObject.AddComponent<Spatial>();
            Extrapolation extrapolation = ghost.gameObject.AddComponent<Extrapolation>();
            ExtrapolationContext linear = default(ExtrapolationContext);
            ExtrapolationContext angular = default(ExtrapolationContext);
            extrapolation.Strategy = new HalfSpeedExtrapolation
            {
                PositionObserved = context => linear = context,
                RotationObserved = context => angular = context
            };
            extrapolation.MaximumExtrapolation = 0.1f;
            spatial.SetCartesianPosition(default(Double3), new Timestamp(1000, 0));
            spatial.SetSourceRotation(Quaternion.identity, new Timestamp(1000, 0));
            _realm.Update();

            // Act. Publish the next pose and advance the shared clock.
            spatial.SetCartesianPosition(new Double3(8, 0, 0), new Timestamp(1001, 0));
            spatial.SetSourceRotation(Quaternion.Euler(0, 90, 0), new Timestamp(1001, 0));
            Spatial clock = _source.Publish("estimated-clock").gameObject.AddComponent<Spatial>();
            clock.SetCartesianPosition(default(Double3), new Timestamp(1002, 0));
            _realm.Update();

            Vector3 estimatedPosition = ghost.transform.position;
            Quaternion estimatedRotation = ghost.transform.rotation;
            ExtrapolationContext initialLinear = linear;
            ExtrapolationContext initialAngular = angular;

            // Supply zero rates, then clear the overrides without publishing new poses.
            extrapolation.GetComponent<Spatial>().SetCartesianVelocity(default(Double3), new Timestamp(1001, 0));
            extrapolation.GetComponent<Spatial>()
                .SetBodyAngularVelocity(default(Double3), CoordinateSystem.Unity, new Timestamp(1001, 0));
            _realm.Update();

            ExtrapolationContext suppliedLinear = linear;
            ExtrapolationContext suppliedAngular = angular;

            extrapolation.GetComponent<Spatial>().ClearVelocity();
            extrapolation.GetComponent<Spatial>().ClearAngularVelocity();
            _realm.Update();

            // Assert
            switch (observation)
            {
                case "PredictsFromEstimatedVelocity":
                    AssertPosition(estimatedPosition, new Vector3(8.4f, 0, 0), 0.001f);
                    break;
                case "PredictsFromEstimatedAngularVelocity":
                    AssertRotation(estimatedRotation, Quaternion.Euler(0, 94.5f, 0));
                    break;
                case "SelectsLinearRateByAvailability":
                    Assert.That(
                        new[] { initialLinear.VelocityIsEstimated, suppliedLinear.VelocityIsEstimated,
                            linear.VelocityIsEstimated },
                        Is.EqualTo(new[] { true, false, true }));
                    break;
                case "SelectsAngularRateByAvailability":
                    Assert.That(
                        new[] { initialAngular.AngularVelocityIsEstimated, suppliedAngular.AngularVelocityIsEstimated,
                            angular.AngularVelocityIsEstimated },
                        Is.EqualTo(new[] { true, false, true }));
                    break;
                case "EstimatedLinearRate":
                    Assert.That(initialLinear.Velocity, Is.EqualTo(new Double3(8, 0, 0)));
                    break;
                case "EstimatedAngularRate":
                    Assert.That(initialAngular.AngularVelocity.Value.Y, Is.EqualTo(Math.PI / 2).Within(0.00001));
                    break;
                case "SuppliedZeroVelocity":
                    Assert.That(suppliedLinear.Velocity, Is.EqualTo(default(Double3)));
                    break;
                case "SuppliedZeroAngularVelocity":
                    Assert.That(suppliedAngular.AngularVelocity, Is.EqualTo(default(Double3)));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>
        /// One full-pose strategy call supplies prediction, packet correction, smoothing and live tuning for each eligible
        /// Ghost.
        /// </summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("LiveTuningUsesOneCall")]
        [TestCase("OldStrategyNeverRuns")]
        [TestCase("ReferenceUsesOneCall")]
        [TestCase("PeerUsesOneCall")]
        [TestCase("ChannelsReachSharedTime")]
        public void ExtrapolationStrategies_RunOncePerGhostPerProjection(string observation)
        {
            // Arrange
            Spatial spatial = _source.Publish("single prediction").gameObject.AddComponent<Spatial>();
            Extrapolation extrapolation = spatial.gameObject.AddComponent<Extrapolation>();
            Smoothing smoothing = spatial.gameObject.AddComponent<Smoothing>();
            smoothing.PositionHalfLife = 0.2f;
            smoothing.RotationHalfLife = 0.2f;
            DistanceExtrapolation model = new DistanceExtrapolation();
            spatial.gameObject.AddComponent<PacketCorrection>().Duration = 0.25f;
            extrapolation.Strategy = model;
            SpatialSetup.For(_realm).Timing.PredictionTime = 0.2f;
            extrapolation.MaximumExtrapolation = 1;
            Timestamp positionTime = new Timestamp(1000, 0);
            Timestamp rotationTime = new Timestamp(1000, 100000000);
            spatial.SetCartesianPosition(new Double3(10, 0, 0), positionTime);
            spatial.SetSourceRotation(Quaternion.identity, rotationTime);
            spatial.SetCartesianVelocity(new Double3(5, 0, 0), positionTime);
            spatial.SetBodyAngularVelocity(new Double3(0, 1, 0), CoordinateSystem.Unity, positionTime);
            int[] callsPerProjection = new int[4];
            DistanceExtrapolation replacement = new DistanceExtrapolation();

            // Act. Project during live settings changes, then replace the strategy and follow the same root.
            for (int pass = 0; pass < 3; pass++)
            {
                model.Calls = 0;
                _realm.Update();
                callsPerProjection[pass] = model.Calls;
                // Editing these settings used to invoke old-settings and tangent previews as well.
                extrapolation.MaximumExtrapolation = 0.8f - pass * 0.1f;
                smoothing.PositionHalfLife += 0.1f;
            }

            extrapolation.Strategy = replacement;
            model.Calls = 0;
            _realm.Update();
            callsPerProjection[3] = replacement.Calls;

            _realm.ReferenceFrame = new ReferenceFrame
            {
                Source = SpatialSetup.Source(_realm, spatial.GetComponent<TestGhost>().Key)
            };
            SpatialSetup.For(_realm).Timing.ClockReference = _realm.ReferenceFrame.Source;
            Spatial peer = _source.Publish("single prediction peer").gameObject.AddComponent<Spatial>();
            peer.SetCartesianPosition(new Double3(40, 0, 0), positionTime);
            DistanceExtrapolation peerModel = new DistanceExtrapolation();
            peer.gameObject.AddComponent<Extrapolation>().Strategy = peerModel;
            replacement.Calls = 0;
            _realm.Update();

            // Assert
            switch (observation)
            {
                case "LiveTuningUsesOneCall":
                    Assert.That(
                        callsPerProjection,
                        Is.All.EqualTo(1), "Each projection shares a result across channels and filters.");
                    break;
                case "OldStrategyNeverRuns":
                    Assert.That(model.Calls, Is.Zero, "Live tuning must not call the old strategy again.");
                    break;
                case "ReferenceUsesOneCall":
                    Assert.That(replacement.Calls, Is.EqualTo(1), "Reference capture and root placement must reuse one result.");
                    break;
                case "PeerUsesOneCall":
                    Assert.That(peerModel.Calls, Is.EqualTo(1), "Peers get their own single result on the shared timeline.");
                    break;
                case "ChannelsReachSharedTime":
                    Assert.That(replacement.Request.PositionSeconds - replacement.Request.RotationSeconds,
                        Is.EqualTo(0.1d).Within(0.00001d), "Independent sample times must reach the same reference target.");
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }

        }

        /// <summary>
        /// Both channel contexts are captured before the single strategy call; new input is observed on the next projection.
        /// </summary>
        [Test]
        public void ExtrapolationStrategies_CaptureBothChannelsBeforeCallingTheModel()
        {
            // Arrange
            TestGhost ghost = _source.Publish("changing-strategy");
            Spatial spatial = ghost.gameObject.AddComponent<Spatial>();
            Extrapolation extrapolation = ghost.gameObject.AddComponent<Extrapolation>();
            Timestamp time = new Timestamp(1000, 0);
            spatial.SetCartesianPosition(default(Double3), time);
            spatial.SetSourceRotation(Quaternion.identity, time);
            extrapolation.GetComponent<Spatial>().SetCartesianVelocity(new Double3(10, 0, 0), time);
            extrapolation.GetComponent<Spatial>().SetBodyAngularVelocity(new Double3(0, 1, 0), CoordinateSystem.Unity, time);
            SpatialSetup.For(_realm).Timing.PredictionTime = 0.1f;
            bool changed = false;
            ExtrapolationContext angular = default(ExtrapolationContext);
            extrapolation.Strategy = new HalfSpeedExtrapolation
            {
                PositionObserved = context =>
                {
                    if (!changed)
                    {
                        changed = true;
                        // Replace timed motion from inside application model code.
                        extrapolation.GetComponent<Spatial>().ClearAngularVelocity();
                        extrapolation.GetComponent<Spatial>()
                            .SetBodyAngularVelocity(new Double3(0, 0.5, 0), CoordinateSystem.Unity, time);
                    }
                },
                RotationObserved = context => angular = context
            };

            // Act. The strategy publishes new motion during the first projection.
            _realm.Update();
            Double3? initialRate = angular.AngularVelocity;
            _realm.Update();

            // Assert
            Assert.That(new[] { initialRate, angular.AngularVelocity },
                Is.EqualTo(new[] { new Double3(0, 1, 0), new Double3(0, 0.5, 0) }));
        }

        /// <summary>
        /// Application models receive the full pose and independently timed motion sampled at the channel being extrapolated,
        /// including unavailable future acceleration and coordinate metadata.
        /// </summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("Position")]
        [TestCase("Rotation")]
        [TestCase("PositionTime")]
        [TestCase("RotationTime")]
        [TestCase("LatestVelocityTime")]
        [TestCase("LatestAccelerationTime")]
        [TestCase("LatestAngularVelocityTime")]
        [TestCase("VelocityIsSupplied")]
        [TestCase("AngularVelocityIsSupplied")]
        [TestCase("AngularVelocityIsBodyRelative")]
        [TestCase("RotationSpace")]
        [TestCase("PositionSpace")]
        [TestCase("SourceCoordinates")]
        [TestCase("EarthCenteredBodyAxesAbsent")]
        [TestCase("PositionObservationTime")]
        [TestCase("PositionVelocity")]
        [TestCase("PositionAcceleration")]
        [TestCase("PositionAngularVelocity")]
        [TestCase("RotationObservationTime")]
        [TestCase("RotationVelocity")]
        [TestCase("RotationHasNoEarlierAcceleration")]
        [TestCase("RotationAngularVelocity")]
        public void ExtrapolationContext_AlignsAllMotionToEachPoseChannel(string observation)
        {
            // Arrange. Give position and rotation different times, with motion samples before and after each.
            _realm.ReferenceFrame = new ReferenceFrame { Coordinates = CoordinateSystem.NorthEastDown };
            TestGhost ghost = _source.Publish("context");
            Spatial spatial = ghost.gameObject.AddComponent<Spatial>();
            Extrapolation extrapolation = ghost.gameObject.AddComponent<Extrapolation>();
            ExtrapolationContext linear = default(ExtrapolationContext);
            ExtrapolationContext angular = default(ExtrapolationContext);
            extrapolation.Strategy = new HalfSpeedExtrapolation
            {
                PositionObserved = context => linear = context,
                RotationObserved = context => angular = context
            };
            Timestamp positionTime = new Timestamp(1002, 0);
            Timestamp rotationTime = new Timestamp(1001, 0);
            Double3 position = new Double3(100, 20, 30);
            Quaternion rotation = Quaternion.Euler(5, 30, 20);
            spatial.SetCartesianPosition(position, positionTime);
            spatial.SetSourceRotation(rotation, rotationTime);
            extrapolation.GetComponent<Spatial>().SetCartesianVelocity(new Double3(8, 0, 0), new Timestamp(1000, 0));
            extrapolation.GetComponent<Spatial>().SetCartesianVelocity(new Double3(12, 0, 0), positionTime);
            extrapolation.GetComponent<Spatial>().SetCartesianAcceleration(new Double3(4, 0, 0), positionTime);
            extrapolation.GetComponent<Spatial>()
                .SetBodyAngularVelocity(new Double3(0, Math.PI / 2, 0), CoordinateSystem.Unity, rotationTime);
            extrapolation.GetComponent<Spatial>()
                .SetBodyAngularVelocity(new Double3(0, Math.PI, 0), CoordinateSystem.Unity, new Timestamp(1003, 0));
            _source.Publish("context-clock").gameObject.AddComponent<Spatial>()
                .SetCartesianPosition(default(Double3), new Timestamp(1005, 0));

            // Act
            _realm.Update();

            // Assert
            ExtrapolationContext[] channels = { linear, angular };
            switch (observation)
            {
                case "Position":
                    Assert.That(channels.Select(channel => channel.Position), Is.All.EqualTo(position));
                    break;
                case "Rotation":
                    Assert.That(channels.Select(channel => Quaternion.Angle(channel.Rotation.Value, rotation)),
                        Is.All.LessThan(0.05f));
                    break;
                case "PositionTime":
                    Assert.That(channels.Select(channel => channel.PositionTime), Is.All.EqualTo(positionTime));
                    break;
                case "RotationTime":
                    Assert.That(channels.Select(channel => channel.RotationTime), Is.All.EqualTo(rotationTime));
                    break;
                case "LatestVelocityTime":
                    Assert.That(channels.Select(channel => channel.LatestVelocityTime), Is.All.EqualTo(positionTime));
                    break;
                case "LatestAccelerationTime":
                    Assert.That(channels.Select(channel => channel.LatestAccelerationTime), Is.All.EqualTo(positionTime));
                    break;
                case "LatestAngularVelocityTime":
                    Assert.That(channels.Select(channel => channel.LatestAngularVelocityTime),
                        Is.All.EqualTo(new Timestamp(1003, 0)));
                    break;
                case "VelocityIsSupplied":
                    Assert.That(channels.Select(channel => channel.VelocityIsEstimated), Is.All.False);
                    break;
                case "AngularVelocityIsSupplied":
                    Assert.That(channels.Select(channel => channel.AngularVelocityIsEstimated), Is.All.False);
                    break;
                case "AngularVelocityIsBodyRelative":
                    Assert.That(channels.Select(channel => channel.AngularVelocityIsWorld), Is.All.False);
                    break;
                case "RotationSpace":
                    Assert.That(channels.Select(channel => channel.RotationSpace), Is.All.EqualTo(RotationSpace.Source));
                    break;
                case "PositionSpace":
                    Assert.That(channels.Select(channel => channel.Space), Is.All.EqualTo(ReferenceSpace.Cartesian));
                    break;
                case "SourceCoordinates":
                    Assert.That(channels.Select(channel => channel.SourceCoordinates),
                        Is.All.EqualTo(CoordinateSystem.NorthEastDown));
                    break;
                case "EarthCenteredBodyAxesAbsent":
                    Assert.That(channels.Select(channel => channel.EarthCenteredBodyAxes), Is.All.Null);
                    break;
                case "PositionObservationTime":
                    Assert.That(linear.ObservationTime, Is.EqualTo(positionTime));
                    break;
                case "PositionVelocity":
                    Assert.That(linear.Velocity, Is.EqualTo(new Double3(12, 0, 0)));
                    break;
                case "PositionAcceleration":
                    Assert.That(linear.Acceleration, Is.EqualTo(new Double3(4, 0, 0)));
                    break;
                case "PositionAngularVelocity":
                    Assert.That(linear.AngularVelocity.Value.Y, Is.EqualTo(Math.PI * 0.75).Within(0.00001));
                    break;
                case "RotationObservationTime":
                    Assert.That(angular.ObservationTime, Is.EqualTo(rotationTime));
                    break;
                case "RotationVelocity":
                    Assert.That(angular.Velocity, Is.EqualTo(new Double3(10, 0, 0)));
                    break;
                case "RotationHasNoEarlierAcceleration":
                    Assert.That(angular.Acceleration, Is.Null, "Later acceleration must not describe an older attitude.");
                    break;
                case "RotationAngularVelocity":
                    Assert.That(angular.AngularVelocity.Value.Y, Is.EqualTo(Math.PI / 2).Within(0.00001));
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(observation));
            }
        }

        /// <summary>A custom strategy can predict attitude from linear motion without an angular rate.</summary>
        [Test]
        public void ExtrapolationStrategies_UseLinearMotionToPredictAttitude()
        {
            // Arrange
            TestGhost ghost = _source.Publish("velocity heading");
            Spatial spatial = ghost.gameObject.AddComponent<Spatial>();
            Extrapolation extrapolation = ghost.gameObject.AddComponent<Extrapolation>();
            extrapolation.Strategy = new VelocityHeadingExtrapolation();
            Timestamp time = new Timestamp(1000, 0);
            spatial.SetCartesianPosition(default(Double3), time);
            spatial.SetSourceRotation(Quaternion.identity, time);
            spatial.SetCartesianVelocity(new Double3(10, 0, 0), time);
            SpatialSetup.For(_realm).Timing.PredictionTime = 0.1f;

            // Act
            _realm.Update();

            // Assert
            AssertRotation(ghost.transform.rotation, Quaternion.LookRotation(Vector3.right));
        }
    }
}
