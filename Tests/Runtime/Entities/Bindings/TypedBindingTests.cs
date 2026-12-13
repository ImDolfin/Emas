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

        /// <summary>A shared packet is read once and preserves the independent timestamps of its channels.</summary>
        [Test]
        public void Bind_SharesOnePacketAcrossChannels()
        {
            // Arrange
            Probe detector = StartPacketBindings();
            Feed feed = new Feed();
            Presence presence = detector.Arrive("one", feed);
            Spatial spatial = presence.Root.GetRequired<Spatial>();
            BindingNumberTrait number = presence.Root.GetRequired<BindingNumberTrait>();

            // Act
            _realm.Update();

            // Assert
            Assert.That(feed.Reads, Is.EqualTo(1));
            Assert.That(spatial.Position, Is.EqualTo(feed.Current.Position));
            Assert.That(spatial.PositionTime, Is.EqualTo(feed.Current.PositionTime));
            Assert.That(number.Time, Is.EqualTo(feed.Current.NumberTime));
            Assert.That(number.Value, Is.EqualTo(feed.Current.Number));
        }

        /// <summary>Missing observations leave the channel untouched, while an explicit zero is a value.</summary>
        [Test]
        public void Bind_DistinguishesNoObservationFromZero()
        {
            // Arrange. Establish a value before testing the next two outcomes.
            Probe detector = StartPacketBindings();
            Feed feed = new Feed();
            Presence presence = detector.Arrive("one", feed);
            BindingNumberTrait number = presence.Root.GetRequired<BindingNumberTrait>();
            _realm.Update();

            // Act. Switch from an empty read to a supplied zero.
            feed.Status = ReadStatus.NoNewObservation;
            _realm.Update();
            int applicationsWithoutObservation = number.Applies;
            feed.Status = ReadStatus.Value;
            SetPacket(feed, 0);
            _realm.Update();

            // Assert
            Assert.That(applicationsWithoutObservation, Is.EqualTo(1));
            Assert.That(number.Applies, Is.EqualTo(2));
            Assert.That(number.HasValue, Is.True);
            Assert.That(number.Value, Is.Zero);
        }

        /// <summary>A packet used by a previous update can be collected once all its consumers are disabled.</summary>
        [Test]
        public void Bind_ReleasesThePreviousPacketWhenConsumersAreDisabled()
        {
            // Arrange
            Probe detector = StartPacketBindings();
            Feed feed = new Feed();
            Presence presence = detector.Arrive("one", feed);
            _realm.Update();
            WeakReference oldPacket = ReplacePacket(feed);

            // Act
            presence.Root.GetRequired<BindingPositionTrait>().enabled = false;
            presence.Root.GetRequired<BindingNumberTrait>().enabled = false;
            _realm.Update();
            CollectSourceGarbage();

            // Assert
            Assert.That(oldPacket.IsAlive, Is.False);
        }

        /// <summary>A missing channel can be cleared without making the root that owns the channel unavailable.</summary>
        [Test]
        public void Bind_ClearsOnlyTheMissingChannel()
        {
            // Arrange. Bind a packet with an optional number channel.
            _realm.RegisterPresenceInitializer<BindingGhost>(TestKind, (presence, root) =>
            {
                BindingNumberTrait number = root.GetRequired<BindingNumberTrait>();
                Reader<(int Value, Timestamp Time)> channel = presence.Read<Feed, Packet>(ReadFeed)
                    .SelectResult(value => value.HasNumber
                        ? ReadResult<(int Value, Timestamp Time)>.FromValue((value.Number, value.NumberTime))
                        : ReadResult<(int Value, Timestamp Time)>.Unavailable);
                presence.Bind(number, channel, MissingData.Clear, number.Clear);
            });
            Probe detector = new Probe();
            _realm.GetOrCreateAnchor("typed", detector);
            Feed feed = new Feed();
            Presence presence = detector.Arrive("one", feed);
            BindingNumberTrait numberTrait = presence.Root.GetRequired<BindingNumberTrait>();
            _realm.Update();

            // Act
            feed.Current = new Packet(2, false);
            _realm.Update();

            // Assert. Clearing invalidates the previous value without replaying or replacing it.
            Assert.That(presence.IsAvailable, Is.True);
            Assert.That(numberTrait.HasValue, Is.False);
            Assert.That(numberTrait.Clears, Is.EqualTo(1));
            Assert.That(numberTrait.Applies, Is.EqualTo(1));
            Assert.That(numberTrait.Value, Is.EqualTo(1));
        }

        /// <summary>A reader is already invalid when the root receives its unavailable callback.</summary>
        [Test]
        public void Read_InvalidatesTheReaderBeforeNotifyingTheRoot()
        {
            // Arrange
            Reader<Packet> reader = null;
            _realm.RegisterPresenceInitializer<BindingGhost>(TestKind, (presence, root) =>
            {
                reader = presence.Read<Feed, Packet>(ReadFeed);
                presence.Bind(root.GetRequired<BindingNumberTrait>(),
                    reader.Select(value => (Value: value.Number, Time: value.NumberTime)), MissingData.Unavailable);
            });
            Probe detector = new Probe();
            _realm.GetOrCreateAnchor("typed", detector);
            Feed feed = new Feed();
            BindingGhost ghost = (BindingGhost)detector.Arrive("one", feed).Root;
            _realm.Update();
            Exception error = null;
            ghost.Unavailable = () =>
            {
                try
                {
                    reader.Select(value => value);
                }
                catch (InvalidOperationException failure)
                {
                    error = failure;
                }
            };

            // Act
            feed.Status = ReadStatus.Unavailable;
            _realm.Update();

            // Assert
            Assert.That(error, Is.TypeOf<InvalidOperationException>());
        }

        /// <summary>Only a new publication rebinds an unavailable typed source on its retained root.</summary>
        [Test]
        public void Bind_RebindsUnavailableSourceOnPublication()
        {
            // Arrange. Read once and then mark the source unavailable.
            _realm.RegisterPresenceInitializer<BindingGhost>(TestKind, (presence, root) =>
                presence.Bind(root.GetRequired<BindingNumberTrait>(), presence.Read<Feed, Packet>(ReadFeed)
                    .Select(value => (Value: value.Number, Time: value.NumberTime)), MissingData.Unavailable));
            Probe detector = new Probe();
            _realm.GetOrCreateAnchor("typed", detector);
            Feed feed = new Feed();
            Presence presence = detector.Arrive("one", feed);
            Ghost root = presence.Root;
            BindingNumberTrait number = root.GetRequired<BindingNumberTrait>();
            _realm.Update();
            feed.Status = ReadStatus.Unavailable;
            _realm.Update();
            int readsAfterLoss = feed.Reads;

            // Act. Restore packet data before re-reporting the source.
            feed.Status = ReadStatus.Value;
            feed.Current = new Packet(4);
            _realm.Update();
            int readsBeforePublication = feed.Reads;
            bool availableBeforePublication = presence.IsAvailable;
            Presence republished = detector.Arrive("one", feed);
            _realm.Update();

            // Assert. Only publication resumes reads and availability on the same root.
            Assert.That(readsBeforePublication, Is.EqualTo(readsAfterLoss));
            Assert.That(availableBeforePublication, Is.False);
            Assert.That(republished, Is.SameAs(presence));
            Assert.That(republished.Root, Is.SameAs(root));
            Assert.That(republished.IsAvailable, Is.True);
            Assert.That(number.Value, Is.EqualTo(4));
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
            _realm.Update();

            // Assert. The last good number remains available after collection.
            Assert.That(source.IsAlive, Is.False);
            Assert.That(presence.Source, Is.Null);
            Assert.That(presence.IsAvailable, Is.True);
            Assert.That(number.Value, Is.EqualTo(1));
            Assert.That(number.Applies, Is.EqualTo(1));
        }

        /// <summary>
        /// A destroyed Unity source follows the configured missing-data policy.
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

                // Act. Destroy the SDK proxy and update the Realm.
                UnityEngine.Object.DestroyImmediate(sourceObject);
                _realm.Update();

                // Assert. The destroyed source makes the root unavailable without reporting an error.
                Assert.That(presence.Source, Is.Null);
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

            Feed brokenFeed = new Feed { Reading = () => throw new InvalidOperationException("typed mapper failed") };
            Presence broken = detector.Arrive("broken", brokenFeed);
            Feed healthyFeed = new Feed();
            Presence healthy = detector.Arrive("healthy", healthyFeed);

            // Act. Process the failures, then give the next update a working mapper.
            ExpectedErrors.Verify(_realm.Update, "typed reader requires", "typed mapper failed");
            brokenFeed.Reading = null;
            _realm.Update();

            // Assert. Only the failed sources become unavailable.
            Assert.That(wrongType.IsAvailable, Is.False);
            Assert.That(wrongType.LastError, Is.TypeOf<InvalidOperationException>());
            Assert.That(broken.IsAvailable, Is.False);
            Assert.That(broken.LastError.Message, Is.EqualTo("typed mapper failed"));
            Assert.That(healthy.IsAvailable, Is.True);

            Assert.That(brokenFeed.Reads, Is.EqualTo(1));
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
            Feed nextFeed = new Feed { Current = new Packet(8) };
            Presence duringReplacement = null;
            replacedFeed.Reading = () =>
            {
                duringReplacement = detector.Arrive("replaced", nextFeed);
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

            // Act. Run the source mutations during their original reads and then process the new bindings.
            _realm.Update();
            int reboundApplicationsBeforeRefresh = reboundNumber.Applies;
            int replacedApplicationsBeforeRefresh = replacedNumber.Applies;
            Exception staleError = replaced.LastError;
            _realm.Update();

            // Assert. Only the current bindings apply and the stale exception cannot replace the retained state.
            Assert.That(duringReplacement, Is.SameAs(replaced));
            Assert.That(reboundApplicationsBeforeRefresh, Is.Zero);
            Assert.That(replacedApplicationsBeforeRefresh, Is.EqualTo(1));
            Assert.That(staleError, Is.Null);
            Assert.That(removedNumber.Applies, Is.Zero);
            Assert.That(removed.IsRemoved, Is.True);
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
        public void Bind_RejectsSupersededReadersAfterDetectorReplacement()
        {
            // Arrange. Bind a source that replaces its detector during a read.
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
            BindingNumberTrait number = first.Root.GetRequired<BindingNumberTrait>();
            Feed nextFeed = new Feed { Current = new Packet(8) };
            Probe replacement = new Probe();
            Presence replaced = null;
            firstFeed.Reading = () =>
            {
                firstFeed.Status = ReadStatus.Unavailable;
                anchor.ReplaceDetector(detector, replacement);
                replaced = replacement.Arrive("one", nextFeed);
            };

            // Act. Replace the detector, try the old reader, and process the replacement's packet.
            _realm.Update();
            int staleApplications = number.Applies;
            InvalidOperationException staleReader = Assert.Throws<InvalidOperationException>(
                () => first.Bind(number, firstReader));
            _realm.Update();

            // Assert. The stale result does not affect the retained root.
            Assert.That(replaced, Is.SameAs(first));
            Assert.That(staleApplications, Is.Zero);
            Assert.That(staleReader, Is.Not.Null);
            Assert.That(first.IsAvailable, Is.True);
            Assert.That(number.Value, Is.EqualTo(8));
            Assert.That(first.LastError, Is.Null);
        }

        /// <summary>A typed reader belongs to the root that created it.</summary>
        [Test]
        public void Bind_RejectsAReaderCreatedByAnotherRoot()
        {
            // Arrange
            Probe detector = new Probe();
            _realm.GetOrCreateAnchor("typed", detector);
            Feed feed = new Feed();
            Presence first = detector.Arrive("first", feed);
            Presence other = detector.Arrive("other", feed);
            Reader<(int Value, Timestamp Time)> reader = first.Read<Feed, Packet>(ReadFeed)
                .Select(packet => (Value: packet.Number, Time: packet.NumberTime));
            BindingNumberTrait trait = other.Root.gameObject.AddComponent<BindingNumberTrait>();

            // Act and assert
            Assert.Throws<ArgumentException>(() => other.Bind(trait, reader));
        }

        /// <summary>Clearing a typed channel requires a callback that can clear the consumer's state.</summary>
        [Test]
        public void Bind_RequiresACallbackForClearPolicy()
        {
            // Arrange
            Probe detector = new Probe();
            _realm.GetOrCreateAnchor("typed", detector);
            Feed feed = new Feed();
            Presence presence = detector.Arrive("one", feed);
            Reader<(int Value, Timestamp Time)> reader = presence.Read<Feed, Packet>(ReadFeed)
                .Select(packet => (Value: packet.Number, Time: packet.NumberTime));
            BindingNumberTrait trait = presence.Root.gameObject.AddComponent<BindingNumberTrait>();

            // Act and assert
            Assert.Throws<ArgumentNullException>(() => presence.Bind(trait, reader, MissingData.Clear));
        }

        private Probe StartPacketBindings()
        {
            _realm.RegisterPresenceInitializer<BindingGhost>(TestKind, (presence, root) =>
            {
                Reader<Packet> packet = presence.Read<Feed, Packet>(ReadFeed);
                presence.Bind(root.GetRequired<BindingPositionTrait>(),
                    packet.Select(value => (Value: value.Position, Time: value.PositionTime)));
                presence.Bind(root.GetRequired<BindingNumberTrait>(),
                    packet.Select(value => (Value: value.Number, Time: value.NumberTime)));
            });
            Probe detector = new Probe();
            _realm.GetOrCreateAnchor("typed", detector);
            return detector;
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
