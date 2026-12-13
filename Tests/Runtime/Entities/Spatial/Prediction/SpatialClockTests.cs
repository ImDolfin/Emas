using System;
using System.Collections;
using System.Collections.Generic;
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

        /// <summary>A nonfinite clock offset leaves the accepted calibration intact.</summary>
        /// <param name="offset">The invalid clock offset in seconds.</param>
        [TestCase(double.NaN)]
        [TestCase(double.PositiveInfinity)]
        [TestCase(double.NegativeInfinity)]
        public void ClockOffset_RejectsNonfiniteValues(double offset)
        {
            // Arrange
            SpatialTiming timing = SpatialSetup.For(_realm).Timing;
            timing.ClockOffset = 0.1d;

            // Act and assert
            Assert.Throws<ArgumentOutOfRangeException>(() => timing.ClockOffset = offset);
            Assert.That(timing.ClockOffset, Is.EqualTo(0.1d));
        }

        /// <summary>An unknown timestamp clock leaves the selected mode intact.</summary>
        [Test]
        public void ClockMode_RejectsUnknownValues()
        {
            // Arrange
            SpatialTiming timing = SpatialSetup.For(_realm).Timing;
            timing.ClockMode = TimestampClock.Simulation;

            // Act and assert
            Assert.Throws<ArgumentOutOfRangeException>(() => timing.ClockMode = (TimestampClock)999);
            Assert.That(timing.ClockMode, Is.EqualTo(TimestampClock.Simulation));
        }

        /// <summary>
        /// Older and duplicate observations do not change prediction, while a fresh stationary sample refreshes its age.
        /// </summary>
        [Test]
        public void TimestampedExtrapolation_UsesOnlyAcceptedObservations()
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

            _realm.Update();

            // Act. Submit old and duplicate observations before sending the same pose with a fresh timestamp.
            Timestamp stale = new Timestamp(1700000000L, 100000000U);
            spatial.SetCartesianPosition(new Double3(1e9 - 100, 0, 0), stale);
            spatial.SetSourceRotation(Quaternion.Euler(0, 90, 0), stale);
            extrapolation.GetComponent<Spatial>().SetCartesianVelocity(new Double3(-80, 0, 0), stale);
            extrapolation.GetComponent<Spatial>().SetCartesianAcceleration(new Double3(-40, 0, 0), stale);
            spatial.SetCartesianPosition(new Double3(1e9 - 100, 0, 0), older);
            _realm.Update();

            Vector3 afterRejected = delayed.transform.position;

            spatial.SetCartesianPosition(spatial.Position, latest);
            _realm.Update();

            // Assert
            AssertPosition(afterRejected, new Vector3(13.52f, 0, 0), 0.001f);
            AssertRotation(delayed.transform.rotation, Quaternion.identity);
            Assert.That(spatial.PositionTime, Is.EqualTo(latest));
            Assert.That(spatial.RotationTime, Is.EqualTo(older));
            Assert.That(delayed.transform.position.x, Is.EqualTo(10).Within(0.1));
        }

        /// <summary>
        /// When a followed clock changes, Unix timing calibrates and aligns peers from the selected stream's receipt age.
        /// </summary>
        /// <returns>An iterator that delivers independently delayed simulation observations.</returns>
        [UnityTest]
        public IEnumerator ProjectedTime_AlignsDelayedPeersAndAdoptsTheNewFollowedClock()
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

            SpatialRuntime runtime = SpatialSetup.For(_realm);
            double maximumAgeError = 0;
            double maximumProjectedTimeError = 0;
            double maximumPeerError = 0;
            bool cachedAgeChanged = false;
            var calibrations = new List<(double Offset, double Adjusted, double UpdateDuration, double ProjectionError,
                double PacketAge)>();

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

                if (index > 15)
                {
                    maximumAgeError = Math.Max(maximumAgeError, Math.Abs(runtime.EstimatedPacketAge.Value - 0.04d));
                    double projected = runtime.ProjectedTime.Value.ElapsedSince(UnixTime(utcStarted));
                    double receiptMidpoint = (before + after) * 0.5d - started;
                    maximumProjectedTimeError = Math.Max(maximumProjectedTimeError,
                        Math.Abs(projected - receiptMidpoint) - (after - before));
                    maximumPeerError = Math.Max(maximumPeerError, Math.Abs(peer.transform.position.x - 100));
                }

                double? cachedAge = runtime.EstimatedPacketAge;
                yield return new WaitForSecondsRealtime(0.01f);
                cachedAgeChanged |= runtime.EstimatedPacketAge != cachedAge;
            }

            // Apply offset changes to the same receipt data before handing timing over to the peer.
            Timestamp originalReferenceTime = reference.PositionTime.Value;
            foreach (double offset in new[] { 0.08d, -0.025d, 0d })
            {
                SpatialSetup.For(_realm).Timing.ClockOffset = offset;
                Timestamp before = UnixTime(DateTime.UtcNow);
                _realm.Update();
                Timestamp after = UnixTime(DateTime.UtcNow);

                double projected = runtime.ProjectedTime.Value.ElapsedSince(UnixTime(utcStarted));
                calibrations.Add((offset, runtime.ProjectedTime.Value.ElapsedSince(before), after.ElapsedSince(before),
                    Math.Abs(ProjectionTestValues.Source(_realm).Position.X - 10d * projected),
                    runtime.EstimatedPacketAge.Value));
                maximumPeerError = Math.Max(maximumPeerError, Math.Abs(peer.transform.position.x - 100));
            }

            SpatialSetup.For(_realm).Timing.ClockMode = TimestampClock.Unix;
            _realm.ReferenceFrame.Source = SpatialSetup.Source(_realm, peer.GetComponent<Ghost>().Key);
            SpatialSetup.For(_realm).Timing.ClockReference = _realm.ReferenceFrame.Source;
            SpatialSetup.For(_realm).Timing.PredictionTime = 0.4f;
            _realm.Update();

            // Assert
            Assert.That(maximumAgeError, Is.LessThanOrEqualTo(0.0025d));
            Assert.That(maximumProjectedTimeError, Is.LessThanOrEqualTo(0.002d));
            Assert.That(maximumPeerError, Is.LessThanOrEqualTo(0.01d));
            Assert.That(cachedAgeChanged, Is.False);
            foreach (var calibration in calibrations)
            {
                Assert.That(calibration.Adjusted,
                    Is.InRange(calibration.Offset - 0.001d, calibration.Offset + calibration.UpdateDuration + 0.001d));
                Assert.That(calibration.ProjectionError, Is.LessThanOrEqualTo(0.01d));
                Assert.That(calibration.PacketAge, Is.EqualTo(0.044d + calibration.Offset).Within(0.003d));
            }
            Assert.That(reference.PositionTime, Is.EqualTo(originalReferenceTime));
            Assert.That(runtime.ProjectedTime.Value.ElapsedSince(peer.PositionTime.Value), Is.InRange(0.399d, 0.6d));
            Assert.That(runtime.EstimatedPacketAge.Value, Is.EqualTo(0.09d).Within(0.003d));
        }

        /// <summary>A simulation-relative clock uses the shared lead without applying the UTC offset.</summary>
        [Test]
        public void ProjectedTime_SimulationClockIgnoresUtcOffset()
        {
            // Arrange. Use a timing source without an Extrapolation trait.
            TestGhost ghost = _source.Publish("simulation clock");
            Spatial spatial = ghost.gameObject.AddComponent<Spatial>();
            SpatialRuntime runtime = SpatialSetup.For(_realm);
            runtime.Timing.ClockReference = SpatialSetup.Source(_realm, ghost.Key);
            runtime.Timing.ClockMode = TimestampClock.Simulation;
            runtime.Timing.ClockOffset = 0.25d;
            runtime.Timing.PredictionTime = 0.4f;
            Timestamp time = new Timestamp(5, 123456789);
            spatial.SetCartesianPosition(new Double3(4, 0, 0), time);

            // Act
            _realm.Update();

            // Assert
            Assert.That(runtime.EstimatedPacketAge, Is.Null);
            Assert.That(runtime.ProjectedTime.Value.ElapsedSince(time), Is.EqualTo(0.4d).Within(0.01d));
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
            var measurements = new List<(
                float Interval, double Delay, double MinDelay, double MaxDelay, double Target,
                double ReferencePosition, float PeerPosition, Quaternion PeerRotation, double PacketAge)>();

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

                Timestamp projected = SpatialSetup.For(_realm).ProjectedTime.Value;
                measurements.Add((
                    interval,
                    projected.ElapsedSince(interval > 0 ? sample : utcBefore),
                    interval > 0 ? interval - 0.001d : -0.002d,
                    interval > 0
                        ? interval + receivedAfter - receivedBefore + 0.001d
                        : utcAfter.ElapsedSince(utcBefore) + 0.002d,
                    projected.ElapsedSince(origin),
                    ProjectionTestValues.Source(_realm, frame).Position.X,
                    peer.transform.position.x,
                    peer.transform.rotation,
                    SpatialSetup.For(_realm).EstimatedPacketAge.Value));
                yield return new WaitForSecondsRealtime(0.01f);
            }

            // Apply an interval that exceeds the peer's cap, then restore automatic timing.
            SpatialSetup.For(_realm).Timing.PredictionTime = 0.3f;
            peerPrediction.MaximumExtrapolation = 0.007f;
            reference.ResetPresentation();
            peer.ResetPresentation();
            _realm.Update();

            Double3 capped = ProjectionTestValues.Local(_realm, frame).ToSimulationPosition(peer.transform.position);

            referencePrediction.enabled = false;
            SpatialSetup.For(_realm).Timing.PredictionTime = 0;
            Timestamp beforeDisable = UnixTime(DateTime.UtcNow);
            _realm.Update();
            Timestamp afterDisable = UnixTime(DateTime.UtcNow);

            // Assert
            foreach (var measurement in measurements)
            {
                Assert.That(measurement.Delay, Is.InRange(measurement.MinDelay, measurement.MaxDelay),
                    $"Projected time with manual interval {measurement.Interval} s.");
                Assert.That(measurement.ReferencePosition, Is.EqualTo(100 * measurement.Target).Within(0.02d));
                Assert.That(measurement.PeerPosition, Is.EqualTo(50).Within(0.03d));
                AssertRotation(measurement.PeerRotation, Quaternion.AngleAxis((float)(30 * measurement.Target), Vector3.up));
                Assert.That(measurement.PacketAge, Is.EqualTo(0.2d).Within(0.003d));
            }
            Assert.That(capped.X, Is.EqualTo(peer.Position.X + 0.7d).Within(0.02d));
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

            // Act. Start motion estimation and then restart the source clock.
            spatial.SetCartesianPosition(new Double3(1e9 + 10, 0, 0), new Timestamp(1001, 0));
            _realm.Update();
            float beforeReset = target.transform.position.x;

            SpatialRuntime runtime = SpatialSetup.For(_realm);
            runtime.ResetTime();
            Timestamp? clearedTime = runtime.ProjectedTime;
            double? clearedAge = runtime.EstimatedPacketAge;
            spatial.SetCartesianPosition(new Double3(1e9 + 4, 0, 0), new Timestamp(0, 0));
            targetSpatial.SetCartesianPosition(new Double3(1e9 + 20, 0, 0), new Timestamp(0, 0));
            _realm.Update();

            // Assert
            Assert.That(beforeReset, Is.EqualTo(7.5f).Within(0.001f));
            Assert.That(clearedTime, Is.Null);
            Assert.That(clearedAge, Is.Null);
            Assert.That(spatial.PositionTime, Is.EqualTo(new Timestamp(0, 0)));
            Assert.That(ProjectionTestValues.Source(_realm, frame).Position.X, Is.EqualTo(1e9 + 4).Within(0.001));
            AssertPosition(reference.transform.position, Vector3.zero);
            AssertPosition(target.transform.position, new Vector3(16, 0, 0), 0.001f);
        }
    }
}
