using System;
using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Checks followed-reference startup, loss and presentation of retained attitudes.</summary>
    public sealed class FollowedReferencePresentationTests : SpatialTestFixture
    {
        /// <summary>
        /// Following a key waits for its first valid position and resolves a later source in the same update.
        /// </summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("DefersViewWithoutPosition")]
        [TestCase("ProjectsPeerOnPositionUpdate")]
        [TestCase("ManifestsViewOnPositionUpdate")]
        public void FollowedGhost_WaitsForPositionThenResolvesDuringPublicationUpdate(string observation)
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
            _realm.Update();
            bool viewWasDeferred = _realm.Manifest(remote) == null;

            // Act. Publish the reference position from inside the next source update.
            _source.NextUpdate = () => _source.PublishPosition("reference", new Double3(1000, 0, 0));
            _realm.Update();

            // Assert. The pending view is fulfilled on that same update.
            switch (observation)
            {
                case "DefersViewWithoutPosition":
                    Assert.That(viewWasDeferred, Is.True);
                    break;
                case "ProjectsPeerOnPositionUpdate":
                    AssertPosition(remote.transform.position, new Vector3(20, 0, 0));
                    break;
                case "ManifestsViewOnPositionUpdate":
                    Assert.That(ActiveView(remote), Is.Not.Null);
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>
        /// Loss freezes the cached reference pose; recreation of the same identity restores following.
        /// </summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("LossMarksReferenceUnavailable")]
        [TestCase("HeldReferenceHasPosition")]
        [TestCase("LossFreezesPeerPosition")]
        [TestCase("LossFreezesPeerRotation")]
        [TestCase("ReplacementHasNewIdentity")]
        [TestCase("ReplacementRestoresReferenceAvailability")]
        [TestCase("ReplacementReprojectsPeer")]
        public void FollowedGhost_LossFreezesPoseAndIdentityRecreationReacquiresIt(string observation)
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

            _realm.Update();
            Vector3 retainedPosition = remote.transform.position;
            Quaternion retainedRotation = remote.transform.rotation;

            // Act. Remove and then recreate the entity that supplies the reference.
            _source.RemoveEntity("reference");
            _realm.Update();
            SpatialSource held = ProjectionTestValues.Source(_realm, frame);
            Vector3 positionDuringLoss = remote.transform.position;
            Quaternion rotationDuringLoss = remote.transform.rotation;

            TestGhost replacement = _source.PublishPosition("reference", new Double3(1000, 0, 2));
            _source.PublishRotation("reference", Quaternion.identity);
            _realm.Update();

            // Assert. The held frame preserves placement until the replacement resolves.
            switch (observation)
            {
                case "LossMarksReferenceUnavailable":
                    Assert.That(held.IsAvailable, Is.False);
                    break;
                case "HeldReferenceHasPosition":
                    Assert.That(held.HasPosition, Is.True);
                    break;
                case "LossFreezesPeerPosition":
                    AssertPosition(positionDuringLoss, retainedPosition);
                    break;
                case "LossFreezesPeerRotation":
                    AssertRotation(rotationDuringLoss, retainedRotation);
                    break;
                case "ReplacementHasNewIdentity":
                    Assert.That(replacement, Is.Not.SameAs(reference));
                    break;
                case "ReplacementRestoresReferenceAvailability":
                    Assert.That(ProjectionTestValues.Source(_realm, frame).IsAvailable, Is.True);
                    break;
                case "ReplacementReprojectsPeer":
                    AssertPosition(remote.transform.position, frame.UnityPosition + new Vector3(0, 0, 18));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>Repeated reads of the same untimed attitude keep its original observation age.</summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("ReferenceBank")]
        [TestCase("TargetBearing")]
        public void UntimedExtrapolation_CachedReferenceAttitudeKeepsItsObservationAge(string observation)
        {
            // Arrange. Use a held bank observation and a distant target.
            SimulatedTimeSource clock = ReplaceRealmWithSimulatedClock();
            Spatial reference = CreateBankingReference(out ReferenceFrame frame);
            Vector3 offset = new Vector3(3000, 700, 5000);
            TestGhost target = _source.PublishPosition("distant target",
                new Double3(1e9 + offset.x, offset.y, offset.z));
            _realm.Update();
            float maximumBankError = 0;
            float maximumBearingError = 0;

            // Act. Poll the same cached attitude over frames that cross the prediction cap.
            for (int step = 1; step <= 9; step++)
            {
                clock.ElapsedTime = step / 60d;
                reference.SetSourceRotation(Quaternion.identity);
                _realm.Update();

                Quaternion expected = Quaternion.AngleAxis((float)(-720d * Math.Min(clock.ElapsedTime, 0.1d)),
                    Vector3.forward);
                Quaternion presented = ProjectionTestValues.Source(_realm, frame).Rotation;
                maximumBankError = Math.Max(maximumBankError, Quaternion.Angle(expected, presented));
                maximumBearingError = Math.Max(maximumBearingError,
                    Vector3.Angle(Quaternion.Inverse(expected) * offset, target.transform.position));
            }

            // Assert
            switch (observation)
            {
                case "ReferenceBank":
                    Assert.That(maximumBankError, Is.LessThan(0.1f));
                    break;
                case "TargetBearing":
                    Assert.That(maximumBearingError, Is.LessThan(0.1f));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>A changed untimed attitude resets age even for a tiny change or a new representation.</summary>
        /// <param name="changeRepresentation">Whether the attitude keeps its quaternion and changes representation.</param>
        [TestCase(false)]
        [TestCase(true)]
        public void UntimedExtrapolation_ChangedAttitudeRefreshesAge(bool changeRepresentation)
        {
            // Arrange. Age the current attitude before publishing a change.
            SimulatedTimeSource clock = ReplaceRealmWithSimulatedClock();
            Spatial reference = CreateBankingReference(out ReferenceFrame frame);
            _realm.Update();
            clock.ElapsedTime = 0.04d;
            _realm.Update();
            Quaternion expected = changeRepresentation ? Quaternion.identity : Quaternion.AngleAxis(0.02f, Vector3.right);

            // Act
            if (changeRepresentation)
            {
                frame.Space = ReferenceSpace.Geographic;
                reference.SetEarthCenteredPosition(reference.Position);
                reference.SetGeographicRotation(0, 0, 0);
            }
            else
            {
                reference.SetSourceRotation(expected);
            }

            _realm.Update();

            // Assert. The newly accepted observation is presented without the previous sample's lead.
            AssertRotation(ProjectionTestValues.Source(_realm, frame).Rotation, expected);
        }

        private Spatial CreateBankingReference(out ReferenceFrame frame)
        {
            TestGhost root = _source.PublishPosition("cached reference", new Double3(1e9, 0, 0));
            Spatial spatial = root.GetRequired<Spatial>();
            root.gameObject.AddComponent<Extrapolation>().MaximumExtrapolation = 0.1f;
            spatial.SetBodyAngularVelocity(new Double3(4d * Math.PI, 0, 0));
            spatial.SetSourceRotation(Quaternion.identity);
            frame = new ReferenceFrame { Source = SpatialSetup.Source(_realm, root.Key) };
            SpatialSetup.For(_realm).Timing.ClockReference = frame.Source;
            _realm.ReferenceFrame = frame;
            return spatial;
        }
    }
}
