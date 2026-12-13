using System;
using NUnit.Framework;

namespace Emas.Tests
{
    /// <summary>Covers failure isolation and recovery during initialization and trait updates.</summary>
    public sealed class PresenceFailureTests : PresenceTestSetup
    {
        /// <summary>Initialization failure preserves the original error on the failed presence.</summary>
        [Test]
        public void InitializerFailure_RetainsOriginalError()
        {
            InvalidOperationException failure = new InvalidOperationException("binding failed halfway");

            FailInitializer(failure, out Presence failed, out _);

            Assert.That(failed.LastError, Is.SameAs(failure));
        }

        /// <summary>Initialization failure keeps the failed root inactive.</summary>
        [Test]
        public void InitializerFailure_KeepsFailedRootInactive()
        {
            InvalidOperationException failure = new InvalidOperationException("binding failed halfway");

            FailInitializer(failure, out Presence failed, out _);

            Assert.That(failed.Root.gameObject.activeSelf, Is.False);
        }

        /// <summary>Initialization failure leaves other startup entities published.</summary>
        [Test]
        public void InitializerFailure_PreservesHealthySibling()
        {
            InvalidOperationException failure = new InvalidOperationException("binding failed halfway");

            FailInitializer(failure, out _, out Presence healthy);
            TestRealm.Update();

            Assert.That(TestRealm.Query().Single(), Is.SameAs(healthy.Root));
        }

        /// <summary>A later report retains the failed presence handle.</summary>
        [Test]
        public void InitializerFailure_ReportingAgainKeepsPresence()
        {
            InvalidOperationException failure = new InvalidOperationException("binding failed halfway");
            Detector detector = FailInitializer(failure, out Presence failed, out _);
            Reading replacement = new Reading(default(Double3), 42);

            Presence reported = detector.Arrive("bad", replacement);

            Assert.That(reported, Is.SameAs(failed));
            GC.KeepAlive(replacement);
        }

        /// <summary>A later report updates the source even after initialization failed.</summary>
        [Test]
        public void InitializerFailure_ReportingAgainRefreshesSource()
        {
            InvalidOperationException failure = new InvalidOperationException("binding failed halfway");
            Detector detector = FailInitializer(failure, out Presence failed, out _);
            Reading replacement = new Reading(default(Double3), 42);

            detector.Arrive("bad", replacement);

            Assert.That(failed.Source, Is.SameAs(replacement));
        }

        /// <summary>A later report does not automatically retry a failed initializer.</summary>
        [Test]
        public void InitializerFailure_ReportingAgainDoesNotRetryInitializer()
        {
            InvalidOperationException failure = new InvalidOperationException("binding failed halfway");
            int attempts = 0;
            Detector detector = FailInitializer(failure, out _, out _, initializing: () => attempts++);
            Reading replacement = new Reading(default(Double3), 42);

            detector.Arrive("bad", replacement);
            TestRealm.Update();

            Assert.That(attempts, Is.EqualTo(1));
            GC.KeepAlive(replacement);
        }

        /// <summary>Readers bound before the initializer throws are released.</summary>
        [Test]
        public void InitializerFailure_ReleasesPartialBinding()
        {
            InvalidOperationException failure = new InvalidOperationException("binding failed halfway");
            int reads = 0;
            Detector detector = FailInitializer(failure, out _, out _, reading: () => reads++);
            Reading replacement = new Reading(default(Double3), 42);

            detector.Arrive("bad", replacement);
            TestRealm.Update();

            Assert.That(reads, Is.Zero);
            GC.KeepAlive(replacement);
        }

        /// <summary>A detector can publish healthy entities after a recursive initializer is rejected.</summary>
        [Test]
        public void Initializer_RecursiveReportDoesNotStopDetector()
        {
            Detector detector = RejectRecursiveReport(out _);

            Presence healthy = detector.PublishMetadata("healthy", null);
            TestRealm.Update();

            Assert.That(TestRealm.Query().Single(), Is.SameAs(healthy.Root));
        }

