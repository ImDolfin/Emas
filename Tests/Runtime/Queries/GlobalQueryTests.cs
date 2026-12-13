using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace Emas.Tests
{
    /// <summary>
    /// Verifies live queries and subscriptions across every realm.
    /// </summary>
    public sealed class GlobalQueryTests
    {
        private sealed class ProbeSource : PresenceDetector
        {
            internal TestGhost Publish(string id)
            {
                return GetOrCreate<TestGhost>(id, TestKind);
            }

            internal void RemoveId(string id)
            {
                Disappear(TestKind, id);
            }
        }

        private sealed class TestGhost : Ghost
        {
        }

        private static readonly Kind TestKind = new Kind("tests.global-query");
        private readonly List<Realm> _realms = new List<Realm>();
        private readonly List<IDisposable> _subscriptions = new List<IDisposable>();

        /// <summary>
        /// Releases every test realm and global subscription.
        /// </summary>
        [TearDown]
        public void TearDown()
        {
            // Stop watching first so closing the Realms does not send more exit callbacks to the test.
            foreach (IDisposable subscription in _subscriptions)
            {
                subscription.Dispose();
            }

            _subscriptions.Clear();
            foreach (Realm realm in _realms)
            {
                realm.Dispose();
            }

            _realms.Clear();
        }

        /// <summary>
        /// Global queries include the default and isolated realms even when their entity keys collide.
        /// </summary>
        /// <param name="resolveParts">Whether to enumerate the typed query before selecting the ghosts.</param>
        [TestCase(false, TestName = "All_AggregatesEqualKeysAcrossRealms")]
        [TestCase(true, TestName = "Resolve_AggregatesEqualKeysAcrossRealms")]
        public void All_AggregatesMatchingGhostsAcrossRealms(bool resolveParts)
        {
            // Arrange
            TestGhost left = PublishSharedKey(Own(Realm.Default));
            TestGhost right = PublishSharedKey(Own(new Realm()));
            Query all = Query.All().OfKind(TestKind);

            // Act
            IGhost[] matches = Enumerate(all, resolveParts).ToArray();

            // Assert
            Assert.That(matches, Is.EquivalentTo(new IGhost[] { left, right }));
        }

        /// <summary>A realm can bind a global query description to its own population.</summary>
        [Test]
        public void Query_RebindsGlobalDescriptionToOneOwner()
        {
            Realm first = Own(Realm.Default);
            TestGhost left = PublishSharedKey(first);
            PublishSharedKey(Own(new Realm()));
            Query all = Query.All().OfKind(TestKind);

            IGhost[] matches = first.Query(all).ToArray();

            Assert.That(matches, Is.EqualTo(new IGhost[] { left }));
        }

        /// <summary>A captured global query excludes ghosts owned by a disposed realm.</summary>
        /// <param name="resolveParts">Whether to enumerate the typed query before selecting the ghosts.</param>
        [TestCase(false, TestName = "All_ExcludesDisposedRealm")]
        [TestCase(true, TestName = "Resolve_ExcludesDisposedRealm")]
        public void All_ExcludesDisposedPopulation(bool resolveParts)
        {
            Realm first = Own(Realm.Default);
            PublishSharedKey(first);
            TestGhost right = PublishSharedKey(Own(new Realm()));
            IEnumerable<IGhost> query = Enumerate(Query.All().OfKind(TestKind), resolveParts);

            first.Dispose();
            IGhost[] matches = query.ToArray();

            Assert.That(matches, Is.EqualTo(new IGhost[] { right }));
        }

        /// <summary>
        /// A global arrival subscription observes existing and future realms, then stops on disposal.
        /// </summary>
        [Test]
        public void OnAvailable_FollowsFutureRealmsAndCanBeDisposed()
        {
            // Arrange
            List<IGhost> arrivals = new List<IGhost>();
            Realm first = Own(new Realm());
            ProbeSource firstSource = new ProbeSource();
            first.GetOrCreateAnchor("first", firstSource);
            TestGhost firstGhost = firstSource.Publish("one");
            first.Update();

            // Act
            IDisposable subscription = Query.All().OfKind(TestKind).OnAvailable(arrivals.Add);
            _subscriptions.Add(subscription);

            // Create the second Realm after subscribing to check that it is discovered.
            Realm second = Own(new Realm());
            ProbeSource secondSource = new ProbeSource();
            second.GetOrCreateAnchor("second", secondSource);
            TestGhost secondGhost = secondSource.Publish("two");
            second.Update();

            subscription.Dispose();
            secondSource.Publish("three");
            second.Update();

            // Assert
            Assert.That(arrivals, Is.EqualTo(new IGhost[] { firstGhost, secondGhost }));
        }

        /// <summary>
        /// Duplicate keys remain independent in each realm, including on removal and realm disposal.
        /// </summary>
        [Test]
        public void ObserveWithRealm_SeparatesDuplicateKeysAndRealmDisposal()
        {
            // Arrange
            List<string> events = new List<string>();
            Realm first = Own(new Realm());
            Realm second = Own(new Realm());
            IDisposable subscription = Query.All().OfKind(TestKind).ObserveWithRealm(
                (realm, ghost) => events.Add("enter " + (realm == first ? "first" : "second")),
                (realm, key) => events.Add("leave " + (realm == first ? "first" : "second")));
            _subscriptions.Add(subscription);
            ProbeSource firstSource = new ProbeSource();
            ProbeSource secondSource = new ProbeSource();
            first.GetOrCreateAnchor("same", firstSource);
            second.GetOrCreateAnchor("same", secondSource);

            // Act
            firstSource.Publish("same");
            secondSource.Publish("same");
            first.Update();
            second.Update();

            // Remove and recreate one object, then close the other Realm to check which Realm each exit names.
            firstSource.RemoveId("same");
            first.Update();
            firstSource.Publish("same");
            first.Update();
            second.Dispose();
            subscription.Dispose();
            first.Dispose();

            // Assert
            Assert.That(events, Is.EqualTo(new[]
            {
                "enter first", "enter second", "leave first", "enter first", "leave second"
            }));

        }

        /// <summary>
        /// Key-only global observations deliver a departure when an owning realm is disposed.
        /// </summary>
        [Test]
        public void Observe_ReportsDeparturesAcrossRealmDisposal()
        {
            // Arrange
            Realm realm = Own(new Realm());
            ProbeSource source = new ProbeSource();
            realm.GetOrCreateAnchor("observed", source);
            List<string> events = new List<string>();
            IDisposable subscription = Query.All().OfKind(TestKind).Observe(
                ghost => events.Add("enter " + ghost.Key.EntityId),
                key => events.Add("leave " + key.EntityId));
            _subscriptions.Add(subscription);

            // Act
            source.Publish("one");
            realm.Update();
            realm.Dispose();

            // Assert
            Assert.That(events, Is.EqualTo(new[] { "enter one", "leave one" }));
        }

        /// <summary>
        /// An arrival callback may dispose its owner and still receive the paired departure.
        /// </summary>
        [Test]
        public void Callback_CanDisposeRealmWhileNotifying()
        {
            // Arrange
            Realm realm = Own(new Realm());
            ProbeSource source = new ProbeSource();
            realm.GetOrCreateAnchor("callback", source);
            List<string> events = new List<string>();
            IDisposable subscription = Query.All().OfKind(TestKind).ObserveWithRealm(
                (owner, ghost) =>
                {
                    // Close the Realm inside its first entry callback and check that the exit callback still follows.
                    events.Add("enter");
                    owner.Dispose();
                },
                (owner, key) => events.Add("leave"));
            _subscriptions.Add(subscription);

            // Act
            source.Publish("one");
            realm.Update();

            // Assert
            Assert.That(events, Is.EqualTo(new[] { "enter", "leave" }));
        }

        private static TestGhost PublishSharedKey(Realm realm)
        {
            ProbeSource source = new ProbeSource();
            realm.GetOrCreateAnchor("shared", source);
            TestGhost ghost = source.Publish("same");
            realm.Update();
            return ghost;
        }

        private static IEnumerable<IGhost> Enumerate(Query query, bool resolveParts)
        {
            return resolveParts ? query.Resolve<TestGhost>().Select(match => match.Ghost) : query;
        }

        private Realm Own(Realm realm)
        {
            _realms.Add(realm);
            return realm;
        }
    }
}
