using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Tests
{
    /// <summary>Covers root identity from preparation through manifestation and removal.</summary>
    public sealed class PresencePipelineTests : PresenceTestSetup
    {
        private sealed class RemovalCallback : MonoBehaviour
        {
            /// <summary>Stores the callback to run when Unity disables the component.</summary>
            internal Action Disabled;

            private void OnDisable()
            {
                Action disabled = Disabled;
                Disabled = null;
                disabled?.Invoke();
            }
        }

        private readonly List<UnityEngine.Object> _assets = new List<UnityEngine.Object>();

        /// <summary>Releases temporary blueprints and prefab templates.</summary>
        [TearDown]
        public void TearDownAssets()
        {
            foreach (UnityEngine.Object asset in _assets)
            {
                UnityEngine.Object.DestroyImmediate(asset);
            }

            _assets.Clear();
        }

        /// <summary>Preparation alone does not publish a presence.</summary>
        [Test]
        public void Prepare_DoesNotExposePresenceUntilDetection()
        {
            TestRealm.GetOrCreateAnchor("sdk");

            PipelineGhost root = TestRealm.Prepare<PipelineGhost>("sdk", TrackedKind, "prepared");

            Assert.That(TestRealm.TryGetPresence(root.Key, out _), Is.False);
        }

        /// <summary>Preparation exposes the root to key lookup.</summary>
        [Test]
        public void Prepare_ExposesRootToLookup()
        {
            TestRealm.GetOrCreateAnchor("sdk");

            PipelineGhost root = TestRealm.Prepare<PipelineGhost>("sdk", TrackedKind, "prepared");
            bool found = TestRealm.TryGetGhost(root.Key, out IGhost lookup);

            Assert.That((found, lookup), Is.EqualTo((true, (IGhost)root)));
        }

        /// <summary>Detection exposes a pending presence to key lookup before an update.</summary>
        [Test]
        public void Detect_ExposesPendingPresenceToLookup()
        {
            PrepareForDetection(out Detector detector);

            Presence detected = detector.PublishMetadata("prepared", "Claimed car");
            bool found = TestRealm.TryGetPresence(detected.Key, out Presence pending);

            Assert.That((found, pending), Is.EqualTo((true, detected)));
        }

        /// <summary>Detection does not add a pending presence to queries before an update.</summary>
        [Test]
        public void Detect_LeavesPendingPresenceOutOfQuery()
        {
            PrepareForDetection(out Detector detector);

            detector.PublishMetadata("prepared", "Claimed car");

            Assert.That(TestRealm.Query().Count, Is.Zero);
        }

        /// <summary>Updating publishes the prepared root when a detection has claimed it.</summary>
        [Test]
        public void Detect_ClaimsPreparedRootForQueries()
        {
            PipelineGhost prepared = PrepareForDetection(out Detector detector);
            detector.PublishMetadata("prepared", "Claimed car");

            TestRealm.Update();

            Assert.That(TestRealm.Query().OfKind(TrackedKind).Single(), Is.SameAs(prepared));
        }

        /// <summary>The departing root's ownership clears before its disable callback.</summary>
        [Test]
        public void RemovalCallback_RunsAfterOwnerClears()
        {
            Anchor observedOwner = null;
            bool callbackRan = false;
            RemoveAndRediscover(out _, out _, out _, root =>
            {
                callbackRan = true;
                observedOwner = root.Anchor;
            });

            Assert.That((callbackRan, observedOwner), Is.EqualTo((true, (Anchor)null)));
        }

        /// <summary>Rediscovery during removal creates a distinct presence for the same key.</summary>
        [Test]
        public void RemovalCallback_RediscoveryCreatesNewPresenceForSameKey()
        {
            Presence replacement = RemoveAndRediscover(out _, out Presence original, out _);

            Assert.That(replacement, Is.Not.Null.And.Not.SameAs(original).And.Property(nameof(Presence.Key))
                .EqualTo(original.Key));
        }

        /// <summary>Rediscovery during removal creates a distinct root.</summary>
        [Test]
        public void RemovalCallback_RediscoveryCreatesNewRoot()
        {
            Presence replacement = RemoveAndRediscover(out _, out _, out Ghost original);

            Assert.That(replacement.Root, Is.Not.Null.And.Not.SameAs(original));
        }

        /// <summary>The removed root cannot publish cached data after rediscovery.</summary>
        [Test]
        public void RemovalCallback_RejectsCachedPublicationOfRemovedRoot()
        {
            RemoveAndRediscover(out Detector detector, out _, out Ghost originalRoot);

            Assert.Throws<ArgumentException>(() => detector.PublishCached(originalRoot));
        }

        /// <summary>Rediscovery does not prevent end-of-frame destruction of the old root.</summary>
        /// <returns>Unity frames through destruction of the old root.</returns>
        [UnityTest]
        public IEnumerator RemovalCallback_OldRootIsDestroyed()
        {
            RemoveAndRediscover(out _, out _, out Ghost originalRoot);

            TestRealm.Update();
            yield return null;

            Assert.That(originalRoot == null, Is.True);
        }

        /// <summary>Deferred destruction of an old root does not remove its replacement from lookup.</summary>
        /// <returns>Unity frames through destruction of the old root.</returns>
        [UnityTest]
        public IEnumerator RemovalCallback_DelayedCleanupKeepsReplacementInLookup()
        {
            Presence replacement = RemoveAndRediscover(out _, out Presence original, out _);

            TestRealm.Update();
            yield return null;
            bool found = TestRealm.TryGetPresence(original.Key, out Presence lookup);

            Assert.That((found, lookup), Is.EqualTo((true, replacement)));
        }

        /// <summary>Deferred destruction of an old root does not remove its replacement from queries.</summary>
        /// <returns>Unity frames through destruction of the old root.</returns>
        [UnityTest]
        public IEnumerator RemovalCallback_DelayedCleanupKeepsReplacementInQueries()
        {
            Presence replacement = RemoveAndRediscover(out _, out _, out _);

            TestRealm.Update();
            yield return null;

            Assert.That(TestRealm.Query().Single(), Is.SameAs(replacement.Root));
        }

        /// <summary>A presence can request its blueprint's configured fallback view.</summary>
        [Test]
        public void Manifest_PresenceRequestsFallbackView()
        {
            Presence presence = PublishWithFallbackView();

            View view = TestRealm.Manifest(presence);

            Assert.That(view?.gameObject.name, Is.EqualTo("presence view"));
        }

        /// <summary>A presence manifestation links the view to the presence's root.</summary>
        [Test]
        public void Manifest_PresenceViewUsesTrackedRoot()
        {
            Presence presence = PublishWithFallbackView();
            Ghost root = presence.Root;

            View view = TestRealm.Manifest(presence);

            Assert.That(view?.Ghost, Is.SameAs(root));
        }

        /// <summary>Repeated manifestation of a presence reuses the active view.</summary>
        [Test]
        public void Manifest_RepeatedRequestReusesPresenceView()
        {
            Presence presence = PublishWithFallbackView();
            View first = TestRealm.Manifest(presence);

            View repeated = TestRealm.Manifest(presence);

            Assert.That(repeated, Is.SameAs(first));
        }

        /// <summary>Demanifesting a presence removes its active view.</summary>
        [Test]
        public void Demanifest_RemovesPresenceView()
        {
            Presence presence = PublishWithFallbackView();
            TestRealm.Manifest(presence);

            TestRealm.Demanifest(presence);

            Assert.That(presence.Root.GetComponentInChildren<View>(), Is.Null);
        }

        /// <summary>Demanifesting a presence leaves its root available.</summary>
        [Test]
        public void Demanifest_LeavesPresenceAvailable()
        {
            Presence presence = PublishWithFallbackView();
            TestRealm.Manifest(presence);

            TestRealm.Demanifest(presence);

            Assert.That(presence.IsAvailable, Is.True);
        }

        /// <summary>A metadata-only report without a blueprint uses a plain Ghost.</summary>
        [Test]
        public void MetadataOnlyDetection_UsesPlainGhost()
        {
            Presence presence = PublishMetadataOnly();

            Assert.That(presence.Root, Is.TypeOf<Ghost>());
        }

        /// <summary>A metadata-only report names the root by entity ID.</summary>
        [Test]
        public void MetadataOnlyDetection_NamesRootByEntityId()
        {
            Presence presence = PublishMetadataOnly();

            Assert.That(presence.Root.gameObject.name, Is.EqualTo("silent"));
        }

        /// <summary>A metadata-only report stores the display name independently of the entity ID.</summary>
        [Test]
        public void MetadataOnlyDetection_RetainsDisplayName()
        {
            Presence presence = PublishMetadataOnly();

            Assert.That(presence.Name, Is.EqualTo("Silent object"));
        }

        /// <summary>A metadata-only report without a blueprint attaches no traits.</summary>
        [Test]
        public void MetadataOnlyDetection_DoesNotAttachTraits()
        {
            Presence presence = PublishMetadataOnly();

            Assert.That(presence.Root.GetComponents<Trait>(), Is.Empty);
        }

        /// <summary>A metadata-only report participates in the realm query.</summary>
        [Test]
        public void MetadataOnlyDetection_PublishesRootToQuery()
        {
            Presence presence = PublishMetadataOnly();

            Assert.That(TestRealm.Query().Single(), Is.SameAs(presence.Root));
        }

        /// <summary>A metadata-only report without a blueprint has no view.</summary>
        [Test]
        public void MetadataOnlyDetection_HasNoManifestation()
        {
            Presence presence = PublishMetadataOnly();

            View view = TestRealm.Manifest(presence);

            Assert.That(view, Is.Null);
        }

        /// <summary>Prefab traits resolve to its clone during initialization.</summary>
        [Test]
        public void PlainGhostPrefab_TraitsResolveClonedRoot()
        {
            var observations = new List<(Ghost Resolved, Ghost Expected)>();

            PublishPrefabRoots(out _, out _, out _, (presence, root) =>
                observations.Add((root.GetRequired<PipelinePositionTrait>().Ghost, root)));

            Assert.That(observations.ConvertAll(pair => ReferenceEquals(pair.Resolved, pair.Expected)),
                Is.EqualTo(new[] { true, true }));
        }

        /// <summary>Prefab roots are named for their entity IDs before initialization runs.</summary>
        [Test]
        public void PlainGhostPrefab_InitializerSeesEntityIdName()
        {
            List<string> names = new List<string>();

            PublishPrefabRoots(out _, out _, out _, (presence, root) => names.Add(root.gameObject.name));

            Assert.That(names, Is.EqualTo(new[] { "named-prefab-target", "named-prefab-origin" }));
        }

        /// <summary>Active prefab clones can be found by their entity ID names.</summary>
        [Test]
        public void PlainGhostPrefab_UnityFindsActiveEntityRoots()
        {
            Presence target = PublishPrefabRoots(out Presence origin, out _, out _);

            GameObject targetObject = GameObject.Find("named-prefab-target");
            GameObject originObject = GameObject.Find("named-prefab-origin");

            Assert.That(new[] { targetObject, originObject },
                Is.EqualTo(new[] { target.Root.gameObject, origin.Root.gameObject }));
        }

        /// <summary>The target projects against the followed origin on both the first and later updates.</summary>
        [Test]
        public void PlainGhostPrefab_ProjectsWithLatestFollowedOrigin()
        {
            Presence target = PublishPrefabRoots(out _, out Reading originData, out Reading targetData);
            Vector3 firstPosition = target.Root.transform.position;

            originData.Position = new Double3(1005, 0, 0);
            TestRealm.Update();

            Assert.That(new[] { firstPosition, target.Root.transform.position },
                Is.EqualTo(new[] { new Vector3(10, 0, 0), new Vector3(5, 0, 0) }));
            GC.KeepAlive(targetData);
            GC.KeepAlive(originData);
        }

        private PipelineGhost PrepareForDetection(out Detector detector)
        {
            Anchor anchor = TestRealm.GetOrCreateAnchor("sdk");
            PipelineGhost root = TestRealm.Prepare<PipelineGhost>("sdk", TrackedKind, "prepared");
            detector = new Detector();
            anchor.AddDetector(detector);
            return root;
        }

        private Presence RemoveAndRediscover(
            out Detector detector, out Presence original, out Ghost originalRoot, Action<Ghost> onDisable = null)
        {
            Detector source = new Detector();
            TestRealm.GetOrCreateAnchor("sdk", source);
            original = source.PublishMetadata("one", "Original entity");
            Ghost root = original.Root;
            TestRealm.Update();
            Presence replacement = null;
            RemovalCallback callback = root.gameObject.AddComponent<RemovalCallback>();
            callback.Disabled = () =>
            {
                onDisable?.Invoke(root);
                replacement = source.PublishMetadata("one", "Replacement entity");
            };

            source.Lose("one");
            detector = source;
            originalRoot = root;
            return replacement;
        }

        private Presence PublishWithFallbackView()
        {
            GameObject prefab = new GameObject("presence view");
            prefab.SetActive(false);
            _assets.Add(prefab);
            ManifestationBlueprint blueprint = ScriptableObject.CreateInstance<ManifestationBlueprint>();
            _assets.Add(blueprint);
            blueprint.Configure(TrackedKind, null, null, prefab);
            TestRealm.RegisterManifestationBlueprint(blueprint);
            Detector detector = new Detector();
            TestRealm.GetOrCreateAnchor("sdk", detector);
            Presence presence = detector.PublishMetadata("car-2", "SUV two");
            TestRealm.Update();
            return presence;
        }

        private Presence PublishMetadataOnly()
        {
            Detector detector = new Detector();
            TestRealm.GetOrCreateAnchor("sdk", detector);
            Presence presence = detector.PublishMetadata("silent", "Silent object");
            TestRealm.Update();
            return presence;
        }

        private Presence PublishPrefabRoots(
            out Presence origin, out Reading originData, out Reading targetData, Action<Presence, Ghost> initialized = null)
        {
            GameObject prefab = new GameObject("composed ghost");
            prefab.SetActive(false);
            _assets.Add(prefab);
            Ghost prefabGhost = prefab.AddComponent<Ghost>();
            prefab.AddComponent<Spatial>();
            prefab.AddComponent<PipelinePositionTrait>();
            ManifestationBlueprint blueprint = ScriptableObject.CreateInstance<ManifestationBlueprint>();
            _assets.Add(blueprint);
            blueprint.Configure(TrackedKind, prefabGhost, null, null);
            TestRealm.RegisterManifestationBlueprint(blueprint);
            TestRealm.RegisterPresenceInitializer<Ghost>(TrackedKind, (presence, root) =>
            {
                initialized?.Invoke(presence, root);
                root.GetRequired<PipelinePositionTrait>().Bind(() => ((Reading)presence.Source).Position);
            });
            TestRealm.ReferenceFrame = new ReferenceFrame
            {
                Source = SpatialSetup.Source(TestRealm, new Key("sdk", TrackedKind, "named-prefab-origin"))
            };
            SpatialSetup.For(TestRealm).Timing.ClockReference = TestRealm.ReferenceFrame.Source;
            Detector detector = new Detector();
            TestRealm.GetOrCreateAnchor("sdk", detector);
            targetData = new Reading(new Double3(1010, 0, 0), 0);
            originData = new Reading(new Double3(1000, 0, 0), 0);
            Presence target = detector.Arrive("named-prefab-target", targetData);
            origin = detector.Arrive("named-prefab-origin", originData);
            TestRealm.Update();
            GC.KeepAlive(targetData);
            return target;
        }
    }
}
