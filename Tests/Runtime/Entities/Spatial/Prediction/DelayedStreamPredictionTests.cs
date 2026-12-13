using System;
using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Tests
{
    /// <summary>Checks prediction for delayed geographic pose streams.</summary>
    public sealed class DelayedStreamPredictionTests : SpatialTestFixture
    {
        /// <summary>
        /// All moving strategies apply requested forward time during a constant bank with uniform packet latency, count known
        /// age once, and respect buffering, caps and disabling.
        /// </summary>
        /// <returns>An iterator that delivers delayed geographic attitudes at approximately 60 Hz.</returns>
        [UnityTest]
        public IEnumerator TimestampedExtrapolation_ConstantLatencyBankMatchesCurrentTargetBearing()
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
            foreach (IExtrapolationStrategy strategy in strategies)
            {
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

                    // Assert
                    TestContext.WriteLine(strategy.GetType().Name
                        + "; uniform 100 ms latency, 180 deg/s bank: ordinary/forward prediction bearing="
                        + maximumBearingError[0] + "/" + maximumBearingError[1] + " deg; reference="
                        + maximumReferenceError[0] + "/" + maximumReferenceError[1] + " deg; position="
                        + maximumLinearError[0] + "/" + maximumLinearError[1] + " m");
                    Assert.That(maximumReferenceError[0], Is.GreaterThan(15d));
                    Assert.That(maximumBearingError[0], Is.GreaterThan(3d));
                    Assert.That(maximumLinearError[0], Is.GreaterThan(1.5d));
                    Assert.That(maximumReferenceError[1], Is.LessThan(0.25d));
                    Assert.That(maximumBearingError[1], Is.LessThan(0.25d));
                    Assert.That(maximumLinearError[1], Is.LessThan(0.05d));

                    // Act and assert. Check buffered playback, prediction caps, and clock reset.
                    AssertBufferedAndCappedPrediction(
                        realms[1], references[1], targets[1], predictions[1, 0], predictions[1, 1], elapsed);
                    AssertLeadAfterClockReset(realms[1], clocks[1], sources[1], origin,
                        references[1], targets[1], predictions[1, 0], predictions[1, 1]);
                }
                finally
                {
                    foreach (Realm realm in realms)
                    {
                        realm.Dispose();
                    }
                }
            }
        }

        /// <summary>
        /// Coherent timestamped motion stays continuous through delayed, held and reordered packets, with or without smoothing,
        /// while a followed origin preserves relative placement.
        /// </summary>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator TimestampedExtrapolation_DelayedStreamPreservesMotionAndRelativePlacement()
        {
            // Arrange
            double[] delays = { 0.035, 0.015, 0.07, 0.025, 0.05, 0.02 };
            Double3 velocity = new Double3(8, 0, 0);
            for (int variant = 0; variant < 2; variant++)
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

                    void UpdateAndAssert()
                    {
                        bool held = referenceSpatial.PositionTime.Equals(previousSampleTime);

                        // Act
                        realm.Update();

                        // Assert
                        Assert.That(
                            ProjectionTestValues.Source(realm, frame).Position.X,
                            Is.GreaterThanOrEqualTo(previousPosition - 0.0001),
                            "Coherent forward motion must not rewind when a delayed packet arrives (smoothing variant "
                                + variant + ").");
                        AssertPosition(reference.transform.position, frame.UnityPosition);
                        AssertPosition(target.transform.position, new Vector3(20, 0, 0), 0.001f);
                        movedWhileHeld |= held
                            && ProjectionTestValues.Source(realm, frame).Position.X > previousPosition + 0.0001;
                        previousPosition = ProjectionTestValues.Source(realm, frame).Position.X;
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
                            UpdateAndAssert();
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
                        UpdateAndAssert();
                        if (packet == 2)
                        {
                            Deliver(reorderedSeconds, reorderedTime);

                            // Assert. Confirm the late packet cannot replace newer observations.
                            Assert.That(referenceSpatial.PositionTime, Is.EqualTo(sampleTime));
                            Assert.That(targetSpatial.PositionTime, Is.EqualTo(sampleTime));
                            UpdateAndAssert();
                        }
                    }

                    // Assert
                    Assert.That(movedWhileHeld, Is.True,
                        "Extrapolation must continue advancing between source observations in both smoothing configurations.");
                }
            }
        }

        private static void AssertBufferedAndCappedPrediction(
            Realm realm, Spatial reference, Spatial target,
            Extrapolation referencePrediction, Extrapolation targetPrediction, double elapsed)
        {
            // Act. A playback delay consumes lead first. The remaining 100 ms still compensates this stream.
            SpatialSetup.For(realm).Timing.PredictionTime = 0.15f;
            SpatialSetup.For(realm).Timing.Playback = new SynchronousPlayback(0.05f);
            reference.ResetPresentation();
            target.ResetPresentation();
            realm.Update();
            Quaternion current = Quaternion.AngleAxis(
                (float)(-180d * elapsed), Vector3.forward);

            // Assert
            Assert.That(Quaternion.Angle(current, ProjectionTestValues.Source(realm).Rotation),
                Is.LessThan(0.25d));

            // Act. Compensation must respect the horizon and stop entirely when its trait is disabled.
            referencePrediction.MaximumExtrapolation = 0.04f;
            targetPrediction.MaximumExtrapolation = 0.04f;
            reference.ResetPresentation();
            target.ResetPresentation();
            realm.Update();

            // Assert
            Assert.That(
                Quaternion.Angle(reference.Rotation, ProjectionTestValues.Source(realm).Rotation),
                Is.EqualTo(7.2d).Within(0.05d));
            Assert.That(
                Double3.Distance(target.Position,
                    ProjectionTestValues.Local(realm).ToSimulationPosition(target.transform.position)),
                Is.EqualTo(0.8d).Within(0.01d));

            // Act. Restore immediate playback and disable prediction.
            SpatialSetup.For(realm).Timing.Playback = new SynchronousPlayback(0);
            referencePrediction.enabled = false;
            targetPrediction.enabled = false;
            reference.ResetPresentation();
            target.ResetPresentation();
            realm.Update();

            // Assert
            AssertRotation(ProjectionTestValues.Source(realm).Rotation, reference.Rotation);
            Assert.That(Double3.Distance(target.Position,
                ProjectionTestValues.Local(
                    realm).ToSimulationPosition(target.transform.position)), Is.LessThan(0.01d));
        }

        private static void AssertLeadAfterClockReset(
            Realm realm, SimulatedTimeSource clock, TestSource source, GeoPosition origin,
            Spatial reference, Spatial targetSpatial, Extrapolation referencePrediction, Extrapolation targetPrediction)
        {
            // Arrange. A packet at SDK time 0.2 with 0.2 seconds of forward prediction targets time 0.4.
            SpatialSetup.For(realm).ResetTime();
            Timestamp packetTime = new Timestamp(0, 200000000);
            referencePrediction.enabled = true;
            targetPrediction.enabled = true;
            referencePrediction.MaximumExtrapolation = 0.5f;
            targetPrediction.MaximumExtrapolation = 0.5f;
            SpatialSetup.For(realm).Timing.PredictionTime = 0.2f;
            double packetReceivedBefore = clock.ElapsedTime;
            reference.SetGeographicRotation(0, 0, 36, packetTime);
            double packetReceivedAfter = clock.ElapsedTime;
            referencePrediction.GetComponent<Spatial>()
                .SetBodyAngularVelocity(new Double3(Math.PI, 0, 0), sampleTime: packetTime);
            targetSpatial.SetEarthCenteredPosition(origin.ToEarthCentered()
                + origin.ToEarthCenteredVector(new Double3(2, 2000, 0)), packetTime);
            targetPrediction.GetComponent<Spatial>()
                .SetEarthCenteredVelocity(origin.ToEarthCenteredVector(new Double3(10, 0, 0)), packetTime);

            // Act. Let time pass after receipt. Prediction must include that elapsed
            // time as well as the requested interval, even before Update starts.
            clock.ElapsedTime += 0.01d;
            // Knowing that delivery is at SDK time 0.3 must not add that 0.1 seconds twice.
            source.PublishEarthCenteredPosition("delivery clock", origin.ToEarthCentered()).GetRequired<Spatial>()
                .SetEarthCenteredPosition(origin.ToEarthCentered(), new Timestamp(0, 300000000));
            double packetBefore = clock.ElapsedTime;
            realm.Update();
            double packetAfter = clock.ElapsedTime;

            // Assert. Bound receipt and projection with public clock reads. Measuring only
            // Update omits data-setting time and can reject correct clock progress.
            double minimumTarget = 0.4d + packetBefore - packetReceivedAfter;
            double maximumTarget = 0.4d + packetAfter - packetReceivedBefore;
            double target = (minimumTarget + maximumTarget) * 0.5d;
            double uncertainty = (maximumTarget - minimumTarget) * 0.5d;
            Assert.That(Quaternion.Angle(ProjectionTestValues.Source(realm).Rotation,
                Quaternion.AngleAxis((float)(-180d * target), Vector3.forward)),
                Is.LessThan(0.25d + 180d * uncertainty),
                referencePrediction.Strategy.GetType().Name + "; projected=" + SpatialSetup.For(realm).ProjectedTime
                + "; expected=" + minimumTarget + " to " + maximumTarget);
            Double3 expectedPacketPosition = origin.ToEarthCentered()
                + origin.ToEarthCenteredVector(new Double3(2d + 10d * (target - 0.2d), 2000, 0));
            Assert.That(
                Double3.Distance(expectedPacketPosition,
                    ProjectionTestValues.Local(realm).ToSimulationPosition(targetSpatial.transform.position)),
                Is.LessThan(0.02d + 10d * uncertainty));
        }
    }
}
