using System;
using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Tests
{
    /// <summary>Checks prediction for delayed pose streams.</summary>
    public sealed class DelayedStreamPredictionTests : SpatialTestFixture
    {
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

                    // Assert
                    Assert.That(reorderedPacketAccepted, Is.False);
                    Assert.That(maximumRewind, Is.LessThanOrEqualTo(0.0001d));
                    Assert.That(maximumReferenceError, Is.LessThanOrEqualTo(0.0001f));
                    Assert.That(maximumTargetError, Is.LessThanOrEqualTo(0.001f));
                    Assert.That(movedWhileHeld, Is.True,
                        "Extrapolation must continue advancing between source observations in both smoothing configurations.");
                }
            }
        }

        /// <summary>
        /// After a clock reset, playback subtracts its delay from shared lead and counts packet receipt age once.
        /// </summary>
        [Test]
        public void TimestampedExtrapolation_BufferedLeadCountsReceiptAgeOnceAfterClockReset()
        {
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
            Assert.That(Quaternion.Angle(ProjectionTestValues.Source(_realm).Rotation,
                Quaternion.AngleAxis((float)(-180d * target), Vector3.forward)),
                Is.LessThan(0.25d + 180d * uncertainty),
                "Projected time " + runtime.ProjectedTime + "; expected " + minimumTarget + " to " + maximumTarget);
            Double3 expectedPacketPosition = origin.ToEarthCentered()
                + origin.ToEarthCenteredVector(new Double3(2d + 10d * (target - 0.2d), 2000, 0));
            Assert.That(
                Double3.Distance(expectedPacketPosition,
                    ProjectionTestValues.Local(_realm).ToSimulationPosition(targetSpatial.transform.position)),
                Is.LessThan(0.02d + 10d * uncertainty));
        }
    }
}
