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

        /// <summary>
        /// Geographic following reprojects cached entities and their local attitudes, retaining views and freezing on reference
        /// loss.
        /// </summary>
        [Test]
        public void GeographicFollowing_UpdatesCachedPosesAndRetainsReferenceOnLoss()
        {
            // Arrange. Move the followed origin without changing the target's raw ECEF position or replacing its view.
            RegisterView();
            ReferenceFrame frame = new ReferenceFrame { Space = ReferenceSpace.Geographic, FollowRotation = false };
            _realm.ReferenceFrame = frame;
            TestGhost ego = _source.PublishEarthCenteredPosition("ego", new GeoPosition(0, 0, 0).ToEarthCentered());
            TestGhost target = _source.PublishEarthCenteredPosition("target", new GeoPosition(0, 0, 10).ToEarthCentered());
            _source.PublishRotation("target", Quaternion.identity);
            frame.Source = SpatialSetup.Source(_realm, ego.Key);
            SpatialSetup.For(_realm).Timing.ClockReference = frame.Source;

            // Act and assert. Resolve the first frame and show the target above it.
            _realm.Update();
            View view = _realm.Manifest(target);
            Assert.That(view, Is.Not.Null);
            AssertPosition(target.transform.position, new Vector3(0, 10, 0));
            Double3 stored = target.GetComponent<Spatial>().Position;

            ego.GetComponent<Spatial>().SetGeographicPosition(new GeoPosition(0, 90, 0));

            // Act. Project again after moving just the reference.
            _realm.Update();

            // Assert. The target moves in Unity while retaining raw data and its view.
            AssertPosition(target.transform.position, new Vector3(-6378147, -6378137, 0), 1);
            AssertRotation(target.transform.rotation, Quaternion.AngleAxis(90, Vector3.forward));
            Assert.That(target.GetComponent<Spatial>().Position, Is.EqualTo(stored));
            Assert.That(ActiveView(target), Is.SameAs(view));
            Vector3 projected = target.transform.position;
            // Act and assert. Keep the last valid reference when its position becomes unusable or its Ghost disappears.
            ego.GetComponent<Spatial>().SetEarthCenteredPosition(new Double3(double.MaxValue, double.MaxValue, double.MaxValue));
            _realm.Update();
            Assert.That(ProjectionTestValues.Source(_realm, frame).IsAvailable, Is.False);
            AssertPosition(target.transform.position, projected, 1);
            _source.RemoveEntity("ego");
            _realm.Update();
            Assert.That(ProjectionTestValues.Source(_realm, frame).IsAvailable, Is.False);
            AssertPosition(target.transform.position, projected, 1);

            // Act and assert. A new Ghost with the same key restores following without replacing the target's view.
            TestGhost replacement = _source.PublishEarthCenteredPosition("ego", new GeoPosition(0, 0, 0).ToEarthCentered());
            _realm.Update();
            Assert.That(ProjectionTestValues.Source(_realm, frame).IsAvailable, Is.True);
            AssertPosition(target.transform.position, new Vector3(0, 10, 0));
            AssertRotation(target.transform.rotation, Quaternion.identity);
            Assert.That(ActiveView(target), Is.SameAs(view));
        }

        /// <summary>
        /// Independent geographic input channels retain their tangent origins and validate stale packets while height, origins
        /// and input representations change.
        /// </summary>
        [Test]
        public void GeographicInputs_KeepIndependentOriginsAcrossRepeatedAndChangedSamples()
        {
            // Arrange. Use independent origins for geographic poses and motion vectors.
            TestGhost ghost = _source.Publish("independent geographic traits");
            Spatial spatial = ghost.gameObject.AddComponent<Spatial>();
            GeoPosition first = new GeoPosition(48, 11, 1000);
            GeoPosition second = new GeoPosition(-30, -70, -100);
            GeoPosition angularOrigin = new GeoPosition(10, 120, 0);
            Double3 velocity = new Double3(3, 4, 5);
            Double3 acceleration = new Double3(1, 2, 3);
            Double3 angular = new Double3(0.01d, 0.02d, 0.03d);
            GeoPosition[] positions = { first, new GeoPosition(48, 11, 1250), second, first };
            for (int index = 0; index < positions.Length; index++)
            {
                GeoPosition position = positions[index];
                Timestamp time = new Timestamp(1000 + index, 0);
                _realm.ReferenceFrame = new ReferenceFrame { Space = ReferenceSpace.Geographic, GeographicPosition = position };
                // Model separate physical traits, including different SDK tangent origins.
                spatial.SetGeographicVelocity(velocity, position, time);
                if (index == 2)
                {
                    spatial.SetEarthCenteredPosition(position.ToEarthCentered(), time);
                }
                else
                {
                    spatial.SetGeographicPosition(position, time);
                }

                spatial.SetGeographicAcceleration(acceleration, second, time);
                spatial.SetGeographicAngularVelocity(angular, angularOrigin, time);
                spatial.SetGeographicRotation(0, 0, 0, time);
                _realm.Update();
                Assert.That(spatial.Position, Is.EqualTo(position.ToEarthCentered()));
                Assert.That(spatial.Velocity, Is.EqualTo(position.ToEarthCenteredVector(velocity)));
                Assert.That(spatial.Acceleration, Is.EqualTo(second.ToEarthCenteredVector(acceleration)));
                Assert.That(spatial.AngularVelocity, Is.EqualTo(angularOrigin.ToEarthCenteredVector(angular)));
                AssertPosition(ghost.transform.position, Vector3.zero, 0.001f);
                AssertRotation(ghost.transform.rotation, Quaternion.identity);

                // Repeat the same timed input after other channels changed their origins.
                // A height-only change cannot affect vector axes or make this packet fresh.
                GeoPosition sameAxes = new GeoPosition(
                    position.LatitudeDegrees, position.LongitudeDegrees, position.HeightMeters + 50);
                spatial.SetGeographicVelocity(velocity, sameAxes, time);
                spatial.SetGeographicPosition(position, time);
                _realm.Update();
                Assert.That(spatial.PositionTime, Is.EqualTo(time));
                Assert.That(spatial.Velocity, Is.EqualTo(position.ToEarthCenteredVector(velocity)));
            }

            GeoPosition invalid = JsonUtility.FromJson<GeoPosition>(
                "{\"_latitudeDegrees\":91,\"_longitudeDegrees\":11,\"_heightMeters\":1000}");

            // Act and assert. Invalid geographic input does not replace valid observations.
            Assert.Throws<ArgumentOutOfRangeException>(() => spatial.SetGeographicPosition(invalid, new Timestamp(1, 0)));
            Assert.Throws<ArgumentOutOfRangeException>(
                () => spatial.SetGeographicVelocity(velocity, invalid, new Timestamp(1, 0)));
            for (int repeat = 0; repeat < 2; repeat++)
            {
                spatial.SetGeographicPosition(first);
                spatial.SetGeographicVelocity(velocity, first);
                spatial.SetGeographicAcceleration(acceleration, second);
                spatial.SetGeographicAngularVelocity(angular, angularOrigin);
            }

            // Act. Process motion observations before publishing a valid position.
            _realm.Update();

            // Assert. Independent motion channels remain available even before position resolves.
            Assert.That(
                ghost.GetComponent<Extrapolation>(), Is.Null, "Supplying raw motion must not add a prediction component.");
            Assert.That(spatial.PositionTime, Is.Null);
            Assert.That(spatial.HasVelocity && spatial.HasAcceleration && spatial.HasAngularVelocity, Is.True);
            Assert.That(spatial.Velocity, Is.EqualTo(first.ToEarthCenteredVector(velocity)));
            Double3? predictedVelocity = null;
            Extrapolation prediction = ghost.gameObject.AddComponent<Extrapolation>();
            prediction.Strategy = new HalfSpeedExtrapolation
            {
                PositionObserved = context => predictedVelocity = context.Velocity
            };

            // Act and assert. Later position input keeps the independently supplied motion channels.
            _realm.Update();
            Assert.That(
                predictedVelocity,
                Is.EqualTo(spatial.Velocity),
                "Prediction added later must read the already supplied Spatial motion.");
            UnityEngine.Object.DestroyImmediate(prediction);
            Assert.That(spatial.HasVelocity && spatial.HasAcceleration && spatial.HasAngularVelocity, Is.True);
        }

        /// <summary>
        /// Bound WGS84 readers follow another anchor's position and full attitude without shrinking separation or rediscovery.
        /// </summary>
        [Test]
        public void GeographicReaders_FollowAnotherAnchorAndRefreshWithoutRediscovery()
        {
            // Arrange. Configure a geographic reader on two separate Anchors and follow one of them.
            GameObject rootPrefab = new GameObject("geographic root");
            rootPrefab.SetActive(false);
            Ghost root = rootPrefab.AddComponent<Ghost>();
            rootPrefab.AddComponent<GeographicTrait>();
            GameObject viewPrefab = new GameObject("geographic view");
            viewPrefab.SetActive(false);
            ManifestationBlueprint blueprint = ScriptableObject.CreateInstance<ManifestationBlueprint>();
            blueprint.Configure(SpatialKind, root, null, viewPrefab);
            _assets.Add(rootPrefab);
            _assets.Add(viewPrefab);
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
            Assert.That(_realm.Manifest(target), Is.Null);
            Assert.That(ProjectionTestValues.Source(_realm, frame).HasPosition, Is.False);

            // Act. Publish the followed reading and run the first complete projection.
            Presence reference = references.Arrive("ego", referenceReading);
            _realm.Update();

            // Assert. Expected positions come from PROJ, with east/north/up reordered to Unity's east/up/north.
            AssertPosition(target.Root.transform.position, new Vector3(13.575955788316f, 9.999975872273f, 11.127827524704f));
            AssertPosition(reference.Root.transform.position, Vector3.zero);
            Assert.That(ProjectionTestValues.Source(_realm, frame).IsAvailable, Is.True);
            View view = _realm.Manifest(target);
            Assert.That(view, Is.Not.Null);
            Double3 storedTarget = target.Root.GetComponent<Spatial>().Position;

            referenceReading.Position = new GeoPosition(52.520058, 13.405054, 45.125);

            // Act and assert. Refreshing the source moves the target without rediscovery or view replacement.
            _realm.Update();
            AssertPosition(target.Root.transform.position, new Vector3(6.787977894133f, 4.999993968840f, 5.563909085825f));
            Assert.That(target.Root.GetComponent<Spatial>().Position, Is.EqualTo(storedTarget));
            Assert.That(_realm.Manifest(target), Is.SameAs(view));

            reference.Root.GetComponent<Spatial>().SetSourceRotation(Quaternion.AngleAxis(90, Vector3.up));
            frame.FollowRotation = true;

            // Act and assert. Following attitude rotates the offset around the same anchor.
            _realm.Update();
            AssertPosition(target.Root.transform.position, new Vector3(-5.563909085825f, 4.999993968840f, 6.787977894133f));
            AssertPosition(reference.Root.transform.position, Vector3.zero);

            Spatial referenceSpatial = reference.Root.GetComponent<Spatial>();
            // Act and assert. Use heading 90, nose-up pitch 30 and right-wing-down roll 90. Calculate the expected offsets
            // directly.
            referenceSpatial.SetGeographicRotation(450, 30, 90);
            frame.Coordinates = CoordinateSystem.NorthEastDown;
            _realm.Update();
            Vector3 bankedOffset = new Vector3(-0.936132848718f, -5.563909085825f, 8.378558281066f);
            AssertPosition(target.Root.transform.position, bankedOffset);
            AssertRotation(reference.Root.transform.rotation, Quaternion.identity);
            Assert.That(referenceSpatial.RotationSpace, Is.EqualTo(RotationSpace.Geographic));
            Assert.That(ProjectionTestValues.Source(_realm, frame).RotationSpace, Is.EqualTo(RotationSpace.Geographic));
            Quaternion retainedAttitude = referenceSpatial.Rotation;
            Assert.Throws<ArgumentOutOfRangeException>(() => referenceSpatial.SetGeographicRotation(0, double.NaN, 0));
            Assert.That(referenceSpatial.RotationSpace, Is.EqualTo(RotationSpace.Geographic));
            AssertRotation(referenceSpatial.Rotation, retainedAttitude);
            Assert.That(Vector3.Distance(target.Root.transform.position, reference.Root.transform.position),
                Is.EqualTo(Double3.Distance(storedTarget, referenceSpatial.Position)).Within(0.0001));
            Assert.That(_realm.Manifest(target), Is.SameAs(view));

            // Changing source quaternion axes must not change the meaning of geographic yaw, pitch and roll.
            frame.Coordinates = CoordinateSystem.EastNorthUp;
            _realm.Update();
            AssertPosition(target.Root.transform.position, bankedOffset);
            Assert.That(target.Root.GetComponent<Spatial>().Position, Is.EqualTo(storedTarget));

            frame.Coordinates = CoordinateSystem.Unity;
            referenceSpatial.SetSourceRotation(Quaternion.identity);
            _realm.Update();
            Assert.That(ProjectionTestValues.Source(_realm, frame).RotationSpace, Is.EqualTo(RotationSpace.Source));
            AssertPosition(target.Root.transform.position, new Vector3(6.787977894133f, 4.999993968840f, 5.563909085825f));
            // Keep these sources alive. The application owns them, and Presence does not keep them alive.
            GC.KeepAlive(targetReading);
            GC.KeepAlive(referenceReading);
        }

        /// <summary>
        /// ECEF channels update independently, can drive the reference, and coexist with local geographic attitudes.
        /// </summary>
        [Test]
        public void EarthCenteredChannels_RetainGlobalAttitudeAndFollowMixedInputs()
        {
            // Arrange. Rotation alone cannot display a spatial view. It also needs position, which may arrive separately.
            RegisterView();
            ReferenceFrame frame = new ReferenceFrame
            {
                Space = ReferenceSpace.Geographic,
                GeographicPosition = new GeoPosition(0, 0, 0),
                Coordinates = CoordinateSystem.NorthEastDown,
                FollowRotation = false
            };
            _realm.ReferenceFrame = frame;
            TestGhost target = _source.Publish("earth");
            Spatial spatial = target.gameObject.AddComponent<Spatial>();
            Quaternion north = Quaternion.AngleAxis(-90, Vector3.up);
            spatial.SetEarthCenteredRotation(north);

            // Act and assert. The view waits for position before it can apply attitude.
            _realm.Update();
            Assert.That(_realm.Manifest(target), Is.Null);
            spatial.SetEarthCenteredPosition(new Double3(6378137, 0, 0));

            // Act. Project after the first position arrives.
            _realm.Update();
            View view = ActiveView(target);

            // Assert. The initial pose keeps the expected Earth-centered attitude.
            Assert.That(view, Is.Not.Null);
            AssertRotation(target.transform.rotation, Quaternion.identity);
            Assert.That(spatial.RotationSpace, Is.EqualTo(RotationSpace.EarthCentered));
            Assert.Throws<ArgumentException>(
                () => spatial.SetEarthCenteredRotation(Quaternion.identity, CoordinateSystem.Unity));

            // Act and assert. Moving the target keeps its ECEF rotation. Moving the reference changes how that rotation appears
            // in Unity.
            spatial.SetEarthCenteredPosition(new GeoPosition(0, 90, 0).ToEarthCentered());
            _realm.Update();
            AssertRotation(spatial.Rotation, north);
            AssertRotation(target.transform.rotation, Quaternion.identity);
            frame.Position = spatial.Position;
            _realm.Update();
            AssertRotation(target.transform.rotation, Quaternion.AngleAxis(90, Vector3.forward));
            Assert.That(ActiveView(target), Is.SameAs(view));

            // Act and assert. The followed ECEF rotation and another target's local rotation must use the same reference.
            TestGhost local = _source.PublishEarthCenteredPosition("local", spatial.Position);
            _source.PublishRotation("local", Quaternion.identity);
            frame.Source = SpatialSetup.Source(_realm, target.Key);
            SpatialSetup.For(_realm).Timing.ClockReference = frame.Source;
            frame.FollowRotation = true;
            _realm.Update();
            Assert.That(ProjectionTestValues.Source(_realm, frame).RotationSpace, Is.EqualTo(RotationSpace.EarthCentered));
            AssertRotation(target.transform.rotation, Quaternion.identity);
            AssertRotation(local.transform.rotation, Quaternion.AngleAxis(-90, Vector3.forward));
            Assert.That(ActiveView(target), Is.SameAs(view));

            // Switching rotation axes must update the followed reference and both displayed rotations.
            spatial.SetSourceRotation(Quaternion.identity);
            _realm.Update();
            Assert.That(spatial.RotationSpace, Is.EqualTo(RotationSpace.Source));
            Assert.That(ProjectionTestValues.Source(_realm, frame).RotationSpace, Is.EqualTo(RotationSpace.Source));
            AssertRotation(target.transform.rotation, Quaternion.identity);
            AssertRotation(local.transform.rotation, Quaternion.identity);
        }

    }
}
