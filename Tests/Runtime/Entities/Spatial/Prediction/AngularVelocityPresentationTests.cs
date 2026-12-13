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

                // Act
                _realm.Update();

                // Assert
                AssertRotation(ghost.transform.rotation, attitude * Quaternion.AngleAxis(-18, Vector3.right));
                Assert.That(extrapolation.GetComponent<Spatial>().AngularVelocity, Is.EqualTo(new Double3(-Math.PI / 2, 0, 0)));
                Assert.That(extrapolation.GetComponent<Spatial>().HasAngularVelocity, Is.True);
                AssertPosition(ghost.transform.position, Vector3.zero, 0.001f);
            }

            // Arrange. The same body roll must work for both geographic and ECEF rotations.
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

                // Act
                _realm.Update();

                // Assert
                AssertRotation(ghost.transform.rotation, geographicAttitude * Quaternion.AngleAxis(-18, Vector3.forward));
                AssertPosition(ghost.transform.position, Vector3.zero, 0.001f);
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

            // Verify that the expected rotation distinguishes world and body rates.
            Assert.That(Quaternion.Angle(expected, attitude * displacement), Is.GreaterThan(1f),
                "The non-level attitude must distinguish world composition from body composition.");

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

                // Assert
                AssertRotation(ghost.transform.rotation, expected);
                Assert.That(
                    Double3.Distance(extrapolation.GetComponent<Spatial>().AngularVelocity, earthRate), Is.LessThan(1e-12));
                Assert.That(extrapolation.GetComponent<Spatial>().HasAngularVelocity, Is.True);

                // Act. Submit a duplicate timestamp with a different rate frame.
                extrapolation.GetComponent<Spatial>().SetBodyAngularVelocity(new Double3(100, 0, 0), sampleTime: sampleTime);
                _realm.Update();

                // Assert
                AssertRotation(ghost.transform.rotation, expected);
                Assert.That(
                    Double3.Distance(extrapolation.GetComponent<Spatial>().AngularVelocity, earthRate),
                    Is.LessThan(1e-12),
                    "A duplicate sample cannot change the accepted rate's reference frame.");

                // Act. Submit a later sample in the accepted world frame.
                extrapolation.GetComponent<Spatial>().SetEarthCenteredAngularVelocity(earthRate, new Timestamp(2, 100000000));
                _realm.Update();

                // Assert
                AssertRotation(ghost.transform.rotation, expected);

                // Act and assert. Reject a non-finite world rate.
                Assert.Throws<ArgumentOutOfRangeException>(() =>
                    extrapolation.GetComponent<Spatial>()
                        .SetGeographicAngularVelocity(new Double3(double.NaN, 0, 0), sdkOrigin));
                Assert.That(
                    Double3.Distance(extrapolation.GetComponent<Spatial>().AngularVelocity, earthRate), Is.LessThan(1e-12));

                // Act. Switch to a newer body-frame rate.
                extrapolation.GetComponent<Spatial>()
                    .SetBodyAngularVelocity(new Double3(Math.PI / 2, 0, 0), sampleTime: new Timestamp(2, 200000000));
                _realm.Update();

                // Assert
                Assert.That(Quaternion.Angle(ghost.transform.rotation, attitude), Is.LessThan(0.05f),
                    "A new body-only history must not interpolate with the former world-rate history.");

                // Act and assert. Clear the SDK rate and check channel availability.
                extrapolation.GetComponent<Spatial>().ClearAngularVelocity();
                _realm.Update();
                Assert.That(extrapolation.GetComponent<Spatial>().HasAngularVelocity, Is.False);
            }
        }

        /// <summary>
        /// Angular samples use the rotation's own time with immediate or buffered playback, reject stale rates, allow zero
        /// overrides and clear back to rotation-history estimation after recovery.
        /// </summary>
        [Test]
        public void BodyAngularVelocity_UsesRotationTimeAndRecoversAfterClearingAndClockReset()
        {
            // Arrange. Check live and delayed playback when rotation and angular rates have separate timestamps.
            TestGhost ghost = _source.Publish("angular ordering");
            Spatial spatial = ghost.gameObject.AddComponent<Spatial>();
            Extrapolation extrapolation = ghost.gameObject.AddComponent<Extrapolation>();
            extrapolation.MaximumExtrapolation = 0.05f;
            Spatial witness = _source.Publish("current angular clock").gameObject.AddComponent<Spatial>();
            foreach (float delay in new[] { 0f, 0.1f })
            {
                SpatialSetup.For(_realm).ResetTime();
                SpatialSetup.For(_realm).Timing.Playback = new SynchronousPlayback(delay);
                spatial.SetCartesianPosition(default(Double3), new Timestamp(2, 0));
                // Keep a later zero rate as raw input, but predict using the rate available at the rotation time.
                spatial.SetSourceRotation(Quaternion.identity, new Timestamp(1, 0));
                Quaternion rotation = Quaternion.AngleAxis(40, Vector3.forward);
                spatial.SetSourceRotation(rotation, new Timestamp(2, 0));
                extrapolation.GetComponent<Spatial>()
                    .SetBodyAngularVelocity(new Double3(0, 0, Math.PI), sampleTime: new Timestamp(1, 0));
                extrapolation.GetComponent<Spatial>().SetBodyAngularVelocity(default(Double3), sampleTime: new Timestamp(3, 0));
                extrapolation.GetComponent<Spatial>()
                    .SetBodyAngularVelocity(new Double3(100, 0, 0), sampleTime: new Timestamp(2, 0));
                extrapolation.GetComponent<Spatial>()
                    .SetBodyAngularVelocity(new Double3(100, 0, 0), sampleTime: new Timestamp(3, 0));
                witness.SetCartesianPosition(default(Double3), new Timestamp(4, 0));

                // Act
                _realm.Update();

                // Assert
                Assert.That(
                    extrapolation.GetComponent<Spatial>().AngularVelocity,
                    Is.EqualTo(default(Double3)),
                    "Older and duplicate samples cannot replace the accepted raw rate.");
                AssertRotation(ghost.transform.rotation, rotation * Quaternion.AngleAxis(4.5f, Vector3.up));
                AssertRotation(spatial.Rotation, rotation);

                // Act. Clearing supplied rates restores the estimate from rotations. Later-only rates must not override it.
                extrapolation.GetComponent<Spatial>().ClearAngularVelocity();
                _realm.Update();

                // Assert
                Assert.That(extrapolation.GetComponent<Spatial>().HasAngularVelocity, Is.False);
                AssertRotation(ghost.transform.rotation, Quaternion.AngleAxis(42, Vector3.forward));

                // Act and assert. Confirm a later-only zero rate leaves prediction unchanged.
                extrapolation.GetComponent<Spatial>()
                    .SetBodyAngularVelocity(default(Double3), sampleTime: new Timestamp(2, 10000000));
                _realm.Update();
                AssertRotation(ghost.transform.rotation, Quaternion.AngleAxis(42, Vector3.forward));

                // Act. Supply a zero rate at the rotation time.
                extrapolation.GetComponent<Spatial>().ClearAngularVelocity();
                extrapolation.GetComponent<Spatial>().SetBodyAngularVelocity(default(Double3), sampleTime: new Timestamp(2, 0));
                _realm.Update();

                // Assert
                AssertRotation(ghost.transform.rotation, rotation);
                Assert.That(
                    extrapolation.GetComponent<Spatial>().HasAngularVelocity,
                    Is.True,
                    "Supplied zero motion overrides the observed arc.");

                // Act and assert. Reject a body rate in the wrong coordinate system.
                Assert.Throws<ArgumentException>(() => extrapolation.GetComponent<Spatial>()
                    .SetBodyAngularVelocity(new Double3(1, 0, 0), default(CoordinateSystem)));
                Assert.That(
                    extrapolation.GetComponent<Spatial>().AngularVelocity,
                    Is.EqualTo(default(Double3)),
                    "Invalid axes leave accepted motion intact.");

                // Act. Rates without timestamps apply immediately. Disabling prediction then shows the raw rotation.
                extrapolation.GetComponent<Spatial>()
                    .SetBodyAngularVelocity(new Double3(0, Math.PI / 2, 0), CoordinateSystem.Unity);
                _realm.Update();

                // Assert
                AssertRotation(ghost.transform.rotation, rotation * Quaternion.AngleAxis(4.5f, Vector3.up));

                // Act. Disable prediction after setting the untimed rate.
                extrapolation.enabled = false;
                spatial.ResetPresentation();
                _realm.Update();

                // Assert
                AssertRotation(ghost.transform.rotation, rotation);
                extrapolation.enabled = true;

                // Act. Clock reset accepts restarted timestamps. Filter reset keeps supplied rates.
                SpatialSetup.For(_realm).ResetTime();
                spatial.SetCartesianPosition(default(Double3), new Timestamp(0, 0));
                spatial.SetSourceRotation(Quaternion.identity, new Timestamp(0, 0));
                extrapolation.GetComponent<Spatial>()
                    .SetBodyAngularVelocity(new Double3(0, 0, Math.PI / 2), sampleTime: new Timestamp(0, 0));
                witness.SetCartesianPosition(default(Double3), new Timestamp(1, 0));
                _realm.Update();

                // Assert
                AssertRotation(ghost.transform.rotation, Quaternion.AngleAxis(4.5f, Vector3.up));

                // Act. Reset prediction without clearing motion.
                extrapolation.Reset();
                _realm.Update();

                // Assert
                Assert.That(
                    extrapolation.GetComponent<Spatial>().HasAngularVelocity,
                    Is.True,
                    "Presentation resets retain supplied angular motion.");
                AssertRotation(ghost.transform.rotation, Quaternion.AngleAxis(4.5f, Vector3.up));

                // Act. If predicted rotation is too large to calculate, keep the raw rotation. Recover when usable rates return.
                extrapolation.MaximumExtrapolation = 2;
                extrapolation.GetComponent<Spatial>().SetBodyAngularVelocity(new Double3(1e308, 1e308, 1e308));
                witness.SetCartesianPosition(default(Double3), new Timestamp(4, 0));
                spatial.ResetPresentation();
                _realm.Update();

                // Assert
                AssertRotation(ghost.transform.rotation, Quaternion.identity);

                // Act. Replace the unusable rate with a usable one.
                extrapolation.MaximumExtrapolation = 0.05f;
                extrapolation.GetComponent<Spatial>().SetBodyAngularVelocity(new Double3(0, 0, Math.PI / 2));
                spatial.ResetPresentation();
                _realm.Update();

                // Assert
                AssertRotation(ghost.transform.rotation, Quaternion.AngleAxis(4.5f, Vector3.up));
            }
        }
    }
}
