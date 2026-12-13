using System;
using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Tests
{
    /// <summary>Checks smoothing together with prediction at the shared presentation time.</summary>
    public sealed class SmoothingTimingTests : SpatialTestFixture
    {
        private sealed class PositionEstimateProbe : Filter
        {
            /// <summary>Gets the estimate supplied by the preceding smoothing filter.</summary>
            internal FilterState Estimate { get; private set; }

            /// <summary>Records the smoothed observation passed on to prediction.</summary>
            /// <param name="input">The preceding filter's estimate.</param>
            /// <param name="context">The current filter context.</param>
            /// <returns>The recorded estimate.</returns>
            protected override FilterState Process(FilterState input, FilterContext context)
            {
                Estimate = input;
                return input;
            }
        }

        private static readonly IExtrapolationStrategy[] TurnStrategies =
        {
            new ConstantVelocityExtrapolation(),
            new ConstantAccelerationExtrapolation(),
            new SingerExtrapolation(),
            new CoordinatedTurnExtrapolation(),
            new SplineExtrapolation(),
            new ConstantTurnAccelerationExtrapolation(),
            new ConstantTurnClimbAccelerationExtrapolation(),
        };

        private static readonly string[] TurnTrackingChecks =
        {
            "TracksTurnWithoutExtraLead",
            "UnfilteredPeerShowsCorrection",
            "SmoothedPeerReducesCorrection",
        };

        /// <summary>Automatic timing predicts from the older smoothed position to the current source time.</summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("SmoothedSampleIsOlder")]
        [TestCase("PositionMovesFromRawThroughSmoothingToPrediction")]
        [TestCase("RawPositionTimeIsRetained")]
        [TestCase("ProjectedTimeUsesLatestSample")]
        public void AutomaticTiming_RecoversPositionFromTheSmoothedSampleTime(string observation)
        {
            // Arrange
            SimulatedTimeSource clock = ReplaceRealmWithSimulatedClock();
            TestGhost ghost = _source.Publish("automatic timing");
            Spatial spatial = ghost.gameObject.AddComponent<Spatial>();
            ghost.gameObject.AddComponent<Smoothing>().PositionHalfLife = 4;
            PositionEstimateProbe probe = ghost.gameObject.AddComponent<PositionEstimateProbe>();
            Extrapolation prediction = ghost.gameObject.AddComponent<Extrapolation>();
            prediction.Strategy = new ConstantVelocityExtrapolation();
            prediction.MaximumExtrapolation = 0.1f;

            // Seed 1 m/s motion with poses only. Four seconds is one smoothing half-life.
            clock.ElapsedTime = 1;
            spatial.SetCartesianPosition(new Double3(1, 0, 0), new Timestamp(1, 0));
            _realm.Update();

            // Act
            clock.ElapsedTime = 5;
            Timestamp latest = new Timestamp(5, 0);
            spatial.SetCartesianPosition(new Double3(5, 0, 0), latest);

            _realm.Update();

            // Assert. The filter's age is recovered even though the gap limit is only 0.1 seconds.
            switch (observation)
            {
                case "SmoothedSampleIsOlder":
                    Assert.That(probe.Estimate.PositionTime, Is.EqualTo(new Timestamp(3, 0)));
                    break;
                case "PositionMovesFromRawThroughSmoothingToPrediction":
                    Assert.That(
                        new[] { spatial.Position.X, probe.Estimate.Position.Value.X, (double)ghost.transform.position.x },
                        Is.EqualTo(new[] { 5d, 3d, 5d }).Within(0.0001d));
                    break;
                case "RawPositionTimeIsRetained":
                    Assert.That(spatial.PositionTime, Is.EqualTo(latest));
                    break;
                case "ProjectedTimeUsesLatestSample":
                    Assert.That(SpatialSetup.For(_realm).ProjectedTime, Is.EqualTo(latest));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>
        /// Motion-assisted angular smoothing follows constant turns without extra lead, while half-life filtering still reduces
        /// packet correction steps.
        /// </summary>
        /// <param name="strategy">The prediction strategy used by the reference and peers.</param>
        /// <param name="observation">The behavior to check for this scenario.</param>
        /// <returns>An iterator that compares corrected motion with and without half-life filters.</returns>
        [UnityTest]
        public IEnumerator Smoothing_SharedPredictionTracksTurnsAndFiltersPacketCorrections(
            [ValueSource(nameof(TurnStrategies))] IExtrapolationStrategy strategy,
            [ValueSource(nameof(TurnTrackingChecks))] string observation)
        {
            // Arrange
            using (Realm realm = CreateSynchronousRealm())
            {
                TestSource source = new TestSource();
                realm.GetOrCreateAnchor("motion", source);
                Spatial reference = source.Publish("turn reference").gameObject.AddComponent<Spatial>();
                Extrapolation referencePrediction = reference.gameObject.AddComponent<Extrapolation>();
                referencePrediction.Strategy = strategy;

                referencePrediction.MaximumExtrapolation = 0.3f;
                Smoothing referenceSmoothing = reference.gameObject.AddComponent<Smoothing>();
                referenceSmoothing.RotationHalfLife = 0.25f;
                Spatial[] peers = new Spatial[2];
                Extrapolation[] predictions = new Extrapolation[2];
                for (int index = 0; index < peers.Length; index++)
                {
                    peers[index] = source.Publish("peer " + index).gameObject.AddComponent<Spatial>();
                    predictions[index] = peers[index].gameObject.AddComponent<Extrapolation>();
                    predictions[index].Strategy = strategy;
                    predictions[index].MaximumExtrapolation = 0.3f;
                }
                peers[1].gameObject.AddComponent<Smoothing>().PositionHalfLife = 0.25f;
                realm.ReferenceFrame = new ReferenceFrame
                {
                    Source = SpatialSetup.Source(realm, reference.GetComponent<Ghost>().Key)
                };
                SpatialSetup.For(realm).Timing.ClockReference = realm.ReferenceFrame.Source;
                double started = Time.realtimeSinceStartupAsDouble - 0.2d;
                DateTime utcStarted = DateTime.UtcNow.AddSeconds(-0.2d);
                double worstAngle = 0;
                double[] correction = new double[2];
                double elapsed;

                // Act. Send the same turn and packet correction to both peers.
                do
                {
                    elapsed = Time.realtimeSinceStartupAsDouble - started;
                    double captured = elapsed - 0.06d;
                    Timestamp stamp = UnixTime(utcStarted.AddSeconds(captured));
                    reference.SetCartesianPosition(default(Double3), stamp);
                    reference.SetSourceRotation(Quaternion.AngleAxis((float)(100d * captured), Vector3.forward), stamp);
                    referencePrediction.GetComponent<Spatial>()
                        .SetBodyAngularVelocity(new Double3(0, 0, 100d * Math.PI / 180d), CoordinateSystem.Unity, stamp);
                    for (int index = 0; index < peers.Length; index++)
                    {
                        double peerTime = captured - 0.04d;
                        Timestamp peerStamp = UnixTime(utcStarted.AddSeconds(peerTime));
                        peers[index].SetCartesianPosition(new Double3(500d + 20d * peerTime + (elapsed > 0.5d
                            ? 10
                            : 0), 0, 2000), peerStamp);
                        predictions[index].GetComponent<Spatial>().SetCartesianVelocity(new Double3(20, 0, 0), peerStamp);
                    }
                    realm.Update();
                    double projected = SpatialSetup.For(realm).ProjectedTime.Value.ElapsedSince(UnixTime(utcStarted));
                    if (elapsed > 0.35d)
                    {
                        worstAngle = Math.Max(worstAngle, Quaternion.Angle(ProjectionTestValues.Source(realm).Rotation,
                            Quaternion.AngleAxis((float)(100d * projected), Vector3.forward)));
                    }
                    if (elapsed > 0.56d)
                    {
                        for (int index = 0; index < peers.Length; index++)
                        {
                            correction[index] = ProjectionTestValues.Local(
                                realm).ToSimulationPosition(peers[index].transform.position).X - (500d + 20d * projected);
                        }
                        break;
                    }
                    yield return new WaitForSecondsRealtime(1f / 90f);
                }
                while (elapsed < 0.8d);

                // Assert
                TestContext.WriteLine(strategy.GetType().Name
                    + "; Unix 60/100 ms packet ages, no manual lead, 250 ms rotation half-life: max turn error="
                    + worstAngle + " deg; correction without/with Smoothing=" + correction[0] + "/" + correction[1] + " m");
                switch (observation)
                {
                    case "TracksTurnWithoutExtraLead":
                        Assert.That(
                            worstAngle,
                            Is.LessThan(0.35d),
                            strategy.GetType().Name + " must not require more lead to cancel smoothing lag.");
                        break;
                    case "UnfilteredPeerShowsCorrection":
                        Assert.That(correction[0], Is.GreaterThan(1d));
                        break;
                    case "SmoothedPeerReducesCorrection":
                        Assert.That(correction[1], Is.GreaterThan(0d).And.LessThan(correction[0] * 0.7d),
                            strategy.GetType().Name + " must reduce cubic packet correction.");
                        break;
                    default:
                        throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
                }
            }
        }

        /// <summary>
        /// Pose-derived angular motion converges during steady turns while attitude corrections still pass through the half-life
        /// filter.
        /// </summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("TracksSteadyTurn")]
        [TestCase("BlendsCorrection")]
        public void Smoothing_EstimatedAngularMotionRetainsCorrectionFiltering(string observation)
        {
            // Arrange
            SimulatedTimeSource clock = new SimulatedTimeSource();
            Timestamp epoch = clock.UtcTime;
            using (Realm realm = CreateSynchronousRealm(clock))
            {
                TestSource source = new TestSource();
                realm.GetOrCreateAnchor("estimated-turn", source);
                Spatial reference = source.Publish("estimated turn").gameObject.AddComponent<Spatial>();
                Extrapolation prediction = reference.gameObject.AddComponent<Extrapolation>();
                prediction.MaximumExtrapolation = 0.3f;
                Smoothing smoothing = reference.gameObject.AddComponent<Smoothing>();
                smoothing.RotationHalfLife = 0.2f;
                realm.ReferenceFrame = new ReferenceFrame
                {
                    Source = SpatialSetup.Source(realm, reference.GetComponent<Ghost>().Key)
                };
                SpatialSetup.For(realm).Timing.ClockReference = realm.ReferenceFrame.Source;
                double worstSteadyError = 0;
                double correction = 0;

                // Act. Fixed 90 Hz packets keep the correction assertion independent of Player frame scheduling.
                for (int step = 0; step < 144; step++)
                {
                    double elapsed = step / 90d;
                    double captured = elapsed - 0.06d;
                    clock.ElapsedTime = captured;
                    Timestamp stamp = clock.UtcTime;
                    clock.ElapsedTime = elapsed;
                    reference.SetCartesianPosition(default(Double3), stamp);
                    reference.SetSourceRotation(Quaternion.AngleAxis((float)(90d * captured + (elapsed > 1.3d
                        ? 5
                        : 0)), Vector3.forward), stamp);
                    realm.Update();
                    double projected = SpatialSetup.For(realm).ProjectedTime.Value.ElapsedSince(epoch);
                    double angle = Quaternion.Angle(
                        ProjectionTestValues.Source(realm).Rotation,
                        Quaternion.AngleAxis((float)(90d * projected), Vector3.forward));
                    if (elapsed > 1.1d && elapsed < 1.3d)
                    {
                        worstSteadyError = Math.Max(worstSteadyError, angle);
                    }
                    if (elapsed > 1.36d)
                    {
                        correction = angle;
                        break;
                    }
                }

                // Assert
                TestContext.WriteLine("Estimated Unix turn; zero manual lead: steady error=" + worstSteadyError
                    + " deg; accepted 5-degree correction after 60 ms=" + correction + " deg");
                switch (observation)
                {
                    case "TracksSteadyTurn":
                        Assert.That(worstSteadyError, Is.LessThan(0.35d));
                        break;
                    case "BlendsCorrection":
                        Assert.That(correction, Is.GreaterThan(0.1d).And.LessThan(4.5d),
                            "Estimating rates from noisy poses must not bypass angular correction filtering.");
                        break;
                    default:
                        throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
                }
            }
        }
    }
}
