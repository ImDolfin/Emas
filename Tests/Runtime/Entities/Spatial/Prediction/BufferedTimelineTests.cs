using System;
using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Tests
{
    /// <summary>Checks sampling of retained pose history at a shared buffered time.</summary>
    public sealed class BufferedTimelineTests : SpatialTestFixture
    {
        private static readonly string[] PreservesMotionAcrossZeroVelocityEndpointsObservations =
        {
            "CrossesBufferedMidpoint",
            "HoldsLatestPosition",
        };

        private static readonly string[] DoesNotChangeEarlierStationaryMotionObservations =
        {
            "GapHoldsStationaryPosition",
            "FutureAccelerationDoesNotMoveHeldPosition",
        };

        /// <summary>Buffered playback is opt-in.</summary>
        [Test]
        public void BufferedPlayback_DefaultsToUnbuffered()
        {
            // Arrange
            using (Realm realm = new Realm())
            {
                // Act and assert
                Assert.That(SpatialSetup.For(realm).Timing.Playback, Is.Null);
            }
        }

        /// <summary>Buffered playback requires a finite nonnegative delay.</summary>
        /// <param name="delay">The invalid delay in seconds.</param>
        [TestCase(-0.01f)]
        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        public void BufferedPlayback_RejectsInvalidDelay(float delay)
        {
            // Arrange
            SpatialTiming timing = SpatialSetup.For(_realm).Timing;

            // Act and assert
            Assert.Throws<ArgumentOutOfRangeException>(() => timing.Playback = new BufferedInterpolation(delay));
        }

        /// <summary>Holding future poses keeps interpolation between recorded observations.</summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("InterpolatesPosition")]
        [TestCase("InterpolatesRotation")]
        public void NoExtrapolation_InterpolatesAtTheBufferedMidpoint(string observation)
        {
            // Arrange. Hold receipt time fixed so buffered playback reads the exact midpoint.
            ReplaceRealmWithSimulatedClock();
            SpatialSetup.For(_realm).Timing.Playback = new SynchronousPlayback(0.5f);
            TestGhost ghost = _source.Publish("buffered midpoint");
            Spatial spatial = ghost.gameObject.AddComponent<Spatial>();
            Extrapolation extrapolation = ghost.gameObject.AddComponent<Extrapolation>();
            extrapolation.Strategy = new NoExtrapolation();
            Timestamp first = new Timestamp(1001, 0);
            Timestamp last = new Timestamp(1002, 0);
            spatial.SetCartesianPosition(new Double3(8, 0, 0), first);
            spatial.SetSourceRotation(Quaternion.Euler(0, 90, 0), first);
            spatial.SetCartesianPosition(new Double3(16, 0, 0), last);
            spatial.SetSourceRotation(Quaternion.Euler(0, 180, 0), last);

            // Act
            _realm.Update();

            // Assert
            switch (observation)
            {
                case "InterpolatesPosition":
                    AssertPosition(ghost.transform.position, new Vector3(12, 0, 0), 0.1f);
                    break;
                case "InterpolatesRotation":
                    AssertRotation(ghost.transform.rotation, Quaternion.Euler(0, 135, 0));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>Buffered playback interpolates burst packets and discards old history when SDK time restarts.</summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("InterpolatesPosition")]
        [TestCase("InterpolatesRotation")]
        [TestCase("RestartsPosition")]
        [TestCase("RestartsRotation")]
        [TestCase("AcceptsRestartPositionTime")]
        [TestCase("AcceptsRestartRotationTime")]
        public void BufferedTimeline_InterpolatesBurstChannelsAndResetsWithTheSdkClock(string observation)
        {
            // Arrange
            ReplaceRealmWithSimulatedClock();
            _realm.ReferenceFrame = new ReferenceFrame { Position = new Double3(1e9, 0, 0) };
            TestGhost ghost = _source.Publish("buffered");
            Spatial spatial = ghost.gameObject.AddComponent<Spatial>();
            ghost.gameObject.AddComponent<Extrapolation>().enabled = false;

            // Act. Overflow the retained window, advance playback and then restart the source clock.
            SpatialSetup.For(_realm).Timing.Playback = new SynchronousPlayback(5);
            for (int index = 0; index < 200; index++)
            {
                Timestamp older = new Timestamp(800 + index, 0);
                spatial.SetCartesianPosition(new Double3(1e9 - (200 - index) * 100, 0, 0), older);
                spatial.SetSourceRotation(Quaternion.Euler(0, 350 - (200 - index) * 2, 0), older);
            }

            Timestamp first = new Timestamp(1000, 0);
            Timestamp latest = new Timestamp(1010, 0);
            Quaternion firstRotation = Quaternion.Euler(0, 350, 0);
            Quaternion latestRotation = Quaternion.Euler(0, 10, 0);
            spatial.SetCartesianPosition(new Double3(1e9, 0, 0), first);
            spatial.SetSourceRotation(firstRotation, first);
            spatial.SetCartesianPosition(new Double3(1e9 + 1000, 0, 0), latest);
            spatial.SetSourceRotation(latestRotation, latest);
            _realm.Update();

            // Late and duplicate samples must leave the recent pair intact.
            spatial.SetCartesianPosition(new Double3(1e9 - 1000, 0, 0), new Timestamp(1005, 0));
            spatial.SetSourceRotation(Quaternion.Euler(0, 180, 0), latest);
            TestGhost clock = _source.Publish("clock");
            Spatial clockSpatial = clock.gameObject.AddComponent<Spatial>();
            clockSpatial.SetCartesianPosition(new Double3(1e9, 0, 0), new Timestamp(1012, 0));
            _realm.Update();

            // Assert interpolation before resetting the clock.
            switch (observation)
            {
                case "InterpolatesPosition":
                    AssertPosition(ghost.transform.position, new Vector3(700, 0, 0), 0.01f);
                    return;
                case "InterpolatesRotation":
                    AssertRotation(ghost.transform.rotation, Quaternion.Slerp(firstRotation, latestRotation, 0.7f));
                    return;
            }

            // Act. Restart the SDK clock.
            SpatialSetup.For(_realm).ResetTime();
            Timestamp restarted = new Timestamp(0, 0);
            spatial.SetCartesianPosition(new Double3(1e9 + 50, 0, 0), restarted);
            spatial.SetSourceRotation(Quaternion.Euler(0, 90, 0), restarted);
            _realm.Update();

            // Assert
            switch (observation)
            {
                case "RestartsPosition":
                    AssertPosition(ghost.transform.position, new Vector3(50, 0, 0));
                    break;
                case "RestartsRotation":
                    AssertRotation(ghost.transform.rotation, Quaternion.Euler(0, 90, 0));
                    break;
                case "AcceptsRestartPositionTime":
                    Assert.That(spatial.PositionTime, Is.EqualTo(restarted));
                    break;
                case "AcceptsRestartRotationTime":
                    Assert.That(spatial.RotationTime, Is.EqualTo(restarted));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>
        /// A moving geographic reference, independent peer and attached part share buffered time; exhausted buffers hold or
        /// extrapolate both pose channels only to the configured extrapolation limit.
        /// </summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("BufferedReferenceInRange")]
        [TestCase("BufferedPeerInRange")]
        [TestCase("BufferedReferencePosition")]
        [TestCase("BufferedReferenceAttitude")]
        [TestCase("BufferedPeerPosition")]
        [TestCase("CappedReferencePosition")]
        [TestCase("AcceptsFutureAcceleration")]
        [TestCase("CappedReferenceAttitude")]
        [TestCase("HeldPeerCanBeProjected")]
        [TestCase("HeldPeerUsesReference")]
        [TestCase("ReferenceAtFrameOrigin")]
        [TestCase("AttachmentUsesReference")]
        [TestCase("PreservesRawPosition")]
        [TestCase("PreservesPositionTime")]
        [TestCase("PreservesRotationTime")]
        public void BufferedTimeline_GeographicPeersShareTimeAndGapsRespectExtrapolationLimits(string observation)
        {
            // Arrange
            SpatialSetup.For(_realm).Timing.Playback = new SynchronousPlayback(1);
            TestGhost reference = _source.Publish("reference");
            Spatial referenceSpatial = reference.gameObject.AddComponent<Spatial>();
            Extrapolation extrapolation = reference.gameObject.AddComponent<Extrapolation>();
            extrapolation.MaximumExtrapolation = 0.05f;
            TestGhost peer = _source.Publish("peer");
            Spatial peerSpatial = peer.gameObject.AddComponent<Spatial>();
            peer.gameObject.AddComponent<Extrapolation>().enabled = false;
            TestGhost part = _source.Publish("part");
            Spatial partSpatial = part.gameObject.AddComponent<Spatial>();
            Vector3 peerOffset = new Vector3(8, 0, 3);
            Vector3 partOffset = new Vector3(-1, 0.5f, 2);
            partSpatial.Attach(reference.Key, partOffset);
            ReferenceFrame frame = new ReferenceFrame
            {
                Space = ReferenceSpace.Geographic,
                Source = SpatialSetup.Source(_realm, reference.Key),
                UnityPosition = new Vector3(7, 2, -3),
                UnityRotation = Quaternion.Euler(0, 15, 0),
                MaxDistance = 30
            };
            SpatialSetup.For(_realm).Timing.ClockReference = frame.Source;
            _realm.ReferenceFrame = frame;
            GeoPosition first = new GeoPosition(0, 0, 40);
            GeoPosition latest = new GeoPosition(0, 200.0 / (6378137.0 + 40) * 180 / Math.PI, 40);
            PublishBufferedGeographicPair(referenceSpatial, peerSpatial, first, 0, peerOffset, new Timestamp(1000, 0));
            PublishBufferedGeographicPair(referenceSpatial, peerSpatial, latest, 2, peerOffset, new Timestamp(1002, 0));
            Double3 velocity = new Double3(100, 0, 0);
            extrapolation.GetComponent<Spatial>().SetGeographicVelocity(velocity, latest, new Timestamp(1002, 0));
            extrapolation.GetComponent<Spatial>()
                .SetGeographicAcceleration(new Double3(4000, 0, 0), latest, new Timestamp(1003, 0));

            // Act. Project the retained history.
            _realm.Update();

            double bufferedDistance = Double3.Distance(ProjectionTestValues.Source(_realm, frame).Position,
                first.ToEarthCentered());
            float bufferedAngle = Quaternion.Angle(Quaternion.identity, ProjectionTestValues.Source(_realm, frame).Rotation);

            // Assert playback before moving the clock past the retained history.
            switch (observation)
            {
                case "BufferedReferenceInRange":
                    Assert.That(referenceSpatial.IsInRange, Is.True);
                    return;
                case "BufferedPeerInRange":
                    Assert.That(peerSpatial.IsInRange, Is.True);
                    return;
                case "BufferedReferencePosition":
                    Assert.That(bufferedDistance, Is.InRange(90, 150));
                    return;
                case "BufferedReferenceAttitude":
                    Assert.That(bufferedAngle, Is.InRange(0.9f, 1.5f));
                    return;
                case "BufferedPeerPosition":
                    AssertPosition(peer.transform.position, frame.UnityPosition + frame.UnityRotation * peerOffset, 0.01f);
                    return;
                case "AcceptsFutureAcceleration":
                    Assert.That(extrapolation.GetComponent<Spatial>().HasAcceleration, Is.True,
                        "Accepted future acceleration must remain raw input without changing an earlier capped playback pose.");
                    return;
            }

            // Act. Move the playback clock past the last pose sample.
            TestGhost clock = _source.Publish("newer-clock");
            clock.gameObject.AddComponent<Spatial>().SetGeographicPosition(latest, new Timestamp(1010, 0));
            // Use this newer observation as the shared clock, without changing the followed frame origin.
            SpatialSetup.For(_realm).Timing.ClockReference = SpatialSetup.Source(_realm, clock.Key);
            _realm.Update();

            // Assert the result after the shared clock advances.
            switch (observation)
            {
                case "CappedReferencePosition":
                    Double3 capped = latest.ToEarthCentered() + latest.ToEarthCenteredVector(velocity) *
                        extrapolation.MaximumExtrapolation;
                    Assert.That(
                        Double3.Distance(ProjectionTestValues.Source(_realm, frame).Position, capped),
                        Is.LessThan(0.001));
                    break;
                case "CappedReferenceAttitude":
                    AssertRotation(ProjectionTestValues.Source(_realm, frame).Rotation, Quaternion.Euler(0, 2.05f, 0));
                    break;
                case "HeldPeerCanBeProjected":
                    Assert.That(
                        ProjectionTestValues.Local(_realm, frame).TryToUnityPosition(peerSpatial.Position, out _), Is.True);
                    break;
                case "HeldPeerUsesReference":
                    ProjectionTestValues.Local(_realm, frame).TryToUnityPosition(peerSpatial.Position, out Vector3 heldPeer);
                    AssertPosition(peer.transform.position, heldPeer, 0.001f);
                    break;
                case "ReferenceAtFrameOrigin":
                    AssertPosition(reference.transform.position, frame.UnityPosition);
                    break;
                case "AttachmentUsesReference":
                    AssertPosition(
                        part.transform.position,
                        reference.transform.position + reference.transform.rotation * partOffset);
                    break;
                case "PreservesRawPosition":
                    Assert.That(referenceSpatial.Position, Is.EqualTo(latest.ToEarthCentered()));
                    break;
                case "PreservesPositionTime":
                    Assert.That(referenceSpatial.PositionTime, Is.EqualTo(new Timestamp(1002, 0)));
                    break;
                case "PreservesRotationTime":
                    Assert.That(referenceSpatial.RotationTime, Is.EqualTo(new Timestamp(1002, 0)));
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(observation));
            }
        }

        /// <summary>
        /// Crosses a forward-and-reverse SDK maneuver in one projection interval while both endpoint velocities are zero and a
        /// later velocity remains buffered.
        /// </summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        /// <returns>An iterator that holds rendering until the full maneuver reaches playback time.</returns>
        [UnityTest]
        public IEnumerator BufferedManeuver_PreservesMotionAcrossZeroVelocityEndpoints(
            [ValueSource(nameof(PreservesMotionAcrossZeroVelocityEndpointsObservations))] string observation)
        {
            // Arrange. Store a rapid maneuver followed by a large velocity that playback has not reached yet.
            _realm.ReferenceFrame = new ReferenceFrame { Position = new Double3(1e9, 0, 0) };
            SpatialSetup.For(_realm).Timing.Playback = new SynchronousPlayback(1.05f);
            TestGhost ghost = _source.Publish("buffered maneuver");
            Spatial spatial = ghost.gameObject.AddComponent<Spatial>();
            Extrapolation extrapolation = ghost.gameObject.AddComponent<Extrapolation>();
            extrapolation.enabled = false;
            Smoothing smoothing = ghost.gameObject.AddComponent<Smoothing>();
            smoothing.PositionHalfLife = 0.5f;
            double[] times = { 0, 0.02, 0.04, 0.06, 0.08, 0.10, 0.12, 0.2, 0.9, 1 };
            double[] positions = { 0, 0, 2, 6, 8, 6.5, 5, 5, 5, 5 };
            double[] velocities = { 0, 0, 200, 200, 0, -150, 0, 0, 0, 1000 };
            for (int index = 0; index < times.Length; index++)
            {
                Timestamp sampleTime = Timestamp.FromSeconds(2000 + times[index]);
                spatial.SetCartesianPosition(new Double3(1e9 + positions[index], 0, 0), sampleTime);
                extrapolation.GetComponent<Spatial>().SetCartesianVelocity(new Double3(velocities[index], 0, 0), sampleTime);
            }

            _realm.Update();
            double deadline = Time.realtimeSinceStartupAsDouble + 0.22;

            // Act. Cross the maneuver in a single projection before the future rate reaches playback.
            do
            {
                yield return null;
            }
            while (Time.realtimeSinceStartupAsDouble < deadline);

            _realm.Update();
            if (observation == "CrossesBufferedMidpoint")
            {
                AssertPosition(ghost.transform.position, new Vector3(5, 0, 0), 0.02f);
                yield break;
            }

            if (observation != "HoldsLatestPosition")
            {
                throw new ArgumentOutOfRangeException(nameof(observation));
            }

            // Act. Continue projecting while the later velocity remains buffered.
            yield return AdvanceSmoothing(0.06);

            // Assert
            AssertPosition(ghost.transform.position, new Vector3(5, 0, 0), 0.02f);
        }

        /// <summary>
        /// Keeps a stationary smoothed pose stationary when independently timed acceleration starts during its extrapolation gap
        /// or recorded playback.
        /// </summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        /// <returns>An iterator that crosses an acceleration timestamp while the accepted velocity remains zero.</returns>
        [UnityTest]
        public IEnumerator BufferedAcceleration_DoesNotChangeEarlierStationaryMotion(
            [ValueSource(nameof(DoesNotChangeEarlierStationaryMotionObservations))] string observation)
        {
            // Arrange
            _realm.ReferenceFrame = new ReferenceFrame { Position = new Double3(1e9, 0, 0) };
            SpatialSetup.For(_realm).Timing.Playback = new SynchronousPlayback(0.01f);
            TestGhost ghost = _source.Publish("buffered gap");
            Spatial spatial = ghost.gameObject.AddComponent<Spatial>();
            Extrapolation extrapolation = ghost.gameObject.AddComponent<Extrapolation>();
            extrapolation.MaximumExtrapolation = 0.05f;
            Smoothing smoothing = ghost.gameObject.AddComponent<Smoothing>();
            smoothing.PositionHalfLife = 0.5f;
            Double3 position = new Double3(1e9, 0, 0);
            Timestamp positionTime = new Timestamp(2, 0);
            Double3 acceleration = new Double3(4000, 0, 0);
            spatial.SetCartesianPosition(position, positionTime);
            extrapolation.GetComponent<Spatial>().SetCartesianVelocity(default(Double3), new Timestamp(1, 0));
            extrapolation.GetComponent<Spatial>().SetCartesianAcceleration(acceleration, new Timestamp(2, 10000000));

            _realm.Update();

            // Act. Cross the acceleration timestamp in the gap and again during recorded playback.
            double deadline = Time.realtimeSinceStartupAsDouble + 0.03;
            do
            {
                yield return null;
            }
            while (Time.realtimeSinceStartupAsDouble < deadline);

            TestGhost clock = _source.Publish("gap clock");
            clock.gameObject.AddComponent<Spatial>().SetCartesianPosition(position, new Timestamp(2, 25000000));
            _realm.Update();
            if (observation == "GapHoldsStationaryPosition")
            {
                AssertPosition(ghost.transform.position, Vector3.zero, 0.001f);
                yield break;
            }

            // Restart with positions spanning the buffered target.
            SpatialSetup.For(_realm).ResetTime();
            SpatialSetup.For(_realm).Timing.Playback = new SynchronousPlayback(1.05f);
            extrapolation.enabled = false;
            spatial.SetCartesianPosition(position, positionTime);
            spatial.SetCartesianPosition(position, new Timestamp(3, 0));
            extrapolation.GetComponent<Spatial>().SetCartesianVelocity(default(Double3), new Timestamp(1, 0));
            extrapolation.GetComponent<Spatial>().SetCartesianAcceleration(acceleration, new Timestamp(2, 10000000));
            _realm.Update();

            deadline = Time.realtimeSinceStartupAsDouble + 0.1;
            do
            {
                yield return null;
            }
            while (Time.realtimeSinceStartupAsDouble < deadline);

            _realm.Update();

            // Assert
            switch (observation)
            {
                case "FutureAccelerationDoesNotMoveHeldPosition":
                    AssertPosition(ghost.transform.position, Vector3.zero, 0.001f);
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        // Generate independent observations at the same time and preserve the peer's known body offset.
        private static void PublishBufferedGeographicPair(Spatial reference, Spatial peer, GeoPosition position,
            double yaw, Vector3 offset, Timestamp sampleTime)
        {
            ReferenceFrame source = new ReferenceFrame { Space = ReferenceSpace.Geographic, GeographicPosition = position };
            source.SetGeographicRotation(yaw, 0, 0);
            reference.SetGeographicPosition(position, sampleTime);
            reference.SetGeographicRotation(yaw, 0, 0, sampleTime);
            peer.SetGeographicPosition(ProjectionTestValues.Manual(source).ToGeographicPosition(offset), sampleTime);
            peer.SetGeographicRotation(yaw, 0, 0, sampleTime);
        }
    }
}
