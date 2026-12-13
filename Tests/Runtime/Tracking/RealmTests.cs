using System;
using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Verifies realm queries, subscriptions and root metadata.</summary>
    public sealed class RealmTests : RealmTestFixture
    {
        /// <summary>
        /// Subscriptions report current and later available matches once each.
        /// </summary>
        [Test]
        public void Subscription_ReportsCurrentAndLateGhost()
        {
            // Arrange
            Kind kind = new Kind("vehicles.car");
            TestSource source = new TestSource(kind);
            Realm.GetOrCreateAnchor("simulation", source);
            source.Publish("1", new Variant("one"));
            Realm.Update();

            int calls = 0;

            // Act
            IDisposable subscription = Realm.Query().OfKind(kind).OnAvailable(ghost => calls++);

            // Assert
            Assert.That(calls, Is.EqualTo(1));

            // Act
            source.Publish("2", new Variant("two"));
            Realm.Update();

            // Assert
            Assert.That(calls, Is.EqualTo(2));

            // Act
            Realm.Update();

            // Assert
            Assert.That(calls, Is.EqualTo(2));

            // Clean up
            subscription.Dispose();
        }

        /// <summary>
        /// Query filters narrow a shared population by name, kind, anchor and root capability without altering the original
        /// query.
        /// </summary>
        [Test]
        public void Query_CombinesNameKindAndPartFilters()
        {
            // Arrange
            Kind kind = new Kind("vehicles.car");
            TestSource source = new TestSource(kind);
            TestSource otherKind = new TestSource(new Kind("vehicles.aircraft"));
            TestSource otherAnchor = new TestSource(kind);
            Realm.GetOrCreateAnchor("simulation", source, otherKind);
            Realm.GetOrCreateAnchor("other", otherAnchor);
            TestGhost expected = source.PublishNamed("small", "Small Car", Variant.None);
            source.PublishNamed("large", "Large Car", Variant.None);
            source.PublishNamed("boat", "Boat", Variant.None);
            otherKind.PublishNamed("plane", "Small Car", Variant.None);
            otherAnchor.PublishNamed("remote", "Small Car", Variant.None);
            expected.gameObject.AddComponent<ExtraPart>();
            Realm.Update();

            // Act
            Query named = Realm.Query("car");

            // Act and assert. Add filters to narrow the search. The earlier query must stay unchanged.
            Assert.That(named.Count, Is.EqualTo(4));
            Query ofKind = named.OfKind(kind);
            Assert.That(ofKind.Count, Is.EqualTo(3));
            Query inAnchor = ofKind.InAnchor("simulation");
            Assert.That(inAnchor.Count, Is.EqualTo(2));
            Assert.That(inAnchor.WithExactName("SMALL CAR").Single(), Is.SameAs(expected));
            Assert.That(inAnchor.With<IExtraPart>().Single(), Is.SameAs(expected));
            Assert.That(inAnchor.With<IExtraPart>().WithExactName("SMALL CAR").Single(), Is.SameAs(expected));
            Assert.That(named.Count, Is.EqualTo(4));
        }

        /// <summary>
        /// Root contract lookup and typed queries reflect components added and removed after publication.
        /// </summary>
        [Test]
        public void TryGet_ReflectsRootComponentChanges()
        {
            // Arrange
            Kind kind = new Kind("vehicles.car");
            TestSource source = new TestSource(kind);
            Realm.GetOrCreateAnchor("simulation", source);
            TestGhost ghost = source.Publish("42", Variant.None);
            Realm.Update();
            Query query = Realm.Query().With<IExtraPart>();
            IExtraPart part;

            // Act and assert
            Assert.That(ghost.TryGet<IExtraPart>(out part), Is.False);
            Assert.That(part, Is.Null);
            Assert.That(query.Count, Is.Zero);

            // Act. Saved queries and direct lookup must see components added to or removed from the root.
            ExtraPart component = ghost.gameObject.AddComponent<ExtraPart>();

            // Act and assert
            Assert.That(ghost.TryGet<IExtraPart>(out part), Is.True);
            Assert.That(part, Is.SameAs(component));
            Assert.That(query.Count, Is.EqualTo(1));

            // Act
            UnityEngine.Object.DestroyImmediate(component);

            // Act and assert
            Assert.That(ghost.TryGet<IExtraPart>(out part), Is.False);
            Assert.That(part, Is.Null);
            Assert.That(query.Count, Is.Zero);
        }

        /// <summary>
        /// Scalar query results follow changing membership and report the full match count.
        /// </summary>
        [Test]
        public void Query_ScalarResultsFollowMembership()
        {
            // Arrange
            TestSource first = new TestSource(new Kind("vehicles.car"));
            TestSource second = new TestSource(new Kind("vehicles.aircraft"));
            Anchor anchor = Realm.GetOrCreateAnchor("simulation", first, second);
            TestGhost firstGhost = first.Publish("one", Variant.None);
            TestGhost secondGhost = second.Publish("two", Variant.None);
            Realm.Update();
            Query query = Realm.Query();

            // Act and assert
            Assert.That(query.Count, Is.EqualTo(2));
            IGhost firstMatch = query.FirstOrDefault();
            Assert.That(ReferenceEquals(firstMatch, firstGhost) || ReferenceEquals(firstMatch, secondGhost), Is.True);
            InvalidOperationException multiple = Assert.Throws<InvalidOperationException>(() => query.Single());
            Assert.That(multiple.Message, Is.EqualTo("Expected exactly one ghost, but found 2."));

            // Act. Use the same query as the number of matches changes from two to one to none.
            anchor.RemoveDetector(first);

            // Act and assert
            Assert.That(query.Count, Is.EqualTo(1));
            Assert.That(query.FirstOrDefault(), Is.SameAs(secondGhost));
            Assert.That(query.Single(), Is.SameAs(secondGhost));

            // Act
            anchor.RemoveDetector(second);

            // Act and assert
            Assert.That(query.Count, Is.Zero);
            Assert.That(query.FirstOrDefault(), Is.Null);
            InvalidOperationException empty = Assert.Throws<InvalidOperationException>(() => query.Single());
            Assert.That(empty.Message, Is.EqualTo("Expected exactly one ghost, but found 0."));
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
            TestGhost original = originalSource.Publish("original", Variant.None);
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

                // Act and assert
                Assert.That(other.Query(description).Single(), Is.SameAs(expected));
                Assert.That(description.Single(), Is.SameAs(original));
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

            // Assert
            Assert.That(root.gameObject.name, Is.EqualTo("42"));

            // Act and assert
            Assert.That(source.PublishNamed("42", "Car 42 updated", null), Is.SameAs(root));
            Realm.Update();

            // Assert
            Assert.That(root.gameObject.name, Is.EqualTo("42"));
            Assert.That(Realm.Query().WithVariant(new Variant("small-car")).Count, Is.EqualTo(1));
            Assert.That(Realm.Query().WithExactName("Car 42 updated").Count, Is.EqualTo(1));
        }
    }
}
