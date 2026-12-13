using System;
using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Checks the shared spatial processing distance and recovery when an entity crosses it.</summary>
    public sealed class SpatialProcessingDistanceTests : SpatialTestFixture
    {
        private sealed class FixedTimeSource : ITimeSource
        {
            /// <summary>Gets the fixed monotonic time for exact spatial-boundary assertions.</summary>
            /// <value>One hundred elapsed seconds.</value>
            public double ElapsedTime => 100;

            /// <summary>Gets UTC paired with the fixed monotonic capture.</summary>
            /// <value>A fixed Unix timestamp.</value>
            public Timestamp UtcTime => new Timestamp(1800000100, 0);
        }

        /// <summary>Invalid processing limits leave the current Realm policy intact.</summary>
        /// <param name="distance">The invalid limit in source units.</param>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase(0d, "RejectsInvalidLimit")]
        [TestCase(-1d, "RejectsInvalidLimit")]
        [TestCase(double.NaN, "RejectsInvalidLimit")]
        [TestCase(double.PositiveInfinity, "RejectsInvalidLimit")]
        [TestCase(0d, "PreservesActiveLimit")]
        [TestCase(-1d, "PreservesActiveLimit")]
        [TestCase(double.NaN, "PreservesActiveLimit")]
        [TestCase(double.PositiveInfinity, "PreservesActiveLimit")]
        public void ProcessingDistance_InvalidLimitsPreserveTheActivePolicy(double distance, string observation)
        {
            // Arrange
            SpatialRuntime runtime = SpatialSetup.For(_realm);
            runtime.ProcessingDistance = 100;

            // Act and assert
            Exception rejectedInput = CaptureException(() => runtime.ProcessingDistance = distance);
            switch (observation)
            {
                case "RejectsInvalidLimit":
                    Assert.That(rejectedInput, Is.TypeOf<ArgumentOutOfRangeException>());
                    break;
                case "PreservesActiveLimit":
                    Assert.That(runtime.ProcessingDistance, Is.EqualTo(100));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>A distant packet bypasses playback, filters, and prediction under a shared Realm policy.</summary>
        /// <param name="geographic">Whether the input is geographic ECEF rather than Cartesian.</param>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase(false, "FirstAnchorUsesLivePosition")]
        [TestCase(true, "FirstAnchorUsesLivePosition")]
        [TestCase(false, "SecondAnchorUsesLivePosition")]
        [TestCase(true, "SecondAnchorUsesLivePosition")]
        [TestCase(false, "StrategyIsSkipped")]
        [TestCase(true, "StrategyIsSkipped")]
        public void DistantPackets_BypassMotionProcessingAcrossAnchors(bool geographic, string observation)
        {
            // Arrange. Give Roots on separate Anchors the same distant packet history.
            UseFixedClock();
            SpatialRuntime runtime = SpatialSetup.For(_realm);
            runtime.ProcessingDistance = 100;
            runtime.Timing.Playback = new SynchronousPlayback(0.1f);
            GeoPosition origin = new GeoPosition(0, 0, 0);
            Double3 center = geographic ? origin.ToEarthCentered() : new Double3(1e12, 0, 0);
            _realm.ReferenceFrame = geographic
                ? new ReferenceFrame { Space = ReferenceSpace.Geographic, GeographicPosition = origin }
                : new ReferenceFrame { Position = center };
            TestSource other = new TestSource();
            _realm.GetOrCreateAnchor("second", other);
            Spatial[] entities =
            {
                _source.Publish("distant").gameObject.AddComponent<Spatial>(),
                other.Publish("distant").gameObject.AddComponent<Spatial>()
            };
            DistanceExtrapolation model = new DistanceExtrapolation();
            foreach (Spatial entity in entities)
            {
                entity.gameObject.AddComponent<Extrapolation>().Strategy = model;
                entity.gameObject.AddComponent<Smoothing>().PositionHalfLife = 10;
                SetDistancePosition(entity, center + new Double3(500, 0, 0), new Timestamp(10, 0), geographic);
            }

            _realm.Update();

            // Act. Publish another distant packet while playback still trails the live input.
            foreach (Spatial entity in entities)
            {
                SetDistancePosition(entity, center + new Double3(700, 0, 0), new Timestamp(11, 0), geographic);
            }

            _realm.Update();

            // Assert. Both Roots use live positions and never call their prediction model.
            Vector3 expected = geographic ? Vector3.up * 700 : Vector3.right * 700;
            switch (observation)
            {
                case "FirstAnchorUsesLivePosition":
                    AssertPosition(entities[0].transform.position, expected, 0.01f);
                    break;
                case "SecondAnchorUsesLivePosition":
                    AssertPosition(entities[1].transform.position, expected, 0.01f);
                    break;
                case "StrategyIsSkipped":
                    Assert.That(model.Calls, Is.Zero);
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>A distant entity starts processing from its fresh input when the distance policy allows it again.</summary>
        /// <param name="clearLimit">Whether to clear the limit instead of moving onto its inclusive boundary.</param>
        [TestCase(false)]
        [TestCase(true)]
        public void DistanceRecovery_StartsPredictionFromTheFreshPose(bool clearLimit)
        {
            // Arrange. Prepare a distant Root with prediction and a slow filter.
            UseFixedClock();
            SpatialRuntime runtime = SpatialSetup.For(_realm);
            runtime.ProcessingDistance = 100;
            runtime.Timing.PredictionTime = 0.1f;
            _realm.ReferenceFrame = new ReferenceFrame { Position = default };
            Spatial spatial = _source.Publish("distant").gameObject.AddComponent<Spatial>();
            Extrapolation prediction = spatial.gameObject.AddComponent<Extrapolation>();
            prediction.MaximumExtrapolation = 0.1f;
            spatial.gameObject.AddComponent<Smoothing>().PositionHalfLife = 10;
            spatial.SetCartesianPosition(new Double3(500, 0, 0), new Timestamp(10, 0));
            _realm.Update();
            double acceptedPosition = clearLimit ? 500 : 100;
            Timestamp acceptedTime = new Timestamp(11, 0);

            // Act. Resume processing either through the inclusive boundary or by removing the limit.
            if (clearLimit)
            {
                runtime.ProcessingDistance = null;
            }

            spatial.SetCartesianPosition(new Double3(acceptedPosition, 0, 0), acceptedTime);
            spatial.SetCartesianVelocity(new Double3(200, 0, 0), acceptedTime);
            _realm.Update();

            // Assert. The recovered pose starts from the new input and applies the configured lead.
            AssertPosition(spatial.transform.position, Vector3.right * (float)(acceptedPosition + 20), 0.01f);
        }

        /// <summary>The followed source is processed even when its predicted position exceeds the processing radius.</summary>
        [Test]
        public void ProcessingDistance_DoesNotBypassTheFollowedSource()
        {
            // Arrange
            UseFixedClock();
            SpatialRuntime runtime = SpatialSetup.For(_realm);
            runtime.ProcessingDistance = 100;
            runtime.Timing.PredictionTime = 0.1f;
            TestGhost reference = _source.Publish("reference");
            Spatial spatial = reference.gameObject.AddComponent<Spatial>();
            Extrapolation prediction = reference.gameObject.AddComponent<Extrapolation>();
            prediction.MaximumExtrapolation = 0.1f;
            Timestamp time = new Timestamp(10, 0);
            spatial.SetCartesianPosition(default, time);
            spatial.SetCartesianVelocity(new Double3(2000, 0, 0), time);
            ISpatialSource source = SpatialSetup.Source(_realm, reference.Key);
            ReferenceFrame frame = new ReferenceFrame { Source = source };
            runtime.Timing.ClockReference = source;
            _realm.ReferenceFrame = frame;

            // Act
            _realm.Update();
            _realm.Update();

            // Assert
            Assert.That(ProjectionTestValues.Source(_realm, frame).Position.X, Is.EqualTo(200).Within(0.01));
        }

        /// <summary>Without a reference, processing distance is measured from source zero.</summary>
        [Test]
        public void ProcessingDistance_UsesSourceZeroWithoutAReference()
        {
            // Arrange. Move the Anchor transform to the observation's position.
            _anchor.Transform.position = Vector3.right * 500;
            SpatialRuntime runtime = SpatialSetup.For(_realm);
            runtime.ProcessingDistance = 100;
            Spatial spatial = _source.Publish("unframed").gameObject.AddComponent<Spatial>();
            DistanceExtrapolation model = new DistanceExtrapolation();
            spatial.gameObject.AddComponent<Extrapolation>().Strategy = model;
            spatial.SetCartesianPosition(new Double3(500, 0, 0));

            // Act
            _realm.Update();

            // Assert
            Assert.That(model.Calls, Is.Zero);
        }

        private void UseFixedClock()
        {
            _realm.Dispose();
            _realm = CreateSynchronousRealm(new FixedTimeSource());
            _source = new TestSource();
            _anchor = _realm.GetOrCreateAnchor("simulation", _source);
        }

        private static void SetDistancePosition(Spatial spatial, Double3 position, Timestamp time, bool geographic)
        {
            if (geographic)
            {
                spatial.SetEarthCenteredPosition(position, time);
            }
            else
            {
                spatial.SetCartesianPosition(position, time);
            }
        }
    }
}
