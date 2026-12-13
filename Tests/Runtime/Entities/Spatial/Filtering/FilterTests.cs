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
        /// Ordered custom filters feed pose and fitting history to one prediction without changing SDK values; attachments and
        /// distance bypass them.
        /// </summary>
        [Test]
        public void Filters_ChainBeforePredictionWithSeparateHistoryAndLifecycle()
        {
            // Arrange
            Spatial first = Create("offset then scale", out Probe firstModel);
            Offset firstOffset = first.gameObject.AddComponent<Offset>();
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
                firstModel.Calls = secondModel.Calls = 0;
                TestRealm.Update();

                // Assert
                Assert.That(firstModel.Calls, Is.EqualTo(1));
                Assert.That(secondModel.Calls, Is.EqualTo(1));
            }

            // Assert. Compare each root's filtered history and raw input.
            Assert.That(firstModel.HistoryPosition.X, Is.EqualTo(222));
            Assert.That(secondModel.HistoryPosition.X, Is.EqualTo(122));
            Assert.That(firstModel.Result.Velocity.X, Is.EqualTo(2).Within(0.0001d));
            Assert.That(firstModel.Result.Position.X, Is.EqualTo(222 + 2 * firstModel.Request.PositionSeconds).Within(0.0001d));
            Assert.That(first.Position.X, Is.EqualTo(11));
            Assert.That(first.PositionTime, Is.EqualTo(new Timestamp(1001, 0)));

            // Act. Attach the first root to bypass its filter and prediction.
            first.Attach(second.GetComponent<Ghost>().Key, Vector3.zero);
            firstOffset.Calls = firstModel.Calls = 0;
            TestRealm.Update();

            // Assert
            Assert.That(firstOffset.Calls, Is.Zero);
            Assert.That(firstModel.Calls, Is.Zero);

            // Act. Detach the first root to resume processing.
            first.Detach();
            TestRealm.Update();

            // Assert
            Assert.That(firstOffset.Calls, Is.EqualTo(1));

            // Act. Restrict processing to the reference range.
            SpatialSetup.For(TestRealm).ProcessingDistance = 1;
            firstOffset.Calls = firstModel.Calls = 0;
            TestRealm.Update();

            // Assert
            Assert.That(firstOffset.Calls, Is.Zero);
            Assert.That(firstModel.Calls, Is.Zero);
            Assert.That(first.transform.position.x, Is.EqualTo(11).Within(0.0001f));
        }

        /// <summary>Complete packets, queued batches and SDK writes from filter callbacks retain observation order.
        /// Held input still advances filters.</summary>
        [Test]
        public void Filters_ReplayPacketsPublishedDuringProcessingWithoutDroppingChannels()
        {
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

            // Assert
            AssertCompletePackets(capture, 8);

            // Act. Project again without a new packet.
            TestRealm.Update();

            // Assert
            Assert.That(capture.Times.Count, Is.EqualTo(9));
            Assert.That(capture.Times[8], Is.EqualTo(capture.Times[7]));
            Assert.That(Source.LastError, Is.Null);
        }

        /// <summary>
        /// Live processing observes filters and prediction components added, disabled or replaced after earlier projections.
        /// </summary>
        [Test]
        public void ProcessingComponents_ObserveLateAdditionDisablingAndReplacement()
        {
            // Arrange
            Spatial spatial = Source.Publish("live processing").gameObject.AddComponent<Spatial>();
            spatial.SetCartesianPosition(new Double3(1, 0, 0));
            TestRealm.Update();

            // Act. Filters must also work when prediction is absent, including after a
            // missing lookup or replacement of the component used to check presence.
            Offset filter = spatial.gameObject.AddComponent<Offset>();
            TestRealm.Update();

            // Assert
            Assert.That(filter.Calls, Is.EqualTo(1));

            // Act. Disable the filter.
            filter.enabled = false;
            TestRealm.Update();

            // Assert
            Assert.That(filter.Calls, Is.EqualTo(1));

            // Act. Replace the disabled filter.
            UnityEngine.Object.DestroyImmediate(filter);
            filter = spatial.gameObject.AddComponent<Offset>();
            TestRealm.Update();

            // Assert
            Assert.That(filter.Calls, Is.EqualTo(1));

            // Act. A cached prediction component must retain live enabled state and
            // release its place to a replacement without discarding the filter.
            Extrapolation extrapolation = spatial.gameObject.AddComponent<Extrapolation>();
            Probe first = new Probe();
            extrapolation.Strategy = first;
            TestRealm.Update();

            // Assert
            Assert.That(first.Calls, Is.EqualTo(1));
            Assert.That(first.Request.PositionContext.Position.Value.X, Is.EqualTo(101));

            // Act and assert. Check that the component follows its enabled state.
            extrapolation.enabled = false;
            TestRealm.Update();
            Assert.That(first.Calls, Is.EqualTo(1));

            extrapolation.enabled = true;
            TestRealm.Update();
            Assert.That(first.Calls, Is.EqualTo(2));

            // Act and assert. Remove prediction and verify the old strategy stays idle.
            UnityEngine.Object.DestroyImmediate(extrapolation);
            TestRealm.Update();
            Assert.That(first.Calls, Is.EqualTo(2));

            // Act. Add a replacement while retaining the filter.
            Probe replacement = new Probe();
            spatial.gameObject.AddComponent<Extrapolation>().Strategy = replacement;
            TestRealm.Update();

            // Assert
            Assert.That(replacement.Calls, Is.EqualTo(1));
            Assert.That(replacement.Request.PositionContext.Position.Value.X, Is.EqualTo(101));
            Assert.That(spatial.Position.X, Is.EqualTo(1));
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

            // Assert
            Assert.That(filter.SawRelabeledBodyRate, Is.False);
            Assert.That(model.Request.RotationContext.ObservationTime, Is.EqualTo(attitudeTime));
            Assert.That(model.Request.RotationContext.LatestAngularVelocityTime, Is.EqualTo(worldTime));
            Assert.That(model.Request.RotationContext.AngularVelocityIsEstimated, Is.True,
                "The future-only zero world rate must not override motion at the older attitude.");
            Assert.That(spatial.AngularVelocity, Is.EqualTo(default(Double3)));
            Assert.That(spatial.RotationTime, Is.EqualTo(attitudeTime));

            // Act. Send a world rate before the next attitude.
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
            Assert.That(model.Request.RotationContext.AngularVelocityIsWorld, Is.True);
            Assert.That(Double3.Distance(model.Result.AngularVelocity, angular.Rate), Is.LessThan(0.00001d),
                "Filter motion and prediction must use the same quaternion world axes, including mirrored source axes.");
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
