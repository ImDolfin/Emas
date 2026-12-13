using System;
using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Tests
{
    /// <summary>Checks target placement during fast bank changes of a followed reference.</summary>
    public sealed class HighRateReferencePredictionTests : SpatialTestFixture
    {
        private static readonly Double3[] BodyRates =
        {
            new Double3(0, Math.PI, 0),
            new Double3(4d * Math.PI, 0, 0),
            new Double3(2d * Math.PI, Math.PI, 0.5d * Math.PI)
        };

        private static readonly IExtrapolationStrategy[] Strategies =
        {
            new ConstantVelocityExtrapolation(), new ConstantAccelerationExtrapolation(),
            new SingerExtrapolation(),
            new CoordinatedTurnExtrapolation(),
            new SplineExtrapolation(),
            new ConstantTurnAccelerationExtrapolation()
        };

        private static readonly string[] HighRateChecks =
        {
            "ObservedPoseAlwaysAvailable",
            "FreshPacketsPreserveBearing",
            "DelayedPacketsPreserveBearing",
            "EstimatedRatesPreserveFreshBearing",
            "EstimatedRatesPreserveDelayedBearing",
            "ReversedRateControlShowsError",
            "UnassistedControlShowsError",
            "FollowedReferencePredictsAttitude",
            "StationaryTargetPoseStaysFixed",
            "ErrorGrowsWithDistance",
        };

        /// <summary>
        /// Rapid pitch, roll and combined maneuvers preserve near, far and off-axis target bearings with fresh or delayed
        /// packets; disabled prediction and reversed rates expose reference-angle errors.
        /// </summary>
        /// <param name="strategy">The strategy under test.</param>
        /// <param name="bodyRate">The applied body-axis rates in radians per second.</param>
        /// <param name="check">The behavior to verify.</param>
        /// <returns>
        /// An iterator that compares three-dimensional motion strategies during continuous high-rate flight with changing
        /// vertical speed.
        /// </returns>
        [UnityTest]
        public IEnumerator TimestampedExtrapolation_HighRateReferenceMatchesIndependentTargetBearing(
            [ValueSource(nameof(Strategies))] IExtrapolationStrategy strategy,
            [ValueSource(nameof(BodyRates))] Double3 bodyRate,
            [ValueSource(nameof(HighRateChecks))] string check)
        {
            // Act and assert
            yield return AssertHighRateReference(strategy, bodyRate, check);
        }

        /// <summary>
        /// Compares supplied and estimated high-rate flight with reversed-rate and disabled-prediction controls across target
        /// offsets.
        /// </summary>
        /// <param name="strategy">The immutable prediction model shared by the isolated Realms.</param>
        /// <param name="bodyRate">Constant forward/right/down body rates in radians per second.</param>
        /// <param name="check">The behavior to verify.</param>
        /// <returns>An iterator that observes fresh packets followed by packets delayed by 35 milliseconds.</returns>
        private IEnumerator AssertHighRateReference(IExtrapolationStrategy strategy, Double3 bodyRate, string check)
        {
            bool checkedObservation = false;

            // Arrange
            // Isolate supplied rates, reversed rates, disabled prediction and estimated rates with identical observations.
            Realm[] realms =
            {
                CreateSynchronousRealm(), CreateSynchronousRealm(), CreateSynchronousRealm(), CreateSynchronousRealm()
            };
            Spatial[] references = new Spatial[realms.Length];
            Extrapolation[] extrapolations = new Extrapolation[realms.Length];
            Spatial[] clocks = new Spatial[realms.Length];
            Vector3[] worldTargets =
            {
                new Vector3(1000, 700, 1000),
                new Vector3(3000, 700, 1000),
                new Vector3(30000, 7000, 10000),
                new Vector3(-3000, 700, 1000),
                new Vector3(0, 0, 1000)
            };
            TestGhost[,] targets = new TestGhost[realms.Length, worldTargets.Length];
            // Calculate a path with constant body rotation rates and the expected target direction without using Emas.
            Vector3 angular = new Vector3((float)-bodyRate.Y, (float)bodyRate.Z, (float)-bodyRate.X);
            double radiansPerSecond = angular.magnitude;
            Vector3 axis = angular.normalized;
            Vector3 initialVelocity = new Vector3(0, 0, 343);
            Double3 reversed = bodyRate.Y != 0
                ? new Double3(bodyRate.X, -bodyRate.Y, bodyRate.Z)
                : new Double3(-bodyRate.X, bodyRate.Y, bodyRate.Z);
            CoordinateSystem axes = CoordinateSystem.NorthEastDown;
            ReferenceFrame conversion = new ReferenceFrame
            {
                Coordinates = axes,
                Position = default(Double3),
                FollowRotation = false
            };
            double[,] maximumErrors = new double[realms.Length, 2];
            double[,] maximumExcess = new double[realms.Length, 2];
            double maximumReferenceLead = 0;
            double maximumTargetPoseDifference = 0;
            bool missingObservedPose = false;
            double maximumWrongRateNearError = 0;
            double maximumWrongRateFarError = 0;
            try
            {
                // Measure supplied rates without Smoothing, and retain default motion-assisted filtering coverage with estimated
                // rates.
                for (int variant = 0; variant < realms.Length; variant++)
                {
                    TestSource source = new TestSource();
                    realms[variant].GetOrCreateAnchor("simulation", source);
                    TestGhost reference = source.Publish("rapid ownship");
                    references[variant] = reference.gameObject.AddComponent<Spatial>();
                    extrapolations[variant] = reference.gameObject.AddComponent<Extrapolation>();
                    extrapolations[variant].Strategy = strategy;
                    extrapolations[variant].enabled = variant != 2;
                    if (variant == 3)
                    {
                        reference.gameObject.AddComponent<Smoothing>();
                    }
                    realms[variant].ReferenceFrame = new ReferenceFrame
                    {
                        Coordinates = axes,
                        Source = SpatialSetup.Source(realms[variant], reference.Key)
                    };
                    for (int target = 0; target < worldTargets.Length; target++)
                    {
                        Vector3 point = worldTargets[target];
                        targets[variant, target] = source.Publish("stationary target " + target);
                        targets[variant, target].gameObject.AddComponent<Spatial>().SetCartesianPosition(
                            new Double3(point.z, point.x, -point.y));
                    }
                    clocks[variant] = source.Publish("current source clock").gameObject.AddComponent<Spatial>();
                    // This newer witness establishes common time without moving the followed reference frame.
                    SpatialSetup.For(realms[variant]).Timing.ClockReference =
                        SpatialSetup.Source(realms[variant], clocks[variant].GetComponent<Ghost>().Key);
                }

                double started = Time.realtimeSinceStartupAsDouble - 0.1d;
                double elapsed;

                // Act. Deliver fresh packets first, then delayed packets.
                do
                {
                    elapsed = Time.realtimeSinceStartupAsDouble - started;
                    // Fresh packets check velocity at the start of prediction. Delayed packets expose wrong signs over a known
                    // delay.
                    int phase = elapsed < 0.55d ? 0 : 1;
                    double observed = elapsed - (phase == 0 ? 0 : 0.035d);
                    double angle = radiansPerSecond * observed;
                    Vector3 position = initialVelocity * (float)observed
                        + Vector3.Cross(axis, initialVelocity) * (float)((1d - Math.Cos(angle)) / radiansPerSecond)
                        + Vector3.Cross(axis, Vector3.Cross(axis, initialVelocity))
                            * (float)(observed - Math.Sin(angle) / radiansPerSecond);
                    Vector3 velocity = RotateTrajectory(initialVelocity, axis, angle);
                    Vector3 acceleration = Vector3.Cross(angular, velocity);
                    // Send the flight in north/east/down source axes with forward/right/down body rates.
                    Quaternion rotation = ProjectionTestValues.Manual(
                        conversion).ToSimulationRotation(Quaternion.AngleAxis((float)(angle * Mathf.Rad2Deg), axis));
                    Timestamp sampleTime = Timestamp.FromSeconds(1000d + observed);
                    for (int variant = 0; variant < realms.Length; variant++)
                    {
                        references[variant].SetCartesianPosition(new Double3(position.z, position.x, -position.y), sampleTime);
                        references[variant].SetSourceRotation(rotation, sampleTime);
                        extrapolations[variant].GetComponent<Spatial>()
                            .SetCartesianVelocity(new Double3(velocity.z, velocity.x, -velocity.y), sampleTime);
                        extrapolations[variant].GetComponent<Spatial>()
                            .SetCartesianAcceleration(new Double3(acceleration.z, acceleration.x, -acceleration.y), sampleTime);
                        if (variant != 3)
                        {
                            extrapolations[variant].GetComponent<Spatial>()
                                .SetBodyAngularVelocity(variant == 1 ? reversed : bodyRate, sampleTime: sampleTime);
                        }
                        double before = Time.realtimeSinceStartupAsDouble;
                        // A current timestamp from another root fixes the observation age at 35 ms,
                        // without needing to know the total delivery delay estimated by the runtime clock.
                        clocks[variant].SetCartesianPosition(default(Double3), Timestamp.FromSeconds(1000d + before - started));
                        realms[variant].Update();
                        double after = Time.realtimeSinceStartupAsDouble;
                        double now = (before + after) * 0.5d - started;
                        // Calculate the expected pose at the measured display time, not the older packet time.
                        double currentAngle = radiansPerSecond * now;
                        Vector3 currentPosition = initialVelocity * (float)now
                            + Vector3.Cross(axis, initialVelocity) * (float)((1d - Math.Cos(currentAngle)) / radiansPerSecond)
                            + Vector3.Cross(axis, Vector3.Cross(axis, initialVelocity))
                                * (float)(now - Math.Sin(currentAngle) / radiansPerSecond);
                        for (int target = 0; target < worldTargets.Length; target++)
                        {
                            Vector3 expected = RotateTrajectory(worldTargets[target] - currentPosition, axis, -currentAngle);
                            TestGhost targetGhost = targets[variant, target];
                            double error = Vector3.Angle(expected, targetGhost.transform.position);
                            // Estimated rates need a second attitude first. Let the coordinated-turn
                            // packet correction settle after that initial rate becomes available.
                            double warmup = variant == 3 ? 0.4d : 0.25d;
                            if ((phase == 0 && elapsed > warmup) || elapsed > 0.7d)
                            {
                                maximumErrors[variant, phase] = Math.Max(maximumErrors[variant, phase], error);
                                // Allow for rotation during the measured update, which matters at high roll rates.
                                maximumExcess[variant, phase] = Math.Max(maximumExcess[variant, phase],
                                    error - radiansPerSecond * Mathf.Rad2Deg * (after - before));
                                if (variant == 1 && phase == 1)
                                {
                                    double displacement = Vector3.Distance(expected, targetGhost.transform.position);
                                    if (target == 1)
                                    {
                                        maximumWrongRateNearError = Math.Max(maximumWrongRateNearError, displacement);
                                    }
                                    else if (target == 2)
                                    {
                                        maximumWrongRateFarError = Math.Max(maximumWrongRateFarError, displacement);
                                    }
                                }
                            }

                            // Target diagnostics share the presented reference and cannot expose its angle error.
                            missingObservedPose |=
                                !targetGhost.GetRequired<Spatial>().TryGetObservedUnityPose(out Pose observedPose);
                            maximumTargetPoseDifference = Math.Max(maximumTargetPoseDifference,
                                Vector3.Distance(observedPose.position, targetGhost.transform.position));
                        }

                        if (variant == 0 && phase == 1)
                        {
                            missingObservedPose |=
                                !references[variant].TryGetObservedUnityPose(out Pose observedReference);
                            maximumReferenceLead = Math.Max(maximumReferenceLead,
                                Quaternion.Angle(observedReference.rotation, references[variant].transform.rotation));
                        }
                    }

                    // Bound capture frequency independently of the headless runner's rendering speed.
                    yield return new WaitForSecondsRealtime(1f / 120f);
                }
                while (elapsed < 1d);

                // Assert. Report the controls as well as correct tracking so a sign error is easy to identify.
                switch (check)
                {
                    case "ObservedPoseAlwaysAvailable":
                        checkedObservation = true;
                        Assert.That(missingObservedPose, Is.False);
                        break;
                }
                TestContext.WriteLine(strategy.GetType().Name + "; FRD rad/s=" + bodyRate
                    + "; correct bearing error fresh/delayed=" + maximumErrors[0, 0] + "/" + maximumErrors[0, 1]
                    + "; reversed sign=" + maximumErrors[1, 0] + "/" + maximumErrors[1, 1]
                    + "; disabled=" + maximumErrors[2, 0] + "/" + maximumErrors[2, 1]
                    + "; estimated=" + maximumErrors[3, 0] + "/" + maximumErrors[3, 1] + " deg"
                    + "; reference lead="
                        + maximumReferenceLead + " deg; target observed/presented gap=" + maximumTargetPoseDifference
                    + "; reversed-rate near/far displacement=" + maximumWrongRateNearError + "/" + maximumWrongRateFarError);
                switch (check)
                {
                    case "FreshPacketsPreserveBearing":
                        checkedObservation = true;
                        Assert.That(
                            maximumExcess[0,
                            0],
                            Is.LessThan(0.25d),
                            "Fresh-packet high-rate bearing must match independent flight geometry.");
                        break;
                    case "DelayedPacketsPreserveBearing":
                        checkedObservation = true;
                        Assert.That(
                            maximumExcess[0,
                            1],
                            Is.LessThan(0.25d),
                            "Delayed-packet high-rate bearing must match independent flight geometry.");
                        break;
                    case "EstimatedRatesPreserveFreshBearing":
                        checkedObservation = true;
                        Assert.That(
                            maximumExcess[3, 0], Is.LessThan(0.25d),
                            "Estimated rates must preserve fresh-packet high-rate bearings.");
                        break;
                    case "EstimatedRatesPreserveDelayedBearing":
                        checkedObservation = true;
                        Assert.That(
                            maximumExcess[3, 1], Is.LessThan(0.25d),
                            "Estimated rates must preserve delayed-packet high-rate bearings.");
                        break;
                    case "ReversedRateControlShowsError":
                        checkedObservation = true;
                        Assert.That(
                            maximumErrors[1,
                            1],
                            Is.GreaterThan(2d),
                            "A reversed pitch/roll sign must reproduce a visible maneuver offset.");
                        break;
                    case "UnassistedControlShowsError":
                        checkedObservation = true;
                        Assert.That(
                            maximumErrors[2, 1], Is.GreaterThan(2d),
                            "Disabling extrapolation must expose the known observation delay.");
                        break;
                    case "FollowedReferencePredictsAttitude":
                        checkedObservation = true;
                        Assert.That(
                            maximumReferenceLead, Is.GreaterThan(2d),
                            "The followed reference must actually extrapolate its attitude.");
                        break;
                    case "StationaryTargetPoseStaysFixed":
                        checkedObservation = true;
                        Assert.That(
                            maximumTargetPoseDifference,
                            Is.LessThan(0.001d),
                            "A stationary target's comparison excludes reference prediction.");
                        break;
                    case "ErrorGrowsWithDistance":
                        checkedObservation = true;
                        Assert.That(maximumWrongRateFarError, Is.GreaterThan(maximumWrongRateNearError * 8d),
                            "Reference-angle errors must grow with target distance.");
                        break;
                }
            }
            finally
            {
                foreach (Realm realm in realms)
                {
                    realm.Dispose();
                }
            }

            if (!checkedObservation)
            {
                throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
            }
        }

        /// <summary>Rotates the independent flight trajectory with Rodrigues' vector formula.</summary>
        /// <param name="vector">The world or body vector to rotate.</param>
        /// <param name="axis">The unit rotation axis.</param>
        /// <param name="angle">The signed angle in radians.</param>
        /// <returns>The rotated vector without using Emas presentation state.</returns>
        private static Vector3 RotateTrajectory(Vector3 vector, Vector3 axis, double angle)
        {
            return vector * (float)Math.Cos(angle) + Vector3.Cross(axis, vector) * (float)Math.Sin(angle)
                + axis * (Vector3.Dot(axis, vector) * (float)(1d - Math.Cos(angle)));
        }
    }
}
