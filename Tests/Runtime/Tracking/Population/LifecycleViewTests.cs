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
            View initial = TestRealm.Manifest(ghost);
            List<int> observed = new List<int>();
            int viewsDuringSourceUpdate = -1;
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
                viewsDuringSourceUpdate = observed.Count;
            };
            second.Updating = () => other.Value = 20;

            // Act
            TestRealm.Update();

            // Assert
            Assert.That(viewsDuringSourceUpdate, Is.Zero);
            Assert.That(observed, Is.EqualTo(new[] { 23 }));
            Assert.That(initial.gameObject.activeSelf, Is.False);
            Assert.That(TestRealm.Manifest(ghost).gameObject.name, Is.EqualTo("Second view"));
        }

        /// <summary>
        /// Removing an anchor from a view's activation callback removes its identity immediately.
        /// Hierarchy deactivation waits for that callback to return and completes before Manifest returns.
        /// </summary>
        [Test]
        public void ViewActivation_RemovesAnchorAfterCallbackBeforeReturning()
        {
            // Arrange
            TestRealm.RegisterManifestationBlueprint(CreateManifestationBlueprint());
            ProbeSource source = new ProbeSource();
            Anchor anchor = TestRealm.GetOrCreateAnchor("anchor", source);
            ProbeGhost ghost = source.Publish("car");
            TestRealm.Update();
            GameObject anchorObject = anchor.Transform.gameObject;
            GameObject rootObject = ghost.gameObject;
            GameObject viewObject = null;
            bool removedDuringCallback = false;
            bool hierarchyActiveDuringCallback = false;
            ProbeView.Enabled = view =>
            {
                viewObject = view.gameObject;
                // Remove tracking now, but wait until this callback ends before disabling the scene objects.
                TestRealm.RemoveAnchor("anchor");
                removedDuringCallback = !TestRealm.TryGetGhost(ghost.Key, out IGhost ignored);
                hierarchyActiveDuringCallback = anchorObject.activeSelf && rootObject.activeSelf && viewObject.activeSelf;
            };

            // Act
            TestRealm.Manifest(ghost);

            // Assert
            Assert.That(viewObject, Is.Not.Null);
            Assert.That(removedDuringCallback, Is.True);
            Assert.That(hierarchyActiveDuringCallback, Is.True);
            Assert.That(viewObject.activeSelf, Is.False);
            Assert.That(rootObject.activeSelf, Is.False);
            Assert.That(anchorObject.activeSelf, Is.False);
            Assert.That(TestRealm.Anchors, Is.Empty);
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
            Assert.That(rootQuery.Single(), Is.SameAs(ghost));
            Assert.That(viewQuery.Count, Is.Zero);
        }
    }
}
