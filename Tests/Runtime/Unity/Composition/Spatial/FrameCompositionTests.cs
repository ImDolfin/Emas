using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Checks composed poses, local route recovery and cross-frame attachment.</summary>
    public sealed class FrameCompositionTests : FrameCompositionTestFixture
    {
        private GameObject _sceneParent;

        /// <summary>Composes independent local groups in doubles and compensates actual scene parents once.</summary>
        [Test]
        public void MixedGroups_CancelSharedOriginAndPreserveIndependentFrames()
        {
            // Arrange
            Double3 origin = new Double3(1000000000000, -2000000000000, 3000000000000);
            Quaternion heading = Quaternion.AngleAxis(37, Vector3.up);
            Realm.ReferenceFrame = new ReferenceFrame { Position = origin, Rotation = heading };
            Source first = new Source();
            Source second = new Source();
            Source direct = new Source();
            Anchor a = Realm.GetOrCreateAnchor("a", first);
            Anchor b = Realm.GetOrCreateAnchor("b", second);
            Realm.GetOrCreateAnchor("direct", direct);
            a.ReferenceFrame = new ReferenceFrame { Position = origin, Rotation = heading };
            b.ReferenceFrame = new ReferenceFrame { Position = origin + new Double3(100, 0, 0) };
            GameObject sceneParent = new GameObject("rotated scaled parent");
            _sceneParent = sceneParent;
            sceneParent.transform.SetPositionAndRotation(new Vector3(200, 30, -40), Quaternion.Euler(12, 45, 7));
            sceneParent.transform.localScale = new Vector3(2, 3, 4);
            a.Transform.SetParent(sceneParent.transform, false);

            Ghost localA = first.Arrive("local");
            Ghost localB = second.Arrive("local");
            Ghost shared = direct.Arrive("shared");
            SetPose(localA, new Double3(2.25, 3, 4), Quaternion.AngleAxis(20, Vector3.right));
            SetPose(localB, new Double3(5, 0, 0), Quaternion.identity);
            SetPose(shared, origin + new Double3(7, 0, 0), heading);

            // Act
            Realm.Update();

            // Assert
            AssertPosition(localA.transform, new Vector3(2.25f, 3, 4), 0.002f);
            AssertRotation(localA.transform, Quaternion.AngleAxis(20, Vector3.right));
            AssertPosition(a.Transform, Vector3.zero, 0.002f);
            AssertPosition(localB.transform, Quaternion.Inverse(heading) * new Vector3(105, 0, 0), 0.002f);
            AssertPosition(shared.transform, Quaternion.Inverse(heading) * new Vector3(7, 0, 0), 0.002f);
            AssertRotation(shared.transform, Quaternion.identity);
            Assert.That(localA.transform.parent, Is.SameAs(a.Transform));

            // Act and assert. Moving one group's frame only shifts that group's presented pose.
            b.ReferenceFrame.Position = origin + new Double3(110, 0, 0);
            Realm.Update();
            AssertPosition(localB.transform, Quaternion.Inverse(heading) * new Vector3(115, 0, 0), 0.002f);
            AssertPosition(localA.transform, new Vector3(2.25f, 3, 4), 0.002f);

            // Act and assert. Move the outer frame and retain the original local observation.
            Realm.ReferenceFrame.Position = origin + new Double3(1, 0, 0);
            Realm.Update();
            AssertPosition(localA.transform, new Vector3(2.25f, 3, 4) - Quaternion.Inverse(heading) * Vector3.right, 0.002f);
            Assert.That(localA.GetComponent<Spatial>().Position, Is.EqualTo(new Double3(2.25, 3, 4)));

            AssertSiblingsSurviveCompositionOverflow(a, b, localA, localB, shared);
        }

        /// <summary>
        /// Waits for the first origin, holds a lost origin, and requires compatible data after removing a local route.
        /// </summary>
        [Test]
        public void MissingSource_RecoversWithoutReinterpretingRetainedLocalOffsets()
        {
            // Arrange
            Source sources = new Source();
            Source grouped = new Source();
            Realm.GetOrCreateAnchor("sources", sources);
            Anchor local = Realm.GetOrCreateAnchor("local", grouped);
            ReferenceFrame frame = new ReferenceFrame
            {
                Source = SpatialSetup.Source(Realm, new Key("sources", EntityKind, "origin"))
            };
            local.ReferenceFrame = frame;
            Ghost a = grouped.Arrive("a");
            SetPose(a, new Double3(2, 0, 0), Quaternion.identity);

            // Act
            Realm.Update();

            // Assert
            Assert.That(a.IsAvailable, Is.True);
            Assert.That(a.GetComponent<Spatial>().IsInRange, Is.False);

            // Act and assert. Publish the missing origin and project the retained local offset.
            Ghost origin = sources.Arrive("origin");
            SetPose(origin, new Double3(10, 0, 0), Quaternion.identity);
            Realm.Update();
            AssertPosition(a.transform, new Vector3(12, 0, 0));

            // Act and assert. Remove the origin and hold its last position.
            sources.Leave("origin");
            Realm.Update();
            AssertPosition(a.transform, new Vector3(12, 0, 0));
            ProjectionContext held;
            Assert.That(SpatialSetup.For(Realm).TryGetFrameContext(frame, out held), Is.True);
            Assert.That(held.Source.IsAvailable, Is.False);

            // Act and assert. Replace the missing source with a manual origin.
            frame.Source = null;
            frame.Position = new Double3(20, 0, 0);
            Realm.Update();
            AssertPosition(a.transform, new Vector3(22, 0, 0));

            // Act and assert. An incompatible attitude cannot relabel a Cartesian source or stop its SDK attachment.
            origin = sources.Arrive("origin");
            SetPose(origin, new Double3(30, 0, 0), Quaternion.identity);
            frame.Source = SpatialSetup.Source(Realm, origin.Key);
            Realm.Update();
            AssertPosition(a.transform, new Vector3(32, 0, 0));
            origin.GetComponent<Spatial>().SetGeographicRotation(0, 0, 0);
            Realm.Update();
            Assert.That(origin.IsAvailable, Is.True);
            Assert.That(SpatialSetup.For(Realm).TryGetFrameContext(frame, out held), Is.True);
            Assert.That(held.Source.IsAvailable, Is.False);
            AssertPosition(a.transform, new Vector3(32, 0, 0));

            // Act and assert. Restore the compatible attitude.
            origin.GetComponent<Spatial>().SetSourceRotation(Quaternion.identity);
            Realm.Update();
            Assert.That(SpatialSetup.For(Realm).TryGetFrameContext(frame, out held), Is.True);
            Assert.That(held.Source.IsAvailable, Is.True);

            // Act and assert. Remove the frame and wait for an observation in the new space.
            local.ReferenceFrame = null;
            Realm.Update();
            Assert.That(a.GetComponent<Spatial>().IsInRange, Is.False);

            // Act and assert. Publish in the new space and resume projection.
            SetPose(a, new Double3(32, 0, 0), Quaternion.identity);
            Realm.Update();
            AssertPosition(a.transform, new Vector3(32, 0, 0));
            Assert.That(a.GetComponent<Spatial>().IsInRange, Is.True);
        }

        /// <summary>
        /// Embeds local offsets at a geographic source and composes ECEF body attitudes before the outer tangent projection.
        /// </summary>
        [Test]
        public void GeographicGroup_PreservesLocalPoseAndRawMotionWhenOriginsMatch()
        {
            // Arrange
            GeoPosition origin = new GeoPosition(52.52, 13.405, 45);
            ReferenceFrame outer = new ReferenceFrame { Space = ReferenceSpace.Geographic, GeographicPosition = origin };
            outer.SetGeographicRotation(40, 10, 5);
            Realm.ReferenceFrame = outer;
            Source grouped = new Source();
            Anchor local = Realm.GetOrCreateAnchor("local", grouped);
            ReferenceFrame inner = new ReferenceFrame { Space = ReferenceSpace.Geographic, GeographicPosition = origin };
            inner.SetGeographicRotation(40, 10, 5);
            local.ReferenceFrame = inner;
            Ghost a = grouped.Arrive("a");
            Quaternion rotation = Quaternion.Euler(7, 15, 3);
            SetPose(a, new Double3(0.125, 3, 4), rotation);
            a.GetComponent<Spatial>().SetCartesianVelocity(new Double3(1, 2, 3));

            // Act
            Realm.Update();

            // Assert
            AssertPosition(a.transform, new Vector3(0.125f, 3, 4), 0.0001f);
            AssertRotation(a.transform, rotation);
            Assert.That(a.GetComponent<Spatial>().Velocity, Is.EqualTo(new Double3(1, 2, 3)));
            Assert.That(a.GetComponent<Spatial>().InputContext.Space, Is.EqualTo(ReferenceSpace.Cartesian));
        }

        /// <summary>Cross-frame attachments inherit one final parent pose and detach back to their own local route.</summary>
        [Test]
        public void CrossFrameAttachment_BypassesChildFrameAndIgnoresSceneAnchorNesting()
        {
            // Arrange
            Realm.ReferenceFrame = new ReferenceFrame { Position = new Double3(100, 0, 0) };
            Source first = new Source();
            Source second = new Source();
            Anchor a = Realm.GetOrCreateAnchor("a", first);
            Anchor b = Realm.GetOrCreateAnchor("b", second);
            a.ReferenceFrame = new ReferenceFrame { Position = new Double3(200, 0, 0) };
            b.ReferenceFrame = new ReferenceFrame { Position = new Double3(500, 0, 0) };
            b.Transform.SetParent(a.Transform, false);
            b.Transform.localScale = new Vector3(3, 4, 5);
            Ghost parent = first.Arrive("parent");
            Ghost child = second.Arrive("child");
            SetPose(parent, new Double3(2, 0, 0), Quaternion.AngleAxis(90, Vector3.up));
            SetPose(child, new Double3(7, 0, 0), Quaternion.identity);
            Spatial spatial = child.GetComponent<Spatial>();

            // Act. Attach across frames.
            spatial.Attach(parent.Key, Vector3.forward);
            Realm.Update();

            // Assert
            AssertPosition(parent.transform, new Vector3(102, 0, 0));
            AssertPosition(child.transform, new Vector3(103, 0, 0));
            AssertRotation(child.transform, parent.transform.rotation);
            Assert.That(child.transform.parent, Is.SameAs(b.Transform));
            AssertPosition(b.Transform, new Vector3(400, 0, 0));

            // Act and assert. Detach and project the child's retained local pose.
            spatial.Detach();
            Realm.Update();
            AssertPosition(child.transform, new Vector3(407, 0, 0));
            AssertRotation(child.transform, Quaternion.identity);
            Assert.That(spatial.Position, Is.EqualTo(new Double3(7, 0, 0)));
        }

        /// <summary>Releases the scene parent after the realm destroys its tracked roots.</summary>
        protected override void AfterRealmDisposed()
        {
            if (_sceneParent != null)
            {
                UnityEngine.Object.DestroyImmediate(_sceneParent);
                _sceneParent = null;
            }
        }

        private void AssertSiblingsSurviveCompositionOverflow(Anchor a, Anchor b, Ghost localA, Ghost localB, Ghost shared)
        {
            // Finite inputs can overflow when the frame origin and local offset are added.
            Double3 extreme = new Double3(1e308, 0, 0);
            Realm.ReferenceFrame = new ReferenceFrame { Position = extreme };
            a.ReferenceFrame.Position = extreme;
            a.ReferenceFrame.Rotation = Quaternion.identity;
            b.ReferenceFrame.Position = extreme;
            SetPose(localA, extreme, Quaternion.identity);
            SetPose(localB, default(Double3), Quaternion.identity);
            SetPose(shared, extreme, Quaternion.identity);
            Realm.Update();
            Assert.That(localA.IsAvailable, Is.True);
            Assert.That(localA.GetComponent<Spatial>().IsInRange, Is.False);
            Assert.That(localB.GetComponent<Spatial>().IsInRange, Is.True);
            AssertPosition(localB.transform, Vector3.zero);
            AssertPosition(shared.transform, Vector3.zero);
        }

        private static void AssertRotation(Transform transform, Quaternion expected)
        {
            Assert.That(Quaternion.Angle(transform.rotation, expected), Is.LessThan(0.04f));
        }
    }
}
