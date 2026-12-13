using System;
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
        private static readonly string[] PredictsAndSmoothsDelayedNoisyPacketsChecks =
        {
            "RetainsCaptureTimestamps",
            "AppliesJitter",
            "PresentsProcessedPose",
            "KeepsOriginAndTimestampOrder",
            "SuppliesMotion",
            "BoundsParkingJumps",
            "PreservesSpeed",
            "PreservesBirdRate",
            "HeldObservationTime",
            "HeldPosePrediction",
            "CleanModeKeepsClock",
            "DetachesFoot",
            "DetachPublishesNewSample",
            "DetachedFootHasVelocity",
            "DetachedFootVelocityReset"
        };

        private static readonly string[] SourceRestartRebasesClockChecks =
        {
            "ClockAdvancesBeforeRestart",
            "DisableReleasesPopulation",
            "RealmRetained",
            "RestartedClockRebased",
            "RestartedSpeedApplied",
            "NoPredictionSpike"
        };

        /// <summary>
        /// Authored extrapolation and smoothing handle metre-scale noise at 360 km/h, preserve source identity through packet
        /// gaps and recover from control changes.
        /// </summary>
        /// <param name="check">The observed result to verify.</param>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator RelativeWorld_PredictsAndSmoothsDelayedNoisyPackets(
            [ValueSource(nameof(PredictsAndSmoothsDelayedNoisyPacketsChecks))] string check)
        {
            // Arrange
            yield return Load(true);
            Realm realm = Find<RealmSetup>().Realm;
            SpatialTiming timing = SpatialSetup.For(realm).Timing;
            timing.Playback = new SynchronousPlayback(timing.Playback);
            Emas.RelativeWorld.GeoSource source = Find<Emas.RelativeWorld.GeoSource>();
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
            bool keptOriginAndTimestampOrder = true;
            bool suppliedMotion = true;
            double maximumParkingJump = 0;
            double maximumSpeedError = 0;
            double maximumBirdRateError = 0;

            // Act. Measure delayed samples, then hold, switch transport modes and detach a foot without advancing the clock.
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
                Spatial spatial = origin.GetRequired<Spatial>();
                Spatial birdSpatial = bird.GetRequired<Spatial>();
                Spatial parkedSpatial = parked == null ? null : parked.GetRequired<Spatial>();
                Timestamp sample = spatial.PositionTime.Value;
                sawDelayedObservation |= elapsed - sample.ElapsedSince(new Timestamp(0, 0)) > 0.025;
                suppliedMotion &= spatial.HasVelocity && spatial.HasAngularVelocity && spatial.AngularVelocity == default
                    && birdSpatial.HasVelocity && birdSpatial.HasAngularVelocity;
                maximumSpeedError = Math.Max(maximumSpeedError,
                    Math.Abs(Double3.Distance(spatial.Velocity, default) - 100));
                maximumBirdRateError = Math.Max(maximumBirdRateError,
                    Math.Abs(Double3.Distance(birdSpatial.AngularVelocity, default) - Math.PI / 4));
                bool projected = FrameProjection(realm).TryToUnityPosition(birdSpatial.Position, out Vector3 rawBirdPosition);
                sawProcessedPresentation |= projected && Vector3.Distance(rawBirdPosition, bird.transform.position) > 0.001f;
                if (previousSample.HasValue)
                {
                    keptOriginAndTimestampOrder &= ReferenceEquals(origin, firstOrigin)
                        && sample.CompareTo(previousSample.Value) >= 0;
                    if (!sample.Equals(previousSample.Value) && parked != null && parked.Key.EntityId == previousParkedId)
                    {
                        double displacement = Double3.Distance(previousParked, parkedSpatial.Position);
                        maximumParkingJump = Math.Max(maximumParkingJump, displacement);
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

            switch (check)
            {
                case "RetainsCaptureTimestamps":
                    Assert.That(sawDelayedObservation, Is.True, "Capture timestamps must survive delivery delay.");
                    yield break;
                case "AppliesJitter":
                    Assert.That(sawMeasurementJitter, Is.True, "The parked cars must receive metre-scale noise.");
                    yield break;
                case "PresentsProcessedPose":
                    Assert.That(sawProcessedPresentation, Is.True);
                    yield break;
                case "KeepsOriginAndTimestampOrder":
                    Assert.That(keptOriginAndTimestampOrder, Is.True);
                    yield break;
                case "SuppliesMotion":
                    Assert.That(suppliedMotion, Is.True);
                    yield break;
                case "BoundsParkingJumps":
                    Assert.That(maximumParkingJump, Is.LessThanOrEqualTo(4.01));
                    yield break;
                case "PreservesSpeed":
                    Assert.That(maximumSpeedError, Is.LessThanOrEqualTo(0.001));
                    yield break;
                case "PreservesBirdRate":
                    Assert.That(maximumBirdRateError, Is.LessThanOrEqualTo(0.000001));
                    yield break;
            }

            Spatial originSpatial = firstOrigin.GetRequired<Spatial>();
            Timestamp heldSample = originSpatial.PositionTime.Value;
            Double3 beforeHold = FrameContext(realm).Source.Position;

            yield return null;
            realm.Update();
            Timestamp afterHold = originSpatial.PositionTime.Value;
            double heldTravel = Double3.Distance(beforeHold, FrameContext(realm).Source.Position);

            switch (check)
            {
                case "HeldPosePrediction":
                    Assert.That(heldTravel, Is.GreaterThan(0.00001));
                    yield break;
                case "HeldObservationTime":
                    Assert.That(afterHold, Is.EqualTo(heldSample));
                    yield break;
            }

            source.SimulateJitterAndDelay = false;
            realm.Update();
            double cleanTime = originSpatial.PositionTime.Value.ElapsedSince(default(Timestamp));

            if (check == "CleanModeKeepsClock")
            {
                Assert.That(cleanTime, Is.EqualTo(elapsed).Within(0.000001));
                yield break;
            }

            Spatial left = Foot(realm, "bird-left-foot").GetRequired<Spatial>();
            Timestamp beforeDetach = left.PositionTime.Value;
            source.SetBirdFeetAttached(false);
            realm.Update();

            // Assert
            switch (check)
            {
                case "DetachesFoot":
                    Assert.That(left.AttachedTo, Is.Null);
                    break;
                case "DetachPublishesNewSample":
                    Assert.That(left.PositionTime.Value.CompareTo(beforeDetach), Is.GreaterThan(0));
                    break;
                case "DetachedFootHasVelocity":
                    Assert.That(left.HasVelocity, Is.True);
                    break;
                case "DetachedFootVelocityReset":
                    Assert.That(left.Velocity, Is.EqualTo(default(Double3)),
                        "A paused manual detach must replace the attached bird velocity immediately.");
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
            }
        }

        /// <summary>Restarting only the SDK source rebases its clock in the current Realm.</summary>
        /// <param name="check">The observed result to verify.</param>
        /// <returns>An iterator that loads the authored scene.</returns>
        [UnityTest]
        public IEnumerator RelativeWorld_SourceRestartRebasesClock(
            [ValueSource(nameof(SourceRestartRebasesClockChecks))] string check)
        {
            // Arrange
            yield return Load(true);
            RealmSetup setup = Find<RealmSetup>();
            Realm realm = setup.Realm;
            Emas.RelativeWorld.GeoSource source = Find<Emas.RelativeWorld.GeoSource>();
            SpatialTiming timing = SpatialSetup.For(realm).Timing;
            timing.Playback = new SynchronousPlayback(timing.Playback);
            source.SimulateJitterAndDelay = false;
            source.Advance(1.0);
            realm.Update();
            Timestamp previousTime = Car(realm, "origin").GetRequired<Spatial>().PositionTime.Value;

            if (check == "ClockAdvancesBeforeRestart")
            {
                Assert.That(previousTime.CompareTo(default(Timestamp)), Is.GreaterThan(0));
                yield break;
            }

            // Act
            source.enabled = false;
            source.SpeedKilometersPerHour = 72f;
            int detachedPopulation = realm.Ghosts.Count;

            if (check == "DisableReleasesPopulation")
            {
                Assert.That(detachedPopulation, Is.Zero);
                yield break;
            }
            source.enabled = true;
            realm.Update();
            Ghost restarted = Car(realm, "origin");
            Spatial restartedSpatial = restarted.GetRequired<Spatial>();
            double extrapolationRange = source.SpeedKilometersPerHour / 3.6
                * restarted.GetRequired<Extrapolation>().MaximumExtrapolation;

            // Assert
            switch (check)
            {
                case "RealmRetained":
                    Assert.That(setup.Realm, Is.SameAs(realm));
                    break;
                case "RestartedClockRebased":
                    Assert.That(restartedSpatial.PositionTime, Is.EqualTo(new Timestamp(0, 0)));
                    break;
                case "RestartedSpeedApplied":
                    Assert.That(Double3.Distance(restartedSpatial.Velocity, default(Double3)), Is.EqualTo(20d).Within(0.001));
                    break;
                case "NoPredictionSpike":
                    Assert.That(
                        Double3.Distance(FrameContext(realm).Source.Position, restartedSpatial.Position),
                        Is.LessThan(extrapolationRange * 0.25),
                        "Restarting the source must rebase projection without a prediction spike.");
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
            }
        }
        /// <summary>Manual advancement rejects negative elapsed time.</summary>
        /// <returns>An iterator that loads the authored scene.</returns>
        [UnityTest]
        public IEnumerator ManualAdvance_RejectsNegativeElapsedTime()
        {
            yield return Load(true);
            Emas.RelativeWorld.GeoSource source = Find<Emas.RelativeWorld.GeoSource>();

            Assert.Throws<ArgumentOutOfRangeException>(() => source.Advance(-1d));
        }
    }
}
