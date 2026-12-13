using System;
using NUnit.Framework;

namespace Emas.Tests
{
    /// <summary>Covers failure isolation and recovery during initialization and trait updates.</summary>
    public sealed class PresenceFailureTests : PresenceTestSetup
    {
        /// <summary>
        /// A failed initializer releases partial bindings, preserves diagnostics and its latest weak source, and leaves healthy
        /// startup entities running.
        /// </summary>
        [Test]
        public void InitializerFailure_PreservesIdentityAndReleasesPartialBindings()
        {
            // Arrange
            Detector detector = new Detector();
            int attempts = 0;
            int reads = 0;
            InvalidOperationException failure = new InvalidOperationException("binding failed halfway");
            TestRealm.RegisterPresenceInitializer<PipelineGhost>(TrackedKind, (presence, root) =>
            {
                bool bad = presence.Key.EntityId == "bad";
                PipelineActionTrait trait = root.GetComponent<PipelineActionTrait>();
                trait.Bind(() =>
                {
                    if (bad)
                    {
                        reads++;
                    }
                    return ((Reading)presence.Source).Articulation;
                });
                if (bad)
                {
                    attempts++;
                    throw failure;
                }
            });
            Presence badPresence = null;
            Presence healthy = null;
            Reading badReading = new Reading(default(Double3), 1);
            Reading healthyReading = new Reading(default(Double3), 2);
            detector.Starting = source =>
            {
                badPresence = source.Arrive("bad", badReading);
                healthy = source.Arrive("healthy", healthyReading);
            };

            // Act and assert
            ExpectedErrors.Verify(
                () => TestRealm.GetOrCreateAnchor("sdk", detector),
                "Initialize Ghost.*entity 'bad'.*binding failed halfway");

            Ghost root = badPresence.Root;

            // Assert
            Assert.That(detector.IsActive, Is.True);
            Assert.That(detector.LastError, Is.Null);
            Assert.That(healthy.IsAvailable, Is.True);
            Assert.That(badPresence.IsAvailable, Is.False);
            Assert.That(badPresence.IsRemoved, Is.False);
            Assert.That(badPresence.LastError, Is.SameAs(failure));
            Assert.That(root.LastError, Is.SameAs(failure));
            Assert.That(root.gameObject.activeSelf, Is.False);

            // Arrange. Later reports preserve fresh metadata and the weak source, but must not retry a broken initializer.
            Reading replacement = new Reading(default(Double3), 42);

            // Act and assert
            Assert.That(detector.Arrive("bad", replacement), Is.SameAs(badPresence));

            // Act
            TestRealm.Update();

            // Assert
            Assert.That(attempts, Is.EqualTo(1));
            Assert.That(reads, Is.Zero, "A reader bound before the exception must be released.");
            Assert.That(badPresence.Source, Is.SameAs(replacement));
            Assert.That(TestRealm.Query().Single(), Is.SameAs(healthy.Root));
        }

        /// <summary>
        /// Recursive reporting cannot reenter the same initializer or stop its healthy sibling; removing the failed handle
        /// retains diagnostics.
        /// </summary>
        [Test]
        public void Initializer_RejectsRecursiveReportingWithoutDamagingTheDetector()
        {
            // Arrange
            Detector detector = new Detector();
            TestRealm.RegisterPresenceInitializer<PipelineGhost>(TrackedKind, (presence, root) =>
            {
                if (presence.Key.EntityId == "recursive")
                {
                    detector.PublishMetadata("recursive", null);
                }
            });
            TestRealm.GetOrCreateAnchor("sdk", detector);
            Presence failed = null;

            // Act and assert
            ExpectedErrors.Verify(
                () => failed = detector.PublishMetadata("recursive", null),
                "Initialize Ghost.*Cannot report an entity while its initializer");

            // Act
            Presence healthy = detector.PublishMetadata("healthy", null);
            TestRealm.Update();

            // Assert
            Assert.That(detector.IsActive, Is.True);
            Assert.That(detector.LastError, Is.Null);
            Assert.That(failed.LastError, Is.TypeOf<InvalidOperationException>());
            Assert.That(TestRealm.Query().Single(), Is.SameAs(healthy.Root));

            // Act
            detector.Lose("recursive");

            // Assert
            Assert.That(failed.IsRemoved, Is.True);
            Assert.That(failed.LastErrorContext, Does.Contain("Initialize Ghost"));
        }

        /// <summary>
        /// A failed reader or trait leaves only its entity unavailable and retains diagnostics without stopping healthy siblings
        /// or rerunning failed bindings.
        /// </summary>
        /// <param name="failInReader">
        /// <see langword="true"/> to fail while reading; otherwise, fail while applying the trait value.
        /// </param>
        [TestCase(true)]
        [TestCase(false)]
        public void TraitFailure_IsolatesEntityAndRetainsError(bool failInReader)
        {
            // Arrange. Exercise both sides of the binding while keeping another entity on the same detector healthy.
            bool rejectData = false;
            InvalidOperationException failure = new InvalidOperationException("trait rejected data");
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
            Presence previous = detector.PublishMetadata("previous", null);
            TestRealm.Update();

            // Assert
            Assert.That(previous.IsAvailable, Is.True);

            // Act
            rejectData = true;
            Presence next = detector.PublishMetadata("next", null);

            // Act and assert
            ExpectedErrors.Verify(TestRealm.Update, "trait rejected data");

            // Assert
            Assert.That(detector.IsActive, Is.True);
            Assert.That(detector.LastError, Is.Null);
            Assert.That(previous.LastError, Is.SameAs(failure));
            Assert.That(previous.Root.LastErrorContext, Is.EqualTo(previous.LastErrorContext));
            Assert.That(previous.IsRemoved, Is.False);
            Assert.That(previous.IsAvailable, Is.False);
            Assert.That(previous.Root.gameObject.activeSelf, Is.False);
            Assert.That(next.IsAvailable, Is.True);
            Assert.That(TestRealm.Query().Single(), Is.SameAs(next.Root));

            // Act and assert. Reporting the failed identity and publishing cached data must not activate or retry it.
            Assert.That(detector.PublishMetadata("previous", "updated"), Is.SameAs(previous));

            // Act
            detector.PublishCached(previous.Root);
            TestRealm.Update();

            // Assert
            Assert.That(previous.IsAvailable, Is.False);
            Assert.That(previous.Name, Is.EqualTo("updated"));
            Assert.That(previous.LastError, Is.SameAs(failure));
        }
    }
}
