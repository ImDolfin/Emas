using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Checks composed poses, retained local input and cross-frame attachment.</summary>
    public sealed class FrameCompositionTests : FrameCompositionTestFixture
    {
        private GameObject _sceneParent;

        /// <summary>Moving a local frame affects only its own group in shared Unity space.</summary>
        [Test]
        public void LocalFrameMove_ReprojectsOnlyItsOwnGroup()
        {
            // Arrange. Use large shared coordinates and a transformed Unity parent.
            Double3 origin = new Double3(1000000000000, -2000000000000, 3000000000000);
            Quaternion heading = Quaternion.AngleAxis(37, Vector3.up);
            Realm.ReferenceFrame = new ReferenceFrame { Position = origin, Rotation = heading };
            Source first = new Source();
            Source second = new Source();
            Source direct = new Source();
            Anchor stationary = Realm.GetOrCreateAnchor("stationary", first);
            Anchor moving = Realm.GetOrCreateAnchor("moving", second);
            Realm.GetOrCreateAnchor("direct", direct);
            stationary.ReferenceFrame = new ReferenceFrame { Position = origin, Rotation = heading };
            moving.ReferenceFrame = new ReferenceFrame { Position = origin + new Double3(100, 0, 0) };
            _sceneParent = new GameObject("rotated scaled parent");
            _sceneParent.transform.SetPositionAndRotation(new Vector3(200, 30, -40), Quaternion.Euler(12, 45, 7));
            _sceneParent.transform.localScale = new Vector3(2, 3, 4);
            stationary.Transform.SetParent(_sceneParent.transform, false);

            Ghost localA = first.Arrive("local");
            Ghost localB = second.Arrive("local");
            Ghost shared = direct.Arrive("shared");
            SetPose(localA, new Double3(2.25, 3, 4), Quaternion.identity);
            SetPose(localB, new Double3(5, 0, 0), Quaternion.identity);
            SetPose(shared, origin + new Double3(7, 0, 0), heading);
            Realm.Update();

            // Act
            moving.ReferenceFrame.Position = origin + new Double3(110, 0, 0);
            Realm.Update();

            // Assert. Each root's world position uses its own input route.
            Quaternion inverseHeading = Quaternion.Inverse(heading);
            float[] errors =
            {
                Vector3.Distance(localA.transform.position, new Vector3(2.25f, 3, 4)),
                Vector3.Distance(localB.transform.position, inverseHeading * new Vector3(115, 0, 0)),
                Vector3.Distance(shared.transform.position, inverseHeading * new Vector3(7, 0, 0))
            };
            Assert.That(errors, Is.All.LessThan(0.002f));
        }

        /// <summary>A group keeps its projected position through reference loss and follows the replacement source.</summary>
        [Test]
        public void FollowedFrame_HoldsPoseUntilItsSourceReturns()
        {
            // Arrange
            Ghost local = CreateFollowedGroup(out Source sources, out _);
            PublishOrigin(sources, 10);
            Realm.Update();

            // Act
            sources.Leave("origin");
            Realm.Update();
            Vector3 held = local.transform.position;
            PublishOrigin(sources, 30);
            Realm.Update();

            // Assert. Without a source, the last frame still places the local offset.
            Assert.That(new[] { held.x, local.transform.position.x },
                Is.EqualTo(new[] { 12f, 32f }).Within(0.001f));
        }

        /// <summary>A frame source with incompatible attitude remains tracked and can resume supplying the frame.</summary>
        [Test]
        public void FollowedFrame_RecoversWhenTrackedAttitudeBecomesCompatible()
        {
            // Arrange
            CreateFollowedGroup(out Source sources, out Anchor anchor);
            Ghost origin = PublishOrigin(sources, 10);
            Realm.Update();
            Spatial spatial = origin.GetRequired<Spatial>();
            SpatialRuntime runtime = SpatialSetup.For(Realm);

            // Act. Keep the source registered while changing only its attitude representation.
            spatial.SetGeographicRotation(0, 0, 0);
            Realm.Update();
            bool incompatible = runtime.TryGetFrameContext(anchor.ReferenceFrame, out ProjectionContext held)
                && !held.Source.IsAvailable;
            spatial.SetSourceRotation(Quaternion.identity);
            Realm.Update();
            bool recovered = runtime.TryGetFrameContext(anchor.ReferenceFrame, out ProjectionContext current)
                && current.Source.IsAvailable;

            // Assert
            Assert.That(new[] { origin.IsAvailable, incompatible, recovered }, Is.All.True);
        }

        /// <summary>New input in shared space can recover after a local route is removed.</summary>
        [Test]
        public void RemovedLocalRoute_WaitsForFreshSharedObservation()
        {
            // Arrange
            Ghost local = CreateFollowedGroup(out Source sources, out Anchor anchor);
            PublishOrigin(sources, 10);
            Realm.Update();
            Spatial spatial = local.GetRequired<Spatial>();

            // Act
            anchor.ReferenceFrame = null;
            Realm.Update();
            bool acceptedOldInput = spatial.IsInRange;
            SetPose(local, new Double3(32, 0, 0), Quaternion.identity);
            Realm.Update();

            // Assert. The removed route cannot reinterpret the retained local offset.
            Assert.That((acceptedOldInput, spatial.IsInRange, local.transform.position),
                Is.EqualTo((false, true, new Vector3(32, 0, 0))));
        }

        /// <summary>Matching geographic frames preserve a local pose through Earth-centered composition.</summary>
        [Test]
        public void GeographicGroup_PreservesLocalPoseWhenOriginsMatch()
        {
            // Arrange
            GeoPosition origin = new GeoPosition(52.52, 13.405, 45);
            ReferenceFrame outer = new ReferenceFrame { Space = ReferenceSpace.Geographic, GeographicPosition = origin };
            outer.SetGeographicRotation(40, 10, 5);
            Realm.ReferenceFrame = outer;
            Source source = new Source();
            Anchor group = Realm.GetOrCreateAnchor("local", source);
            ReferenceFrame inner = new ReferenceFrame { Space = ReferenceSpace.Geographic, GeographicPosition = origin };
            inner.SetGeographicRotation(40, 10, 5);
            group.ReferenceFrame = inner;
            Ghost root = source.Arrive("root");
            Quaternion rotation = Quaternion.Euler(7, 15, 3);
            SetPose(root, new Double3(0.125, 3, 4), rotation);

            // Act
            Realm.Update();

            // Assert
            AssertPosition(root.transform, new Vector3(0.125f, 3, 4), 0.0001f);
            Assert.That(Quaternion.Angle(root.transform.rotation, rotation), Is.LessThan(0.04f));
        }

        /// <summary>A cross-frame attachment positions the child relative to its parent's projected pose.</summary>
        [Test]
        public void CrossFrameAttachment_UsesParentPose()
        {
            // Arrange
            Ghost child = CreateCrossFramePair(out Ghost parent);

            // Act
            child.GetRequired<Spatial>().Attach(parent.Key, Vector3.forward);
            Realm.Update();

            // Assert
            AssertPosition(child.transform, new Vector3(103, 0, 0));
        }

        /// <summary>Detaching restores the child's own local route, even with nested Unity Anchor transforms.</summary>
        [Test]
        public void CrossFrameDetach_RestoresChildRoute()
        {
            // Arrange
            Ghost child = CreateCrossFramePair(out Ghost parent);
            Spatial spatial = child.GetRequired<Spatial>();
            spatial.Attach(parent.Key, Vector3.forward);
            Realm.Update();

            // Act
            spatial.Detach();
            Realm.Update();

            // Assert
            AssertPosition(child.transform, new Vector3(407, 0, 0));
        }

        /// <summary>A nonfinite composed position does not block a neighboring local group.</summary>
        [Test]
        public void CompositionOverflow_LeavesNeighboringInputsUsable()
        {
            // Arrange. Finite inputs can overflow when a frame origin and local offset are added.
            Double3 extreme = new Double3(1e308, 0, 0);
            Realm.ReferenceFrame = new ReferenceFrame { Position = extreme };
            Source first = new Source();
            Source second = new Source();
            Realm.GetOrCreateAnchor("a", first).ReferenceFrame = new ReferenceFrame { Position = extreme };
            Realm.GetOrCreateAnchor("b", second).ReferenceFrame = new ReferenceFrame { Position = extreme };
            Ghost invalid = first.Arrive("local");
            Ghost valid = second.Arrive("local");
            SetPose(invalid, extreme, Quaternion.identity);
            SetPose(valid, default(Double3), Quaternion.identity);

            // Act
            Realm.Update();

            // Assert
            Assert.That(new[] { invalid.GetRequired<Spatial>().IsInRange, valid.GetRequired<Spatial>().IsInRange },
                Is.EqualTo(new[] { false, true }));
        }

        /// <summary>Releases the scene parent after the Realm destroys its tracked roots.</summary>
        protected override void AfterRealmDisposed()
        {
            if (_sceneParent != null)
            {
                UnityEngine.Object.DestroyImmediate(_sceneParent);
                _sceneParent = null;
            }
        }

        private Ghost CreateFollowedGroup(out Source sources, out Anchor anchor)
        {
            sources = new Source();
            Source grouped = new Source();
            Realm.GetOrCreateAnchor("sources", sources);
            anchor = Realm.GetOrCreateAnchor("local", grouped);
            anchor.ReferenceFrame = new ReferenceFrame
            {
                Source = SpatialSetup.Source(Realm, new Key("sources", EntityKind, "origin"))
            };
            Ghost local = grouped.Arrive("a");
            SetPose(local, new Double3(2, 0, 0), Quaternion.identity);
            return local;
        }

        private static Ghost PublishOrigin(Source sources, double x)
        {
            Ghost origin = sources.Arrive("origin");
            SetPose(origin, new Double3(x, 0, 0), Quaternion.identity);
            return origin;
        }

        private Ghost CreateCrossFramePair(out Ghost parent)
        {
            Realm.ReferenceFrame = new ReferenceFrame { Position = new Double3(100, 0, 0) };
            Source first = new Source();
            Source second = new Source();
            Anchor a = Realm.GetOrCreateAnchor("a", first);
            Anchor b = Realm.GetOrCreateAnchor("b", second);
            a.ReferenceFrame = new ReferenceFrame { Position = new Double3(200, 0, 0) };
            b.ReferenceFrame = new ReferenceFrame { Position = new Double3(500, 0, 0) };
            b.Transform.SetParent(a.Transform, false);
            b.Transform.localScale = new Vector3(3, 4, 5);
            parent = first.Arrive("parent");
            Ghost child = second.Arrive("child");
            SetPose(parent, new Double3(2, 0, 0), Quaternion.AngleAxis(90, Vector3.up));
            SetPose(child, new Double3(7, 0, 0), Quaternion.identity);
            return child;
        }
    }
}
