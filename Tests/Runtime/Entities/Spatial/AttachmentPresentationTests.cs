using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Checks that attachments and requested views share their parent's composed presentation.</summary>
    public sealed class AttachmentPresentationTests : SpatialTestFixture
    {
        /// <summary>Attached and independent targets compose against the same smoothed geographic reference.</summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("ReferencePoseInterpolates")]
        [TestCase("PeerPositionCanBeProjected")]
        [TestCase("PeerUsesSmoothedReference")]
        [TestCase("AttachmentUsesSmoothedReference")]
        public void Smoothing_GeographicReferenceAndAttachmentsSharePresentationPose(string observation)
        {
            bool checkedObservation = false;

            // Arrange. Seed a followed reference, a separate target, and an attached part.
            SimulatedTimeSource clock = ReplaceRealmWithSimulatedClock();
            GeoPosition origin = new GeoPosition(52.520008, 13.404954, 40);
            Double3 initial = origin.ToEarthCentered();
            TestGhost reference = _source.PublishEarthCenteredPosition("reference", initial);
            Spatial referenceSpatial = reference.GetRequired<Spatial>();
            Smoothing smoothing = reference.gameObject.AddComponent<Smoothing>();
            smoothing.PositionHalfLife = 2;
            smoothing.RotationHalfLife = 2;
            referenceSpatial.SetGeographicRotation(0, 0, 0);
            ReferenceFrame frame = new ReferenceFrame
            {
                Space = ReferenceSpace.Geographic,
                Source = SpatialSetup.Source(_realm, reference.Key)
            };
            _realm.ReferenceFrame = frame;
            Double3 targetInput = new GeoPosition(52.520108, 13.404954, 40).ToEarthCentered();
            TestGhost target = _source.PublishEarthCenteredPosition("target", targetInput);
            TestGhost part = _source.Publish("part");
            Vector3 offset = new Vector3(2, 0, 0);
            part.gameObject.AddComponent<Spatial>().Attach(reference.Key, offset);
            _realm.Update();
            Double3 next = new GeoPosition(52.520058, 13.404954, 40).ToEarthCentered();

            // Act. Advance one smoothing step after changing both reference channels.
            clock.ElapsedTime = 0.08d;
            referenceSpatial.SetEarthCenteredPosition(next);
            referenceSpatial.SetGeographicRotation(90, 0, 0);
            _realm.Update();

            // Assert. All three roots use the same in-between reference.
            Double3 presented = ProjectionTestValues.Source(_realm, frame).Position;
            if (observation == "ReferencePoseInterpolates")
            {
                checkedObservation = true;
                Assert.That(Double3.Distance(presented, initial),
                    Is.GreaterThan(0).And.LessThan(Double3.Distance(next, initial)));
            }
            bool canProject = ProjectionTestValues.Local(_realm, frame)
                .TryToUnityPosition(targetInput, out Vector3 expectedTarget);
            switch (observation)
            {
                case "PeerPositionCanBeProjected":
                    checkedObservation = true;
                    Assert.That(canProject, Is.True);
                    break;
                case "PeerUsesSmoothedReference":
                    checkedObservation = true;
                    AssertPosition(target.transform.position, expectedTarget);
                    break;
                case "AttachmentUsesSmoothedReference":
                    checkedObservation = true;
                    AssertPosition(
                        part.transform.position,
                        reference.transform.position + reference.transform.rotation * offset);
                    break;
            }

            if (!checkedObservation)
            {
                throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>Attached absolute packets drive neither the shared clock nor the child's prediction strategy.</summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("ProjectedTimeStaysUnset")]
        [TestCase("StrategyIsSkipped")]
        [TestCase("AttachmentUsesParentPose")]
        public void AttachedAbsoluteInput_DoesNotDriveClockOrPrediction(string observation)
        {
            // Arrange
            TestGhost parent = _source.PublishPosition("parent", new Double3(10, 0, 0));
            TestGhost part = _source.Publish("part");
            Spatial spatial = part.gameObject.AddComponent<Spatial>();
            DistanceExtrapolation prediction = new DistanceExtrapolation();
            part.gameObject.AddComponent<Extrapolation>().Strategy = prediction;
            spatial.Attach(parent.Key, Vector3.right);
            spatial.SetCartesianPosition(new Double3(500, 0, 0), new Timestamp(1000, 0));

            // Act
            _realm.Update();

            // Assert. Placement comes from the attachment while the unused sample is excluded from processing.
            switch (observation)
            {
                case "ProjectedTimeStaysUnset":
                    Assert.That(SpatialSetup.For(_realm).ProjectedTime, Is.Null);
                    break;
                case "StrategyIsSkipped":
                    Assert.That(prediction.Calls, Is.Zero);
                    break;
                case "AttachmentUsesParentPose":
                    AssertPosition(part.transform.position, new Vector3(11, 0, 0));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>
        /// Views requested by arrival observers use one finalized predicted pose for the followed reference, parent and attached
        /// children.
        /// </summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("AllArrivalsAreReported")]
        [TestCase("ViewCreationPreservesProjection")]
        [TestCase("ReferenceUsesFrameOrigin")]
        [TestCase("LeftUsesParentPose")]
        [TestCase("RightUsesParentPose")]
        [TestCase("LeftViewManifests")]
        [TestCase("RightViewManifests")]
        public void Manifest_FromArrivalObserversPreservesSharedAttachmentPresentation(string observation)
        {
            // Arrange. Request views in arrival callbacks. All roots must already be at their final positions for this update.
            RegisterView();
            ReferenceFrame frame = new ReferenceFrame
            {
                Source = SpatialSetup.Source(_realm, new Key("simulation", SpatialKind, "reference"))
            };
            SpatialSetup.For(_realm).Timing.ClockReference = frame.Source;
            _realm.ReferenceFrame = frame;
            TestGhost reference = null;
            TestGhost parent = null;
            TestGhost left = null;
            TestGhost right = null;
            Vector3 leftOffset = new Vector3(-0.085f, -0.09f, 0.02f);
            Vector3 rightOffset = new Vector3(0.085f, -0.09f, 0.02f);
            int arrivals = 0;
            bool presentationChanged = false;
            using (_realm.Query().OnAvailable(ghost =>
            {
                Double3 referencePosition = ProjectionTestValues.Source(_realm, frame).Position;
                Vector3 parentPosition = parent.transform.position;
                Vector3 leftPosition = left.transform.position;
                Vector3 rightPosition = right.transform.position;
                _realm.Manifest(ghost);
                presentationChanged |= ProjectionTestValues.Source(_realm, frame).Position != referencePosition
                    || !parent.transform.position.Equals(parentPosition)
                    || !left.transform.position.Equals(leftPosition)
                    || !right.transform.position.Equals(rightPosition);
                arrivals++;
            }))
            {
                _source.NextUpdate = () =>
                {
                    reference = _source.PublishPosition("reference", new Double3(1000, 0, 0));
                    reference.gameObject.AddComponent<Extrapolation>().GetComponent<Spatial>()
                        .SetCartesianVelocity(new Double3(2, 0, 0));
                    reference.gameObject.AddComponent<Smoothing>().PositionHalfLife = 0.08f;
                    left = _source.Publish("left");
                    left.gameObject.AddComponent<Spatial>().Attach(new Key("simulation", SpatialKind, "parent"), leftOffset);
                    right = _source.Publish("right");
                    right.gameObject.AddComponent<Spatial>().Attach(new Key("simulation", SpatialKind, "parent"), rightOffset);
                    parent = _source.PublishPosition("parent", new Double3(1010, 0, 0));
                    parent.GetComponent<Spatial>().SetSourceRotation(Quaternion.Euler(10, 35, 7));
                    parent.gameObject.AddComponent<Extrapolation>().GetComponent<Spatial>()
                        .SetCartesianVelocity(new Double3(8, 0, 0));
                    Smoothing smoothing = parent.gameObject.AddComponent<Smoothing>();
                    smoothing.PositionHalfLife = 0.08f;
                    smoothing.RotationHalfLife = 0.04f;
                };

                // Act. Process detection, projection, and the arrival callbacks in one update.
                _realm.Update();
            }

            // Assert. Arrival callbacks see complete attachment poses, and their view requests preserve them.
            switch (observation)
            {
                case "AllArrivalsAreReported":
                    Assert.That(arrivals, Is.EqualTo(4));
                    break;
                case "ViewCreationPreservesProjection":
                    Assert.That(presentationChanged, Is.False,
                        "Creating views during update notifications must preserve their shared projection.");
                    break;
                case "ReferenceUsesFrameOrigin":
                    AssertPosition(reference.transform.position, frame.UnityPosition);
                    break;
                case "LeftUsesParentPose":
                    AssertPosition(left.transform.position, parent.transform.position + parent.transform.rotation * leftOffset);
                    break;
                case "RightUsesParentPose":
                    AssertPosition(
                        right.transform.position,
                        parent.transform.position + parent.transform.rotation * rightOffset);
                    break;
                case "LeftViewManifests":
                    Assert.That(ActiveView(left), Is.Not.Null);
                    break;
                case "RightViewManifests":
                    Assert.That(ActiveView(right), Is.Not.Null);
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>A standalone manifestation request projects fresh input on the existing view.</summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("ViewIsReused")]
        [TestCase("PoseUsesFreshInput")]
        public void Manifest_ProjectsFreshInputOnTheExistingView(string observation)
        {
            // Arrange. Manifest an available root and stage a replacement pose.
            RegisterView();
            TestGhost ghost = _source.PublishPosition("target", new Double3(10, 0, 0));
            _realm.Update();
            View existing = _realm.Manifest(ghost);
            Spatial spatial = ghost.GetRequired<Spatial>();
            spatial.SetCartesianPosition(new Double3(20, 0, 0));
            spatial.ResetPresentation();

            // Act
            View refreshed = _realm.Manifest(ghost);

            // Assert
            switch (observation)
            {
                case "ViewIsReused":
                    Assert.That(refreshed, Is.SameAs(existing));
                    break;
                case "PoseUsesFreshInput":
                    AssertPosition(ghost.transform.position, new Vector3(20, 0, 0));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }
    }
}
