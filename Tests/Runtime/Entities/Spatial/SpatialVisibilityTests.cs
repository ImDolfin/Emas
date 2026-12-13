using System;
using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Checks view readiness, range suppression and recovery while tracking continues.</summary>
    public sealed class SpatialVisibilityTests : SpatialTestFixture
    {
        /// <summary>The first position fulfills a view request made while only rotation was available.</summary>
        [Test]
        public void MissingFirstPosition_DefersRequestedViewUntilPositionArrives()
        {
            // Arrange. Request a view before the source publishes position.
            RegisterView();
            _realm.ReferenceFrame = new ReferenceFrame { Position = new Double3(1000, 0, 0) };

            TestGhost ghost = _source.PublishRotation("remote", Quaternion.Euler(0, 45, 0));
            _realm.Update();
            View beforePosition = _realm.Manifest(ghost);

            // Act
            _source.PublishPosition("remote", new Double3(1010, 0, 0));
            _realm.Update();

            // Assert. The original request gets a view only after the root has a position.
            Assert.That(beforePosition, Is.Null);
            Assert.That(ActiveView(ghost), Is.Not.Null);
            AssertPosition(ghost.transform.position, new Vector3(10, 0, 0));
        }

        /// <summary>Crossing the exact visibility boundary removes the view without changing query membership.</summary>
        [Test]
        public void RangeExit_HidesBoundaryViewWithoutChangingMembership()
        {
            // Arrange. Start exactly on the inclusive range boundary.
            RegisterView();
            _realm.ReferenceFrame = new ReferenceFrame { Position = default, MaxDistance = 50 };
            TestGhost ghost = _source.PublishPosition("remote", new Double3(30, 40, 0));
            _realm.Update();
            bool hadViewAtBoundary = _realm.Manifest(ghost) != null;
            int departures = 0;
            using (IDisposable subscription = _realm.Query().Observe(_ => { }, _ => departures++))
            {
                // Act
                _source.PublishPosition("remote", new Double3(30, 40.001, 0));
                _realm.Update();

                // Assert. The crossing affects presentation only.
                Assert.That(hadViewAtBoundary, Is.True);
                Assert.That(ActiveView(ghost), Is.Null);
                Assert.That(ghost.IsAvailable, Is.True);
                Assert.That(departures, Is.Zero);
            }
        }

        /// <summary>Returning to visibility range fulfills a previously retained view request.</summary>
        /// <param name="cancelRequest">Whether to cancel the request while the Ghost is outside range.</param>
        [TestCase(false)]
        [TestCase(true)]
        public void RangeRecovery_UsesTheRemainingViewRequest(bool cancelRequest)
        {
            // Arrange. Move a manifested Ghost outside range and optionally cancel its view request.
            RegisterView();
            ReferenceFrame frame = new ReferenceFrame { Position = default, MaxDistance = 50 };
            _realm.ReferenceFrame = frame;
            TestGhost ghost = _source.PublishPosition("remote", new Double3(30, 40, 0));
            _realm.Update();
            _realm.Manifest(ghost);
            _source.PublishPosition("remote", new Double3(30, 40.001, 0));
            _realm.Update();
            if (cancelRequest)
            {
                _realm.Demanifest(ghost);
            }

            // Act. Move just the reference to bring the same Ghost back into range.
            frame.Position = new Double3(30, 40, 0);
            _realm.Update();

            // Assert
            Assert.That(ActiveView(ghost) != null, Is.EqualTo(!cancelRequest));
        }

        /// <summary>Without a reference, an unrepresentable source position preserves the finite Unity transform.</summary>
        [Test]
        public void FarEntity_RetainsFiniteTransform()
        {
            // Arrange
            TestGhost ghost = _source.PublishPosition("remote", new Double3(1e100, 0, 0));
            Vector3 retainedPosition = new Vector3(1, 2, 3);
            ghost.transform.position = retainedPosition;

            // Act
            _realm.Update();

            // Assert
            AssertPosition(ghost.transform.position, retainedPosition);
            Assert.That(ghost.GetComponent<Spatial>().IsInRange, Is.False);
        }

        /// <summary>Recentering makes a previously unrepresentable source position valid in Unity.</summary>
        [Test]
        public void FarEntity_ReprojectsStoredPositionWhenTheReferenceRecenters()
        {
            // Arrange. Accept a position that cannot be represented in Unity's current frame.
            TestGhost ghost = _source.PublishPosition("remote", new Double3(1e100, 0, 0));
            _realm.Update();

            // Act. Recenter without issuing a new source observation.
            _realm.ReferenceFrame = new ReferenceFrame { Position = new Double3(1e100, 0, 0) };
            _realm.Update();

            // Assert
            Assert.That(ghost.GetComponent<Spatial>().IsInRange, Is.True);
            AssertPosition(ghost.transform.position, Vector3.zero);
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

        /// <summary>Range suppression includes geometry added to inactive children while the Ghost is out of range.</summary>
        [Test]
        public void RangeSuppression_HidesGeometryAddedWhileOutOfRange()
        {
            // Arrange. Add geometry after the root has already crossed the visibility limit.
            TestGhost ghost = CreateDistantGhost();
            _realm.Update();
            GameObject child = new GameObject("late geometry");
            child.transform.SetParent(ghost.transform, false);
            child.SetActive(false);
            MeshRenderer renderer = child.AddComponent<MeshRenderer>();
            BoxCollider collider = child.AddComponent<BoxCollider>();

            // Act
            _realm.Update();

            // Assert
            Assert.That(renderer.enabled, Is.False);
            Assert.That(collider.enabled, Is.False);
        }

        /// <summary>Returning to range restores only geometry hidden by Spatial.</summary>
        [Test]
        public void ReturnToRange_RestoresOnlySuppressedGeometry()
        {
            // Arrange
            var geometry = CreateSuppressedGeometry();

            // Act
            geometry.Owner.SetCartesianPosition(new Double3(5, 0, 0));
            _realm.Update();

            // Assert
            Assert.That(new[]
            {
                geometry.ManagedRenderer.enabled,
                geometry.ManagedCollider.enabled,
                geometry.UserRenderer.enabled,
                geometry.UserCollider.enabled
            }, Is.EqualTo(new[] { true, true, false, false }));
        }

        /// <summary>Disabling a Spatial component releases the geometry states it owns.</summary>
        [Test]
        public void DisableSpatial_ReleasesSuppressedGeometry()
        {
            // Arrange
            var geometry = CreateSuppressedGeometry();

            // Act
            geometry.Owner.enabled = false;

            // Assert
            Assert.That(new[] { geometry.ManagedRenderer.enabled, geometry.ManagedCollider.enabled }, Is.All.True);
        }

        private (Spatial Owner, MeshRenderer ManagedRenderer, BoxCollider ManagedCollider,
            MeshRenderer UserRenderer, BoxCollider UserCollider) CreateSuppressedGeometry()
        {
            TestGhost ghost = CreateDistantGhost();
            MeshRenderer renderer = ghost.gameObject.AddComponent<MeshRenderer>();
            BoxCollider collider = ghost.gameObject.AddComponent<BoxCollider>();
            GameObject child = new GameObject("disabled geometry");
            child.transform.SetParent(ghost.transform, false);
            child.SetActive(false);
            MeshRenderer userRenderer = child.AddComponent<MeshRenderer>();
            BoxCollider userCollider = child.AddComponent<BoxCollider>();
            userRenderer.enabled = false;
            userCollider.enabled = false;
            _realm.Update();
            if (renderer.enabled || collider.enabled)
            {
                throw new InvalidOperationException("The arranged root did not enter geometry suppression.");
            }

            return (ghost.GetRequired<Spatial>(), renderer, collider, userRenderer, userCollider);
        }

        private TestGhost CreateDistantGhost()
        {
            _realm.ReferenceFrame = new ReferenceFrame { Position = default, MaxDistance = 10 };
            return _source.PublishPosition("remote", new Double3(50, 0, 0));
        }
    }
}
