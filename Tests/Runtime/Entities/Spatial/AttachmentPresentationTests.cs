using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Tests
{
    /// <summary>Checks that attachments and requested views share their parent's composed presentation.</summary>
    public sealed class AttachmentPresentationTests : SpatialTestFixture
    {
        /// <summary>
        /// A geographic reference shares independently smoothed channels with its root; changing reference rotation treatment
        /// preserves coherent targets and attached parts through its transition.
        /// </summary>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator Smoothing_GeographicReferenceAndAttachmentsSharePresentationPose()
        {
            // Arrange. The followed root, a separate target and an attached part must all use the same smoothed reference.
            GeoPosition origin = new GeoPosition(52.520008, 13.404954, 40);
            ReferenceFrame frame = new ReferenceFrame
            {
                Space = ReferenceSpace.Geographic,
                Source = SpatialSetup.Source(_realm, new Key("simulation", SpatialKind, "reference"))
            };
            SpatialSetup.For(_realm).Timing.ClockReference = frame.Source;
            _realm.ReferenceFrame = frame;
            TestGhost reference = _source.PublishEarthCenteredPosition("reference", origin.ToEarthCentered());
            Spatial spatial = reference.GetComponent<Spatial>();
            Smoothing smoothing = reference.gameObject.AddComponent<Smoothing>();
            smoothing.PositionHalfLife = 2;
            smoothing.RotationHalfLife = 2;
            spatial.SetGeographicRotation(0, 0, 0);
            reference.gameObject.AddComponent<Extrapolation>();
            spatial.SetEarthCenteredVelocity(new Double3(0, 0, 0));
            TestGhost target = _source.PublishEarthCenteredPosition(
                "target", new GeoPosition(52.520108, 13.404954, 40).ToEarthCentered());
            target.gameObject.AddComponent<Smoothing>().PositionHalfLife = 2;
            TestGhost part = _source.Publish("part");
            Spatial partSpatial = part.gameObject.AddComponent<Spatial>();
            Smoothing partSmoothing = part.gameObject.AddComponent<Smoothing>();
            partSmoothing.PositionHalfLife = 2;
            partSmoothing.RotationHalfLife = 2;
            DistanceExtrapolation partModel = new DistanceExtrapolation();
            part.gameObject.AddComponent<Extrapolation>().Strategy = partModel;
            Timestamp ignoredPartTime = new Timestamp(999999, 0);
            partSpatial.SetEarthCenteredPosition(origin.ToEarthCentered() + new Double3(200, 0, 0), ignoredPartTime);
            partSpatial.SetSourceRotation(Quaternion.Euler(90, 0, 0), ignoredPartTime);
            partSpatial.SetEarthCenteredVelocity(new Double3(1000000, 0, 0), ignoredPartTime);
            partSpatial.SetBodyAngularVelocity(new Double3(10, 20, 30), CoordinateSystem.Unity, ignoredPartTime);
            Vector3 offset = new Vector3(2, 0, 0);
            partSpatial.Attach(reference.Key, offset);

            // Act. Update once to initialize the accepted pose.
            _realm.Update();

            // Assert. The first observation establishes the reference position.
            Assert.That(
                SpatialSetup.For(_realm).ProjectedTime,
                Is.Null,
                "An attached part's unused absolute timestamps must not drive the Realm clock.");

            Double3 input = new GeoPosition(52.520058, 13.404954, 40).ToEarthCentered();
            spatial.SetEarthCenteredPosition(input);
            spatial.SetGeographicRotation(90, 0, 0);

            // Act. Advance smoothing after changing the reference pose.
            yield return AdvanceSmoothing(0.08);

            // Assert. The followed origin, target, and attached part share the smoothed presentation.
            Assert.That(
                Double3.Distance(ProjectionTestValues.Source(_realm, frame).Position, origin.ToEarthCentered()),
                Is.GreaterThan(0));
            Assert.That(Double3.Distance(ProjectionTestValues.Source(_realm, frame).Position, input), Is.GreaterThan(0));
            Assert.That(spatial.Position, Is.EqualTo(input));
            Assert.That(
                Quaternion.Angle(Quaternion.identity, ProjectionTestValues.Source(_realm, frame).Rotation),
                Is.GreaterThan(0).And.LessThan(90));
            AssertPosition(reference.transform.position, frame.UnityPosition);
            AssertRotation(reference.transform.rotation, frame.UnityRotation);
            Assert.That(
                ProjectionTestValues.Local(_realm, frame)
                    .TryToUnityPosition(target.GetComponent<Spatial>().Position, out Vector3 targetPosition), Is.True);
            AssertPosition(target.transform.position, targetPosition);
            AssertPosition(part.transform.position, reference.transform.position + reference.transform.rotation * offset);

            // Act and assert. Change one filter while the other continues smoothing.
            smoothing.RotationHalfLife = 0;
            spatial.SetGeographicRotation(180, 0, 0);
            _realm.Update();
            yield return AdvanceSmoothing(0.3);
            AssertRotation(ProjectionTestValues.Source(_realm, frame).Rotation, spatial.Rotation);
            Assert.That(
                Double3.Distance(ProjectionTestValues.Source(_realm, frame).Position, input),
                Is.GreaterThan(0),
                "Changing reference rotation keeps position smoothing history.");
            Assert.That(
                ProjectionTestValues.Local(_realm, frame)
                    .TryToUnityPosition(target.GetComponent<Spatial>().Position, out targetPosition), Is.True);
            AssertPosition(target.transform.position, targetPosition);
            AssertPosition(part.transform.position, reference.transform.position + reference.transform.rotation * offset);

            frame.FollowRotation = false;
            smoothing.RotationHalfLife = 2;
            _realm.Update();
            spatial.SetGeographicRotation(270, 0, 0);
            yield return AdvanceSmoothing(0.04);
            ReferenceFrame cardinalFrame = new ReferenceFrame
            {
                Space = ReferenceSpace.Geographic,
                Position = ProjectionTestValues.Source(_realm, frame).Position
            };
            Assert.That(
                ProjectionTestValues.Local(_realm, cardinalFrame)
                    .TryToUnityPosition(target.GetComponent<Spatial>().Position, out targetPosition), Is.True);
            AssertPosition(target.transform.position, targetPosition, 0.001f);
            frame.FollowRotation = true;

            frame.UnityPosition = new Vector3(100, 2, 3);
            frame.UnityRotation = Quaternion.Euler(10, 20, 30);
            _realm.Update();
            AssertPosition(reference.transform.position, frame.UnityPosition);
            AssertRotation(reference.transform.rotation, frame.UnityRotation);
            AssertPosition(part.transform.position, reference.transform.position + reference.transform.rotation * offset);

            Assert.That(partModel.Calls, Is.Zero, "Attached parts must not evaluate prediction or packet-correction previews.");
            Assert.That(partSpatial.HasVelocity && partSpatial.HasAngularVelocity, Is.True);
            partSpatial.ClearVelocity();
            partSpatial.ClearAngularVelocity();
            partSpatial.SetEarthCenteredPosition(input);
            partSpatial.Detach();
            _realm.Update();
            Assert.That(
                ProjectionTestValues.Local(_realm, frame)
                    .TryToUnityPosition(input, out Vector3 releasePosition), Is.True);
            AssertPosition(part.transform.position, releasePosition);
            Assert.That(partModel.Calls, Is.GreaterThan(0), "Detaching resumes motion processing from current Spatial inputs.");
        }

        /// <summary>
        /// Views requested by arrival observers use one finalized predicted pose for the followed reference, parent and attached
        /// children; standalone requests still project fresh input.
        /// </summary>
        [Test]
        public void Manifest_FromArrivalObserversPreservesSharedAttachmentPresentation()
        {
            // Arrange. Request views in arrival callbacks. All roots must already be at their final positions for this update.
            RegisterView(observeEnable: true);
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
            bool sourceRequestReturnedView = false;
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
                    sourceRequestReturnedView = _realm.Manifest(parent) != null;
                };

                // Act. Process detection, projection, and the arrival callbacks in one update.
                _realm.Update();
            }

            // Assert. Arrival callbacks see complete attachment poses, and their view requests preserve them.
            Assert.That(sourceRequestReturnedView, Is.False, "Source-phase requests still wait for complete projection.");
            Assert.That(arrivals, Is.EqualTo(4));
            Assert.That(presentationChanged, Is.False,
                "Creating views during update notifications must not advance individual roots beyond their shared projection.");
            AssertPosition(reference.transform.position, frame.UnityPosition);
            AssertPosition(left.transform.position, parent.transform.position + parent.transform.rotation * leftOffset);
            AssertPosition(right.transform.position, parent.transform.position + parent.transform.rotation * rightOffset);
            foreach (TestGhost ghost in new[] { reference, parent, left, right })
            {
                Assert.That(ActiveView(ghost), Is.Not.Null);
                AssertPosition(ActiveView(ghost).GetComponent<EnableProbe>().PositionOnEnable, ghost.transform.position);
            }

            View existingView = ActiveView(parent);
            parent.GetComponent<Extrapolation>().enabled = false;
            parent.GetComponent<Smoothing>().enabled = false;
            Spatial parentSpatial = parent.GetComponent<Spatial>();
            parentSpatial.SetCartesianPosition(new Double3(1020, 0, 0));

            // Act and assert. Resetting presentation before a later request applies fresh data to the existing view.
            parentSpatial.ResetPresentation(); // This standalone request deliberately teleports to the fresh pose.
            Assert.That(_realm.Manifest(parent), Is.SameAs(existingView));
            Assert.That(
                ProjectionTestValues.Local(_realm, frame)
                    .TryToUnityPosition(parentSpatial.Position, out Vector3 immediatePosition), Is.True);
            AssertPosition(parent.transform.position, immediatePosition);
        }
    }
}
