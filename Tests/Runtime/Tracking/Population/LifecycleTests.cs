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
            // Arrange
            ProbeSource source = new ProbeSource();
            Anchor firstAnchor = TestRealm.GetOrCreateAnchor("first", source);
            ProbeGhost ghost = source.Publish("car");
            TestRealm.Update();

            // Act
            Assert.Throws<InvalidOperationException>(() => TestRealm.GetOrCreateAnchor("second", source));
            Anchor secondAnchor = TestRealm.GetOrCreateAnchor("second");
            Assert.Throws<InvalidOperationException>(() => secondAnchor.AddDetector(source));

            // Assert
            Assert.That(TestRealm.Query().Single(), Is.SameAs(ghost));
            Assert.That(ghost.transform.parent, Is.SameAs(firstAnchor.Transform));
        }

        /// <summary>
        /// Failed source batches on an existing anchor undo only this call's new attachments.
        /// </summary>
        [Test]
        public void GetOrCreateAnchor_RollsBackNewSourcesOnExistingAnchorFailure()
        {
            // Arrange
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

            // Act
            InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
                TestRealm.GetOrCreateAnchor("anchor", retained, added, alsoAdded, failing));

            // Assert. Roll back new attachments and restore the prepared root.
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
            // Arrange
            ProbeSource source = new ProbeSource();
            TestRealm.GetOrCreateAnchor("anchor", source);
            ProbeGhost ghost = source.Publish("car");
            TestRealm.Update();
            ManifestationBlueprint blueprint = CreateManifestationBlueprint();

            TestRealm.Dispose();

            // Act and assert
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
            // Arrange
            ProbeSource source = new ProbeSource();
            Anchor anchor = TestRealm.GetOrCreateAnchor("anchor", source);
            ProbeGhost prepared = TestRealm.Prepare<ProbeGhost>("anchor", Kind, "prepared");

            // Act
            anchor.Dispose();
            bool stillRegistered = TestRealm.TryGetGhost(prepared.Key, out IGhost _);
            Anchor next = TestRealm.GetOrCreateAnchor("anchor");
            ProbeGhost replacement = TestRealm.Prepare<ProbeGhost>("anchor", Kind, "prepared");

            // Assert
            Assert.That(prepared.Anchor, Is.Null);
            Assert.That(stillRegistered, Is.False);
            Assert.Throws<ObjectDisposedException>(() => anchor.AddDetector(new ProbeSource()));
            Assert.That(next, Is.Not.SameAs(anchor));
            Assert.That(replacement, Is.Not.SameAs(prepared));
        }

        /// <summary>
        /// A replacement failure removes its population and supports recovery with new ghost objects.
        /// </summary>
        [Test]
        public void FailedReplacement_RemovesPopulationAndCanRecover()
        {
            // Arrange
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
            ProbeSource recovery = new ProbeSource();

            // Act
            Assert.Throws<InvalidOperationException>(() => anchor.ReplaceDetector(source, failed));
            bool stillRegistered = TestRealm.TryGetGhost(ghost.Key, out IGhost _);
            bool failedDetectorAttached = failed.IsAttached;
            bool failedDetectorActive = failed.IsActive;

            anchor.ReplaceDetector(failed, recovery);
            ProbeGhost recovered = recovery.Publish("car");
            TestRealm.Update();

            // Assert
            Assert.That(stillRegistered, Is.False);
            Assert.That(failedDetectorAttached, Is.True);
            Assert.That(failedDetectorActive, Is.False);
            Assert.That(recovered, Is.Not.SameAs(ghost));
            Assert.That(recovered.Key, Is.EqualTo(ghost.Key));
            Assert.That(TestRealm.Query().Single(), Is.SameAs(recovered));
        }

        /// <summary>
        /// Replacement startup can reclaim retained identities across multiple dispatch batches.
        /// Later queued traffic does not keep unreported identities alive after startup finishes.
        /// </summary>
        [Test]
        public void Replacement_WaitsForStartupPublicationsBeforeRemovingUnreportedGhosts()
        {
            // Arrange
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

            int laterCalls = 0;
            Action laterTraffic = null;
            laterTraffic = () =>
            {
                laterCalls++;
                replacement.Queue(laterTraffic);
            };

            // Act
            anchor.ReplaceDetector(original, replacement);
            replacement.Queue(laterTraffic);

            // Keep both old roots while the startup reports are still queued.
            TestRealm.Update();
            ProbeGhost firstPublication = reclaimed;
            bool retainedBeforeStartupEnds = TestRealm.TryGetGhost(retained.Key, out IGhost _);
            bool abandonedBeforeStartupEnds = TestRealm.TryGetGhost(abandoned.Key, out IGhost _);
            int visibleBeforeStartupEnds = TestRealm.Query().Count;

            // Later traffic must not retain an unreported root after startup completes.
            TestRealm.Update();

            // Assert
            Assert.That(firstPublication, Is.Null);
            Assert.That(retainedBeforeStartupEnds, Is.True);
            Assert.That(abandonedBeforeStartupEnds, Is.True);
            Assert.That(visibleBeforeStartupEnds, Is.Zero);
            Assert.That(reclaimed, Is.SameAs(retained));
            Assert.That(TestRealm.Query().Single(), Is.SameAs(retained));
            Assert.That(TestRealm.TryGetGhost(abandoned.Key, out IGhost _), Is.False);
            Assert.That(laterCalls, Is.EqualTo(1));
        }

        /// <summary>
        /// Scene unload removes both published and prepared roots and permits identity reuse.
        /// </summary>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator SceneUnload_RemovesAnchorAndAllItsRecords()
        {
            // Arrange
            Scene scene = SceneManager.CreateScene("Emas lifecycle " + Guid.NewGuid().ToString("N"));
            GameObject frame = new GameObject("Scene frame");
            SceneManager.MoveGameObjectToScene(frame, scene);
            ProbeSource source = new ProbeSource();
            Anchor anchor = TestRealm.GetOrCreateAnchor("scene", frame.transform, source);
            ProbeGhost ghost = source.Publish("published");
            ProbeGhost prepared = TestRealm.Prepare<ProbeGhost>("scene", Kind, "prepared");
            TestRealm.Update();

            // Act
            yield return SceneManager.UnloadSceneAsync(scene);
            int visibleAfterUnload = TestRealm.Query().Count;
            Anchor next = TestRealm.GetOrCreateAnchor("scene");
            ProbeGhost nextPrepared = TestRealm.Prepare<ProbeGhost>("scene", Kind, "prepared");

            // Assert
            Assert.That(visibleAfterUnload, Is.Zero);
            Assert.That(ghost == null, Is.True);
            Assert.That(prepared == null, Is.True);
            Assert.That(source.StopCount, Is.EqualTo(1));

            Assert.That(next, Is.Not.SameAs(anchor));
            Assert.That(nextPrepared, Is.Not.Null);
        }
    }
}
