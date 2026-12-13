using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Checks accepted pose channels, observation reads and live Spatial component changes.</summary>
    public sealed class ObservedSpatialPoseTests : SpatialTestFixture
    {
        /// <summary>Enabling Spatial applies input added after the Ghost was already tracked.</summary>
        [Test]
        public void LateSpatialComponent_AppliesStoredPositionWhenEnabled()
        {
            // Arrange. Add a disabled Spatial after the first Realm update has found no such component.
            TestGhost ghost = _source.Publish("late spatial");
            _realm.Update();
            Spatial spatial = ghost.gameObject.AddComponent<Spatial>();
            spatial.enabled = false;
            spatial.SetCartesianPosition(new Double3(2, 3, 5));
            _realm.Update();

            // Act
            spatial.enabled = true;
            _realm.Update();

            // Assert
            AssertPosition(ghost.transform.position, new Vector3(2, 3, 5));
        }

        /// <summary>Replacing a Spatial after capture drops the old result and lets the replacement publish.</summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("OldCaptureIgnored")]
        [TestCase("NewComponentUpdatesPosition")]
        public void ReplacedSpatialComponent_DiscardsOldProjection(string observation)
        {
            // Arrange. Warm up a pose and replace its component inside the reference's strategy callback.
            TestGhost ghost = _source.PublishPosition("target", new Double3(2, 3, 5));
            Spatial spatial = ghost.GetRequired<Spatial>();
            _realm.Update();
            spatial.SetCartesianPosition(new Double3(20, 30, 50));
            TestGhost reference = _source.PublishPosition("replacement reference", default);
            HalfSpeedExtrapolation strategy = new HalfSpeedExtrapolation();
            strategy.PositionObserved = context =>
            {
                strategy.PositionObserved = null;
                UnityEngine.Object.DestroyImmediate(spatial);
                spatial = ghost.gameObject.AddComponent<Spatial>();
                spatial.SetCartesianPosition(new Double3(7, 11, 13));
            };
            reference.gameObject.AddComponent<Extrapolation>().Strategy = strategy;
            _realm.ReferenceFrame = new ReferenceFrame { Source = SpatialSetup.Source(_realm, reference.Key) };
            SpatialSetup.For(_realm).Timing.ClockReference = _realm.ReferenceFrame.Source;

            // Act. Record the first pass with an obsolete capture and the next pass with the new component.
            _realm.Update();
            Vector3 afterOldCapture = ghost.transform.position;
            _realm.Update();

            // Assert
            switch (observation)
            {
                case "OldCaptureIgnored":
                    AssertPosition(afterOldCapture, new Vector3(2, 3, 5));
                    break;
                case "NewComponentUpdatesPosition":
                    AssertPosition(ghost.transform.position, new Vector3(7, 11, 13));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>
        /// Observed-pose diagnostics project accepted input through the presented reference, preserve custom attitude
        /// conventions, and leave prediction and filters untouched.
        /// </summary>
        /// <param name="representation">
        /// Zero for Cartesian NED, one for geographic attitude, or two for ECEF attitude with custom body axes.
        /// </param>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase(0, "TargetCanBeProjected")]
        [TestCase(0, "ReferenceCanBeRead")]
        [TestCase(0, "TargetCanBeRead")]
        [TestCase(0, "TargetCanBeReadAgain")]
        [TestCase(1, "TargetCanBeProjected")]
        [TestCase(1, "ReferenceCanBeRead")]
        [TestCase(1, "TargetCanBeRead")]
        [TestCase(1, "TargetCanBeReadAgain")]
        [TestCase(2, "TargetCanBeProjected")]
        [TestCase(2, "ReferenceCanBeRead")]
        [TestCase(2, "TargetCanBeRead")]
        [TestCase(2, "TargetCanBeReadAgain")]
        [TestCase(0, "ReferencePositionMatchesPresentation")]
        [TestCase(1, "ReferencePositionMatchesPresentation")]
        [TestCase(2, "ReferencePositionMatchesPresentation")]
        [TestCase(0, "ProjectsRawPosition")]
        [TestCase(1, "ProjectsRawPosition")]
        [TestCase(2, "ProjectsRawPosition")]
        [TestCase(0, "ProjectsRawRotation")]
        [TestCase(1, "ProjectsRawRotation")]
        [TestCase(2, "ProjectsRawRotation")]
        [TestCase(0, "RepeatedReadMatches")]
        [TestCase(1, "RepeatedReadMatches")]
        [TestCase(2, "RepeatedReadMatches")]
        [TestCase(0, "PositionRemainsIndependentOfPrediction")]
        [TestCase(1, "PositionRemainsIndependentOfPrediction")]
        [TestCase(2, "PositionRemainsIndependentOfPrediction")]
        [TestCase(0, "RotationRemainsIndependentOfPrediction")]
        [TestCase(1, "RotationRemainsIndependentOfPrediction")]
        [TestCase(2, "RotationRemainsIndependentOfPrediction")]
        [TestCase(0, "ReadPreservesPresentedPosition")]
        [TestCase(1, "ReadPreservesPresentedPosition")]
        [TestCase(2, "ReadPreservesPresentedPosition")]
        [TestCase(0, "ReadPreservesPresentedRotation")]
        [TestCase(1, "ReadPreservesPresentedRotation")]
        [TestCase(2, "ReadPreservesPresentedRotation")]
        public void ObservedPose_ProjectsRawInputThroughThePresentedReferenceWithoutMutation(
            int representation, string observation)
        {
            // Arrange. Test the same moving reference with Cartesian, geographic and ECEF input.
            GeoPosition origin = new GeoPosition(48, 11, 1200);
            GeoPosition targetLocation = new GeoPosition(48.001, 11.002, 1250);
            ReferenceFrame frame = new ReferenceFrame
            {
                Space = representation == 0 ? ReferenceSpace.Cartesian : ReferenceSpace.Geographic,
                Position = representation == 0 ? new Double3(1e9, 0, 0) : origin.ToEarthCentered(),
                Coordinates = representation == 0 ? CoordinateSystem.NorthEastDown : CoordinateSystem.Unity,
                MaxDistance = 5000
            };
            _realm.ReferenceFrame = frame;
            TestGhost reference = _source.Publish("observed reference");
            Spatial referenceSpatial = reference.gameObject.AddComponent<Spatial>();
            Timestamp time = new Timestamp(1000, 0);
            SetRepresentationPosition(
                referenceSpatial, representation, ProjectionTestValues.Source(_realm, frame).Position, time);
            referenceSpatial.SetSourceRotation(Quaternion.identity, time);
            Extrapolation referenceExtrapolation = reference.gameObject.AddComponent<Extrapolation>();
            referenceExtrapolation.MaximumExtrapolation = 0.1f;
            if (representation == 0)
            {
                referenceExtrapolation.GetComponent<Spatial>().SetCartesianVelocity(new Double3(100, 0, 0), time);
            }
            else
            {
                referenceExtrapolation.GetComponent<Spatial>().SetGeographicVelocity(new Double3(0, 100, 0), origin, time);
            }
            // Use slow filters so a new raw input is clearly different from the displayed pose.
            frame.Source = SpatialSetup.Source(_realm, reference.Key);
            SpatialSetup.For(_realm).Timing.ClockReference = frame.Source;
            TestGhost ghost = _source.Publish("observed target");
            Spatial spatial = ghost.gameObject.AddComponent<Spatial>();
            Extrapolation extrapolation = ghost.gameObject.AddComponent<Extrapolation>();
            extrapolation.MaximumExtrapolation = 0.1f;
            extrapolation.GetComponent<Spatial>().SetCartesianVelocity(new Double3(10, 0, 0), time);
            extrapolation.GetComponent<Spatial>().SetBodyAngularVelocity(new Double3(0, 0, 1), sampleTime: time);
            Smoothing smoothing = ghost.gameObject.AddComponent<Smoothing>();
            smoothing.PositionHalfLife = 10;
            smoothing.RotationHalfLife = 10;
            SetRepresentationPosition(
                spatial, representation,
                representation == 0
                    ? ProjectionTestValues.Source(_realm, frame).Position + new Double3(100, 200, -50)
                    : targetLocation.ToEarthCentered(),
                time);
            if (representation == 2)
            {
                ReferenceFrame local = new ReferenceFrame
                {
                    Space = ReferenceSpace.Geographic,
                    GeographicPosition = targetLocation,
                    FollowRotation = false
                };
                spatial.SetEarthCenteredRotation(
                    ProjectionTestValues.Local(_realm, local)
                        .ToEarthCenteredRotation(Quaternion.identity, CoordinateSystem.EastNorthUp),
                    CoordinateSystem.EastNorthUp, time);
            }
            else if (representation == 1)
            {
                spatial.SetGeographicRotation(0, 0, 0, time);
            }
            else
            {
                spatial.SetSourceRotation(Quaternion.identity, time);
            }
            Spatial observationClock = _source.Publish("observation clock").gameObject.AddComponent<Spatial>();
            SetRepresentationPosition(
                observationClock,
                representation,
                ProjectionTestValues.Source(_realm, frame).Position,
                new Timestamp(1002, 0));
            // Keep the frame origin and common clock independent while both provide the intended current time.
            SpatialSetup.For(_realm).Timing.ClockReference =
                SpatialSetup.Source(_realm, observationClock.GetComponent<Ghost>().Key);

            _realm.Update();

            // Give the filter a sudden new sample so raw and presented poses differ.
            time = new Timestamp(1001, 0);
            Double3 input = representation == 0
                ? ProjectionTestValues.Source(_realm, frame).Position + new Double3(150, 200, -50)
                : new GeoPosition(48.002, 11.002, 1250).ToEarthCentered();
            SetRepresentationPosition(spatial, representation, input, time);
            Quaternion localRotation = Quaternion.AngleAxis(75, Vector3.up) * Quaternion.AngleAxis(-20, Vector3.right);
            Quaternion expectedRotation;
            if (representation == 2)
            {
                ReferenceFrame local = new ReferenceFrame
                {
                    Space = ReferenceSpace.Geographic,
                    GeographicPosition = GeoPosition.FromEarthCentered(input),
                    FollowRotation = false
                };
                Quaternion earthRotation = ProjectionTestValues.Local(
                    _realm, local).ToEarthCenteredRotation(localRotation, CoordinateSystem.EastNorthUp);
                spatial.SetEarthCenteredRotation(earthRotation, CoordinateSystem.EastNorthUp, time);
                expectedRotation = ProjectionTestValues.Local(_realm, frame).ToUnityEarthCenteredRotation(
                    earthRotation, CoordinateSystem.EastNorthUp);
            }
            else if (representation == 1)
            {
                spatial.SetGeographicRotation(75, 20, 0, time);
                expectedRotation = ProjectionTestValues.Local(_realm, frame).ToUnityRotation(
                    localRotation, GeoPosition.FromEarthCentered(input));
            }
            else
            {
                spatial.SetSourceRotation(localRotation, time);
                expectedRotation = ProjectionTestValues.Local(_realm, frame).ToUnityRotation(localRotation);
            }

            _realm.Update();
            Vector3 presentedPosition = ghost.transform.position;
            Quaternion presentedRotation = ghost.transform.rotation;
            bool canProject = ProjectionTestValues.Local(_realm, frame)
                .TryToUnityPosition(input, out Vector3 expectedPosition);

            // Act. Read the raw pose through the current presentation twice.
            bool referenceRead = referenceSpatial.TryGetObservedUnityPose(out Pose referenceObservation);
            bool firstRead = spatial.TryGetObservedUnityPose(out Pose observed);
            bool secondRead = spatial.TryGetObservedUnityPose(out Pose repeated);

            // Assert. Diagnostics use the presented frame without changing the displayed pose.
            switch (observation)
            {
                case "TargetCanBeProjected":
                    Assert.That(canProject, Is.True);
                    break;
                case "ReferenceCanBeRead":
                    Assert.That(referenceRead, Is.True);
                    break;
                case "TargetCanBeRead":
                    Assert.That(firstRead, Is.True);
                    break;
                case "TargetCanBeReadAgain":
                    Assert.That(secondRead, Is.True);
                    break;
                case "ReferencePositionMatchesPresentation":
                    Assert.That(Vector3.Distance(referenceObservation.position, reference.transform.position),
                        Is.EqualTo(10).Within(0.002f));
                    break;
                case "ProjectsRawPosition":
                    AssertPosition(observed.position, expectedPosition, 0.002f);
                    break;
                case "ProjectsRawRotation":
                    AssertRotation(observed.rotation, expectedRotation);
                    break;
                case "RepeatedReadMatches":
                    Assert.That(repeated, Is.EqualTo(observed));
                    break;
                case "PositionRemainsIndependentOfPrediction":
                    Assert.That(Vector3.Distance(observed.position, presentedPosition), Is.GreaterThan(30));
                    break;
                case "RotationRemainsIndependentOfPrediction":
                    Assert.That(Quaternion.Angle(observed.rotation, presentedRotation), Is.GreaterThan(10));
                    break;
                case "ReadPreservesPresentedPosition":
                    Assert.That(ghost.transform.position, Is.EqualTo(presentedPosition));
                    break;
                case "ReadPreservesPresentedRotation":
                    Assert.That(ghost.transform.rotation, Is.EqualTo(presentedRotation));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>Hiding a debug pose by range leaves its raw observation available.</summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("OutOfRangeReadFails")]
        [TestCase("RetainsRawInput")]
        public void ObservedPose_RespectsRangeWithoutClearingInput(string observation)
        {
            // Arrange
            ReferenceFrame frame = new ReferenceFrame { Position = default, MaxDistance = 100 };
            _realm.ReferenceFrame = frame;
            Double3 position = new Double3(10, 0, 0);
            Spatial spatial = _source.PublishPosition("observed", position).GetRequired<Spatial>();
            _realm.Update();

            // Act
            frame.MaxDistance = 1;
            _realm.Update();
            bool visible = spatial.TryGetObservedUnityPose(out _);

            // Assert
            switch (observation)
            {
                case "OutOfRangeReadFails":
                    Assert.That(visible, Is.False);
                    break;
                case "RetainsRawInput":
                    Assert.That(spatial.Position, Is.EqualTo(position));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>Disabling Spatial gives the application transform control until Spatial is reenabled.</summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("DisabledObservationPosition")]
        [TestCase("DisabledObservationRotation")]
        [TestCase("EnabledPresentedPosition")]
        [TestCase("EnabledPresentedRotation")]
        public void DisabledSpatial_ReleasesIdentityPlacementUntilReenabled(string observation)
        {
            // Arrange
            TestGhost ghost = _source.PublishPosition("remote", new Double3(10, 20, 30));
            _realm.Update();
            Spatial spatial = ghost.GetRequired<Spatial>();
            spatial.enabled = false;
            Vector3 position = new Vector3(1, 2, 3);
            Quaternion rotation = Quaternion.Euler(10, 20, 30);
            ghost.transform.SetPositionAndRotation(position, rotation);

            // Act. Process the new source pose with and then without the application override.
            _source.PublishPosition("remote", new Double3(40, 50, 60));
            _source.PublishRotation("remote", Quaternion.identity);
            _realm.Update();
            Pose whileDisabled = new Pose(ghost.transform.position, ghost.transform.rotation);
            spatial.enabled = true;
            _realm.Update();

            // Assert
            switch (observation)
            {
                case "DisabledObservationPosition":
                    AssertPosition(whileDisabled.position, position);
                    break;
                case "DisabledObservationRotation":
                    AssertRotation(whileDisabled.rotation, rotation);
                    break;
                case "EnabledPresentedPosition":
                    AssertPosition(ghost.transform.position, new Vector3(40, 50, 60));
                    break;
                case "EnabledPresentedRotation":
                    AssertRotation(ghost.transform.rotation, Quaternion.identity);
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>A position-only update retains earlier attitude and application-specific articulation.</summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("PositionUpdates")]
        [TestCase("AttitudeRetained")]
        [TestCase("ArticulationRetained")]
        public void PartialPublication_PreservesAttitudeAndArticulation(string observation)
        {
            // Arrange. Seed independent position, attitude, and articulation.
            _realm.ReferenceFrame = new ReferenceFrame { Position = new Double3(1000, 0, 0) };
            TestGhost ghost = _source.PublishPosition("remote", new Double3(1005, 2, 3));
            Quaternion rotation = Quaternion.Euler(0, 45, 0);
            _source.PublishRotation("remote", rotation);
            _source.PublishArticulation("remote", 27);
            _realm.Update();

            // Act
            _source.PublishPosition("remote", new Double3(1006, 2, 3));
            _realm.Update();

            // Assert
            switch (observation)
            {
                case "PositionUpdates":
                    AssertPosition(ghost.transform.position, new Vector3(6, 2, 3));
                    break;
                case "AttitudeRetained":
                    AssertRotation(ghost.transform.rotation, rotation);
                    break;
                case "ArticulationRetained":
                    Assert.That(ghost.Articulation, Is.EqualTo(27));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }
    }
}
