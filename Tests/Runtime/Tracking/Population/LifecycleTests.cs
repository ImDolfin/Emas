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
        /// <summary>An attached detector cannot be passed to another anchor creation.</summary>
        [Test]
        public void Detector_GetOrCreateAnchorRejectsAlreadyAttachedDetector()
        {
            ProbeSource source = new ProbeSource();
            TestRealm.GetOrCreateAnchor("first", source);

            Assert.Throws<InvalidOperationException>(() => TestRealm.GetOrCreateAnchor("second", source));
        }

        /// <summary>An attached detector cannot be added to a second existing anchor.</summary>
        [Test]
        public void Detector_AddDetectorRejectsAlreadyAttachedDetector()
        {
            ProbeSource source = new ProbeSource();
            TestRealm.GetOrCreateAnchor("first", source);
            Anchor second = TestRealm.GetOrCreateAnchor("second");

            Assert.Throws<InvalidOperationException>(() => second.AddDetector(source));
        }

        /// <summary>Rejected detector attachment preserves the original population.</summary>
        [Test]
        public void Detector_RejectedAttachmentPreservesOriginalPopulation()
        {
            ProbeSource source = new ProbeSource();
            TestRealm.GetOrCreateAnchor("first", source);
            ProbeGhost ghost = source.Publish("car");
            TestRealm.Update();

            TryAttachToSecondAnchor(source);

            Assert.That(TestRealm.Query().Single(), Is.SameAs(ghost));
        }

        /// <summary>Rejected detector attachment preserves the original root's parent transform.</summary>
        [Test]
        public void Detector_RejectedAttachmentPreservesRootParent()
        {
            ProbeSource source = new ProbeSource();
            Anchor first = TestRealm.GetOrCreateAnchor("first", source);
            ProbeGhost ghost = source.Publish("car");
            TestRealm.Update();

            TryAttachToSecondAnchor(source);

            Assert.That(ghost.transform.parent, Is.SameAs(first.Transform));
        }

        /// <summary>A failed detector batch rethrows the triggering startup exception.</summary>
        [Test]
        public void GetOrCreateAnchor_FailedBatchRethrowsStartupError()
        {
            ConfigureStartupBatch(out _, out _, out _, out _, out Anchor anchor, out ProbeSource[] sources);
            TestDelegate start = () => TestRealm.GetOrCreateAnchor(anchor.Id, sources);

            Assert.That(start, Throws.InvalidOperationException.With.Message.EqualTo("start failed"));
        }

        /// <summary>A failed detector batch keeps the previously attached detector.</summary>
        [Test]
        public void GetOrCreateAnchor_FailedBatchRetainsExistingDetector()
        {
            ConfigureStartupBatch(out ProbeSource retained, out _, out _, out _, out Anchor anchor, out ProbeSource[] sources);

            AttemptStartupBatch(anchor, sources);

            Assert.That(anchor.Detectors, Is.EqualTo(new[] { retained }));
        }

        /// <summary>A failed detector batch does not stop the previous attachment.</summary>
        [Test]
        public void GetOrCreateAnchor_FailedBatchKeepsExistingDetectorRunning()
        {
            ConfigureStartupBatch(out ProbeSource retained, out _, out _, out _, out Anchor anchor, out ProbeSource[] sources);

            AttemptStartupBatch(anchor, sources);

            Assert.That((retained.IsActive, retained.StopCount), Is.EqualTo((true, 0)));
        }

        /// <summary>A failed detector batch detaches all attempted attachments.</summary>
        [Test]
        public void GetOrCreateAnchor_FailedBatchDetachesNewDetectors()
        {
            ConfigureStartupBatch(
                out _, out _, out _, out ProbeSource[] additions, out Anchor anchor, out ProbeSource[] sources);

            AttemptStartupBatch(anchor, sources);

            Assert.That(Array.ConvertAll(additions, detector => detector.IsAttached), Is.All.False);
        }

        /// <summary>A failed detector batch stops all attempted attachments once.</summary>
        [Test]
        public void GetOrCreateAnchor_FailedBatchStopsNewDetectorsOnce()
        {
            ConfigureStartupBatch(
                out _, out _, out _, out ProbeSource[] additions, out Anchor anchor, out ProbeSource[] sources);

            AttemptStartupBatch(anchor, sources);

            Assert.That(Array.ConvertAll(additions, detector => detector.StopCount), Is.All.EqualTo(1));
        }

        /// <summary>A claimed prepared root remains addressable after batch rollback.</summary>
        [Test]
        public void GetOrCreateAnchor_FailedBatchRestoresPreparedRoot()
        {
            ConfigureStartupBatch(out _, out ProbeGhost prepared, out _, out _, out Anchor anchor, out ProbeSource[] sources);

            AttemptStartupBatch(anchor, sources);
            bool found = TestRealm.TryGetGhost(prepared.Key, out IGhost root);

            Assert.That((found, root), Is.EqualTo((true, (IGhost)prepared)));
        }

        /// <summary>A rolled-back prepared root remains unavailable.</summary>
        [Test]
        public void GetOrCreateAnchor_FailedBatchKeepsPreparedRootUnavailable()
        {
            ConfigureStartupBatch(out _, out ProbeGhost prepared, out _, out _, out Anchor anchor, out ProbeSource[] sources);

            AttemptStartupBatch(anchor, sources);

            Assert.That(prepared.IsAvailable, Is.False);
        }

        /// <summary>A failed detector batch drops only the attempted publications.</summary>
        [Test]
        public void GetOrCreateAnchor_FailedBatchPreservesExistingPopulation()
        {
            ConfigureStartupBatch(out _, out _, out ProbeGhost kept, out _, out Anchor anchor, out ProbeSource[] sources);

            AttemptStartupBatch(anchor, sources);

            Assert.That(TestRealm.Query().Single(), Is.SameAs(kept));
        }

        /// <summary>A disposed realm cannot create a new anchor.</summary>
        [Test]
        public void DisposedRealm_RejectsNewAnchor()
        {
            DisposeTrackedRealm(out _);

            Assert.Throws<ObjectDisposedException>(() => TestRealm.GetOrCreateAnchor("late"));
        }

        /// <summary>A disposed realm cannot register a blueprint.</summary>
        [Test]
        public void DisposedRealm_RejectsBlueprintRegistration()
        {
            ManifestationBlueprint blueprint = CreateManifestationBlueprint();
            DisposeTrackedRealm(out _);

            Assert.Throws<ObjectDisposedException>(() => TestRealm.RegisterManifestationBlueprint(blueprint));
        }

        /// <summary>A disposed realm cannot prepare another ghost.</summary>
        [Test]
        public void DisposedRealm_RejectsPreparation()
        {
            DisposeTrackedRealm(out _);

            Assert.Throws<ObjectDisposedException>(() => TestRealm.Prepare<ProbeGhost>("anchor", Kind, "late"));
        }

        /// <summary>A disposed realm cannot manifest a root.</summary>
        [Test]
        public void DisposedRealm_RejectsManifestation()
        {
            DisposeTrackedRealm(out ProbeGhost ghost);

            Assert.Throws<ObjectDisposedException>(() => TestRealm.Manifest(ghost));
        }

        /// <summary>A disposed realm cannot demanifest a root.</summary>
        [Test]
        public void DisposedRealm_RejectsDemanifestation()
        {
            DisposeTrackedRealm(out ProbeGhost ghost);

            Assert.Throws<ObjectDisposedException>(() => TestRealm.Demanifest(ghost));
        }

        /// <summary>A disposed realm rejects explicit anchor removal.</summary>
        [Test]
        public void DisposedRealm_RejectsAnchorRemoval()
        {
            DisposeTrackedRealm(out _);

            Assert.Throws<ObjectDisposedException>(() => TestRealm.RemoveAnchor("anchor"));
        }

        /// <summary>A disposed realm cannot accept a new query subscription.</summary>
        [Test]
        public void DisposedRealm_RejectsSubscription()
        {
            DisposeTrackedRealm(out _);

            Assert.Throws<ObjectDisposedException>(() => TestRealm.Query().OnAvailable(value => { }));
        }

        /// <summary>Disposing a realm again is safe.</summary>
        [Test]
        public void DisposedRealm_DisposeIsIdempotent()
        {
            DisposeTrackedRealm(out _);

            Assert.DoesNotThrow(TestRealm.Dispose);
        }

        /// <summary>Updating a disposed realm is safe.</summary>
        [Test]
        public void DisposedRealm_UpdateIsSafe()
        {
            DisposeTrackedRealm(out _);

            Assert.DoesNotThrow(TestRealm.Update);
        }

        /// <summary>A disposed realm has no query members.</summary>
        [Test]
        public void DisposedRealm_HasEmptyQuery()
        {
            DisposeTrackedRealm(out _);

            Assert.That(TestRealm.Query().Count, Is.Zero);
        }

        /// <summary>Disposing a realm clears the tracked root's owning anchor.</summary>
        [Test]
        public void DisposedRealm_ClearsGhostOwner()
        {
            DisposeTrackedRealm(out ProbeGhost ghost);

            Assert.That(ghost.Anchor, Is.Null);
        }

        /// <summary>Direct anchor disposal unregisters a prepared root before Unity destroys it.</summary>
        [Test]
        public void DisposedAnchor_UnregistersPreparedRootImmediately()
        {
            Anchor anchor = PrepareAnchor(out ProbeGhost prepared);

            anchor.Dispose();
            bool found = TestRealm.TryGetGhost(prepared.Key, out _);

            Assert.That(found, Is.False);
        }

        /// <summary>Direct anchor disposal clears the prepared root's owning anchor.</summary>
        [Test]
        public void DisposedAnchor_ClearsPreparedRootOwner()
        {
            Anchor anchor = PrepareAnchor(out ProbeGhost prepared);

            anchor.Dispose();

            Assert.That(prepared.Anchor, Is.Null);
        }

        /// <summary>A disposed anchor cannot accept a new detector.</summary>
        [Test]
        public void DisposedAnchor_RejectsDetectorAttachment()
        {
            Anchor anchor = PrepareAnchor(out _);
            anchor.Dispose();

            Assert.Throws<ObjectDisposedException>(() => anchor.AddDetector(new ProbeSource()));
        }

        /// <summary>Disposing an anchor frees its ID for a different anchor.</summary>
        [Test]
        public void DisposedAnchor_IdCanBeReused()
        {
            Anchor anchor = PrepareAnchor(out _);
            anchor.Dispose();

            Anchor next = TestRealm.GetOrCreateAnchor("anchor");

            Assert.That(next, Is.Not.SameAs(anchor));
        }

        /// <summary>Disposing an anchor frees its prepared entity key for reuse.</summary>
        [Test]
        public void DisposedAnchor_PreparedKeyCanBeReused()
        {
            Anchor anchor = PrepareAnchor(out ProbeGhost prepared);
            anchor.Dispose();
            TestRealm.GetOrCreateAnchor("anchor");

            ProbeGhost next = TestRealm.Prepare<ProbeGhost>("anchor", Kind, "prepared");

            Assert.That(next, Is.Not.SameAs(prepared));
        }

        /// <summary>A replacement failure removes the old population from lookup.</summary>
        [Test]
        public void FailedReplacement_RemovesPopulationFromLookup()
        {
            ReplaceWithFailingDetector(out _, out ProbeGhost ghost);
            bool found = TestRealm.TryGetGhost(ghost.Key, out _);

            Assert.That(found, Is.False);
        }

        /// <summary>A failed replacement stays attached but inactive for retry.</summary>
        [Test]
        public void FailedReplacement_LeavesInactiveAttachment()
        {
            ProbeSource failed = ReplaceWithFailingDetector(out _, out _);

            Assert.That((failed.IsAttached, failed.IsActive), Is.EqualTo((true, false)));
        }

        /// <summary>Replacing a failed detector republishes the same identity with a new root.</summary>
        [Test]
        public void FailedReplacement_RetryCreatesNewRoot()
        {
            ProbeSource failed = ReplaceWithFailingDetector(out Anchor anchor, out ProbeGhost old);
            ProbeSource recovery = new ProbeSource();

            anchor.ReplaceDetector(failed, recovery);
            recovery.Publish("car");
            TestRealm.Update();
            TestRealm.TryGetGhost(old.Key, out IGhost recovered);

            Assert.That(recovered, Is.Not.Null.And.Not.SameAs(old));
        }

        /// <summary>Replacing a failed detector restores its query membership.</summary>
        [Test]
        public void FailedReplacement_RetryRestoresQueryMembership()
        {
            ProbeSource failed = ReplaceWithFailingDetector(out Anchor anchor, out _);
            ProbeSource recovery = new ProbeSource();

            anchor.ReplaceDetector(failed, recovery);
            ProbeGhost recovered = recovery.Publish("car");
            TestRealm.Update();

            Assert.That(TestRealm.Query().Single(), Is.SameAs(recovered));
        }

        /// <summary>A pending startup batch keeps retained roots addressable until queued reports run.</summary>
        [Test]
        public void Replacement_KeepsPendingStartupRootsInLookup()
        {
            BeginQueuedReplacement(out ProbeGhost retained, out ProbeGhost abandoned, out _);

            TestRealm.Update();
            bool foundRetained = TestRealm.TryGetGhost(retained.Key, out _);
            bool foundAbandoned = TestRealm.TryGetGhost(abandoned.Key, out _);

            Assert.That(new[] { foundRetained, foundAbandoned }, Is.All.True);
        }

        /// <summary>Pending startup roots do not appear in the query before their queued publications run.</summary>
        [Test]
        public void Replacement_HidesRootsDuringPendingStartup()
        {
            BeginQueuedReplacement(out _, out _, out _);

            TestRealm.Update();

            Assert.That(TestRealm.Query().Count, Is.Zero);
        }

        /// <summary>A queued startup report reuses the retained root after the first dispatch batch.</summary>
        [Test]
        public void Replacement_QueuedStartupReportRetainsRoot()
        {
            BeginQueuedReplacement(out ProbeGhost retained, out _, out Func<ProbeGhost> reclaimed);

            TestRealm.Update();
            ProbeGhost firstPublication = reclaimed();
            TestRealm.Update();

            Assert.That(new[] { firstPublication, reclaimed() }, Is.EqualTo(new ProbeGhost[] { null, retained }));
        }

        /// <summary>Later queued work cannot retain a root unreported by replacement startup.</summary>
        [Test]
        public void Replacement_RemovesUnreportedRootDespiteLaterTraffic()
        {
            ProbeSource replacement = BeginQueuedReplacement(out _, out ProbeGhost abandoned, out _);
            Action laterTraffic = null;
            laterTraffic = () => replacement.Queue(laterTraffic);
            replacement.Queue(laterTraffic);

            TestRealm.Update();
            TestRealm.Update();
            bool found = TestRealm.TryGetGhost(abandoned.Key, out _);

            Assert.That(found, Is.False);
        }

        /// <summary>Later queued work executes in a separate pass from the startup batch limit.</summary>
        [Test]
        public void Replacement_ResumesLaterTrafficAfterStartup()
        {
            ProbeSource replacement = BeginQueuedReplacement(out _, out _, out _);
            int laterCalls = 0;
            Action laterTraffic = null;
            laterTraffic = () =>
            {
                laterCalls++;
                replacement.Queue(laterTraffic);
            };
            replacement.Queue(laterTraffic);

            TestRealm.Update();
            TestRealm.Update();

            Assert.That(laterCalls, Is.EqualTo(1));
        }

        /// <summary>Scene unload removes the scene's published roots from the realm query.</summary>
        /// <returns>Unity operations that unload the authored scene.</returns>
        [UnityTest]
        public IEnumerator SceneUnload_ClearsQueryMembership()
        {
            Scene scene = PrepareScene(out _, out _, out _, out _);

            yield return SceneManager.UnloadSceneAsync(scene);

            Assert.That(TestRealm.Query().Count, Is.Zero);
        }

        /// <summary>Scene unload destroys both published and prepared scene roots.</summary>
        /// <returns>Unity operations that unload the authored scene.</returns>
        [UnityTest]
        public IEnumerator SceneUnload_DestroysPublishedAndPreparedRoots()
        {
            Scene scene = PrepareScene(out _, out _, out ProbeGhost published, out ProbeGhost prepared);

            yield return SceneManager.UnloadSceneAsync(scene);

            Assert.That(new[] { published == null, prepared == null }, Is.All.True);
        }

        /// <summary>Scene unload stops its detector once.</summary>
        /// <returns>Unity operations that unload the authored scene.</returns>
        [UnityTest]
        public IEnumerator SceneUnload_StopsDetectorOnce()
        {
            Scene scene = PrepareScene(out _, out ProbeSource source, out _, out _);

            yield return SceneManager.UnloadSceneAsync(scene);

            Assert.That(source.StopCount, Is.EqualTo(1));
        }

        /// <summary>Scene unload permits registration of another anchor with the same ID.</summary>
        /// <returns>Unity operations that unload the authored scene.</returns>
        [UnityTest]
        public IEnumerator SceneUnload_FreesAnchorId()
        {
            Scene scene = PrepareScene(out Anchor previous, out _, out _, out _);

            yield return SceneManager.UnloadSceneAsync(scene);

            Anchor next = TestRealm.GetOrCreateAnchor("scene");

            Assert.That(next, Is.Not.SameAs(previous));
        }

        /// <summary>Scene unload permits a prepared entity key to be reused.</summary>
        /// <returns>Unity operations that unload the authored scene.</returns>
        [UnityTest]
        public IEnumerator SceneUnload_FreesPreparedKey()
        {
            Scene scene = PrepareScene(out _, out _, out _, out _);

            yield return SceneManager.UnloadSceneAsync(scene);

            TestRealm.GetOrCreateAnchor("scene");
            ProbeGhost next = TestRealm.Prepare<ProbeGhost>("scene", Kind, "prepared");

            Assert.That(next, Is.Not.Null);
        }

        private void TryAttachToSecondAnchor(ProbeSource source)
        {
            try
            {
                TestRealm.GetOrCreateAnchor("second", source);
            }
            catch (InvalidOperationException)
            {
                // Inspect the original attachment after rejection.
            }
        }

        private void ConfigureStartupBatch(
            out ProbeSource retained,
            out ProbeGhost prepared,
            out ProbeGhost kept,
            out ProbeSource[] additions,
            out Anchor anchor,
            out ProbeSource[] sources)
        {
            retained = new ProbeSource();
            anchor = TestRealm.GetOrCreateAnchor("anchor", retained);
            kept = retained.Publish("kept");
            prepared = TestRealm.Prepare<ProbeGhost>("anchor", Kind, "prepared");
            TestRealm.Update();

            ProbeSource added = new ProbeSource();
            added.Starting = () =>
            {
                added.Publish("prepared");
                added.Publish("temporary");
            };
            ProbeSource alsoAdded = new ProbeSource();
            alsoAdded.Starting = () => alsoAdded.Publish("another");
            ProbeSource failed = new ProbeSource();
            failed.Starting = () =>
            {
                failed.Publish("failed");
                throw new InvalidOperationException("start failed");
            };
            additions = new[] { added, alsoAdded, failed };
            sources = new[] { retained, added, alsoAdded, failed };
        }

        private void AttemptStartupBatch(Anchor anchor, ProbeSource[] sources)
        {
            try
            {
                TestRealm.GetOrCreateAnchor(anchor.Id, sources);
            }
            catch (InvalidOperationException)
            {
                // Inspect rollback state after the startup failure.
            }
        }

        private void DisposeTrackedRealm(out ProbeGhost ghost)
        {
            ProbeSource source = new ProbeSource();
            TestRealm.GetOrCreateAnchor("anchor", source);
            ghost = source.Publish("car");
            TestRealm.Update();
            TestRealm.Dispose();
        }

        private Anchor PrepareAnchor(out ProbeGhost prepared)
        {
            ProbeSource source = new ProbeSource();
            Anchor anchor = TestRealm.GetOrCreateAnchor("anchor", source);
            prepared = TestRealm.Prepare<ProbeGhost>("anchor", Kind, "prepared");
            return anchor;
        }

        private ProbeSource ReplaceWithFailingDetector(out Anchor anchor, out ProbeGhost ghost)
        {
            ProbeSource source = new ProbeSource();
            anchor = TestRealm.GetOrCreateAnchor("anchor", source);
            ghost = source.Publish("car");
            TestRealm.Update();
            ProbeSource failed = new ProbeSource();
            failed.Starting = () =>
            {
                failed.Publish("car");
                throw new InvalidOperationException("replacement failed");
            };

            try
            {
                anchor.ReplaceDetector(source, failed);
            }
            catch (InvalidOperationException)
            {
                // Inspect the population after the replacement rolls back.
            }

            return failed;
        }

        private ProbeSource BeginQueuedReplacement(out ProbeGhost retained, out ProbeGhost abandoned, out Func<ProbeGhost> find)
        {
            ProbeSource original = new ProbeSource();
            Anchor anchor = TestRealm.GetOrCreateAnchor("anchor", original);
            retained = original.Publish("retained");
            abandoned = original.Publish("abandoned");
            TestRealm.Update();

            ProbeSource replacement = new ProbeSource();
            ProbeGhost reclaimed = null;
            replacement.Starting = () =>
            {
                // Delay the report until a later dispatch batch.
                for (int index = 0; index < 256; index++)
                {
                    replacement.Queue(() => { });
                }

                replacement.Queue(() => reclaimed = replacement.Publish("retained"));
            };
            anchor.ReplaceDetector(original, replacement);
            find = () => reclaimed;
            return replacement;
        }

        private Scene PrepareScene(
            out Anchor anchor, out ProbeSource source, out ProbeGhost published, out ProbeGhost prepared)
        {
            Scene scene = SceneManager.CreateScene("Emas lifecycle " + Guid.NewGuid().ToString("N"));
            GameObject frame = new GameObject("Scene frame");
            SceneManager.MoveGameObjectToScene(frame, scene);
            source = new ProbeSource();
            anchor = TestRealm.GetOrCreateAnchor("scene", frame.transform, source);
            published = source.Publish("published");
            prepared = TestRealm.Prepare<ProbeGhost>("scene", Kind, "prepared");
            TestRealm.Update();
            return scene;
        }
    }
}
