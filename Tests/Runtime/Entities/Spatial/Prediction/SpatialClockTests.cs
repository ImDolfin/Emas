using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Tests
{
    /// <summary>Checks source-clock alignment, shared prediction time and clock reset recovery.</summary>
    public sealed class SpatialClockTests : SpatialTestFixture
    {
        private static readonly string[] AlignsDelayedPeersAndAdoptsTheNewFollowedClockObservations =
        {
            "PacketAgeTracksReference",
            "TimeTracksReference",
            "DelayedPeerAlignment",
            "CachedAgeStaysFixed",
            "OffsetAdjustsProjectedTime",
            "OffsetReprojectsReference",
            "OffsetPreservesPeerAlignment",
            "OffsetAdjustsPacketAge",
            "ReferenceTimestampUnchanged",
            "ReplacementClockSetsProjectedTime",
            "ReplacementClockSetsPacketAge",
        };

        private static readonly string[] ReplacesAutomaticTimingAndZeroRestoresItObservations =
        {
            "ManualIntervalSetsDelay",
            "ReferenceAdvancesOnManualTime",
            "PeerPositionAligns",
            "PeerRotationAligns",
            "PacketAgeUnaffected",
            "HorizonStillCapped",
            "ZeroRestoresAutomaticTiming",
        };

        /// <summary>Shared lead requires a finite nonnegative interval.</summary>
        /// <param name="interval">The invalid prediction interval in seconds.</param>
        [TestCase(-0.1f)]
        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        public void SharedPredictionTime_RejectsInvalidInterval(float interval)
        {
            // Arrange
            SpatialTiming timing = SpatialSetup.For(_realm).Timing;

            // Act and assert
            Assert.Throws<ArgumentOutOfRangeException>(() => timing.PredictionTime = interval);
        }

        /// <summary>An invalid lead leaves the last accepted interval intact.</summary>
        /// <param name="interval">The invalid prediction interval in seconds.</param>
        [TestCase(-0.1f)]
        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        public void SharedPredictionTime_RetainsAcceptedInterval(float interval)
        {
            // Arrange
            SpatialTiming timing = SpatialSetup.For(_realm).Timing;
            timing.PredictionTime = 0.1f;

            // Act
            CaptureException(() => timing.PredictionTime = interval);

            // Assert
            Assert.That(timing.PredictionTime, Is.EqualTo(0.1f));
        }

        /// <summary>A nonfinite clock offset leaves the accepted calibration intact.</summary>
        /// <param name="offset">The invalid clock offset in seconds.</param>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase(double.NaN, "RejectsNonfiniteOffset")]
        [TestCase(double.PositiveInfinity, "RejectsNonfiniteOffset")]
        [TestCase(double.NegativeInfinity, "RejectsNonfiniteOffset")]
        [TestCase(double.NaN, "RetainsOffset")]
        [TestCase(double.PositiveInfinity, "RetainsOffset")]
        [TestCase(double.NegativeInfinity, "RetainsOffset")]
        public void ClockOffset_RejectsNonfiniteValues(double offset, string observation)
        {
            // Arrange
            SpatialTiming timing = SpatialSetup.For(_realm).Timing;
            timing.ClockOffset = 0.1d;

            // Act and assert
            Exception rejectedInput = CaptureException(() => timing.ClockOffset = offset);
            switch (observation)
            {
                case "RejectsNonfiniteOffset":
                    Assert.That(rejectedInput, Is.TypeOf<ArgumentOutOfRangeException>());
                    break;
                case "RetainsOffset":
                    Assert.That(timing.ClockOffset, Is.EqualTo(0.1d));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>An unknown timestamp clock leaves the selected mode intact.</summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("RejectsUnknownMode")]
        [TestCase("RetainsMode")]
        public void ClockMode_RejectsUnknownValues(string observation)
        {
            // Arrange
            SpatialTiming timing = SpatialSetup.For(_realm).Timing;
            timing.ClockMode = TimestampClock.Simulation;

            // Act and assert
            Exception rejectedInput = CaptureException(() => timing.ClockMode = (TimestampClock)999);
            switch (observation)
            {
                case "RejectsUnknownMode":
                    Assert.That(rejectedInput, Is.TypeOf<ArgumentOutOfRangeException>());
                    break;
                case "RetainsMode":
                    Assert.That(timing.ClockMode, Is.EqualTo(TimestampClock.Simulation));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>
        /// Older and duplicate observations do not change prediction, while a fresh stationary sample refreshes its age.
        /// </summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("IgnoresRejectedPosition")]
        [TestCase("AppliesAcceptedAttitude")]
        [TestCase("RetainsPositionTime")]
        [TestCase("AcceptsIndependentRotationTime")]
        [TestCase("AppliesAcceptedPosition")]
        public void TimestampedExtrapolation_UsesOnlyAcceptedObservations(string observation)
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

            // Assert the rejected packets did not replace accepted input.
            switch (observation)
            {
                case "IgnoresRejectedPosition":
                    AssertPosition(delayed.transform.position, new Vector3(13.52f, 0, 0), 0.001f);
                    return;
                case "AppliesAcceptedAttitude":
                    AssertRotation(delayed.transform.rotation, Quaternion.identity);
                    return;
                case "AcceptsIndependentRotationTime":
                    Assert.That(spatial.RotationTime, Is.EqualTo(older));
                    return;
            }

            // Act. Refresh the position time without moving the root.
            spatial.SetCartesianPosition(spatial.Position, latest);
            _realm.Update();

            // Assert
            switch (observation)
            {
                case "RetainsPositionTime":
                    Assert.That(spatial.PositionTime, Is.EqualTo(latest));
                    break;
                case "AppliesAcceptedPosition":
                    Assert.That(delayed.transform.position.x, Is.EqualTo(10).Within(0.1));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>
        /// When a followed clock changes, Unix timing calibrates and aligns peers from the selected stream's receipt age.
        /// </summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        /// <returns>An iterator that delivers independently delayed simulation observations.</returns>
        [UnityTest]
        public IEnumerator ProjectedTime_AlignsDelayedPeersAndAdoptsTheNewFollowedClock(
            [ValueSource(nameof(AlignsDelayedPeersAndAdoptsTheNewFollowedClockObservations))] string observation)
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

            // Assert the initial timing before editing the offset or switching clocks.
            switch (observation)
            {
                case "PacketAgeTracksReference":
                    Assert.That(maximumAgeError, Is.LessThanOrEqualTo(0.0025d));
                    yield break;
                case "TimeTracksReference":
                    Assert.That(maximumProjectedTimeError, Is.LessThanOrEqualTo(0.002d));
                    yield break;
                case "DelayedPeerAlignment":
                    Assert.That(maximumPeerError, Is.LessThanOrEqualTo(0.01d));
                    yield break;
                case "CachedAgeStaysFixed":
                    Assert.That(cachedAgeChanged, Is.False);
                    yield break;
                case "OffsetAdjustsProjectedTime":
                case "OffsetReprojectsReference":
                case "OffsetPreservesPeerAlignment":
                case "OffsetAdjustsPacketAge":
                    AssertClockOffset(observation, peer, runtime, UnixTime(utcStarted));
                    yield break;
            }

            // Act. Switch timing to the independently delayed peer.
            Timestamp originalReferenceTime = reference.PositionTime.Value;
            runtime.Timing.ClockMode = TimestampClock.Unix;
            _realm.ReferenceFrame.Source = SpatialSetup.Source(_realm, peer.GetComponent<Ghost>().Key);
            runtime.Timing.ClockReference = _realm.ReferenceFrame.Source;
            runtime.Timing.PredictionTime = 0.4f;
            _realm.Update();

            // Assert
            switch (observation)
            {
                case "ReferenceTimestampUnchanged":
                    Assert.That(reference.PositionTime, Is.EqualTo(originalReferenceTime));
                    break;
                case "ReplacementClockSetsProjectedTime":
                    Assert.That(runtime.ProjectedTime.Value.ElapsedSince(peer.PositionTime.Value), Is.InRange(0.399d, 0.6d));
                    break;
                case "ReplacementClockSetsPacketAge":
                    Assert.That(runtime.EstimatedPacketAge.Value, Is.EqualTo(0.09d).Within(0.003d));
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(observation));
            }
        }

        /// <summary>A simulation-relative clock uses the shared lead without applying the UTC offset.</summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("NoUtcPacketAge")]
        [TestCase("NoUtcLead")]
        public void ProjectedTime_SimulationClockIgnoresUtcOffset(string observation)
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
            switch (observation)
            {
                case "NoUtcPacketAge":
                    Assert.That(runtime.EstimatedPacketAge, Is.Null);
                    break;
                case "NoUtcLead":
                    Assert.That(runtime.ProjectedTime.Value.ElapsedSince(time), Is.EqualTo(0.4d).Within(0.01d));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>
        /// Independent spatial timing switches between receipt-based prediction and automatic Unix alignment, preserving newer
        /// peer histories and per-entity caps.
        /// </summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        /// <returns>An iterator that changes timing modes while delivering delayed reference and peer observations.</returns>
        [UnityTest]
        public IEnumerator SharedPredictionTime_ReplacesAutomaticTimingAndZeroRestoresIt(
            [ValueSource(nameof(ReplacesAutomaticTimingAndZeroRestoresItObservations))] string observation)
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
                double Delay, double MinDelay, double MaxDelay, double Target,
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

            // Seed one pair for cap and reset checks. Other cases follow the entire timing sequence.
            float[] intervals = observation == "HorizonStillCapped" || observation == "ZeroRestoresAutomaticTiming"
                ? new[] { 0f }
                : new[] { 0.06f, 0.02f, 0f, 0.3f, 0f };
            foreach (float interval in intervals)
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

            // Assert the shared timeline before applying a cap or clearing the manual lead.
            switch (observation)
            {
                case "ManualIntervalSetsDelay":
                    Assert.That(measurements.Select(value =>
                        Math.Max(value.MinDelay - value.Delay, value.Delay - value.MaxDelay)), Is.All.LessThanOrEqualTo(0d));
                    yield break;
                case "ReferenceAdvancesOnManualTime":
                    Assert.That(measurements.Select(value => Math.Abs(value.ReferencePosition - 100 * value.Target)),
                        Is.All.LessThanOrEqualTo(0.02d));
                    yield break;
                case "PeerPositionAligns":
                    Assert.That(measurements.Select(value => value.PeerPosition), Is.All.EqualTo(50).Within(0.03d));
                    yield break;
                case "PeerRotationAligns":
                    Assert.That(measurements.Select(value => Quaternion.Angle(value.PeerRotation,
                        Quaternion.AngleAxis((float)(30 * value.Target), Vector3.up))), Is.All.LessThan(0.05f));
                    yield break;
                case "PacketAgeUnaffected":
                    Assert.That(measurements.Select(value => value.PacketAge), Is.All.EqualTo(0.2d).Within(0.003d));
                    yield break;
            }

            SpatialRuntime runtime = SpatialSetup.For(_realm);
            switch (observation)
            {
                case "HorizonStillCapped":
                    // Act. Apply a manual lead longer than the peer cap.
                    runtime.Timing.PredictionTime = 0.3f;
                    peerPrediction.MaximumExtrapolation = 0.007f;
                    reference.ResetPresentation();
                    peer.ResetPresentation();
                    _realm.Update();

                    // Assert
                    Double3 capped = ProjectionTestValues.Local(_realm, frame).ToSimulationPosition(peer.transform.position);
                    Assert.That(capped.X, Is.EqualTo(peer.Position.X + 0.7d).Within(0.02d));
                    yield break;
                case "ZeroRestoresAutomaticTiming":
                    // Arrange a nonzero lead before disabling the reference predictor.
                    runtime.Timing.PredictionTime = 0.3f;
                    _realm.Update();
                    referencePrediction.enabled = false;

                    // Act. Clear the manual lead.
                    runtime.Timing.PredictionTime = 0;
                    Timestamp beforeDisable = UnixTime(DateTime.UtcNow);
                    _realm.Update();
                    Timestamp afterDisable = UnixTime(DateTime.UtcNow);

                    // Assert
                    Assert.That(runtime.ProjectedTime.Value.ElapsedSince(beforeDisable),
                        Is.InRange(-0.002d, afterDisable.ElapsedSince(beforeDisable) + 0.002d));
                    yield break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(observation));
            }
        }

        /// <summary>
        /// Extrapolation derives velocity from timed position intervals, uses the same predicted reference for every root, and
        /// clock reset accepts restarted SDK timestamps without stale estimates.
        /// </summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("PredictsEstimatedMotion")]
        [TestCase("ResetClearsProjectedTime")]
        [TestCase("ResetClearsPacketAge")]
        [TestCase("AcceptsRestartTimestamp")]
        [TestCase("RecoversReferencePosition")]
        [TestCase("ReferenceProjectsAtOrigin")]
        [TestCase("TargetUsesRestartedClock")]
        public void TimestampedExtrapolation_EstimatesMotionAndRecoversFromClockRestart(string observation)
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
            if (observation == "PredictsEstimatedMotion")
            {
                Assert.That(target.transform.position.x, Is.EqualTo(7.5f).Within(0.001f));
                return;
            }

            // Act. Restart the source clock.
            SpatialRuntime runtime = SpatialSetup.For(_realm);
            runtime.ResetTime();

            switch (observation)
            {
                case "ResetClearsProjectedTime":
                    Assert.That(runtime.ProjectedTime, Is.Null);
                    return;
                case "ResetClearsPacketAge":
                    Assert.That(runtime.EstimatedPacketAge, Is.Null);
                    return;
            }

            // Act. Publish the first packets on the restarted clock.
            spatial.SetCartesianPosition(new Double3(1e9 + 4, 0, 0), new Timestamp(0, 0));
            targetSpatial.SetCartesianPosition(new Double3(1e9 + 20, 0, 0), new Timestamp(0, 0));
            _realm.Update();

            // Assert
            switch (observation)
            {
                case "AcceptsRestartTimestamp":
                    Assert.That(spatial.PositionTime, Is.EqualTo(new Timestamp(0, 0)));
                    break;
                case "RecoversReferencePosition":
                    Assert.That(ProjectionTestValues.Source(_realm, frame).Position.X, Is.EqualTo(1e9 + 4).Within(0.001));
                    break;
                case "ReferenceProjectsAtOrigin":
                    AssertPosition(reference.transform.position, Vector3.zero);
                    break;
                case "TargetUsesRestartedClock":
                    AssertPosition(target.transform.position, new Vector3(16, 0, 0), 0.001f);
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        private void AssertClockOffset(string observation, Spatial peer, SpatialRuntime runtime, Timestamp epoch)
        {
            // Act. Apply each offset to the same receipt data.
            var calibrations = new List<(double TimingError, double ReferenceError, double PeerError, double AgeError)>();
            foreach (double offset in new[] { 0.08d, -0.025d, 0d })
            {
                runtime.Timing.ClockOffset = offset;
                Timestamp before = UnixTime(DateTime.UtcNow);
                _realm.Update();
                Timestamp after = UnixTime(DateTime.UtcNow);

                Timestamp projected = runtime.ProjectedTime.Value;
                double adjusted = projected.ElapsedSince(before) - offset;
                calibrations.Add((
                    Math.Max(-adjusted, adjusted - after.ElapsedSince(before)),
                    Math.Abs(ProjectionTestValues.Source(_realm).Position.X - 10d * projected.ElapsedSince(epoch)),
                    Math.Abs(peer.transform.position.x - 100),
                    Math.Abs(runtime.EstimatedPacketAge.Value - (0.044d + offset))));
            }

            // Assert
            switch (observation)
            {
                case "OffsetAdjustsProjectedTime":
                    Assert.That(calibrations.Select(value => value.TimingError), Is.All.LessThanOrEqualTo(0.001d));
                    break;
                case "OffsetReprojectsReference":
                    Assert.That(calibrations.Select(value => value.ReferenceError), Is.All.LessThanOrEqualTo(0.01d));
                    break;
                case "OffsetPreservesPeerAlignment":
                    Assert.That(calibrations.Select(value => value.PeerError), Is.All.LessThanOrEqualTo(0.01d));
                    break;
                case "OffsetAdjustsPacketAge":
                    Assert.That(calibrations.Select(value => value.AgeError), Is.All.LessThanOrEqualTo(0.003d));
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(observation));
            }
        }
    }
}
