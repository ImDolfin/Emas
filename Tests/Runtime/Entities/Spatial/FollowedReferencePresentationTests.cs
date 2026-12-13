using System;
using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Tests
{
    /// <summary>Checks followed-reference startup, loss and presentation of retained attitudes.</summary>
    public sealed class FollowedReferencePresentationTests : SpatialTestFixture
    {
        /// <summary>
        /// Following a key waits for its first valid position and resolves a later source in the same update.
        /// </summary>
        [Test]
        public void FollowedGhost_WaitsForPositionThenResolvesDuringPublicationUpdate()
        {
            // Arrange. Publish another entity before the followed source has a position.
            RegisterView();
            ReferenceFrame frame = new ReferenceFrame
            {
                Source = SpatialSetup.Source(_realm, new Key("simulation", SpatialKind, "reference"))
            };
            SpatialSetup.For(_realm).Timing.ClockReference = frame.Source;
            _realm.ReferenceFrame = frame;
            TestGhost remote = _source.PublishPosition("remote", new Double3(1020, 0, 0));
            _source.PublishRotation("reference", Quaternion.identity);

            // Act. Run the update with the incomplete reference.
            _realm.Update();

            // Assert. The projection and view wait for a usable reference pose.
            Assert.That(ProjectionTestValues.Source(_realm, frame).HasPosition, Is.False);
            Assert.That(ProjectionTestValues.Source(_realm, frame).IsAvailable, Is.False);
            Assert.That(_realm.Manifest(remote), Is.Null);

            // Act and assert. The first reference position resolves the pending placement.
            _source.NextUpdate = () => _source.PublishPosition("reference", new Double3(1000, 0, 0));
            _realm.Update();
            Assert.That(ProjectionTestValues.Source(_realm, frame).HasPosition, Is.True);
            Assert.That(ProjectionTestValues.Source(_realm, frame).IsAvailable, Is.True);
            AssertPosition(remote.transform.position, new Vector3(20, 0, 0));
            Assert.That(ActiveView(remote), Is.Not.Null);
        }

        /// <summary>
        /// Loss freezes the cached reference pose; recreation of the same identity restores following.
        /// </summary>
        [Test]
        public void FollowedGhost_LossFreezesPoseAndIdentityRecreationReacquiresIt()
        {
            // Arrange. Project a followed source and remote target before removing the source.
            ReferenceFrame frame = new ReferenceFrame
            {
                Source = SpatialSetup.Source(_realm, new Key("simulation", SpatialKind, "reference")),
                UnityPosition = new Vector3(2, 0, 3)
            };
            SpatialSetup.For(_realm).Timing.ClockReference = frame.Source;
            _realm.ReferenceFrame = frame;
            TestGhost reference = _source.PublishPosition("reference", new Double3(1000, 0, 0));
            _source.PublishRotation("reference", Quaternion.Euler(0, 90, 0));
            TestGhost remote = _source.PublishPosition("remote", new Double3(1000, 0, 20));

            // Act and assert. Complete the first available reference projection.
            _realm.Update();
            Assert.That(ProjectionTestValues.Source(_realm, frame).IsAvailable, Is.True);
            AssertPosition(reference.transform.position, frame.UnityPosition);
            AssertRotation(reference.transform.rotation, frame.UnityRotation);
            Vector3 retainedPosition = remote.transform.position;
            Quaternion retainedRotation = remote.transform.rotation;

            // Act. Remove the entity that supplies the reference.
            _source.RemoveEntity("reference");
            _realm.Update();

            // Assert. The reference becomes unavailable while retaining its last usable pose.
            Assert.That(ProjectionTestValues.Source(_realm, frame).IsAvailable, Is.False);
            Assert.That(ProjectionTestValues.Source(_realm, frame).HasPosition, Is.True);
            AssertPosition(remote.transform.position, retainedPosition);
            AssertRotation(remote.transform.rotation, retainedRotation);

            // Act and assert. Recreating the identity rebinds the reference to the new root.
            TestGhost replacement = _source.PublishPosition("reference", new Double3(1000, 0, 2));
            _source.PublishRotation("reference", Quaternion.identity);
            _realm.Update();
            Assert.That(replacement, Is.Not.SameAs(reference));
            Assert.That(ProjectionTestValues.Source(_realm, frame).IsAvailable, Is.True);
            AssertPosition(remote.transform.position, frame.UnityPosition + new Vector3(0, 0, 18));
        }

        /// <summary>
        /// Rereading a cached untimed attitude preserves bounded reference prediction between SDK packets; a small new attitude
        /// refreshes its age and keeps distant targets aligned.
        /// </summary>
        /// <returns>An iterator that presents a held bank observation at approximately 60 Hz.</returns>
        [UnityTest]
        public IEnumerator UntimedExtrapolation_CachedReferenceAttitudeKeepsItsObservationAge()
        {
            // Arrange. Read the same SDK cache every display frame while the aircraft continues banking.
            Double3 referencePosition = new Double3(1e9, 0, 0);
            TestGhost reference = _source.PublishPosition("cached reference", referencePosition);
            Spatial spatial = reference.GetRequired<Spatial>();
            Extrapolation extrapolation = reference.gameObject.AddComponent<Extrapolation>();
            extrapolation.MaximumExtrapolation = 0.1f;
            extrapolation.GetComponent<Spatial>().SetBodyAngularVelocity(new Double3(4d * Math.PI, 0, 0));
            ReferenceFrame frame = new ReferenceFrame { Source = SpatialSetup.Source(_realm, reference.Key) };
            SpatialSetup.For(_realm).Timing.ClockReference = frame.Source;
            _realm.ReferenceFrame = frame;
            Vector3 offset = new Vector3(3000, 700, 5000);
            TestGhost target = _source.PublishPosition(
                "distant target", referencePosition + new Double3(offset.x, offset.y, offset.z));
            double receivedBefore = Time.realtimeSinceStartupAsDouble;
            spatial.SetSourceRotation(Quaternion.identity);
            double receivedAfter = Time.realtimeSinceStartupAsDouble;
            _realm.Update();

            double after;
            do
            {
                // Act. Read the same cached attitude over several presentation frames.
                yield return new WaitForSecondsRealtime(1f / 60f);
                spatial.SetSourceRotation(Quaternion.identity);
                double before = Time.realtimeSinceStartupAsDouble;
                _realm.Update();
                after = Time.realtimeSinceStartupAsDouble;
                double age = (before + after - receivedBefore - receivedAfter) * 0.5d;
                Quaternion expected = Quaternion.AngleAxis(
                    (float)(-720d * Math.Min(age, extrapolation.MaximumExtrapolation)), Vector3.forward);
                float tolerance = 0.1f + 720f * (float)(after - before + receivedAfter - receivedBefore);

                // Assert. Repeated reads do not reset the effective age of the rotation.
                Assert.That(
                    Quaternion.Angle(ProjectionTestValues.Source(_realm, frame).Rotation, expected),
                    Is.LessThan(tolerance),
                    "Repeated cache reads must not restart angular prediction from zero age.");
                Assert.That(
                    Vector3.Angle(target.transform.position, Quaternion.Inverse(expected) * offset), Is.LessThan(tolerance));
                AssertRotation(reference.transform.rotation, frame.UnityRotation);
            }
            while (after - receivedAfter < 0.14d);

            // Act and assert. Even a change below Unity's approximate quaternion equality threshold is a new observation.
            Quaternion correction = Quaternion.AngleAxis(0.02f, Vector3.right);
            double correctedAt = Time.realtimeSinceStartupAsDouble;
            spatial.SetSourceRotation(correction);
            _realm.Update();
            float correctionTolerance = 0.1f + 720f * (float)(Time.realtimeSinceStartupAsDouble - correctedAt);
            Assert.That(
                Quaternion.Angle(ProjectionTestValues.Source(_realm, frame).Rotation, correction),
                Is.LessThan(correctionTolerance),
                "A changed untimed attitude must refresh its own age without retaining the old capped lead.");
            Assert.That(spatial.RotationTime, Is.Null);

            // Act and assert. Changing the attitude representation is fresh input even when its quaternion components match.
            spatial.SetSourceRotation(Quaternion.identity);
            yield return new WaitForSecondsRealtime(0.04f);
            _realm.Update();
            Assert.That(
                Quaternion.Angle(ProjectionTestValues.Source(_realm, frame).Rotation, Quaternion.identity), Is.GreaterThan(10));
            frame.Space = ReferenceSpace.Geographic;
            correctedAt = Time.realtimeSinceStartupAsDouble;
            spatial.SetEarthCenteredPosition(spatial.Position);
            spatial.SetGeographicRotation(0, 0, 0);
            _realm.Update();
            correctionTolerance = 0.1f + 720f * (float)(Time.realtimeSinceStartupAsDouble - correctedAt);
            Assert.That(
                Quaternion.Angle(ProjectionTestValues.Source(_realm, frame).Rotation, Quaternion.identity),
                Is.LessThan(correctionTolerance));
        }
    }
}
