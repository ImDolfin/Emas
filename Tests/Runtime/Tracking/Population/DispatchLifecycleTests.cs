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
            int callsAfterFirstUpdate = calls;
            TestRealm.Update();

            // Assert
            Assert.That(new[] { callsAfterFirstUpdate, calls }, Is.EqualTo(new[] { 1, 2 }));
        }

        /// <summary>
        /// Bursts from multiple detectors share the documented per-update budget and preserve enqueue order.
        /// A nested command waits behind the existing tail.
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
            expected.Insert(256, -1);

            // Act
            TestRealm.Update();
            executed.Add(-1);

            // Work added by a running callback follows the work already waiting in the queue.
            TestRealm.Update();

            // Assert
            Assert.That(executed, Is.EqualTo(expected));
        }

        /// <summary>A full dispatch batch does not starve ordinary detector updates.</summary>
        [Test]
        public void Dispatch_BurstAllowsDetectorUpdates()
        {
            ProbeSource first = new ProbeSource();
            ProbeSource second = new ProbeSource();
            TestRealm.GetOrCreateAnchor("anchor", first, second);
            for (int index = 0; index < 260; index++)
            {
                first.Queue(() => { });
            }

            TestRealm.Update();
            TestRealm.Update();

            Assert.That(new[] { first.UpdateCount, second.UpdateCount }, Is.EqualTo(new[] { 2, 2 }));
        }

        /// <summary>
        /// Disposing the realm from a dispatched action abandons the rest of that batch before detectors update.
        /// </summary>
        [Test]
        public void Dispatch_DisposalAbandonsRemainingBatch()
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
        }

        /// <summary>Disposing the realm during dispatch stops the detector before its first update.</summary>
        [Test]
        public void Dispatch_DisposalSkipsDetectorUpdate()
        {
            ProbeSource source = new ProbeSource();
            TestRealm.GetOrCreateAnchor("anchor", source);
            source.Queue(TestRealm.Dispose);

            TestRealm.Update();

            Assert.That(source.UpdateCount, Is.Zero);
        }

        /// <summary>Disposing the realm during dispatch detaches the detector.</summary>
        [Test]
        public void Dispatch_DisposalDetachesDetector()
        {
            ProbeSource source = new ProbeSource();
            TestRealm.GetOrCreateAnchor("anchor", source);
            source.Queue(TestRealm.Dispose);

            TestRealm.Update();

            Assert.That(source.IsAttached, Is.False);
        }

        /// <summary>Disposing the realm during dispatch stops the detector once.</summary>
        [Test]
        public void Dispatch_DisposalStopsDetectorOnce()
        {
            ProbeSource source = new ProbeSource();
            TestRealm.GetOrCreateAnchor("anchor", source);
            source.Queue(TestRealm.Dispose);

            TestRealm.Update();

            Assert.That(source.StopCount, Is.EqualTo(1));
        }

        /// <summary>Failed dispatch removes its partial publication from lookup immediately.</summary>
        [Test]
        public void DispatchFailure_RemovesPartialPublicationFromLookup()
        {
            ProbeGhost ghost = DispatchFailedPublication(out _);

            bool tracked = TestRealm.TryGetGhost(ghost.Key, out _);

            Assert.That(tracked, Is.False);
        }

        /// <summary>Failed dispatch hides its partially published root immediately.</summary>
        [Test]
        public void DispatchFailure_HidesPartiallyPublishedRoot()
        {
            ProbeGhost ghost = DispatchFailedPublication(out _);

            Assert.That(ghost.gameObject.activeSelf, Is.False);
        }

        /// <summary>Failed dispatch stops its detector once.</summary>
        [Test]
        public void DispatchFailure_StopsDetectorOnce()
        {
            DispatchFailedPublication(out ProbeSource source);

            Assert.That(source.StopCount, Is.EqualTo(1));
        }

        /// <summary>
        /// Failed dispatch destroys its partially published root at the end of the frame.
        /// </summary>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator DispatchFailure_DestroysPartiallyPublishedRoot()
        {
            ProbeGhost ghost = DispatchFailedPublication(out _);
            GameObject root = ghost.gameObject;

            yield return null;

            Assert.That(root == null, Is.True);
        }

        private ProbeGhost DispatchFailedPublication(out ProbeSource source)
        {
            ProbeSource detector = new ProbeSource();
            TestRealm.GetOrCreateAnchor("anchor", detector);
            ProbeGhost ghost = null;
            detector.Queue(() =>
            {
                ghost = detector.Publish("car");
                throw new InvalidOperationException("dispatch failure");
            });

            ExpectedErrors.Verify(TestRealm.Update, "dispatch failure");
            source = detector;
            return ghost;
        }
    }
}
