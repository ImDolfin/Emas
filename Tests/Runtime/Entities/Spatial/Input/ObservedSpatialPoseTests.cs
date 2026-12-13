using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Checks accepted pose channels, observation reads and live Spatial component changes.</summary>
    public sealed class ObservedSpatialPoseTests : SpatialTestFixture
    {
        /// <summary>
        /// Projection observes Spatial added after activation and discards results for a component replaced during prediction.
        /// </summary>
        [Test]
        public void SpatialComponents_RemainLiveAcrossLateAdditionAndProjectionReplacement()
        {
            // Arrange. Create a tracked Ghost before adding Spatial.
            TestGhost ghost = _source.Publish("late spatial");
            _realm.Update();

            // Act. A previous missing lookup must not hide a component added while disabled.
            Spatial spatial = ghost.gameObject.AddComponent<Spatial>();
            spatial.enabled = false;
            spatial.SetCartesianPosition(new Double3(2, 3, 5));
            _realm.Update();

            // Assert. The disabled component releases placement.
            AssertPosition(ghost.transform.position, Vector3.zero);
            spatial.enabled = true;

            // Act and assert. Enabling the component applies its retained position.
            _realm.Update();
            AssertPosition(ghost.transform.position, new Vector3(2, 3, 5));

            // Act and assert. Replace the target after this pass has captured its input. The old result must not reach the
            // replacement.
            spatial.SetCartesianPosition(new Double3(20, 30, 50));
            TestGhost reference = _source.PublishPosition("replacement reference", default(Double3));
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
            _realm.Update();
            AssertPosition(ghost.transform.position, new Vector3(2, 3, 5));
            _realm.Update();
            AssertPosition(ghost.transform.position, new Vector3(7, 11, 13));
            Assert.That(spatial.TryGetObservedUnityPose(out Pose observed), Is.True);
            AssertPosition(observed.position, ghost.transform.position);
        }

        /// <summary>
        /// Observed-pose diagnostics project accepted input through the presented reference, preserve custom attitude
        /// conventions, and leave prediction and filters untouched.
        /// </summary>
        /// <param name="representation">
        /// Zero for Cartesian NED, one for geographic attitude, or two for ECEF attitude with custom body axes.
        /// </param>
        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        public void ObservedPose_ProjectsRawInputThroughThePresentedReferenceWithoutMutation(int representation)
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
            Assert.That(referenceSpatial.TryGetObservedUnityPose(out _), Is.False);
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

            // Act. Resolve the common clock and the initial pose.
            _realm.Update();

            // Assert. Observation reads use the presented reference for projection.
            Assert.That(referenceSpatial.TryGetObservedUnityPose(out Pose referenceObservation), Is.True);
            Assert.That(
                Vector3.Distance(referenceObservation.position, reference.transform.position),
                Is.EqualTo(10).Within(0.002f),
                "The followed Ghost's observation must use the predicted reference rather than pinning the raw marker to the "
                + "origin.");

            // Act. Publish a sudden pose change without resetting the filters.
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
            Assert.That(
                ProjectionTestValues.Local(_realm, frame)
                    .TryToUnityPosition(input, out Vector3 expectedPosition), Is.True);
            // Act and assert. Repeated debug reads return raw input without changing the displayed pose or sample time.
            for (int read = 0; read < 3; read++)
            {
                Assert.That(spatial.TryGetObservedUnityPose(out Pose observed), Is.True);
                AssertPosition(observed.position, expectedPosition, 0.002f);
                AssertRotation(observed.rotation, expectedRotation);
                Assert.That(Vector3.Distance(observed.position, presentedPosition), Is.GreaterThan(30));
                Assert.That(Quaternion.Angle(observed.rotation, presentedRotation), Is.GreaterThan(10));
                Assert.That(ghost.transform.position, Is.EqualTo(presentedPosition));
                Assert.That(ghost.transform.rotation, Is.EqualTo(presentedRotation));
                Assert.That(spatial.Position, Is.EqualTo(input));
                Assert.That(spatial.PositionTime, Is.EqualTo(time));
            }

            // Act and assert. Changing the range limit may hide the debug pose, but must keep the raw observation.
            frame.MaxDistance = 1;
            _realm.Update();
            Assert.That(spatial.TryGetObservedUnityPose(out _), Is.False);
            frame.MaxDistance = 5000;
            _realm.Update();
            Assert.That(spatial.TryGetObservedUnityPose(out _), Is.True);
        }

        /// <summary>
        /// Disabling Spatial lets the application position the root even without a reference frame.
        /// </summary>
        [Test]
        public void DisabledSpatial_ReleasesIdentityPlacementUntilReenabled()
        {
            // Arrange. Start with an available Spatial pose, then disable Spatial.
            TestGhost ghost = _source.PublishPosition("remote", new Double3(10, 20, 30));
            _realm.Update();
            Spatial spatial = ghost.GetComponent<Spatial>();
            spatial.enabled = false;
            Vector3 position = new Vector3(1, 2, 3);
            Quaternion rotation = Quaternion.Euler(10, 20, 30);
            ghost.transform.SetPositionAndRotation(position, rotation);
            _source.PublishPosition("remote", new Double3(40, 50, 60));
            _source.PublishRotation("remote", Quaternion.identity);

            // Act. Process more input while the application owns the transform.
            _realm.Update();

            // Assert. The application-written position and rotation remain intact.
            AssertPosition(ghost.transform.position, position);
            AssertRotation(ghost.transform.rotation, rotation);

            spatial.enabled = true;

            // Act and assert. Re-enabling Spatial applies the available pose.
            _realm.Update();
            AssertPosition(ghost.transform.position, new Vector3(40, 50, 60));
            AssertRotation(ghost.transform.rotation, Quaternion.identity);
        }

        /// <summary>
        /// Independent position, orientation and articulation packets do not reset unrelated state.
        /// </summary>
        [Test]
        public void PartialPublications_KeepIndependentSpatialAndArticulationState()
        {
            // Arrange. Set position first, then send rotation and application data in separate updates.
            _realm.ReferenceFrame = new ReferenceFrame { Position = new Double3(1000, 0, 0) };
            Double3 position = new Double3(1005, 2, 3);
            TestGhost ghost = _source.PublishPosition("remote", position);
            Quaternion initialRotation = Quaternion.Euler(0, 15, 0);
            ghost.transform.rotation = initialRotation;

            // Act. Apply the position-only update.
            _realm.Update();

            // Assert. A position-only observation preserves its existing transform rotation.
            Assert.That(ghost.GetComponent<Spatial>().HasRotation, Is.False);
            AssertRotation(ghost.transform.rotation, initialRotation);
            Quaternion rotation = Quaternion.Euler(0, 45, 0);
            _source.PublishRotation("remote", rotation);

            // Act and assert. Later attitude and articulation updates preserve the accepted position.
            _realm.Update();
            _source.PublishArticulation("remote", 27);
            _realm.Update();

            Spatial spatial = ghost.GetComponent<Spatial>();
            Assert.That(spatial.Position, Is.EqualTo(position));
            Assert.That(spatial.HasRotation, Is.True);
            AssertRotation(spatial.Rotation, rotation);
            AssertPosition(ghost.transform.position, new Vector3(5, 2, 3));
            AssertRotation(ghost.transform.rotation, rotation);
            Assert.That(ghost.Articulation, Is.EqualTo(27));

            _source.PublishPosition("remote", new Double3(1006, 2, 3));

            // Act and assert. A newer position leaves previously received attitude and articulation intact.
            _realm.Update();
            AssertPosition(ghost.transform.position, new Vector3(6, 2, 3));
            AssertRotation(ghost.transform.rotation, rotation);
            Assert.That(ghost.Articulation, Is.EqualTo(27));
        }
    }
}
