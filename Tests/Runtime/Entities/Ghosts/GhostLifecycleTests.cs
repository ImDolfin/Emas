using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Protects the optional Ghost stage hooks and their tracking, data and scene-change boundaries.</summary>
    public sealed class GhostLifecycleTests
    {
        [RequireComponent(typeof(Spatial), typeof(PipelinePositionTrait))]
        private sealed class LifecycleGhost : Ghost
        {
            /// <summary>Configures each new root before its source initializer runs.</summary>
            internal static Action<LifecycleGhost> Preparing;

            /// <summary>Records hook and Unity activation order for this component.</summary>
            internal readonly List<string> Events = new List<string>();

            /// <summary>Runs application behavior when source data becomes available.</summary>
            internal Action BecomingAvailable;

            /// <summary>Runs application cleanup when source data becomes unavailable.</summary>
            internal Action BecomingUnavailable;

            /// <summary>Runs application cleanup when the tracked lifetime ends.</summary>
            internal Action Removing;

            /// <summary>Allows Unity activation to request reentrant tracking changes.</summary>
            internal Action Enabling;

            /// <inheritdoc />
            protected override void OnPrepared()
            {
                Events.Add("Prepared");
                Preparing?.Invoke(this);
            }

            /// <inheritdoc />
            protected override void OnAvailable()
            {
                Events.Add("Available");
                BecomingAvailable?.Invoke();
            }

            /// <inheritdoc />
            protected override void OnUnavailable()
            {
                Events.Add("Unavailable");
                BecomingUnavailable?.Invoke();
            }

            /// <inheritdoc />
            protected override void OnRemoved()
            {
                Events.Add("Removed");
                Removing?.Invoke();
            }

            private void OnEnable()
            {
                Events.Add("Enabled");
                Enabling?.Invoke();
            }

            private void OnDisable()
            {
                Events.Add("Disabled");
            }
        }

        private sealed class Detector : PresenceDetector
        {
            /// <summary>Reports a live source publication with optional replacement source data.</summary>
            /// <param name="id">The stable entity ID.</param>
            /// <param name="source">The optional weak source object.</param>
            /// <param name="name">The optional display name.</param>
            /// <param name="variant">The optional appearance.</param>
            /// <returns>The current or already-removed handle after application callbacks finish.</returns>
            internal Presence Arrive(string id, object source = null, string name = null, Variant? variant = null)
            {
                return Detect(id, TestKind, name, variant, source: source);
            }

            /// <summary>Reports loss through the public detector extension point.</summary>
            /// <param name="id">The entity to lose.</param>
            internal void Lose(string id)
            {
                Disappear(TestKind, id);
            }
        }

        private sealed class CleanupFilter : Filter
        {
            /// <summary>Runs consumer cleanup while processing history is being released.</summary>
            internal Action Resetting;

            /// <inheritdoc />
            protected override FilterState Process(FilterState input, FilterContext context)
            {
                return input;
            }

            /// <inheritdoc />
            protected override void OnReset()
            {
                Action resetting = Resetting;
                Resetting = null;
                resetting?.Invoke();
            }
        }

        private static readonly Kind TestKind = new Kind("tests.ghost.stages");
        private Realm _realm;

        /// <summary>Creates an isolated realm and clears callback authoring for each consumer scenario.</summary>
        [SetUp]
        public void SetUp()
        {
            LifecycleGhost.Preparing = null;
            _realm = new Realm();
            SpatialSetup.For(_realm).Timing.Playback = new SynchronousPlayback();
        }

        /// <summary>Removes all tracked roots and clears static callback authoring.</summary>
        [TearDown]
        public void TearDown()
        {
            _realm.Dispose();
            LifecycleGhost.Preparing = null;
        }

        /// <summary>The availability hook can observe the initialized position.</summary>
        [Test]
        public void OnAvailable_ObservesInitialBoundPosition()
        {
            // Arrange
            Detector detector = StartLifecycleDetector();
            LifecycleGhost ghost = _realm.Prepare<LifecycleGhost>("sdk", TestKind, "one");
            Double3 observed = default;
            ghost.BecomingAvailable = () => observed = ghost.GetRequired<Spatial>().Position;

            // Act
            detector.Arrive("one");
            _realm.Update();

            // Assert
            Assert.That(observed, Is.EqualTo(new Double3(7, 0, 0)));
        }

        /// <summary>The availability hook runs before Unity activates the root.</summary>
        [Test]
        public void OnAvailable_RunsBeforeUnityActivation()
        {
            // Arrange
            Detector detector = StartLifecycleDetector();
            LifecycleGhost ghost = _realm.Prepare<LifecycleGhost>("sdk", TestKind, "one");
            bool active = true;
            ghost.BecomingAvailable = () => active = ghost.gameObject.activeSelf;

            // Act
            detector.Arrive("one");
            _realm.Update();

            // Assert
            Assert.That(active, Is.False);
        }

        /// <summary>Query observers receive an active root after availability.</summary>
        [Test]
        public void Observe_OnAvailableReceivesActiveRoot()
        {
            // Arrange
            Detector detector = StartLifecycleDetector();
            bool active = false;
            using (_realm.Query().OnAvailable(root => active = ((Ghost)root).gameObject.activeSelf))
            {
                // Act
                detector.Arrive("one");
                _realm.Update();

                // Assert
                Assert.That(active, Is.True);
            }
        }

        /// <summary>Removing an available root delivers unavailability, deactivation, and terminal removal in order.</summary>
        [Test]
        public void Removal_DeliversLifecycleHooksInOrder()
        {
            // Arrange
            Detector detector = StartLifecycleDetector();
            LifecycleGhost ghost = (LifecycleGhost)detector.Arrive("one").Root;
            _realm.Update();

            // Act
            _realm.RemoveAnchor("sdk");

            // Assert
            Assert.That(ghost.Events, Is.EqualTo(new[]
            {
                "Prepared", "Available", "Enabled", "Unavailable", "Disabled", "Removed"
            }));
        }

        /// <summary>Preparation forwards the original failure to the caller.</summary>
        [Test]
        public void Prepare_FailurePropagatesOriginalError()
        {
            // Arrange
            Func<LifecycleGhost> prepare = ArrangeFailedPreparation(out InvalidOperationException expected);

            // Act
            Exception error = ObservePreparationFailure(prepare);

            // Assert
            Assert.That(error, Is.SameAs(expected));
        }

        /// <summary>A root whose preparation fails does not enter Realm lookup.</summary>
        [Test]
        public void Prepare_FailureLeavesIdentityUnregistered()
        {
            // Arrange
            Func<LifecycleGhost> prepare = ArrangeFailedPreparation(out _);

            // Act
            ObservePreparationFailure(prepare);

            // Assert
            Assert.That(_realm.TryGetGhost(new Key("sdk", TestKind, "one"), out _), Is.False);
        }

        /// <summary>Retrying preparation after failure creates a fresh root for that identity.</summary>
        [Test]
        public void Prepare_RetryAfterFailureCreatesFreshRoot()
        {
            // Arrange
            _realm.GetOrCreateAnchor("sdk");
            LifecycleGhost failed = null;
            LifecycleGhost.Preparing = root =>
            {
                failed = root;
                throw new InvalidOperationException("prepared hook failed");
            };
            ObservePreparationFailure(() => _realm.Prepare<LifecycleGhost>("sdk", TestKind, "one"));
            LifecycleGhost.Preparing = null;

            // Act
            LifecycleGhost prepared = _realm.Prepare<LifecycleGhost>("sdk", TestKind, "one");

            // Assert
            Assert.That(prepared, Is.Not.SameAs(failed));
        }

        /// <summary>Preparation failure delivers terminal cleanup to the partially prepared root.</summary>
        [Test]
        public void Prepare_FailureRunsTerminalCleanup()
        {
            // Arrange
            _realm.GetOrCreateAnchor("sdk");
            LifecycleGhost failed = null;
            LifecycleGhost.Preparing = root =>
            {
                failed = root;
                throw new InvalidOperationException("prepared hook failed");
            };

            // Act
            ObservePreparationFailure(() => _realm.Prepare<LifecycleGhost>("sdk", TestKind, "one"));

            // Assert
            Assert.That(failed.Events, Is.EqualTo(new[] { "Prepared", "Removed" }));
        }

        /// <summary>The failing root retains its initial lifecycle error after terminal cleanup fails.</summary>
        [Test]
        public void HookFailures_RetainPrimaryErrorThroughRemoval()
        {
            // Arrange
            ArrangeFailedAvailability(out LifecycleGhost bad, out _, out InvalidOperationException primary, true);
            UpdateWithFailedAvailability();

            // Act
            ExpectedErrors.Verify(() => _realm.RemoveAnchor("sdk"), "operation 'Ghost.OnRemoved'.*removed hook failed");

            // Assert
            Assert.That(bad.LastError, Is.SameAs(primary));
        }

        /// <summary>A failed availability hook does not prevent a sibling from becoming available.</summary>
        [Test]
        public void HookFailures_AllowHealthySiblingToBecomeAvailable()
        {
            // Arrange
            ArrangeFailedAvailability(out _, out LifecycleGhost healthy, out _);

            // Act
            UpdateWithFailedAvailability();

            // Assert
            Assert.That(healthy.Stage, Is.EqualTo(GhostStage.Available));
        }

        /// <summary>A root with an availability failure is not automatically retried on another report.</summary>
        [Test]
        public void HookFailures_SubsequentDetectionDoesNotRetryFailedHook()
        {
            // Arrange
            Detector detector = ArrangeFailedAvailability(out LifecycleGhost bad, out _, out _);
            UpdateWithFailedAvailability();

            // Act
            detector.Arrive("bad");
            _realm.Update();

            // Assert
            Assert.That(bad.Events, Is.EqualTo(new[] { "Prepared", "Available", "Unavailable" }));
        }

        /// <summary>A failure before activation cleans up an unavailable root without availability hooks.</summary>
        /// <param name="failDuringPreparation">Whether preparation fails before initialization can run.</param>
        [TestCase(true, TestName = "PreparationFailure_RunsUnavailableCleanup")]
        [TestCase(false, TestName = "InitializationFailure_RunsUnavailableCleanup")]
        public void PreAvailabilityFailures_RunUnavailableCleanupWithoutAvailable(bool failDuringPreparation)
        {
            // Arrange
            _realm.RegisterPresenceInitializer<LifecycleGhost>(TestKind, (presence, root) =>
                throw new InvalidOperationException("initializer failed"));
            if (failDuringPreparation)
            {
                LifecycleGhost.Preparing = _ => throw new InvalidOperationException("detected prepared failure");
            }

            Detector detector = new Detector();
            _realm.GetOrCreateAnchor("sdk", detector);
            string operation = failDuringPreparation
                ? "operation 'Ghost.OnPrepared'.*detected prepared failure"
                : "operation 'Initialize Ghost'.*initializer failed";

            // Act
            Presence failed = null;
            ExpectedErrors.Verify(() => failed = detector.Arrive("bad"), operation);

            // Assert
            Assert.That(((LifecycleGhost)failed.Root).Events, Is.EqualTo(new[] { "Prepared", "Unavailable" }));
        }

        /// <summary>Reentrant removal shuts the Ghost down in order at its current activation stage.</summary>
        /// <param name="duringUnityActivation">Whether removal starts during Unity activation.</param>
        [TestCase(false, TestName = "ReentrantRemoval_InAvailabilityHookSkipsUnityActivation")]
        [TestCase(true, TestName = "ReentrantRemoval_InEnableHookDeactivatesBeforeRemoval")]
        public void ReentrantRemoval_OrdersUnavailableDisableAndRemoved(bool duringUnityActivation)
        {
            // Arrange
            Detector detector = StartLifecycleDetector();
            LifecycleGhost ghost = (LifecycleGhost)detector.Arrive("one").Root;
            if (duringUnityActivation)
            {
                ghost.Enabling = () => _realm.RemoveAnchor("sdk");
            }
            else
            {
                ghost.BecomingAvailable = () => _realm.RemoveAnchor("sdk");
            }

            string[] expected = duringUnityActivation
                ? new[] { "Prepared", "Available", "Enabled", "Unavailable", "Disabled", "Removed" }
                : new[] { "Prepared", "Available", "Unavailable", "Removed" };

            // Act
            _realm.Update();

            // Assert
            Assert.That(ghost.Events, Is.EqualTo(expected));
        }

        /// <summary>Reentrant removal from preparation returns a removed Presence to the detector.</summary>
        [Test]
        public void PreparedRemoval_ReturnsRemovedHandle()
        {
            // Arrange
            Detector detector = StartLifecycleDetector();
            LifecycleGhost.Preparing = _ => _realm.RemoveAnchor("sdk");

            // Act
            Presence removed = detector.Arrive("one");

            // Assert
            Assert.That(removed.IsRemoved, Is.True);
        }

        /// <summary>Reentrant removal from preparation never calls the initializer.</summary>
        [Test]
        public void PreparedRemoval_SkipsInitializer()
        {
            // Arrange
            int initializations = 0;
            _realm.RegisterPresenceInitializer<LifecycleGhost>(TestKind, (presence, root) => initializations++);
            Detector detector = new Detector();
            _realm.GetOrCreateAnchor("sdk", detector);
            LifecycleGhost.Preparing = _ => _realm.RemoveAnchor("sdk");

            // Act
            detector.Arrive("one");

            // Assert
            Assert.That(initializations, Is.Zero);
        }

        /// <summary>Reentrant removal during processor cleanup waits for cleanup before terminal hooks.</summary>
        [Test]
        public void RemovalDuringBindingCleanup_DefersHooksUntilCleanupCompletes()
        {
            // Arrange
            Detector detector = StartLifecycleDetector(TimeSpan.FromMinutes(1));
            LifecycleGhost ghost = (LifecycleGhost)detector.Arrive("one").Root;
            CleanupFilter filter = ghost.gameObject.AddComponent<CleanupFilter>();
            _realm.Update();
            List<string> cleanup = new List<string>();
            filter.Resetting = () =>
            {
                cleanup.Add("reset started");
                _realm.RemoveAnchor("sdk");
                cleanup.Add("reset finished");
            };
            ghost.BecomingUnavailable = () => cleanup.Add("unavailable");
            ghost.Removing = () => cleanup.Add("removed");

            // Act
            detector.Lose("one");

            // Assert
            Assert.That(cleanup, Is.EqualTo(new[] { "reset started", "reset finished", "unavailable", "removed" }));
        }

        /// <summary>External destruction ends the managed root's lifecycle stage.</summary>
        [Test]
        public void ExternalDestruction_EndsManagedRootStage()
        {
            // Arrange
            Detector detector = StartLifecycleDetector();
            LifecycleGhost root = (LifecycleGhost)detector.Arrive("one").Root;
            _realm.Update();

            // Act
            DestroyRootAndUpdate(root);

            // Assert
            Assert.That(root.Stage, Is.EqualTo(GhostStage.Removed));
        }

        /// <summary>External destruction does not call lifecycle hooks on a destroyed component.</summary>
        [Test]
        public void ExternalDestruction_SkipsDestroyedComponentRemovalHook()
        {
            // Arrange
            Detector detector = StartLifecycleDetector();
            LifecycleGhost root = (LifecycleGhost)detector.Arrive("one").Root;
            _realm.Update();

            // Act
            DestroyRootAndUpdate(root);

            // Assert
            Assert.That(root.Events, Does.Not.Contain("Removed"));
        }

        private Detector StartLifecycleDetector(TimeSpan gracePeriod = default)
        {
            _realm.RegisterPresenceInitializer<LifecycleGhost>(TestKind, (presence, root) =>
                root.Trait<PipelinePositionTrait>().Bind(() => new Double3(7, 0, 0)));
            Detector detector = new Detector { DisappearanceGracePeriod = gracePeriod };
            _realm.GetOrCreateAnchor("sdk", detector);
            return detector;
        }

        private Func<LifecycleGhost> ArrangeFailedPreparation(out InvalidOperationException expected)
        {
            _realm.GetOrCreateAnchor("sdk");
            InvalidOperationException error = new InvalidOperationException("prepared hook failed");
            LifecycleGhost.Preparing = _ => throw error;
            expected = error;
            return () => _realm.Prepare<LifecycleGhost>("sdk", TestKind, "one");
        }

        private static Exception ObservePreparationFailure(Func<LifecycleGhost> prepare)
        {
            try
            {
                prepare();
                return null;
            }
            catch (InvalidOperationException failure)
            {
                return failure;
            }
        }

        private Detector ArrangeFailedAvailability(out LifecycleGhost bad, out LifecycleGhost healthy,
            out InvalidOperationException primary, bool failOnRemoval = false)
        {
            InvalidOperationException failure = new InvalidOperationException("available hook failed");
            primary = failure;
            LifecycleGhost.Preparing = root =>
            {
                if (root.Key.EntityId == "bad")
                {
                    root.BecomingAvailable = () => throw failure;
                    root.BecomingUnavailable = () => throw new InvalidOperationException("unavailable hook failed");
                    if (failOnRemoval)
                    {
                        root.Removing = () => throw new InvalidOperationException("removed hook failed");
                    }
                }
            };
            Detector detector = StartLifecycleDetector();
            bad = (LifecycleGhost)detector.Arrive("bad").Root;
            healthy = (LifecycleGhost)detector.Arrive("healthy").Root;
            return detector;
        }

        private void UpdateWithFailedAvailability()
        {
            ExpectedErrors.Verify(_realm.Update,
                "operation 'Ghost.OnAvailable'.*available hook failed",
                "operation 'Ghost.OnUnavailable'.*unavailable hook failed");
        }

        private void DestroyRootAndUpdate(LifecycleGhost root)
        {
            UnityEngine.Object.DestroyImmediate(root);
            _realm.Update();
        }
    }
}
