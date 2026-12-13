using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Tests.Samples
{
    /// <summary>
    /// Verifies presentation and source recovery with delayed and noisy SDK packets.
    /// </summary>
    public sealed class RelativeWorldPacketTests : RelativeWorldTestFixture
    {
        /// <summary>
        /// Authored extrapolation and smoothing handle metre-scale noise at 360 km/h, preserve source identity through packet
        /// gaps and recover from control changes.
        /// </summary>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator RelativeWorld_PredictsAndSmoothsDelayedNoisyPackets()
        {
            // Arrange
            yield return Load(true);
            Realm realm = Find<RealmSetup>().Realm;
            SpatialTiming timing = SpatialSetup.For(realm).Timing;
            timing.Playback = new SynchronousPlayback(timing.Playback);
            Emas.RelativeWorld.GeoSource source = Find<Emas.RelativeWorld.GeoSource>();
            Assert.That(source.SimulateJitterAndDelay, Is.True);
            Assert.That(source.SpeedKilometersPerHour, Is.EqualTo(360));
            double started = Time.realtimeSinceStartupAsDouble;
            double previousTime = started;
            double elapsed = 0;
            Timestamp? previousSample = null;
            Double3 previousParked = default(Double3);
            string previousParkedId = null;
            Ghost firstOrigin = null;
            bool sawMeasurementJitter = false;
            bool sawDelayedObservation = false;
            bool sawProcessedPresentation = false;

            // Act and assert. Measure real frame times while the SDK sends delayed samples with random measurement error.
            do
            {
                yield return null;
                double now = Time.realtimeSinceStartupAsDouble;
                double step = now - previousTime;
                elapsed += step;
                previousTime = now;
                source.Advance(step);
                realm.Update();
                if (!realm.TryGetGhost(new Key("relative-world", CarKind, "origin"), out IGhost entity))
                {
                    continue;
                }

                Ghost origin = (Ghost)entity;
                Ghost parked = null;
                foreach (IGhost car in realm.Query().OfKind(CarKind))
                {
                    if (car.Key.EntityId != "origin")
                    {
                        parked = (Ghost)car;
                        break;
                    }
                }
                Ghost bird = (Ghost)realm.Query().OfKind(Emas.RelativeWorld.GeoSource.BirdKind).FirstOrDefault();
                Assert.That(bird, Is.Not.Null);
                Spatial spatial = origin.GetRequired<Spatial>();
                Spatial parkedSpatial = parked == null ? null : parked.GetRequired<Spatial>();
                Assert.That(spatial.PositionTime.HasValue, Is.True);
                Timestamp sample = spatial.PositionTime.Value;
                sawDelayedObservation |= elapsed - sample.ElapsedSince(new Timestamp(0, 0)) > 0.025;
                Assert.That(origin.GetRequired<Spatial>().HasVelocity, Is.True);
                Assert.That(
                    Double3.Distance(origin.GetRequired<Spatial>().Velocity, default(Double3)), Is.EqualTo(100).Within(0.001));
                Assert.That(origin.GetRequired<Smoothing>().enabled, Is.True);
                Assert.That(origin.GetRequired<Smoothing>().RotationHalfLife, Is.GreaterThan(0));
                Assert.That(bird.GetRequired<Spatial>().HasVelocity, Is.True);
                Assert.That(origin.GetRequired<Spatial>().HasAngularVelocity, Is.True);
                Assert.That(origin.GetRequired<Spatial>().AngularVelocity, Is.EqualTo(default(Double3)));
                Assert.That(bird.GetRequired<Spatial>().HasAngularVelocity, Is.True);
                Assert.That(Double3.Distance(bird.GetRequired<Spatial>().AngularVelocity, default(Double3)),
                    Is.EqualTo(System.Math.PI / 4).Within(0.000001),
                    "The fake SDK supplies the bird's analytical body turn rate.");
                AssertOriginPose(origin);
                AssertFeetAttached(bird, Foot(realm, "bird-left-foot"), Foot(realm, "bird-right-foot"));
                Assert.That(FrameProjection(realm).TryToUnityPosition(bird.GetRequired<Spatial>().Position,
                    out Vector3 rawBirdPosition), Is.True);
                sawProcessedPresentation |= Vector3.Distance(rawBirdPosition, bird.transform.position) > 0.001f;
                if (previousSample.HasValue)
                {
                    Assert.That(origin, Is.SameAs(firstOrigin), "Packet gaps must retain membership and the Ghost.");
                    Assert.That(sample.CompareTo(previousSample.Value), Is.GreaterThanOrEqualTo(0));
                    if (!sample.Equals(previousSample.Value) && parked != null && parked.Key.EntityId == previousParkedId)
                    {
                        double displacement = Double3.Distance(previousParked, parkedSpatial.Position);
                        Assert.That(
                            displacement,
                            Is.LessThanOrEqualTo(4.01),
                            "Two bounded 2 m errors cannot move a stationary car by more than 4 m.");
                        sawMeasurementJitter |= displacement > 1.0;
                    }
                }

                firstOrigin = origin;
                // Save packet values between frames to tell new noisy samples from held samples.
                previousSample = sample;
                previousParkedId = parked == null ? null : parked.Key.EntityId;
                previousParked = parkedSpatial == null ? default(Double3) : parkedSpatial.Position;
            }
            while (elapsed < 1.2);

            // Assert. Check that delay, measurement noise, and presentation processing occurred.
            Assert.That(firstOrigin, Is.Not.Null);
            Assert.That(sawDelayedObservation, Is.True, "Capture timestamps must survive delivery delay.");
            Assert.That(sawMeasurementJitter, Is.True, "The parked cars must receive metre-scale measurement noise.");
            Assert.That(sawProcessedPresentation, Is.True, "The saved behaviors process raw SDK observations.");
            Timestamp heldSample = firstOrigin.GetRequired<Spatial>().PositionTime.Value;
            Double3 beforeHold = FrameContext(realm).Source.Position;

            // Act and assert. Pause SDK updates so the check also works when frames are slower than packets.
            yield return null;
            realm.Update();
            Assert.That(firstOrigin.GetRequired<Spatial>().PositionTime.Value, Is.EqualTo(heldSample));
            Assert.That(Double3.Distance(beforeHold, FrameContext(realm).Source.Position), Is.GreaterThan(0.00001),
                "Presentation continues between packets without refreshing the raw timestamp.");

            // Act and assert. Switch to clean transport and expose the latest sample immediately.
            source.SimulateJitterAndDelay = false;
            realm.Update();
            Assert.That(firstOrigin.GetRequired<Spatial>().PositionTime.Value.ElapsedSince(new Timestamp(0, 0)),
                Is.EqualTo(elapsed).Within(0.000001), "Clean mode immediately exposes the latest observation.");

            Ghost left = Foot(realm, "bird-left-foot");
            Timestamp beforeDetach = left.GetRequired<Spatial>().PositionTime.Value;

            // Act and assert. Detach the feet while the source is paused.
            source.SetBirdFeetAttached(false);
            realm.Update();
            Assert.That(left.GetRequired<Spatial>().AttachedTo, Is.Null);
            Assert.That(left.GetRequired<Spatial>().PositionTime.Value.CompareTo(beforeDetach), Is.GreaterThan(0));
            Assert.That(left.GetRequired<Spatial>().HasVelocity, Is.True);
            Assert.That(left.GetRequired<Spatial>().Velocity, Is.EqualTo(default(Double3)),
                "A paused manual detach must replace the attached bird velocity immediately.");

            // Act and assert. Reattach the feet and check their poses.
            source.SetBirdFeetAttached(true);
            realm.Update();
            Ghost attachedBird = (Ghost)realm.Query().OfKind(Emas.RelativeWorld.GeoSource.BirdKind).FirstOrDefault();
            AssertFeetAttached(attachedBird, left, Foot(realm, "bird-right-foot"));

            // Act and assert. Restart the source and verify fresh tracking.
            AssertSourceRestart(source, realm);
        }

        private void AssertSourceRestart(Emas.RelativeWorld.GeoSource source, Realm realm)
        {
            source.enabled = false;
            Assert.That(source.Detector.IsActive, Is.False);
            Assert.That(source.Realm, Is.Null);
            // Scene controls can change configuration while the detector is detached without publishing.
            Assert.DoesNotThrow(() =>
            {
                source.Advance(0.5);
                source.SetBirdFeetAttached(false);
                source.SpeedKilometersPerHour = 72f;
                source.SimulateJitterAndDelay = true;
                source.AutomaticAdvance = true;
                source.AutomaticAdvance = false;
                source.SimulateJitterAndDelay = false;
            });
            Assert.That(realm.Ghosts, Is.Empty);
            source.enabled = true;
            realm.Update();
            // Restart only the source clock and check that the same Realm forgets the old sample age.
            Assert.That(Find<RealmSetup>().Realm, Is.SameAs(realm));
            Ghost restarted = Car(realm, "origin");
            Spatial restartedSpatial = restarted.GetRequired<Spatial>();
            Assert.That(restartedSpatial.PositionTime, Is.EqualTo(new Timestamp(0, 0)));
            Assert.That(source.AutomaticAdvance, Is.False);
            Assert.That(source.SimulateJitterAndDelay, Is.False);
            Assert.That(source.SpeedKilometersPerHour, Is.EqualTo(72f));
            Assert.That(Double3.Distance(restartedSpatial.Velocity, default(Double3)), Is.EqualTo(20d).Within(0.001));
            Assert.Throws<System.ArgumentOutOfRangeException>(() => source.Advance(-1d));
            double extrapolationRange = source.SpeedKilometersPerHour / 3.6
                * restarted.GetRequired<Extrapolation>().MaximumExtrapolation;
            Assert.That(
                Double3.Distance(FrameContext(realm).Source.Position, restartedSpatial.Position),
                Is.LessThan(extrapolationRange * 0.25),
                "Restarting just the source resets its clock; the origin must not immediately extrapolate by the full horizon.");
        }
    }
}