        /// <summary>Removing an entity after recursive initialization fails retains its error.</summary>
        [Test]
        public void Initializer_RecursiveReportErrorSurvivesRemoval()
        {
            Detector detector = RejectRecursiveReport(out Presence failed);

            detector.Lose("recursive");

            Assert.That(failed.LastError, Is.TypeOf<InvalidOperationException>());
        }

        /// <summary>Removing an entity after recursive initialization fails retains its error context.</summary>
        [Test]
        public void Initializer_RecursiveReportContextSurvivesRemoval()
        {
            Detector detector = RejectRecursiveReport(out Presence failed);

            detector.Lose("recursive");

            Assert.That(failed.LastErrorContext, Does.Contain("Initialize Ghost"));
        }

        /// <summary>Failure affects only the entity whose binding throws.</summary>
        /// <param name="failInReader">Whether the failure occurs while reading instead of applying the value.</param>
        [TestCase(true, TestName = "ReaderFailure_PreservesHealthySibling")]
        [TestCase(false, TestName = "TraitFailure_PreservesHealthySibling")]
        public void TraitFailure_PreservesHealthySibling(bool failInReader)
        {
            InvalidOperationException failure = new InvalidOperationException("trait rejected data");

            FailTrait(failure, failInReader, out _, out Presence next);

            Assert.That(TestRealm.Query().Single(), Is.SameAs(next.Root));
        }

        /// <summary>Failure immediately makes the offending entity unavailable.</summary>
        /// <param name="failInReader">Whether the failure occurs while reading instead of applying the value.</param>
        [TestCase(true, TestName = "ReaderFailure_MakesEntityUnavailable")]
        [TestCase(false, TestName = "TraitFailure_MakesEntityUnavailable")]
        public void TraitFailure_MakesEntityUnavailable(bool failInReader)
        {
            InvalidOperationException failure = new InvalidOperationException("trait rejected data");

            FailTrait(failure, failInReader, out Presence previous, out _);

            Assert.That(previous.IsAvailable, Is.False);
        }

        /// <summary>Repeated and cached reports cannot reactivate a failed entity.</summary>
        /// <param name="failInReader">Whether the failure occurs while reading instead of applying the value.</param>
        [TestCase(true, TestName = "ReaderFailure_ReportsDoNotReactivateEntity")]
        [TestCase(false, TestName = "TraitFailure_ReportsDoNotReactivateEntity")]
        public void TraitFailure_ReportsDoNotReactivateEntity(bool failInReader)
        {
            InvalidOperationException failure = new InvalidOperationException("trait rejected data");
            Detector detector = FailTrait(failure, failInReader, out Presence previous, out _);

            detector.PublishMetadata("previous", "updated");
            detector.PublishCached(previous.Root);
            TestRealm.Update();

            Assert.That(previous.IsAvailable, Is.False);
        }

        /// <summary>A failed entity retains its handle when metadata is reported again.</summary>
        [Test]
        public void TraitFailure_MetadataReportRetainsFailedPresence()
        {
            InvalidOperationException failure = new InvalidOperationException("trait rejected data");
            Detector detector = FailTrait(failure, false, out Presence previous, out _);

            Presence reported = detector.PublishMetadata("previous", "updated");

            Assert.That(reported, Is.SameAs(previous));
        }

        /// <summary>Reporting metadata updates a failed entity without replacing diagnostics.</summary>
        [Test]
        public void TraitFailure_MetadataReportUpdatesName()
        {
            InvalidOperationException failure = new InvalidOperationException("trait rejected data");
            Detector detector = FailTrait(failure, false, out Presence previous, out _);

            detector.PublishMetadata("previous", "updated");

            Assert.That(previous.Name, Is.EqualTo("updated"));
        }

        /// <summary>Reporting metadata preserves the original failure on the presence.</summary>
        /// <param name="failInReader">Whether the failure occurs while reading instead of applying the value.</param>
        [TestCase(true, TestName = "ReaderFailure_MetadataReportRetainsError")]
        [TestCase(false, TestName = "TraitFailure_MetadataReportRetainsError")]
        public void TraitFailure_MetadataReportRetainsError(bool failInReader)
        {
            InvalidOperationException failure = new InvalidOperationException("trait rejected data");
            Detector detector = FailTrait(failure, failInReader, out Presence previous, out _);

            detector.PublishMetadata("previous", "updated");

            Assert.That(previous.LastError, Is.SameAs(failure));
        }

