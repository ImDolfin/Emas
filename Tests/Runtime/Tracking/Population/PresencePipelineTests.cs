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
        private interface IPositionCapability
        {
        }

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

        /// <summary>
        /// Preparation exposes a reusable root and owning anchor to identity lookup; detection claims it,
        /// and only an update makes it queryable.
        /// </summary>
        [Test]
        public void Prepare_DoesNotExposePresenceUntilDetection()
        {
            // Arrange
            Anchor anchor = TestRealm.GetOrCreateAnchor("sdk");
            Detector detector = new Detector();
            Key key = new Key("sdk", TrackedKind, "prepared");

            // Act
            PipelineGhost prepared = TestRealm.Prepare<PipelineGhost>("sdk", TrackedKind, "prepared");
            bool hadPresenceBeforeDetection = TestRealm.TryGetPresence(key, out Presence _);
            bool foundPrepared = TestRealm.TryGetGhost(key, out IGhost found);

            anchor.AddDetector(detector);
            Presence detected = detector.PublishMetadata("prepared", "Claimed car");
            bool foundPendingPresence = TestRealm.TryGetPresence(key, out Presence pending);
            int visibleBeforeUpdate = TestRealm.Query().Count;
            TestRealm.Update();

            // Assert
            Assert.That(hadPresenceBeforeDetection, Is.False);
            Assert.That(foundPrepared, Is.True);
            Assert.That(found, Is.SameAs(prepared));
            Assert.That(foundPendingPresence, Is.True);
            Assert.That(pending, Is.SameAs(detected));
            Assert.That(visibleBeforeUpdate, Is.Zero);
            Assert.That(TestRealm.Query().OfKind(TrackedKind).Single(), Is.SameAs(prepared));
        }

        /// <summary>
        /// Reporting an identity from its old root's removal callback creates a distinct presence.
        /// Ownership is cleared before the callback; stale publication and delayed Unity destruction cannot affect the new
        /// entity.
        /// </summary>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator RemovalCallback_CanRediscoverIdentityWithoutOldCleanupRemovingIt()
        {
            // Arrange
            Detector detector = new Detector();
            Anchor anchor = TestRealm.GetOrCreateAnchor("sdk", detector);
            Presence original = detector.PublishMetadata("one", "Original entity");
            Ghost originalRoot = original.Root;
            TestRealm.Update();
            Presence replacement = null;
            Anchor originalOwnerDuringRemoval = anchor;
            RemovalCallback callback = originalRoot.gameObject.AddComponent<RemovalCallback>();
            // Detect the object again from OnDisable, before Unity destroys the old root.
            callback.Disabled = () =>
            {
                originalOwnerDuringRemoval = originalRoot.Anchor;
                replacement = detector.PublishMetadata("one", "Replacement entity");
            };

            // Act
            detector.Lose("one");
            Ghost replacementRoot = replacement?.Root;
            Assert.Throws<ArgumentException>(() => detector.PublishCached(originalRoot));
            TestRealm.Update();
            yield return null;

            // Assert
            Assert.That(original.IsRemoved, Is.True);
            Assert.That(originalOwnerDuringRemoval, Is.Null);
            Assert.That(replacement, Is.Not.Null.And.Not.SameAs(original));
            Assert.That(replacement.Key, Is.EqualTo(original.Key));
            Assert.That(replacementRoot, Is.Not.SameAs(originalRoot));
            Assert.That(replacementRoot.Anchor, Is.SameAs(anchor));
            Assert.That(originalRoot == null, Is.True);
            Assert.That(TestRealm.TryGetPresence(original.Key, out Presence found), Is.True);
            Assert.That(found, Is.SameAs(replacement));
            Assert.That(TestRealm.Query().Single(), Is.SameAs(replacementRoot));
        }

        /// <summary>
        /// A Presence can request and cancel its fallback view while retaining its root and availability.
        /// </summary>
        [Test]
        public void Manifest_PresenceKeepsRootAndAvailability()
        {
            // Arrange
            GameObject prefab = new GameObject("presence view");
            ManifestationBlueprint blueprint = ScriptableObject.CreateInstance<ManifestationBlueprint>();
            try
            {
                prefab.SetActive(false);
                blueprint.Configure(TrackedKind, null, null, prefab);
                TestRealm.RegisterManifestationBlueprint(blueprint);
                Detector detector = new Detector();
                TestRealm.GetOrCreateAnchor("sdk", detector);
                Presence presence = detector.PublishMetadata("car-2", "SUV two");
                Ghost root = presence.Root;
                TestRealm.Update();

                // Act
                View view = TestRealm.Manifest(presence);
                IGhost manifestedRoot = view?.Ghost;
                string manifestedName = view?.gameObject.name;
                View repeatedRequest = TestRealm.Manifest(presence);
                TestRealm.Demanifest(presence);

                // Assert
                Assert.That(manifestedName, Is.EqualTo("presence view"));
                Assert.That(manifestedRoot, Is.SameAs(root));
                Assert.That(repeatedRequest, Is.SameAs(view));
                Assert.That(root.GetComponentInChildren<View>(), Is.Null);
                Assert.That(presence.Root, Is.SameAs(root));
                Assert.That(presence.IsAvailable, Is.True);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(blueprint);
                UnityEngine.Object.DestroyImmediate(prefab);
            }
        }

        /// <summary>
        /// A metadata-only report needs neither a blueprint nor an initializer and names its root by entity ID.
        /// </summary>
        [Test]
        public void MetadataOnlyDetection_UsesPlainViewlessGhost()
        {
            // Arrange
            Detector detector = new Detector();
            TestRealm.GetOrCreateAnchor("sdk", detector);

            // Act
            Presence presence = detector.PublishMetadata("silent", "Silent object");
            TestRealm.Update();
            View view = TestRealm.Manifest(presence);

            // Assert
            Assert.That(presence.Root, Is.TypeOf<Ghost>());
            Assert.That(presence.Root.gameObject.name, Is.EqualTo("silent"));
            Assert.That(presence.Name, Is.EqualTo("Silent object"));
            Assert.That(presence.Root.GetComponents<Trait>(), Is.Empty);
            Assert.That(TestRealm.Query().Single(), Is.SameAs(presence.Root));
            Assert.That(view, Is.Null);
        }

        /// <summary>
        /// Plain Ghost prefabs bind reusable traits that resolve their own cloned Ghost before activation,
        /// project after all readers update the followed reference,
        /// and name roots by entity ID before initialization so Unity can find them once activated.
        /// </summary>
        [Test]
        public void PlainGhostPrefab_ComposesTraitsBeforeRelativePlacement()
        {
            // Arrange
            GameObject prefab = new GameObject("composed ghost");
            prefab.SetActive(false);
            Ghost prefabGhost = prefab.AddComponent<Ghost>();
            prefab.AddComponent<Spatial>();
            prefab.AddComponent<PipelinePositionTrait>();
            ManifestationBlueprint blueprint = ScriptableObject.CreateInstance<ManifestationBlueprint>();
            try
            {
                // The prefab supplies the components. The initializer connects their copies to the source data.
                blueprint.Configure(TrackedKind, prefabGhost, null, null);
                TestRealm.RegisterManifestationBlueprint(blueprint);
                List<bool> initializedClones = new List<bool>();
                TestRealm.RegisterPresenceInitializer<Ghost>(TrackedKind, (presence, root) =>
                {
                    PipelinePositionTrait trait = root.GetRequired<PipelinePositionTrait>();
                    initializedClones.Add(trait.Ghost == root && root.gameObject.name == presence.Key.EntityId);
                    trait.Bind(() => ((Reading)presence.Source).Position);
                });
                TestRealm.ReferenceFrame = new ReferenceFrame
                {
                    Source = SpatialSetup.Source(TestRealm, new Key("sdk", TrackedKind, "named-prefab-origin"))
                };
                SpatialSetup.For(TestRealm).Timing.ClockReference = TestRealm.ReferenceFrame.Source;
                Detector detector = new Detector();
                TestRealm.GetOrCreateAnchor("sdk", detector);
                Reading targetData = new Reading(new Double3(1010, 0, 0), 0);
                Reading originData = new Reading(new Double3(1000, 0, 0), 0);

                // Act
                Presence target = detector.Arrive("named-prefab-target", targetData);
                Presence origin = detector.Arrive("named-prefab-origin", originData);
                TestRealm.Update();
                Vector3 initialTargetPlacement = target.Root.transform.position;

                // Change only the origin to check when the target's relative placement updates.
                originData.Position = new Double3(1005, 0, 0);
                TestRealm.Update();

                // Assert
                Assert.That(initializedClones, Is.EqualTo(new[] { true, true }));
                Assert.That(GameObject.Find("named-prefab-target"), Is.SameAs(target.Root.gameObject));
                Assert.That(GameObject.Find("named-prefab-origin"), Is.SameAs(origin.Root.gameObject));
                Assert.That(initialTargetPlacement, Is.EqualTo(new Vector3(10, 0, 0)));
                Assert.That(target.Root.transform.position, Is.EqualTo(new Vector3(5, 0, 0)),
                    "Projection must use this update's mapped origin, even when the target was detected first.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(blueprint);
                UnityEngine.Object.DestroyImmediate(prefab);
            }
        }
    }
}
