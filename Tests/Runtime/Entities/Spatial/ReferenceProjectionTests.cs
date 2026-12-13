using System;
using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Checks Cartesian projection, source axes and world placement under scene parents.</summary>
    public sealed class ReferenceProjectionTests : SpatialTestFixture
    {
        /// <summary>The reference applies an updated bank and pitch to stationary targets in the same update.</summary>
        /// <param name="geographic">Whether the source uses WGS84 and named aircraft angles.</param>
        /// <param name="followRotation">Whether the frame uses the reference's attitude.</param>
        [TestCase(false, true)]
        [TestCase(true, true)]
        [TestCase(true, false)]
        public void ReferenceAttitude_RepositionsTargetsWhenRotationIsFollowed(bool geographic, bool followRotation)
        {
            // Arrange. Seed position and attitude separately, then leave all positions unchanged.
            GeoPosition location = new GeoPosition(52, 13, 1000);
            Double3 origin = geographic ? location.ToEarthCentered() : new Double3(1e9, 0, 0);
            TestGhost reference = _source.Publish("banking reference");
            Spatial spatial = reference.gameObject.AddComponent<Spatial>();
            Timestamp positionTime = new Timestamp(1, 0);
            if (geographic)
            {
                spatial.SetEarthCenteredPosition(origin, positionTime);
                spatial.SetGeographicRotation(0, 0, 0, positionTime);
            }
            else
            {
                spatial.SetCartesianPosition(origin, positionTime);
                spatial.SetSourceRotation(Quaternion.identity, positionTime);
            }

            ReferenceFrame frame = new ReferenceFrame
            {
                Space = geographic ? ReferenceSpace.Geographic : ReferenceSpace.Cartesian,
                Coordinates = geographic ? CoordinateSystem.Unity : CoordinateSystem.NorthEastDown,
                Source = SpatialSetup.Source(_realm, reference.Key),
                FollowRotation = followRotation
            };
            SpatialSetup.For(_realm).Timing.ClockReference = frame.Source;
            _realm.ReferenceFrame = frame;
            Vector3 offset = new Vector3(100, 0, 500);
            Double3 displacement = geographic
                ? location.ToEarthCenteredVector(new Double3(offset.x, offset.z, offset.y))
                : new Double3(offset.z, offset.x, -offset.y);
            TestGhost target = geographic
                ? _source.PublishEarthCenteredPosition("side target", origin + displacement)
                : _source.PublishPosition("side target", origin + displacement);
            _realm.Update();
            const float pitch = 60;
            const float bank = 70;
            Vector3 expected = followRotation ? UndoPitchAndBank(offset, pitch, bank) : offset;

            // Act. Update attitude alone, without prediction or smoothing.
            Timestamp attitudeTime = new Timestamp(2, 0);
            if (geographic)
            {
                spatial.SetGeographicRotation(0, pitch, bank, attitudeTime);
            }
            else
            {
                spatial.SetSourceRotation(Quaternion.AngleAxis(pitch, Vector3.up)
                    * Quaternion.AngleAxis(bank, Vector3.right), attitudeTime);
            }

            _realm.Update();

            // Assert
            AssertPosition(target.transform.position, expected, 0.02f);
        }

        /// <summary>Position-only input without a reference moves the root without supplying a new attitude.</summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("ProjectsPosition")]
        [TestCase("PreservesTransformRotation")]
        [TestCase("ObservationCanBeRead")]
        [TestCase("ObservationUsesProjectedPosition")]
        [TestCase("ObservationUsesIdentityRotation")]
        public void MissingReference_ProjectsPositionWithoutInventingRotation(string observation)
        {
            // Arrange. Put the root under a moved and scaled Anchor.
            _anchor.Transform.position = new Vector3(50, 20, -10);
            _anchor.Transform.rotation = Quaternion.Euler(0, 30, 0);
            _anchor.Transform.localScale = new Vector3(2, 3, 4);
            TestGhost ghost = _source.PublishPosition("remote", new Double3(1000, 2, 10));
            Quaternion rotation = Quaternion.Euler(10, 45, 20);
            ghost.transform.rotation = rotation;

            // Act
            _realm.Update();
            bool hasObservation = ghost.GetRequired<Spatial>().TryGetObservedUnityPose(out Pose observed);

            // Assert. Reading a position-only observation returns identity rotation, not the existing transform rotation.
            switch (observation)
            {
                case "ProjectsPosition":
                    AssertPosition(ghost.transform.position, new Vector3(1000, 2, 10), 0.001f);
                    break;
                case "PreservesTransformRotation":
                    AssertRotation(ghost.transform.rotation, rotation);
                    break;
                case "ObservationCanBeRead":
                    Assert.That(hasObservation, Is.True);
                    break;
                case "ObservationUsesProjectedPosition":
                    AssertPosition(observed.position, ghost.transform.position);
                    break;
                case "ObservationUsesIdentityRotation":
                    Assert.That(observed.rotation, Is.EqualTo(Quaternion.identity));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>Clearing a reference restores identity projection of the retained Cartesian pose.</summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("RestoresPosition")]
        [TestCase("RestoresRotation")]
        public void ClearingReference_RestoresCartesianWorldPose(string observation)
        {
            // Arrange. Apply the source pose through an explicit translated and rotated reference.
            _realm.ReferenceFrame = new ReferenceFrame
            {
                Position = new Double3(1000, 0, 0),
                Rotation = Quaternion.Euler(0, 90, 0)
            };
            TestGhost ghost = _source.PublishPosition("remote", new Double3(1000, 2, 10));
            Quaternion rotation = Quaternion.Euler(20, 60, 30);
            _source.PublishRotation("remote", rotation);
            _realm.Update();

            // Act
            _realm.ReferenceFrame = null;
            _realm.Update();

            // Assert
            switch (observation)
            {
                case "RestoresPosition":
                    AssertPosition(ghost.transform.position, new Vector3(1000, 2, 10), 0.001f);
                    break;
                case "RestoresRotation":
                    AssertRotation(ghost.transform.rotation, rotation);
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>Geographic attitude cannot be projected without a geographic reference.</summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("MarksOutOfRange")]
        [TestCase("RetainsTransform")]
        public void MissingGeographicReference_RetainsTransformForIncompatibleAttitude(string observation)
        {
            // Arrange. Place the root from Cartesian input before publishing a geographic attitude.
            TestGhost ghost = _source.PublishPosition("remote", new Double3(1000, 2, 10));
            Spatial spatial = ghost.GetRequired<Spatial>();
            _realm.Update();
            Vector3 retained = ghost.transform.position;

            // Act
            spatial.SetGeographicRotation(0, 0, 0);
            _realm.Update();

            // Assert
            switch (observation)
            {
                case "MarksOutOfRange":
                    Assert.That(spatial.IsInRange, Is.False);
                    break;
                case "RetainsTransform":
                    AssertPosition(ghost.transform.position, retained);
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>
        /// Moving the reference reprojects stationary entities without another publication.
        /// </summary>
        [Test]
        public void ReferenceMovement_ReprojectsCachedEntityPosition()
        {
            // Arrange. Create a stationary observation and a manual reference origin.
            ReferenceFrame frame = new ReferenceFrame { Position = new Double3(1e12, 0, 0) };
            _realm.ReferenceFrame = frame;
            TestGhost ghost = _source.PublishPosition("remote", new Double3(1e12 + 20.25, 0, 0));

            _realm.Update();

            // Act. Move only the origin.
            frame.Position = new Double3(1e12 + 2, 0, 0);
            _realm.Update();

            // Assert. The stationary observation uses the new origin.
            AssertPosition(ghost.transform.position, new Vector3(18.25f, 0, 0));
        }

        /// <summary>
        /// Changing a frame's convention reprojects cached poses on the next update without replacing Ghosts or views.
        /// </summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("HoldsOldPositionUntilUpdate")]
        [TestCase("ReprojectsPosition")]
        [TestCase("ReprojectsRotation")]
        [TestCase("RetainsView")]
        [TestCase("PreservesRawPosition")]
        [TestCase("PreservesRawRotation")]
        public void CoordinateChanges_ReprojectCachedPoseAndKeepView(string observation)
        {
            // Arrange. Use a source convention with non-Unity axes and request a view for the Ghost.
            RegisterView();
            ReferenceFrame frame = new ReferenceFrame
            {
                Position = default,
                Coordinates = CoordinateSystem.NorthEastDown
            };
            _realm.ReferenceFrame = frame;
            Double3 sourcePosition = new Double3(10, 20, -3);
            Quaternion sourceRotation = Quaternion.AngleAxis(90, Vector3.forward);
            TestGhost ghost = _source.PublishPosition("car", sourcePosition);
            _source.PublishRotation("car", sourceRotation);

            _realm.Update();
            View view = _realm.Manifest(ghost);

            // Act. Change only the mapping of the stored source pose.
            frame.Coordinates = CoordinateSystem.Unity;
            Vector3 beforeProjection = ghost.transform.position;
            _realm.Update();

            // Assert. The changed mapping takes effect on update and retains the current view.
            switch (observation)
            {
                case "HoldsOldPositionUntilUpdate":
                    AssertPosition(beforeProjection, new Vector3(20, 3, 10));
                    break;
                case "ReprojectsPosition":
                    AssertPosition(ghost.transform.position, new Vector3(10, 20, -3));
                    break;
                case "ReprojectsRotation":
                    AssertRotation(ghost.transform.rotation, sourceRotation);
                    break;
                case "RetainsView":
                    Assert.That(ActiveView(ghost), Is.SameAs(view));
                    break;
                case "PreservesRawPosition":
                    Assert.That(ghost.GetComponent<Spatial>().Position, Is.EqualTo(sourcePosition));
                    break;
                case "PreservesRawRotation":
                    AssertRotation(ghost.GetComponent<Spatial>().Rotation, sourceRotation);
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>
        /// A followed NED pose anchors both position and heading.
        /// </summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("ReferenceAtOrigin")]
        [TestCase("ReferenceAtIdentity")]
        [TestCase("TargetPositionUsesReferenceAxes")]
        [TestCase("TargetRotationUsesReferenceAxes")]
        public void FollowedCoordinates_AlignPositionAndHeading(string observation)
        {
            // Arrange. Give the followed reference a known position and attitude.
            Double3 origin = new Double3(1e12, 1e12, -1e12);
            Quaternion heading = Quaternion.AngleAxis(90, Vector3.forward);
            TestGhost ego = _source.PublishPosition("ego", origin);
            _source.PublishRotation("ego", heading);
            TestGhost target = _source.PublishPosition("target", origin + new Double3(10, 0, 0));
            _source.PublishRotation("target", heading);
            ReferenceFrame frame = new ReferenceFrame
            {
                Source = SpatialSetup.Source(_realm, ego.Key),
                Coordinates = CoordinateSystem.NorthEastDown
            };
            SpatialSetup.For(_realm).Timing.ClockReference = frame.Source;
            _realm.ReferenceFrame = frame;

            // Act. Project the reference and another entity in the same frame.
            _realm.Update();

            // Assert. The reference settles at the origin and expresses the target in its axes.
            switch (observation)
            {
                case "ReferenceAtOrigin":
                    AssertPosition(ego.transform.position, Vector3.zero);
                    break;
                case "ReferenceAtIdentity":
                    AssertRotation(ego.transform.rotation, Quaternion.identity);
                    break;
                case "TargetPositionUsesReferenceAxes":
                    AssertPosition(target.transform.position, new Vector3(-10, 0, 0));
                    break;
                case "TargetRotationUsesReferenceAxes":
                    AssertRotation(target.transform.rotation, Quaternion.identity);
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }

        }

        /// <summary>
        /// Parent translation, rotation and scale do not get applied twice to projected world poses.
        /// </summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("RetainsAnchorParent")]
        [TestCase("MatchesWorldPosition")]
        [TestCase("MatchesWorldRotation")]
        public void Projection_CompensatesTransformedAnchorParents(string observation)
        {
            // Arrange. Use a transformed Anchor with a reference configured in world space.
            GameObject parent = new GameObject("transformed anchor parent");
            _assets.Add(parent);
            parent.transform.position = new Vector3(200, -30, 100);
            parent.transform.rotation = Quaternion.Euler(15, 70, 20);
            parent.transform.localScale = new Vector3(2, 3, 4);
            _anchor.Transform.SetParent(parent.transform, false);
            _anchor.Transform.localPosition = new Vector3(5, 6, 7);
            _anchor.Transform.localRotation = Quaternion.Euler(0, 20, 0);
            _realm.ReferenceFrame = new ReferenceFrame
            {
                Position = new Double3(10000, 20000, 30000),
                UnityPosition = new Vector3(1, 2, 3)
            };
            TestGhost ghost = _source.PublishPosition("remote", new Double3(10010, 20020, 30030));
            Quaternion orientation = Quaternion.Euler(20, 40, 60);
            _source.PublishRotation("remote", orientation);

            // Act. Project the source pose beneath that Anchor.
            _realm.Update();

            // Assert. The logical parent stays the same and the transform matches the requested world pose.
            switch (observation)
            {
                case "RetainsAnchorParent":
                    Assert.That(ghost.transform.parent, Is.SameAs(_anchor.Transform));
                    break;
                case "MatchesWorldPosition":
                    AssertPosition(ghost.transform.position, new Vector3(11, 22, 33), 0.001f);
                    break;
                case "MatchesWorldRotation":
                    AssertRotation(ghost.transform.rotation, orientation);
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        private static Vector3 UndoPitchAndBank(Vector3 offset, float pitch, float bank)
        {
            double p = pitch * Math.PI / 180d;
            double r = bank * Math.PI / 180d;
            return new Vector3(
                (float)(offset.x * Math.Cos(r) + offset.z * Math.Sin(p) * Math.Sin(r)),
                (float)(offset.x * Math.Sin(r) - offset.z * Math.Sin(p) * Math.Cos(r)),
                (float)(offset.z * Math.Cos(p)));
        }
    }
}
