using System;
using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Checks angular motion in body and world axes through independent rotation timestamps.</summary>
    public sealed class AngularVelocityPresentationTests : SpatialTestFixture
    {
        /// <summary>
        /// One timed attitude and supplied aircraft body rates predict pitch and roll with the same horizon in Cartesian,
        /// geographic and body-to-ECEF rotation conventions.
        /// </summary>
        [Test]
        public void BodyAngularVelocity_PredictsSingleAttitudesAcrossRotationConventions()
        {
            // Arrange
            // One rotation and body pitch rate must give the same predicted rotation with either Cartesian axis setting.
            TestGhost ghost = _source.Publish("angular input");
            Spatial spatial = ghost.gameObject.AddComponent<Spatial>();
            Extrapolation extrapolation = ghost.gameObject.AddComponent<Extrapolation>();
            extrapolation.MaximumExtrapolation = 0.2f;
            Spatial witness = _source.Publish("current angular clock").gameObject.AddComponent<Spatial>();
            Timestamp sampleTime = new Timestamp(2, 0);
            Quaternion attitude = Quaternion.Euler(15, 25, -20);
            var predictions = new (Quaternion Actual, Quaternion Expected)[4];
            int prediction = 0;

            // Act. Project the same body-rate contract through each source attitude convention.
            foreach (CoordinateSystem coordinates in new[] { CoordinateSystem.Unity, CoordinateSystem.NorthEastDown })
            {
                SpatialSetup.For(_realm).ResetTime();
                ReferenceFrame frame = new ReferenceFrame { Coordinates = coordinates, Position = default(Double3) };
                _realm.ReferenceFrame = frame;
                spatial.SetCartesianPosition(default(Double3), sampleTime);
                spatial.SetSourceRotation(ProjectionTestValues.Local(_realm, frame).ToSimulationRotation(attitude), sampleTime);
                extrapolation.GetComponent<Spatial>()
                    .SetBodyAngularVelocity(new Double3(0, Math.PI / 2, 0), sampleTime: sampleTime);
                witness.SetCartesianPosition(default(Double3), new Timestamp(3, 0));

                _realm.Update();
                predictions[prediction++] = (ghost.transform.rotation, attitude * Quaternion.AngleAxis(-18, Vector3.right));
            }

            // The same body roll applies to both geographic and ECEF rotations.
            GeoPosition origin = new GeoPosition(52, 13, 40);
            Quaternion geographicAttitude = Quaternion.AngleAxis(25, Vector3.up)
                * Quaternion.AngleAxis(-15, Vector3.right) * Quaternion.AngleAxis(20, Vector3.forward);
            foreach (bool earthCentered in new[] { false, true })
            {
                SpatialSetup.For(_realm).ResetTime();
                ReferenceFrame frame = new ReferenceFrame { Space = ReferenceSpace.Geographic, GeographicPosition = origin };
                _realm.ReferenceFrame = frame;
                spatial.SetGeographicPosition(origin, sampleTime);
                if (earthCentered)
                {
                    spatial.SetEarthCenteredRotation(
                        ProjectionTestValues.Local(_realm, frame)
                            .ToEarthCenteredRotation(geographicAttitude, CoordinateSystem.NorthEastDown),
                        sampleTime: sampleTime);
                }
                else
                {
                    spatial.SetGeographicRotation(25, 15, -20, sampleTime);
                }

                extrapolation.GetComponent<Spatial>()
                    .SetBodyAngularVelocity(new Double3(Math.PI / 2, 0, 0), sampleTime: sampleTime);
                witness.SetGeographicPosition(origin, new Timestamp(3, 0));

                _realm.Update();
                predictions[prediction++] =
                    (ghost.transform.rotation, geographicAttitude * Quaternion.AngleAxis(-18, Vector3.forward));
            }

            // Assert
            foreach (var result in predictions)
            {
                AssertRotation(result.Actual, result.Expected);
            }
        }

        /// <summary>
        /// ENU world rates use their explicit tangent origin, act before a non-level attitude in every geographic rotation
        /// convention, and keep body/world samples separate across frame changes.
        /// </summary>
        [Test]
        public void WorldAngularVelocity_UsesEnuAndEcefBeforeTheAttitudeAcrossRotationConventions()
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
            foreach (
                RotationSpace space in new[] { RotationSpace.Source, RotationSpace.Geographic, RotationSpace.EarthCentered })
            {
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
                AssertRotation(predictedWorld, expected);
                Assert.That(Double3.Distance(acceptedRate, earthRate), Is.LessThan(1e-12));
                Assert.That(Quaternion.Angle(ghost.transform.rotation, attitude), Is.LessThan(0.05f),
                    "A new body-only history must not interpolate with the former world-rate history.");
            }
        }

        /// <summary>
        /// Angular samples use the rotation's own time, with missing or future rates falling back to attitude history.
        /// </summary>
        /// <param name="delay">The shared playback delay in seconds.</param>
        [TestCase(0f)]
        [TestCase(0.1f)]
        public void BodyAngularVelocity_UsesOnlyRatesAvailableAtTheRotationTime(float delay)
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
            Assert.That(acceptedRate, Is.EqualTo(default(Double3)));
            AssertRotation(historicalPrediction, rotation * Quaternion.AngleAxis(4.5f, Vector3.up));
            AssertRotation(estimated, Quaternion.AngleAxis(42, Vector3.forward));
            AssertRotation(futureOnly, estimated);
            AssertRotation(ghost.transform.rotation, rotation);
        }

        /// <summary>A finite rate restores prediction after an angular displacement overflows.</summary>
        [Test]
        public void BodyAngularVelocity_RecoversFromUnusableDisplacement()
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
            AssertRotation(fallback, Quaternion.identity);
            AssertRotation(ghost.transform.rotation, Quaternion.AngleAxis(4.5f, Vector3.up));
        }

        /// <summary>Invalid input leaves the accepted angular rate intact.</summary>
        /// <param name="world">Whether to reject a nonfinite world rate or invalid body axes.</param>
        [TestCase(false)]
        [TestCase(true)]
        public void AngularVelocity_RejectsInvalidInputWithoutReplacingTheRate(bool world)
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
            Assert.Throws(failure, change);
            Assert.That(spatial.AngularVelocity, Is.EqualTo(rate));
        }
    }
}
