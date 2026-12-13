using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Tests.Samples
{
    /// <summary>
    /// Verifies the sample's relative mapping of cars, road travel and attached parts.
    /// </summary>
    public sealed class RelativeWorldMappingTests : RelativeWorldTestFixture
    {
        /// <summary>
        /// Stationary roadside cars pass on alternating sides; scoped query consumers report parking arrivals/departures and
        /// measured bird distance across a setup restart, while driving speed preserves distance and matching velocity.
        /// </summary>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator RelativeWorld_PassesStationaryCarsOnBothSides()
        {
            // Arrange
            yield return Load();
            RealmSetup setup = Find<RealmSetup>();
            Emas.RelativeWorld.GeoSource source = Find<Emas.RelativeWorld.GeoSource>();
            Realm realm = setup.Realm;
            Ghost origin = Car(realm, "origin");
            Ghost parked = Car(realm, "parked-0");
            Emas.RelativeWorld.GeoQueryExample queries = Find<Emas.RelativeWorld.GeoQueryExample>();
            Spatial originSpatial = origin.GetComponent<Spatial>();
            Spatial parkedSpatial = parked.GetComponent<Spatial>();
            Double3 parkedPosition = parkedSpatial.Position;
            Double3 initialOrigin = originSpatial.Position;
            // Save the stationary target and view to check that later screen motion does not come from source motion or
            // recreation.
            View parkedView = parked.GetComponentInChildren<View>();

            // Assert. Check the initial parked car, reference pose, and query results.
            Assert.That(parkedView, Is.Not.Null);
            Assert.That(parked.transform.position.x, Is.EqualTo(-6f).Within(0.001f));
            Assert.That(parked.transform.position.z, Is.EqualTo(24f).Within(0.001f));
            Assert.That(parked.transform.position.y, Is.EqualTo(0f).Within(0.001f));
            AssertOriginPose(origin);
            Assert.That(queries.AvailableCarCount, Is.EqualTo(2));
            Assert.That(queries.ParkedCarCount, Is.EqualTo(1));
            IGhost bird = queries.Bird;
            Assert.That(bird, Is.Not.Null);
            Assert.That(bird.Key.Kind, Is.EqualTo(Emas.RelativeWorld.GeoSource.BirdKind));
            Assert.That(queries.BirdDistanceMeters, Is.EqualTo(System.Math.Sqrt(4 * 4 + 3.2 * 3.2)).Within(0.01));

            // Act. Advance past the first parking bay.
            source.Advance(5.0);
            realm.Update();

            // Assert. Check that the followed origin stays in place while the stationary roadside target moves behind it.
            AssertOriginPose(origin);
            Assert.That(Double3.Distance(initialOrigin, originSpatial.Position), Is.EqualTo(40.0).Within(0.001));
            Assert.That(Double3.Distance(parkedSpatial.Position, parkedPosition), Is.LessThan(0.000001));
            Assert.That(parked.transform.position.z, Is.EqualTo(-16f).Within(0.001f));
            Assert.That(parked.transform.position.x, Is.EqualTo(-6f).Within(0.001f));
            AssertProjectedTarget(realm, parked, parkedSpatial);
            Assert.That(parked.GetComponentInChildren<View>(), Is.SameAs(parkedView));

            // Act and assert. Leave the first parking bay's tracked range.
            source.Advance(1.0);
            realm.Update();
            Assert.That(realm.TryGetGhost(new Key("relative-world", CarKind, "parked-0"), out IGhost removed), Is.False);
            // Check that the query removes the passed parking bay and later reports a different one.
            Assert.That(realm.Query().OfKind(CarKind).Count, Is.EqualTo(1));
            Assert.That(queries.AvailableCarCount, Is.EqualTo(1));
            Assert.That(queries.ParkedCarCount, Is.Zero, "Observer departures remove the previously reported parked car.");

            // Act and assert. Advance until the next parking bay enters the query.
            source.Advance(3.0);
            realm.Update();
            Ghost right = Car(realm, "parked-1");
            Assert.That(queries.ParkedCarCount, Is.EqualTo(1), "A later parking bay enters the same cached query.");
            Assert.That(right.transform.position.x, Is.EqualTo(3f).Within(0.001f));
            Assert.That(right.transform.position.z, Is.EqualTo(32f).Within(0.001f));
            Double3 rightPosition = right.GetComponent<Spatial>().Position;

            // Act and assert. Pass the second bay while its source position stays fixed.
            source.Advance(5.0);
            realm.Update();
            Assert.That(right.transform.position.z, Is.EqualTo(-8f).Within(0.001f));
            Assert.That(Double3.Distance(right.GetComponent<Spatial>().Position, rightPosition), Is.LessThan(0.000001));
            AssertOriginPose(origin);

            // Act and assert. Change speed and check travel distance.
            AssertTravelAfterSpeedChanges(source, realm, originSpatial);

            // Act and assert. Disable the setup and clear the query results.
            setup.gameObject.SetActive(false);
            Assert.That(queries.AvailableCarCount, Is.Zero);
            Assert.That(queries.ParkedCarCount, Is.Zero);
            Assert.That(queries.Bird, Is.Null);
            Assert.That(queries.BirdDistanceMeters, Is.Null);
            Assert.That(realm.Query().Count, Is.Zero);

            // Act and assert. Restart and repopulate the queries.
            setup.gameObject.SetActive(true);
            yield return null;
            yield return null;
            UseDirectPresentation(setup.Realm);
            Assert.That(setup.Realm, Is.Not.SameAs(realm));
            Assert.That(setup.Realm.Query().OfKind(CarKind).Count, Is.EqualTo(2));
            Assert.That(Car(setup.Realm, "parked-0").transform.position.z, Is.EqualTo(24f).Within(0.001f));
            Assert.That(queries.AvailableCarCount, Is.EqualTo(2));
            Assert.That(queries.ParkedCarCount, Is.EqualTo(1));
            Assert.That(queries.Bird, Is.Not.SameAs(bird));
            Assert.That(queries.BirdDistanceMeters, Is.EqualTo(System.Math.Sqrt(4 * 4 + 3.2 * 3.2)).Within(0.01));
        }

        /// <summary>
        /// Road markings follow actual reference travel, and large time jumps keep a bounded, level population.
        /// </summary>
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
            Assert.That(marking, Is.Not.Null);

            // Act. Move the source a short distance and let the scene update.
            source.Advance(0.25);
            setup.Realm.Update();
            yield return null;

            // Assert
            Assert.That(marking.localPosition.z, Is.EqualTo(-2f).Within(0.001f));

            // Act and assert. Jump forward and check that only nearby cars remain.
            source.Advance(3600.0);
            setup.Realm.Update();
            Assert.That(setup.Realm.Query().OfKind(CarKind).Count, Is.InRange(1, 2));
            Assert.That(setup.Realm.TryGetGhost(new Key("relative-world", CarKind, "parked-0"), out IGhost removed), Is.False);
            AssertOriginPose(Car(setup.Realm, "origin"));
            foreach (IGhost ghost in setup.Realm.Query().OfKind(CarKind))
            {
                Assert.That(((Ghost)ghost).transform.position.y,
                    Is.EqualTo(0f).Within(0.001f));
            }
        }

        /// <summary>
        /// The bird and its feet follow the moving reference, with trait-driven detach preserving the release pose and reattach
        /// retaining identities.
        /// </summary>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator RelativeWorld_BirdAndFeetMoveTogetherAndDetachToWorldPoses()
        {
            // Arrange
            yield return Load();
            Realm realm = Find<RealmSetup>().Realm;
            Emas.RelativeWorld.GeoSource source = Find<Emas.RelativeWorld.GeoSource>();
            Assert.That(realm.TryGetGhost(new Key("relative-world", Emas.RelativeWorld.GeoSource.BirdKind, "bird"),
                out IGhost entity), Is.True);
            Ghost bird = (Ghost)entity;
            Spatial spatial = bird.GetComponent<Spatial>();
            View view = bird.GetComponentInChildren<View>();
            Ghost leftFoot = Foot(realm, "bird-left-foot");
            Ghost rightFoot = Foot(realm, "bird-right-foot");
            View leftView = leftFoot.GetComponentInChildren<View>();
            View rightView = rightFoot.GetComponentInChildren<View>();

            // Assert. Check the initial bird and foot poses.
            Assert.That(leftView, Is.Not.Null);
            Assert.That(rightView, Is.Not.Null);
            AssertFeetAttached(bird, leftFoot, rightFoot);
            Assert.That(view, Is.Not.Null);
            Assert.That(Vector3.Distance(bird.transform.position, new Vector3(4f, 3.2f, 0f)), Is.LessThan(0.001f));
            Quaternion heading = bird.transform.rotation;
            Double3 worldPosition = spatial.Position;

            // Act and assert. Advance to a quarter turn.
            source.Advance(2.0);
            realm.Update();
            Assert.That(Vector3.Distance(bird.transform.position, new Vector3(0f, 3.2f, 4f)), Is.LessThan(0.001f));
            Assert.That(Quaternion.Angle(heading, bird.transform.rotation), Is.EqualTo(90f).Within(0.01f));
            Assert.That(Vector3.Dot(bird.transform.forward, Vector3.left), Is.GreaterThan(0.999f));
            AssertProjectedTarget(realm, bird, spatial);
            AssertFeetAttached(bird, leftFoot, rightFoot);
            AssertOriginPose(Car(realm, "origin"));

            // Act and assert. Complete the turn and preserve the bird view.
            source.Advance(6.0);
            realm.Update();
            Assert.That(Vector3.Distance(bird.transform.position, new Vector3(4f, 3.2f, 0f)), Is.LessThan(0.001f));
            Assert.That(Quaternion.Angle(heading, bird.transform.rotation), Is.LessThan(0.01f));
            Assert.That(Double3.Distance(spatial.Position, worldPosition), Is.EqualTo(64.0).Within(0.001));
            Assert.That(bird.GetComponentInChildren<View>(), Is.SameAs(view));
            AssertFeetAttached(bird, leftFoot, rightFoot);

            Vector3 releasePosition = leftFoot.transform.position;

            // Act and assert. Detach the feet at their current poses.
            source.SetBirdFeetAttached(false);
            realm.Update();
            Spatial leftSpatial = leftFoot.GetComponent<Spatial>();
            Spatial rightSpatial = rightFoot.GetComponent<Spatial>();
            Assert.That(leftSpatial.AttachedTo, Is.Null);
            Assert.That(rightSpatial.AttachedTo, Is.Null);
            Assert.That(Vector3.Distance(leftFoot.transform.position, releasePosition), Is.LessThan(0.001f));
            Double3 releasedWorldPosition = leftSpatial.Position;
            AssertProjectedTarget(realm, leftFoot, leftSpatial);
            AssertProjectedTarget(realm, rightFoot, rightSpatial);

            // Act and assert. Move the reference while the detached foot stays fixed in world space.
            source.Advance(1.0);
            realm.Update();
            Assert.That(leftSpatial.Position, Is.EqualTo(releasedWorldPosition));
            Assert.That(Vector3.Distance(leftFoot.transform.position, releasePosition), Is.EqualTo(8f).Within(0.001f));
            Assert.That(Vector3.Distance(leftFoot.transform.position, bird.transform.position), Is.GreaterThan(2f));
            AssertProjectedTarget(realm, leftFoot, leftSpatial);

            // Act and assert. Reattach the feet and reuse their roots and views.
            source.SetBirdFeetAttached(true);
            realm.Update();
            Assert.That(Foot(realm, "bird-left-foot"), Is.SameAs(leftFoot));
            Assert.That(Foot(realm, "bird-right-foot"), Is.SameAs(rightFoot));
            Assert.That(leftFoot.GetComponentInChildren<View>(), Is.SameAs(leftView));
            Assert.That(rightFoot.GetComponentInChildren<View>(), Is.SameAs(rightView));
            AssertFeetAttached(bird, leftFoot, rightFoot);
        }

        private static void AssertTravelAfterSpeedChanges(
            Emas.RelativeWorld.GeoSource source, Realm realm, Spatial originSpatial)
        {
            Double3 beforeSpeedChange = originSpatial.Position;
            // Change speed and check that future travel changes while the distance already travelled stays the same.
            Assert.Throws<System.ArgumentOutOfRangeException>(() => source.SpeedKilometersPerHour = -1);
            Assert.Throws<System.ArgumentOutOfRangeException>(() => source.SpeedKilometersPerHour = float.NaN);
            source.SpeedKilometersPerHour = 360;
            realm.Update();
            Assert.That(
                originSpatial.Position, Is.EqualTo(beforeSpeedChange), "Changing speed must not reinterpret past travel.");
            source.Advance(0.25);
            realm.Update();
            Assert.That(Double3.Distance(beforeSpeedChange, originSpatial.Position), Is.EqualTo(25).Within(0.001));
            Assert.That(
                Double3.Distance(originSpatial.Velocity, default(Double3)), Is.EqualTo(100).Within(0.001));
            Double3 stoppedPosition = originSpatial.Position;
            source.SpeedKilometersPerHour = 0;
            source.Advance(0.25);
            realm.Update();
            Assert.That(originSpatial.Position, Is.EqualTo(stoppedPosition));
            Assert.That(originSpatial.Velocity, Is.EqualTo(default(Double3)));
            source.SpeedKilometersPerHour = 28.8f;
        }

        private static void AssertProjectedTarget(Realm realm, Ghost target, Spatial spatial)
        {
            LocalProjection frame = FrameProjection(realm);
            Assert.That(frame.HasPosition, Is.True);
            Assert.That(frame.TryToUnityPosition(spatial.Position, out Vector3 expectedPosition), Is.True);
            Assert.That(Vector3.Distance(target.transform.position, expectedPosition), Is.LessThan(0.001f));
            Assert.That(
                Quaternion.Angle(target.transform.rotation,
                    frame.ToUnityRotation(spatial.Rotation, GeoPosition.FromEarthCentered(spatial.Position))),
                Is.LessThan(0.01f));
        }
    }
}
