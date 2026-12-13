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

                // Act and assert. Only accept roots owned by this Realm, even if another Realm has the same Key.
                Assert.That(own.Key, Is.EqualTo(foreign.Key));
                Assert.That(Realm.Manifest(foreign), Is.Null);
                Assert.That(Realm.Manifest(own), Is.Not.Null);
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

                // Act and assert
                Assert.That(Realm.Manifest(ghost), Is.Null);

                // Act. An earlier view request should work once a matching blueprint is registered.
                Realm.RegisterManifestationBlueprint(first);
                Realm.Update();
                View firstView = ghost.GetComponentInChildren<View>();

                // Assert
                Assert.That(firstView, Is.Not.Null);
                Assert.That(firstView.gameObject.name, Is.EqualTo("first view"));

                // Act. Replace the view after changing the blueprint. Keep the same tracked root.
                Realm.RegisterManifestationBlueprint(second);
                Realm.Update();
                View secondView = ghost.GetComponentInChildren<View>();

                // Assert
                Assert.That(secondView, Is.Not.Null);
                Assert.That(secondView, Is.Not.SameAs(firstView));
                Assert.That(secondView.gameObject.name, Is.EqualTo("second view"));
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
        /// All anchors share one Kind mapping; replacement refreshes views everywhere and changes only future roots.
        /// </summary>
        [Test]
        public void RealmBlueprint_AppliesToEveryAnchorAndSurvivesAnchorDisposal()
        {
            // Arrange
            Kind kind = new Kind("views.shared");
            GameObject firstView = new GameObject("first view");
            GameObject nextView = new GameObject("next view");
            GameObject firstRoot = new GameObject("first root");
            GameObject nextRoot = new GameObject("next root");
            ManifestationBlueprint blueprint = ScriptableObject.CreateInstance<ManifestationBlueprint>();
            try
            {
                firstView.SetActive(false);
                nextView.SetActive(false);
                firstRoot.SetActive(false);
                nextRoot.SetActive(false);
                firstRoot.AddComponent<ExtraPart>();
                blueprint.Configure(kind, firstRoot.AddComponent<TestGhost>(), null, firstView);
                Realm.RegisterManifestationBlueprint(blueprint);
                TestSource firstSource = new TestSource(kind);
                TestSource secondSource = new TestSource(kind);
                Anchor firstAnchor = Realm.GetOrCreateAnchor("first", firstSource);
                Anchor secondAnchor = Realm.GetOrCreateAnchor("second", secondSource);

                // Act
                TestGhost first = firstSource.Publish("one", Variant.None);
                TestGhost second = secondSource.Publish("one", Variant.None);
                Realm.Update();

                // Act and assert
                foreach (TestGhost ghost in new[] { first, second })
                {
                    Assert.That(ghost.gameObject.name, Is.EqualTo("one"));
                    Assert.That(ghost.TryGet<IExtraPart>(out IExtraPart part), Is.True);
                    Assert.That(Realm.Manifest(ghost).gameObject.name, Is.EqualTo("first view"));
                }
                Assert.That(firstAnchor.Transform.Find("one"), Is.SameAs(first.transform));
                Assert.That(secondAnchor.Transform.Find("one"), Is.SameAs(second.transform));

                // Act. Registering again updates requested views. Existing roots keep their original components.
                blueprint.Configure(kind, nextRoot.AddComponent<TestGhost>(), null, nextView);
                Realm.RegisterManifestationBlueprint(blueprint);
                Realm.Update();

                // Assert
                foreach (TestGhost ghost in new[] { first, second })
                {
                    Assert.That(ghost.gameObject.name, Is.EqualTo("one"));
                    Assert.That(ghost.TryGet<IExtraPart>(out IExtraPart part), Is.True);
                    Assert.That(ghost.GetComponentInChildren<View>().gameObject.name, Is.EqualTo("next view"));
                    Assert.That(Realm.Query().InAnchor(ghost.Key.AnchorId).Single(), Is.SameAs(ghost));
                }

                // Act
                firstAnchor.Dispose();
                TestSource laterSource = new TestSource(kind);
                Realm.GetOrCreateAnchor("later", laterSource);
                TestGhost later = laterSource.Publish("two", Variant.None);
                Realm.Update();

                // Act and assert
                Assert.That(later.gameObject.name, Is.EqualTo("two"));
                Assert.That(later.TryGet<IExtraPart>(out IExtraPart laterPart), Is.False);
                Assert.That(Realm.Manifest(later).gameObject.name, Is.EqualTo("next view"));
                Assert.That(Realm.Query().Count, Is.EqualTo(2));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(blueprint);
                UnityEngine.Object.DestroyImmediate(firstView);
                UnityEngine.Object.DestroyImmediate(nextView);
                UnityEngine.Object.DestroyImmediate(firstRoot);
                UnityEngine.Object.DestroyImmediate(nextRoot);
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

                // Act
                TestGhost localGhost = localSource.Publish("one", new Variant("car"));
                TestGhost globalGhost = globalSource.Publish("one", new Variant("car"));
                Realm.Update();
                otherRealm.Update();

                // Act and assert
                Assert.That(otherRealm.Manifest(localGhost).gameObject.name, Is.EqualTo("old view"));
                Assert.That(Realm.Manifest(globalGhost).gameObject.name, Is.EqualTo("old view"));

                // Act. Editing the asset must not change settings already registered in either Realm.
                shared.Configure(kind, null, new[] { new ManifestationVariant("car", newPrefab) }, null);

                // Act and assert
                Assert.That(otherRealm.Manifest(localGhost).gameObject.name, Is.EqualTo("old view"));
                Assert.That(Realm.Manifest(globalGhost).gameObject.name, Is.EqualTo("old view"));

                // Act. Register the edited asset in just one Realm first. The other Realm must keep its old settings.
                otherRealm.RegisterManifestationBlueprint(shared);
                Realm.Update();
                otherRealm.Update();

                // Act and assert
                Assert.That(otherRealm.Manifest(localGhost).gameObject.name, Is.EqualTo("new view"));
                Assert.That(Realm.Manifest(globalGhost).gameObject.name, Is.EqualTo("old view"));

                // Act
                Realm.RegisterManifestationBlueprint(shared);
                Realm.Update();
                otherRealm.Update();

                // Act and assert
                Assert.That(Realm.Manifest(globalGhost).gameObject.name, Is.EqualTo("new view"));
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

                // Act
                View view = Realm.Manifest(ghost);

                // Assert
                Assert.That(view.gameObject.name, Is.EqualTo("small car"));
                Assert.That(Realm.Manifest(ghost), Is.SameAs(view));

                // Act and assert. A new Variant updates a requested view while keeping the same Ghost.
                Assert.That(source.Publish("42", low), Is.SameAs(ghost));
                Realm.Update();
                View lowView = ghost.GetComponentInChildren<View>();

                // Assert
                Assert.That(lowView.gameObject.name, Is.EqualTo("small car low"));
                Assert.That(lowView.Ghost, Is.SameAs(ghost));
                Assert.That(lowView, Is.Not.SameAs(view));

                // Act. After cancelling the view request, later Variant changes must not bring the view back.
                Realm.Demanifest(ghost);
                source.Publish("42", full);
                Realm.Update();

                // Act and assert
                Assert.That(ghost.GetComponentInChildren<View>(), Is.Null);
                Assert.That(Realm.Query().OfKind(kind).Single(), Is.SameAs(ghost));
                Assert.That(Realm.Manifest(ghost).gameObject.name, Is.EqualTo("small car"));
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
