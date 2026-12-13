using System;
using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Checks angular motion in body and world axes through independent rotation timestamps.</summary>
    public sealed class AngularVelocityPresentationTests : SpatialTestFixture
    {
        /// <summary>A timed body pitch rate predicts a Cartesian attitude.</summary>
        /// <param name="northEastDown">Whether to use north-east-down source axes.</param>
        [TestCase(false, TestName = "BodyAngularVelocity_PredictsCartesianUnityAttitude")]
        [TestCase(true, TestName = "BodyAngularVelocity_PredictsCartesianNorthEastDownAttitude")]
        public void BodyAngularVelocity_PredictsCartesianAttitude(bool northEastDown)
        {
            // Arrange
            TestGhost ghost = _source.Publish("angular input");
            Spatial spatial = ghost.gameObject.AddComponent<Spatial>();
            Extrapolation extrapolation = ghost.gameObject.AddComponent<Extrapolation>();
            extrapolation.MaximumExtrapolation = 0.2f;
            Spatial witness = _source.Publish("current angular clock").gameObject.AddComponent<Spatial>();
            Timestamp sampleTime = new Timestamp(2, 0);
            Quaternion attitude = Quaternion.Euler(15, 25, -20);
            SpatialSetup.For(_realm).ResetTime();
            ReferenceFrame frame = new ReferenceFrame
            {
                Coordinates = northEastDown ? CoordinateSystem.NorthEastDown : CoordinateSystem.Unity,
                Position = default(Double3)
            };
            _realm.ReferenceFrame = frame;

            // Act
            spatial.SetCartesianPosition(default(Double3), sampleTime);
            spatial.SetSourceRotation(ProjectionTestValues.Local(_realm, frame).ToSimulationRotation(attitude), sampleTime);
            spatial.SetBodyAngularVelocity(new Double3(0, Math.PI / 2, 0), sampleTime: sampleTime);
            witness.SetCartesianPosition(default(Double3), new Timestamp(3, 0));
            _realm.Update();

            // Assert
            AssertRotation(ghost.transform.rotation, attitude * Quaternion.AngleAxis(-18, Vector3.right));
        }

        /// <summary>A timed body roll rate predicts geographic and Earth-centered attitudes.</summary>
        /// <param name="earthCentered">Whether the source attitude uses Earth-centered axes.</param>
        [TestCase(false, TestName = "BodyAngularVelocity_PredictsGeographicAttitude")]
        [TestCase(true, TestName = "BodyAngularVelocity_PredictsEarthCenteredAttitude")]
        public void BodyAngularVelocity_PredictsGeographicOrEarthCenteredAttitude(bool earthCentered)
        {
            // Arrange
            TestGhost ghost = _source.Publish("angular input");
            Spatial spatial = ghost.gameObject.AddComponent<Spatial>();
            Extrapolation extrapolation = ghost.gameObject.AddComponent<Extrapolation>();
            extrapolation.MaximumExtrapolation = 0.2f;
            Spatial witness = _source.Publish("current angular clock").gameObject.AddComponent<Spatial>();
            Timestamp sampleTime = new Timestamp(2, 0);
            GeoPosition origin = new GeoPosition(52, 13, 40);
            Quaternion attitude = Quaternion.AngleAxis(25, Vector3.up)
                * Quaternion.AngleAxis(-15, Vector3.right) * Quaternion.AngleAxis(20, Vector3.forward);
            SpatialSetup.For(_realm).ResetTime();
            ReferenceFrame frame = new ReferenceFrame { Space = ReferenceSpace.Geographic, GeographicPosition = origin };
            _realm.ReferenceFrame = frame;

            // Act
            spatial.SetGeographicPosition(origin, sampleTime);
            if (earthCentered)
            {
                spatial.SetEarthCenteredRotation(
                    ProjectionTestValues.Local(_realm, frame).ToEarthCenteredRotation(attitude, CoordinateSystem.NorthEastDown),
                    sampleTime: sampleTime);
            }
            else
            {
                spatial.SetGeographicRotation(25, 15, -20, sampleTime);
            }

            spatial.SetBodyAngularVelocity(new Double3(Math.PI / 2, 0, 0), sampleTime: sampleTime);
            witness.SetGeographicPosition(origin, new Timestamp(3, 0));
            _realm.Update();

            // Assert
            AssertRotation(ghost.transform.rotation, attitude * Quaternion.AngleAxis(-18, Vector3.forward));
        }

        /// <summary>
        /// ENU world rates use their explicit tangent origin, act before a non-level attitude in every geographic rotation
        /// convention, and keep body/world samples separate across frame changes.
        /// </summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        /// <param name="space">The convention used to supply the observed attitude.</param>
        [TestCase(RotationSpace.Source, "PredictsWorldAttitude")]
        [TestCase(RotationSpace.Geographic, "PredictsWorldAttitude")]
        [TestCase(RotationSpace.EarthCentered, "PredictsWorldAttitude")]
        [TestCase(RotationSpace.Source, "RetainsEarthRate")]
        [TestCase(RotationSpace.Geographic, "RetainsEarthRate")]
        [TestCase(RotationSpace.EarthCentered, "RetainsEarthRate")]
        [TestCase(RotationSpace.Source, "ClearRateRestoresObservedAttitude")]
        [TestCase(RotationSpace.Geographic, "ClearRateRestoresObservedAttitude")]
        [TestCase(RotationSpace.EarthCentered, "ClearRateRestoresObservedAttitude")]
        public void WorldAngularVelocity_UsesEnuAndEcefBeforeTheAttitudeAcrossRotationConventions(
            RotationSpace space, string observation)
        {
            // Arrange
            TestGhost ghost = _source.Publish("world angular input");
            Spatial spatial = ghost.gameObject.AddComponent<Spatial>();
            Extrapolation extrapolation = ghost.gameObject.AddComponent<Extrapolation>();
            extrapolation.MaximumExtrapolation = 0.2f;
            Spatial witness = _source.Publish("world angular clock").gameObject.AddComponent<Spatial>();
            GeoPosition position = new GeoPosition(0, 0, 40);
            GeoPosition sdkOrigin = new GeoPosition(0, 90, 0);
            Double3 enuRate = new Double3(0.1, 0.2, 0.3);
            Double3 earthRate = new Double3(-0.1, 0.3, 0.2);
            Quaternion attitude = Quaternion.AngleAxis(70, Vector3.up)
                * Quaternion.AngleAxis(-35, Vector3.right) * Quaternion.AngleAxis(-40, Vector3.forward);
            // At (0, 0), ECEF angular rate (-0.1, 0.3, 0.2) becomes Unity rate (-0.3, 0.1, -0.2).
            Vector3 worldAxis = new Vector3(-0.3f, 0.1f, -0.2f);
            Quaternion displacement = Quaternion.AngleAxis(worldAxis.magnitude * 0.2f * Mathf.Rad2Deg, worldAxis);
            Quaternion expected = displacement * attitude;

            Timestamp sampleTime = new Timestamp(2, 0);
            SpatialSetup.For(_realm).ResetTime();
            ReferenceFrame frame = new ReferenceFrame
            {
                Space = ReferenceSpace.Geographic,
                Coordinates = CoordinateSystem.NorthEastDown,
                GeographicPosition = position
            };
            _realm.ReferenceFrame = frame;

            // Act. Send motion before pose to check that reading order does not tie motion to an old rotation.
            extrapolation.GetComponent<Spatial>().SetGeographicAngularVelocity(enuRate, sdkOrigin, sampleTime);
            spatial.SetGeographicPosition(position, sampleTime);
            if (space == RotationSpace.Source)
            {
                spatial.SetSourceRotation(
                    ProjectionTestValues.Local(_realm, frame).ToSimulationRotation(attitude), sampleTime);
            }
            else if (space == RotationSpace.Geographic)
            {
                spatial.SetGeographicRotation(70, 35, 40, sampleTime);
            }
            else
            {
                spatial.SetEarthCenteredRotation(
                    ProjectionTestValues.Local(_realm, frame)
                        .ToEarthCenteredRotation(attitude, CoordinateSystem.EastNorthUp),
                    CoordinateSystem.EastNorthUp, sampleTime);
            }

            witness.SetGeographicPosition(position, new Timestamp(3, 0));
            _realm.Update();

            // Submit a duplicate of the earlier timestamp with a different rate frame.
            spatial.SetBodyAngularVelocity(new Double3(100, 0, 0), sampleTime: sampleTime);
            _realm.Update();
            Double3 acceptedRate = spatial.AngularVelocity;
            Quaternion predictedWorld = ghost.transform.rotation;

            spatial.SetEarthCenteredAngularVelocity(earthRate, new Timestamp(2, 100000000));
            _realm.Update();

            // Switch to a body-frame rate newer than the pose.
            spatial.SetBodyAngularVelocity(new Double3(Math.PI / 2, 0, 0), sampleTime: new Timestamp(2, 200000000));
            _realm.Update();

            // Assert
            switch (observation)
            {
                case "PredictsWorldAttitude":
                    AssertRotation(predictedWorld, expected);
                    break;
                case "RetainsEarthRate":
                    Assert.That(Double3.Distance(acceptedRate, earthRate), Is.LessThan(1e-12));
                    break;
                case "ClearRateRestoresObservedAttitude":
                    Assert.That(Quaternion.Angle(ghost.transform.rotation, attitude), Is.LessThan(0.05f),
                        "A new body-only history must not interpolate with the former world-rate history.");
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>
        /// Angular samples use the rotation's own time, with missing or future rates falling back to attitude history.
        /// </summary>
        /// <param name="delay">The shared playback delay in seconds.</param>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase(0f, "AcceptsZeroRate")]
        [TestCase(0.1f, "AcceptsZeroRate")]
        [TestCase(0f, "UsesHistoricalRate")]
        [TestCase(0.1f, "UsesHistoricalRate")]
        [TestCase(0f, "EstimatesRateFromObservations")]
        [TestCase(0.1f, "EstimatesRateFromObservations")]
        [TestCase(0f, "FutureRateDoesNotOverrideEstimate")]
        [TestCase(0.1f, "FutureRateDoesNotOverrideEstimate")]
        [TestCase(0f, "ZeroRateHoldsAttitude")]
        [TestCase(0.1f, "ZeroRateHoldsAttitude")]
        public void BodyAngularVelocity_UsesOnlyRatesAvailableAtTheRotationTime(float delay, string observation)
        {
            // Arrange. Check live and delayed playback when rotation and angular rates have separate timestamps.
            TestGhost ghost = _source.Publish("angular ordering");
            Spatial spatial = ghost.gameObject.AddComponent<Spatial>();
            Extrapolation extrapolation = ghost.gameObject.AddComponent<Extrapolation>();
            extrapolation.MaximumExtrapolation = 0.05f;
            Spatial witness = _source.Publish("current angular clock").gameObject.AddComponent<Spatial>();
            SpatialSetup.For(_realm).Timing.Playback = new SynchronousPlayback(delay);
            Timestamp poseTime = new Timestamp(2, 0);
            Timestamp latestRate = new Timestamp(3, 0);
            spatial.SetCartesianPosition(default(Double3), poseTime);
            spatial.SetSourceRotation(Quaternion.identity, new Timestamp(1, 0));
            Quaternion rotation = Quaternion.AngleAxis(40, Vector3.forward);
            spatial.SetSourceRotation(rotation, poseTime);
            spatial.SetBodyAngularVelocity(new Double3(0, 0, Math.PI), sampleTime: new Timestamp(1, 0));
            spatial.SetBodyAngularVelocity(default(Double3), sampleTime: latestRate);
            spatial.SetBodyAngularVelocity(new Double3(100, 0, 0), sampleTime: poseTime);
            spatial.SetBodyAngularVelocity(new Double3(100, 0, 0), sampleTime: latestRate);
            witness.SetCartesianPosition(default(Double3), new Timestamp(4, 0));

            // Act. Project with historical, future-only and matching rates at the same pose.
            _realm.Update();
            Double3 acceptedRate = spatial.AngularVelocity;
            Quaternion historicalPrediction = ghost.transform.rotation;

            spatial.ClearAngularVelocity();
            _realm.Update();
            Quaternion estimated = ghost.transform.rotation;

            spatial.SetBodyAngularVelocity(default(Double3), sampleTime: new Timestamp(2, 10000000));
            _realm.Update();
            Quaternion futureOnly = ghost.transform.rotation;

            spatial.ClearAngularVelocity();
            spatial.SetBodyAngularVelocity(default(Double3), sampleTime: poseTime);
            _realm.Update();

            // Assert
            switch (observation)
            {
                case "AcceptsZeroRate":
                    Assert.That(acceptedRate, Is.EqualTo(default(Double3)));
                    break;
                case "UsesHistoricalRate":
                    AssertRotation(historicalPrediction, rotation * Quaternion.AngleAxis(4.5f, Vector3.up));
                    break;
                case "EstimatesRateFromObservations":
                    AssertRotation(estimated, Quaternion.AngleAxis(42, Vector3.forward));
                    break;
                case "FutureRateDoesNotOverrideEstimate":
                    AssertRotation(futureOnly, estimated);
                    break;
                case "ZeroRateHoldsAttitude":
                    AssertRotation(ghost.transform.rotation, rotation);
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>A finite rate restores prediction after an angular displacement overflows.</summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("HoldsWhenDisplacementUnusable")]
        [TestCase("RecoversUsingFreshDisplacement")]
        public void BodyAngularVelocity_RecoversFromUnusableDisplacement(string observation)
        {
            // Arrange
            TestGhost ghost = _source.Publish("unusable angular rate");
            Spatial spatial = ghost.gameObject.AddComponent<Spatial>();
            Extrapolation extrapolation = ghost.gameObject.AddComponent<Extrapolation>();
            extrapolation.MaximumExtrapolation = 2;
            Timestamp time = new Timestamp(0, 0);
            spatial.SetCartesianPosition(default(Double3), time);
            spatial.SetSourceRotation(Quaternion.identity, time);
            Spatial witness = _source.Publish("current angular clock").gameObject.AddComponent<Spatial>();
            witness.SetCartesianPosition(default(Double3), new Timestamp(4, 0));

            // Act. Project the overflowing rate, then replace it with a usable untimed rate.
            spatial.SetBodyAngularVelocity(new Double3(1e308, 1e308, 1e308));
            _realm.Update();
            Quaternion fallback = ghost.transform.rotation;
            extrapolation.MaximumExtrapolation = 0.05f;
            spatial.SetBodyAngularVelocity(new Double3(0, 0, Math.PI / 2));
            spatial.ResetPresentation();
            _realm.Update();

            // Assert
            switch (observation)
            {
                case "HoldsWhenDisplacementUnusable":
                    AssertRotation(fallback, Quaternion.identity);
                    break;
                case "RecoversUsingFreshDisplacement":
                    AssertRotation(ghost.transform.rotation, Quaternion.AngleAxis(4.5f, Vector3.up));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>Invalid input leaves the accepted angular rate intact.</summary>
        /// <param name="world">Whether to reject a nonfinite world rate or invalid body axes.</param>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase(false, "RejectsInvalidRate")]
        [TestCase(true, "RejectsInvalidRate")]
        [TestCase(false, "RetainsRate")]
        [TestCase(true, "RetainsRate")]
        public void AngularVelocity_RejectsInvalidInputWithoutReplacingTheRate(bool world, string observation)
        {
            // Arrange
            Spatial spatial = _source.Publish("invalid angular rate").gameObject.AddComponent<Spatial>();
            Double3 rate = new Double3(0, 1, 0);
            spatial.SetBodyAngularVelocity(rate, CoordinateSystem.Unity);
            TestDelegate change;
            Type failure;
            if (world)
            {
                GeoPosition origin = new GeoPosition(0, 90, 0);
                change = () => spatial.SetGeographicAngularVelocity(new Double3(double.NaN, 0, 0), origin);
                failure = typeof(ArgumentOutOfRangeException);
            }
            else
            {
                change = () => spatial.SetBodyAngularVelocity(rate, default(CoordinateSystem));
                failure = typeof(ArgumentException);
            }

            // Act and assert
            Exception rejectedInput = CaptureException(change);
            switch (observation)
            {
                case "RejectsInvalidRate":
                    Assert.That(rejectedInput, Is.TypeOf(failure));
                    break;
                case "RetainsRate":
                    Assert.That(spatial.AngularVelocity, Is.EqualTo(rate));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }
    }
}
