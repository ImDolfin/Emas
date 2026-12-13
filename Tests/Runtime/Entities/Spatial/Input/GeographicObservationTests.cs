using System;
using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Checks geographic and ECEF observations through moving geographic references.</summary>
    public sealed class GeographicObservationTests : SpatialTestFixture
    {
        private sealed class GeographicReading
        {
            /// <summary>Stores the latest WGS84 position from the test source.</summary>
            internal GeoPosition Position;
        }

        [RequireComponent(typeof(Spatial))]
        private sealed class GeographicTrait : Trait<GeoPosition>
        {
            /// <summary>Applies a bound WGS84 reading through the public geographic channel.</summary>
            /// <param name="position">The absolute WGS84 observation supplied by the bound reader.</param>
            public override void Apply(GeoPosition position)
            {
                GetComponent<Spatial>().SetGeographicPosition(position);
            }
        }

        private sealed class GeographicSource : PresenceDetector
        {
            /// <summary>Reports a Ghost whose trait can read a live geographic observation.</summary>
            /// <param name="entityId">The source entity ID.</param>
            /// <param name="source">The mutable WGS84 reading owned by the test.</param>
            /// <returns>The detected Presence.</returns>
            internal Presence Arrive(string entityId, GeographicReading source)
            {
                return Detect(entityId, SpatialKind, source: source);
            }
        }

        /// <summary>Moving a geographic origin reprojects the target's tangent attitude and position.</summary>
        [Test]
        public void GeographicFollowing_ReprojectsCachedPoseWhenTheOriginMoves()
        {
            // Arrange. Use an Earth-centered target above the initial geographic origin.
            ReferenceFrame frame = new ReferenceFrame { Space = ReferenceSpace.Geographic, FollowRotation = false };
            _realm.ReferenceFrame = frame;
            TestGhost ego = _source.PublishEarthCenteredPosition("ego", new GeoPosition(0, 0, 0).ToEarthCentered());
            TestGhost target = _source.PublishEarthCenteredPosition("target", new GeoPosition(0, 0, 10).ToEarthCentered());
            _source.PublishRotation("target", Quaternion.identity);
            frame.Source = SpatialSetup.Source(_realm, ego.Key);
            SpatialSetup.For(_realm).Timing.ClockReference = frame.Source;
            _realm.Update();

            // Act
            ego.GetRequired<Spatial>().SetGeographicPosition(new GeoPosition(0, 90, 0));
            _realm.Update();

            // Assert. The new origin preserves the target's global position and tangent orientation.
            AssertPosition(target.transform.position, new Vector3(-6378147, -6378137, 0), 1);
            AssertRotation(target.transform.rotation, Quaternion.AngleAxis(90, Vector3.forward));
        }

        /// <summary>An unusable position from a live geographic reference retains the last valid projection.</summary>
        [Test]
        public void GeographicFollowing_RetainsTheProjectionWhenTheReferencePositionBecomesUnusable()
        {
            // Arrange. Resolve the reference at a different longitude from the target.
            TestGhost reference = _source.PublishEarthCenteredPosition("ego", new GeoPosition(0, 90, 0).ToEarthCentered());
            TestGhost target = _source.PublishEarthCenteredPosition("target", new GeoPosition(0, 0, 10).ToEarthCentered());
            ReferenceFrame frame = new ReferenceFrame
            {
                Space = ReferenceSpace.Geographic,
                Source = SpatialSetup.Source(_realm, reference.Key),
                FollowRotation = false
            };
            _realm.ReferenceFrame = frame;
            SpatialSetup.For(_realm).Timing.ClockReference = frame.Source;
            _realm.Update();
            Vector3 projected = target.transform.position;
            Spatial spatial = reference.GetRequired<Spatial>();

            // Act
            spatial.SetEarthCenteredPosition(new Double3(double.MaxValue, double.MaxValue, double.MaxValue));
            _realm.Update();

            // Assert
            Assert.That(ProjectionTestValues.Source(_realm, frame).IsAvailable, Is.False);
            AssertPosition(target.transform.position, projected, 1);
        }

        /// <summary>Velocity, acceleration, and angular velocity each use their own geographic tangent origin.</summary>
        [Test]
        public void GeographicMotion_UsesEachChannelOrigin()
        {
            // Arrange
            TestGhost ghost = _source.Publish("independent geographic traits");
            Spatial spatial = ghost.gameObject.AddComponent<Spatial>();
            GeoPosition position = new GeoPosition(48, 11, 1000);
            GeoPosition velocityOrigin = new GeoPosition(35, 54, 1250);
            GeoPosition accelerationOrigin = new GeoPosition(-30, -70, -100);
            GeoPosition angularOrigin = new GeoPosition(10, 120, 0);
            Double3 velocity = new Double3(3, 4, 5);
            Double3 acceleration = new Double3(1, 2, 3);
            Double3 angular = new Double3(0.01d, 0.02d, 0.03d);
            _realm.ReferenceFrame = new ReferenceFrame { Space = ReferenceSpace.Geographic, GeographicPosition = position };
            Timestamp time = new Timestamp(1000, 0);

            // Act. Publish the separate channels before processing the packet.
            spatial.SetGeographicVelocity(velocity, velocityOrigin, time);
            spatial.SetGeographicAcceleration(acceleration, accelerationOrigin, time);
            spatial.SetGeographicAngularVelocity(angular, angularOrigin, time);
            spatial.SetGeographicPosition(position, time);
            _realm.Update();

            // Assert
            Assert.That(spatial.Velocity, Is.EqualTo(velocityOrigin.ToEarthCenteredVector(velocity)));
            Assert.That(spatial.Acceleration, Is.EqualTo(accelerationOrigin.ToEarthCenteredVector(acceleration)));
            Assert.That(spatial.AngularVelocity, Is.EqualTo(angularOrigin.ToEarthCenteredVector(angular)));
        }

        /// <summary>Geographic position and motion setters reject invalid coordinates from serialized input.</summary>
        /// <param name="velocity">Whether to use the invalid coordinates as a velocity origin.</param>
        [TestCase(false)]
        [TestCase(true)]
        public void GeographicInput_RejectsAnInvalidOrigin(bool velocity)
        {
            // Arrange
            Spatial spatial = _source.Publish("invalid origin").gameObject.AddComponent<Spatial>();
            GeoPosition invalid = JsonUtility.FromJson<GeoPosition>(
                "{\"_latitudeDegrees\":91,\"_longitudeDegrees\":11,\"_heightMeters\":1000}");
            Timestamp time = new Timestamp(1, 0);

            // Act and assert
            TestDelegate publish = velocity
                ? (TestDelegate)(() => spatial.SetGeographicVelocity(new Double3(3, 4, 5), invalid, time))
                : () => spatial.SetGeographicPosition(invalid, time);
            Assert.Throws<ArgumentOutOfRangeException>(publish);
        }

        /// <summary>
        /// Refreshing a bound WGS84 origin reprojects a cached target across Anchors without rediscovery.
        /// </summary>
        [Test]
        public void GeographicReaders_FollowAnotherAnchorAndRefreshWithoutRediscovery()
        {
            // Arrange. Configure a geographic reader on two separate Anchors and follow one of them.
            GameObject rootPrefab = new GameObject("geographic root");
            rootPrefab.SetActive(false);
            Ghost root = rootPrefab.AddComponent<Ghost>();
            rootPrefab.AddComponent<GeographicTrait>();
            ManifestationBlueprint blueprint = ScriptableObject.CreateInstance<ManifestationBlueprint>();
            blueprint.Configure(SpatialKind, root, null, null);
            _assets.Add(rootPrefab);
            _assets.Add(blueprint);
            _realm.RegisterManifestationBlueprint(blueprint);
            _realm.RegisterPresenceInitializer<Ghost>(SpatialKind, (presence, ghost) =>
            {
                ghost.GetComponent<GeographicTrait>().Bind(() => ((GeographicReading)presence.Source).Position);
            });

            GeographicSource targets = new GeographicSource();
            GeographicSource references = new GeographicSource();
            _realm.GetOrCreateAnchor("targets", targets);
            _realm.GetOrCreateAnchor("references", references);
            ReferenceFrame frame = new ReferenceFrame
            {
                Space = ReferenceSpace.Geographic,
                Source = SpatialSetup.Source(_realm, new Key("references", SpatialKind, "ego")),
                FollowRotation = false,
                MaxDistance = 5000
            };
            SpatialSetup.For(_realm).Timing.ClockReference = frame.Source;
            _realm.ReferenceFrame = frame;
            GeographicReading targetReading = new GeographicReading
            {
                Position = new GeoPosition(52.520108, 13.405154, 50.125)
            };
            GeographicReading referenceReading = new GeographicReading
            {
                Position = new GeoPosition(52.520008, 13.404954, 40.125)
            };
            Presence target = targets.Arrive("target", targetReading);
            references.Arrive("ego", referenceReading);
            _realm.Update();
            Ghost retainedRoot = target.Root;
            Double3 storedTarget = retainedRoot.GetRequired<Spatial>().Position;

            // Act. Change only the reading used by the followed Anchor.
            referenceReading.Position = new GeoPosition(52.520058, 13.405054, 45.125);

            _realm.Update();

            // Assert. PROJ independently gives the east, up and north offset at the new origin.
            AssertPosition(target.Root.transform.position, new Vector3(6.787977894133f, 4.999993968840f, 5.563909085825f));
            Assert.That(target.Root.GetComponent<Spatial>().Position, Is.EqualTo(storedTarget));
            Assert.That(target.Root, Is.SameAs(retainedRoot));

            GC.KeepAlive(targetReading);
            GC.KeepAlive(referenceReading);
        }

        /// <summary>Changing source quaternion axes leaves geographic heading, pitch, and roll in their named axes.</summary>
        [Test]
        public void GeographicAttitude_KeepsItsAxesWhenSourceCoordinatesChange()
        {
            // Arrange. Follow an explicitly banked geographic attitude in North-East-Down source coordinates.
            GeoPosition origin = new GeoPosition(52.520058, 13.405054, 45.125);
            GeoPosition targetPosition = new GeoPosition(52.520108, 13.405154, 50.125);
            TestGhost reference = _source.PublishEarthCenteredPosition("ego", origin.ToEarthCentered());
            TestGhost target = _source.PublishEarthCenteredPosition("target", targetPosition.ToEarthCentered());
            reference.GetRequired<Spatial>().SetGeographicRotation(90, 30, 90);
            ReferenceFrame frame = new ReferenceFrame
            {
                Space = ReferenceSpace.Geographic,
                Coordinates = CoordinateSystem.NorthEastDown,
                Source = SpatialSetup.Source(_realm, reference.Key)
            };
            _realm.ReferenceFrame = frame;
            SpatialSetup.For(_realm).Timing.ClockReference = frame.Source;
            _realm.Update();

            // Act
            frame.Coordinates = CoordinateSystem.EastNorthUp;
            _realm.Update();

            // Assert
            AssertPosition(target.transform.position, new Vector3(-0.936132848718f, -5.563909085825f, 8.378558281066f));
        }

        /// <summary>Moving an Earth-centered observation leaves its world orientation intact.</summary>
        [Test]
        public void EarthCenteredAttitude_IsIndependentOfTheEntityPosition()
        {
            // Arrange. Use a fixed geographic reference and an Earth-centered body attitude.
            ReferenceFrame frame = new ReferenceFrame
            {
                Space = ReferenceSpace.Geographic,
                GeographicPosition = new GeoPosition(0, 0, 0),
                Coordinates = CoordinateSystem.NorthEastDown,
                FollowRotation = false
            };
            _realm.ReferenceFrame = frame;
            TestGhost target = _source.PublishEarthCenteredPosition("earth", new Double3(6378137, 0, 0));
            Spatial spatial = target.GetRequired<Spatial>();
            Quaternion north = Quaternion.AngleAxis(-90, Vector3.up);
            spatial.SetEarthCenteredRotation(north);
            _realm.Update();

            // Act. Keep the attitude and move only the entity's position.
            spatial.SetEarthCenteredPosition(new GeoPosition(0, 90, 0).ToEarthCentered());
            _realm.Update();

            // Assert. Earth-centered attitude stays in the same world axes.
            AssertRotation(spatial.Rotation, north);
            AssertRotation(target.transform.rotation, Quaternion.identity);
        }

        /// <summary>An Earth-centered followed attitude and a local geographic attitude share one composed frame.</summary>
        [Test]
        public void EarthCenteredReference_UsesItsWorldAttitudeForLocalTargets()
        {
            // Arrange. Give the reference and target different attitude representations at the same location.
            GeoPosition origin = new GeoPosition(0, 90, 0);
            TestGhost reference = _source.PublishEarthCenteredPosition("earth", origin.ToEarthCentered());
            reference.GetRequired<Spatial>().SetEarthCenteredRotation(Quaternion.AngleAxis(-90, Vector3.up));
            TestGhost local = _source.PublishEarthCenteredPosition("local", origin.ToEarthCentered());
            _source.PublishRotation("local", Quaternion.identity);
            ReferenceFrame frame = new ReferenceFrame
            {
                Space = ReferenceSpace.Geographic,
                Coordinates = CoordinateSystem.NorthEastDown,
                Source = SpatialSetup.Source(_realm, reference.Key)
            };
            _realm.ReferenceFrame = frame;
            SpatialSetup.For(_realm).Timing.ClockReference = frame.Source;

            // Act
            _realm.Update();

            // Assert. The followed attitude cancels itself and rotates the local target in the same frame.
            AssertRotation(reference.transform.rotation, Quaternion.identity);
            AssertRotation(local.transform.rotation, Quaternion.AngleAxis(-90, Vector3.forward));
        }
    }
}
