using System;
using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Tests.Samples
{
    /// <summary>Verifies the sample's relative mapping of cars, road travel and attached parts.</summary>
    public sealed class RelativeWorldMappingTests : RelativeWorldTestFixture
    {
        /// <summary>Stationary roadside cars pass on alternating sides and leave the parked-car query.</summary>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator RelativeWorld_PassesStationaryCarsOnBothSides()
        {
            // Arrange
            yield return Load();
            Realm realm = Find<RealmSetup>().Realm;
            Emas.RelativeWorld.GeoSource source = Find<Emas.RelativeWorld.GeoSource>();
            Emas.RelativeWorld.GeoQueryExample queries = Find<Emas.RelativeWorld.GeoQueryExample>();
            Ghost origin = Car(realm, "origin");
            Ghost left = Car(realm, "parked-0");
            Spatial leftSpatial = left.GetRequired<Spatial>();
            Double3 leftSourcePosition = leftSpatial.Position;
            Vector3 leftBeforePass = left.transform.position;
            View leftView = left.GetComponentInChildren<View>();

            // Act. Pass the first bay, leave its tracking range and pass the next bay.
            source.Advance(5.0);
            realm.Update();
            Vector3 leftAfterPass = left.transform.position;
            double leftSourceTravel = Double3.Distance(leftSpatial.Position, leftSourcePosition);
            View leftViewAfterPass = left.GetComponentInChildren<View>();
            var leftProjectionError = ProjectionError(realm, left, leftSpatial);

            source.Advance(1.0);
            realm.Update();
            bool leftStillTracked = realm.TryGetGhost(new Key("relative-world", CarKind, "parked-0"), out _);
            int parkedAfterDeparture = queries.ParkedCarCount;
            int carsAfterDeparture = queries.AvailableCarCount;

            source.Advance(3.0);
            realm.Update();
            Ghost right = Car(realm, "parked-1");
            Spatial rightSpatial = right.GetRequired<Spatial>();
            Vector3 rightBeforePass = right.transform.position;
            Double3 rightSourcePosition = rightSpatial.Position;
            int parkedAfterArrival = queries.ParkedCarCount;
            source.Advance(5.0);
            realm.Update();

            // Assert
            Assert.That(Vector3.Distance(leftBeforePass, new Vector3(-6, 0, 24)), Is.LessThan(0.001f));
            Assert.That(Vector3.Distance(leftAfterPass, new Vector3(-6, 0, -16)), Is.LessThan(0.001f));
            Assert.That(leftViewAfterPass, Is.SameAs(leftView).And.Not.Null);
            Assert.That(leftProjectionError.Position, Is.LessThan(0.001f));
            Assert.That(leftProjectionError.Rotation, Is.LessThan(0.01f));
            Assert.That(leftStillTracked, Is.False);
            Assert.That(parkedAfterDeparture, Is.Zero);
            Assert.That(carsAfterDeparture, Is.EqualTo(1));
            Assert.That(parkedAfterArrival, Is.EqualTo(1));
            Assert.That(rightBeforePass.x, Is.EqualTo(3).Within(0.001f));
            Assert.That(rightBeforePass.z, Is.EqualTo(32).Within(0.001f));
            Assert.That(right.transform.position.z, Is.EqualTo(-8).Within(0.001f));
            Assert.That(new[] { leftSourceTravel, Double3.Distance(rightSpatial.Position, rightSourcePosition) },
                Is.All.LessThan(0.000001));
            AssertOriginPose(origin);
        }

        /// <summary>Changing speed preserves accumulated distance and applies the new speed only to future motion.</summary>
        /// <returns>An iterator that loads the authored sample.</returns>
        [UnityTest]
        public IEnumerator RelativeWorld_SpeedChangesPreserveTravel()
        {
            // Arrange
            yield return Load();
            Realm realm = Find<RealmSetup>().Realm;
            Emas.RelativeWorld.GeoSource source = Find<Emas.RelativeWorld.GeoSource>();
            Spatial spatial = Car(realm, "origin").GetRequired<Spatial>();
            Double3 start = spatial.Position;
            source.Advance(5.0);
            realm.Update();
            Double3 beforeChange = spatial.Position;

            // Act. Try an invalid speed, drive at the new speed and stop.
            Exception invalid = Assert.Catch(() => source.SpeedKilometersPerHour = -1);
            source.SpeedKilometersPerHour = 360;
            realm.Update();
            Double3 afterChange = spatial.Position;
            source.Advance(0.25);
            realm.Update();
            Double3 beforeStop = spatial.Position;
            double speed = Double3.Distance(spatial.Velocity, default);
            source.SpeedKilometersPerHour = 0;
            source.Advance(0.25);
            realm.Update();

            // Assert
            Assert.That(invalid, Is.TypeOf<ArgumentOutOfRangeException>());
            Assert.That(Double3.Distance(start, beforeChange), Is.EqualTo(40).Within(0.001));
            Assert.That(afterChange, Is.EqualTo(beforeChange));
            Assert.That(Double3.Distance(beforeChange, beforeStop), Is.EqualTo(25).Within(0.001));
            Assert.That(speed, Is.EqualTo(100).Within(0.001));
            Assert.That(spatial.Position, Is.EqualTo(beforeStop));
            Assert.That(spatial.Velocity, Is.EqualTo(default(Double3)));
        }

        /// <summary>The sample's query consumers release their matches and bind to the restarted scene.</summary>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator RelativeWorld_QueryConsumersFollowRealmRestart()
        {
            // Arrange
            yield return Load();
            RealmSetup setup = Find<RealmSetup>();
            Emas.RelativeWorld.GeoQueryExample queries = Find<Emas.RelativeWorld.GeoQueryExample>();
            IGhost bird = queries.Bird;

            // Act
            setup.gameObject.SetActive(false);
            var unbound = (queries.AvailableCarCount, queries.ParkedCarCount, queries.Bird, queries.BirdDistanceMeters);
            setup.gameObject.SetActive(true);
            yield return null;
            yield return null;
            UseDirectPresentation(setup.Realm);

            // Assert
            Assert.That(unbound.AvailableCarCount, Is.Zero);
            Assert.That(unbound.ParkedCarCount, Is.Zero);
            Assert.That(unbound.Bird, Is.Null);
            Assert.That(unbound.BirdDistanceMeters, Is.Null);
            Assert.That(queries.AvailableCarCount, Is.EqualTo(2));
            Assert.That(queries.ParkedCarCount, Is.EqualTo(1));
            Assert.That(queries.Bird, Is.Not.SameAs(bird).And.Not.Null);
            Assert.That(queries.Bird.Key.Kind, Is.EqualTo(Emas.RelativeWorld.GeoSource.BirdKind));
            Assert.That(queries.BirdDistanceMeters, Is.EqualTo(Math.Sqrt(4 * 4 + 3.2 * 3.2)).Within(0.01));
        }

        /// <summary>Road markings follow actual travel and large jumps retain only nearby cars.</summary>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator RelativeWorld_RoadTracksTravelWithoutAccumulatingPassedCars()
        {
            // Arrange
            yield return Load();
            RealmSetup setup = Find<RealmSetup>();
            Emas.RelativeWorld.GeoSource source = Find<Emas.RelativeWorld.GeoSource>();
            Emas.RelativeWorld.RoadMotion road = Find<Emas.RelativeWorld.RoadMotion>();
            Transform marking = road.transform.Find("Distance Marker 0 m");

            // Act. Move the marking, then jump forward by an hour of source travel.
            source.Advance(0.25);
            setup.Realm.Update();
            yield return null;
            float markingAfterTravel = marking.localPosition.z;
            source.Advance(3600.0);
            setup.Realm.Update();
            Query cars = setup.Realm.Query().OfKind(CarKind);
            bool originalBayRemained = setup.Realm.TryGetGhost(new Key("relative-world", CarKind, "parked-0"), out _);

            // Assert
            Assert.That(markingAfterTravel, Is.EqualTo(-2f).Within(0.001f));
            Assert.That(cars.Count, Is.InRange(1, 2));
            Assert.That(originalBayRemained, Is.False);
            foreach (IGhost ghost in cars)
            {
                Assert.That(((Ghost)ghost).transform.position.y, Is.EqualTo(0f).Within(0.001f));
            }
        }

        /// <summary>The bird turns with its feet, whose detached positions stay fixed until reattachment.</summary>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator RelativeWorld_BirdAndFeetMoveTogetherAndDetachToWorldPoses()
        {
            // Arrange
            yield return Load();
            Realm realm = Find<RealmSetup>().Realm;
            Emas.RelativeWorld.GeoSource source = Find<Emas.RelativeWorld.GeoSource>();
            Ghost bird = (Ghost)realm.Query().OfKind(Emas.RelativeWorld.GeoSource.BirdKind).Single();
            Spatial spatial = bird.GetRequired<Spatial>();
            View view = bird.GetComponentInChildren<View>();
            Ghost leftFoot = Foot(realm, "bird-left-foot");
            Ghost rightFoot = Foot(realm, "bird-right-foot");
            View leftView = leftFoot.GetComponentInChildren<View>();
            View rightView = rightFoot.GetComponentInChildren<View>();
            Quaternion initialHeading = bird.transform.rotation;
            Vector3 initialPosition = bird.transform.position;
            Double3 worldPosition = spatial.Position;

            // Act. Turn, detach the feet, move the reference and reattach them.
            source.Advance(2.0);
            realm.Update();
            Vector3 quarterPosition = bird.transform.position;
            Quaternion quarterHeading = bird.transform.rotation;
            float leftward = Vector3.Dot(bird.transform.forward, Vector3.left);
            var birdProjectionError = ProjectionError(realm, bird, spatial);

            source.Advance(6.0);
            realm.Update();
            Vector3 fullTurnPosition = bird.transform.position;
            Quaternion fullTurnHeading = bird.transform.rotation;
            double worldTravel = Double3.Distance(spatial.Position, worldPosition);

            Vector3 releasePosition = leftFoot.transform.position;
            source.SetBirdFeetAttached(false);
            realm.Update();
            Spatial leftSpatial = leftFoot.GetRequired<Spatial>();
            Spatial rightSpatial = rightFoot.GetRequired<Spatial>();
            var detachedParents = (leftSpatial.AttachedTo, rightSpatial.AttachedTo);
            Vector3 released = leftFoot.transform.position;
            Double3 releasedWorldPosition = leftSpatial.Position;
            var rightProjectionError = ProjectionError(realm, rightFoot, rightSpatial);

            source.Advance(1.0);
            realm.Update();
            Double3 movedWorldPosition = leftSpatial.Position;
            Vector3 movedPosition = leftFoot.transform.position;
            float distanceFromBird = Vector3.Distance(movedPosition, bird.transform.position);
            var leftProjectionError = ProjectionError(realm, leftFoot, leftSpatial);

            source.SetBirdFeetAttached(true);
            realm.Update();

            // Assert
            Assert.That(Vector3.Distance(initialPosition, new Vector3(4, 3.2f, 0)), Is.LessThan(0.001f));
            Assert.That(Vector3.Distance(quarterPosition, new Vector3(0, 3.2f, 4)), Is.LessThan(0.001f));
            Assert.That(Quaternion.Angle(initialHeading, quarterHeading), Is.EqualTo(90).Within(0.01f));
            Assert.That(leftward, Is.GreaterThan(0.999f));
            Assert.That(Vector3.Distance(fullTurnPosition, initialPosition), Is.LessThan(0.001f));
            Assert.That(Quaternion.Angle(initialHeading, fullTurnHeading), Is.LessThan(0.01f));
            Assert.That(worldTravel, Is.EqualTo(64).Within(0.001));
            Assert.That(bird.GetComponentInChildren<View>(), Is.SameAs(view).And.Not.Null);
            Assert.That(detachedParents, Is.EqualTo(((Key?)null, (Key?)null)));
            Assert.That(Vector3.Distance(released, releasePosition), Is.LessThan(0.001f));
            Assert.That(movedWorldPosition, Is.EqualTo(releasedWorldPosition));
            Assert.That(Vector3.Distance(movedPosition, releasePosition), Is.EqualTo(8).Within(0.001f));
            Assert.That(distanceFromBird, Is.GreaterThan(2f));
            Assert.That(new[] { birdProjectionError.Position, rightProjectionError.Position, leftProjectionError.Position },
                Is.All.LessThan(0.001f));
            Assert.That(new[] { birdProjectionError.Rotation, rightProjectionError.Rotation, leftProjectionError.Rotation },
                Is.All.LessThan(0.01f));
            Assert.That(Foot(realm, "bird-left-foot"), Is.SameAs(leftFoot));
            Assert.That(Foot(realm, "bird-right-foot"), Is.SameAs(rightFoot));
            Assert.That(leftFoot.GetComponentInChildren<View>(), Is.SameAs(leftView).And.Not.Null);
            Assert.That(rightFoot.GetComponentInChildren<View>(), Is.SameAs(rightView).And.Not.Null);
            AssertFeetAttached(bird, leftFoot, rightFoot);
        }

        private static (float Position, float Rotation) ProjectionError(Realm realm, Ghost target, Spatial spatial)
        {
            LocalProjection frame = FrameProjection(realm);
            if (!frame.TryToUnityPosition(spatial.Position, out Vector3 expectedPosition))
            {
                return (float.PositiveInfinity, float.PositiveInfinity);
            }

            GeoPosition position = GeoPosition.FromEarthCentered(spatial.Position);
            Quaternion expectedRotation = frame.ToUnityRotation(spatial.Rotation, position);
            return (Vector3.Distance(target.transform.position, expectedPosition),
                Quaternion.Angle(target.transform.rotation, expectedRotation));
        }
    }
}
