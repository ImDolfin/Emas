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

        /// <summary>A missing or incomplete key returns a failed lookup with an empty result.</summary>
        /// <param name="complete">Whether to use a complete missing identity.</param>
        [TestCase(true, TestName = "Lookup_MissingKeyReturnsNoGhost")]
        [TestCase(false, TestName = "Lookup_IncompleteKeyReturnsNoGhost")]
        public void MissingKeys_ReturnNoGhost(bool complete)
        {
            // Arrange
            Key key = complete ? new Key("anchor", Kind, "missing") : default(Key);

            // Act
            bool found = _realm.TryGetGhost(key, out IGhost ghost);

            // Assert
            Assert.That((found, ghost), Is.EqualTo((false, (IGhost)null)));
        }

        /// <summary>A lookup for an unknown Anchor does not create it.</summary>
        [Test]
        public void Lookup_MissingAnchorDoesNotCreateTrackingState()
        {
            // Arrange
            Key key = new Key("anchor", Kind, "missing");

            // Act
            _realm.TryGetGhost(key, out _);

            // Assert
            Assert.That(_realm.Anchors, Is.Empty);
        }

        /// <summary>Lookup distinguishes the exact Anchor, Kind and entity ID even when display names match.</summary>
        [Test]
        public void Lookup_UsesWholeIdentity()
        {
            // Arrange
            Probe source = StartSource();
            TestGhost first = source.Publish("one");
            TestGhost otherId = source.Publish("One");
            TestGhost otherKind = source.Publish("one", new Kind("Lookup"));
            Probe otherSource = new Probe();
            _realm.GetOrCreateAnchor("Anchor", otherSource);
            TestGhost otherAnchor = otherSource.Publish("one");
            _realm.Update();
            IGhost[] roots = { first, otherId, otherKind, otherAnchor };

            // Act
            IGhost[] matches = roots.Select(ghost => GetGhost(ghost.Key)).ToArray();

            // Assert
            Assert.That(matches, Is.EqualTo(roots));
        }

        /// <summary>Lookup does not match an ID with different casing.</summary>
        [Test]
        public void Lookup_UnknownCaseDoesNotMatchExistingEntity()
        {
            // Arrange
            StartSource().Publish("one");

            // Act
            bool found = _realm.TryGetGhost(new Key("anchor", Kind, "ONE"), out _);

            // Assert
            Assert.That(found, Is.False);
        }

        /// <summary>A LINQ membership search can select a pending attachment parent during initialization.</summary>
        [Test]
        public void Ghosts_LinqSearchFindsPendingParentDuringInitialization()
        {
            // Arrange
            Probe source = StartSource();
            Key key = source.Publish("vehicle-main-123").Key;
            _realm.GetOrCreateAnchor("other");
            _realm.Prepare<TestGhost>("other", Kind, "vehicle-main-456");
            _realm.Prepare<TestGhost>("anchor", Kind, "vehicle-spare-789");
            Kind partKind = new Kind("lookup.part");
            _realm.RegisterPresenceInitializer<AttachedGhost>(partKind, (presence, root) =>
            {
                IGhost parent = _realm.Ghosts.Single(ghost =>
                    ghost.Key.AnchorId == presence.Key.AnchorId && ghost.Key.Kind == Kind
                    && ghost.Key.EntityId.Contains("vehicle-main-"));
                root.GetRequired<Spatial>().Attach(parent.Key, new Vector3(1, 2, 3));
            });

            // Act
            Presence part = source.PublishMetadata("part-1", partKind);

            // Assert
            Assert.That(part.Root.GetRequired<Spatial>().AttachedTo, Is.EqualTo(key));
        }

        /// <summary>A membership snapshot retains its original membership after discovery.</summary>
        [Test]
        public void Ghosts_SnapshotRetainsOriginalMembership()
        {
            // Arrange
            Probe source = StartSource();
            TestGhost first = source.Publish("one");
            IReadOnlyList<IGhost> snapshot = _realm.Ghosts;

            // Act
            source.Publish("two");

            // Assert
            Assert.That(snapshot, Is.EqualTo(new IGhost[] { first }));
        }

        /// <summary>A membership snapshot cannot be mutated by the caller.</summary>
        [Test]
        public void Ghosts_SnapshotIsReadOnly()
        {
            // Arrange
            StartSource().Publish("one");
            IReadOnlyList<IGhost> snapshot = _realm.Ghosts;

            // Act
            TestDelegate clear = () => ((IList<IGhost>)snapshot).Clear();

            // Assert
            Assert.That(clear, Throws.TypeOf<NotSupportedException>());
        }

        /// <summary>A fresh membership snapshot excludes explicitly removed roots before Unity destroys them.</summary>
        [Test]
        public void Ghosts_RemovalExcludesRootFromFreshSnapshot()
        {
            // Arrange
            Probe source = StartSource();
            source.Publish("one");
            TestGhost surviving = source.Publish("two");

            // Act
            source.Delete("one");

            // Assert
            Assert.That(_realm.Ghosts, Is.EqualTo(new IGhost[] { surviving }));
        }

        /// <summary>A disposed Realm exposes an empty current membership snapshot.</summary>
        [Test]
        public void Ghosts_DisposalClearsCurrentMembership()
        {
            // Arrange
            StartSource().Publish("one");

            // Act
            _realm.Dispose();

            // Assert
            Assert.That(_realm.Ghosts, Is.Empty);
        }

        /// <summary>Disappearance removes identity lookup before Unity destroys the object.</summary>
        [Test]
        public void Removal_ReturnsFalseImmediately()
        {
            // Arrange
            Probe source = StartSource();
            Key key = source.Publish("one").Key;
            _realm.Update();

            // Act
            source.Delete("one");
            bool found = _realm.TryGetGhost(key, out IGhost ghost);

            // Assert
            Assert.That((found, ghost), Is.EqualTo((false, (IGhost)null)));
        }

        /// <summary>A root destroyed outside the Realm leaves public Ghost lookup immediately.</summary>
        [Test]
        public void DestroyedGhost_LeavesGhostLookupImmediately()
        {
            // Arrange
            Probe source = StartSource();
            Ghost ghost = source.PublishMetadata("one", Kind).Root;
            Key key = ghost.Key;
            _realm.Update();

            // Act
            UnityEngine.Object.DestroyImmediate(ghost.gameObject);

            // Assert
            Assert.That(_realm.TryGetGhost(key, out _), Is.False);
        }

        /// <summary>A destroyed root leaves Presence lookup immediately.</summary>
        [Test]
        public void DestroyedGhost_LeavesPresenceLookupImmediately()
        {
            // Arrange
            Probe source = StartSource();
            Presence presence = source.PublishMetadata("one", Kind);
            _realm.Update();

            // Act
            UnityEngine.Object.DestroyImmediate(presence.Root.gameObject);

            // Assert
            Assert.That(_realm.TryGetPresence(presence.Key, out _), Is.False);
        }

        /// <summary>A fresh snapshot drops destroyed roots while retaining unaffected roots.</summary>
        [Test]
        public void DestroyedGhost_LeavesMembershipSnapshotImmediately()
        {
            // Arrange
            Probe source = StartSource();
            Ghost original = source.PublishMetadata("one", Kind).Root;
            TestGhost surviving = source.Publish("two");
            _realm.Update();

            // Act
            UnityEngine.Object.DestroyImmediate(original.gameObject);

            // Assert
            Assert.That(_realm.Ghosts, Is.EqualTo(new IGhost[] { surviving }));
        }

        /// <summary>Rediscovery starts a new Presence for the same identity after external destruction.</summary>
        /// <param name="updateFirst">Whether the Realm cleans up the destroyed component before rediscovery.</param>
        [TestCase(false, TestName = "DestroyedGhost_RediscoveryReplacesDeadPresenceImmediately")]
        [TestCase(true, TestName = "DestroyedGhost_RediscoveryReplacesCleanedUpPresence")]
        public void DestroyedGhost_RediscoveryStartsNewPresence(bool updateFirst)
        {
            // Arrange
            Probe source = StartSource();
            Presence original = source.PublishMetadata("one", Kind);
            _realm.Update();
            DestroyTrackedRoot(original.Root, updateFirst);

            // Act
            Presence replacement = source.PublishMetadata("one", Kind);

            // Assert
            Assert.That(replacement, Is.Not.SameAs(original));
        }

        /// <summary>Realm cleanup ends the Presence after only its Ghost component is destroyed.</summary>
        [Test]
        public void DestroyedGhost_ComponentRemovalEndsPresenceDuringUpdate()
        {
            // Arrange
            Probe source = StartSource();
            Presence original = source.PublishMetadata("one", Kind);
            _realm.Update();
            UnityEngine.Object.DestroyImmediate(original.Root);

            // Act
            _realm.Update();

            // Assert
            Assert.That(original.IsRemoved, Is.True);
        }

        /// <summary>Lookup returns the replacement Presence after rediscovering a destroyed identity.</summary>
        [Test]
        public void DestroyedGhost_RediscoveryReplacesLookupEntry()
        {
            // Arrange
            Probe source = StartSource();
            Presence original = source.PublishMetadata("one", Kind);
            _realm.Update();
            UnityEngine.Object.DestroyImmediate(original.Root.gameObject);

            // Act
            Presence replacement = source.PublishMetadata("one", Kind);
            bool found = _realm.TryGetPresence(original.Key, out Presence current);

            // Assert
            Assert.That((found, current), Is.EqualTo((true, replacement)));
        }

        /// <summary>Rediscovery sends the departure of the destroyed lifetime before the new arrival.</summary>
        [Test]
        public void DestroyedGhost_RediscoveryDeliversDepartureBeforeArrival()
        {
            // Arrange
            Probe source = StartSource();
            Presence original = source.PublishMetadata("one", Kind);
            _realm.Update();
            List<string> notifications = new List<string>();
            using (_realm.Query().OfKind(Kind).Observe(match => notifications.Add("enter"),
                key => notifications.Add("leave")))
            {
                // Act
                UnityEngine.Object.DestroyImmediate(original.Root.gameObject);
                source.PublishMetadata("one", Kind);
                _realm.Update();

                // Assert
                Assert.That(notifications, Is.EqualTo(new[] { "enter", "leave", "enter" }));
            }
        }

        /// <summary>A stale cached Ghost cannot be published again after its lifetime ends.</summary>
        [Test]
        public void DestroyedGhost_RejectsStaleCachedPublication()
        {
            // Arrange
            Probe source = StartSource();
            Ghost stale = source.PublishMetadata("one", Kind).Root;
            _realm.Update();
            UnityEngine.Object.DestroyImmediate(stale.gameObject);
            _realm.Update();

            // Act
            TestDelegate publish = () => source.PublishCached(stale);

            // Assert
            Assert.That(publish, Throws.ArgumentException);
        }

        /// <summary>A new view request using the ended Presence does not manifest its replacement.</summary>
        [Test]
        public void DestroyedGhost_StalePresenceCannotRequestReplacementView()
        {
            // Arrange
            RegisterLookupView();
            Probe source = StartSource();
            Presence stale = source.PublishMetadata("one", Kind);
            _realm.Update();
            UnityEngine.Object.DestroyImmediate(stale.Root.gameObject);
            source.PublishMetadata("one", Kind);
            _realm.Update();

            // Act
            View view = _realm.Manifest(stale);

            // Assert
            Assert.That(view, Is.Null);
        }

        /// <summary>A stale release cannot clear the replacement Presence's view.</summary>
        [Test]
        public void DestroyedGhost_StalePresenceCannotReleaseReplacementView()
        {
            // Arrange
            RegisterLookupView();
            Probe source = StartSource();
            Presence stale = source.PublishMetadata("one", Kind);
            _realm.Update();
            UnityEngine.Object.DestroyImmediate(stale.Root.gameObject);
            Presence replacement = source.PublishMetadata("one", Kind);
            _realm.Update();
            View view = _realm.Manifest(replacement);

            // Act
            _realm.Demanifest(stale);
            _realm.Update();

            // Assert
            Assert.That(replacement.Root.GetComponentInChildren<View>(), Is.SameAs(view).And.Not.Null);
        }

        /// <summary>Detection keeps the exact replacement reported during deactivation of a destroyed component.</summary>
        [UnityTest]
        public IEnumerator DestroyedGhost_CleanupRetainsReentrantReplacement()
        {
            // Arrange
            Probe source = StartSource();
            Presence original = source.PublishMetadata("one", Kind);
            Ghost root = original.Root;
            _realm.Update();
            Presence callbackPresence = null;
            RemovalCallback callback = root.gameObject.AddComponent<RemovalCallback>();
            callback.Disabled = () => callbackPresence = source.PublishMetadata("one", Kind);

            // Act
            UnityEngine.Object.DestroyImmediate(root);
            Presence replacement = source.PublishMetadata("one", Kind);
            _realm.Update();
            yield return null;

            // Assert
            Assert.That(replacement, Is.SameAs(callbackPresence).And.Not.SameAs(original));
        }

        /// <summary>Reentrant deactivation observes the original Presence as already removed.</summary>
        [Test]
        public void DestroyedGhost_MarksPresenceRemovedBeforeReentrantCleanup()
        {
            // Arrange
            Probe source = StartSource();
            Presence original = source.PublishMetadata("one", Kind);
            Ghost root = original.Root;
            _realm.Update();
            bool wasRemoved = false;
            RemovalCallback callback = root.gameObject.AddComponent<RemovalCallback>();
            callback.Disabled = () => wasRemoved = original.IsRemoved;

            // Act
            UnityEngine.Object.DestroyImmediate(root);
            _realm.Update();

            // Assert
            Assert.That(wasRemoved, Is.True);
        }

        /// <summary>Preparing a new inactive root can replace a destroyed root before the first Realm update.</summary>
        [Test]
        public void DestroyedInactiveGhost_PrepareReusesDeadIdentity()
        {
            // Arrange
            StartSource();
            TestGhost prepared = _realm.Prepare<TestGhost>("anchor", Kind, "prepared");
            UnityEngine.Object.DestroyImmediate(prepared.gameObject);

            // Act
            TestGhost replacement = _realm.Prepare<TestGhost>("anchor", Kind, "prepared");

            // Assert
            Assert.That(replacement, Is.Not.SameAs(prepared));
        }

        /// <summary>Destroying a pending root ends its Presence during cleanup without requiring activation.</summary>
        [Test]
        public void DestroyedInactiveGhost_CleanupEndsPendingPresence()
        {
            // Arrange
            Probe source = StartSource();
            Presence pending = source.PublishMetadata("pending", Kind);
            UnityEngine.Object.DestroyImmediate(pending.Root.gameObject);

            // Act
            _realm.Update();

            // Assert
            Assert.That(pending.IsRemoved, Is.True);
        }

        /// <summary>Equal keys in separate Realms resolve only their local roots.</summary>
        [Test]
        public void Lookup_StaysWithinItsRealm()
        {
            using (Realm other = new Realm())
            {
                // Arrange
                _realm.GetOrCreateAnchor("anchor");
                other.GetOrCreateAnchor("anchor");
                TestGhost first = _realm.Prepare<TestGhost>("anchor", Kind, "one");
                TestGhost second = other.Prepare<TestGhost>("anchor", Kind, "one");

                // Act
                IGhost local = GetGhost(second.Key);
                other.TryGetGhost(first.Key, out IGhost remote);

                // Assert
                Assert.That(new[] { local, remote }, Is.EqualTo(new IGhost[] { first, second }));
            }
        }

        private Probe StartSource()
        {
            Probe source = new Probe();
            _realm.GetOrCreateAnchor("anchor", source);
            return source;
        }

        private IGhost GetGhost(Key key)
        {
            _realm.TryGetGhost(key, out IGhost ghost);
            return ghost;
        }

        private void DestroyTrackedRoot(Ghost root, bool updateFirst)
        {
            if (updateFirst)
            {
                UnityEngine.Object.DestroyImmediate(root);
                _realm.Update();
            }
            else
            {
                UnityEngine.Object.DestroyImmediate(root.gameObject);
            }
        }

        private void RegisterLookupView()
        {
            GameObject prefab = new GameObject("lookup view");
            prefab.SetActive(false);
            _assets.Add(prefab);
            ManifestationBlueprint blueprint = ScriptableObject.CreateInstance<ManifestationBlueprint>();
            _assets.Add(blueprint);
            blueprint.Configure(Kind, null, null, prefab);
            _realm.RegisterManifestationBlueprint(blueprint);
        }
    }
}
