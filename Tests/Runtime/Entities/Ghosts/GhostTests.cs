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
            internal Ghost Publish(string id)
            {
                return GetOrCreate<Ghost>(id, new Kind("vehicles.car"));
            }
        }

        /// <summary>
        /// Ghost ownership distinguishes identical keys in separate realms and survives scene reparenting;
        /// consumers can reach the current reference frame until the owning realm removes the root.
        /// </summary>
        [Test]
        public void Anchor_RetainsOwningRealmAfterReparenting()
        {
            using (Realm realm = new Realm())
            using (Realm otherRealm = new Realm())
            {
                // Arrange. Create equal identities in separate Realms.
                realm.ReferenceFrame = new ReferenceFrame();
                otherRealm.ReferenceFrame = new ReferenceFrame();
                Probe source = new Probe();
                Anchor anchor = realm.GetOrCreateAnchor("simulation", source);
                Anchor otherAnchor = otherRealm.GetOrCreateAnchor("simulation");
                Ghost concrete = source.Publish("42");
                Ghost other = otherRealm.Prepare<Ghost>("simulation", concrete.Key.Kind, "42");
                IGhost ghost = concrete;

                // Assert. A matching key still resolves through the original Anchor and Realm.
                Assert.That(ghost.Key, Is.EqualTo(other.Key));
                Assert.That(concrete.Anchor, Is.SameAs(anchor));
                Assert.That(ghost.Anchor.Realm.ReferenceFrame, Is.SameAs(realm.ReferenceFrame));

                // Act. Moving a Ghost in the scene does not change which Realm owns it.
                concrete.enabled = false;
                concrete.transform.SetParent(otherAnchor.Transform, false);
                realm.Update();

                // Assert. The scene move does not change logical ownership.
                Assert.That(ghost.Anchor, Is.SameAs(anchor));
                Assert.That(ghost.Anchor.Realm, Is.SameAs(realm));
                Assert.That(other.Anchor, Is.SameAs(otherAnchor));

                // Act and assert. Frame lookup follows the reference on the owning Realm.
                ReferenceFrame replacement = new ReferenceFrame();
                realm.ReferenceFrame = replacement;
                Assert.That(ghost.Anchor.Realm.ReferenceFrame, Is.SameAs(replacement));

                // Act and assert. Disposing the owner releases only its own root.
                realm.Dispose();
                Assert.That(ghost.Anchor, Is.Null);
                Assert.That(other.Anchor, Is.SameAs(otherAnchor));
            }
        }

        /// <summary>
        /// Lookup refuses an ambiguous contract, required access identifies both matching components, and removal resolves the
        /// remaining provider.
        /// This prevents prefab composition from silently selecting the wrong application component.
        /// </summary>
        [Test]
        public void TryGet_RejectsAmbiguousProvidersAndResolvesAfterRemoval()
        {
            using (Realm realm = new Realm())
            {
                // Arrange. Give one Ghost two providers of the same interface.
                Probe source = new Probe();
                realm.GetOrCreateAnchor("simulation", source);
                Ghost ghost = source.Publish("42");
                FirstPart first = ghost.gameObject.AddComponent<FirstPart>();
                SecondPart second = ghost.gameObject.AddComponent<SecondPart>();
                realm.Update();

                // Arrange. Expect the diagnostic emitted by optional lookup.
                LogAssert.Expect(
                    LogType.Error,
                    new Regex(Regex.Escape(ghost.Key.ToString()) + ".*" + Regex.Escape(typeof(IPart).FullName)));

                // Act
                bool found = ghost.TryGet<IPart>(out IPart part);

                // Assert. Optional lookup returns no provider for an ambiguous interface.
                Assert.That(found, Is.False);
                Assert.That(part, Is.Null);

                // Act and assert. Required lookup identifies both conflicting providers.
                InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => ghost.GetRequired<IPart>());
                Assert.That(error.Message, Does.Contain("found 2 matching root components")
                    .And.Contain(typeof(FirstPart).FullName).And.Contain(typeof(SecondPart).FullName)
                    .And.Contain("instance " + first.GetInstanceID()).And.Contain("instance " + second.GetInstanceID()));

                // Act and assert. After removing the extra component, lookup should find the one that remains.
                UnityEngine.Object.DestroyImmediate(second);
                Assert.That(ghost.TryGet<IPart>(out part), Is.True);
                Assert.That(part, Is.SameAs(first));
            }
        }

        /// <summary>
        /// Required lookup diagnoses missing composition, resolves disabled root providers and observes unique component
        /// additions and replacements while inactive.
        /// </summary>
        [Test]
        public void GetRequired_ReturnsProviderOrIdentifiesMissingContract()
        {
            using (Realm realm = new Realm())
            {
                // Arrange. Place candidate providers on the Anchor and a child, leaving the Ghost root without one.
                Probe source = new Probe();
                Anchor anchor = realm.GetOrCreateAnchor("simulation", source);
                anchor.Transform.gameObject.AddComponent<FirstPart>();
                Ghost concrete = source.Publish("43");
                GameObject child = new GameObject("child provider");
                child.transform.SetParent(concrete.transform, false);
                child.AddComponent<FirstPart>();
                realm.Update();
                IGhost ghost = concrete;

                // Act and assert. Required lookup is limited to the Ghost's root.
                Assert.That(concrete.gameObject.AddComponent<Ghost>(), Is.Null);
                Assert.That(ghost.GetRequired<Ghost>(), Is.SameAs(concrete));
                InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => ghost.GetRequired<IPart>());
                Assert.That(error.Message, Does.Contain(ghost.Key.ToString()).And.Contain(typeof(IPart).FullName)
                    .And.Contain("[" + typeof(IPart).Assembly.GetName().Name + "]")
                    .And.Contain("found 0 matching root components").And.Contain("GameObject '43'")
                    .And.Contain(typeof(Ghost).FullName).And.Contain("Manifestation Blueprint for Kind 'vehicles.car'")
                    .And.Contain("Ghost Prefab field").And.Contain("Ghost Prefab is unassigned")
                    .And.Contain("Realm Setup > Kind mappings")
                    .And.Contain("Anchor, parents, children or views"));

                // Act and assert. A disabled provider on the root can satisfy the contract.
                FirstPart first = concrete.gameObject.AddComponent<FirstPart>();
                first.enabled = false;
                Assert.That(ghost.GetRequired<IPart>(), Is.SameAs(first));

                // Act and assert. Unique concrete contracts remain root-only and observe late
                // additions without depending on Awake or OnEnable callbacks.
                child.AddComponent<UniquePart>();
                Assert.That(ghost.TryGet<UniquePart>(out UniquePart unique), Is.False);
                concrete.gameObject.SetActive(false);
                unique = concrete.gameObject.AddComponent<UniquePart>();
                unique.enabled = false;
                Assert.That(ghost.GetRequired<UniquePart>(), Is.SameAs(unique));
                Assert.That(ghost.GetRequired<UniquePart>(), Is.SameAs(unique));

                // Act and assert. Destroyed providers must not hide a missing contract or retain
                // their place when the application creates a replacement.
                UnityEngine.Object.DestroyImmediate(unique);
                Assert.That(ghost.TryGet<UniquePart>(out unique), Is.False);
                UniquePart replacement = concrete.gameObject.AddComponent<UniquePart>();
                Assert.That(ghost.GetRequired<UniquePart>(), Is.SameAs(replacement));
            }
        }

        /// <summary>
        /// Consumers can retrieve disabled root traits directly and retain immutable membership snapshots through
        /// component changes. Required trait access rejects missing or ambiguous matches and recovers after removal.
        /// Each trait resolves its own root Ghost while inactive; child traits do not participate in root lookup.
        /// </summary>
        [Test]
        public void Traits_ExposeRootTraitsAsReadOnlyMembershipSnapshots()
        {
            using (Realm realm = new Realm())
            {
                // Arrange. Capture the trait list before adding any providers.
                Probe source = new Probe();
                realm.GetOrCreateAnchor("simulation", source);
                Ghost concrete = source.Publish("traits");
                IGhost ghost = concrete;
                IReadOnlyList<Trait> empty = ghost.Traits;

                // Act and assert. Read an empty snapshot before adding root traits.
                Assert.That(empty, Is.Empty);

                // Act and assert. Include disabled root traits. A child trait can only use a Ghost on its own GameObject.
                PipelinePositionTrait position = concrete.gameObject.AddComponent<PipelinePositionTrait>();
                position.enabled = false;
                Assert.That(concrete.gameObject.activeSelf, Is.False);
                Assert.That(position.Ghost, Is.SameAs(concrete));
                GameObject child = new GameObject("view child");
                child.transform.SetParent(concrete.transform, false);
                PipelineArticulationTrait childTrait = child.AddComponent<PipelineArticulationTrait>();
                Assert.That(childTrait.Ghost, Is.Null);
                InvalidOperationException missing = Assert.Throws<InvalidOperationException>(
                    () => ghost.Trait<PipelineArticulationTrait>());
                Assert.That(missing.Message, Does.Contain(ghost.Key.ToString()).And.Contain("found 0 matching root components"));
                Ghost childGhost = child.AddComponent<Ghost>();
                Assert.That(childGhost.Anchor, Is.Null);
                Assert.That(childTrait.Ghost, Is.SameAs(childGhost));
                UnityEngine.Object.DestroyImmediate(childGhost);
                Assert.That(childTrait.Ghost, Is.Null);
                childGhost = child.AddComponent<Ghost>();
                Assert.That(childTrait.Ghost, Is.SameAs(childGhost));
                IReadOnlyList<Trait> original = ghost.Traits;
                Assert.That(original, Is.EqualTo(new Trait[] { position }));
                Assert.That(empty, Is.Empty);
                Assert.That(ghost.Trait<PipelinePositionTrait>(), Is.SameAs(position));
                Assert.That(concrete.Trait<PipelinePositionTrait>().enabled, Is.False);
                Assert.Throws<NotSupportedException>(() => ((IList<Trait>)original).Clear());

                // Act and assert. Adding or removing components must not change a list the caller already received.
                PipelineActionTrait action = concrete.gameObject.AddComponent<PipelineActionTrait>();
                Assert.That(action.Ghost, Is.SameAs(concrete));
                Assert.That(ghost.Traits, Is.EqualTo(new Trait[] { position, action }));
                Assert.That(original, Is.EqualTo(new Trait[] { position }));

                UnityEngine.Object.DestroyImmediate(position);
                Assert.That(ghost.Traits, Is.EqualTo(new Trait[] { action }));
                Assert.That(original.Count, Is.EqualTo(1));
                Assert.That(ghost.TryGet<PipelinePositionTrait>(out PipelinePositionTrait removed), Is.False);
                Assert.That(removed, Is.Null);
                Assert.Throws<InvalidOperationException>(() => ghost.Trait<PipelinePositionTrait>());

                // Act and assert. Lookup should work again after removing the duplicate component.
                PipelineActionTrait duplicate = concrete.gameObject.AddComponent<PipelineActionTrait>();
                LogAssert.Expect(
                    LogType.Error,
                    new Regex(Regex.Escape(ghost.Key.ToString()) + ".*" + Regex.Escape(typeof(PipelineActionTrait).FullName)));
                InvalidOperationException ambiguous = Assert.Throws<InvalidOperationException>(
                    () => ghost.Trait<PipelineActionTrait>());
                Assert.That(ambiguous.Message, Does.Contain(ghost.Key.ToString()).And.Contain("found 2 matching root components")
                    .And.Contain(typeof(PipelineActionTrait).FullName));
                UnityEngine.Object.DestroyImmediate(duplicate);
                Assert.That(ghost.Trait<PipelineActionTrait>(), Is.SameAs(action));
            }
        }
    }
}
