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

        /// <summary>
        /// Realm-wide distance bypass keeps distant poses raw across Anchors, preserves reference processing, and resumes from
        /// fresh filter state at the inclusive boundary.
        /// </summary>
        /// <param name="geographic">True for metre distances in ECEF; false for large Cartesian source coordinates.</param>
        [TestCase(false)]
        [TestCase(true)]
        public void RealmProcessingDistance_BypassesDistantMotionAndRecoversAtTheBoundary(bool geographic)
        {
            // Arrange. Hold the reference between captures so a point exactly on its radius remains an exact boundary.
            _realm.Dispose();
            _realm = CreateSynchronousRealm(new FixedTimeSource());
            _source = new TestSource();
            _anchor = _realm.GetOrCreateAnchor("simulation", _source);
            RegisterView();
            Assert.That(SpatialSetup.For(_realm).ProcessingDistance, Is.Null);
            SpatialSetup.For(_realm).ProcessingDistance = 100;
            foreach (double invalid in new[] { 0d, -1d, double.NaN, double.PositiveInfinity })
            {
                Assert.Throws<ArgumentOutOfRangeException>(() => SpatialSetup.For(_realm).ProcessingDistance = invalid);
                Assert.That(SpatialSetup.For(_realm).ProcessingDistance, Is.EqualTo(100));
            }

            // The predicted reference lies outside its own processing radius; following must still process it.
            Double3 origin = geographic ? new GeoPosition(52, 13, 1000).ToEarthCentered() : new Double3(1e12, -1e12, 1e12);
            Timestamp time = new Timestamp(10, 0);
            TestGhost reference = _source.Publish("processing reference");
            Spatial referenceSpatial = reference.gameObject.AddComponent<Spatial>();
            SetDistancePose(referenceSpatial, origin, Quaternion.Euler(10, 25, 30), time, geographic);
            Extrapolation referencePrediction = reference.gameObject.AddComponent<Extrapolation>();
            referencePrediction.MaximumExtrapolation = 0.1f;
            if (geographic)
            {
                referencePrediction.GetComponent<Spatial>().SetEarthCenteredVelocity(new Double3(2000, 0, 0), time);
            }
            else
            {
                referencePrediction.GetComponent<Spatial>().SetCartesianVelocity(new Double3(2000, 0, 0), time);
            }
            referencePrediction.GetComponent<Spatial>().SetBodyAngularVelocity(new Double3(0.5, 0, 0), sampleTime: time);
            reference.gameObject.AddComponent<Smoothing>().PositionHalfLife = 10;
            ReferenceFrame frame = new ReferenceFrame
            {
                Space = geographic ? ReferenceSpace.Geographic : ReferenceSpace.Cartesian,
                Source = SpatialSetup.Source(_realm, reference.Key),

                UnityPosition = new Vector3(50, 20, -30),
                UnityRotation = Quaternion.Euler(5, 40, -10),
                MaxDistance = 2000
            };
            SpatialSetup.For(_realm).Timing.PredictionTime = 0.1f;
            SpatialSetup.For(_realm).Timing.ClockReference = frame.Source;
            _realm.ReferenceFrame = frame;

            // Act. Resolve the followed reference while its input lies beyond the processing radius.
            _realm.Update();

            // Assert. The reference is still predicted and maintains its placed origin.
            Assert.That(ProjectionTestValues.Local(_realm, frame).DistanceTo(referenceSpatial.Position), Is.GreaterThan(150));
            AssertPosition(reference.transform.position, frame.UnityPosition);
            AssertRotation(reference.transform.rotation, frame.UnityRotation);

            TestSource otherSource = new TestSource();
            Anchor otherAnchor = _realm.GetOrCreateAnchor("second processing anchor", otherSource);
            Spatial distant = _source.Publish("distant processing").gameObject.AddComponent<Spatial>();
            Spatial control = otherSource.Publish("shared processing control").gameObject.AddComponent<Spatial>();
            DistanceExtrapolation limitedModel = new DistanceExtrapolation();
            DistanceExtrapolation controlModel = new DistanceExtrapolation();
            Spatial[] poses = { distant, control };
            for (int index = 0; index < poses.Length; index++)
            {
                SetDistancePose(
                    poses[index],
                    ProjectionTestValues.Source(_realm, frame).Position + new Double3(500, 0, 0),
                    Quaternion.identity,
                    time,
                    geographic);
                Extrapolation prediction = poses[index].gameObject.AddComponent<Extrapolation>();
                prediction.Strategy = index == 0 ? limitedModel : controlModel;
                poses[index].gameObject.AddComponent<PacketCorrection>().Duration = 0.25f;
                SpatialSetup.For(_realm).Timing.PredictionTime = 0.1f;
                prediction.MaximumExtrapolation = 0.1f;
                if (geographic)
                {
                    prediction.GetComponent<Spatial>().SetEarthCenteredVelocity(new Double3(200, 0, 0), time);
                }
                else
                {
                    prediction.GetComponent<Spatial>().SetCartesianVelocity(new Double3(200, 0, 0), time);
                }
                prediction.GetComponent<Spatial>().SetBodyAngularVelocity(new Double3(0, 0, 1), sampleTime: time);
                Smoothing smoothing = poses[index].gameObject.AddComponent<Smoothing>();
                smoothing.PositionHalfLife = 10;
                smoothing.RotationHalfLife = 10;
            }
            // Act. Process a distant entity alongside an unprocessed control.
            _realm.Update();

            // Assert. Distant output uses the observed pose without calling prediction.
            Assert.That(distant.TryGetObservedUnityPose(out Pose observed), Is.True);
            AssertPosition(distant.transform.position, observed.position, 0.01f);
            AssertRotation(distant.transform.rotation, observed.rotation);
            Assert.That(limitedModel.Calls, Is.Zero, "Distant entities must not execute the prediction model.");
            AssertPosition(control.transform.position, distant.transform.position, 0.01f);
            Assert.That(controlModel.Calls, Is.Zero, "The Realm policy must also bypass prediction in another Anchor.");
            View view = _realm.Manifest(distant.GetComponent<TestGhost>());
            Assert.That(view, Is.Not.Null);

            // New distant packets bypass both buffered playback and the very slow filters.
            SpatialSetup.For(_realm).Timing.Playback = new SynchronousPlayback(0.15f);
            time = new Timestamp(11, 0);
            SetDistancePose(
                distant,
                ProjectionTestValues.Source(_realm, frame).Position + new Double3(700, 0, 0),
                Quaternion.Euler(30, 80, 10),
                time,
                geographic);
            _realm.Update();
            Assert.That(distant.TryGetObservedUnityPose(out observed), Is.True);
            AssertPosition(distant.transform.position, observed.position, 0.01f);
            AssertRotation(distant.transform.rotation, observed.rotation);
            Assert.That(limitedModel.Calls, Is.Zero);
            Assert.That(ActiveView(distant.GetComponent<TestGhost>()), Is.SameAs(view));
            Assert.That(distant.IsInRange, Is.True);

            // The raw point exactly on the boundary is processed even if prediction places it farther out.
            SpatialSetup.For(_realm).Timing.Playback = new SynchronousPlayback(0);
            time = new Timestamp(12, 0);
            Double3 boundary = ProjectionTestValues.Source(_realm, frame).Position + new Double3(100, 0, 0);
            SetDistancePose(distant, boundary, Quaternion.Euler(0, 50, 0), time, geographic);
            for (int pass = 0; pass < 2; pass++)
            {
                _realm.Update();
                Assert.That(limitedModel.Calls, Is.GreaterThan(0));
                Double3 actual = ProjectionTestValues.Local(_realm, frame).ToSimulationPosition(distant.transform.position);
                double duration = Math.Min(0.1d, Math.Max(0d, SpatialSetup.For(_realm).ProjectedTime.Value.ElapsedSince(time)));
                Assert.That(Double3.Distance(actual, boundary + new Double3(200d * duration, 0, 0)), Is.LessThan(0.01));
            }

            // Leaving again immediately discards packet correction, smoothing and settings-transition offsets.
            limitedModel.Calls = 0;
            SetDistancePose(
                distant,
                ProjectionTestValues.Source(_realm, frame).Position + new Double3(100.01, 0, 0),
                Quaternion.Euler(0, -60, 0),
                new Timestamp(13, 0),
                geographic);
            _realm.Update();
            Assert.That(distant.TryGetObservedUnityPose(out observed), Is.True);
            AssertPosition(distant.transform.position, observed.position, 0.01f);
            AssertRotation(distant.transform.rotation, observed.rotation);
            Assert.That(limitedModel.Calls, Is.Zero);
            Assert.That(distant.GetComponent<Extrapolation>().enabled, Is.True);
            Assert.That(distant.GetComponent<Spatial>().HasVelocity, Is.True);
            Assert.That(distant.GetComponent<Smoothing>().PositionHalfLife, Is.EqualTo(10));
            Assert.That(SpatialSetup.For(otherAnchor.Realm).ProcessingDistance, Is.EqualTo(100));
            AssertPosition(reference.transform.position, frame.UnityPosition);

            SpatialSetup.For(_realm).ProcessingDistance = null;
            _realm.Update();
            Assert.That(limitedModel.Calls, Is.GreaterThan(0));
            Assert.That(controlModel.Calls, Is.GreaterThan(0));
            double sharedDuration = Math.Min(
                0.1d, Math.Max(0d, SpatialSetup.For(_realm).ProjectedTime.Value.ElapsedSince(new Timestamp(13, 0))));
            Assert.That(
                Double3.Distance(
                    ProjectionTestValues.Local(_realm, frame).ToSimulationPosition(distant.transform.position),
                distant.Position + new Double3(200d * sharedDuration, 0, 0)), Is.LessThan(0.01));

            if (!geographic)
            {
                // Without a reference, source zero defines the radius rather than the Anchor scene transform.
                SpatialSetup.For(_realm).ProcessingDistance = 100;
                _realm.ReferenceFrame = null;
                limitedModel.Calls = 0;
                _realm.Update();
                Assert.That(limitedModel.Calls, Is.Zero);
                Assert.That(distant.TryGetObservedUnityPose(out observed), Is.True);
                AssertPosition(distant.transform.position, observed.position);
            }
            _realm.Dispose();
            Assert.Throws<ObjectDisposedException>(() => SpatialSetup.For(_realm).ProcessingDistance = 100);
        }

        private static void SetDistancePose(
            Spatial spatial, Double3 position, Quaternion rotation, Timestamp time, bool geographic)
        {
            // Use each supported absolute-position contract with the same local/source attitude axes.
            if (geographic)
            {
                spatial.SetEarthCenteredPosition(position, time);
            }
            else
            {
                spatial.SetCartesianPosition(position, time);
            }
            spatial.SetSourceRotation(rotation, time);
        }
    }
}