        /// <summary>The root and presence expose the same trait failure context.</summary>
        [Test]
        public void TraitFailure_RootAndPresenceShareErrorContext()
        {
            InvalidOperationException failure = new InvalidOperationException("trait rejected data");

            FailTrait(failure, false, out Presence previous, out _);

            Assert.That(previous.Root.LastErrorContext, Is.EqualTo(previous.LastErrorContext));
        }

        /// <summary>Entity failure does not set the reporting detector's error.</summary>
        [Test]
        public void TraitFailure_DoesNotFaultDetector()
        {
            InvalidOperationException failure = new InvalidOperationException("trait rejected data");

            Detector detector = FailTrait(failure, false, out _, out _);

            Assert.That(detector.LastError, Is.Null);
        }

        private Detector FailInitializer(
            Exception failure, out Presence failed, out Presence healthy, Action initializing = null, Action reading = null)
        {
            Detector detector = new Detector();
            TestRealm.RegisterPresenceInitializer<PipelineGhost>(TrackedKind, (presence, root) =>
            {
                bool bad = presence.Key.EntityId == "bad";
                PipelineActionTrait trait = root.GetComponent<PipelineActionTrait>();
                trait.Bind(() =>
                {
                    if (bad)
                    {
                        reading?.Invoke();
                    }

                    return ((Reading)presence.Source).Articulation;
                });
                if (bad)
                {
                    initializing?.Invoke();
                    throw failure;
                }
            });
            Presence badPresence = null;
            Presence healthyPresence = null;
            Reading badReading = new Reading(default(Double3), 1);
            Reading healthyReading = new Reading(default(Double3), 2);
            detector.Starting = source =>
            {
                badPresence = source.Arrive("bad", badReading);
                healthyPresence = source.Arrive("healthy", healthyReading);
            };

            ExpectedErrors.Verify(
                () => TestRealm.GetOrCreateAnchor("sdk", detector),
                "Initialize Ghost.*entity 'bad'.*binding failed halfway");
            failed = badPresence;
            healthy = healthyPresence;
            return detector;
        }

        private Detector RejectRecursiveReport(out Presence failed)
        {
            Detector detector = new Detector();
            TestRealm.RegisterPresenceInitializer<PipelineGhost>(TrackedKind, (presence, root) =>
            {
                if (presence.Key.EntityId == "recursive")
                {
                    detector.PublishMetadata("recursive", null);
                }
            });
            TestRealm.GetOrCreateAnchor("sdk", detector);
            Presence report = null;

            ExpectedErrors.Verify(
                () => report = detector.PublishMetadata("recursive", null),
                "Initialize Ghost.*Cannot report an entity while its initializer");
            failed = report;
            return detector;
        }

        private Detector FailTrait(Exception failure, bool failInReader, out Presence previous, out Presence next)
        {
            bool rejectData = false;
            TestRealm.RegisterPresenceInitializer<PipelineGhost>(TrackedKind, (presence, root) =>
            {
                PipelineActionTrait trait = root.GetComponent<PipelineActionTrait>();
                trait.Bind(() =>
                {
                    if (rejectData && failInReader && presence.Key.EntityId == "previous")
                    {
                        throw failure;
                    }

                    return 42;
                });
                trait.Applying = () =>
                {
                    if (rejectData && !failInReader && presence.Key.EntityId == "previous")
                    {
                        throw failure;
                    }
                };
            });
            Detector detector = new Detector();
            TestRealm.GetOrCreateAnchor("sdk", detector);
            previous = detector.PublishMetadata("previous", null);
            TestRealm.Update();

            rejectData = true;
            next = detector.PublishMetadata("next", null);
            ExpectedErrors.Verify(TestRealm.Update, "trait rejected data");
            return detector;
        }
    }
}
