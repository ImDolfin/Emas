using System;
using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Tests
{
    /// <summary>Checks source-clock alignment, shared prediction time and clock reset recovery.</summary>
    public sealed class SpatialClockTests : SpatialTestFixture
    {
        /// <summary>Invalid shared lead values leave the last accepted prediction interval intact.</summary>
        [Test]
        public void SharedPredictionTime_RejectsNegativeAndNonfiniteIntervals()
        {
            // Arrange
            SpatialTiming timing = SpatialSetup.For(_realm).Timing;
            timing.PredictionTime = 0.1f;

            // Act and assert
            Assert.Throws<ArgumentOutOfRangeException>(() => timing.PredictionTime = -0.1f);
            Assert.Throws<ArgumentOutOfRangeException>(() => timing.PredictionTime = float.NaN);
            Assert.Throws<ArgumentOutOfRangeException>(() => timing.PredictionTime = float.PositiveInfinity);
            Assert.That(timing.PredictionTime, Is.EqualTo(0.1f));
        }

        /// <summary>
        /// Timestamped entities use one estimated source clock, reject older pose/motion packets and refresh stationary sample
        /// age; behavior traits can be disabled independently.
        /// </summary>
        [Test]
        public void TimestampedExtrapolation_AlignsPacketAgesAndRejectsOlderChannels()
        {
            // Arrange. Use another root's newer timestamp to set the shared clock past this root's prediction limit.
            _realm.ReferenceFrame = new ReferenceFrame { Position = new Double3(1e9, 0, 0) };
            Timestamp older = new Timestamp(1700000000L, 250000000U);
            Timestamp latest = new Timestamp(1700000000L, 900000000U);
            TestGhost delayed = _source.Publish("delayed");
            Spatial spatial = delayed.gameObject.AddComponent<Spatial>();
            Extrapolation extrapolation = delayed.gameObject.AddComponent<Extrapolation>();
            extrapolation.MaximumExtrapolation = 0.4f;
            spatial.SetCartesianPosition(new Double3(1e9 + 10, 0, 0), older);
            spatial.SetSourceRotation(Quaternion.identity, older);
            extrapolation.GetComponent<Spatial>().SetCartesianVelocity(new Double3(8, 0, 0), older);
            extrapolation.GetComponent<Spatial>().SetCartesianAcceleration(new Double3(4, 0, 0), older);
            TestGhost current = _source.Publish("current");
            Spatial currentSpatial = current.gameObject.AddComponent<Spatial>();
            currentSpatial.SetCartesianPosition(new Double3(1e9 + 100, 0, 0), latest);

            // Act
            _realm.Update();

            // Assert
            AssertPosition(delayed.transform.position, new Vector3(13.52f, 0, 0), 0.001f);
            AssertPosition(current.transform.position, new Vector3(100, 0, 0));
            Assert.That(spatial.Position, Is.EqualTo(new Double3(1e9 + 10, 0, 0)));
            Assert.That(delayed.Traits, Does.Contain(extrapolation));

            // Act. Submit old and duplicate observations.
            Timestamp stale = new Timestamp(1700000000L, 100000000U);
            spatial.SetCartesianPosition(new Double3(1e9 - 100, 0, 0), stale);
            spatial.SetSourceRotation(Quaternion.Euler(0, 90, 0), stale);
            extrapolation.GetComponent<Spatial>().SetCartesianVelocity(new Double3(-80, 0, 0), stale);
            extrapolation.GetComponent<Spatial>().SetCartesianAcceleration(new Double3(-40, 0, 0), stale);
            spatial.SetCartesianPosition(new Double3(1e9 - 100, 0, 0), older);
            _realm.Update();

            // Assert
            AssertPosition(delayed.transform.position, new Vector3(13.52f, 0, 0), 0.001f);
            AssertRotation(delayed.transform.rotation, Quaternion.identity);
            Assert.That(spatial.PositionTime, Is.EqualTo(older));
            Assert.That(spatial.RotationTime, Is.EqualTo(older));
            Assert.That(extrapolation.GetComponent<Spatial>().Velocity, Is.EqualTo(new Double3(8, 0, 0)));

            // Act. Refresh the same position with a newer timestamp.
            spatial.SetCartesianPosition(spatial.Position, latest);
            _realm.Update();

            // Assert
            Assert.That(spatial.PositionTime, Is.EqualTo(latest));
            Assert.That(
                delayed.transform.position.x, Is.EqualTo(10).Within(0.1), "A fresh stationary observation refreshes age.");

            // Act. Disable extrapolation and reset to raw pose.
            extrapolation.enabled = false;
            spatial.ResetPresentation(); // Establish immediate raw-pose handling for the remaining timestamp checks.
            _realm.Update();

            // Assert
            AssertPosition(delayed.transform.position, new Vector3(10, 0, 0));

            // Act. Change smoothing settings between new packets.
            Smoothing smoothing = delayed.gameObject.AddComponent<Smoothing>();
            smoothing.PositionHalfLife = 0;
            spatial.SetCartesianPosition(new Double3(1e9 + 20, 0, 0), new Timestamp(1700000001L, 0));
            _realm.Update();

            // Assert
            AssertPosition(delayed.transform.position, new Vector3(20, 0, 0));
            smoothing.enabled = false;
            spatial.SetCartesianPosition(new Double3(1e9 + 30, 0, 0), new Timestamp(1700000001L, 100000000U));
            _realm.Update();
            AssertPosition(delayed.transform.position, new Vector3(30, 0, 0));

            // Act and assert. Reject invalid extrapolation limits.
            Assert.Throws<ArgumentOutOfRangeException>(() => extrapolation.MaximumExtrapolation = float.NaN);
            Assert.Throws<ArgumentOutOfRangeException>(() => extrapolation.MaximumExtrapolation = -1);
        }

        /// <summary>
        /// Unix creation times expose the cached calibrated median packet age and compensate peers on one timeline, while other
        /// streams, clock changes and resets remain isolated.
        /// </summary>
        /// <returns>An iterator that delivers independently delayed simulation observations.</returns>
        [UnityTest]
        public IEnumerator ProjectedTime_UsesFollowedClockAcrossDelayedPeersAndRecoversAfterReset()
        {
            // Arrange
            double started = Time.realtimeSinceStartupAsDouble - 0.2d;
            DateTime utcStarted = DateTime.UtcNow.AddSeconds(-0.2d);
            Spatial reference = _source.Publish("clock reference").gameObject.AddComponent<Spatial>();
            Spatial peer = _source.Publish("clock peer").gameObject.AddComponent<Spatial>();
            Spatial witness = _source.Publish("unrelated clock").gameObject.AddComponent<Spatial>();
            Extrapolation ownshipPrediction = reference.gameObject.AddComponent<Extrapolation>();
            Extrapolation peerPrediction = peer.gameObject.AddComponent<Extrapolation>();
            ownshipPrediction.MaximumExtrapolation = 0.5f;
            peerPrediction.MaximumExtrapolation = 0.5f;
            ReferenceFrame frame = new ReferenceFrame
            {
                Source = SpatialSetup.Source(_realm, reference.GetComponent<Ghost>().Key)
            };
            SpatialSetup.For(_realm).Timing.ClockReference = frame.Source;
            _realm.ReferenceFrame = frame;

            // Act and assert. Check timing defaults and reject invalid settings.
            Assert.That(SpatialSetup.For(_realm).Timing.ClockMode, Is.EqualTo(TimestampClock.Automatic));
            Assert.That(SpatialSetup.For(_realm).Timing.PredictionTime, Is.Zero);
            Assert.Throws<ArgumentOutOfRangeException>(() => SpatialSetup.For(_realm).Timing.PredictionTime = -0.1f);
            Assert.Throws<ArgumentOutOfRangeException>(() => SpatialSetup.For(_realm).Timing.PredictionTime = float.NaN);
            Assert.Throws<ArgumentOutOfRangeException>(
                () => SpatialSetup.For(_realm).Timing.PredictionTime = float.PositiveInfinity);
            Assert.That(SpatialSetup.For(_realm).Timing.PredictionTime, Is.Zero);
            Assert.That(SpatialSetup.For(_realm).Timing.ClockOffset, Is.Zero);
            Assert.Throws<ArgumentOutOfRangeException>(() => SpatialSetup.For(_realm).Timing.ClockOffset = double.NaN);
            Assert.Throws<ArgumentOutOfRangeException>(
                () => SpatialSetup.For(_realm).Timing.ClockOffset = double.PositiveInfinity);
            Assert.Throws<ArgumentOutOfRangeException>(
                () => SpatialSetup.For(_realm).Timing.ClockOffset = double.NegativeInfinity);
            Assert.That(SpatialSetup.For(_realm).Timing.ClockOffset, Is.Zero);
            Assert.Throws<ArgumentOutOfRangeException>(() => SpatialSetup.For(_realm).Timing.ClockMode = (TimestampClock)999);
            Assert.That(SpatialSetup.For(_realm).Timing.ClockMode, Is.EqualTo(TimestampClock.Automatic));

            Assert.That(SpatialSetup.For(_realm).ProjectedTime, Is.Null);
            Assert.That(SpatialSetup.For(_realm).EstimatedPacketAge, Is.Null);

            // Act. Stream delayed reference and peer samples.
            for (int index = 0; index < 35; index++)
            {
                double elapsed = Time.realtimeSinceStartupAsDouble - started;
                double ownshipTime = elapsed - (index % 7 == 6 ? 0.044d : 0.04d);
                double peerTime = elapsed - 0.09d;
                Timestamp ownshipStamp = UnixTime(utcStarted.AddSeconds(ownshipTime));
                Timestamp peerStamp = UnixTime(utcStarted.AddSeconds(peerTime));
                reference.SetCartesianPosition(new Double3(10d * ownshipTime, 0, 0), ownshipStamp);
                ownshipPrediction.GetComponent<Spatial>().SetCartesianVelocity(new Double3(10, 0, 0), ownshipStamp);
                peer.SetCartesianPosition(new Double3(100d + 10d * peerTime, 0, 0), peerStamp);
                peerPrediction.GetComponent<Spatial>().SetCartesianVelocity(new Double3(10, 0, 0), peerStamp);
                witness.SetCartesianPosition(default(Double3), UnixTime(utcStarted.AddSeconds(elapsed + 10)));
                double before = Time.realtimeSinceStartupAsDouble;
                _realm.Update();
                double after = Time.realtimeSinceStartupAsDouble;

                // Assert. Compare each projection with its receipt window.
                if (index > 15)
                {
                    Assert.That(SpatialSetup.For(_realm).EstimatedPacketAge.Value, Is.EqualTo(0.04d).Within(0.0025d),
                        "The diagnostic must report the reference's median receipt age, excluding peer ages, manual lead and "
                        + "isolated slow packets.");
                    double projected = SpatialSetup.For(_realm).ProjectedTime.Value.ElapsedSince(UnixTime(utcStarted));
                    Assert.That(projected, Is.EqualTo((before + after) * 0.5d - started)
                        .Within(0.002d + after
                            - before), "The median rejects isolated receipt-offset outliers and ignores the unrelated clock.");
                    Assert.That(peer.transform.position.x, Is.EqualTo(100).Within(0.01),
                        "Both aircraft must reach one simulation time despite different packet ages and peer forward settings.");
                }

                double? cachedAge = SpatialSetup.For(_realm).EstimatedPacketAge;
                yield return new WaitForSecondsRealtime(0.01f);
                Assert.That(SpatialSetup.For(_realm).EstimatedPacketAge, Is.EqualTo(cachedAge),
                    "Reading the cached diagnostic between projection passes must not advance packet age.");
            }

            // Act. Correct either sign once for every entity, even when no new packet arrives.
            // Negative edits must not be held by the old timeline floor.
            Timestamp originalReferenceTime = reference.PositionTime.Value;
            foreach (double offset in new[] { 0.08d, -0.025d, 0d })
            {
                SpatialSetup.For(_realm).Timing.ClockOffset = offset;
                Timestamp before = UnixTime(DateTime.UtcNow);
                _realm.Update();
                Timestamp after = UnixTime(DateTime.UtcNow);

                // Assert
                double adjusted = SpatialSetup.For(_realm).ProjectedTime.Value.ElapsedSince(before);
                Assert.That(adjusted, Is.InRange(offset - 0.001d, offset + after.ElapsedSince(before) + 0.001d));
                double projected = SpatialSetup.For(_realm).ProjectedTime.Value.ElapsedSince(UnixTime(utcStarted));
                Assert.That(ProjectionTestValues.Source(_realm).Position.X, Is.EqualTo(10d * projected).Within(0.01d));
                Assert.That(peer.transform.position.x, Is.EqualTo(100).Within(0.01d));
                Assert.That(
                    reference.PositionTime, Is.EqualTo(originalReferenceTime), "Calibration must retain raw source timestamps.");
                Assert.That(SpatialSetup.For(_realm).EstimatedPacketAge.Value, Is.EqualTo(0.044d + offset).Within(0.003d),
                    "A calibration reset must use the cached reference's receipt age and apply clock correction once.");
            }

            // Act. The reference's forward interval applies to all peers. Each entity still enforces its own cap.
            SpatialSetup.For(_realm).Timing.PredictionTime = 0.12f;
            reference.ResetPresentation();
            peer.ResetPresentation();
            _realm.Update();

            // Assert
            Assert.That(peer.transform.position.x, Is.EqualTo(100).Within(0.02));

            // Act. Reset the peer under the shorter extrapolation cap.
            peerPrediction.MaximumExtrapolation = 0.01f;
            peer.ResetPresentation();
            _realm.Update();

            // Assert
            Double3 capped = ProjectionTestValues.Local(_realm).ToSimulationPosition(peer.transform.position);
            Assert.That(capped.X, Is.EqualTo(peer.Position.X + 0.1d).Within(0.001));

            // Act. Changing the followed root discards its predecessor's median, including repeated cached observations.
            SpatialSetup.For(_realm).Timing.ClockMode = TimestampClock.Unix;
            _realm.ReferenceFrame.Source = SpatialSetup.Source(_realm, peer.GetComponent<Ghost>().Key);
            SpatialSetup.For(_realm).Timing.ClockReference = _realm.ReferenceFrame.Source;
            SpatialSetup.For(_realm).Timing.PredictionTime = 0.4f;
            _realm.Update();

            // Assert
            Assert.That(
                SpatialSetup.For(_realm).ProjectedTime.Value.ElapsedSince(peer.PositionTime.Value),
                Is.InRange(0.399d, 0.6d),
                "The explicit clock source and shared interval must select the new target.");
            Assert.That(SpatialSetup.For(_realm).EstimatedPacketAge.Value, Is.EqualTo(0.09d).Within(0.003d));

            // Act and assert. Reset the shared clock and check its exposed state.
            SpatialSetup.For(_realm).ResetTime();
            Assert.That(SpatialSetup.For(_realm).ProjectedTime, Is.Null);
            Assert.That(SpatialSetup.For(_realm).EstimatedPacketAge, Is.Null);

            // Act. Restart with simulation time and an explicit offset.
            SpatialSetup.For(_realm).Timing.PredictionTime = 0;
            SpatialSetup.For(_realm).Timing.ClockMode = TimestampClock.Simulation;
            SpatialSetup.For(_realm).Timing.ClockOffset = 0.25d;
            SpatialSetup.For(_realm).Timing.PredictionTime = 0.4f;
            peer.SetCartesianPosition(new Double3(4, 0, 0), new Timestamp(5, 123456789));
            _realm.Update();

            // Assert
            Assert.That(
                SpatialSetup.For(_realm).EstimatedPacketAge,
                Is.Null,
                "Simulation-relative clocks cannot measure absolute delivery age.");
            Assert.That(SpatialSetup.For(_realm).ProjectedTime.Value.Seconds, Is.EqualTo(5));
            Assert.That(SpatialSetup.For(_realm).ProjectedTime.Value.Nanoseconds, Is.GreaterThanOrEqualTo(523456000));
            Assert.That(
                SpatialSetup.For(_realm).ProjectedTime.Value.ElapsedSince(new Timestamp(5, 123456789)),
                Is.EqualTo(0.4d).Within(0.01d),
                "Simulation-relative alignment already absorbs clock origins and must ignore UTC calibration.");

            // Act. Remove peer prediction and keep the shared clock running.
            UnityEngine.Object.DestroyImmediate(peerPrediction);
            _realm.Update();

            // Assert
            Assert.That(
                SpatialSetup.For(_realm).ProjectedTime.Value.ElapsedSince(new Timestamp(5, 123456789)),
                Is.EqualTo(0.4d).Within(0.01d),
                "Reference timing must work without a followed Extrapolation trait.");

            // Act and assert. Dispose the realm and check the clock status.
            SpatialRuntime disposedRuntime = SpatialSetup.For(_realm);
            _realm.Dispose();
            Assert.That(disposedRuntime.ProjectedTime, Is.Null);
            Assert.That(disposedRuntime.EstimatedPacketAge, Is.Null);
        }

        /// <summary>
        /// Independent spatial timing switches between receipt-based prediction and automatic Unix alignment, preserving newer
        /// peer histories and per-entity caps.
        /// </summary>
        /// <returns>An iterator that changes timing modes while delivering delayed reference and peer observations.</returns>
        [UnityTest]
        public IEnumerator SharedPredictionTime_ReplacesAutomaticTimingAndZeroRestoresIt()
        {
            // Arrange
            Timestamp origin = UnixTime(DateTime.UtcNow.AddSeconds(-10));
            Spatial reference = _source.Publish("manual reference").gameObject.AddComponent<Spatial>();
            Spatial peer = _source.Publish("manual peer").gameObject.AddComponent<Spatial>();
            Extrapolation referencePrediction = reference.gameObject.AddComponent<Extrapolation>();
            Extrapolation peerPrediction = peer.gameObject.AddComponent<Extrapolation>();
            referencePrediction.MaximumExtrapolation = 0.5f;
            peerPrediction.MaximumExtrapolation = 0.5f;
            ReferenceFrame frame = new ReferenceFrame
            {
                Source = SpatialSetup.Source(_realm, reference.GetComponent<Ghost>().Key),
                FollowRotation = false
            };
            SpatialSetup.For(_realm).Timing.ClockReference = frame.Source;
            _realm.ReferenceFrame = frame;

            void Supply(Spatial spatial, Extrapolation prediction, Timestamp time, double separation)
            {
                double seconds = time.ElapsedSince(origin);
                spatial.SetCartesianPosition(new Double3(separation + 100 * seconds, 0, 0), time);
                spatial.SetSourceRotation(Quaternion.AngleAxis((float)(30 * seconds), Vector3.up), time);
                prediction.GetComponent<Spatial>().SetCartesianVelocity(new Double3(100, 0, 0), time);
                prediction.GetComponent<Spatial>()
                    .SetBodyAngularVelocity(new Double3(0, Math.PI / 6, 0), CoordinateSystem.Unity, time);
            }

            // Act. Apply manual and automatic timing to the same delayed stream.
            foreach (float interval in new[] { 0.06f, 0.02f, 0f, 0.3f, 0f })
            {
                // Shared timing replaces automatic compensation without depending on a geometric frame.
                SpatialSetup.For(_realm).Timing.PredictionTime = interval;
                DateTime created = DateTime.UtcNow.AddSeconds(-0.2d);
                Timestamp sample = UnixTime(created);
                double receivedBefore = Time.realtimeSinceStartupAsDouble;
                Supply(reference, referencePrediction, sample, 0);
                // A newer peer must sample its history when manual time precedes its latest packet.
                Supply(peer, peerPrediction, UnixTime(created.AddSeconds(-0.1d)), 50);
                Supply(peer, peerPrediction, UnixTime(created.AddSeconds(0.15d)), 50);
                reference.ResetPresentation();
                Timestamp utcBefore = UnixTime(DateTime.UtcNow);
                _realm.Update();
                double receivedAfter = Time.realtimeSinceStartupAsDouble;
                Timestamp utcAfter = UnixTime(DateTime.UtcNow);

                // Assert
                Timestamp projected = SpatialSetup.For(_realm).ProjectedTime.Value;
                if (interval > 0)
                {
                    Assert.That(projected.ElapsedSince(sample),
                        Is.InRange(interval - 0.001d, interval + receivedAfter - receivedBefore + 0.001d),
                        "A manual interval must replace automatic compensation, including when it is smaller than packet age.");
                }
                else
                {
                    Assert.That(
                        projected.ElapsedSince(utcBefore),
                        Is.InRange(-0.002d, utcAfter.ElapsedSince(utcBefore) + 0.002d),
                        "Returning the followed override to zero must restore automatic UTC timing.");
                }

                double target = projected.ElapsedSince(origin);
                Assert.That(ProjectionTestValues.Source(_realm, frame).Position.X, Is.EqualTo(100 * target).Within(0.02d));
                Assert.That(peer.transform.position.x, Is.EqualTo(50).Within(0.03d),
                    "A newer peer observation must remain on the shared selected timeline.");
                AssertRotation(peer.transform.rotation, Quaternion.AngleAxis((float)(30 * target), Vector3.up));
                Assert.That(SpatialSetup.For(_realm).EstimatedPacketAge.Value, Is.EqualTo(0.2d).Within(0.003d),
                    "Manual timing retains the measured packet age without applying it to the target.");
                yield return new WaitForSecondsRealtime(0.01f);
            }

            // Act. Apply an interval that exceeds the peer's cap.
            SpatialSetup.For(_realm).Timing.PredictionTime = 0.3f;
            peerPrediction.MaximumExtrapolation = 0.007f;
            reference.ResetPresentation();
            peer.ResetPresentation();
            _realm.Update();

            // Assert
            Double3 capped = ProjectionTestValues.Local(_realm, frame).ToSimulationPosition(peer.transform.position);
            Assert.That(capped.X, Is.EqualTo(peer.Position.X + 0.7d).Within(0.02d));

            // Act. Disable reference prediction and restore automatic timing.
            referencePrediction.enabled = false;
            SpatialSetup.For(_realm).Timing.PredictionTime = 0;
            Timestamp beforeDisable = UnixTime(DateTime.UtcNow);
            _realm.Update();
            Timestamp afterDisable = UnixTime(DateTime.UtcNow);

            // Assert
            Assert.That(SpatialSetup.For(_realm).ProjectedTime.Value.ElapsedSince(beforeDisable),
                Is.InRange(-0.002d, afterDisable.ElapsedSince(beforeDisable) + 0.002d),
                "Clearing the shared interval restores automatic clock timing independently of trait enablement.");
        }

        /// <summary>
        /// Extrapolation derives velocity from timed position intervals, uses the same predicted reference for every root, and
        /// clock reset accepts restarted SDK timestamps without stale estimates.
        /// </summary>
        [Test]
        public void TimestampedExtrapolation_EstimatesMotionAndRecoversFromClockRestart()
        {
            // Arrange
            ReferenceFrame frame = new ReferenceFrame
            {
                Source = SpatialSetup.Source(_realm, new Key("simulation", SpatialKind, "reference"))
            };
            SpatialSetup.For(_realm).Timing.ClockReference = frame.Source;
            _realm.ReferenceFrame = frame;
            TestGhost reference = _source.Publish("reference");
            Spatial spatial = reference.gameObject.AddComponent<Spatial>();
            Extrapolation extrapolation = reference.gameObject.AddComponent<Extrapolation>();
            extrapolation.MaximumExtrapolation = 0.25f;
            spatial.SetCartesianPosition(new Double3(1e9, 0, 0), new Timestamp(1000, 0));
            TestGhost target = _source.Publish("target");
            Spatial targetSpatial = target.gameObject.AddComponent<Spatial>();
            targetSpatial.SetCartesianPosition(new Double3(1e9 + 20, 0, 0), new Timestamp(1002, 0));
            // Let the newer target observation establish common time, independently of the followed reference.
            SpatialSetup.For(_realm).Timing.ClockReference = SpatialSetup.Source(_realm, target.Key);
            _realm.Update();

            // Act. Publish the second position for motion estimation.
            spatial.SetCartesianPosition(new Double3(1e9 + 10, 0, 0), new Timestamp(1001, 0));
            _realm.Update();

            // Assert
            Assert.That(extrapolation.GetComponent<Spatial>().HasVelocity, Is.False, "SDK velocity is optional.");
            Assert.That(ProjectionTestValues.Source(_realm, frame).Position.X, Is.EqualTo(1e9 + 12.5).Within(0.001));
            AssertPosition(reference.transform.position, Vector3.zero);
            AssertPosition(target.transform.position, new Vector3(7.5f, 0, 0), 0.001f);

            // Act. Restart the clock and publish new positions.
            SpatialSetup.For(_realm).ResetTime();
            spatial.SetCartesianPosition(new Double3(1e9 + 4, 0, 0), new Timestamp(0, 0));
            targetSpatial.SetCartesianPosition(new Double3(1e9 + 20, 0, 0), new Timestamp(0, 0));
            _realm.Update();

            // Assert
            Assert.That(spatial.PositionTime, Is.EqualTo(new Timestamp(0, 0)));
            Assert.That(ProjectionTestValues.Source(_realm, frame).Position.X, Is.EqualTo(1e9 + 4).Within(0.001));
            AssertPosition(reference.transform.position, Vector3.zero);
            AssertPosition(target.transform.position, new Vector3(16, 0, 0), 0.001f);
        }
    }
}
