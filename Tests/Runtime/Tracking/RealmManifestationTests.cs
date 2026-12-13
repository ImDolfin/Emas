using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Verifies realm ownership and view selection throughout registration changes.</summary>
    public sealed class RealmManifestationTests : RealmTestFixture
    {
        private static readonly Kind VehicleKind = new Kind("vehicles.car");
        private static readonly Variant Full = new Variant("small_car");
        private static readonly Variant Low = new Variant("small_car_low");
        private readonly List<Object> _assets = new List<Object>();

        /// <summary>Releases temporary blueprint assets and prefab templates.</summary>
        [TearDown]
        public void TearDownAssets()
        {
            foreach (Object asset in _assets)
            {
                Object.DestroyImmediate(asset);
            }

            _assets.Clear();
        }

        /// <summary>Manifest rejects a foreign root even if a local root has the same key.</summary>
        [Test]
        public void Manifest_RejectsEqualKeyFromAnotherRealm()
        {
            Realm.RegisterManifestationBlueprint(CreateBlueprint("Car view"));
            PublishGhost(Realm);
            using (Realm other = new Realm())
            {
                TestGhost foreign = PublishGhost(other);

                View result = Realm.Manifest(foreign);

                Assert.That(result, Is.Null);
            }
        }

        /// <summary>Manifest does not attach a view to a foreign root.</summary>
        [Test]
        public void Manifest_DoesNotChangeForeignHierarchy()
        {
            Realm.RegisterManifestationBlueprint(CreateBlueprint("Car view"));
            PublishGhost(Realm);
            using (Realm other = new Realm())
            {
                TestGhost foreign = PublishGhost(other);

                Realm.Manifest(foreign);

                Assert.That(foreign.GetComponentInChildren<View>(), Is.Null);
            }
        }

        /// <summary>A registered blueprint can manifest its realm's tracked root.</summary>
        [Test]
        public void Manifest_AcceptsOwnRoot()
        {
            Realm.RegisterManifestationBlueprint(CreateBlueprint("Car view"));
            TestGhost own = PublishGhost(Realm);

            View result = Realm.Manifest(own);

            Assert.That(result, Is.Not.Null);
        }

        /// <summary>Late blueprint registration refreshes a pending manifestation request.</summary>
        [Test]
        public void RegisterManifestationBlueprint_RefreshesPendingRequest()
        {
            TestGhost ghost = PublishGhost(Realm);
            Realm.Manifest(ghost);

            Realm.RegisterManifestationBlueprint(CreateBlueprint("first view"));
            Realm.Update();

            Assert.That(ghost.GetComponentInChildren<View>()?.gameObject.name, Is.EqualTo("first view"));
        }

        /// <summary>Replacing a registered mapping creates the newly selected view without another request.</summary>
        [Test]
        public void RegisterManifestationBlueprint_RefreshesExistingView()
        {
            TestGhost ghost = PublishGhost(Realm);
            Realm.RegisterManifestationBlueprint(CreateBlueprint("first view"));
            Realm.Manifest(ghost);

            Realm.RegisterManifestationBlueprint(CreateBlueprint("second view"));
            Realm.Update();

            Assert.That(ghost.GetComponentInChildren<View>()?.gameObject.name, Is.EqualTo("second view"));
        }

        /// <summary>Replacing a registered mapping preserves the root in the realm population.</summary>
        [Test]
        public void RegisterManifestationBlueprint_RefreshPreservesRoot()
        {
            TestGhost ghost = PublishGhost(Realm);
            Realm.RegisterManifestationBlueprint(CreateBlueprint("first view"));
            Realm.Manifest(ghost);

            Realm.RegisterManifestationBlueprint(CreateBlueprint("second view"));
            Realm.Update();

            Assert.That(Realm.Query().Single(), Is.SameAs(ghost));
        }

        /// <summary>Replacing a realm blueprint refreshes requests on all registered anchors.</summary>
        [Test]
        public void RealmBlueprint_RefreshesViewsOnEveryAnchor()
        {
            Realm.RegisterManifestationBlueprint(CreateBlueprint("first view"));
            TestGhost first = PublishGhost(Realm, "first");
            TestGhost second = PublishGhost(Realm, "second");
            Realm.Manifest(first);
            Realm.Manifest(second);

            Realm.RegisterManifestationBlueprint(CreateBlueprint("next view"));
            Realm.Update();

            Assert.That(new[]
            {
                first.GetComponentInChildren<View>()?.gameObject.name,
                second.GetComponentInChildren<View>()?.gameObject.name
            }, Is.All.EqualTo("next view"));
        }

        /// <summary>Removing an anchor keeps the realm blueprint available for later anchors.</summary>
        [Test]
        public void RealmBlueprint_AppliesToAnchorsCreatedAfterDisposal()
        {
            Realm.RegisterManifestationBlueprint(CreateBlueprint("next view"));
            TestGhost first = PublishGhost(Realm, "first");
            Realm.Manifest(first);
            first.Anchor.Dispose();

            TestGhost later = PublishGhost(Realm, "later");
            View laterView = Realm.Manifest(later);

            Assert.That(laterView?.gameObject.name, Is.EqualTo("next view"));
        }

        /// <summary>Removing an anchor leaves another live anchor's root parented to that anchor.</summary>
        [Test]
        public void RealmBlueprint_AnchorRemovalPreservesOtherRootParent()
        {
            Realm.RegisterManifestationBlueprint(CreateBlueprint("first view"));
            TestGhost first = PublishGhost(Realm, "first");
            TestGhost second = PublishGhost(Realm, "second");
            Realm.Manifest(first);
            Realm.Manifest(second);
            Anchor secondAnchor = second.Anchor;
            Realm.RegisterManifestationBlueprint(CreateBlueprint("next view"));
            Realm.Update();

            first.Anchor.Dispose();

            Assert.That(secondAnchor.Transform.Find("42"), Is.SameAs(second.transform));
        }

        /// <summary>A root published after anchor disposal is parented to its new anchor.</summary>
        [Test]
        public void RealmBlueprint_NewRootUsesNewAnchorParent()
        {
            Realm.RegisterManifestationBlueprint(CreateBlueprint("next view"));
            TestGhost first = PublishGhost(Realm, "first");
            Realm.Manifest(first);
            first.Anchor.Dispose();

            TestGhost later = PublishGhost(Realm, "later");
            Realm.Manifest(later);

            Assert.That(later.Anchor.Transform.Find("42"), Is.SameAs(later.transform));
        }

        /// <summary>Editing a shared blueprint asset does not change an existing registration.</summary>
        [Test]
        public void ManifestationBlueprint_MappingStaysAtRegisteredSnapshot()
        {
            using (Realm other = new Realm())
            {
                ManifestationBlueprint shared = RegisterSharedBlueprint(other);
                TestGhost inFirst = PublishGhost(Realm, variant: Full);
                TestGhost inSecond = PublishGhost(other, variant: Full);

                ConfigureNamedAppearance(shared, "new view");

                Assert.That(new[] { Realm.Manifest(inFirst)?.gameObject.name, other.Manifest(inSecond)?.gameObject.name },
                    Is.All.EqualTo("old view"));
            }
        }

        /// <summary>Re-registering a shared asset updates only the selected realm.</summary>
        /// <param name="readUpdatedRealm">Whether to read the realm that re-registered the asset.</param>
        /// <param name="expected">The expected registered view name.</param>
        [TestCase(true, "new view", TestName = "ManifestationBlueprint_ReRegistrationRefreshesSelectedRealm")]
        [TestCase(false, "old view", TestName = "ManifestationBlueprint_ReRegistrationPreservesOtherRealm")]
        public void ManifestationBlueprint_SharedRegistrationsRemainIndependent(bool readUpdatedRealm, string expected)
        {
            using (Realm other = new Realm())
            {
                ManifestationBlueprint shared = RegisterSharedBlueprint(other);
                TestGhost inFirst = PublishGhost(Realm, variant: Full);
                TestGhost inSecond = PublishGhost(other, variant: Full);
                Realm.Manifest(inFirst);
                other.Manifest(inSecond);

                ConfigureNamedAppearance(shared, "new view");
                other.RegisterManifestationBlueprint(shared);
                Realm.Update();
                other.Update();
                View selected = readUpdatedRealm ? other.Manifest(inSecond) : Realm.Manifest(inFirst);

                Assert.That(selected?.gameObject.name, Is.EqualTo(expected));
            }
        }

        /// <summary>Changing to a named LOD variant refreshes the active appearance.</summary>
        [Test]
        public void VariantChanges_SwitchesToNamedLod()
        {
            TestGhost ghost = ManifestFullVariant(out TestSource source);

            source.Publish("42", Low);
            Realm.Update();

            Assert.That(ghost.GetComponentInChildren<View>()?.gameObject.name, Is.EqualTo("small car low"));
        }

        /// <summary>A refreshed variant view remains linked to the same tracked root.</summary>
        [Test]
        public void VariantChanges_RefreshedViewUsesOriginalRoot()
        {
            TestGhost ghost = ManifestFullVariant(out TestSource source);

            source.Publish("42", Low);
            Realm.Update();

            Assert.That(ghost.GetComponentInChildren<View>()?.Ghost, Is.SameAs(ghost));
        }

        /// <summary>Demanifesting cancels future variant-driven view refreshes.</summary>
        [Test]
        public void VariantChanges_RespectsDemanifest()
        {
            TestGhost ghost = ManifestFullVariant(out TestSource source);
            Realm.Demanifest(ghost);

            source.Publish("42", Low);
            Realm.Update();

            Assert.That(ghost.GetComponentInChildren<View>(), Is.Null);
        }

        private static TestGhost PublishGhost(Realm realm, string anchorId = "simulation", Variant variant = default)
        {
            TestSource source = new TestSource(VehicleKind);
            realm.GetOrCreateAnchor(anchorId, source);
            TestGhost ghost = source.Publish("42", variant);
            realm.Update();
            return ghost;
        }

        private ManifestationBlueprint RegisterSharedBlueprint(Realm other)
        {
            ManifestationBlueprint shared = CreateBlueprint();
            ConfigureNamedAppearance(shared, "old view");
            Realm.RegisterManifestationBlueprint(shared);
            other.RegisterManifestationBlueprint(shared);
            return shared;
        }

        private void ConfigureNamedAppearance(ManifestationBlueprint blueprint, string viewName)
        {
            blueprint.Configure(
                VehicleKind, null, new[] { new ManifestationVariant(Full.Id, CreatePrefab(viewName)) }, null);
        }

        private TestGhost ManifestFullVariant(out TestSource source)
        {
            ManifestationBlueprint blueprint = CreateBlueprint();
            blueprint.Configure(VehicleKind, null, new[]
            {
                new ManifestationVariant(Full.Id, CreatePrefab("small car")),
                new ManifestationVariant(Low.Id, CreatePrefab("small car low"))
            }, null);
            Realm.RegisterManifestationBlueprint(blueprint);
            source = new TestSource(VehicleKind);
            Realm.GetOrCreateAnchor("simulation", source);
            TestGhost ghost = source.Publish("42", Full);
            Realm.Update();
            Realm.Manifest(ghost);
            return ghost;
        }

        private ManifestationBlueprint CreateBlueprint(string viewName = null)
        {
            ManifestationBlueprint blueprint = ScriptableObject.CreateInstance<ManifestationBlueprint>();
            _assets.Add(blueprint);
            if (viewName != null)
            {
                blueprint.Configure(VehicleKind, null, null, CreatePrefab(viewName));
            }

            return blueprint;
        }

        private GameObject CreatePrefab(string name)
        {
            GameObject prefab = new GameObject(name);
            prefab.SetActive(false);
            _assets.Add(prefab);
            return prefab;
        }
    }
}
