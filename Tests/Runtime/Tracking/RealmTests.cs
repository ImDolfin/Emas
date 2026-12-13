using System;
using NUnit.Framework;

namespace Emas.Tests
{
    /// <summary>Verifies realm queries and root metadata.</summary>
    public sealed class RealmTests : RealmTestFixture
    {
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
            Query ofKind = named.OfKind(kind);
            Query inAnchor = ofKind.InAnchor("simulation");
            Query exactName = inAnchor.WithExactName("SMALL CAR");
            Query withPart = inAnchor.With<IExtraPart>();

            // Assert
            Assert.That(named.Count, Is.EqualTo(4));
            Assert.That(ofKind.Count, Is.EqualTo(3));
            Assert.That(inAnchor.Count, Is.EqualTo(2));
            Assert.That(exactName.Single(), Is.SameAs(expected));
            Assert.That(withPart.Single(), Is.SameAs(expected));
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

            // Act. Use the same query as the number of matches changes from two to one to none.
            int multipleCount = query.Count;
            IGhost firstMatch = query.FirstOrDefault();
            Exception multiple = Assert.Catch(() => query.Single());
            anchor.RemoveDetector(first);
            IGhost single = query.Single();
            anchor.RemoveDetector(second);
            Exception empty = Assert.Catch(() => query.Single());

            // Assert
            Assert.That(multipleCount, Is.EqualTo(2));
            Assert.That(ReferenceEquals(firstMatch, firstGhost) || ReferenceEquals(firstMatch, secondGhost), Is.True);
            Assert.That(multiple, Is.TypeOf<InvalidOperationException>());
            Assert.That(multiple.Message, Is.EqualTo("Expected exactly one ghost, but found 2."));
            Assert.That(single, Is.SameAs(secondGhost));
            Assert.That(query.Count, Is.Zero);
            Assert.That(query.FirstOrDefault(), Is.Null);
            Assert.That(empty, Is.TypeOf<InvalidOperationException>());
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

                // Act
                Query rebound = other.Query(description);

                // Assert
                Assert.That(rebound.Single(), Is.SameAs(expected));
                Assert.That(description.Single(), Is.SameAs(original));
            }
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
            Assert.That(root.gameObject.name, Is.EqualTo("42"));
            Query updated = Realm.Query().WithVariant(new Variant("small-car")).WithExactName("Car 42 updated");
            Assert.That(updated.Single(), Is.SameAs(root));
        }
    }
}
