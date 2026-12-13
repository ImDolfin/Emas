using System;
using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Checks view readiness, range suppression and recovery while tracking continues.</summary>
    public sealed class SpatialVisibilityTests : SpatialTestFixture
    {
        /// <summary>
        /// Rotation arriving before position cannot create a visual at an invented location.
        /// </summary>
        /// <param name="useReference">Whether to begin with an explicit reference frame.</param>
        [TestCase(false)]
        [TestCase(true)]
        public void MissingFirstPosition_DefersRequestedViewUntilPositionArrives(bool useReference)
        {
            // Arrange. Publish a Ghost that has no position yet.
            RegisterView();
            if (useReference)
            {
                _realm.ReferenceFrame = new ReferenceFrame { Position = new Double3(1000, 0, 0) };
            }
            TestGhost ghost = _source.PublishRotation("remote", Quaternion.Euler(0, 45, 0));
            Vector3 expectedPosition = new Vector3(useReference ? 10 : 1010, 0, 0);

            // Act. Advance the Realm before the source publishes a position.
            _realm.Update();

            // Assert. A rotation-only observation cannot place the root.
            Spatial spatial = ghost.GetComponent<Spatial>();
            Assert.That(spatial.HasPosition, Is.False);
            Assert.That(spatial.IsInRange, Is.False);

            // Act and assert. Request the view while the Ghost is tracked but still lacks a position.
            Assert.That(_realm.Manifest(ghost), Is.Null);
            Assert.That(ghost.IsAvailable, Is.True);

            // Act and assert. The first position makes the view visible at the projected location.
            _source.PublishPosition("remote", new Double3(1010, 0, 0));
            _realm.Update();
            Assert.That(spatial.IsInRange, Is.True);
            Assert.That(ActiveView(ghost), Is.Not.Null);
            AssertPosition(ghost.transform.position, expectedPosition);
        }

        /// <summary>
        /// Range suppresses presentation while preserving identity, availability and subscriptions.
        /// </summary>
        /// <param name="cancelWhileFar">
        /// Whether to cancel the view request while the entity is outside the presentation range.
        /// </param>
        [TestCase(false)]
        [TestCase(true)]
        public void RangeChanges_PreserveMembershipAndRespectPresentationRequests(bool cancelWhileFar)
        {
            // Arrange. Check tracking and view requests separately at, inside and outside the range limit.
            RegisterView();
            ReferenceFrame frame = new ReferenceFrame { Position = new Double3(0, 0, 0), MaxDistance = 50 };
            _realm.ReferenceFrame = frame;
            int arrivals = 0;
            int departures = 0;
            using (IDisposable subscription = _realm.Query().Observe(ghost => arrivals++, key => departures++))
            {
                TestGhost ghost = _source.PublishPosition("remote", new Double3(30, 40, 0));

                // Act. Project the boundary pose and request a view.
                _realm.Update();
                View firstView = _realm.Manifest(ghost);

                // Assert. The exact boundary is visible.
                Assert.That(firstView, Is.Not.Null, "The range boundary is inclusive.");
                Assert.That(ghost.GetComponent<Spatial>().IsInRange, Is.True);

                // Act and assert. Moving outside the limit hides the view while retaining membership.
                _source.PublishPosition("remote", new Double3(30, 40.001, 0));
                _realm.Update();
                Assert.That(ghost.GetComponent<Spatial>().IsInRange, Is.False);
                Assert.That(ActiveView(ghost), Is.Null);
                Assert.That(ghost.IsAvailable, Is.True);
                Assert.That(ghost.gameObject.activeInHierarchy, Is.True);
                Assert.That(_realm.Query().Count, Is.EqualTo(1));
                Assert.That(_source.IsActive, Is.True);

                if (cancelWhileFar)
                {
                    _realm.Demanifest(ghost);
                }

                // Act and assert. Move only the reference to bring the same tracked source back into range.
                frame.Position = new Double3(30, 40, 0);
                _realm.Update();
                Assert.That(ghost.GetComponent<Spatial>().IsInRange, Is.True);
                View restored = ActiveView(ghost);
                if (cancelWhileFar)
                {
                    Assert.That(restored, Is.Null);
                }
                else
                {
                    Assert.That(restored, Is.Not.Null);
                    Assert.That(restored, Is.Not.SameAs(firstView));
                    Assert.That(restored.Ghost, Is.SameAs(ghost));
                }

                Assert.That(arrivals, Is.EqualTo(1));
                Assert.That(departures, Is.Zero);
                AssertPosition(ghost.transform.position, new Vector3(0, 0.001f, 0));
            }
        }

        /// <summary>
        /// A distant entity remains tracked without writing enormous coordinates into its Transform.
        /// </summary>
        /// <param name="useReference">Whether to begin with an explicit reference frame.</param>
        [TestCase(false)]
        [TestCase(true)]
        public void FarEntity_RetainsFiniteNearbyTransformUntilInRange(bool useReference)
        {
            // Arrange. Start with a finite retained pose even though the next observation is outside float range.
            RegisterView();
            ReferenceFrame frame = new ReferenceFrame { Position = new Double3(0, 0, 0), MaxDistance = 500 };
            if (useReference)
            {
                _realm.ReferenceFrame = frame;
            }

            TestGhost ghost = _source.PublishPosition("remote", new Double3(1e100, 0, 0));
            Vector3 retainedPosition = new Vector3(1, 2, 3);
            ghost.transform.position = retainedPosition;

            // Act. Project the far observation.
            _realm.Update();

            // Assert. The root retains a finite transform and the view stays hidden.
            AssertPosition(ghost.transform.position, retainedPosition);
            Assert.That(ghost.GetComponent<Spatial>().IsInRange, Is.False);
            Assert.That(_realm.Manifest(ghost), Is.Null);
            Assert.That(_realm.Query().Count, Is.EqualTo(1));

            // Act and assert. Returning to range resumes normal placement and view creation.
            frame.Position = new Double3(1e100, 0, 0);
            _realm.ReferenceFrame = frame;
            _realm.Update();
            AssertPosition(ghost.transform.position, Vector3.zero);
            Assert.That(ActiveView(ghost), Is.Not.Null);
        }

        /// <summary>
        /// Root and view activation observe the final reference after all sources have published.
        /// </summary>
        [Test]
        public void Projection_PrecedesRootAndViewActivationAcrossSources()
        {
            // Arrange. Record the position observed by the root and view activation callbacks.
            RegisterView(true);
            TestSource referenceSource = new TestSource();
            _anchor.AddDetector(referenceSource);
            _realm.ReferenceFrame = new ReferenceFrame
            {
                Source = SpatialSetup.Source(_realm, new Key("simulation", SpatialKind, "reference"))
            };
            SpatialSetup.For(_realm).Timing.ClockReference = _realm.ReferenceFrame.Source;
            TestGhost remote = null;
            EnableProbe rootProbe = null;
            _source.NextUpdate = () =>
            {
                remote = _source.PublishPosition("remote", new Double3(1000, 0, 20));
                rootProbe = remote.gameObject.AddComponent<EnableProbe>();
                _realm.Manifest(remote);
            };
            referenceSource.NextUpdate = () => referenceSource.PublishPosition("reference", new Double3(1000, 0, 0));

            // Act. Process both sources in a single Realm update.
            _realm.Update();

            // Assert. Both callbacks see the already-projected world position.
            Assert.That(rootProbe.EnableCount, Is.EqualTo(1));
            AssertPosition(rootProbe.PositionOnEnable, new Vector3(0, 0, 20));
            View view = ActiveView(remote);
            Assert.That(view, Is.Not.Null);
            EnableProbe viewProbe = view.GetComponent<EnableProbe>();
            Assert.That(viewProbe.EnableCount, Is.EqualTo(1));
            AssertPosition(viewProbe.PositionOnEnable, new Vector3(0, 0, 20));
        }

        /// <summary>
        /// Spatial suppression preserves application-disabled geometry, captures newly added inactive children, survives
        /// hierarchy toggles and restores owned states on recovery, disable or removal.
        /// </summary>
        [Test]
        public void RangeSuppression_RestoresOriginalRendererAndColliderStates()
        {
            // Arrange. Start with some renderers and colliders enabled and others disabled. Only restore those hidden by Emas.
            RegisterView();
            _realm.ReferenceFrame = new ReferenceFrame { Position = new Double3(0, 0, 0), MaxDistance = 10 };
            TestGhost ghost = _source.PublishPosition("remote", new Double3(5, 0, 0));
            MeshRenderer visibleRenderer = ghost.gameObject.AddComponent<MeshRenderer>();
            BoxCollider activeCollider = ghost.gameObject.AddComponent<BoxCollider>();
            GameObject child = new GameObject("deliberately disabled geometry");
            child.transform.SetParent(ghost.transform, false);
            MeshRenderer disabledRenderer = child.AddComponent<MeshRenderer>();
            BoxCollider disabledCollider = child.AddComponent<BoxCollider>();
            disabledRenderer.enabled = false;
            disabledCollider.enabled = false;
            _realm.Update();
            Assert.That(_realm.Manifest(ghost), Is.Not.Null);

            // Act. Move the projected pose outside the visibility limit.
            _source.PublishPosition("remote", new Double3(50, 0, 0));
            _realm.Update();

            // Assert. Visibility is suppressed without deactivating the tracked root.
            Assert.That(visibleRenderer.enabled, Is.False);
            Assert.That(activeCollider.enabled, Is.False);
            Assert.That(disabledRenderer.enabled, Is.False);
            Assert.That(disabledCollider.enabled, Is.False);
            Assert.That(ghost.gameObject.activeInHierarchy, Is.True);

            // Act and assert. Also hide components added while outside range, even on inactive children.
            GameObject lateChild = new GameObject("geometry added while suppressed");
            lateChild.transform.SetParent(ghost.transform, false);
            lateChild.SetActive(false);
            MeshRenderer lateRenderer = lateChild.AddComponent<MeshRenderer>();
            BoxCollider lateCollider = lateChild.AddComponent<BoxCollider>();
            _realm.Update();
            Assert.That(lateRenderer.enabled, Is.False);
            Assert.That(lateCollider.enabled, Is.False);

            ghost.gameObject.SetActive(false);
            Assert.That(visibleRenderer.enabled, Is.False, "A hierarchy toggle does not release spatial suppression.");
            ghost.gameObject.SetActive(true);
            Assert.That(lateRenderer.enabled, Is.False);
            UnityEngine.Object.DestroyImmediate(lateCollider);
            _realm.Update();

            // On return to range, restore only components that Emas disabled.
            _source.PublishPosition("remote", new Double3(6, 0, 0));
            _realm.Update();
            Assert.That(visibleRenderer.enabled, Is.True);
            Assert.That(activeCollider.enabled, Is.True);
            Assert.That(disabledRenderer.enabled, Is.False);
            Assert.That(disabledCollider.enabled, Is.False);
            Assert.That(lateRenderer.enabled, Is.True, "Recovery restores owned component state even on inactive children.");
            Assert.That(ActiveView(ghost), Is.Not.Null);

            _source.PublishPosition("remote", new Double3(50, 0, 0));
            _realm.Update();
            // Removing the range reference restores components hidden by Emas. Keep user-disabled components disabled.
            _realm.ReferenceFrame = null;
            _realm.Update();
            AssertPosition(ghost.transform.position, new Vector3(50, 0, 0));
            Assert.That(visibleRenderer.enabled, Is.True);
            Assert.That(activeCollider.enabled, Is.True);
            Assert.That(disabledRenderer.enabled, Is.False);
            Assert.That(disabledCollider.enabled, Is.False);
            Assert.That(ActiveView(ghost), Is.Not.Null);

            _realm.ReferenceFrame = new ReferenceFrame { MaxDistance = 10 };
            _realm.Update();
            Spatial spatial = ghost.GetComponent<Spatial>();
            // Disabling or destroying Spatial restores components it hid. Enabling it checks the range again.
            spatial.enabled = false;
            Assert.That(spatial.IsInRange, Is.True);
            Assert.That(visibleRenderer.enabled, Is.True);
            Assert.That(activeCollider.enabled, Is.True);
            Assert.That(disabledRenderer.enabled, Is.False);
            spatial.enabled = true;
            _realm.Update();
            Assert.That(visibleRenderer.enabled, Is.False);
            UnityEngine.Object.DestroyImmediate(spatial);
            Assert.That(visibleRenderer.enabled, Is.True);
            Assert.That(activeCollider.enabled, Is.True);
            Assert.That(lateRenderer.enabled, Is.True);
            Assert.That(disabledRenderer.enabled, Is.False);
            Assert.That(disabledCollider.enabled, Is.False);
            _realm.Update();
            Assert.That(ActiveView(ghost), Is.Not.Null);
        }
    }
}
