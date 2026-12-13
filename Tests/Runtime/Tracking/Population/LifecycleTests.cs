using System;
using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Emas.Tests
{
    /// <summary>Covers anchor attachment, detector replacement and population cleanup.</summary>
    public sealed class LifecycleTests : LifecycleTestSetup
    {
        /// <summary>
        /// Rejected attachment cannot remove the source's original population.
        /// </summary>
        [Test]
        public void Detector_CannotBeAttachedToTwoAnchors()
        {
            ProbeSource source = new ProbeSource();
            Anchor firstAnchor = TestRealm.GetOrCreateAnchor("first", source);
            ProbeGhost ghost = source.Publish("car");
            TestRealm.Update();

            // Both attachment entry points reject the already attached detector.
            Assert.Throws<InvalidOperationException>(() => TestRealm.GetOrCreateAnchor("second", source));
            Assert.That(TestRealm.Query().Single(), Is.SameAs(ghost));
            Assert.That(ghost.transform.parent, Is.SameAs(firstAnchor.Transform));
            Anchor secondAnchor = TestRealm.GetOrCreateAnchor("second");
            Assert.Throws<InvalidOperationException>(() => secondAnchor.AddDetector(source));
            Assert.That(TestRealm.Query().Single(), Is.SameAs(ghost));
        }

        /// <summary>
        /// Failed source batches on an existing anchor undo only this call's new attachments.
        /// </summary>
        [Test]
        public void GetOrCreateAnchor_RollsBackNewSourcesOnExistingAnchorFailure()
        {
            ProbeSource retained = new ProbeSource();
            Anchor anchor = TestRealm.GetOrCreateAnchor("anchor", retained);
            ProbeGhost kept = retained.Publish("kept");
            ProbeGhost prepared = TestRealm.Prepare<ProbeGhost>("anchor", Kind, "prepared");
            TestRealm.Update();

            // Use a prepared root and create new ones, then make a later detector fail during the same call.
            ProbeSource added = new ProbeSource();
            added.Starting = () =>
            {
                added.Publish("prepared");
                added.Publish("temporary");
            };
            ProbeSource alsoAdded = new ProbeSource();
            alsoAdded.Starting = () => alsoAdded.Publish("another");
            ProbeSource failing = new ProbeSource();
            failing.Starting = () =>
            {
                failing.Publish("failed");
                throw new InvalidOperationException("start failed");
            };

            InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
                TestRealm.GetOrCreateAnchor("anchor", retained, added, alsoAdded, failing));

            // Undo the new attachments. Keep the old detector and restore the prepared root.
            Assert.That(error.Message, Is.EqualTo("start failed"));
            Assert.That(anchor.Detectors, Is.EquivalentTo(new[] { retained }));
            Assert.That(retained.IsActive, Is.True);
            Assert.That(retained.StopCount, Is.Zero);
            Assert.That(added.IsAttached, Is.False);
            Assert.That(added.StopCount, Is.EqualTo(1));
            Assert.That(alsoAdded.IsAttached, Is.False);
            Assert.That(alsoAdded.StopCount, Is.EqualTo(1));
            Assert.That(failing.IsAttached, Is.False);
            Assert.That(failing.StopCount, Is.EqualTo(1));
            IGhost found;
            Assert.That(TestRealm.TryGetGhost(prepared.Key, out found), Is.True);
            Assert.That(found, Is.SameAs(prepared));
            Assert.That(prepared.IsAvailable, Is.False);
            Assert.That(TestRealm.Query().Single(), Is.SameAs(kept));
        }

        /// <summary>
        /// A disposed realm cannot create unmanaged scene objects or accept mutations.
        /// </summary>
        [Test]
        public void DisposedRealm_RejectsMutationsAndKeepsDisposeIdempotent()
        {
            ProbeSource source = new ProbeSource();
            TestRealm.GetOrCreateAnchor("anchor", source);
            ProbeGhost ghost = source.Publish("car");
            TestRealm.Update();
            ManifestationBlueprint blueprint = CreateManifestationBlueprint();

            TestRealm.Dispose();

            Assert.That(ghost.Anchor, Is.Null);
            Assert.Throws<ObjectDisposedException>(() => TestRealm.GetOrCreateAnchor("late"));
            Assert.Throws<ObjectDisposedException>(() => TestRealm.RegisterManifestationBlueprint(blueprint));
            Assert.Throws<ObjectDisposedException>(() => TestRealm.Prepare<ProbeGhost>("anchor", Kind, "late"));
            Assert.Throws<ObjectDisposedException>(() => TestRealm.Manifest(ghost));
            Assert.Throws<ObjectDisposedException>(() => TestRealm.Demanifest(ghost));
            Assert.Throws<ObjectDisposedException>(() => TestRealm.RemoveAnchor("anchor"));
            Assert.Throws<ObjectDisposedException>(() => TestRealm.Query().OnAvailable(value =>
            {
            }));
            Assert.DoesNotThrow(() => TestRealm.Dispose());
            Assert.DoesNotThrow(() => TestRealm.Update());
            Assert.That(TestRealm.Query().Count, Is.EqualTo(0));
        }

        /// <summary>
        /// Direct anchor disposal unregisters prepared records immediately and rejects mutations.
        /// </summary>
        [Test]
        public void DisposedAnchor_UnregistersBeforeDeferredDestruction()
        {
            ProbeSource source = new ProbeSource();
            Anchor anchor = TestRealm.GetOrCreateAnchor("anchor", source);
            ProbeGhost prepared = TestRealm.Prepare<ProbeGhost>("anchor", Kind, "prepared");

            anchor.Dispose();

            Assert.That(prepared.Anchor, Is.Null);
            IGhost found;
            Assert.That(TestRealm.TryGetGhost(prepared.Key, out found), Is.False);
            Assert.That(found, Is.Null);
            Assert.Throws<ObjectDisposedException>(() => anchor.AddDetector(new ProbeSource()));
            Assert.Throws<ObjectDisposedException>(() => anchor.RemoveDetector(source));
            Assert.Throws<ObjectDisposedException>(() => anchor.ReplaceDetector(source, new ProbeSource()));
            Anchor next = TestRealm.GetOrCreateAnchor("anchor");
            Assert.That(next, Is.Not.SameAs(anchor));
            Assert.That(TestRealm.Prepare<ProbeGhost>("anchor", Kind, "prepared"), Is.Not.SameAs(prepared));
        }

        /// <summary>
        /// A replacement failure removes its population and supports recovery with new ghost objects.
        /// </summary>
        [Test]
        public void FailedReplacement_RemovesPopulationAndCanRecover()
        {
            ProbeSource source = new ProbeSource();
            Anchor anchor = TestRealm.GetOrCreateAnchor("anchor", source);
            ProbeGhost ghost = source.Publish("car");
            TestRealm.Update();
            ProbeSource failed = new ProbeSource();
            failed.Starting = () =>
            {
                failed.Publish("car");
                throw new InvalidOperationException("replacement failed");
            };
            Assert.Throws<InvalidOperationException>(() => anchor.ReplaceDetector(source, failed));
            Assert.That(ghost.Anchor, Is.Null);
            Assert.That(ghost.IsAvailable, Is.False);
            Assert.That(ghost.gameObject.activeSelf, Is.False);
            Assert.That(TestRealm.Query().Count, Is.EqualTo(0));
            IGhost found;
            Assert.That(TestRealm.TryGetGhost(ghost.Key, out found), Is.False);
            Assert.That(found, Is.Null);
            Assert.That(failed.IsAttached, Is.True);
            Assert.That(failed.IsActive, Is.False);
            // A failed replacement stays attached until the application removes or replaces it.
            Anchor otherAnchor = TestRealm.GetOrCreateAnchor("other");
            Assert.Throws<InvalidOperationException>(() => otherAnchor.AddDetector(failed));
            ProbeSource recovery = new ProbeSource();
            anchor.ReplaceDetector(failed, recovery);
            ProbeGhost recovered = recovery.Publish("car");
            Assert.That(recovered, Is.Not.SameAs(ghost));
            Assert.That(recovered.Key, Is.EqualTo(ghost.Key));
            TestRealm.Update();
            Assert.That(TestRealm.Query().Single(), Is.SameAs(recovered));
        }

        /// <summary>
        /// Replacement startup can reclaim retained identities across multiple dispatch batches.
        /// Later queued traffic does not keep unreported identities alive after startup finishes.
        /// </summary>
        [Test]
        public void Replacement_WaitsForStartupPublicationsBeforeRemovingUnreportedGhosts()
        {
            ProbeSource original = new ProbeSource();
            Anchor anchor = TestRealm.GetOrCreateAnchor("anchor", original);
            ProbeGhost retained = original.Publish("retained");
            ProbeGhost abandoned = original.Publish("abandoned");
            TestRealm.Update();

            ProbeSource replacement = new ProbeSource();
            ProbeGhost reclaimed = null;
            replacement.Starting = () =>
            {
                // Queue enough work to delay finding the old root until a later update.
                for (int index = 0; index < 256; index++)
                {
                    replacement.Queue(() => { });
                }

                replacement.Queue(() => reclaimed = replacement.Publish("retained"));
            };
            anchor.ReplaceDetector(original, replacement);
            int laterCalls = 0;
            Action laterTraffic = null;
            laterTraffic = () =>
            {
                laterCalls++;
                replacement.Queue(laterTraffic);
            };
            replacement.Queue(laterTraffic);

            // Keep both old roots while their startup reports are still waiting in the queue.
            TestRealm.Update();

            Assert.That(reclaimed, Is.Null);
            Assert.That(TestRealm.TryGetGhost(retained.Key, out IGhost found), Is.True);
            Assert.That(found, Is.SameAs(retained));
            Assert.That(TestRealm.TryGetGhost(abandoned.Key, out found), Is.True);
            Assert.That(found, Is.SameAs(abandoned));
            Assert.That(retained.IsAvailable, Is.False);
            Assert.That(abandoned.IsAvailable, Is.False);
            Assert.That(TestRealm.Query().Count, Is.Zero);

            // After startup reports finish, later queued work must not keep missing roots alive.
            TestRealm.Update();

            Assert.That(reclaimed, Is.SameAs(retained));
            Assert.That(TestRealm.Query().Single(), Is.SameAs(retained));
            Assert.That(TestRealm.TryGetGhost(abandoned.Key, out found), Is.False);
            Assert.That(laterCalls, Is.EqualTo(1));

            TestRealm.Update();

            Assert.That(laterCalls, Is.EqualTo(2));
            Assert.That(TestRealm.Query().Single(), Is.SameAs(retained));
        }

        /// <summary>
        /// Scene unload removes both published and prepared roots and permits identity reuse.
        /// </summary>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator SceneUnload_RemovesAnchorAndAllItsRecords()
        {
            Scene scene = SceneManager.CreateScene("Emas lifecycle " + Guid.NewGuid().ToString("N"));
            GameObject frame = new GameObject("Scene frame");
            SceneManager.MoveGameObjectToScene(frame, scene);
            ProbeSource source = new ProbeSource();
            Anchor anchor = TestRealm.GetOrCreateAnchor("scene", frame.transform, source);
            ProbeGhost ghost = source.Publish("published");
            ProbeGhost prepared = TestRealm.Prepare<ProbeGhost>("scene", Kind, "prepared");
            TestRealm.Update();
            yield return SceneManager.UnloadSceneAsync(scene);
            Assert.That(TestRealm.Query().Count, Is.EqualTo(0));
            Assert.That(ghost == null, Is.True);
            Assert.That(prepared == null, Is.True);
            Assert.That(source.StopCount, Is.EqualTo(1));
            Anchor next = TestRealm.GetOrCreateAnchor("scene");
            Assert.That(next, Is.Not.SameAs(anchor));
            Assert.That(TestRealm.Prepare<ProbeGhost>("scene", Kind, "prepared"), Is.Not.Null);
        }
    }
}
