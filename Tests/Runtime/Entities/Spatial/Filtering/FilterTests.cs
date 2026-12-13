using System;
using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Covers filter order, packet replay and changes to processing components.</summary>
    public sealed class FilterTests : FilterTestSetup
    {
        private sealed class Offset : Filter
        {
            /// <summary>Counts filter evaluations.</summary>
            internal int Calls;

            /// <summary>Stores the timestamp of the body-rate sample under test.</summary>
            internal Timestamp? BodySample;

            /// <summary>Records whether the body rate was relabeled as world space.</summary>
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
            /// <summary>Stores the angular velocity after conversion to world axes.</summary>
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

        /// <summary>
        /// Ordered custom filters feed independent fitting histories to prediction without changing SDK inputs.
        /// </summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("FirstFilterChainHistory")]
        [TestCase("SecondFilterChainHistory")]
        [TestCase("PredictionUsesFilteredVelocity")]
        [TestCase("PredictionUsesFilteredPosition")]
        [TestCase("PreservesRawPosition")]
        [TestCase("PreservesRawPositionTime")]
        public void Filters_ChainInOrderAndFeedSeparateHistoriesToPrediction(string observation)
        {
            // Arrange
            Spatial first = Create("offset then scale", out Probe firstModel);
            first.gameObject.AddComponent<Offset>();
            first.gameObject.AddComponent<Scale>();
            Spatial second = Create("scale then offset", out Probe secondModel);
            second.gameObject.AddComponent<Scale>();
            second.gameObject.AddComponent<Offset>();

            // Act. Publish two packets through both filter orders.
            for (int index = 0; index < 2; index++)
            {
                Timestamp time = new Timestamp(1000 + index, 0);
                first.SetCartesianPosition(new Double3(10 + index, 0, 0), time);
                second.SetCartesianPosition(new Double3(10 + index, 0, 0), time);
                TestRealm.Update();
            }

            // Assert. Compare each root's filtered history and raw input.
            switch (observation)
            {
                case "FirstFilterChainHistory":
                    Assert.That(firstModel.HistoryPosition.X, Is.EqualTo(222));
                    break;
                case "SecondFilterChainHistory":
                    Assert.That(secondModel.HistoryPosition.X, Is.EqualTo(122));
                    break;
                case "PredictionUsesFilteredVelocity":
                    Assert.That(firstModel.Result.Velocity.X, Is.EqualTo(2).Within(0.0001d));
                    break;
                case "PredictionUsesFilteredPosition":
                    Assert.That(
                        firstModel.Result.Position.X,
                        Is.EqualTo(222 + 2 * firstModel.Request.PositionSeconds).Within(0.0001d));
                    break;
                case "PreservesRawPosition":
                    Assert.That(first.Position.X, Is.EqualTo(11));
                    break;
                case "PreservesRawPositionTime":
                    Assert.That(first.PositionTime, Is.EqualTo(new Timestamp(1001, 0)));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>Complete packets, queued batches and SDK writes from filter callbacks retain observation order.
        /// Held input still advances filters.</summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("ReplaysFullBurst")]
        [TestCase("PreservesCompletePackets")]
        [TestCase("RefreshUsesLastTimestamp")]
        [TestCase("NoSourceError")]
        public void Filters_ReplayPacketsPublishedDuringProcessingWithoutDroppingChannels(string observation)
        {
            bool checkedObservation = false;

            // Arrange
            Spatial spatial = Create("coherent packets", out _);
            Capture capture = spatial.gameObject.AddComponent<Capture>();
            for (int index = 0; index < 3; index++)
            {
                PublishCompletePacket(spatial, index);
                TestRealm.Update();
            }

            // Act. This packet arrives after input collection and must survive the next ordinary packet.
            capture.Processing = () => PublishCompletePacket(spatial, 4);
            PublishCompletePacket(spatial, 3);
            TestRealm.Update();
            PublishCompletePacket(spatial, 5);
            TestRealm.Update();

            PublishCompletePacket(spatial, 6);
            PublishCompletePacket(spatial, 7);
            TestRealm.Update();

            // Project again without a new packet.
            TestRealm.Update();

            // Assert
            if (observation == "ReplaysFullBurst")
            {
                checkedObservation = true;
                Assert.That(capture.Times.Count, Is.EqualTo(9));
            }
            switch (observation)
            {
                case "PreservesCompletePackets":
                    checkedObservation = true;
                    AssertCompletePackets(capture, 8);
                    break;
                case "RefreshUsesLastTimestamp":
                    checkedObservation = true;
                    Assert.That(capture.Times[8], Is.EqualTo(capture.Times[7]));
                    break;
                case "NoSourceError":
                    checkedObservation = true;
                    Assert.That(Source.LastError, Is.Null);
                    break;
            }

            if (!checkedObservation)
            {
                throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>
        /// Live processing observes filters and prediction components added, disabled or replaced after earlier projections.
        /// </summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("FiltersFollowEnablement")]
        [TestCase("PredictionFollowsEnablement")]
        [TestCase("ReplacementRunsOnce")]
        [TestCase("ReplacementUsesFilteredEstimate")]
        [TestCase("RawPositionUnchanged")]
        public void ProcessingComponents_ObserveLateAdditionDisablingAndReplacement(string observation)
        {
            // Arrange
            Spatial spatial = Source.Publish("live processing").gameObject.AddComponent<Spatial>();
            spatial.SetCartesianPosition(new Double3(1, 0, 0));
            TestRealm.Update();

            // Act. Filters must also work when prediction is absent, including after a
            // missing lookup or replacement of the component used to check presence.
            Offset filter = spatial.gameObject.AddComponent<Offset>();
            TestRealm.Update();
            int callsWhenAdded = filter.Calls;

            filter.enabled = false;
            TestRealm.Update();
            int callsWhenDisabled = filter.Calls;

            UnityEngine.Object.DestroyImmediate(filter);
            filter = spatial.gameObject.AddComponent<Offset>();
            TestRealm.Update();
            int callsWhenReplaced = filter.Calls;

            // Apply the same lifecycle to the prediction component while keeping the filter in place.
            Extrapolation extrapolation = spatial.gameObject.AddComponent<Extrapolation>();
            Probe first = new Probe();
            extrapolation.Strategy = first;
            TestRealm.Update();

            int predictionCallsWhenAdded = first.Calls;

            extrapolation.enabled = false;
            TestRealm.Update();
            int predictionCallsWhenDisabled = first.Calls;

            extrapolation.enabled = true;
            TestRealm.Update();
            int predictionCallsWhenEnabled = first.Calls;

            UnityEngine.Object.DestroyImmediate(extrapolation);
            TestRealm.Update();

            Probe replacement = new Probe();
            spatial.gameObject.AddComponent<Extrapolation>().Strategy = replacement;
            TestRealm.Update();

            // Assert
            switch (observation)
            {
                case "FiltersFollowEnablement":
                    Assert.That(new[] { callsWhenAdded, callsWhenDisabled, callsWhenReplaced }, Is.EqualTo(new[] { 1, 1, 1 }));
                    break;
                case "PredictionFollowsEnablement":
                    Assert.That(
                        new[] { predictionCallsWhenAdded, predictionCallsWhenDisabled, predictionCallsWhenEnabled, first.Calls },
                        Is.EqualTo(new[] { 1, 1, 2, 2 }));
                    break;
                case "ReplacementRunsOnce":
                    Assert.That(replacement.Calls, Is.EqualTo(1));
                    break;
                case "ReplacementUsesFilteredEstimate":
                    Assert.That(replacement.Request.PositionContext.Position.Value.X, Is.EqualTo(101));
                    break;
                case "RawPositionUnchanged":
                    Assert.That(spatial.Position.X, Is.EqualTo(1));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>
        /// Changing the supplied angular frame preserves independent creation times and never labels an older body rate as ECEF
        /// world motion.
        /// </summary>
        /// <param name="sourceRotation">Whether to use source quaternions with NED axes instead of geographic attitudes.</param>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase(false, "BodyRateKeepsOwnFrame")]
        [TestCase(true, "BodyRateKeepsOwnFrame")]
        [TestCase(false, "AttitudeObservationTime")]
        [TestCase(true, "AttitudeObservationTime")]
        [TestCase(false, "LatestRateTime")]
        [TestCase(true, "LatestRateTime")]
        [TestCase(false, "EstimatesRateBeforeFutureSample")]
        [TestCase(true, "EstimatesRateBeforeFutureSample")]
        [TestCase(false, "FreshRateUsesWorldFrame")]
        [TestCase(true, "FreshRateUsesWorldFrame")]
        [TestCase(false, "PredictionUsesFilterWorldAxes")]
        [TestCase(true, "PredictionUsesFilterWorldAxes")]
        public void Filters_AngularFrameChangesExcludeFutureRates(bool sourceRotation, string observation)
        {
            // Arrange
            GeoPosition origin = new GeoPosition(52, 13, 1000);
            TestRealm.ReferenceFrame = new ReferenceFrame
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
            TestRealm.Update();

            // Act. Publish the newer attitude and a future-only world rate.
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
            TestRealm.Update();

            ExtrapolationContext beforeWorldRate = model.Request.RotationContext;

            // Send a world rate before the next attitude.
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

            TestRealm.Update();

            // Assert
            switch (observation)
            {
                case "BodyRateKeepsOwnFrame":
                    Assert.That(filter.SawRelabeledBodyRate, Is.False);
                    break;
                case "AttitudeObservationTime":
                    Assert.That(beforeWorldRate.ObservationTime, Is.EqualTo(attitudeTime));
                    break;
                case "LatestRateTime":
                    Assert.That(beforeWorldRate.LatestAngularVelocityTime, Is.EqualTo(worldTime));
                    break;
                case "EstimatesRateBeforeFutureSample":
                    Assert.That(beforeWorldRate.AngularVelocityIsEstimated, Is.True,
                        "The future-only zero world rate must not override motion at the older attitude.");
                    break;
                case "FreshRateUsesWorldFrame":
                    Assert.That(model.Request.RotationContext.AngularVelocityIsWorld, Is.True);
                    break;
                case "PredictionUsesFilterWorldAxes":
                    Assert.That(Double3.Distance(model.Result.AngularVelocity, angular.Rate), Is.LessThan(0.00001d),
                        "Filter motion and prediction must use the same quaternion world axes, including mirrored source axes.");
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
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
            var actual = new (Timestamp Time, double Position, double Velocity, double Acceleration, double AngularRate,
                Timestamp? RotationTime, Timestamp? VelocityTime, Timestamp? AccelerationTime,
                Timestamp? AngularRateTime)[count];
            var expected = new (Timestamp Time, double Position, double Velocity, double Acceleration, double AngularRate,
                Timestamp? RotationTime, Timestamp? VelocityTime, Timestamp? AccelerationTime,
                Timestamp? AngularRateTime)[count];
            for (int index = 0; index < count; index++)
            {
                Timestamp time = new Timestamp(1000, (uint)(index * 100000000));
                Timestamp actualTime = capture.Times[index];
                FilterState sample = capture.Samples[actualTime];
                actual[index] = (actualTime, sample.Position.Value.X, sample.Velocity.Value.X, sample.Acceleration.Value.X,
                    sample.AngularVelocity.Value.Y, sample.RotationTime, sample.VelocityTime, sample.AccelerationTime,
                    sample.AngularVelocityTime);
                expected[index] = (time, index, index + 1, index * 0.1, (index + 1) * 0.1, time, time, time, time);
            }

            Assert.That(actual, Is.EqualTo(expected));
        }
    }
}
