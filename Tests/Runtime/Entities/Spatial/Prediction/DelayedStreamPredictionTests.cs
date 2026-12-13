using System;
using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Tests
{
    /// <summary>Checks prediction for delayed geographic pose streams.</summary>
    public sealed class DelayedStreamPredictionTests : SpatialTestFixture
    {
        private static readonly string[] ConstantLatencyBankMatchesCurrentTargetBearingObservations =
        {
            "UnassistedReferenceLags",
            "UnassistedBearingLags",
            "UnassistedPositionLags",
            "CorrectedReferenceMatches",
            "CorrectedBearingMatches",
            "CorrectedPositionMatches",
        };

        private static readonly string[] DelayedStreamPreservesMotionAndRelativePlacementObservations =
        {
            "RejectsReorderedPacket",
            "NoRewind",
            "ReferenceAtPresentationOrigin",
            "TargetUsesReferencePose",
            "AdvancesBetweenSamples",
        };

        /// <summary>
        /// All moving strategies apply shared forward time to a constant bank with uniform packet latency.
        /// </summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        /// <returns>An iterator that delivers delayed geographic attitudes at approximately 60 Hz.</returns>
        [UnityTest]
        public IEnumerator TimestampedExtrapolation_ConstantLatencyBankMatchesCurrentTargetBearing(
            [ValueSource(nameof(ConstantLatencyBankMatchesCurrentTargetBearingObservations))] string observation)
        {
            // Arrange
            IExtrapolationStrategy[] strategies =
            {
                new ConstantVelocityExtrapolation(), new ConstantAccelerationExtrapolation(),
                new SingerExtrapolation(),
                new CoordinatedTurnExtrapolation(),
                new SplineExtrapolation(),
                new ConstantTurnAccelerationExtrapolation(),
                new ConstantTurnClimbAccelerationExtrapolation()
            };
            var results = new (double[] Bearing, double[] Reference, double[] Position)[strategies.Length];
            for (int index = 0; index < strategies.Length; index++)
            {
                IExtrapolationStrategy strategy = strategies[index];
                // Both streams are delayed equally. No fresh witness is allowed to reveal the hidden latency.
                GeoPosition origin = new GeoPosition(52, 13, 1000);
                SimulatedTimeSource[] clocks = { new SimulatedTimeSource(), new SimulatedTimeSource() };
                Realm[] realms =
                {
                    CreateSynchronousRealm(clocks[0]),
                    CreateSynchronousRealm(clocks[1])
                };
                TestSource[] sources = { new TestSource(), new TestSource() };
                Spatial[] references = new Spatial[2];
                Spatial[] targets = new Spatial[2];
                Extrapolation[,] predictions = new Extrapolation[2, 2];

                double[] maximumBearingError = new double[2];
                double[] maximumReferenceError = new double[2];
                double[] maximumLinearError = new double[2];
                try
                {
                    for (int variant = 0; variant < realms.Length; variant++)
                    {
                        realms[variant].GetOrCreateAnchor("simulation", sources[variant]);
                        TestGhost reference = sources[variant].PublishEarthCenteredPosition(
                            "delayed ownship", origin.ToEarthCentered());
                        references[variant] = reference.GetRequired<Spatial>();
                        targets[variant] = sources[variant].Publish("moving target").gameObject.AddComponent<Spatial>();
                        predictions[variant, 0] = reference.gameObject.AddComponent<Extrapolation>();
                        predictions[variant, 1] = targets[variant].gameObject.AddComponent<Extrapolation>();
                        for (int channel = 0; channel < 2; channel++)
                        {
                            predictions[variant, channel].MaximumExtrapolation = 0.2f;
                            predictions[variant, channel].Strategy = strategy;
                        }
                        realms[variant].ReferenceFrame = new ReferenceFrame
                        {
                            Space = ReferenceSpace.Geographic,
                            Source = SpatialSetup.Source(realms[variant], reference.Key)
                        };
                        SpatialSetup.For(realms[variant]).Timing.PredictionTime = variant == 0 ? 0 : 0.1f;
                        SpatialSetup.For(realms[variant]).Timing.ClockReference = realms[variant].ReferenceFrame.Source;
                    }

                    double elapsed = 0.2d;

                    // Act. Deliver the same delayed stream with and without explicit lead.
                    for (int frame = 0; frame <= 30; frame++)
                    {
                        elapsed = 0.2d + frame * SimulationFrameSeconds;
                        double captured = elapsed - 0.1d;
                        Timestamp sampleTime = Timestamp.FromSeconds(1000d + captured);
                        for (int variant = 0; variant < realms.Length; variant++)
                        {
                            clocks[variant].ElapsedTime = elapsed;
                            references[variant].SetGeographicRotation(0, 0, 180d * captured, sampleTime);
                            predictions[variant, 0].GetComponent<Spatial>()
                                .SetBodyAngularVelocity(new Double3(Math.PI, 0, 0), sampleTime: sampleTime);
                            targets[variant].SetEarthCenteredPosition(origin.ToEarthCentered()
                                + origin.ToEarthCenteredVector(new Double3(500d + 20d * captured, 2000, 0)), sampleTime);
                            predictions[variant, 1].GetComponent<Spatial>()
                                .SetEarthCenteredVelocity(origin.ToEarthCenteredVector(new Double3(20, 0, 0)), sampleTime);
                            realms[variant].Update();
                            double bank = Math.PI * elapsed;
                            Vector3 expected = new Vector3((float)((500d + 20d * elapsed) * Math.Cos(bank)),
                                (float)((500d + 20d * elapsed) * Math.Sin(bank)), 2000);
                            Quaternion expectedRotation = Quaternion.AngleAxis((float)(-180d * elapsed), Vector3.forward);
                            Double3 expectedPosition = origin.ToEarthCentered()
                                + origin.ToEarthCenteredVector(new Double3(500d + 20d * elapsed, 2000, 0));
                            if (elapsed > 0.35d)
                            {
                                maximumBearingError[variant] = Math.Max(maximumBearingError[variant],
                                    Vector3.Angle(expected, targets[variant].transform.position));
                                maximumReferenceError[variant] = Math.Max(maximumReferenceError[variant],
                                    Quaternion.Angle(
                                        expectedRotation,
                                        ProjectionTestValues.Source(realms[variant]).Rotation));
                                maximumLinearError[variant] = Math.Max(maximumLinearError[variant],
                                    Double3.Distance(expectedPosition,
                                        ProjectionTestValues.Local(realms[variant])
                                            .ToSimulationPosition(targets[variant].transform.position)));
                            }
                        }
                        yield return new WaitForSecondsRealtime(1f / 60f);
                    }

                    // Keep the worst error for each strategy with and without lead.
                    TestContext.WriteLine(strategy.GetType().Name
                        + "; uniform 100 ms latency, 180 deg/s bank: ordinary/forward prediction bearing="
                        + maximumBearingError[0] + "/" + maximumBearingError[1] + " deg; reference="
                        + maximumReferenceError[0] + "/" + maximumReferenceError[1] + " deg; position="
                        + maximumLinearError[0] + "/" + maximumLinearError[1] + " m");
                    results[index] = (maximumBearingError, maximumReferenceError, maximumLinearError);
                }
                finally
                {
                    foreach (Realm realm in realms)
                    {
                        realm.Dispose();
                    }
                }
            }

            // Assert
            switch (observation)
            {
                case "UnassistedReferenceLags":
                    Assert.That(results.Select(result => result.Reference[0]), Is.All.GreaterThan(15d));
                    break;
                case "UnassistedBearingLags":
                    Assert.That(results.Select(result => result.Bearing[0]), Is.All.GreaterThan(3d));
                    break;
                case "UnassistedPositionLags":
                    Assert.That(results.Select(result => result.Position[0]), Is.All.GreaterThan(1.5d));
                    break;
                case "CorrectedReferenceMatches":
                    Assert.That(results.Select(result => result.Reference[1]), Is.All.LessThan(0.25d));
                    break;
                case "CorrectedBearingMatches":
                    Assert.That(results.Select(result => result.Bearing[1]), Is.All.LessThan(0.25d));
                    break;
                case "CorrectedPositionMatches":
                    Assert.That(results.Select(result => result.Position[1]), Is.All.LessThan(0.05d));
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(observation));
            }
        }

        /// <summary>
        /// Coherent timestamped motion stays continuous through delayed, held and reordered packets, with or without smoothing,
        /// while a followed origin preserves relative placement.
        /// </summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator TimestampedExtrapolation_DelayedStreamPreservesMotionAndRelativePlacement(
            [ValueSource(nameof(DelayedStreamPreservesMotionAndRelativePlacementObservations))] string observation)
        {
            // Arrange
            double[] delays = { 0.035, 0.015, 0.07, 0.025, 0.05, 0.02 };
            Double3 velocity = new Double3(8, 0, 0);
            var results = new (bool AcceptedReorderedPacket, double Rewind, float ReferenceError, float TargetError,
                bool MovedWhileHeld)[2];
            for (int variant = 0; variant < results.Length; variant++)
            {
                using (Realm realm = CreateSynchronousRealm())
                {
                    TestSource source = new TestSource();
                    realm.GetOrCreateAnchor("simulation", source);
                    TestGhost reference = source.Publish("reference");
                    TestGhost target = source.Publish("target");
                    Spatial referenceSpatial = reference.gameObject.AddComponent<Spatial>();
                    Spatial targetSpatial = target.gameObject.AddComponent<Spatial>();
                    Extrapolation referenceExtrapolation = reference.gameObject.AddComponent<Extrapolation>();
                    Extrapolation targetExtrapolation = target.gameObject.AddComponent<Extrapolation>();
                    referenceExtrapolation.MaximumExtrapolation = 0.5f;
                    targetExtrapolation.MaximumExtrapolation = 0.5f;
                    if (variant == 1)
                    {
                        reference.gameObject.AddComponent<Smoothing>().PositionHalfLife = 0.08f;
                        target.gameObject.AddComponent<Smoothing>().PositionHalfLife = 0.08f;
                    }

                    ReferenceFrame frame = new ReferenceFrame { Source = SpatialSetup.Source(realm, reference.Key) };
                    SpatialSetup.For(realm).Timing.ClockReference = frame.Source;
                    realm.ReferenceFrame = frame;
                    double started = Time.realtimeSinceStartupAsDouble;

                    void Deliver(double observedSeconds, Timestamp sampleTime)
                    {
                        double position = 1e9 + velocity.X * observedSeconds;
                        referenceSpatial.SetCartesianPosition(new Double3(position, 0, 0), sampleTime);
                        targetSpatial.SetCartesianPosition(new Double3(position + 20, 0, 0), sampleTime);
                        referenceExtrapolation.GetComponent<Spatial>().SetCartesianVelocity(velocity, sampleTime);
                        targetExtrapolation.GetComponent<Spatial>().SetCartesianVelocity(velocity, sampleTime);
                    }

                    Deliver(0, Timestamp.FromSeconds(0));
                    realm.Update();
                    double previousPosition = ProjectionTestValues.Source(realm, frame).Position.X;
                    Timestamp? previousSampleTime = referenceSpatial.PositionTime;
                    bool movedWhileHeld = false;
                    double maximumRewind = 0;
                    float maximumReferenceError = 0;
                    float maximumTargetError = 0;
                    bool reorderedPacketAccepted = false;

                    void ProjectPacket()
                    {
                        bool held = referenceSpatial.PositionTime.Equals(previousSampleTime);
                        realm.Update();
                        double position = ProjectionTestValues.Source(realm, frame).Position.X;
                        maximumRewind = Math.Max(maximumRewind, previousPosition - position);
                        maximumReferenceError = Mathf.Max(maximumReferenceError,
                            Vector3.Distance(reference.transform.position, frame.UnityPosition));
                        maximumTargetError = Mathf.Max(maximumTargetError,
                            Vector3.Distance(target.transform.position, new Vector3(20, 0, 0)));
                        movedWhileHeld |= held && position > previousPosition + 0.0001;
                        previousPosition = position;
                        previousSampleTime = referenceSpatial.PositionTime;
                    }

                    double reorderedSeconds = 0;
                    Timestamp reorderedTime = default;

                    // Act. Deliver held and reordered packets.
                    for (int packet = 0; packet < delays.Length; packet++)
                    {
                        // Record the observation time before adding delivery delay. Do not stamp it with a future time or
                        // arrival time.
                        double observedSeconds = Time.realtimeSinceStartupAsDouble - started;
                        Timestamp sampleTime = Timestamp.FromSeconds(observedSeconds);
                        double deliveryTime = Time.realtimeSinceStartupAsDouble + delays[packet];
                        do
                        {
                            yield return null;
                            ProjectPacket();
                        }
                        while (Time.realtimeSinceStartupAsDouble < deliveryTime);

                        if (packet == 0)
                        {
                            // Delay this original observation until newer packets have been accepted.
                            reorderedSeconds = observedSeconds;
                            reorderedTime = sampleTime;
                            continue;
                        }

                        Deliver(observedSeconds, sampleTime);
                        ProjectPacket();
                        if (packet == 2)
                        {
                            Deliver(reorderedSeconds, reorderedTime);

                            reorderedPacketAccepted = !referenceSpatial.PositionTime.Equals(sampleTime)
                                || !targetSpatial.PositionTime.Equals(sampleTime);
                            ProjectPacket();
                        }
                    }

                    results[variant] = (reorderedPacketAccepted, maximumRewind, maximumReferenceError, maximumTargetError,
                        movedWhileHeld);
                }
            }

            // Assert
            switch (observation)
            {
                case "RejectsReorderedPacket":
                    Assert.That(results.Select(result => result.AcceptedReorderedPacket), Is.All.False);
                    break;
                case "NoRewind":
                    Assert.That(results.Select(result => result.Rewind), Is.All.LessThanOrEqualTo(0.0001d));
                    break;
                case "ReferenceAtPresentationOrigin":
                    Assert.That(results.Select(result => result.ReferenceError), Is.All.LessThanOrEqualTo(0.0001f));
                    break;
                case "TargetUsesReferencePose":
                    Assert.That(results.Select(result => result.TargetError), Is.All.LessThanOrEqualTo(0.001f));
                    break;
                case "AdvancesBetweenSamples":
                    Assert.That(results.Select(result => result.MovedWhileHeld), Is.All.True);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(observation));
            }
        }

        /// <summary>
        /// After a clock reset, playback subtracts its delay from shared lead and counts packet receipt age once.
        /// </summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("ReferenceAttitudeCountsAgeOnce")]
        [TestCase("TargetPositionCountsAgeOnce")]
        public void TimestampedExtrapolation_BufferedLeadCountsReceiptAgeOnceAfterClockReset(string observation)
        {
            bool checkedObservation = false;

            // Arrange
            SimulatedTimeSource clock = ReplaceRealmWithSimulatedClock();
            GeoPosition origin = new GeoPosition(52, 13, 1000);
            TestGhost root = _source.PublishEarthCenteredPosition("reference", origin.ToEarthCentered());
            Spatial reference = root.GetRequired<Spatial>();
            Spatial targetSpatial = _source.Publish("target").gameObject.AddComponent<Spatial>();
            _realm.ReferenceFrame = new ReferenceFrame
            {
                Space = ReferenceSpace.Geographic,
                Source = SpatialSetup.Source(_realm, root.Key)
            };
            SpatialRuntime runtime = SpatialSetup.For(_realm);
            runtime.Timing.ClockReference = _realm.ReferenceFrame.Source;
            reference.gameObject.AddComponent<Extrapolation>().MaximumExtrapolation = 0.5f;
            targetSpatial.gameObject.AddComponent<Extrapolation>().MaximumExtrapolation = 0.5f;
            reference.SetGeographicRotation(0, 0, 0, new Timestamp(1000, 0));
            _realm.Update();

            // Act. Restart the stream and project a packet whose delivery time is independently known.
            runtime.ResetTime();
            Timestamp packetTime = new Timestamp(0, 200000000);
            runtime.Timing.PredictionTime = 0.25f;
            runtime.Timing.Playback = new SynchronousPlayback(0.05f);
            double packetReceivedBefore = clock.ElapsedTime;
            reference.SetGeographicRotation(0, 0, 36, packetTime);
            double packetReceivedAfter = clock.ElapsedTime;
            reference.SetBodyAngularVelocity(new Double3(Math.PI, 0, 0), sampleTime: packetTime);
            targetSpatial.SetEarthCenteredPosition(origin.ToEarthCentered()
                + origin.ToEarthCenteredVector(new Double3(2, 2000, 0)), packetTime);
            targetSpatial.SetEarthCenteredVelocity(origin.ToEarthCenteredVector(new Double3(10, 0, 0)), packetTime);

            clock.ElapsedTime += 0.01d;
            // Knowing that delivery is at SDK time 0.3 must not add that 0.1 seconds twice.
            _source.PublishEarthCenteredPosition("delivery clock", origin.ToEarthCentered()).GetRequired<Spatial>()
                .SetEarthCenteredPosition(origin.ToEarthCentered(), new Timestamp(0, 300000000));
            double packetBefore = clock.ElapsedTime;
            _realm.Update();
            double packetAfter = clock.ElapsedTime;

            // Assert. Bound receipt and projection with public clock reads. Measuring only
            // Update omits data-setting time and can reject correct clock progress.
            double minimumTarget = 0.4d + packetBefore - packetReceivedAfter;
            double maximumTarget = 0.4d + packetAfter - packetReceivedBefore;
            double target = (minimumTarget + maximumTarget) * 0.5d;
            double uncertainty = (maximumTarget - minimumTarget) * 0.5d;
            if (observation == "ReferenceAttitudeCountsAgeOnce")
            {
                checkedObservation = true;
                Assert.That(Quaternion.Angle(ProjectionTestValues.Source(_realm).Rotation,
                    Quaternion.AngleAxis((float)(-180d * target), Vector3.forward)),
                    Is.LessThan(0.25d + 180d * uncertainty),
                    "Projected time " + runtime.ProjectedTime + "; expected " + minimumTarget + " to " + maximumTarget);
            }
            Double3 expectedPacketPosition = origin.ToEarthCentered()
                + origin.ToEarthCenteredVector(new Double3(2d + 10d * (target - 0.2d), 2000, 0));
            if (observation == "TargetPositionCountsAgeOnce")
            {
                checkedObservation = true;
                Assert.That(
                    Double3.Distance(expectedPacketPosition,
                        ProjectionTestValues.Local(_realm).ToSimulationPosition(targetSpatial.transform.position)),
                    Is.LessThan(0.02d + 10d * uncertainty));
            }

            if (!checkedObservation)
            {
                throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }
    }
}
