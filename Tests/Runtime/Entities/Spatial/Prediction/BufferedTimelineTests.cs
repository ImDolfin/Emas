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
        /// <summary>Playback is opt-in and accepts a finite nonnegative delay.</summary>
        [Test]
        public void BufferedPlayback_RequiresAValidDelay()
        {
            // Arrange
            using (Realm realm = new Realm())
            {
                // Assert. Check the default playback policy.
                Assert.That(SpatialSetup.For(realm).Timing.Playback, Is.Null);
            }

            // Act and assert. Reject invalid playback delays.
            Assert.Throws<ArgumentOutOfRangeException>(
                () => SpatialSetup.For(_realm).Timing.Playback = new BufferedInterpolation(-0.01f));
            Assert.Throws<ArgumentOutOfRangeException>(
                () => SpatialSetup.For(_realm).Timing.Playback = new BufferedInterpolation(float.NaN));
            Assert.Throws<ArgumentOutOfRangeException>(
                () => SpatialSetup.For(_realm).Timing.Playback = new BufferedInterpolation(float.PositiveInfinity));
        }

        /// <summary>Holding future poses keeps interpolation between recorded observations.</summary>
        [Test]
        public void NoExtrapolation_InterpolatesAtTheBufferedMidpoint()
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
            AssertPosition(ghost.transform.position, new Vector3(12, 0, 0), 0.1f);
            AssertRotation(ghost.transform.rotation, Quaternion.Euler(0, 135, 0));
        }

        /// <summary>Buffered playback interpolates burst packets and discards old history when SDK time restarts.</summary>
        [Test]
        public void BufferedTimeline_InterpolatesBurstChannelsAndResetsWithTheSdkClock()
        {
            // Arrange
            ReplaceRealmWithSimulatedClock();
            _realm.ReferenceFrame = new ReferenceFrame { Position = new Double3(1e9, 0, 0) };
            TestGhost ghost = _source.Publish("buffered");
            Spatial spatial = ghost.gameObject.AddComponent<Spatial>();
            ghost.gameObject.AddComponent<Extrapolation>().enabled = false;

            // Act. Empty histories can be read and cleared before any channel supplies timed data.
            spatial.ClearVelocity();
            spatial.ClearAcceleration();
            spatial.ClearAngularVelocity();
            spatial.ResetPresentation();
            _realm.Update();

            // Assert
            Assert.That(spatial.IsInRange, Is.False);

            // Act. Publish an untimed position and rotation.
            spatial.SetCartesianPosition(new Double3(1e9 + 20, 0, 0));
            spatial.SetSourceRotation(Quaternion.Euler(0, 45, 0));
            _realm.Update();

            // Assert
            AssertPosition(ghost.transform.position, new Vector3(20, 0, 0));
            AssertRotation(ghost.transform.rotation, Quaternion.Euler(0, 45, 0));
            Assert.That(spatial.PositionTime, Is.Null);
            Assert.That(spatial.RotationTime, Is.Null);
            spatial.ResetPresentation();

            // Act. Overflow the retained window before the recent pair so interpolation also crosses reused slots.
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

            // Assert
            AssertBufferedCartesianPose(spatial, 500);
            Assert.That(spatial.Position, Is.EqualTo(new Double3(1e9 + 1000, 0, 0)));
            AssertRotation(spatial.Rotation, latestRotation);

            // Act. Reject old and duplicate samples. Playback must stay correct when another entity advances the shared clock.
            spatial.SetCartesianPosition(new Double3(1e9 - 1000, 0, 0), new Timestamp(1005, 0));
            spatial.SetSourceRotation(Quaternion.Euler(0, 180, 0), latest);
            TestGhost clock = _source.Publish("clock");
            Spatial clockSpatial = clock.gameObject.AddComponent<Spatial>();
            clockSpatial.SetCartesianPosition(new Double3(1e9, 0, 0), new Timestamp(1012, 0));
            _realm.Update();

            // Assert
            AssertBufferedCartesianPose(spatial, 700);
            Assert.That(spatial.Position, Is.EqualTo(new Double3(1e9 + 1000, 0, 0)));
            Assert.That(spatial.PositionTime, Is.EqualTo(latest));
            Assert.That(spatial.RotationTime, Is.EqualTo(latest));
            AssertRotation(spatial.Rotation, latestRotation);

            // Act. Reset SDK time, clear old samples and accept restarted timestamps immediately.
            SpatialSetup.For(_realm).ResetTime();
            Timestamp restarted = new Timestamp(0, 0);
            spatial.SetCartesianPosition(new Double3(1e9 + 50, 0, 0), restarted);
            spatial.SetSourceRotation(Quaternion.Euler(0, 90, 0), restarted);
            _realm.Update();

            // Assert
            AssertPosition(ghost.transform.position, new Vector3(50, 0, 0));
            AssertRotation(ghost.transform.rotation, Quaternion.Euler(0, 90, 0));
            Assert.That(spatial.PositionTime, Is.EqualTo(restarted));
            Assert.That(spatial.RotationTime, Is.EqualTo(restarted));
        }

        /// <summary>
        /// A moving geographic reference, independent peer and attached part share buffered time; exhausted buffers hold or
        /// extrapolate both pose channels only to the configured extrapolation limit.
        /// </summary>
        [Test]
        public void BufferedTimeline_GeographicPeersShareTimeAndGapsRespectExtrapolationLimits()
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

            // Act
            _realm.Update();

            // Assert
            AssertPosition(reference.transform.position, frame.UnityPosition);
            AssertRotation(reference.transform.rotation, frame.UnityRotation);
            // The separate target follows a short straight segment. Approximating its 2-degree turn adds less than 2 mm of
            // error.
            AssertPosition(peer.transform.position, frame.UnityPosition + frame.UnityRotation * peerOffset, 0.01f);
            AssertRotation(peer.transform.rotation, frame.UnityRotation);
            AssertPosition(part.transform.position, reference.transform.position + reference.transform.rotation * partOffset);
            Assert.That(referenceSpatial.IsInRange, Is.True,
                "The buffered origin must stay visible when travel since its playback time exceeds the range limit.");
            Assert.That(peerSpatial.IsInRange, Is.True);
            Assert.That(
                Double3.Distance(ProjectionTestValues.Source(_realm, frame).Position, first.ToEarthCentered()),
                Is.InRange(90, 150));
            Assert.That(
                Quaternion.Angle(Quaternion.identity, ProjectionTestValues.Source(_realm, frame).Rotation),
                Is.InRange(0.9f, 1.5f));

            // Act. Move the playback clock past the retained samples.
            TestGhost clock = _source.Publish("newer-clock");
            clock.gameObject.AddComponent<Spatial>().SetGeographicPosition(latest, new Timestamp(1010, 0));
            // Use this newer observation as the shared clock, without changing the followed frame origin.
            SpatialSetup.For(_realm).Timing.ClockReference = SpatialSetup.Source(_realm, clock.Key);
            _realm.Update();

            // Assert
            Double3 capped = latest.ToEarthCentered() + latest.ToEarthCenteredVector(
                velocity) * extrapolation.MaximumExtrapolation;
            Assert.That(Double3.Distance(ProjectionTestValues.Source(_realm, frame).Position, capped), Is.LessThan(0.001));
            Assert.That(extrapolation.GetComponent<Spatial>().HasAcceleration, Is.True,
                "Accepted future acceleration must remain raw input without changing an earlier capped playback pose.");
            AssertRotation(ProjectionTestValues.Source(_realm, frame).Rotation, Quaternion.Euler(0, 2.05f, 0));
            Assert.That(
                ProjectionTestValues.Local(_realm, frame)
                    .TryToUnityPosition(peerSpatial.Position, out Vector3 heldPeer), Is.True);
            AssertPosition(peer.transform.position, heldPeer, 0.001f);
            AssertPosition(reference.transform.position, frame.UnityPosition);
            AssertPosition(part.transform.position, reference.transform.position + reference.transform.rotation * partOffset);
            Assert.That(referenceSpatial.Position, Is.EqualTo(latest.ToEarthCentered()));
            Assert.That(referenceSpatial.PositionTime, Is.EqualTo(new Timestamp(1002, 0)));
            Assert.That(referenceSpatial.RotationTime, Is.EqualTo(new Timestamp(1002, 0)));
        }

        /// <summary>
        /// Crosses a forward-and-reverse SDK maneuver in one projection interval while both endpoint velocities are zero and a
        /// later velocity remains buffered.
        /// </summary>
        /// <returns>An iterator that holds rendering until the full maneuver reaches playback time.</returns>
        [UnityTest]
        public IEnumerator BufferedManeuver_PreservesMotionAcrossZeroVelocityEndpoints()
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

            // Act
            _realm.Update();

            // Assert
            AssertPosition(ghost.transform.position, Vector3.zero, 0.001f);
            double deadline = Time.realtimeSinceStartupAsDouble + 0.22;

            // Act. Skip across the maneuver in one frame. Smoothing must use motion at playback time, not the newest rate.
            do
            {
                yield return null;
            }
            while (Time.realtimeSinceStartupAsDouble < deadline);

            _realm.Update();

            // Assert
            AssertPosition(ghost.transform.position, new Vector3(5, 0, 0), 0.02f);
            Assert.That(smoothing.enabled, Is.True);
            Assert.That(extrapolation.enabled, Is.False);
            Assert.That(spatial.Position, Is.EqualTo(new Double3(1e9 + 5, 0, 0)));
            Assert.That(spatial.PositionTime, Is.EqualTo(new Timestamp(2001, 0)));
            Assert.That(extrapolation.GetComponent<Spatial>().Velocity, Is.EqualTo(new Double3(1000, 0, 0)),
                "The accepted future velocity must not replace earlier buffered motion.");
            yield return AdvanceSmoothing(0.06);
            AssertPosition(ghost.transform.position, new Vector3(5, 0, 0), 0.02f);
        }

        /// <summary>
        /// Keeps a stationary smoothed pose stationary when independently timed acceleration starts during its extrapolation gap
        /// or recorded playback.
        /// </summary>
        /// <returns>An iterator that crosses an acceleration timestamp while the accepted velocity remains zero.</returns>
        [UnityTest]
        public IEnumerator BufferedAcceleration_DoesNotChangeEarlierStationaryMotion()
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

            // Act
            _realm.Update();

            // Assert
            AssertPosition(ghost.transform.position, Vector3.zero, 0.001f);

            // Act. Start the filter before the gap, then cross the acceleration timestamp in one update.
            // A slow frame is also valid because prediction stops at the same stationary pose.
            double deadline = Time.realtimeSinceStartupAsDouble + 0.03;
            do
            {
                yield return null;
            }
            while (Time.realtimeSinceStartupAsDouble < deadline);

            TestGhost clock = _source.Publish("gap clock");
            clock.gameObject.AddComponent<Spatial>().SetCartesianPosition(position, new Timestamp(2, 25000000));
            _realm.Update();

            // Assert
            AssertPosition(ghost.transform.position, Vector3.zero, 0.001f);
            Assert.That(spatial.IsInRange, Is.True);
            Assert.That(spatial.Position, Is.EqualTo(position));
            Assert.That(spatial.PositionTime, Is.EqualTo(positionTime));
            Assert.That(extrapolation.GetComponent<Spatial>().HasAcceleration, Is.True);
            Assert.That(extrapolation.GetComponent<Spatial>().Acceleration, Is.EqualTo(acceleration),
                "Later acceleration stays accepted input without advancing an earlier pose's gap model or smoothing motion.");

            // Act. Restart with positions spanning the buffered target.
            SpatialSetup.For(_realm).ResetTime();
            SpatialSetup.For(_realm).Timing.Playback = new SynchronousPlayback(1.05f);
            extrapolation.enabled = false;
            spatial.SetCartesianPosition(position, positionTime);
            spatial.SetCartesianPosition(position, new Timestamp(3, 0));
            extrapolation.GetComponent<Spatial>().SetCartesianVelocity(default(Double3), new Timestamp(1, 0));
            extrapolation.GetComponent<Spatial>().SetCartesianAcceleration(acceleration, new Timestamp(2, 10000000));
            _realm.Update();

            // Assert
            AssertPosition(ghost.transform.position, Vector3.zero, 0.001f);

            // Act. Recorded playback follows supplied velocity. Acceleration is used separately to predict past recorded poses.
            // Cross the acceleration timestamp while stored positions still cover the playback time.
            deadline = Time.realtimeSinceStartupAsDouble + 0.1;
            do
            {
                yield return null;
            }
            while (Time.realtimeSinceStartupAsDouble < deadline);

            _realm.Update();

            // Assert
            AssertPosition(ghost.transform.position, Vector3.zero, 0.001f);
            Assert.That(spatial.IsInRange, Is.True);
            Assert.That(extrapolation.enabled, Is.False);
            Assert.That(smoothing.enabled, Is.True);
            Assert.That(spatial.Position, Is.EqualTo(position));
            Assert.That(spatial.PositionTime, Is.EqualTo(new Timestamp(3, 0)));
            Assert.That(extrapolation.GetComponent<Spatial>().Acceleration, Is.EqualTo(acceleration),
                "Recorded motion assistance must integrate SDK velocity without applying later acceleration retroactively.");
        }

        private static void AssertBufferedCartesianPose(Spatial spatial, float expectedPosition)
        {
            AssertPosition(spatial.transform.position, new Vector3(expectedPosition, 0, 0), 0.01f);
            Quaternion expected = Quaternion.Slerp(
                Quaternion.Euler(0, 350, 0), Quaternion.Euler(0, 10, 0), expectedPosition / 1000);
            AssertRotation(spatial.transform.rotation, expected);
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
