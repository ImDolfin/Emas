using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Verifies realm ownership and view selection throughout registration changes.</summary>
    public sealed class RealmManifestationTests : RealmTestFixture
    {
        /// <summary>
        /// A realm can manifest its own ghost but rejects a different realm's ghost with the same key.
        /// </summary>
        [Test]
        public void Manifest_DoesNotAcceptEqualKeyFromAnotherRealm()
        {
            // Arrange
            Kind kind = new Kind("vehicles.car");
            GameObject prefab = new GameObject("Car view");
            prefab.SetActive(false);
            ManifestationBlueprint blueprint = ScriptableObject.CreateInstance<ManifestationBlueprint>();
            Realm secondRealm = new Realm();
            try
            {
                blueprint.Configure(kind, null, null, prefab);
                Realm.RegisterManifestationBlueprint(blueprint);
                TestSource firstSource = new TestSource(kind);
                Realm.GetOrCreateAnchor("simulation", firstSource);
                TestGhost own = firstSource.Publish("42", Variant.None);
                Realm.Update();
                TestSource secondSource = new TestSource(kind);
                secondRealm.GetOrCreateAnchor("simulation", secondSource);
                TestGhost foreign = secondSource.Publish("42", Variant.None);
                secondRealm.Update();

                // Act
                View foreignView = Realm.Manifest(foreign);
                View ownView = Realm.Manifest(own);

                // Assert
                Assert.That(own.Key, Is.EqualTo(foreign.Key));
                Assert.That(foreignView, Is.Null);
                Assert.That(ownView, Is.Not.Null);
                Assert.That(foreign.GetComponentInChildren<View>(), Is.Null);
            }
            finally
            {
                secondRealm.Dispose();
                UnityEngine.Object.DestroyImmediate(blueprint);
                UnityEngine.Object.DestroyImmediate(prefab);
            }
        }

        /// <summary>
        /// Registering a blueprint after publication refreshes a request, and replacing it updates the view without replacing
        /// the root.
        /// </summary>
        [Test]
        public void RegisterManifestationBlueprint_RefreshesLateAndReplacementViews()
        {
            // Arrange
            Kind kind = new Kind("views.late");
            GameObject firstPrefab = new GameObject("first view");
            GameObject secondPrefab = new GameObject("second view");
            ManifestationBlueprint first = ScriptableObject.CreateInstance<ManifestationBlueprint>();
            ManifestationBlueprint second = ScriptableObject.CreateInstance<ManifestationBlueprint>();
            try
            {
                firstPrefab.SetActive(false);
                secondPrefab.SetActive(false);
                first.Configure(kind, null, null, firstPrefab);
                second.Configure(kind, null, null, secondPrefab);

                TestSource source = new TestSource(kind);
                Realm.GetOrCreateAnchor("simulation", source);
                TestGhost ghost = source.Publish("42", Variant.None);
                Realm.Update();

                // Request the view while its mapping is absent.
                Realm.Manifest(ghost);

                // Act
                Realm.RegisterManifestationBlueprint(first);
                Realm.Update();
                View firstView = ghost.GetComponentInChildren<View>();
                string firstViewName = firstView?.gameObject.name;

                // Replace the mapping without making a new request.
                Realm.RegisterManifestationBlueprint(second);
                Realm.Update();
                View secondView = ghost.GetComponentInChildren<View>();

                // Assert
                Assert.That(firstViewName, Is.EqualTo("first view"));
                Assert.That(secondView, Is.Not.SameAs(firstView));
                Assert.That(secondView?.gameObject.name, Is.EqualTo("second view"));
                Assert.That(Realm.Query().Single(), Is.SameAs(ghost));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(first);
                UnityEngine.Object.DestroyImmediate(second);
                UnityEngine.Object.DestroyImmediate(firstPrefab);
                UnityEngine.Object.DestroyImmediate(secondPrefab);
            }
        }

        /// <summary>
        /// Removing one anchor leaves the realm's Kind mapping available to existing and future anchors.
        /// </summary>
        [Test]
        public void RealmBlueprint_AppliesToEveryAnchorAndSurvivesAnchorDisposal()
        {
            // Arrange
            Kind kind = new Kind("views.shared");
            GameObject firstView = new GameObject("first view");
            GameObject nextView = new GameObject("next view");
            ManifestationBlueprint blueprint = ScriptableObject.CreateInstance<ManifestationBlueprint>();
            try
            {
                firstView.SetActive(false);
                nextView.SetActive(false);
                blueprint.Configure(kind, null, null, firstView);
                Realm.RegisterManifestationBlueprint(blueprint);
                TestSource firstSource = new TestSource(kind);
                TestSource secondSource = new TestSource(kind);
                Anchor firstAnchor = Realm.GetOrCreateAnchor("first", firstSource);
                Anchor secondAnchor = Realm.GetOrCreateAnchor("second", secondSource);

                TestGhost first = firstSource.Publish("one", Variant.None);
                TestGhost second = secondSource.Publish("one", Variant.None);
                Realm.Update();
                Realm.Manifest(first);
                Realm.Manifest(second);

                // Act
                blueprint.Configure(kind, null, null, nextView);
                Realm.RegisterManifestationBlueprint(blueprint);
                Realm.Update();
                string refreshedView = first.GetComponentInChildren<View>()?.gameObject.name;

                firstAnchor.Dispose();
                TestSource laterSource = new TestSource(kind);
                Anchor laterAnchor = Realm.GetOrCreateAnchor("later", laterSource);
                TestGhost later = laterSource.Publish("two", Variant.None);
                Realm.Update();
                View laterView = Realm.Manifest(later);

                // Assert
                Assert.That(refreshedView, Is.EqualTo("next view"));
                Assert.That(second.GetComponentInChildren<View>()?.gameObject.name, Is.EqualTo("next view"));
                Assert.That(secondAnchor.Transform.Find("one"), Is.SameAs(second.transform));
                Assert.That(laterAnchor.Transform.Find("two"), Is.SameAs(later.transform));
                Assert.That(laterView?.gameObject.name, Is.EqualTo("next view"));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(blueprint);
                UnityEngine.Object.DestroyImmediate(firstView);
                UnityEngine.Object.DestroyImmediate(nextView);
            }
        }

        /// <summary>
        /// Shared assets keep each realm's previous settings until that realm registers again.
        /// </summary>
        [Test]
        public void ManifestationBlueprint_SharedAssetUsesIndependentRegistrationSnapshots()
        {
            // Arrange
            Kind kind = new Kind("views.shared.snapshot");
            GameObject oldPrefab = new GameObject("old view");
            GameObject newPrefab = new GameObject("new view");
            ManifestationBlueprint shared = ScriptableObject.CreateInstance<ManifestationBlueprint>();
            Realm otherRealm = new Realm();
            try
            {
                oldPrefab.SetActive(false);
                newPrefab.SetActive(false);
                shared.Configure(kind, null, new[] { new ManifestationVariant("car", oldPrefab) }, null);
                Realm.RegisterManifestationBlueprint(shared);
                Anchor localAnchor = otherRealm.GetOrCreateAnchor("simulation");
                Anchor globalAnchor = Realm.GetOrCreateAnchor("simulation");
                otherRealm.RegisterManifestationBlueprint(shared);
                TestSource localSource = new TestSource(kind);
                TestSource globalSource = new TestSource(kind);
                localAnchor.AddDetector(localSource);
                globalAnchor.AddDetector(globalSource);

                TestGhost localGhost = localSource.Publish("one", new Variant("car"));
                TestGhost globalGhost = globalSource.Publish("one", new Variant("car"));
                Realm.Update();
                otherRealm.Update();

                // Act
                // Request views after editing the asset to test the registered mapping.
                shared.Configure(kind, null, new[] { new ManifestationVariant("car", newPrefab) }, null);
                string localBeforeRegistration = otherRealm.Manifest(localGhost)?.gameObject.name;
                string globalBeforeRegistration = Realm.Manifest(globalGhost)?.gameObject.name;
                otherRealm.RegisterManifestationBlueprint(shared);
                Realm.Update();
                otherRealm.Update();

                // Assert
                Assert.That(new[] { localBeforeRegistration, globalBeforeRegistration }, Is.All.EqualTo("old view"));
                Assert.That(otherRealm.Manifest(localGhost)?.gameObject.name, Is.EqualTo("new view"));
                Assert.That(Realm.Manifest(globalGhost)?.gameObject.name, Is.EqualTo(globalBeforeRegistration));
            }
            finally
            {
                otherRealm.Dispose();
                UnityEngine.Object.DestroyImmediate(shared);
                UnityEngine.Object.DestroyImmediate(oldPrefab);
                UnityEngine.Object.DestroyImmediate(newPrefab);
            }
        }

        /// <summary>
        /// Named LOD variants switch a requested view without replacing the root; demanifesting cancels automatic refresh.
        /// </summary>
        [Test]
        public void VariantChanges_SwitchViewsAndRespectDemanifest()
        {
            // Arrange
            Kind kind = new Kind("vehicles.car");
            GameObject fullPrefab = new GameObject("small car");
            GameObject lowPrefab = new GameObject("small car low");
            ManifestationBlueprint blueprint = ScriptableObject.CreateInstance<ManifestationBlueprint>();
            try
            {
                fullPrefab.SetActive(false);
                lowPrefab.SetActive(false);
                Variant full = new Variant("small_car");
                Variant low = new Variant("small_car_low");
                blueprint.Configure(kind, null, new[]
                {
                    new ManifestationVariant(full.Id, fullPrefab),
                    new ManifestationVariant(low.Id, lowPrefab)
                }, null);
                Realm.RegisterManifestationBlueprint(blueprint);
                TestSource source = new TestSource(kind);
                Realm.GetOrCreateAnchor("simulation", source);
                TestGhost ghost = source.Publish("42", full);
                Realm.Update();

                View view = Realm.Manifest(ghost);

                // Act
                source.Publish("42", low);
                Realm.Update();
                View lowView = ghost.GetComponentInChildren<View>();
                string lowViewName = lowView?.gameObject.name;
                IGhost lowViewRoot = lowView?.Ghost;

                // Cancel the request before changing the variant again.
                Realm.Demanifest(ghost);
                source.Publish("42", full);
                Realm.Update();

                // Assert
                Assert.That(lowViewName, Is.EqualTo("small car low"));
                Assert.That(lowViewRoot, Is.SameAs(ghost));
                Assert.That(lowView, Is.Not.SameAs(view));
                Assert.That(ghost.GetComponentInChildren<View>(), Is.Null);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(blueprint);
                UnityEngine.Object.DestroyImmediate(fullPrefab);
                UnityEngine.Object.DestroyImmediate(lowPrefab);
            }
        }
    }
}
