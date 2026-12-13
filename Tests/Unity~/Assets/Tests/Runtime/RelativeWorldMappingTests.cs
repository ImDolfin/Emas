using System;
using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Tests.Samples
{
    /// <summary>Verifies the sample's relative mapping of cars, road travel and attached parts.</summary>
    public sealed class RelativeWorldMappingTests : RelativeWorldTestFixture
    {
        private static readonly string[] PassesStationaryCarsOnBothSidesChecks =
        {
            "InitialLeftPosition",
            "PassedLeftPosition",
            "LeftViewRetained",
            "LeftPositionProjection",
            "LeftRotationProjection",
            "LeftBayReleased",
            "NoParkedCarsAfterDeparture",
            "OriginOnlyAfterDeparture",
            "ParkedCarCountAfterArrival",
            "InitialRightOffset",
            "InitialRightDistance",
            "PassedRightPosition",
            "CarsStayFixedInSource",
            "OriginPosition",
            "OriginHeading"
        };

        private static readonly string[] SpeedChangesPreserveTravelChecks =
        {
            "InitialTravel",
            "SpeedChangeDoesNotMoveOrigin",
            "NewSpeedTravel",
            "NewSpeedVelocity",
            "StopHoldsPosition",
            "StopClearsVelocity"
        };

        private static readonly string[] QueryConsumersFollowRealmRestartChecks =
        {
            "UnboundNoCars",
            "UnboundNoParkedCars",
            "UnboundNoBird",
            "UnboundNoBirdDistance",
            "ReboundCarCount",
            "ReboundParkedCount",
            "ReboundNewBird",
            "ReboundBirdKind",
            "ReboundBirdDistance"
        };

        private static readonly string[] RoadTracksTravelWithoutAccumulatingPassedCarsChecks =
        {
            "RoadMarkingMoves",
            "BoundsTrackedCars",
            "OriginalBayReleased",
            "CarsStayAtRoadHeight"
        };

        private static readonly string[] BirdAndFeetMoveTogetherAndDetachToWorldPosesChecks =
        {
            "InitialBirdPosition",
            "QuarterTurnPosition",
            "QuarterTurnAngle",
            "QuarterTurnDirection",
            "FullTurnPosition",
            "FullTurnHeading",
            "FullTurnTravel",
            "BirdViewRetained",
            "FeetDetach",
            "DetachPreservesPose",
            "DetachedFootStaysFixed",
            "DetachedFootMovesRelativeToOrigin",
            "DetachedFootSeparates",
            "PositionProjection",
            "RotationProjection",
            "LeftFootRetained",
            "RightFootRetained",
            "LeftFootViewRetained",
            "RightFootViewRetained",
            "FeetReattachToBird",
            "FootOffsets",
            "FootHeadings",
            "FootSceneParents"
        };

        /// <summary>Stationary roadside cars pass on alternating sides and leave the parked-car query.</summary>
        /// <param name="check">The observed result to verify.</param>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator RelativeWorld_PassesStationaryCarsOnBothSides(
            [ValueSource(nameof(PassesStationaryCarsOnBothSidesChecks))] string check)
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

            if (check == "InitialLeftPosition")
            {
                Assert.That(Vector3.Distance(leftBeforePass, new Vector3(-6, 0, 24)), Is.LessThan(0.001f));
                yield break;
            }

            // Act. Pass the first bay, leave its tracking range and pass the next bay.
            source.Advance(5.0);
            realm.Update();
            Vector3 leftAfterPass = left.transform.position;
            double leftSourceTravel = Double3.Distance(leftSpatial.Position, leftSourcePosition);
            View leftViewAfterPass = left.GetComponentInChildren<View>();
            var leftProjectionError = ProjectionError(realm, left, leftSpatial);

            switch (check)
            {
                case "PassedLeftPosition":
                    Assert.That(Vector3.Distance(leftAfterPass, new Vector3(-6, 0, -16)), Is.LessThan(0.001f));
                    yield break;
                case "LeftViewRetained":
                    Assert.That(leftViewAfterPass, Is.SameAs(leftView).And.Not.Null);
                    yield break;
                case "LeftPositionProjection":
                    Assert.That(leftProjectionError.Position, Is.LessThan(0.001f));
                    yield break;
                case "LeftRotationProjection":
                    Assert.That(leftProjectionError.Rotation, Is.LessThan(0.01f));
                    yield break;
            }

            source.Advance(1.0);
            realm.Update();
            bool leftStillTracked = realm.TryGetGhost(new Key("relative-world", CarKind, "parked-0"), out _);
            int parkedAfterDeparture = queries.ParkedCarCount;
            int carsAfterDeparture = queries.AvailableCarCount;

            switch (check)
            {
                case "LeftBayReleased":
                    Assert.That(leftStillTracked, Is.False);
                    yield break;
                case "NoParkedCarsAfterDeparture":
                    Assert.That(parkedAfterDeparture, Is.Zero);
                    yield break;
                case "OriginOnlyAfterDeparture":
                    Assert.That(carsAfterDeparture, Is.EqualTo(1));
                    yield break;
            }

            source.Advance(3.0);
            realm.Update();
            Ghost right = Car(realm, "parked-1");
            Spatial rightSpatial = right.GetRequired<Spatial>();
            Vector3 rightBeforePass = right.transform.position;
            Double3 rightSourcePosition = rightSpatial.Position;
            int parkedAfterArrival = queries.ParkedCarCount;

            switch (check)
            {
                case "ParkedCarCountAfterArrival":
                    Assert.That(parkedAfterArrival, Is.EqualTo(1));
                    yield break;
                case "InitialRightOffset":
                    Assert.That(rightBeforePass.x, Is.EqualTo(3).Within(0.001f));
                    yield break;
                case "InitialRightDistance":
                    Assert.That(rightBeforePass.z, Is.EqualTo(32).Within(0.001f));
                    yield break;
            }
            source.Advance(5.0);
            realm.Update();

            // Assert
            switch (check)
            {
                case "PassedRightPosition":
                    Assert.That(right.transform.position.z, Is.EqualTo(-8).Within(0.001f));
                    break;
                case "CarsStayFixedInSource":
                    Assert.That(new[] { leftSourceTravel, Double3.Distance(rightSpatial.Position, rightSourcePosition) },
                        Is.All.LessThan(0.000001));
                    break;
                case "OriginPosition":
                    Assert.That(origin.transform.position.sqrMagnitude, Is.LessThan(0.000001f));
                    break;
                case "OriginHeading":
                    Assert.That(Quaternion.Angle(origin.transform.rotation, Quaternion.identity), Is.LessThan(0.01f));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
            }
        }

        /// <summary>Changing speed preserves accumulated distance and applies the new speed only to future motion.</summary>
        /// <param name="check">The observed result to verify.</param>
        /// <returns>An iterator that loads the authored sample.</returns>
        [UnityTest]
        public IEnumerator RelativeWorld_SpeedChangesPreserveTravel(
            [ValueSource(nameof(SpeedChangesPreserveTravelChecks))] string check)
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

            if (check == "InitialTravel")
            {
                Assert.That(Double3.Distance(start, beforeChange), Is.EqualTo(40).Within(0.001));
                yield break;
            }

            // Act. Try an invalid speed, drive at the new speed and stop.
            source.SpeedKilometersPerHour = 360;
            realm.Update();
            Double3 afterChange = spatial.Position;

            if (check == "SpeedChangeDoesNotMoveOrigin")
            {
                Assert.That(afterChange, Is.EqualTo(beforeChange));
                yield break;
            }
            source.Advance(0.25);
            realm.Update();
            Double3 beforeStop = spatial.Position;
            double speed = Double3.Distance(spatial.Velocity, default);

            switch (check)
            {
                case "NewSpeedTravel":
                    Assert.That(Double3.Distance(beforeChange, beforeStop), Is.EqualTo(25).Within(0.001));
                    yield break;
                case "NewSpeedVelocity":
                    Assert.That(speed, Is.EqualTo(100).Within(0.001));
                    yield break;
            }
            source.SpeedKilometersPerHour = 0;
            source.Advance(0.25);
            realm.Update();

            // Assert
            switch (check)
            {
                case "StopHoldsPosition":
                    Assert.That(spatial.Position, Is.EqualTo(beforeStop));
                    break;
                case "StopClearsVelocity":
                    Assert.That(spatial.Velocity, Is.EqualTo(default(Double3)));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
            }
        }

        /// <summary>The sample's query consumers release their matches and bind to the restarted scene.</summary>
        /// <param name="check">The observed result to verify.</param>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator RelativeWorld_QueryConsumersFollowRealmRestart(
            [ValueSource(nameof(QueryConsumersFollowRealmRestartChecks))] string check)
        {
            // Arrange
            yield return Load();
            RealmSetup setup = Find<RealmSetup>();
            Emas.RelativeWorld.GeoQueryExample queries = Find<Emas.RelativeWorld.GeoQueryExample>();
            IGhost bird = queries.Bird;

            // Act
            setup.gameObject.SetActive(false);
            var unbound = (queries.AvailableCarCount, queries.ParkedCarCount, queries.Bird, queries.BirdDistanceMeters);

            switch (check)
            {
                case "UnboundNoCars":
                    Assert.That(unbound.AvailableCarCount, Is.Zero);
                    yield break;
                case "UnboundNoParkedCars":
                    Assert.That(unbound.ParkedCarCount, Is.Zero);
                    yield break;
                case "UnboundNoBird":
                    Assert.That(unbound.Bird, Is.Null);
                    yield break;
                case "UnboundNoBirdDistance":
                    Assert.That(unbound.BirdDistanceMeters, Is.Null);
                    yield break;
            }
            setup.gameObject.SetActive(true);
            yield return null;
            yield return null;
            UseDirectPresentation(setup.Realm);

            // Assert
            switch (check)
            {
                case "ReboundCarCount":
                    Assert.That(queries.AvailableCarCount, Is.EqualTo(2));
                    break;
                case "ReboundParkedCount":
                    Assert.That(queries.ParkedCarCount, Is.EqualTo(1));
                    break;
                case "ReboundNewBird":
                    Assert.That(queries.Bird, Is.Not.SameAs(bird).And.Not.Null);
                    break;
                case "ReboundBirdKind":
                    Assert.That(queries.Bird.Key.Kind, Is.EqualTo(Emas.RelativeWorld.GeoSource.BirdKind));
                    break;
                case "ReboundBirdDistance":
                    Assert.That(queries.BirdDistanceMeters, Is.EqualTo(Math.Sqrt(4 * 4 + 3.2 * 3.2)).Within(0.01));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
            }
        }

        /// <summary>Road markings follow actual travel and large jumps retain only nearby cars.</summary>
        /// <param name="check">The observed result to verify.</param>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator RelativeWorld_RoadTracksTravelWithoutAccumulatingPassedCars(
            [ValueSource(nameof(RoadTracksTravelWithoutAccumulatingPassedCarsChecks))] string check)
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

            if (check == "RoadMarkingMoves")
            {
                Assert.That(markingAfterTravel, Is.EqualTo(-2f).Within(0.001f));
                yield break;
            }
            source.Advance(3600.0);
            setup.Realm.Update();
            Query cars = setup.Realm.Query().OfKind(CarKind);
            bool originalBayRemained = setup.Realm.TryGetGhost(new Key("relative-world", CarKind, "parked-0"), out _);

            // Assert
            switch (check)
            {
                case "BoundsTrackedCars":
                    Assert.That(cars.Count, Is.InRange(1, 2));
                    break;
                case "OriginalBayReleased":
                    Assert.That(originalBayRemained, Is.False);
                    break;
                case "CarsStayAtRoadHeight":
                    Assert.That(cars.Cast<Ghost>().Select(ghost => ghost.transform.position.y),
                        Is.All.EqualTo(0f).Within(0.001f));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
            }
        }

        /// <summary>The bird turns with its feet, whose detached positions stay fixed until reattachment.</summary>
        /// <param name="check">The observed result to verify.</param>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator RelativeWorld_BirdAndFeetMoveTogetherAndDetachToWorldPoses(
            [ValueSource(nameof(BirdAndFeetMoveTogetherAndDetachToWorldPosesChecks))] string check)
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

            if (check == "InitialBirdPosition")
            {
                Assert.That(Vector3.Distance(initialPosition, new Vector3(4, 3.2f, 0)), Is.LessThan(0.001f));
                yield break;
            }

            // Act. Turn, detach the feet, move the reference and reattach them.
            source.Advance(2.0);
            realm.Update();
            Vector3 quarterPosition = bird.transform.position;
            Quaternion quarterHeading = bird.transform.rotation;
            float leftward = Vector3.Dot(bird.transform.forward, Vector3.left);
            var birdProjectionError = ProjectionError(realm, bird, spatial);

            switch (check)
            {
                case "QuarterTurnPosition":
                    Assert.That(Vector3.Distance(quarterPosition, new Vector3(0, 3.2f, 4)), Is.LessThan(0.001f));
                    yield break;
                case "QuarterTurnAngle":
                    Assert.That(Quaternion.Angle(initialHeading, quarterHeading), Is.EqualTo(90).Within(0.01f));
                    yield break;
                case "QuarterTurnDirection":
                    Assert.That(leftward, Is.GreaterThan(0.999f));
                    yield break;
            }

            source.Advance(6.0);
            realm.Update();
            Vector3 fullTurnPosition = bird.transform.position;
            Quaternion fullTurnHeading = bird.transform.rotation;
            double worldTravel = Double3.Distance(spatial.Position, worldPosition);

            switch (check)
            {
                case "FullTurnPosition":
                    Assert.That(Vector3.Distance(fullTurnPosition, initialPosition), Is.LessThan(0.001f));
                    yield break;
                case "FullTurnHeading":
                    Assert.That(Quaternion.Angle(initialHeading, fullTurnHeading), Is.LessThan(0.01f));
                    yield break;
                case "FullTurnTravel":
                    Assert.That(worldTravel, Is.EqualTo(64).Within(0.001));
                    yield break;
            }

            Vector3 releasePosition = leftFoot.transform.position;
            source.SetBirdFeetAttached(false);
            realm.Update();
            Spatial leftSpatial = leftFoot.GetRequired<Spatial>();
            Spatial rightSpatial = rightFoot.GetRequired<Spatial>();
            var detachedParents = (leftSpatial.AttachedTo, rightSpatial.AttachedTo);
            Vector3 released = leftFoot.transform.position;
            Double3 releasedWorldPosition = leftSpatial.Position;
            var rightProjectionError = ProjectionError(realm, rightFoot, rightSpatial);

            switch (check)
            {
                case "FeetDetach":
                    Assert.That(detachedParents, Is.EqualTo(((Key?)null, (Key?)null)));
                    yield break;
                case "DetachPreservesPose":
                    Assert.That(Vector3.Distance(released, releasePosition), Is.LessThan(0.001f));
                    yield break;
            }

            source.Advance(1.0);
            realm.Update();
            Double3 movedWorldPosition = leftSpatial.Position;
            Vector3 movedPosition = leftFoot.transform.position;
            float distanceFromBird = Vector3.Distance(movedPosition, bird.transform.position);
            var leftProjectionError = ProjectionError(realm, leftFoot, leftSpatial);

            switch (check)
            {
                case "DetachedFootStaysFixed":
                    Assert.That(movedWorldPosition, Is.EqualTo(releasedWorldPosition));
                    yield break;
                case "DetachedFootMovesRelativeToOrigin":
                    Assert.That(Vector3.Distance(movedPosition, releasePosition), Is.EqualTo(8).Within(0.001f));
                    yield break;
                case "DetachedFootSeparates":
                    Assert.That(distanceFromBird, Is.GreaterThan(2f));
                    yield break;
                case "PositionProjection":
                    Assert.That(
                        new[] { birdProjectionError.Position, rightProjectionError.Position, leftProjectionError.Position },
                        Is.All.LessThan(0.001f));
                    yield break;
                case "RotationProjection":
                    Assert.That(
                        new[] { birdProjectionError.Rotation, rightProjectionError.Rotation, leftProjectionError.Rotation },
                        Is.All.LessThan(0.01f));
                    yield break;
            }

            source.SetBirdFeetAttached(true);
            realm.Update();

            // Assert
            if (check == "BirdViewRetained")
            {
                Assert.That(bird.GetComponentInChildren<View>(), Is.SameAs(view).And.Not.Null);
                yield break;
            }
            switch (check)
            {
                case "LeftFootRetained":
                    Assert.That(Foot(realm, "bird-left-foot"), Is.SameAs(leftFoot));
                    break;
                case "RightFootRetained":
                    Assert.That(Foot(realm, "bird-right-foot"), Is.SameAs(rightFoot));
                    break;
                case "LeftFootViewRetained":
                    Assert.That(leftFoot.GetComponentInChildren<View>(), Is.SameAs(leftView).And.Not.Null);
                    break;
                case "RightFootViewRetained":
                    Assert.That(rightFoot.GetComponentInChildren<View>(), Is.SameAs(rightView).And.Not.Null);
                    break;
                case "FeetReattachToBird":
                    Assert.That(new[] { leftFoot, rightFoot }.Select(foot => foot.GetRequired<Spatial>().AttachedTo),
                        Is.All.EqualTo(bird.Key));
                    break;
                case "FootOffsets":
                    Assert.That(new[] { FootOffsetError(bird, leftFoot, -0.085f), FootOffsetError(bird, rightFoot, 0.085f) },
                        Is.All.LessThan(0.0001f));
                    break;
                case "FootHeadings":
                    Assert.That(new[] { leftFoot, rightFoot }.Select(foot =>
                        Quaternion.Angle(foot.transform.rotation, bird.transform.rotation)), Is.All.LessThan(0.01f));
                    break;
                case "FootSceneParents":
                    Assert.That(new[] { leftFoot, rightFoot }.Select(foot => foot.transform.parent),
                        Is.All.SameAs(bird.transform.parent));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
            }
        }

        /// <summary>The source rejects a negative speed.</summary>
        /// <returns>An iterator that loads the authored scene.</returns>
        [UnityTest]
        public IEnumerator Speed_RejectsNegativeValue()
        {
            yield return Load();
            Emas.RelativeWorld.GeoSource source = Find<Emas.RelativeWorld.GeoSource>();

            Assert.Throws<ArgumentOutOfRangeException>(() => source.SpeedKilometersPerHour = -1);
        }

        private static float FootOffsetError(Ghost bird, Ghost foot, float side)
        {
            Vector3 offset = Quaternion.Inverse(bird.transform.rotation) * (foot.transform.position - bird.transform.position);
            return Vector3.Distance(offset, new Vector3(side, -0.09f, 0.02f));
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
