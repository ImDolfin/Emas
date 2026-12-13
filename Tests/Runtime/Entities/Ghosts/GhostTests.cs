using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Tests
{
    /// <summary>
    /// Verifies how consumers resolve application contracts from a published ghost.
    /// </summary>
    public sealed class GhostTests
    {
        private interface IPart
        {
        }

        private sealed class FirstPart : MonoBehaviour, IPart
        {
        }

        private sealed class SecondPart : MonoBehaviour, IPart
        {
        }

        [DisallowMultipleComponent]
        private sealed class UniquePart : MonoBehaviour
        {
        }

        private sealed class Probe : PresenceDetector
        {
            /// <summary>Publishes the Ghost used for root contract lookup.</summary>
            /// <param name="id">The source's entity ID.</param>
            /// <returns>The tracked Ghost.</returns>
            internal Ghost Publish(string id)
            {
                return GetOrCreate<Ghost>(id, new Kind("vehicles.car"));
            }
        }

        /// <summary>Scene reparenting cannot change a Ghost's owning Anchor.</summary>
        [Test]
        public void Anchor_RetainsOwningRealmAfterReparenting()
        {
            using (Realm realm = new Realm())
            using (Realm otherRealm = new Realm())
            {
                // Arrange. Use matching keys in two Realms.
                Probe source = new Probe();
                Anchor anchor = realm.GetOrCreateAnchor("simulation", source);
                Anchor otherAnchor = otherRealm.GetOrCreateAnchor("simulation");
                Ghost root = source.Publish("42");
                otherRealm.Prepare<Ghost>("simulation", root.Key.Kind, "42");

                // Act. Move the root under the other Unity transform.
                root.enabled = false;
                root.transform.SetParent(otherAnchor.Transform, false);
                realm.Update();

                // Assert. Consumer lookups still resolve through the tracking owner.
                IGhost ghost = root;
                Assert.That(ghost.Anchor, Is.SameAs(anchor));
            }
        }

        /// <summary>Optional lookup returns no provider when the root has competing providers.</summary>
        [Test]
        public void TryGet_RejectsAmbiguousProviders()
        {
            using (Realm realm = new Realm())
            {
                Ghost root = CreateTrackedRoot(realm);
                root.gameObject.AddComponent<FirstPart>();
                root.gameObject.AddComponent<SecondPart>();
                ExpectAmbiguousProviderLog(root);

                bool found = root.TryGet<IPart>(out IPart ambiguous);

                Assert.That((found, ambiguous), Is.EqualTo((false, (IPart)null)));
            }
        }

        /// <summary>Optional lookup recovers when removing a provider resolves an ambiguous root contract.</summary>
        [Test]
        public void TryGet_RecoversWhenAmbiguousProviderIsRemoved()
        {
            using (Realm realm = new Realm())
            {
                // Arrange. Attempt a lookup while two providers are attached.
                Ghost root = CreateTrackedRoot(realm);
                FirstPart first = root.gameObject.AddComponent<FirstPart>();
                SecondPart second = root.gameObject.AddComponent<SecondPart>();
                ExpectAmbiguousProviderLog(root);
                root.TryGet<IPart>(out _);

                // Act
                UnityEngine.Object.DestroyImmediate(second);
                bool foundAfter = root.TryGet<IPart>(out IPart resolved);

                // Assert
                Assert.That((foundAfter, resolved), Is.EqualTo((true, (IPart)first)));
            }
        }

        /// <summary>Required lookup reports the conflicting providers on an ambiguous root.</summary>
        [Test]
        public void GetRequired_IdentifiesAmbiguousProviders()
        {
            using (Realm realm = new Realm())
            {
                // Arrange
                Ghost root = CreateTrackedRoot(realm);
                FirstPart first = root.gameObject.AddComponent<FirstPart>();
                SecondPart second = root.gameObject.AddComponent<SecondPart>();
                ExpectAmbiguousProviderLog(root);

                // Act and assert. The diagnostic identifies both components to fix.
                string message = RequirementsPattern(
                    "found 2 matching root components", typeof(FirstPart).FullName, typeof(SecondPart).FullName,
                    "instance " + first.GetInstanceID(), "instance " + second.GetInstanceID());
                TestDelegate get = () => root.GetRequired<IPart>();
                Assert.That(get, Throws.InvalidOperationException.With.Message.Matches(message));
            }
        }

        /// <summary>Required lookup diagnoses a missing root contract even when nearby objects supply it.</summary>
        [Test]
        public void GetRequired_ReportsWhenTheRootHasNoProvider()
        {
            using (Realm realm = new Realm())
            {
                // Arrange. The Anchor and a child both have the requested contract.
                Ghost root = CreateTrackedRoot(realm);
                root.Anchor.Transform.gameObject.AddComponent<FirstPart>();
                GameObject child = new GameObject("child provider");
                child.transform.SetParent(root.transform, false);
                child.AddComponent<FirstPart>();

                // Act and assert. The diagnostic locates the missing contract on the correct root and Kind.
                string message = RequirementsPattern(
                    root.Key.ToString(), typeof(IPart).FullName, "found 0 matching root components",
                    "Manifestation Blueprint for Kind 'vehicles.car'");
                TestDelegate get = () => root.GetRequired<IPart>();
                Assert.That(get, Throws.InvalidOperationException.With.Message.Matches(message));
            }
        }

        /// <summary>Concrete lookup includes disabled providers on inactive roots.</summary>
        [Test]
        public void GetRequired_ResolvesDisabledProviderOnInactiveRoot()
        {
            using (Realm realm = new Realm())
            {
                Ghost root = CreateTrackedRoot(realm);
                root.gameObject.SetActive(false);
                UniquePart provider = root.gameObject.AddComponent<UniquePart>();
                provider.enabled = false;

                UniquePart resolved = root.GetRequired<UniquePart>();

                Assert.That(resolved, Is.SameAs(provider));
            }
        }

        /// <summary>Unique concrete lookup replaces its cached provider after component destruction.</summary>
        [Test]
        public void GetRequired_ResolvesReplacementProviderOnAnInactiveRoot()
        {
            using (Realm realm = new Realm())
            {
                // Arrange. Read a disabled provider before replacing it.
                Ghost root = CreateTrackedRoot(realm);
                root.gameObject.SetActive(false);
                UniquePart first = root.gameObject.AddComponent<UniquePart>();
                first.enabled = false;
                root.GetRequired<UniquePart>();

                // Act
                UnityEngine.Object.DestroyImmediate(first);
                UniquePart replacement = root.gameObject.AddComponent<UniquePart>();
                UniquePart current = root.GetRequired<UniquePart>();

                // Assert
                Assert.That(current, Is.SameAs(replacement));
            }
        }

        /// <summary>Root trait snapshots only contain root traits and retain previous membership after replacement.</summary>
        [Test]
        public void Traits_SnapshotRetainsPreviousRootMembership()
        {
            using (Realm realm = new Realm())
            {
                // Arrange. Keep a disabled trait on the root and a different trait on a child.
                Ghost root = CreateTrackedRoot(realm);
                PipelinePositionTrait position = root.gameObject.AddComponent<PipelinePositionTrait>();
                position.enabled = false;
                GameObject child = new GameObject("view child");
                child.transform.SetParent(root.transform, false);
                child.AddComponent<PipelineArticulationTrait>();
                IReadOnlyList<Trait> original = root.Traits;

                // Act. Replace the root trait and read a new snapshot.
                UnityEngine.Object.DestroyImmediate(position);
                root.gameObject.AddComponent<PipelineActionTrait>();

                // Assert
                Assert.That(original, Is.EqualTo(new Trait[] { position }));
            }
        }

        /// <summary>A new trait snapshot reflects a root component replacement.</summary>
        [Test]
        public void Traits_NewSnapshotReflectsReplacement()
        {
            using (Realm realm = new Realm())
            {
                Ghost root = CreateTrackedRoot(realm);
                PipelinePositionTrait position = root.gameObject.AddComponent<PipelinePositionTrait>();
                _ = root.Traits;

                UnityEngine.Object.DestroyImmediate(position);
                PipelineActionTrait action = root.gameObject.AddComponent<PipelineActionTrait>();

                Assert.That(root.Traits, Is.EqualTo(new Trait[] { action }));
            }
        }

        /// <summary>A trait resolves the Ghost on the same GameObject.</summary>
        [Test]
        public void TraitGhost_ResolvesLocalGhost()
        {
            using (Realm realm = new Realm())
            {
                Ghost root = CreateTrackedRoot(realm);
                PipelineArticulationTrait trait = AddChildTrait(root);
                Ghost local = trait.gameObject.AddComponent<Ghost>();

                Ghost resolved = trait.Ghost;

                Assert.That(resolved, Is.SameAs(local));
            }
        }

        /// <summary>The root trait snapshot is read-only.</summary>
        [Test]
        public void Traits_SnapshotIsReadOnly()
        {
            using (Realm realm = new Realm())
            {
                Ghost root = CreateTrackedRoot(realm);
                root.gameObject.AddComponent<PipelinePositionTrait>();

                IReadOnlyList<Trait> traits = root.Traits;

                Assert.That(((IList<Trait>)traits).IsReadOnly, Is.True);
            }
        }

        /// <summary>A trait on a child cannot resolve a Ghost on a parent GameObject.</summary>
        [Test]
        public void TraitGhost_ExcludesParentGhost()
        {
            using (Realm realm = new Realm())
            {
                Ghost root = CreateTrackedRoot(realm);
                PipelineArticulationTrait trait = AddChildTrait(root);

                Ghost resolved = trait.Ghost;

                Assert.That(resolved, Is.Null);
            }
        }

        /// <summary>A trait resolves its Ghost on the same GameObject, including after a replacement.</summary>
        [Test]
        public void TraitGhost_ResolvesLocalReplacement()
        {
            using (Realm realm = new Realm())
            {
                // Arrange. The parent Ghost must not be used by a trait on its child.
                Ghost root = CreateTrackedRoot(realm);
                PipelineArticulationTrait trait = AddChildTrait(root);
                Ghost first = trait.gameObject.AddComponent<Ghost>();
                _ = trait.Ghost;

                // Act. Replace the local Ghost after the trait has read it.
                UnityEngine.Object.DestroyImmediate(first);
                Ghost replacement = trait.gameObject.AddComponent<Ghost>();
                Ghost resolved = trait.Ghost;

                // Assert
                Assert.That(resolved, Is.SameAs(replacement));
            }
        }

        private static PipelineArticulationTrait AddChildTrait(Ghost root)
        {
            GameObject child = new GameObject("view child");
            child.transform.SetParent(root.transform, false);
            return child.AddComponent<PipelineArticulationTrait>();
        }

        private static void ExpectAmbiguousProviderLog(Ghost root)
        {
            LogAssert.Expect(LogType.Error,
                new Regex(Regex.Escape(root.Key.ToString()) + ".*" + Regex.Escape(typeof(IPart).FullName)));
        }

        private static string RequirementsPattern(params string[] fragments)
        {
            string pattern = "(?s)^";
            foreach (string fragment in fragments)
            {
                pattern += "(?=.*" + Regex.Escape(fragment) + ")";
            }

            return pattern;
        }

        private static Ghost CreateTrackedRoot(Realm realm)
        {
            Probe source = new Probe();
            realm.GetOrCreateAnchor("simulation", source);
            return source.Publish("42");
        }
    }
}
