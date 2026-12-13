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

        /// <summary>Initializers can find a pending attachment parent by its partial ID.</summary>
        [Test]
        public void Ghosts_LinqSearchFindsPendingParentDuringInitialization()
        {
            // Arrange. Include a matching ID in another anchor and a different ID in the local anchor.
            Probe source = new Probe();
            _realm.GetOrCreateAnchor("anchor", source);
            TestGhost parent = source.Publish("vehicle-main-123");
            _realm.GetOrCreateAnchor("other");
            _realm.Prepare<TestGhost>("other", Kind, "vehicle-main-456");
            _realm.Prepare<TestGhost>("anchor", Kind, "vehicle-spare-789");
            Kind partKind = new Kind("lookup.part");
            IGhost selectedParent = null;
            bool selectedParentWasAvailable = true;
            _realm.RegisterPresenceInitializer<AttachedGhost>(partKind, (presence, root) =>
            {
                IGhost selectedParent = _realm.Ghosts.Single(ghost =>
                    ghost.Key.AnchorId == presence.Key.AnchorId
                    && ghost.Key.Kind == Kind
                    && ghost.Key.EntityId.Contains("vehicle-main-"));
                selectedParentWasAvailable = selectedParent.IsAvailable;
                root.GetRequired<Spatial>().Attach(selectedParent.Key, Vector3.one);
            });

            // Act
            Presence part = source.PublishMetadata("part-1", partKind);
            _realm.Update();

            // Assert
            Assert.That(selectedParentWasAvailable, Is.False);
            Assert.That(part.Root.GetRequired<Spatial>().AttachedTo, Is.EqualTo(parent.Key));
        }

        /// <summary>Membership snapshots are read-only and retain the roots captured when read.</summary>
        [Test]
        public void Ghosts_MembershipSnapshotStaysStableAfterRemoval()
        {
            // Arrange
            Probe source = new Probe();
            _realm.GetOrCreateAnchor("anchor", source);
            TestGhost removed = source.Publish("removed");
            TestGhost retained = source.Publish("retained");
            _realm.Update();
            IReadOnlyList<IGhost> snapshot = _realm.Ghosts;

            // Act
            source.Delete("removed");

            // Assert
            Assert.That(snapshot, Is.EquivalentTo(new IGhost[] { removed, retained }));
            Assert.That(_realm.Ghosts, Is.EqualTo(new IGhost[] { retained }));
            Assert.Throws<NotSupportedException>(() => ((IList<IGhost>)snapshot).Clear());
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

        /// <summary>Destroyed roots leave lookup and fresh snapshots before the next update.</summary>
        [Test]
        public void DestroyedGhost_LeavesLookupImmediately()
        {
            // Arrange
            Probe source = new Probe();
            _realm.GetOrCreateAnchor("anchor", source);
            Presence original = source.PublishMetadata("one", Kind);
            TestGhost healthy = source.Publish("peer");
            _realm.Update();

            // Act
            UnityEngine.Object.DestroyImmediate(original.Root.gameObject);

            // Assert
            Assert.That(_realm.TryGetGhost(original.Key, out _), Is.False);
            Assert.That(_realm.TryGetPresence(original.Key, out _), Is.False);
            Assert.That(_realm.Ghosts, Is.EqualTo(new IGhost[] { healthy }));
        }

        /// <summary>Rediscovery starts a new lifetime and reports the old departure before the new arrival.</summary>
        [Test]
        public void DestroyedGhost_RediscoveryReportsDepartureBeforeArrival()
        {
            // Arrange
            Probe source = new Probe();
            _realm.GetOrCreateAnchor("anchor", source);
            Presence original = source.PublishMetadata("one", Kind);
            Ghost root = original.Root;
            _realm.Update();
            List<(bool Arrived, Key Key)> notifications = new List<(bool Arrived, Key Key)>();
            using (_realm.Query().Observe(
                match => notifications.Add((true, match.Key)),
                departed => notifications.Add((false, departed))))
            {
                // Act. Rediscover before an update can clean up the dead root.
                UnityEngine.Object.DestroyImmediate(root.gameObject);
                Presence replacement = source.PublishMetadata("one", Kind);
                _realm.Update();

                // Assert
                Assert.That(replacement, Is.Not.SameAs(original));
                Assert.That(original.IsRemoved, Is.True);
                Assert.That(notifications, Is.EqualTo(new[]
                {
                    (true, original.Key), (false, original.Key), (true, original.Key)
                }));
            }
        }

        /// <summary>Removing only the Ghost component also ends its remaining scene root's lifetime.</summary>
        [Test]
        public void DestroyedGhost_UpdateCleansUpRootAfterMarkerRemoval()
        {
            // Arrange
            Probe source = new Probe();
            _realm.GetOrCreateAnchor("anchor", source);
            Presence presence = source.PublishMetadata("one", Kind);
            Ghost ghost = presence.Root;
            GameObject root = ghost.gameObject;
            _realm.Update();

            // Act
            UnityEngine.Object.DestroyImmediate(ghost);
            _realm.Update();

            // Assert
            Assert.That(presence.IsRemoved, Is.True);
            Assert.That(root.activeSelf, Is.False);
        }

        /// <summary>Cached handles from a destroyed lifetime cannot change the replacement's view.</summary>
        [Test]
        public void DestroyedGhost_RejectsStalePublicationAndViewRequests()
        {
            // Arrange
            GameObject viewPrefab = new GameObject("lookup view");
            viewPrefab.SetActive(false);
            _assets.Add(viewPrefab);
            ManifestationBlueprint blueprint = ScriptableObject.CreateInstance<ManifestationBlueprint>();
            _assets.Add(blueprint);
            blueprint.Configure(Kind, null, null, viewPrefab);
            _realm.RegisterManifestationBlueprint(blueprint);
            Probe source = new Probe();
            _realm.GetOrCreateAnchor("anchor", source);
            Presence original = source.PublishMetadata("one", Kind);
            Ghost ghost = original.Root;
            _realm.Update();
            UnityEngine.Object.DestroyImmediate(ghost.gameObject);
            Presence replacement = source.PublishMetadata("one", Kind);
            _realm.Update();
            View replacementView = _realm.Manifest(replacement);

            // Act
            View staleView = _realm.Manifest(original);
            _realm.Demanifest(original);
            _realm.Update();

            // Assert
            Assert.That(replacementView, Is.Not.Null);
            Assert.That(staleView, Is.Null);
            Assert.That(replacement.Root.GetComponentInChildren<View>(), Is.SameAs(replacementView));
            Assert.Throws<ArgumentException>(() => source.PublishCached(ghost));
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

        /// <summary>A destroyed prepared root frees its key immediately, before the next update.</summary>
        [Test]
        public void DestroyedInactiveGhost_PrepareReusesDeadIdentity()
        {
            // Arrange
            _realm.GetOrCreateAnchor("anchor");
            TestGhost prepared = _realm.Prepare<TestGhost>("anchor", Kind, "prepared");

            // Act
            UnityEngine.Object.DestroyImmediate(prepared.gameObject);
            TestGhost replacement = _realm.Prepare<TestGhost>("anchor", Kind, "prepared");

            // Assert
            Assert.That(replacement, Is.Not.SameAs(prepared));
            Assert.That(_realm.Ghosts, Is.EqualTo(new IGhost[] { replacement }));
        }

        /// <summary>Cleanup ends a pending presence even if its root never became active.</summary>
        [Test]
        public void DestroyedInactiveGhost_CleanupEndsPendingPresence()
        {
            // Arrange
            Probe source = new Probe();
            _realm.GetOrCreateAnchor("anchor", source);
            Presence pending = source.PublishMetadata("pending", Kind);
            UnityEngine.Object.DestroyImmediate(pending.Root.gameObject);

            // Act
            _realm.Update();

            // Assert
            Assert.That(pending.IsRemoved, Is.True);
            Assert.That(_realm.Ghosts, Is.Empty);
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
