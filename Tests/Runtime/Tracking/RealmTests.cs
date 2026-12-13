using System;
using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Verifies realm queries, subscriptions and root metadata.</summary>
    public sealed class RealmTests : RealmTestFixture
    {
        /// <summary>
        /// A root capability filter composes with the name, kind and anchor filters.
        /// </summary>
        [Test]
        public void Query_ComposesRootCapabilityFilter()
        {
            Query named = CreateNamedQuery(out Kind kind, out TestGhost expected);

            Query withPart = named.OfKind(kind).InAnchor("simulation").With<IExtraPart>();

            Assert.That(withPart.Single(), Is.SameAs(expected));
        }

        /// <summary>An exact name filter is case-insensitive and composes with kind and anchor filters.</summary>
        [Test]
        public void Query_ComposesExactNameFilter()
        {
            Query named = CreateNamedQuery(out Kind kind, out TestGhost expected);

            Query exactName = named.OfKind(kind).InAnchor("simulation").WithExactName("SMALL CAR");

            Assert.That(exactName.Single(), Is.SameAs(expected));
        }

        /// <summary>Deriving narrower queries leaves the original name query unchanged.</summary>
        [Test]
        public void Query_DerivedFiltersPreserveOriginalDescription()
        {
            Query named = CreateNamedQuery(out Kind kind, out _);

            _ = named.OfKind(kind).InAnchor("simulation");

            Assert.That(named.Count, Is.EqualTo(4));
        }

        /// <summary>A kind filter further narrows results from a name filter.</summary>
        [Test]
        public void Query_KindFilterNarrowsNameMatches()
        {
            Query named = CreateNamedQuery(out Kind kind, out _);

            int count = named.OfKind(kind).Count;

            Assert.That(count, Is.EqualTo(3));
        }

        /// <summary>An anchor filter further narrows results from name and kind filters.</summary>
        [Test]
        public void Query_AnchorFilterNarrowsKindMatches()
        {
            Query named = CreateNamedQuery(out Kind kind, out _);

            int count = named.OfKind(kind).InAnchor("simulation").Count;

            Assert.That(count, Is.EqualTo(2));
        }

        /// <summary>Direct root lookup includes components added after publication.</summary>
        [Test]
        public void TryGet_FindsAddedRootComponent()
        {
            TestGhost ghost = PublishTestGhost(out _, out _);
            ExtraPart component = ghost.gameObject.AddComponent<ExtraPart>();

            bool found = ghost.TryGet<IExtraPart>(out IExtraPart part);

            Assert.That((found, part), Is.EqualTo((true, (IExtraPart)component)));
        }

        /// <summary>Direct root lookup excludes components removed after publication.</summary>
        [Test]
        public void TryGet_ExcludesRemovedRootComponent()
        {
            TestGhost ghost = PublishTestGhost(out _, out _);
            ExtraPart component = ghost.gameObject.AddComponent<ExtraPart>();
            ghost.TryGet<IExtraPart>(out _);
            UnityEngine.Object.DestroyImmediate(component);

            bool found = ghost.TryGet<IExtraPart>(out IExtraPart part);

            Assert.That((found, part), Is.EqualTo((false, (IExtraPart)null)));
        }

        /// <summary>Count follows live membership as a detector is removed.</summary>
        [Test]
        public void Query_CountTracksDetectorRemoval()
        {
            PublishTestGhost(out Anchor anchor, out TestSource source);
            Query query = Realm.Query();
            int beforeRemoval = query.Count;

            anchor.RemoveDetector(source);

            Assert.That(new[] { beforeRemoval, query.Count }, Is.EqualTo(new[] { 1, 0 }));
        }

        /// <summary>A scalar query returns its only matching ghost.</summary>
        [Test]
        public void Query_SingleReturnsOnlyMatch()
        {
            TestGhost ghost = PublishTestGhost(out _, out _);

            IGhost match = Realm.Query().Single();

            Assert.That(match, Is.SameAs(ghost));
        }

        /// <summary>Single reports the match count when the query does not have one unique result.</summary>
        /// <param name="count">The number of published roots.</param>
        [TestCase(0, TestName = "Query_SingleReportsNoMatches")]
        [TestCase(2, TestName = "Query_SingleReportsMultipleMatches")]
        public void Query_SingleReportsUnexpectedMatchCount(int count)
        {
            TestSource source = new TestSource(new Kind("vehicles.car"));
            Realm.GetOrCreateAnchor("simulation", source);
            for (int index = 0; index < count; index++)
            {
                source.Publish(index.ToString(), Variant.None);
            }

            Realm.Update();
            Query query = Realm.Query();
            TestDelegate single = () => query.Single();

            Assert.That(single, Throws.InvalidOperationException.With.Message.EqualTo(
                $"Expected exactly one ghost, but found {count}."));
        }

        /// <summary>FirstOrDefault selects an available match when more than one exists.</summary>
        [Test]
        public void Query_FirstOrDefaultReturnsOneOfMultipleMatches()
        {
            TestGhost first = PublishTestGhost(out _, out TestSource source);
            TestGhost second = source.Publish("second", Variant.None);
            Realm.Update();

            IGhost match = Realm.Query().FirstOrDefault();

            Assert.That(match, Is.SameAs(first).Or.SameAs(second));
        }

        /// <summary>FirstOrDefault returns null for an empty query.</summary>
        [Test]
        public void Query_FirstOrDefaultReturnsNullForEmptyQuery()
        {
            IGhost match = Realm.Query().FirstOrDefault();

            Assert.That(match, Is.Null);
        }

        /// <summary>
        /// A query description retains its filters when rebound to another realm without sharing its results.
        /// </summary>
        [Test]
        public void QueryDescription_CanBeReusedAcrossRealms()
        {
            // Arrange
            Kind kind = new Kind("vehicles.car");
            TestSource originalSource = new TestSource(kind);
            Realm.GetOrCreateAnchor("simulation", originalSource);
            originalSource.Publish("original", Variant.None);
            Realm.Update();
            Query description = Realm.Query().OfKind(kind).With<ITestPart>();
            using (Realm other = new Realm())
            {
                TestSource matching = new TestSource(kind);
                TestSource excluded = new TestSource(new Kind("vehicles.aircraft"));
                other.GetOrCreateAnchor("simulation", matching, excluded);
                TestGhost expected = matching.Publish("other", Variant.None);
                excluded.Publish("excluded", Variant.None);
                other.Update();

                // Act
                Query rebound = other.Query(description);

                // Assert
                Assert.That(rebound.Single(), Is.SameAs(expected));
            }
        }

        /// <summary>
        /// Notifies a subscription again after replacement and reinitialization.
        /// </summary>
        [Test]
        public void Subscription_ReportsReplacementRecovery()
        {
            // Arrange
            Kind kind = new Kind("vehicles.car");
            TestSource first = new TestSource(kind);
            Anchor anchor = Realm.GetOrCreateAnchor("simulation", first);
            first.Publish("42", new Variant("small-car"));
            Realm.Update();

            int calls = 0;
            IDisposable subscription = Realm.Query().OfKind(kind).OnAvailable(ghost => calls++);
            TestSource replacement = new TestSource(kind);

            // Act
            anchor.ReplaceDetector(first, replacement);
            replacement.Publish("42", new Variant("small-car"));
            Realm.Update();

            // Assert
            Assert.That(calls, Is.EqualTo(2));

            // Clean up
            subscription.Dispose();
        }

        /// <summary>
        /// Updates display metadata without changing the typed appearance or the root's entity-ID name.
        /// </summary>
        [Test]
        public void NamedPublication_CanRetainVariantWhenOmitted()
        {
            // Arrange
            Kind kind = new Kind("vehicles.car");
            TestSource source = new TestSource(kind);
            Realm.GetOrCreateAnchor("simulation", source);
            TestGhost root = source.PublishNamed("42", "Car 42", new Variant("small-car"));

            // Act
            source.PublishNamed("42", "Car 42 updated", null);
            Realm.Update();

            // Assert
            Query updated = Realm.Query().WithVariant(new Variant("small-car")).WithExactName("Car 42 updated");
            Assert.That(updated.Single(), Is.SameAs(root));
        }

        /// <summary>Updating display metadata preserves the root GameObject's entity ID name.</summary>
        [Test]
        public void NamedPublication_PreservesRootGameObjectName()
        {
            TestGhost root = PublishTestGhost(out _, out TestSource source);

            source.PublishNamed("42", "Car 42 updated", null);
            Realm.Update();

            Assert.That(root.gameObject.name, Is.EqualTo("42"));
        }

        private Query CreateNamedQuery(out Kind kind, out TestGhost expected)
        {
            kind = new Kind("vehicles.car");
            TestSource source = new TestSource(kind);
            TestSource otherKind = new TestSource(new Kind("vehicles.aircraft"));
            TestSource otherAnchor = new TestSource(kind);
            Realm.GetOrCreateAnchor("simulation", source, otherKind);
            Realm.GetOrCreateAnchor("other", otherAnchor);
            expected = source.PublishNamed("small", "Small Car", Variant.None);
            source.PublishNamed("large", "Large Car", Variant.None);
            source.PublishNamed("boat", "Boat", Variant.None);
            otherKind.PublishNamed("plane", "Small Car", Variant.None);
            otherAnchor.PublishNamed("remote", "Small Car", Variant.None);
            expected.gameObject.AddComponent<ExtraPart>();
            Realm.Update();
            return Realm.Query("car");
        }

        private TestGhost PublishTestGhost(out Anchor anchor, out TestSource source)
        {
            source = new TestSource(new Kind("vehicles.car"));
            anchor = Realm.GetOrCreateAnchor("simulation", source);
            TestGhost ghost = source.Publish("42", Variant.None);
            Realm.Update();
            return ghost;
        }
    }
}
