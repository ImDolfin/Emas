using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Tests
{
    /// <summary>
    /// Verifies exact identity lookup and searchable root membership independently of query availability.
    /// </summary>
    public sealed class LookupTests
    {
        private sealed class TestGhost : Ghost
        {
        }

        [RequireComponent(typeof(Spatial))]
        private sealed class AttachedGhost : Ghost
        {
        }

        private sealed class RemovalCallback : MonoBehaviour
        {
            internal Action Disabled;

            private void OnDisable()
            {
                Action disabled = Disabled;
                Disabled = null;
                disabled?.Invoke();
            }
        }

        private sealed class Probe : PresenceDetector
        {
            internal TestGhost Publish(string id, Kind? kind = null)
            {
                return GetOrCreate<TestGhost>(id, kind ?? Kind, null, "Shared name");
            }

            internal Presence PublishMetadata(string id, Kind kind, object source = null)
            {
                return Detect(id, kind, name: "Shared name", source: source);
            }

            internal void PublishCached(IGhost ghost)
            {
                MarkPublished(ghost);
            }

            internal void Delete(string id)
            {
                Disappear(Kind, id);
            }
        }

        private static readonly Kind Kind = new Kind("lookup");
        private readonly List<UnityEngine.Object> _assets = new List<UnityEngine.Object>();
        private Realm _realm;

        /// <summary>
        /// Creates an isolated realm.
        /// </summary>
        [SetUp]
        public void SetUp()
        {
            _realm = new Realm();
            SpatialSetup.For(_realm).Timing.Playback = new SynchronousPlayback();
        }

        /// <summary>
        /// Releases tracked objects.
        /// </summary>
        [TearDown]
        public void TearDown()
        {
            _realm.Dispose();
            foreach (UnityEngine.Object asset in _assets)
            {
                if (asset != null)
                {
                    UnityEngine.Object.DestroyImmediate(asset);
                }
            }

            _assets.Clear();
        }

        /// <summary>
        /// Missing and incomplete identities return null without creating tracking state.
        /// </summary>
        [Test]
        public void MissingKeys_ReturnFalseWithoutSideEffects()
        {
            // Arrange
            Key[] keys = { default(Key), new Key("anchor", Kind, "missing") };

            // Act
            (bool Found, IGhost Ghost)[] results = keys.Select(key =>
                (_realm.TryGetGhost(key, out IGhost ghost), ghost)).ToArray();

            // Assert
            Assert.That(results, Is.All.EqualTo((false, (IGhost)null)));
            Assert.That(_realm.Anchors, Is.Empty);
        }

        /// <summary>
        /// Case-sensitive anchor, kind and source IDs keep separate roots discoverable even when display names match.
        /// </summary>
        [Test]
        public void Lookup_UsesWholeIdentity()
        {
            // Arrange. Give objects the same display name, but change the case of parts of their Keys.
            Probe source = new Probe();
            _realm.GetOrCreateAnchor("anchor", source);
            TestGhost expected = source.Publish("one");
            TestGhost otherId = source.Publish("One");
            TestGhost otherKind = source.Publish("one", new Kind("Lookup"));
            Probe otherSource = new Probe();
            _realm.GetOrCreateAnchor("Anchor", otherSource);
            TestGhost otherAnchor = otherSource.Publish("one");
            _realm.Update();

            IGhost[] roots = { expected, otherId, otherKind, otherAnchor };

            // Act
            (bool Found, IGhost Ghost)[] results = roots.Select(ghost =>
            {
                Key key = new Key(ghost.Key.AnchorId, ghost.Key.Kind, ghost.Key.EntityId);
                return (_realm.TryGetGhost(key, out IGhost found), found);
            }).ToArray();
            bool unknownCaseFound = _realm.TryGetGhost(new Key("anchor", Kind, "ONE"), out IGhost _);

            // Assert
            Assert.That(results, Is.EqualTo(roots.Select(root => (true, root)).ToArray()));
            Assert.That(unknownCaseFound, Is.False);
        }

        /// <summary>
        /// An initializer can find a pending attachment parent by partial ID through a read-only membership snapshot.
        /// Snapshots stay stable across discovery, removal and disposal. New reads exclude removed or destroyed roots.
        /// </summary>
        [Test]
        public void Ghosts_LinqSearchFindsPendingParentDuringInitialization()
        {
            // Arrange
            Probe source = new Probe();
            _realm.GetOrCreateAnchor("anchor", source);
            TestGhost parent = source.Publish("vehicle-main-123");
            Key parentKey = parent.Key;
            _realm.GetOrCreateAnchor("other");
            TestGhost otherAnchor = _realm.Prepare<TestGhost>("other", Kind, "vehicle-main-456");
            TestGhost spare = _realm.Prepare<TestGhost>("anchor", Kind, "vehicle-spare-789");
            IReadOnlyList<IGhost> original = _realm.Ghosts;
            Kind partKind = new Kind("lookup.part");
            Vector3 offset = new Vector3(1, 2, 3);
            IGhost selectedParent = null;
            bool selectedParentWasAvailable = true;
            _realm.RegisterPresenceInitializer<AttachedGhost>(partKind, (presence, root) =>
            {
                IGhost found = _realm.Ghosts.SingleOrDefault(ghost =>
                    ghost.Key.AnchorId == presence.Key.AnchorId
                    && ghost.Key.Kind == Kind
                    && ghost.Key.EntityId.Contains("vehicle-main-"));
                selectedParent = found;
                selectedParentWasAvailable = found.IsAvailable;
                root.GetRequired<Spatial>().Attach(found.Key, offset);
            });

            // Act
            Presence part = source.PublishMetadata("part-1", partKind);
            _realm.Update();
            Key? attachment = part.Root.GetRequired<Spatial>().AttachedTo;
            Vector3 position = part.Root.transform.position;

            // A fresh snapshot drops explicitly removed and destroyed roots.
            source.Delete("vehicle-main-123");
            UnityEngine.Object.DestroyImmediate(otherAnchor.gameObject);
            IGhost[] remaining = _realm.Ghosts.ToArray();
            Ghost partRoot = part.Root;
            _realm.Dispose();

            // Assert
            Assert.That(selectedParent, Is.SameAs(parent));
            Assert.That(selectedParentWasAvailable, Is.False);
            Assert.That(attachment, Is.EqualTo(parentKey));
            Assert.That(position, Is.EqualTo(offset));
            Assert.That(remaining, Is.EquivalentTo(new IGhost[] { spare, partRoot }));
            Assert.That(_realm.Ghosts, Is.Empty);
            Assert.That(original, Is.EquivalentTo(new IGhost[] { parent, otherAnchor, spare }));
            Assert.Throws<NotSupportedException>(() => ((IList<IGhost>)original).Clear());
        }

        /// <summary>
        /// Explicit disappearance removes an identity from public lookup before Unity destroys its object.
        /// </summary>
        [Test]
        public void Removal_ReturnsFalseImmediately()
        {
            // Arrange
            Probe source = new Probe();
            _realm.GetOrCreateAnchor("anchor", source);
            TestGhost ghost = source.Publish("one");
            Key key = ghost.Key;
            _realm.Update();

            // Act
            source.Delete("one");
            bool found = _realm.TryGetGhost(key, out IGhost removed);

            // Assert
            Assert.That(found, Is.False);
            Assert.That(removed, Is.Null);
        }

        /// <summary>
        /// Destroyed roots leave lookup immediately and end their Presence lifetime at cleanup.
        /// Rediscovery creates a new root and Presence, reports departure before arrival, and rejects stale handles.
        /// </summary>
        /// <param name="updateBeforeRediscovery">
        /// Whether to remove only the Ghost component and let an update clean up before rediscovery.
        /// </param>
        [TestCase(false, TestName = "DestroyedGhost_RediscoveryReplacesDeadIdentityBeforeUpdate")]
        [TestCase(true, TestName = "DestroyedGhost_ComponentRemovalEndsLifetimeBeforeRediscovery")]
        public void DestroyedGhost_RecreatesRootAndPresence(bool updateBeforeRediscovery)
        {
            // Arrange
            GameObject viewPrefab = new GameObject("lookup view");
            viewPrefab.SetActive(false);
            _assets.Add(viewPrefab);
            ManifestationBlueprint blueprint = ScriptableObject.CreateInstance<ManifestationBlueprint>();
            _assets.Add(blueprint);
            blueprint.Configure(Kind, null, null, viewPrefab);
            _realm.RegisterManifestationBlueprint(blueprint);
            _realm.RegisterPresenceInitializer<TestGhost>(Kind, (presence, root) => { });
            Probe source = new Probe();
            _realm.GetOrCreateAnchor("anchor", source);
            object initialSource = new object();
            Presence original = source.PublishMetadata("one", Kind, initialSource);
            Ghost ghost = original.Root;
            GameObject rootObject = ghost.gameObject;
            Key key = original.Key;
            Probe healthySource = new Probe();
            _realm.GetOrCreateAnchor("healthy", healthySource);
            TestGhost healthy = healthySource.Publish("peer");
            _realm.Update();
            View originalView = _realm.Manifest(original);
            Query query = _realm.Query().InAnchor("anchor");
            Query typed = query.With<TestGhost>();
            List<Key> departures = new List<Key>();
            List<string> notifications = new List<string>();
            object nextSource = new object();
            using (typed.Observe(match =>
            {
                notifications.Add("enter");
            }, departed =>
            {
                departures.Add(departed);
                notifications.Add("leave");
            }))
            {
                // Act
                if (updateBeforeRediscovery)
                {
                    // Removing only the marker must also clean up its remaining scene root.
                    UnityEngine.Object.DestroyImmediate(ghost);
                }
                else
                {
                    UnityEngine.Object.DestroyImmediate(rootObject);
                }

                // Lookups must exclude dead roots before the next notification pass.
                bool ghostFound = _realm.TryGetGhost(key, out IGhost _);
                bool presenceFound = _realm.TryGetPresence(key, out Presence _);
                IGhost[] survivingGhosts = _realm.Ghosts.ToArray();
                int departuresBeforeUpdate = departures.Count;

                bool removedBeforeRediscovery = false;
                if (updateBeforeRediscovery)
                {
                    _realm.Update();
                    removedBeforeRediscovery = original.IsRemoved && !rootObject.activeSelf;
                }

                Presence replacement = source.PublishMetadata("one", Kind, nextSource);
                Ghost replacementRoot = replacement.Root;
                _realm.Update();
                View replacementView = _realm.Manifest(replacement);

                // Stale publication and manifestation calls use the ended lifetime.
                Assert.Throws<ArgumentException>(() => source.PublishCached(ghost));
                View staleView = _realm.Manifest(original);
                _realm.Demanifest(original);
                _realm.Update();

                // Assert
                Assert.That(ghostFound, Is.False);
                Assert.That(presenceFound, Is.False);
                Assert.That(survivingGhosts, Is.EqualTo(new IGhost[] { healthy }));
                Assert.That(departuresBeforeUpdate, Is.Zero);
                if (updateBeforeRediscovery)
                {
                    Assert.That(removedBeforeRediscovery, Is.True);
                }

                Assert.That(replacement, Is.Not.SameAs(original));
                Assert.That(replacementRoot, Is.Not.SameAs(ghost));
                Assert.That(replacement.Key, Is.EqualTo(key));
                Assert.That(replacement.Source, Is.SameAs(nextSource));
                Assert.That(original.IsRemoved, Is.True);
                Assert.That(original.Root, Is.Null);
                Assert.That(original.Source, Is.Null);
                Assert.That(staleView, Is.Null);
                Assert.That(replacementView, Is.Not.Null.And.Not.SameAs(originalView));
                Assert.That(replacementRoot.GetComponentInChildren<View>(), Is.SameAs(replacementView));
                Assert.That(query.Single(), Is.SameAs(replacementRoot));
                Assert.That(_realm.TryGetPresence(key, out Presence current), Is.True);
                Assert.That(current, Is.SameAs(replacement));
                Assert.That(departures, Is.EqualTo(new[] { key }));
                Assert.That(notifications, Is.EqualTo(new[] { "enter", "leave", "enter" }));
                Assert.That(healthy.IsAvailable, Is.True);
            }
        }

        /// <summary>
        /// A surviving root's removal callback can report the same identity during dead-marker cleanup.
        /// The outer detection retains that exact new lifetime, including after deferred destruction finishes.
        /// </summary>
        /// <returns>An iterator that waits for Unity to finish destroying the removed root.</returns>
        [UnityTest]
        public IEnumerator DestroyedGhost_CleanupRetainsReentrantReplacement()
        {
            // Arrange
            Probe source = new Probe();
            _realm.GetOrCreateAnchor("anchor", source);
            Presence original = source.PublishMetadata("one", Kind);
            Ghost originalRoot = original.Root;
            GameObject originalObject = originalRoot.gameObject;
            _realm.Update();
            Presence callbackPresence = null;
            bool originalRemovedInCallback = false;
            Anchor originalOwnerInCallback = source.Anchor;
            RemovalCallback callback = originalObject.AddComponent<RemovalCallback>();
            callback.Disabled = () =>
            {
                originalRemovedInCallback = original.IsRemoved;
                originalOwnerInCallback = originalRoot.Anchor;
                callbackPresence = source.PublishMetadata("one", Kind);
            };
            // Act. Removing just the marker leaves a root whose deactivation can reenter Detect.
            UnityEngine.Object.DestroyImmediate(originalRoot);
            Presence replacement = source.PublishMetadata("one", Kind);
            _realm.Update();
            yield return null;

            // Assert
            Assert.That(originalRemovedInCallback, Is.True);
            Assert.That(originalOwnerInCallback, Is.Null);
            Assert.That(callbackPresence, Is.Not.Null.And.Not.SameAs(original));
            Assert.That(replacement, Is.SameAs(callbackPresence));
            Assert.That(originalObject == null, Is.True);
            Assert.That(_realm.TryGetPresence(original.Key, out Presence current), Is.True);
            Assert.That(current, Is.SameAs(replacement));
            Assert.That(_realm.Query().Single(), Is.SameAs(replacement.Root));
        }

        /// <summary>
        /// Destroying a root before first activation releases its identity for Prepare and detector publications.
        /// Cleanup also ends a pending Presence lifetime without relying on Unity destruction callbacks.
        /// </summary>
        [Test]
        public void DestroyedInactiveGhost_ReleasesPreparedAndPendingIdentities()
        {
            // Arrange
            Probe source = new Probe();
            _realm.GetOrCreateAnchor("anchor", source);
            TestGhost prepared = _realm.Prepare<TestGhost>("anchor", Kind, "prepared");
            Kind pendingKind = new Kind("lookup.pending");
            object sdk = new object();
            Presence pending = source.PublishMetadata("pending", pendingKind, sdk);
            Ghost pendingRoot = pending.Root;

            // Act
            UnityEngine.Object.DestroyImmediate(prepared.gameObject);

            // Prepare can replace an inactive root before the Realm has advanced.
            TestGhost nextPrepared = _realm.Prepare<TestGhost>("anchor", Kind, "prepared");
            UnityEngine.Object.DestroyImmediate(nextPrepared.gameObject);
            UnityEngine.Object.DestroyImmediate(pendingRoot.gameObject);

            // The update must clean up roots that Unity has never enabled.
            _realm.Update();
            IGhost[] rootsAfterCleanup = _realm.Ghosts.ToArray();

            TestGhost published = source.Publish("prepared");
            Presence replacement = source.PublishMetadata("pending", pendingKind, sdk);
            _realm.Update();

            // Assert
            Assert.That(nextPrepared, Is.Not.SameAs(prepared));
            Assert.That(rootsAfterCleanup, Is.Empty);
            Assert.That(pending.IsRemoved, Is.True);
            Assert.That(published, Is.Not.SameAs(nextPrepared));
            Assert.That(replacement, Is.Not.SameAs(pending));
            Assert.That(_realm.Query().OfKind(Kind).Single(), Is.SameAs(published));
            Assert.That(_realm.Query().OfKind(pendingKind).Single(), Is.SameAs(replacement.Root));
        }

        /// <summary>
        /// Equal keys in separate realms resolve only their respective roots.
        /// </summary>
        [Test]
        public void Lookup_StaysWithinItsRealm()
        {
            // Arrange
            using (Realm other = new Realm())
            {
                _realm.GetOrCreateAnchor("anchor");
                other.GetOrCreateAnchor("anchor");
                TestGhost first = _realm.Prepare<TestGhost>("anchor", Kind, "one");
                TestGhost second = other.Prepare<TestGhost>("anchor", Kind, "one");
                // Act
                bool foundFirst = _realm.TryGetGhost(second.Key, out IGhost local);
                bool foundSecond = other.TryGetGhost(first.Key, out IGhost remote);

                // Assert
                Assert.That(foundFirst, Is.True);
                Assert.That(local, Is.SameAs(first));
                Assert.That(foundSecond, Is.True);
                Assert.That(remote, Is.SameAs(second));
            }
        }
    }
}
