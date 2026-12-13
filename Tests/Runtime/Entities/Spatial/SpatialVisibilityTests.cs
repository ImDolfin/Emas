using System;
using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Checks view readiness, range suppression and recovery while tracking continues.</summary>
    public sealed class SpatialVisibilityTests : SpatialTestFixture
    {
        /// <summary>The first position fulfills a view request made while only rotation was available.</summary>
        /// <param name="useReference">Whether placement uses a manual reference.</param>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase(false, "ViewWaitsForPosition")]
        [TestCase(true, "ViewWaitsForPosition")]
        [TestCase(false, "RequestManifestsView")]
        [TestCase(true, "RequestManifestsView")]
        [TestCase(false, "ViewUsesFirstPosition")]
        [TestCase(true, "ViewUsesFirstPosition")]
        public void MissingFirstPosition_DefersRequestedViewUntilPositionArrives(bool useReference, string observation)
        {
            // Arrange. Request a view before the source publishes position.
            RegisterView();
            if (useReference)
            {
                _realm.ReferenceFrame = new ReferenceFrame { Position = new Double3(1000, 0, 0) };
            }

            TestGhost ghost = _source.PublishRotation("remote", Quaternion.Euler(0, 45, 0));
            _realm.Update();
            View beforePosition = _realm.Manifest(ghost);
            Vector3 expectedPosition = new Vector3(useReference ? 10 : 1010, 0, 0);

            // Act
            _source.PublishPosition("remote", new Double3(1010, 0, 0));
            _realm.Update();

            // Assert. The original request gets a view only after the root has a position.
            switch (observation)
            {
                case "ViewWaitsForPosition":
                    Assert.That(beforePosition, Is.Null);
                    break;
                case "RequestManifestsView":
                    Assert.That(ActiveView(ghost), Is.Not.Null);
                    break;
                case "ViewUsesFirstPosition":
                    AssertPosition(ghost.transform.position, expectedPosition);
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>Crossing the exact visibility boundary removes the view without changing query membership.</summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("ViewExistsAtBoundary")]
        [TestCase("HidesViewAfterExit")]
        [TestCase("GhostRemainsAvailable")]
        [TestCase("NoDeparture")]
        public void RangeExit_HidesBoundaryViewWithoutChangingMembership(string observation)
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
                switch (observation)
                {
                    case "ViewExistsAtBoundary":
                        Assert.That(hadViewAtBoundary, Is.True);
                        break;
                    case "HidesViewAfterExit":
                        Assert.That(ActiveView(ghost), Is.Null);
                        break;
                    case "GhostRemainsAvailable":
                        Assert.That(ghost.IsAvailable, Is.True);
                        break;
                    case "NoDeparture":
                        Assert.That(departures, Is.Zero);
                        break;
                    default:
                        throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
                }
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

        /// <summary>An out-of-range observation cannot replace a finite Unity transform.</summary>
        /// <param name="useReference">Whether to evaluate the observation through a manual reference.</param>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase(false, "RetainsFiniteTransform")]
        [TestCase(true, "RetainsFiniteTransform")]
        [TestCase(false, "MarksOutOfRange")]
        [TestCase(true, "MarksOutOfRange")]
        public void FarEntity_RetainsFiniteTransform(bool useReference, string observation)
        {
            // Arrange
            if (useReference)
            {
                _realm.ReferenceFrame = new ReferenceFrame { Position = default, MaxDistance = 500 };
            }

            TestGhost ghost = _source.PublishPosition("remote", new Double3(1e100, 0, 0));
            Vector3 retainedPosition = new Vector3(1, 2, 3);
            ghost.transform.position = retainedPosition;

            // Act
            _realm.Update();

            // Assert
            switch (observation)
            {
                case "RetainsFiniteTransform":
                    AssertPosition(ghost.transform.position, retainedPosition);
                    break;
                case "MarksOutOfRange":
                    Assert.That(ghost.GetComponent<Spatial>().IsInRange, Is.False);
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>Recentering makes a previously unrepresentable source position valid in Unity.</summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("BackInRange")]
        [TestCase("ReprojectsStoredPosition")]
        public void FarEntity_ReprojectsStoredPositionWhenTheReferenceRecenters(string observation)
        {
            // Arrange. Accept a position that cannot be represented in Unity's current frame.
            TestGhost ghost = _source.PublishPosition("remote", new Double3(1e100, 0, 0));
            _realm.Update();

            // Act. Recenter without issuing a new source observation.
            _realm.ReferenceFrame = new ReferenceFrame { Position = new Double3(1e100, 0, 0) };
            _realm.Update();

            // Assert
            switch (observation)
            {
                case "BackInRange":
                    Assert.That(ghost.GetComponent<Spatial>().IsInRange, Is.True);
                    break;
                case "ReprojectsStoredPosition":
                    AssertPosition(ghost.transform.position, Vector3.zero);
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>
        /// Root and view activation observe the final reference after all sources have published.
        /// </summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("RootEnabledOnce")]
        [TestCase("RootEnableSeesProjectedPosition")]
        [TestCase("ViewManifests")]
        [TestCase("ViewEnabledOnce")]
        [TestCase("ViewEnableSeesProjectedPosition")]
        public void Projection_PrecedesRootAndViewActivationAcrossSources(string observation)
        {
            bool checkedObservation = false;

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
            switch (observation)
            {
                case "RootEnabledOnce":
                    checkedObservation = true;
                    Assert.That(rootProbe.EnableCount, Is.EqualTo(1));
                    break;
                case "RootEnableSeesProjectedPosition":
                    checkedObservation = true;
                    AssertPosition(rootProbe.PositionOnEnable, new Vector3(0, 0, 20));
                    break;
            }
            View view = ActiveView(remote);
            if (observation == "ViewManifests")
            {
                checkedObservation = true;
                Assert.That(view, Is.Not.Null);
            }
            EnableProbe viewProbe = view.GetComponent<EnableProbe>();
            switch (observation)
            {
                case "ViewEnabledOnce":
                    checkedObservation = true;
                    Assert.That(viewProbe.EnableCount, Is.EqualTo(1));
                    break;
                case "ViewEnableSeesProjectedPosition":
                    checkedObservation = true;
                    AssertPosition(viewProbe.PositionOnEnable, new Vector3(0, 0, 20));
                    break;
            }

            if (!checkedObservation)
            {
                throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>Range suppression includes geometry added to inactive children while the Ghost is out of range.</summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("RendererHidden")]
        [TestCase("ColliderDisabled")]
        public void RangeSuppression_HidesGeometryAddedWhileOutOfRange(string observation)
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
            switch (observation)
            {
                case "RendererHidden":
                    Assert.That(renderer.enabled, Is.False);
                    break;
                case "ColliderDisabled":
                    Assert.That(collider.enabled, Is.False);
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>Releasing range suppression restores only the geometry that Spatial hid.</summary>
        /// <param name="release">The range or Spatial lifecycle transition that releases suppression.</param>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("return", "RestoresRenderer")]
        [TestCase("return", "RestoresCollider")]
        [TestCase("clear reference", "RestoresRenderer")]
        [TestCase("clear reference", "RestoresCollider")]
        [TestCase("disable", "RestoresRenderer")]
        [TestCase("disable", "RestoresCollider")]
        [TestCase("destroy", "RestoresRenderer")]
        [TestCase("destroy", "RestoresCollider")]
        [TestCase("return", "KeepsRendererDisabled")]
        [TestCase("return", "KeepsColliderDisabled")]
        [TestCase("clear reference", "KeepsRendererDisabled")]
        [TestCase("clear reference", "KeepsColliderDisabled")]
        [TestCase("disable", "KeepsRendererDisabled")]
        [TestCase("disable", "KeepsColliderDisabled")]
        [TestCase("destroy", "KeepsRendererDisabled")]
        [TestCase("destroy", "KeepsColliderDisabled")]
        public void RangeSuppression_RestoresOriginalRendererAndColliderStates(string release, string observation)
        {
            // Arrange. Give Spatial both enabled and user-disabled geometry to manage.
            TestGhost ghost = CreateDistantGhost();
            MeshRenderer renderer = ghost.gameObject.AddComponent<MeshRenderer>();
            BoxCollider collider = ghost.gameObject.AddComponent<BoxCollider>();
            GameObject child = new GameObject("disabled geometry");
            child.transform.SetParent(ghost.transform, false);
            child.SetActive(false);
            MeshRenderer disabledRenderer = child.AddComponent<MeshRenderer>();
            BoxCollider disabledCollider = child.AddComponent<BoxCollider>();
            disabledRenderer.enabled = false;
            disabledCollider.enabled = false;
            _realm.Update();
            Spatial spatial = ghost.GetRequired<Spatial>();

            // Act. Exercise the transition that releases owned renderer and collider states.
            switch (release)
            {
                case "return":
                    spatial.SetCartesianPosition(new Double3(5, 0, 0));
                    _realm.Update();
                    break;
                case "clear reference":
                    _realm.ReferenceFrame = null;
                    _realm.Update();
                    break;
                case "disable":
                    spatial.enabled = false;
                    break;
                default:
                    UnityEngine.Object.DestroyImmediate(spatial);
                    break;
            }

            // Assert
            switch (observation)
            {
                case "RestoresRenderer":
                    Assert.That(renderer.enabled, Is.True);
                    break;
                case "RestoresCollider":
                    Assert.That(collider.enabled, Is.True);
                    break;
                case "KeepsRendererDisabled":
                    Assert.That(disabledRenderer.enabled, Is.False);
                    break;
                case "KeepsColliderDisabled":
                    Assert.That(disabledCollider.enabled, Is.False);
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        private TestGhost CreateDistantGhost()
        {
            _realm.ReferenceFrame = new ReferenceFrame { Position = default, MaxDistance = 10 };
            return _source.PublishPosition("remote", new Double3(50, 0, 0));
        }
    }
}
