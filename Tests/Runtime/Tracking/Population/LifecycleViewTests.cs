using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Covers view refresh, callbacks and queries during realm updates.</summary>
    public sealed class LifecycleViewTests : LifecycleTestSetup
    {
        /// <summary>
        /// Variant-driven view activation observes the completed source update.
        /// </summary>
        [Test]
        public void VariantViewRefresh_WaitsUntilAllSourceUpdatesFinish()
        {
            // Arrange
            TestRealm.RegisterManifestationBlueprint(CreateManifestationBlueprint());
            ProbeSource first = new ProbeSource();
            ProbeSource second = new ProbeSource();
            TestRealm.GetOrCreateAnchor("anchor", first, second);
            ProbeGhost ghost = first.Publish("car", First, 1);
            ProbeGhost other = second.Publish("other", First, 10);
            TestRealm.Update();
            TestRealm.Manifest(ghost);
            List<int> observed = new List<int>();
            ProbeView.Enabled = view =>
            {
                ProbeGhost data = (ProbeGhost)view.GetComponent<global::Emas.View>().Ghost;
                observed.Add(data.Value + other.Value);
            };
            first.Updating = () =>
            {
                // Do not show a requested view until all detector updates have finished.
                ProbeGhost updated = first.Publish("car", Second, 2);
                TestRealm.Manifest(updated);
                updated.Value = 3;
            };
            second.Updating = () => other.Value = 20;

            // Act
            TestRealm.Update();

            // Assert
            Assert.That(observed, Is.EqualTo(new[] { 23 }));
        }

        /// <summary>
        /// Replacing the variant deactivates the previous view.
        /// </summary>
        [Test]
        public void VariantViewRefresh_DeactivatesPreviousView()
        {
            TestRealm.RegisterManifestationBlueprint(CreateManifestationBlueprint());
            ProbeSource source = new ProbeSource();
            TestRealm.GetOrCreateAnchor("anchor", source);
            ProbeGhost ghost = source.Publish("car");
            TestRealm.Update();
            View initial = TestRealm.Manifest(ghost);

            source.Publish("car", Second, 0);
            TestRealm.Update();

            Assert.That(initial.gameObject.activeSelf, Is.False);
        }

        /// <summary>Removing an anchor from a view callback immediately removes its ghosts from lookup.</summary>
        [Test]
        public void ViewActivation_AnchorRemovalClearsIdentityDuringCallback()
        {
            bool? foundDuringCallback = null;
            ManifestWithAnchorRemoval((anchor, ghost, view) =>
                foundDuringCallback = TestRealm.TryGetGhost(ghost.Key, out _));

            Assert.That(foundDuringCallback, Is.False);
        }

        /// <summary>Hierarchy deactivation waits for the callback and completes before Manifest returns.</summary>
        [Test]
        public void ViewActivation_AnchorRemovalDefersHierarchyDeactivationUntilCallbackReturns()
        {
            List<bool> activationStates = new List<bool>();
            GameObject[] hierarchy = null;
            ManifestWithAnchorRemoval((anchor, ghost, view) =>
            {
                hierarchy = new[] { anchor.Transform.gameObject, ghost.gameObject, view };
                foreach (GameObject item in hierarchy)
                {
                    activationStates.Add(item.activeSelf);
                }
            });

            foreach (GameObject item in hierarchy)
            {
                activationStates.Add(item.activeSelf);
            }

            Assert.That(activationStates, Is.EqualTo(new[] { true, true, true, false, false, false }));
        }

        /// <summary>The anchor is no longer registered when Manifest returns after callback removal.</summary>
        [Test]
        public void ViewActivation_AnchorRemovalUnregistersAnchor()
        {
            ManifestWithAnchorRemoval();

            Assert.That(TestRealm.Anchors, Is.Empty);
        }

        /// <summary>Anchor removal from a view callback empties the realm query before Manifest returns.</summary>
        [Test]
        public void ViewActivation_AnchorRemovalClearsQueryMembership()
        {
            ManifestWithAnchorRemoval();

            Assert.That(TestRealm.Query().Count, Is.Zero);
        }

        /// <summary>
        /// Availability notification occurs after a previously requested view is bound and active.
        /// </summary>
        [Test]
        public void AvailabilityNotification_FollowsViewRefresh()
        {
            // Arrange
            TestRealm.RegisterManifestationBlueprint(CreateManifestationBlueprint());
            ProbeSource source = new ProbeSource();
            TestRealm.GetOrCreateAnchor("anchor", source);
            ProbeGhost ghost = source.Publish("car");
            TestRealm.Manifest(ghost);
            bool hadView = false;
            TestRealm.Query().OnAvailable(value => hadView = ghost.GetComponentInChildren<global::Emas.View>() != null);

            // Act
            TestRealm.Update();

            // Assert
            Assert.That(hadView, Is.True);
        }

        /// <summary>
        /// Disposing during notification suppresses subsequent matches.
        /// </summary>
        [Test]
        public void Subscription_CanDisposeItselfDuringNotification()
        {
            // Arrange
            ProbeSource source = new ProbeSource();
            TestRealm.GetOrCreateAnchor("anchor", source);
            IDisposable subscription = null;
            int calls = 0;
            subscription = TestRealm.Query().OnAvailable(ghost =>
            {
                calls++;
                subscription.Dispose();
            });

            // Act
            source.Publish("first");
            source.Publish("second");
            TestRealm.Update();

            // Assert
            Assert.That(calls, Is.EqualTo(1));
        }

        /// <summary>
        /// A live view's component cannot satisfy an additional root interface filter.
        /// </summary>
        [Test]
        public void TypedQuery_ExcludesViewOnlyContracts()
        {
            // Arrange
            TestRealm.RegisterManifestationBlueprint(CreateManifestationBlueprint());
            ProbeSource source = new ProbeSource();
            TestRealm.GetOrCreateAnchor("anchor", source);
            ProbeGhost ghost = source.Publish("car");
            TestRealm.Update();
            TestRealm.Manifest(ghost);

            // Act
            Query rootQuery = TestRealm.Query().With<IProbeData>();
            Query viewQuery = rootQuery.With<IViewOnly>();

            // Assert
            Assert.That(viewQuery.Count, Is.Zero);
        }

        private void ManifestWithAnchorRemoval(Action<Anchor, ProbeGhost, GameObject> afterRemoval = null)
        {
            TestRealm.RegisterManifestationBlueprint(CreateManifestationBlueprint());
            ProbeSource source = new ProbeSource();
            Anchor anchor = TestRealm.GetOrCreateAnchor("anchor", source);
            ProbeGhost ghost = source.Publish("car");
            TestRealm.Update();
            ProbeView.Enabled = view =>
            {
                TestRealm.RemoveAnchor("anchor");
                afterRemoval?.Invoke(anchor, ghost, view.gameObject);
            };

            TestRealm.Manifest(ghost);
        }
    }
}
