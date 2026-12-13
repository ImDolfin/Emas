using System;
using System.Collections;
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

            // Act
            PipelineGhost prepared = TestRealm.Prepare<PipelineGhost>("sdk", TrackedKind, "prepared");
            Key key = new Key("sdk", TrackedKind, "prepared");

            // Act and assert
            Assert.That(TestRealm.TryGetPresence(key, out Presence presence), Is.False);
            Assert.That(presence, Is.Null);
            Assert.That(prepared.IsAvailable, Is.False);
            Assert.That(TestRealm.TryGetGhost(key, out IGhost found), Is.True);
            Assert.That(found, Is.SameAs(prepared));
            Assert.That(prepared.Anchor, Is.SameAs(anchor));
            Assert.That(found.Anchor.Realm, Is.SameAs(TestRealm));
            Assert.That(TestRealm.Query().Count, Is.Zero);

            // Arrange. Detection uses the prepared object now. It becomes available after the update finishes.
            Detector detector = new Detector();
            anchor.AddDetector(detector);

            // Act
            Presence detected = detector.PublishMetadata("prepared", "Claimed car");

            // Act and assert
            Assert.That(detected.Root, Is.SameAs(prepared));
            Assert.That(TestRealm.TryGetPresence(key, out presence), Is.True);
            Assert.That(presence, Is.SameAs(detected));
            Assert.That(detected.IsAvailable, Is.False);
            Assert.That(TestRealm.Query().Count, Is.Zero);

            // Act
            TestRealm.Update();

            // Assert
            Assert.That(detected.IsAvailable, Is.True);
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
            RemovalCallback callback = originalRoot.gameObject.AddComponent<RemovalCallback>();
            // Detect the object again from OnDisable, before Unity destroys the old root.
            callback.Disabled = () =>
            {
                Assert.That(originalRoot.Anchor, Is.Null);
                replacement = detector.PublishMetadata("one", "Replacement entity");
            };

            // Act
            detector.Lose("one");

            // Act and assert
            Assert.That(original.IsRemoved, Is.True);
            Assert.That(original.Root, Is.Null);
            Assert.That(originalRoot.Anchor, Is.Null);
            Assert.That(replacement, Is.Not.Null.And.Not.SameAs(original));
            Assert.That(replacement.Key, Is.EqualTo(original.Key));
            Ghost replacementRoot = replacement.Root;
            Assert.That(replacementRoot, Is.Not.SameAs(originalRoot));
            Assert.That(replacementRoot.Anchor, Is.SameAs(anchor));
            Assert.Throws<ArgumentException>(() => detector.PublishCached(originalRoot));
            Assert.That(TestRealm.TryGetPresence(original.Key, out Presence found), Is.True);
            Assert.That(found, Is.SameAs(replacement));

            // Act
            TestRealm.Update();

            // Assert
            Assert.That(TestRealm.Query().Single(), Is.SameAs(replacementRoot));

            // Act
            yield return null;

            // Assert. Destroying the old object later must not remove the replacement with the same Key.
            Assert.That(originalRoot == null, Is.True);
            Assert.That(TestRealm.TryGetPresence(original.Key, out found), Is.True);
            Assert.That(found, Is.SameAs(replacement));
            Assert.That(TestRealm.TryGetGhost(original.Key, out IGhost root), Is.True);
            Assert.That(root, Is.SameAs(replacementRoot));
            Assert.That(replacement.IsAvailable, Is.True);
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

                // Assert
                Assert.That(root.GetComponentInChildren<View>(), Is.Null);

                // Act
                View view = TestRealm.Manifest(presence);

                // Assert
                Assert.That(view.gameObject.name, Is.EqualTo("presence view"));
                Assert.That(view.Ghost, Is.SameAs(root));
                Assert.That(TestRealm.Manifest(presence), Is.SameAs(view));

                // Act
                TestRealm.Demanifest(presence);

                // Act and assert
                Assert.That(root.GetComponentInChildren<View>(), Is.Null);
                Assert.That(presence.Root, Is.SameAs(root));
                Assert.That(presence.IsAvailable, Is.True);
                Assert.That(TestRealm.Manifest(presence).Ghost, Is.SameAs(root));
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

            // Assert
            Assert.That(presence.Root, Is.TypeOf<Ghost>());
            Assert.That(presence.Root.gameObject.name, Is.EqualTo("silent"));
            Assert.That(presence.Name, Is.EqualTo("Silent object"));
            Assert.That(presence.HasCapability<IPositionCapability>(), Is.False);
            Assert.That(presence.Root.GetComponents<Trait>(), Is.Empty);

            // Act
            TestRealm.Update();

            // Act and assert
            Assert.That(presence.IsAvailable, Is.True);
            Assert.That(TestRealm.Query().Single(), Is.SameAs(presence.Root));
            Assert.That(TestRealm.Manifest(presence), Is.Null);
            Assert.That(presence.Root.GetComponentInChildren<View>(), Is.Null);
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
            PipelinePositionTrait prefabTrait = prefab.AddComponent<PipelinePositionTrait>();
            Assert.That(prefabTrait.Ghost, Is.SameAs(prefabGhost));
            ManifestationBlueprint blueprint = ScriptableObject.CreateInstance<ManifestationBlueprint>();
            try
            {
                // The prefab supplies the components. The initializer connects their copies to the source data.
                blueprint.Configure(TrackedKind, prefabGhost, null, null);
                TestRealm.RegisterManifestationBlueprint(blueprint);
                TestRealm.RegisterPresenceInitializer<Ghost>(TrackedKind, (presence, root) =>
                {
                    Assert.That(root.gameObject.name, Is.EqualTo(presence.Key.EntityId));
                    PipelinePositionTrait trait = root.GetRequired<PipelinePositionTrait>();
                    Assert.That(trait.Ghost, Is.SameAs(root));
                    Assert.That(trait.Ghost.Key, Is.EqualTo(presence.Key));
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

                // Assert
                Assert.That(target.Root, Is.TypeOf<Ghost>());
                Assert.That(target.Root, Is.Not.SameAs(prefabGhost));
                Assert.That(GameObject.Find("named-prefab-target"), Is.SameAs(target.Root.gameObject));
                Assert.That(GameObject.Find("named-prefab-origin"), Is.SameAs(origin.Root.gameObject));
                Assert.That(target.Root.GetRequired<Spatial>().Position, Is.EqualTo(targetData.Position));
                Assert.That(target.Root.transform.position, Is.EqualTo(new Vector3(10, 0, 0)));
                Assert.That(origin.Root.transform.position, Is.EqualTo(Vector3.zero));
                Assert.That(target.IsAvailable, Is.True);
                Assert.That(TestRealm.Query().Count, Is.EqualTo(2));
                Assert.That(target.Root.GetComponentInChildren<View>(), Is.Null);

                // Act. Update the origin after finding the target first. Placement must use the new origin.
                originData.Position = new Double3(1005, 0, 0);
                TestRealm.Update();

                // Assert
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
