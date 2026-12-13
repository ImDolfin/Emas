using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Tests
{
    /// <summary>Covers dispatch ordering, batching and cleanup when queued work fails.</summary>
    public sealed class DispatchLifecycleTests : LifecycleTestSetup
    {
        /// <summary>
        /// Nested dispatch is deferred and cannot starve source updates.
        /// </summary>
        [Test]
        public void Dispatch_RequeuedActionRunsNextUpdate()
        {
            // Arrange
            ProbeSource source = new ProbeSource();
            TestRealm.GetOrCreateAnchor("anchor", source);
            int calls = 0;
            Action repeat = null;
            repeat = () =>
            {
                calls++;
                source.Queue(repeat);
            };
            source.Queue(repeat);

            // Act
            TestRealm.Update();

            // Assert
            Assert.That(calls, Is.EqualTo(1));
            Assert.That(source.UpdateCount, Is.EqualTo(1));

            // Act. Work requeued by the callback runs in the next update.
            TestRealm.Update();

            // Assert
            Assert.That(calls, Is.EqualTo(2));
        }

        /// <summary>
        /// Bursts from multiple detectors share the documented per-update budget and preserve enqueue order.
        /// A nested command waits behind the existing tail while ordinary detector updates continue.
        /// </summary>
        [Test]
        public void Dispatch_BoundsSharedBatchAndPreservesOrderAcrossUpdates()
        {
            // Arrange
            ProbeSource first = new ProbeSource();
            ProbeSource second = new ProbeSource();
            TestRealm.GetOrCreateAnchor("anchor", first, second);
            List<int> expected = new List<int>();
            List<int> executed = new List<int>();
            // Mix work from two detectors. Keep the original queue order and the shared limit per update.
            for (int index = 0; index < 260; index++)
            {
                int value = index;
                expected.Add(value);
                ProbeSource source = value % 2 == 0 ? first : second;
                source.Queue(() =>
                {
                    executed.Add(value);
                    if (value == 0)
                    {
                        second.Queue(() => executed.Add(260));
                    }
                });
            }

            expected.Add(260);
            List<int> firstBatch = expected.GetRange(0, 256);

            // Act
            TestRealm.Update();

            // Assert
            Assert.That(executed, Is.EqualTo(firstBatch));
            Assert.That(first.UpdateCount, Is.EqualTo(1));
            Assert.That(second.UpdateCount, Is.EqualTo(1));

            // Act. Work added by a running callback goes after the work already waiting in the queue.
            TestRealm.Update();

            // Assert
            Assert.That(executed, Is.EqualTo(expected));
            Assert.That(first.UpdateCount, Is.EqualTo(2));
            Assert.That(second.UpdateCount, Is.EqualTo(2));
        }

        /// <summary>
        /// Disposing the realm from a dispatched action abandons the rest of that batch before detectors update.
        /// </summary>
        [Test]
        public void Dispatch_DisposalStopsRemainingBatchAndDetectorUpdates()
        {
            // Arrange
            ProbeSource source = new ProbeSource();
            TestRealm.GetOrCreateAnchor("anchor", source);
            bool ranAfterDisposal = false;
            source.Queue(TestRealm.Dispose);
            source.Queue(() => ranAfterDisposal = true);

            // Act
            TestRealm.Update();

            // Assert
            Assert.That(ranAfterDisposal, Is.False);
            Assert.That(source.IsAttached, Is.False);
            Assert.That(source.UpdateCount, Is.Zero);
            Assert.That(source.StopCount, Is.EqualTo(1));
        }

        /// <summary>
        /// Dispatched source failure removes and destroys its partially populated ghost.
        /// </summary>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator DispatchFailure_RemovesPartialPublication()
        {
            // Arrange
            ProbeSource source = new ProbeSource();
            TestRealm.GetOrCreateAnchor("anchor", source);
            ProbeGhost ghost = null;
            source.Queue(() =>
            {
                ghost = source.Publish("car");
                throw new InvalidOperationException("dispatch failure");
            });

            // Act and assert
            ExpectedErrors.Verify(TestRealm.Update, "dispatch failure");

            // Assert
            Assert.That(ghost.IsAvailable, Is.False);
            Assert.That(ghost.gameObject.activeSelf, Is.False);
            Assert.That(TestRealm.Query().Count, Is.EqualTo(0));
            Assert.That(source.StopCount, Is.EqualTo(1));
            IGhost found;
            Assert.That(TestRealm.TryGetGhost(ghost.Key, out found), Is.False);
            GameObject root = ghost.gameObject;

            // Act. Remove tracking first. Unity destroys the objects at the end of the frame.
            yield return null;

            // Assert
            Assert.That(root == null, Is.True);
            Assert.That(ghost == null, Is.True);
        }
    }
}
