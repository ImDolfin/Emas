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

        /// <summary>Two channels consume one SDK packet from a single read.</summary>
        [Test]
        public void Bind_SharesOnePacketAcrossChannels()
        {
            // Arrange
            Probe detector = StartPacketBindings();
            Feed feed = new Feed();
            detector.Arrive("one", feed);

            // Act
            _realm.Update();

            // Assert
            Assert.That(feed.Reads, Is.EqualTo(1));
        }

        /// <summary>A position reading uses the position channel's own value and timestamp.</summary>
        [Test]
        public void Bind_PositionChannelKeepsItsOwnTimestamp()
        {
            // Arrange
            Probe detector = StartPacketBindings();
            Feed feed = new Feed();
            Spatial spatial = detector.Arrive("one", feed).Root.GetRequired<Spatial>();

            // Act
            _realm.Update();

            // Assert
            Assert.That((spatial.Position, spatial.PositionTime),
                Is.EqualTo((feed.Current.Position, (Timestamp?)feed.Current.PositionTime)));
        }

        /// <summary>A numeric reading uses the numeric channel's own value and timestamp.</summary>
        [Test]
        public void Bind_NumberChannelKeepsItsOwnTimestamp()
        {
            // Arrange
            Probe detector = StartPacketBindings();
            Feed feed = new Feed();
            BindingNumberTrait number = detector.Arrive("one", feed).Root.GetRequired<BindingNumberTrait>();

            // Act
            _realm.Update();

            // Assert
            Assert.That((number.Value, number.Time), Is.EqualTo((feed.Current.Number, feed.Current.NumberTime)));
        }

        /// <summary>An empty read does not apply the numeric channel again.</summary>
        [Test]
        public void Bind_NoNewObservationDoesNotReplayLastValue()
        {
            // Arrange
            Probe detector = StartPacketBindings();
            Feed feed = new Feed();
            BindingNumberTrait number = detector.Arrive("one", feed).Root.GetRequired<BindingNumberTrait>();
            _realm.Update();
            int previous = number.Applies;

            // Act
            feed.Status = ReadStatus.NoNewObservation;
            _realm.Update();

            // Assert
            Assert.That(number.Applies, Is.EqualTo(previous));
        }

        /// <summary>An explicitly supplied zero is applied after an earlier nonzero value.</summary>
        [Test]
        public void Bind_ExplicitZeroIsApplied()
        {
            // Arrange
            Probe detector = StartPacketBindings();
            Feed feed = new Feed();
            BindingNumberTrait number = detector.Arrive("one", feed).Root.GetRequired<BindingNumberTrait>();
            _realm.Update();

            // Act
            SetPacket(feed, 0);
            _realm.Update();

            // Assert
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

        /// <summary>A missing number invokes the clear policy for that channel.</summary>
        [Test]
        public void Bind_MissingChannelInvokesClear()
        {
            // Arrange
            Presence presence = ArrangeOptionalChannel(out Feed feed);
            BindingNumberTrait number = presence.Root.GetRequired<BindingNumberTrait>();

            // Act
            feed.Current = new Packet(2, false);
            _realm.Update();

            // Assert
            Assert.That(number.Clears, Is.EqualTo(1));
        }

        /// <summary>Clearing a missing channel leaves the root available.</summary>
        [Test]
        public void Bind_ClearingChannelKeepsRootAvailable()
        {
            // Arrange
            Presence presence = ArrangeOptionalChannel(out Feed feed);

            // Act
            feed.Current = new Packet(2, false);
            _realm.Update();

            // Assert
            Assert.That(presence.IsAvailable, Is.True);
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

        /// <summary>Replacing packet data alone does not reopen an unavailable typed source.</summary>
        [Test]
        public void Bind_DataChangeAloneDoesNotRebindUnavailableSource()
        {
            // Arrange
            ArrangeUnavailableFeed(out Feed feed, out _);
            int readsAfterLoss = feed.Reads;

            // Act
            feed.Status = ReadStatus.Value;
            feed.Current = new Packet(4);
            _realm.Update();

            // Assert
            Assert.That(feed.Reads, Is.EqualTo(readsAfterLoss));
        }

        /// <summary>Republishing an unavailable source restores packet delivery on its retained root.</summary>
        [Test]
        public void Bind_PublicationRebindsUnavailableSource()
        {
            // Arrange
            Probe detector = ArrangeUnavailableFeed(out Feed feed, out Presence presence);
            BindingNumberTrait number = presence.Root.GetRequired<BindingNumberTrait>();
            feed.Status = ReadStatus.Value;
            feed.Current = new Packet(4);

            // Act
            detector.Arrive("one", feed);
            _realm.Update();

            // Assert
            Assert.That(number.Value, Is.EqualTo(4));
        }

        /// <summary>The registered typed reader does not retain an application-owned source.</summary>
        [Test]
        public void Read_UsesWeakSources()
        {
            // Arrange
            ArrangeTemporaryFeed(out WeakReference source);

            // Act
            CollectSourceGarbage();
            _realm.Update();

            // Assert
            Assert.That(source.IsAlive, Is.False);
        }

        /// <summary>The default missing-data policy keeps the prior reading after the source is collected.</summary>
        [Test]
        public void Read_CollectedSourcePreservesLastData()
        {
            // Arrange
            Presence presence = ArrangeTemporaryFeed(out _);
            BindingNumberTrait number = presence.Root.GetRequired<BindingNumberTrait>();

            // Act
            CollectSourceGarbage();
            _realm.Update();

            // Assert
            Assert.That(number.Value, Is.EqualTo(1));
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
                Assert.That(presence.IsAvailable, Is.False);
            }
            finally
            {
                if (sourceObject != null)
                {
                    UnityEngine.Object.DestroyImmediate(sourceObject);
                }
            }
        }

        /// <summary>A source with the wrong runtime type reports a typed-reader error.</summary>
        [Test]
        public void Read_IncompatibleSourceReportsTypedReaderError()
        {
            // Arrange
            Probe detector = StartNumberBindings();
            object incompatible = new object();
            Presence presence = detector.Arrive("wrong", incompatible);

            // Act
            ExpectedErrors.Verify(_realm.Update, "typed reader requires");

            // Assert
            Assert.That(presence.LastError, Is.TypeOf<InvalidOperationException>());
            GC.KeepAlive(incompatible);
        }

        /// <summary>A mapping exception leaves the healthy sibling available.</summary>
        [Test]
        public void Read_MapperFailureDoesNotStopSibling()
        {
            // Arrange
            Probe detector = StartNumberBindings();
            Feed broken = new Feed { Reading = () => throw new InvalidOperationException("typed mapper failed") };
            Feed healthy = new Feed();
            detector.Arrive("broken", broken);
            Presence sibling = detector.Arrive("healthy", healthy);

            // Act
            ExpectedErrors.Verify(_realm.Update, "typed mapper failed");

            // Assert
            Assert.That(sibling.IsAvailable, Is.True);
            GC.KeepAlive(healthy);
            GC.KeepAlive(broken);
        }

        /// <summary>A mapper fault suppresses automatic retries even if the mapper later becomes usable.</summary>
        [Test]
        public void Read_FaultedMapperIsNotAutomaticallyRetried()
        {
            // Arrange
            Probe detector = StartNumberBindings();
            Feed broken = new Feed { Reading = () => throw new InvalidOperationException("typed mapper failed") };
            detector.Arrive("broken", broken);
            ExpectedErrors.Verify(_realm.Update, "typed mapper failed");
            int reads = broken.Reads;
            broken.Reading = null;

            // Act
            _realm.Update();

            // Assert
            Assert.That(broken.Reads, Is.EqualTo(reads));
        }

        /// <summary>Rebinding during a read discards the value from the superseded binding.</summary>
        [Test]
        public void Bind_RebindingInsideReadDiscardsObsoleteValue()
        {
            // Arrange
            Probe detector = StartNumberBindings(MissingData.Unavailable);
            Feed feed = new Feed();
            BindingNumberTrait number = detector.Arrive("rebound", feed).Root.GetRequired<BindingNumberTrait>();
            RebindOnRead(feed, number);

            // Act
            _realm.Update();

            // Assert
            Assert.That(number.Applies, Is.Zero);
            GC.KeepAlive(feed);
        }

        /// <summary>A binding installed reentrantly starts delivering its own values on the next update.</summary>
        [Test]
        public void Bind_ReentrantBindingAppliesOnNextUpdate()
        {
            // Arrange
            Probe detector = StartNumberBindings(MissingData.Unavailable);
            Feed feed = new Feed();
            BindingNumberTrait number = detector.Arrive("rebound", feed).Root.GetRequired<BindingNumberTrait>();
            RebindOnRead(feed, number);
            _realm.Update();

            // Act
            _realm.Update();

            // Assert
            Assert.That(number.Value, Is.EqualTo(99));
            GC.KeepAlive(feed);
        }

        /// <summary>Removing a source during its read discards the pending value.</summary>
        [Test]
        public void Bind_RemovalInsideReadDiscardsObsoleteValue()
        {
            // Arrange
            Probe detector = StartNumberBindings(MissingData.Unavailable);
            Feed feed = new Feed();
            BindingNumberTrait number = detector.Arrive("removed", feed).Root.GetRequired<BindingNumberTrait>();
            feed.Reading = () => detector.Lose("removed");

            // Act
            _realm.Update();

            // Assert
            Assert.That(number.Applies, Is.Zero);
            GC.KeepAlive(feed);
        }

        /// <summary>A mapper exception from a replaced source does not fault the replacement.</summary>
        [Test]
        public void Bind_SourceReplacementInsideReadDiscardsObsoleteException()
        {
            // Arrange
            Presence presence = ArrangeReentrantSourceReplacement(out Feed previous, out Feed next);

            // Act
            _realm.Update();

            // Assert
            Assert.That(presence.LastError, Is.Null);
            GC.KeepAlive(previous);
            GC.KeepAlive(next);
        }

        /// <summary>A replacement source supplies its own packet after a reentrant handover.</summary>
        [Test]
        public void Bind_SourceReplacementInsideReadDeliversNextPacket()
        {
            // Arrange
            Presence presence = ArrangeReentrantSourceReplacement(out Feed previous, out Feed next);
            BindingNumberTrait number = presence.Root.GetRequired<BindingNumberTrait>();
            _realm.Update();

            // Act
            _realm.Update();

            // Assert
            Assert.That(number.Value, Is.EqualTo(8));
            GC.KeepAlive(previous);
            GC.KeepAlive(next);
        }

        /// <summary>A reader from the replaced detector cannot be rebound to the retained Presence.</summary>
        [Test]
        public void Bind_RejectsSupersededReadersAfterDetectorReplacement()
        {
            // Arrange
            Presence first = ArrangeReentrantDetectorReplacement(out Feed previous, out Feed next, out var reader);
            BindingNumberTrait number = first.Root.GetRequired<BindingNumberTrait>();
            _realm.Update();

            // Act
            TestDelegate bind = () => first.Bind(number, reader());

            // Assert
            Assert.That(bind, Throws.InvalidOperationException);
            GC.KeepAlive(previous);
            GC.KeepAlive(next);
        }

        /// <summary>An old missing result does not make the source that replaced its detector unavailable.</summary>
        [Test]
        public void Bind_DetectorReplacementDiscardsStaleMissingResult()
        {
            // Arrange
            Presence first = ArrangeReentrantDetectorReplacement(out Feed previous, out Feed next, out _);

            // Act
            _realm.Update();
            _realm.Update();

            // Assert
            Assert.That(first.IsAvailable, Is.True);
            GC.KeepAlive(previous);
            GC.KeepAlive(next);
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

        private Presence ArrangeOptionalChannel(out Feed feed)
        {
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
            feed = new Feed();
            Presence result = detector.Arrive("one", feed);
            _realm.Update();
            return result;
        }

        private Probe StartNumberBindings(MissingData missing = MissingData.Retain)
        {
            _realm.RegisterPresenceInitializer<BindingGhost>(TestKind, (presence, root) =>
            {
                Reader<(int Value, Timestamp Time)> reader = presence.Read<Feed, Packet>(ReadFeed)
                    .Select(packet => (Value: packet.Number, Time: packet.NumberTime));
                presence.Bind(root.GetRequired<BindingNumberTrait>(), reader, missing);
            });
            Probe detector = new Probe();
            _realm.GetOrCreateAnchor("typed", detector);
            return detector;
        }

        private Probe ArrangeUnavailableFeed(out Feed feed, out Presence presence)
        {
            Probe detector = StartNumberBindings(MissingData.Unavailable);
            feed = new Feed();
            presence = detector.Arrive("one", feed);
            _realm.Update();
            feed.Status = ReadStatus.Unavailable;
            _realm.Update();
            return detector;
        }

        private Presence ArrangeTemporaryFeed(out WeakReference source)
        {
            Probe detector = StartNumberBindings();
            source = PublishTemporaryFeed(detector);
            if (!_realm.TryGetPresence(new Key("typed", TestKind, "temporary"), out Presence presence))
            {
                throw new InvalidOperationException("The arranged source did not publish its Presence.");
            }

            return presence;
        }

        private static void RebindOnRead(Feed feed, BindingNumberTrait number)
        {
            feed.Reading = () =>
            {
                feed.Reading = null;
                number.Bind(() => (99, new Timestamp(99, 0)));
            };
        }

        private Presence ArrangeReentrantSourceReplacement(out Feed previous, out Feed next)
        {
            Probe detector = StartNumberBindings(MissingData.Unavailable);
            previous = new Feed();
            next = new Feed { Current = new Packet(8) };
            Feed replacement = next;
            Presence presence = detector.Arrive("replaced", previous);
            _realm.Update();
            previous.Reading = () =>
            {
                detector.Arrive("replaced", replacement);
                throw new InvalidOperationException("superseded typed mapper failed");
            };
            return presence;
        }

        private Presence ArrangeReentrantDetectorReplacement(out Feed previous, out Feed next,
            out Func<Reader<(int Value, Timestamp Time)>> originalReader)
        {
            Reader<(int Value, Timestamp Time)> firstReader = null;
            _realm.RegisterPresenceInitializer<BindingGhost>(TestKind, (presence, root) =>
            {
                Reader<(int Value, Timestamp Time)> reader = presence.Read<Feed, Packet>(ReadFeed)
                    .Select(packet => (Value: packet.Number, Time: packet.NumberTime));
                firstReader = firstReader ?? reader;
                presence.Bind(root.GetRequired<BindingNumberTrait>(), reader, MissingData.Unavailable);
            });
            Probe detector = new Probe();
            Anchor anchor = _realm.GetOrCreateAnchor("typed", detector);
            Feed initial = new Feed();
            Feed replacement = new Feed { Current = new Packet(8) };
            Presence first = detector.Arrive("one", initial);
            Probe nextDetector = new Probe();
            initial.Reading = () =>
            {
                initial.Status = ReadStatus.Unavailable;
                anchor.ReplaceDetector(detector, nextDetector);
                nextDetector.Arrive("one", replacement);
            };
            previous = initial;
            next = replacement;
            originalReader = () => firstReader;
            return first;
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
