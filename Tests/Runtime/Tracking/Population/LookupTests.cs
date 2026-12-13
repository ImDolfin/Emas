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
            Key[] keys =
            {
                default(Key),
                new Key(null, Kind, "one"),
                new Key("anchor", default(Kind), "one"),
                new Key("anchor", Kind, null),
                new Key("anchor", Kind, "missing")
            };

            // Act and assert
            foreach (Key key in keys)
            {
                IGhost ghost;
                Assert.That(_realm.TryGetGhost(key, out ghost), Is.False);
                Assert.That(ghost, Is.Null);
            }

            Assert.That(_realm.Anchors, Is.Empty);
            Assert.That(_realm.Query().Count, Is.Zero);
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

            IGhost found;

            // Act and assert
            foreach (IGhost ghost in new IGhost[] { expected, otherId, otherKind, otherAnchor })
            {
                Key key = new Key(ghost.Key.AnchorId, ghost.Key.Kind, ghost.Key.EntityId);
                Assert.That(_realm.TryGetGhost(key, out found), Is.True);
                Assert.That(found, Is.SameAs(ghost));
                Assert.That(found.IsAvailable, Is.True);
            }

            Assert.That(_realm.Query().Count, Is.EqualTo(4));
            Assert.That(_realm.Query().OfKind(Kind).Count, Is.EqualTo(3));
            Assert.That(_realm.TryGetGhost(new Key("anchor", Kind, "ONE"), out found), Is.False);
            Assert.That(found, Is.Null);
        }

        /// <summary>
        /// An initializer can find a pending attachment parent by partial ID through a read-only membership snapshot.
        /// Snapshot enumeration stays stable across discovery, removal and disposal while new reads exclude removed or destroyed
        /// roots.
        /// </summary>
        [Test]
        public void Ghosts_LinqSearchFindsPendingParentDuringInitialization()
        {
            // Arrange
            Probe source = new Probe();
            _realm.GetOrCreateAnchor("anchor", source);
            TestGhost parent = source.Publish("vehicle-main-123");
            _realm.GetOrCreateAnchor("other");
            TestGhost otherAnchor = _realm.Prepare<TestGhost>("other", Kind, "vehicle-main-456");
            _realm.Prepare<TestGhost>("anchor", Kind, "vehicle-spare-789");
            IReadOnlyList<IGhost> original = _realm.Ghosts;
            Assert.That(original.Count, Is.EqualTo(3));

            // Act and assert
            Assert.Throws<NotSupportedException>(() => ((IList<IGhost>)original).Clear());

            // Arrange. The initializer can find prepared roots before they appear in query results.
            Kind partKind = new Kind("lookup.part");
            Vector3 offset = new Vector3(1, 2, 3);
            _realm.RegisterPresenceInitializer<AttachedGhost>(partKind, (presence, root) =>
            {
                IGhost found = _realm.Ghosts.SingleOrDefault(ghost =>
                    ghost.Key.AnchorId == presence.Key.AnchorId
                    && ghost.Key.Kind == Kind
                    && ghost.Key.EntityId.Contains("vehicle-main-"));
                Assert.That(found, Is.SameAs(parent));
                Assert.That(found.IsAvailable, Is.False);
                Assert.That(_realm.Query().Count, Is.Zero);
                Assert.That(_realm.Ghosts.OfType<AttachedGhost>().Single(), Is.SameAs(root));
                root.GetRequired<Spatial>().Attach(found.Key, offset);
            });

            // Act
            Presence part = source.PublishMetadata("part-1", partKind);
            _realm.Update();

            // Assert
            Assert.That(part.Root.GetRequired<Spatial>().AttachedTo, Is.EqualTo(parent.Key));
            Assert.That(part.Root.transform.position, Is.EqualTo(offset));
            Assert.That(_realm.Ghosts.Count, Is.EqualTo(4));
            Assert.That(original.Count, Is.EqualTo(3));

            // Act. New lists leave out removed objects. Lists saved earlier must stay unchanged.
            source.Delete("vehicle-main-123");

            // Assert
            Assert.That(_realm.Ghosts.Contains(parent), Is.False);
            Assert.That(original.Contains(parent), Is.True);

            // Act
            UnityEngine.Object.DestroyImmediate(otherAnchor.gameObject);

            // Assert
            Assert.That(_realm.Ghosts.Contains(otherAnchor), Is.False);
            Assert.That(_realm.Ghosts.Count, Is.EqualTo(2));

            // Act
            _realm.Dispose();

            // Assert
            Assert.That(_realm.Ghosts, Is.Empty);
            Assert.That(original.Count, Is.EqualTo(3));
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
            IGhost found;

            // Act and assert
            Assert.That(_realm.TryGetGhost(key, out found), Is.False);
            Assert.That(found, Is.Null);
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

            // Assert
            Assert.That(originalView, Is.Not.Null);
            Assert.That(originalView.gameObject.activeSelf, Is.True);

            // Arrange
            Query query = _realm.Query().InAnchor("anchor");
            Query typed = query.With<TestGhost>();
            List<IGhost> arrivals = new List<IGhost>();
            List<Key> departures = new List<Key>();
            List<string> notifications = new List<string>();
            using (typed.Observe(match =>
            {
                arrivals.Add(match);
                notifications.Add("enter");
            }, departed =>
            {
                departures.Add(departed);
                notifications.Add("leave");
            }))
            {
                // Assert
                Assert.That(arrivals, Is.EqualTo(new IGhost[] { ghost }));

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

                // Lookup must stop returning a destroyed root before the next callback pass.
                IGhost found;

                // Act and assert
                Assert.That(_realm.TryGetGhost(key, out found), Is.False);
                Assert.That(found, Is.Null);
                Assert.That(_realm.TryGetPresence(key, out Presence missing), Is.False);
                Assert.That(missing, Is.Null);
                Assert.That(_realm.Ghosts, Is.EqualTo(new IGhost[] { healthy }));
                Assert.That(query.Count, Is.Zero);
                Assert.That(query.ToArray(), Is.Empty);
                Assert.That(query.FirstOrDefault(), Is.Null);
                Assert.That(typed.Count, Is.Zero);
                Assert.That(departures, Is.Empty);

                if (updateBeforeRediscovery)
                {
                    // Act. Cleanup must finish even when this identity is not reported again.
                    _realm.Update();

                    // Assert
                    Assert.That(original.IsRemoved, Is.True);
                    Assert.That(original.IsAvailable, Is.False);
                    Assert.That(original.Root, Is.Null);
                    Assert.That(original.Source, Is.Null);
                    Assert.That(rootObject.activeSelf, Is.False);
                    Assert.That(notifications, Is.EqualTo(new[] { "enter", "leave" }));
                }

                // Reuse the Key, but end the old lifetime before binding the new source.
                object nextSource = new object();

                // Act
                Presence replacement = source.PublishMetadata("one", Kind, nextSource);
                Ghost replacementRoot = replacement.Root;

                // Assert
                Assert.That(replacement, Is.Not.SameAs(original));
                Assert.That(replacementRoot, Is.Not.SameAs(ghost));
                Assert.That(replacement.Key, Is.EqualTo(key));
                Assert.That(replacement.Source, Is.SameAs(nextSource));
                Assert.That(original.IsRemoved, Is.True);
                Assert.That(original.IsAvailable, Is.False);
                Assert.That(original.Root, Is.Null);
                Assert.That(original.Source, Is.Null);
                Assert.Throws<ArgumentException>(() => source.PublishCached(ghost));
                Assert.That(_realm.Manifest(original), Is.Null);
                Assert.DoesNotThrow(() => _realm.Demanifest(original));

                // Act. Complete the new publication without repeating a departure or stopping peers.
                _realm.Update();
                View replacementView = _realm.Manifest(replacement);

                // Assert
                Assert.That(replacementView, Is.Not.Null.And.Not.SameAs(originalView));
                Assert.That(replacementView.Ghost, Is.SameAs(replacementRoot));

                // Act and assert. A removed Presence must not cancel the replacement's actual view request.
                Assert.That(_realm.Manifest(original), Is.Null);

                // Act
                _realm.Demanifest(original);
                _realm.Update();

                // Assert
                Assert.That(replacementView.gameObject.activeSelf, Is.True);
                Assert.That(replacementRoot.GetComponentInChildren<View>(), Is.SameAs(replacementView));
                Assert.That(_realm.Manifest(replacement), Is.SameAs(replacementView));
                Assert.That(query.Single(), Is.SameAs(replacementRoot));
                Assert.That(_realm.TryGetPresence(key, out Presence current), Is.True);
                Assert.That(current, Is.SameAs(replacement));
                Assert.That(arrivals, Is.EqualTo(new IGhost[] { ghost, replacementRoot }));
                Assert.That(departures, Is.EqualTo(new[] { key }));
                Assert.That(notifications, Is.EqualTo(new[] { "enter", "leave", "enter" }));
                Assert.That(source.IsActive && healthySource.IsActive, Is.True);
                Assert.That(source.LastError, Is.Null);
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
            RemovalCallback callback = originalObject.AddComponent<RemovalCallback>();
            callback.Disabled = () =>
            {
                Assert.That(original.IsRemoved, Is.True);
                Assert.That(originalRoot.Anchor, Is.Null);
                callbackPresence = source.PublishMetadata("one", Kind);
            };
            List<string> notifications = new List<string>();
            using (_realm.Query().Observe(ghost => notifications.Add("enter"), key => notifications.Add("leave")))
            {
                // Act. Removing just the marker leaves a root whose deactivation can reenter Detect.
                UnityEngine.Object.DestroyImmediate(originalRoot);
                Presence replacement = source.PublishMetadata("one", Kind);

                // Assert
                Assert.That(callbackPresence, Is.Not.Null.And.Not.SameAs(original));
                Assert.That(replacement, Is.SameAs(callbackPresence));
                Assert.That(replacement.Key, Is.EqualTo(original.Key));
                Assert.That(originalObject.activeSelf, Is.False);

                // Act
                _realm.Update();

                // Assert
                Assert.That(notifications, Is.EqualTo(new[] { "enter", "leave", "enter" }));
                Assert.That(_realm.Query().Single(), Is.SameAs(replacement.Root));
                Assert.That(source.IsActive, Is.True);
                Assert.That(source.LastError, Is.Null);

                // Act
                yield return null;

                // Assert. Delayed cleanup of the old scene object must not remove its replacement.
                Assert.That(originalObject == null, Is.True);
                Assert.That(_realm.TryGetPresence(original.Key, out Presence current), Is.True);
                Assert.That(current, Is.SameAs(replacement));
                Assert.That(replacement.IsAvailable, Is.True);
            }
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

            // Act
            UnityEngine.Object.DestroyImmediate(prepared.gameObject);

            // Prepare can replace an inactive root before the Realm has advanced.
            TestGhost nextPrepared = _realm.Prepare<TestGhost>("anchor", Kind, "prepared");

            // Assert
            Assert.That(nextPrepared, Is.Not.SameAs(prepared));
            Assert.That(nextPrepared.IsAvailable, Is.False);
            Assert.That(_realm.TryGetPresence(nextPrepared.Key, out Presence absent), Is.False);

            // Arrange
            Kind pendingKind = new Kind("lookup.pending");
            object sdk = new object();
            Presence pending = source.PublishMetadata("pending", pendingKind, sdk);
            Ghost pendingRoot = pending.Root;

            // Assert
            Assert.That(pending.IsAvailable, Is.False);

            // Act
            UnityEngine.Object.DestroyImmediate(nextPrepared.gameObject);
            UnityEngine.Object.DestroyImmediate(pendingRoot.gameObject);

            // The update must clean up roots that Unity has never enabled.
            _realm.Update();

            // Assert
            Assert.That(pending.IsRemoved, Is.True);
            Assert.That(pending.IsAvailable, Is.False);
            Assert.That(pending.Root, Is.Null);
            Assert.That(pending.Source, Is.Null);
            Assert.That(_realm.Ghosts, Is.Empty);

            // Act
            TestGhost published = source.Publish("prepared");
            Presence replacement = source.PublishMetadata("pending", pendingKind, sdk);

            // Assert
            Assert.That(published, Is.Not.SameAs(nextPrepared));
            Assert.That(replacement, Is.Not.SameAs(pending));
            Assert.That(replacement.Root, Is.Not.SameAs(pendingRoot));
            Assert.That(replacement.Key, Is.EqualTo(pending.Key));

            // Act
            _realm.Update();

            // Act and assert
            Assert.That(_realm.Query().OfKind(Kind).Single(), Is.SameAs(published));
            Assert.That(_realm.Query().OfKind(pendingKind).Single(), Is.SameAs(replacement.Root));
            Assert.That(source.IsActive, Is.True);
            Assert.That(source.LastError, Is.Null);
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
                IGhost found;

                // Act and assert
                Assert.That(_realm.TryGetGhost(second.Key, out found), Is.True);
                Assert.That(found, Is.SameAs(first));
                Assert.That(other.TryGetGhost(first.Key, out found), Is.True);
                Assert.That(found, Is.SameAs(second));
                Assert.That(_realm.Ghosts, Is.EqualTo(new IGhost[] { first }));
                Assert.That(other.Ghosts, Is.EqualTo(new IGhost[] { second }));
            }
        }
    }
}
