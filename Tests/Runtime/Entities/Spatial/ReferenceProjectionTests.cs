using System;
using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Checks Cartesian projection, source axes and world placement under scene parents.</summary>
    public sealed class ReferenceProjectionTests : SpatialTestFixture
    {
        /// <summary>
        /// Sudden bank and pitch changes apply the full inverse reference attitude without motion traits or playback delay, even
        /// when position observations are older.
        /// </summary>
        /// <param name="geographic">True for WGS84 and named aircraft angles; false for Cartesian NED input.</param>
        [TestCase(false)]
        [TestCase(true)]
        public void ReferenceAttitude_SuddenBankAndPitchImmediatelyRepositionSideTargets(bool geographic)
        {
            // Arrange. Keep positions still and independently timed so rotation alone determines the response.
            GeoPosition location = new GeoPosition(52, 13, 1000);
            Double3 origin = geographic ? location.ToEarthCentered() : new Double3(1e9, 0, 0);
            TestGhost reference = _source.PublishPosition("banking reference", origin);
            Spatial spatial = reference.GetRequired<Spatial>();
            if (geographic)
            {
                spatial.SetEarthCenteredPosition(origin, new Timestamp(1, 0));
            }
            else
            {
                spatial.SetCartesianPosition(origin, new Timestamp(1, 0));
            }
            reference.gameObject.AddComponent<Extrapolation>().enabled = false;
            reference.gameObject.AddComponent<Smoothing>().enabled = false;
            ReferenceFrame frame = new ReferenceFrame
            {
                Space = geographic ? ReferenceSpace.Geographic : ReferenceSpace.Cartesian,
                Coordinates = geographic ? CoordinateSystem.Unity : CoordinateSystem.NorthEastDown,
                Source = SpatialSetup.Source(_realm, reference.Key)
            };
            SpatialSetup.For(_realm).Timing.ClockReference = frame.Source;
            _realm.ReferenceFrame = frame;
            SpatialSetup.For(_realm).Timing.Playback = new SynchronousPlayback(0);
            Vector3[] offsets = { new Vector3(100, 0, 500), new Vector3(-100, 0, 500), new Vector3(10000, 0, 5000) };
            TestGhost[] targets = new TestGhost[offsets.Length];
            for (int index = 0; index < targets.Length; index++)
            {
                Vector3 offset = offsets[index];
                Double3 displacement = geographic
                    ? location.ToEarthCenteredVector(new Double3(offset.x, offset.z, offset.y))
                    : new Double3(offset.z, offset.x, -offset.y);
                targets[index] = geographic
                    ? _source.PublishEarthCenteredPosition("side target " + index, origin + displacement)
                    : _source.PublishPosition("side target " + index, origin + displacement);
            }

            // Step directly between large angles. Prediction must not be needed to apply an accepted attitude.
            Vector2[] attitudes = { new Vector2(0, 30), new Vector2(0, 85), new Vector2(0, -85), new Vector2(60, 70) };
            for (int step = 0; step < attitudes.Length; step++)
            {
                float pitch = attitudes[step].x;
                float bank = attitudes[step].y;
                Timestamp time = new Timestamp(2 + step, 0);

                // Act. Apply a large attitude step without extrapolation.
                if (geographic)
                {
                    spatial.SetGeographicRotation(0, pitch, bank, time);
                }
                else
                {
                    spatial.SetSourceRotation(Quaternion.AngleAxis(pitch, Vector3.up)
                        * Quaternion.AngleAxis(bank, Vector3.right), time);
                }

                _realm.Update();

                // Assert. The reference stays at its configured pose and targets compensate for its attitude.
                AssertRotation(reference.transform.rotation, Quaternion.identity);
                Assert.That(spatial.PositionTime, Is.EqualTo(new Timestamp(1, 0)));
                double p = pitch * Math.PI / 180d;
                double r = bank * Math.PI / 180d;
                for (int index = 0; index < targets.Length; index++)
                {
                    // Undo pitch, then bank, directly with scalar trigonometry rather than Emas conversion helpers.
                    Vector3 offset = offsets[index];
                    Vector3 expected = new Vector3(
                        (float)(offset.x * Math.Cos(r) + offset.z * Math.Sin(p) * Math.Sin(r)),
                        (float)(offset.x * Math.Sin(r) - offset.z * Math.Sin(p) * Math.Cos(r)),
                        (float)(offset.z * Math.Cos(p)));
                    AssertPosition(targets[index].transform.position, expected, 0.02f);
                }
            }

            // Act and assert. A world-level view follows position only: its targets stay level while the reference model banks.
            frame.FollowRotation = false;
            _realm.Update();
            for (int index = 0; index < targets.Length; index++)
            {
                AssertPosition(targets[index].transform.position, offsets[index], 0.02f);
            }
            Assert.That(Quaternion.Angle(reference.transform.rotation, Quaternion.identity), Is.GreaterThan(60));
        }

        /// <summary>
        /// An absent reference maps spatial poses to world space, including after clearing a custom frame.
        /// </summary>
        [Test]
        public void MissingReference_UsesIdentityWorldPoseAndClearingRestoresIt()
        {
            // Arrange. With no reference set, source positions must map directly to world positions even under a moved anchor.
            Assert.That(_realm.ReferenceFrame, Is.Null);
            _anchor.Transform.position = new Vector3(50, 20, -10);
            _anchor.Transform.rotation = Quaternion.Euler(0, 30, 0);
            _anchor.Transform.localScale = new Vector3(2, 3, 4);
            TestGhost ghost = _source.PublishPosition("remote", new Double3(1000, 2, 10));
            Quaternion rotation = Quaternion.Euler(10, 45, 20);
            ghost.transform.rotation = rotation;

            // Act. Project the position-only observation.
            _realm.Update();

            // Assert. Identity projection uses world position and preserves the existing rotation.
            AssertPosition(ghost.transform.position, new Vector3(1000, 2, 10), 0.001f);
            AssertRotation(ghost.transform.rotation, rotation);
            Assert.That(ghost.GetComponent<Spatial>().TryGetObservedUnityPose(out Pose observed), Is.True);
            AssertPosition(observed.position, ghost.transform.position);
            Assert.That(
                observed.rotation,
                Is.EqualTo(Quaternion.identity),
                "Position-only observations must not invent an attitude from the presented transform.");

            // Act and assert. Publishing attitude takes control of the corresponding world rotation.
            rotation = Quaternion.Euler(20, 60, 30);
            _source.PublishRotation("remote", rotation);
            _realm.Update();
            AssertRotation(ghost.transform.rotation, rotation);

            ReferenceFrame frame = new ReferenceFrame
            {
                Position = new Double3(1000, 0, 0),
                Rotation = Quaternion.Euler(0, 90, 0)
            };

            // Act and assert. Pairing a reference with this Ghost reprojects the same accepted world input.
            _realm.ReferenceFrame = frame;
            _realm.Update();
            AssertPosition(ghost.transform.position, new Vector3(-10, 2, 0), 0.001f);
            AssertRotation(ghost.transform.rotation, ProjectionTestValues.Local(_realm, frame).ToUnityRotation(rotation));

            // Act and assert. Clearing the reference restores identity projection.
            _realm.ReferenceFrame = null;
            _realm.Update();
            AssertPosition(ghost.transform.position, new Vector3(1000, 2, 10), 0.001f);
            AssertRotation(ghost.transform.rotation, rotation);
            Assert.That(ghost.GetComponent<Spatial>().IsInRange, Is.True);

            // Geographic angles need a Geographic reference. Hide incompatible input and recover when the reference is fixed.
            Spatial spatial = ghost.GetComponent<Spatial>();
            spatial.SetGeographicRotation(0, 0, 0);
            _realm.Update();
            Assert.That(spatial.IsInRange, Is.False);
            AssertPosition(ghost.transform.position, new Vector3(1000, 2, 10), 0.001f);
            spatial.SetSourceRotation(rotation);
            _realm.Update();
            Assert.That(spatial.RotationSpace, Is.EqualTo(RotationSpace.Source));
            Assert.That(spatial.IsInRange, Is.True);
            AssertRotation(ghost.transform.rotation, rotation);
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

            // Act. Project the observation at the initial origin.
            _realm.Update();

            // Assert. The transform reflects the initial offset.
            AssertPosition(ghost.transform.position, new Vector3(20.25f, 0, 0));

            // Act and assert. Moving only the origin reprojects the same cached position.
            frame.Position = new Double3(1e12 + 2, 0, 0);
            _realm.Update();
            AssertPosition(ghost.transform.position, new Vector3(18.25f, 0, 0));
        }

        /// <summary>
        /// Changing a frame's convention reprojects cached poses on the next update without replacing Ghosts or views.
        /// </summary>
        [Test]
        public void CoordinateChanges_ReprojectCachedPoseAndKeepView()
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

            // Act. Project the initial source pose.
            _realm.Update();
            View view = _realm.Manifest(ghost);

            // Assert. The initial frame maps the pose into Unity axes.
            AssertPosition(ghost.transform.position, new Vector3(20, 3, 10));
            AssertRotation(ghost.transform.rotation, Quaternion.AngleAxis(90, Vector3.up));

            // Act and assert. Changing axes affects the next projection and reuses the tracked root and view.
            frame.Coordinates = CoordinateSystem.Unity;
            AssertPosition(ghost.transform.position, new Vector3(20, 3, 10));
            _realm.Update();
            AssertPosition(ghost.transform.position, new Vector3(10, 20, -3));
            AssertRotation(ghost.transform.rotation, sourceRotation);
            Assert.That(_realm.Query().Single(), Is.SameAs(ghost));
            Assert.That(ActiveView(ghost), Is.SameAs(view));
            Assert.That(ghost.GetComponent<Spatial>().Position, Is.EqualTo(sourcePosition));
            AssertRotation(ghost.GetComponent<Spatial>().Rotation, sourceRotation);
        }

        /// <summary>
        /// A followed NED pose anchors both position and heading, including while its last valid pose is retained after loss.
        /// </summary>
        [Test]
        public void FollowedCoordinates_AlignAndRetainReferencePose()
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
            AssertPosition(ego.transform.position, Vector3.zero);
            AssertRotation(ego.transform.rotation, Quaternion.identity);
            AssertPosition(target.transform.position, new Vector3(-10, 0, 0));
            AssertRotation(target.transform.rotation, Quaternion.identity);

            // Act and assert. Losing the followed source retains its last projected frame.
            _source.RemoveEntity("ego");
            _realm.Update();
            Assert.That(ProjectionTestValues.Source(_realm, frame).IsAvailable, Is.False);
            Assert.That(ProjectionTestValues.Source(_realm, frame).Position, Is.EqualTo(origin));
            AssertPosition(target.transform.position, new Vector3(-10, 0, 0));
            AssertRotation(target.transform.rotation, Quaternion.identity);
        }

        /// <summary>
        /// Parent translation, rotation and scale do not get applied twice to projected world poses.
        /// </summary>
        [Test]
        public void Projection_CompensatesTransformedAnchorParents()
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
            Assert.That(ghost.transform.parent, Is.SameAs(_anchor.Transform));
            AssertPosition(ghost.transform.position, new Vector3(11, 22, 33), 0.001f);
            AssertRotation(ghost.transform.rotation, orientation);
        }
    }
}
