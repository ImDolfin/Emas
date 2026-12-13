using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Checks that attachments and requested views share their parent's composed presentation.</summary>
    public sealed class AttachmentPresentationTests : SpatialTestFixture
    {
        /// <summary>Attached and independent targets compose against the same smoothed geographic reference.</summary>
        [Test]
        public void Smoothing_GeographicReferenceAndAttachmentsSharePresentationPose()
        {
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
            Assert.That(Double3.Distance(presented, initial),
                Is.GreaterThan(0).And.LessThan(Double3.Distance(next, initial)));
            Assert.That(ProjectionTestValues.Local(_realm, frame)
                .TryToUnityPosition(targetInput, out Vector3 expectedTarget), Is.True);
            AssertPosition(target.transform.position, expectedTarget);
            AssertPosition(part.transform.position, reference.transform.position + reference.transform.rotation * offset);
        }

        /// <summary>Attached absolute packets drive neither the shared clock nor the child's prediction strategy.</summary>
        [Test]
        public void AttachedAbsoluteInput_DoesNotDriveClockOrPrediction()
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
            Assert.That(SpatialSetup.For(_realm).ProjectedTime, Is.Null);
            Assert.That(prediction.Calls, Is.Zero);
            AssertPosition(part.transform.position, new Vector3(11, 0, 0));
        }

        /// <summary>
        /// Views requested by arrival observers use one finalized predicted pose for the followed reference, parent and attached
        /// children.
        /// </summary>
        [Test]
        public void Manifest_FromArrivalObserversPreservesSharedAttachmentPresentation()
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
            Assert.That(arrivals, Is.EqualTo(4));
            Assert.That(presentationChanged, Is.False,
                "Creating views during update notifications must not advance individual roots beyond their shared projection.");
            AssertPosition(reference.transform.position, frame.UnityPosition);
            AssertPosition(left.transform.position, parent.transform.position + parent.transform.rotation * leftOffset);
            AssertPosition(right.transform.position, parent.transform.position + parent.transform.rotation * rightOffset);
            Assert.That(ActiveView(left), Is.Not.Null);
            Assert.That(ActiveView(right), Is.Not.Null);
        }

        /// <summary>A standalone manifestation request projects fresh input on the existing view.</summary>
        [Test]
        public void Manifest_ProjectsFreshInputOnTheExistingView()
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
            Assert.That(refreshed, Is.SameAs(existing));
            AssertPosition(ghost.transform.position, new Vector3(20, 0, 0));
        }
    }
}
