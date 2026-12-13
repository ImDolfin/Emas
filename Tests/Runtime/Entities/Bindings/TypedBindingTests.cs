using System;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Verifies typed weak-source mappings through authored root traits and public tracking APIs.</summary>
    public sealed class TypedBindingTests
    {
        private sealed class Packet
        {
            /// <summary>Gets the packet's Cartesian position.</summary>
            /// <value>The independently timed source position.</value>
            internal Double3 Position
            {
                get;
            }

            /// <summary>Gets the position channel timestamp.</summary>
            /// <value>The SDK sample time.</value>
            internal Timestamp PositionTime
            {
                get;
            }

            /// <summary>Gets the independent numeric channel.</summary>
            /// <value>The supplied number, including zero.</value>
            internal int Number
            {
                get;
            }

            /// <summary>Gets the numeric channel timestamp.</summary>
            /// <value>The independent SDK sample time.</value>
            internal Timestamp NumberTime
            {
                get;
            }

            /// <summary>Gets whether the numeric channel was supplied.</summary>
            /// <value>False when that channel should follow its missing-data policy.</value>
            internal bool HasNumber
            {
                get;
            }

            /// <summary>Creates immutable independent channel observations.</summary>
            /// <param name="number">The numeric observation.</param>
            /// <param name="hasNumber">Whether the numeric channel is present.</param>
            internal Packet(int number, bool hasNumber = true)
            {
                Position = new Double3(number, number + 1, number + 2);
                PositionTime = new Timestamp(10 + number, 100);
                Number = number;
                NumberTime = new Timestamp(20 + number, 200);
                HasNumber = hasNumber;
            }
        }

        private sealed class Feed
        {
            /// <summary>Stores the latest immutable packet.</summary>
            internal Packet Current = new Packet(1);

            /// <summary>Selects the result returned by the SDK mapping.</summary>
            internal ReadStatus Status = ReadStatus.Value;

            /// <summary>Counts SDK mapping calls.</summary>
            internal int Reads;

            /// <summary>Runs optional reentrant application work during the mapping.</summary>
            internal Action Reading;
        }

        private sealed class UnityFeed : MonoBehaviour
        {
            /// <summary>Stores the independent channel observations supplied by this Unity source.</summary>
            internal Packet Current = new Packet(3);
        }

        private sealed class Probe : PresenceDetector
        {
            /// <summary>Publishes one weak source for the test Kind.</summary>
            /// <param name="id">The stable entity identifier.</param>
            /// <param name="source">The application-owned source.</param>
            /// <returns>The stable integration handle.</returns>
            internal Presence Arrive(string id, object source)
            {
                return Detect(id, TestKind, source: source);
            }

            /// <summary>Removes the selected identity.</summary>
            /// <param name="id">The stable entity identifier.</param>
            internal void Lose(string id)
            {
                Disappear(TestKind, id);
            }
        }

        private static readonly Kind TestKind = new Kind("tests.typed-binding");
        private Realm _realm;

        /// <summary>Creates one isolated integration scope.</summary>
        [SetUp]
        public void SetUp()
        {
            _realm = new Realm();
            SpatialSetup.For(_realm).Timing.Playback = new SynchronousPlayback();
        }

        /// <summary>Releases tracked roots and their binding scopes.</summary>
        [TearDown]
        public void TearDown()
        {
            _realm.Dispose();
        }

        /// <summary>
        /// Two traits share one packet read, preserve independent timestamps, distinguish zero from no observation, and release
        /// unused cached packets.
        /// </summary>
        [Test]
        public void Bind_SharesPacketsAndPreservesExplicitObservationOutcomes()
        {
            // Arrange. Bind position and number channels to a shared packet reader.
            _realm.RegisterPresenceInitializer<BindingGhost>(TestKind, (presence, root) =>
            {
                Reader<Packet> packet = presence.Read<Feed, Packet>(ReadFeed);
                presence.Bind(
                    root.GetRequired<BindingPositionTrait>(),
                    packet.Select(value => (Value: value.Position, Time: value.PositionTime)));
                presence.Bind(
                    root.GetRequired<BindingNumberTrait>(),
                    packet.Select(value => (Value: value.Number, Time: value.NumberTime)));
            });
            Probe detector = new Probe();
            _realm.GetOrCreateAnchor("typed", detector);
            Feed feed = new Feed();
            Presence presence = detector.Arrive("one", feed);
            BindingPositionTrait position = presence.Root.GetRequired<BindingPositionTrait>();
            BindingNumberTrait number = presence.Root.GetRequired<BindingNumberTrait>();
            Spatial spatial = presence.Root.GetRequired<Spatial>();

            // Act. Consume the initial packet.
            _realm.Update();

            // Assert. One read supplies both channels and preserves their timestamps.
            Assert.That(feed.Reads, Is.EqualTo(1));
            Assert.That(spatial.Position, Is.EqualTo(feed.Current.Position));
            Assert.That(spatial.PositionTime, Is.EqualTo(feed.Current.PositionTime));
            Assert.That(number.Time, Is.EqualTo(feed.Current.NumberTime));
            Assert.That(number.Value, Is.EqualTo(1));

            // Act and assert. A missing observation does not reapply either channel.
            feed.Status = ReadStatus.NoNewObservation;
            _realm.Update();
            Assert.That(feed.Reads, Is.EqualTo(2));
            Assert.That(position.Applies, Is.EqualTo(1));
            Assert.That(number.Applies, Is.EqualTo(1));

            // Act and assert. A supplied zero is applied as an observation.
            feed.Status = ReadStatus.Value;
            SetPacket(feed, 0);
            _realm.Update();
            Assert.That(feed.Reads, Is.EqualTo(3));
            Assert.That(number.Value, Is.Zero);
            Assert.That(number.Applies, Is.EqualTo(2));
            Assert.That(number.HasValue, Is.True);

            // Act and assert. Even disabled consumers must release a packet cached during the preceding root read pass.
            WeakReference oldPacket = ReplacePacket(feed);
            position.enabled = false;
            number.enabled = false;
            _realm.Update();
            CollectSourceGarbage();
            Assert.That(oldPacket.IsAlive, Is.False);
            Assert.That(feed.Reads, Is.EqualTo(3));
        }

        /// <summary>
        /// Missing channels use explicit clear or retained-root unavailability policies, and only a new publication rebinds
        /// unavailable readers.
        /// </summary>
        [Test]
        public void Bind_ClearsChannelsAndRecoversUnavailableRootsOnPublication()
        {
            // Arrange. Bind channels with distinct missing-data policies.
            Reader<(int Value, Timestamp Time)> firstReader = null;
            int initializations = 0;
            _realm.RegisterPresenceInitializer<BindingGhost>(TestKind, (presence, root) =>
            {
                initializations++;
                Reader<Packet> packet = presence.Read<Feed, Packet>(ReadFeed);
                BindingNumberTrait number = root.GetRequired<BindingNumberTrait>();
                Reader<(int Value, Timestamp Time)> channel = packet.SelectResult(value => value.HasNumber
                    ? ReadResult<(int Value, Timestamp Time)>.FromValue((value.Number, value.NumberTime))
                    : ReadResult<(int Value, Timestamp Time)>.Unavailable);
                if (firstReader == null)
                {
                    firstReader = channel;
                }
                presence.Bind(number, channel, MissingData.Clear, number.Clear);
                presence.Bind(
                    root.GetRequired<BindingPositionTrait>(),
                    packet.Select(value => (Value: value.Position, Time: value.PositionTime)),
                    MissingData.Unavailable);
            });
            Probe detector = new Probe();
            _realm.GetOrCreateAnchor("typed", detector);
            Feed feed = new Feed();
            Presence presence = detector.Arrive("one", feed);
            BindingGhost root = (BindingGhost)presence.Root;
            BindingNumberTrait numberTrait = root.GetRequired<BindingNumberTrait>();
            _realm.Update();

            // Act. Publish a packet that explicitly clears the number channel.
            feed.Current = new Packet(2, false);
            _realm.Update();

            // Assert. The root remains available and clears only the missing channel.
            Assert.That(presence.IsAvailable, Is.True);
            Assert.That(numberTrait.HasValue, Is.False);
            Assert.That(numberTrait.Clears, Is.EqualTo(1));
            Assert.That(numberTrait.Applies, Is.EqualTo(1));
            Assert.That(numberTrait.Value, Is.EqualTo(1));

            // Act and assert. An unavailable result invalidates the old reader.
            root.Unavailable = () => Assert.Throws<InvalidOperationException>(() => firstReader.Select(value => value));
            feed.Status = ReadStatus.Unavailable;
            _realm.Update();
            Assert.That(root.Stage, Is.EqualTo(GhostStage.Unavailable));
            Assert.That(presence.LastError, Is.Null);
            Assert.That(root.LastError, Is.Null);
            int missingReads = feed.Reads;

            // Act and assert. A data change alone does not reopen the unavailable reader.
            feed.Status = ReadStatus.Value;
            feed.Current = new Packet(4);
            _realm.Update();
            Assert.That(feed.Reads, Is.EqualTo(missingReads));
            Assert.That(presence.IsAvailable, Is.False);

            // Act and assert. A fresh detector report rebinds the retained root.
            Assert.That(detector.Arrive("one", feed), Is.SameAs(presence));
            Assert.That(presence.Root, Is.SameAs(root));
            Assert.That(initializations, Is.EqualTo(2));
            Assert.Throws<InvalidOperationException>(() => presence.Bind(numberTrait, firstReader));
            _realm.Update();
            Assert.That(presence.IsAvailable, Is.True);
            Assert.That(numberTrait.Value, Is.EqualTo(4));
            Assert.That(numberTrait.HasValue, Is.True);
            root.Unavailable = null;
        }

        /// <summary>
        /// Default retention distinguishes a collected SDK source from a valid zero without retaining the SDK object through
        /// reader delegates.
        /// </summary>
        [Test]
        public void Read_UsesWeakSourcesAndRetainsLastDataWhenCollected()
        {
            // Arrange. Publish a temporary source without retaining a strong reference.
            _realm.RegisterPresenceInitializer<BindingGhost>(TestKind, (presence, root) =>
            {
                presence.Bind(root.GetRequired<BindingNumberTrait>(), presence.Read<Feed, Packet>(ReadFeed)
                    .Select(packet => (Value: packet.Number, Time: packet.NumberTime)));
            });
            Probe detector = new Probe();
            _realm.GetOrCreateAnchor("typed", detector);
            WeakReference source = PublishTemporaryFeed(detector);
            Assert.That(_realm.TryGetPresence(new Key("typed", TestKind, "temporary"), out Presence presence), Is.True);
            BindingNumberTrait number = presence.Root.GetRequired<BindingNumberTrait>();

            // Act. Collect the source and let the next update observe its loss.
            CollectSourceGarbage();
            Assert.That(source.IsAlive, Is.False);
            Assert.That(presence.Source, Is.Null);
            _realm.Update();

            // Assert. The last good number remains available after collection.
            Assert.That(presence.IsAvailable, Is.True);
            Assert.That(number.Value, Is.EqualTo(1));
            Assert.That(number.Applies, Is.EqualTo(1));
        }

        /// <summary>
        /// A destroyed Unity source follows the missing policy while typed clear configuration requires an explicit callback.
        /// </summary>
        [Test]
        public void Read_TreatsDestroyedUnitySourcesAsUnavailable()
        {
            // Arrange. Bind a number from a Unity object that can be destroyed externally.
            _realm.RegisterPresenceInitializer<BindingGhost>(TestKind, (presence, root) =>
            {
                Reader<(int Value, Timestamp Time)> number = presence.Read<UnityFeed, Packet>(
                    (source, key) => ReadResult<Packet>.FromValue(source.Current))
                    .Select(packet => (Value: packet.Number, Time: packet.NumberTime));
                Assert.Throws<ArgumentNullException>(
                    () => presence.Bind(root.GetRequired<BindingNumberTrait>(), number, MissingData.Clear));
                presence.Bind(root.GetRequired<BindingNumberTrait>(), number, MissingData.Unavailable);
            });
            Probe detector = new Probe();
            _realm.GetOrCreateAnchor("typed", detector);
            GameObject sourceObject = new GameObject("weak Unity feed");
            try
            {
                UnityFeed source = sourceObject.AddComponent<UnityFeed>();
                Presence presence = detector.Arrive("one", source);
                _realm.Update();
                Assert.That(presence.Root.GetRequired<BindingNumberTrait>().Value, Is.EqualTo(3));

                // Act. Destroy the SDK proxy and update the Realm.
                UnityEngine.Object.DestroyImmediate(sourceObject);
                Assert.That(presence.Source, Is.Null);
                _realm.Update();

                // Assert. The destroyed source makes the root unavailable without reporting an error.
                Assert.That(presence.IsAvailable, Is.False);
                Assert.That(presence.LastError, Is.Null);
                Assert.That(presence.Root.LastError, Is.Null);
            }
            finally
            {
                if (sourceObject != null)
                {
                    UnityEngine.Object.DestroyImmediate(sourceObject);
                }
            }
        }

        /// <summary>
        /// Wrong source types and mapper exceptions isolate the affected roots without automatically retrying failed callbacks.
        /// </summary>
        [Test]
        public void Read_IsolatesMappingFailuresWithoutAutomaticRetries()
        {
            // Arrange. Attach the typed reader and report a source of the wrong type.
            _realm.RegisterPresenceInitializer<BindingGhost>(TestKind, (presence, root) =>
            {
                presence.Bind(root.GetRequired<BindingNumberTrait>(), presence.Read<Feed, Packet>(ReadFeed)
                    .Select(packet => (Value: packet.Number, Time: packet.NumberTime)));
            });
            Probe detector = new Probe();
            _realm.GetOrCreateAnchor("typed", detector);
            object invalidSource = new object();
            Presence wrongType = detector.Arrive("wrong", invalidSource);

            // Act. Collect the rejected source error.
            ExpectedErrors.Verify(_realm.Update, "typed reader requires");

            // Arrange. Add a throwing reader and a healthy reader to the same detector.
            Feed brokenFeed = new Feed { Reading = () => throw new InvalidOperationException("typed mapper failed") };
            Presence broken = detector.Arrive("broken", brokenFeed);
            Feed healthyFeed = new Feed();
            Presence healthy = detector.Arrive("healthy", healthyFeed);

            // Act. Update both sources.
            ExpectedErrors.Verify(_realm.Update, "typed mapper failed");

            // Assert. Only the failed sources become unavailable.
            Assert.That(wrongType.IsAvailable, Is.False);
            Assert.That(wrongType.LastError, Is.TypeOf<InvalidOperationException>());
            Assert.That(broken.IsAvailable, Is.False);
            Assert.That(broken.LastError.Message, Is.EqualTo("typed mapper failed"));
            Assert.That(healthy.IsAvailable, Is.True);

            // Act and assert. The next update does not retry the failed mapping.
            brokenFeed.Reading = null;
            _realm.Update();
            Assert.That(brokenFeed.Reads, Is.EqualTo(1));
            Assert.That(broken.IsAvailable, Is.False);
            Assert.That(healthyFeed.Reads, Is.EqualTo(2));
            GC.KeepAlive(invalidSource);
        }

        /// <summary>Reentrant binding, source replacement and removal discard obsolete values and mapper failures.</summary>
        [Test]
        public void Bind_DropsResultsAfterReentrantRebindingAndRemoval()
        {
            // Arrange. Configure callbacks that replace, rebind, or remove a source during a read.
            _realm.RegisterPresenceInitializer<BindingGhost>(TestKind, (presence, root) =>
            {
                presence.Bind(root.GetRequired<BindingNumberTrait>(), presence.Read<Feed, Packet>(ReadFeed)
                    .Select(packet => (Value: packet.Number, Time: packet.NumberTime)), MissingData.Unavailable);
            });
            Probe detector = new Probe();
            _realm.GetOrCreateAnchor("typed", detector);
            Feed replacedFeed = new Feed();
            Presence replaced = detector.Arrive("replaced", replacedFeed);
            BindingNumberTrait replacedNumber = replaced.Root.GetRequired<BindingNumberTrait>();
            _realm.Update();
            Assert.That(replaced.IsAvailable, Is.True);
            Feed nextFeed = new Feed { Current = new Packet(8) };
            replacedFeed.Reading = () =>
            {
                Assert.That(detector.Arrive("replaced", nextFeed), Is.SameAs(replaced));
                throw new InvalidOperationException("superseded typed mapper failed");
            };
            Feed reboundFeed = new Feed();
            Presence rebound = detector.Arrive("rebound", reboundFeed);
            BindingNumberTrait reboundNumber = rebound.Root.GetRequired<BindingNumberTrait>();
            reboundFeed.Reading = () =>
            {
                reboundFeed.Reading = null;
                reboundNumber.Bind(() => (99, new Timestamp(99, 0)));
            };
            Feed removedFeed = new Feed();
            Presence removed = detector.Arrive("removed", removedFeed);
            BindingNumberTrait removedNumber = removed.Root.GetRequired<BindingNumberTrait>();
            removedFeed.Reading = () => detector.Lose("removed");

            // Act. Run the source mutations while their original reads are in flight.
            _realm.Update();

            // Assert. The results from the superseded reads are discarded.
            Assert.That(reboundNumber.Applies, Is.Zero);
            Assert.That(rebound.IsAvailable, Is.True);
            Assert.That(replacedNumber.Applies, Is.EqualTo(1));
            Assert.That(replaced.IsAvailable, Is.True);
            Assert.That(replaced.LastError, Is.Null);
            Assert.That(replaced.Root.LastError, Is.Null);
            Assert.That(removedNumber.Applies, Is.Zero);
            Assert.That(removed.IsRemoved, Is.True);

            // Act and assert. The next update reads the new bindings and leaves removed sources untouched.
            _realm.Update();
            Assert.That(reboundNumber.Value, Is.EqualTo(99));
            Assert.That(reboundNumber.Applies, Is.EqualTo(1));
            Assert.That(replaced.Source, Is.SameAs(nextFeed));
            Assert.That(replacedNumber.Value, Is.EqualTo(8));
            Assert.That(replacedNumber.Applies, Is.EqualTo(2));
            Assert.That(replaced.LastError, Is.Null);
            GC.KeepAlive(replacedFeed);
            GC.KeepAlive(reboundFeed);
            GC.KeepAlive(removedFeed);
        }

        /// <summary>
        /// Source handover invalidates old readers and prevents an old missing result from affecting the replacement source.
        /// </summary>
        [Test]
        public void Bind_RejectsOtherRootsAndSupersededSourceGenerations()
        {
            // Arrange. Bind two roots and prepare a replacement for the first detector.
            Reader<(int Value, Timestamp Time)> firstReader = null;
            _realm.RegisterPresenceInitializer<BindingGhost>(TestKind, (presence, root) =>
            {
                Reader<(int Value, Timestamp Time)> reader = presence.Read<Feed, Packet>(ReadFeed)
                    .Select(packet => (Value: packet.Number, Time: packet.NumberTime));
                if (firstReader == null)
                {
                    firstReader = reader;
                }
                presence.Bind(root.GetRequired<BindingNumberTrait>(), reader, MissingData.Unavailable);
            });
            Probe detector = new Probe();
            Anchor anchor = _realm.GetOrCreateAnchor("typed", detector);
            Feed firstFeed = new Feed();
            Presence first = detector.Arrive("one", firstFeed);
            Feed otherFeed = new Feed();
            Presence other = detector.Arrive("other", otherFeed);

            // Act and assert. A reader cannot be attached to a different root.
            Assert.Throws<ArgumentException>(() => other.Bind(other.Root.GetRequired<BindingNumberTrait>(), firstReader));
            BindingNumberTrait number = first.Root.GetRequired<BindingNumberTrait>();
            Feed nextFeed = new Feed { Current = new Packet(8) };
            Probe replacement = new Probe();
            firstFeed.Reading = () =>
            {
                firstFeed.Status = ReadStatus.Unavailable;
                anchor.ReplaceDetector(detector, replacement);
                Assert.That(replacement.Arrive("one", nextFeed), Is.SameAs(first));
            };

            // Act. Replace the detector while its original reader runs.
            _realm.Update();

            // Assert. The stale result does not affect the retained root.
            Assert.That(first.Root.GetRequired<BindingNumberTrait>(), Is.SameAs(number));
            Assert.That(number.Applies, Is.Zero);
            Assert.That(first.LastError, Is.Null);
            Assert.Throws<InvalidOperationException>(() => first.Bind(number, firstReader));

            // Act and assert. The next update reads the replacement source.
            _realm.Update();
            Assert.That(first.IsAvailable, Is.True);
            Assert.That(number.Value, Is.EqualTo(8));
            Assert.That(first.LastError, Is.Null);
        }

        private static ReadResult<Packet> ReadFeed(Feed source, Key key)
        {
            source.Reads++;
            source.Reading?.Invoke();
            if (source.Status == ReadStatus.NoNewObservation)
            {
                return ReadResult<Packet>.NoNewObservation;
            }

            return source.Status == ReadStatus.Unavailable
                ? ReadResult<Packet>.Unavailable : ReadResult<Packet>.FromValue(source.Current);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static WeakReference PublishTemporaryFeed(Probe detector)
        {
            Feed source = new Feed();
            detector.Arrive("temporary", source);
            detector.Realm.Update();
            GC.KeepAlive(source);
            return new WeakReference(source);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void SetPacket(Feed source, int number)
        {
            source.Current = new Packet(number);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static WeakReference ReplacePacket(Feed source)
        {
            WeakReference previous = new WeakReference(source.Current);
            source.Current = new Packet(5);
            return previous;
        }

        private static void CollectSourceGarbage()
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
    }
}
