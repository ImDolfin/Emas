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

        /// <summary>Availability observes initialized data before activation, and removal follows deactivation.</summary>
        [Test]
        public void Hooks_ObserveDataBeforeActivationAndTerminalRemoval()
        {
            // Arrange. Record the data and Unity state visible inside the lifecycle callbacks.
            Double3 positionOnAvailable = default;
            bool activeOnAvailable = true;
            bool activeOnArrival = false;
            _realm.RegisterPresenceInitializer<LifecycleGhost>(TestKind, (presence, root) =>
                root.Trait<PipelinePositionTrait>().Bind(() => new Double3(7, 0, 0)));
            Detector detector = new Detector();
            _realm.GetOrCreateAnchor("sdk", detector);
            LifecycleGhost ghost = _realm.Prepare<LifecycleGhost>("sdk", TestKind, "one");
            ghost.BecomingAvailable = () =>
            {
                positionOnAvailable = ghost.GetRequired<Spatial>().Position;
                activeOnAvailable = ghost.gameObject.activeSelf;
            };

            using (_realm.Query().OnAvailable(root => activeOnArrival = ((Ghost)root).gameObject.activeSelf))
            {
                // Act. Run one lifetime from discovery through terminal removal.
                Presence presence = detector.Arrive("one");
                _realm.Update();
                _realm.RemoveAnchor("sdk");

                // Assert. Each callback observes the expected stage of the same lifetime.
                Assert.That(positionOnAvailable, Is.EqualTo(new Double3(7, 0, 0)));
                Assert.That(activeOnAvailable, Is.False);
                Assert.That(activeOnArrival, Is.True);
                Assert.That(ghost.Events, Is.EqualTo(new[]
                    { "Prepared", "Available", "Enabled", "Unavailable", "Disabled", "Removed" }));
                Assert.That(presence.IsRemoved, Is.True);
            }
        }

        /// <summary>A failed preparation removes its root and leaves the identity free for a new lifetime.</summary>
        [Test]
        public void PreparedFailure_RollsBackBeforeRetry()
        {
            // Arrange. Make the first preparation fail.
            _realm.GetOrCreateAnchor("sdk");
            LifecycleGhost failed = null;
            InvalidOperationException error = new InvalidOperationException("prepared hook failed");
            LifecycleGhost.Preparing = root =>
            {
                failed = root;
                throw error;
            };

            // Act. Let the preparation fail, then retry after removing the failing hook.
            InvalidOperationException actual = Assert.Throws<InvalidOperationException>(
                () => _realm.Prepare<LifecycleGhost>("sdk", TestKind, "one"));
            bool foundAfterFailure = _realm.TryGetGhost(new Key("sdk", TestKind, "one"), out _);
            LifecycleGhost.Preparing = null;
            LifecycleGhost prepared = _realm.Prepare<LifecycleGhost>("sdk", TestKind, "one");

            // Assert
            Assert.That(actual, Is.SameAs(error));
            Assert.That(foundAfterFailure, Is.False);
            Assert.That(failed.LastError, Is.SameAs(error));
            Assert.That(failed.Events, Is.EqualTo(new[] { "Prepared", "Removed" }));
            Assert.That(prepared, Is.Not.SameAs(failed));
        }

        /// <summary>Later cleanup errors do not replace the first lifecycle failure or interrupt removal.</summary>
        [Test]
        public void HookFailures_RetainPrimaryErrorThroughRemoval()
        {
            // Arrange. Inject failures into the root's availability and cleanup hooks.
            InvalidOperationException primary = new InvalidOperationException("available hook failed");
            LifecycleGhost.Preparing = root =>
            {
                if (root.Key.EntityId == "bad")
                {
                    root.BecomingAvailable = () => throw primary;
                    root.BecomingUnavailable = () => throw new InvalidOperationException("unavailable hook failed");
                    root.Removing = () => throw new InvalidOperationException("removed hook failed");
                }
            };
            _realm.RegisterPresenceInitializer<LifecycleGhost>(TestKind, (presence, root) =>
                root.Trait<PipelinePositionTrait>().Bind(() => new Double3(2, 0, 0)));
            Detector detector = new Detector();
            _realm.GetOrCreateAnchor("sdk", detector);
            Presence failedPresence = detector.Arrive("bad");
            LifecycleGhost bad = (LifecycleGhost)failedPresence.Root;
            LifecycleGhost healthy = (LifecycleGhost)detector.Arrive("healthy").Root;

            // Act. Process the failed arrival and remove its Anchor.
            ExpectedErrors.Verify(_realm.Update,
                "operation 'Ghost.OnAvailable'.*available hook failed",
                "operation 'Ghost.OnUnavailable'.*unavailable hook failed");
            GhostStage healthyStage = healthy.Stage;
            detector.Arrive("bad");
            _realm.Update();
            ExpectedErrors.Verify(() => _realm.RemoveAnchor("sdk"), "operation 'Ghost.OnRemoved'.*removed hook failed");

            // Assert. The failed hook was not retried and terminal cleanup kept its original error.
            Assert.That(healthyStage, Is.EqualTo(GhostStage.Available));
            Assert.That(bad.Events, Is.EqualTo(new[] { "Prepared", "Available", "Unavailable", "Removed" }));
            Assert.That(bad.LastError, Is.SameAs(primary));
            Assert.That(failedPresence.IsRemoved, Is.True);
        }

        /// <summary>A failure before activation cleans up an unavailable root without running availability hooks.</summary>
        /// <param name="failDuringPreparation">Whether preparation fails before initialization can run.</param>
        [TestCase(true)]
        [TestCase(false)]
        public void PreAvailabilityFailures_RunUnavailableCleanupWithoutAvailable(bool failDuringPreparation)
        {
            // Arrange. Fail at the selected point before activation.
            int initializations = 0;
            _realm.RegisterPresenceInitializer<LifecycleGhost>(TestKind, (presence, root) =>
            {
                initializations++;
                throw new InvalidOperationException("initializer failed");
            });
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
            LifecycleGhost root = (LifecycleGhost)failed.Root;
            Assert.That(root.Stage, Is.EqualTo(GhostStage.Unavailable));
            Assert.That(root.Events, Is.EqualTo(new[] { "Prepared", "Unavailable" }));
            Assert.That(initializations, Is.EqualTo(failDuringPreparation ? 0 : 1));
        }

        /// <summary>Reentrant removal shuts the Ghost down in order at its current activation stage.</summary>
        /// <param name="duringUnityActivation">True for Unity activation, false for the available hook.</param>
        [TestCase(false)]
        [TestCase(true)]
        public void ReentrantRemoval_OrdersUnavailableDisableAndRemoved(bool duringUnityActivation)
        {
            // Arrange. Choose which activation callback removes the owning Anchor.
            _realm.RegisterPresenceInitializer<LifecycleGhost>(TestKind, (presence, root) =>
            {
            });
            Detector detector = new Detector();
            _realm.GetOrCreateAnchor("sdk", detector);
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
            bool activeOnRemoval = true;
            ghost.Removing = () => activeOnRemoval = ghost.gameObject.activeSelf;

            // Act
            _realm.Update();

            // Assert
            Assert.That(ghost.Events, Is.EqualTo(expected));
            Assert.That(activeOnRemoval, Is.False);
            Assert.That(ghost.Stage, Is.EqualTo(GhostStage.Removed));
        }

        /// <summary>
        /// Reentrant prepared removal returns a removed Presence without initializing or claiming a replacement lifetime.
        /// </summary>
        [Test]
        public void PreparedRemoval_ReturnsRemovedHandleWithoutRunningTheInitializer()
        {
            // Arrange. Remove the Anchor before the preparation hook can finish.
            int initializations = 0;
            _realm.RegisterPresenceInitializer<LifecycleGhost>(TestKind, (presence, root) => initializations++);
            LifecycleGhost captured = null;
            LifecycleGhost.Preparing = root =>
            {
                captured = root;
                _realm.RemoveAnchor("sdk");
            };
            Detector detector = new Detector();
            _realm.GetOrCreateAnchor("sdk", detector);

            // Act. Detect the entity that starts preparation.
            Presence removed = detector.Arrive("one");

            // Assert. The detector returns a removed handle, and initialization never runs.
            Assert.That(removed.IsRemoved, Is.True);
            Assert.That(removed.Root, Is.Null);
            Assert.That(initializations, Is.Zero);
            Assert.That(captured.Stage, Is.EqualTo(GhostStage.Removed));
            CollectionAssert.AreEqual(new[] { "Prepared", "Removed" }, captured.Events);
            Assert.That(_realm.TryGetGhost(removed.Key, out IGhost absent), Is.False);
        }

        /// <summary>
        /// Reentrant removal during processor cleanup waits until all cleanup returns before delivering terminal lifecycle
        /// hooks.
        /// </summary>
        [Test]
        public void RemovalDuringBindingCleanup_DefersHooksUntilCleanupCompletes()
        {
            // Arrange. Trigger Anchor removal from inside the filter's cleanup callback.
            _realm.RegisterPresenceInitializer<LifecycleGhost>(TestKind, (presence, root) =>
            {
            });
            Detector detector = new Detector { DisappearanceGracePeriod = TimeSpan.FromMinutes(1) };
            _realm.GetOrCreateAnchor("sdk", detector);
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

            // Act. Report the Ghost as disappeared.
            detector.Lose("one");

            // Assert. The filter finishes cleanup before the deferred lifecycle hooks.
            CollectionAssert.AreEqual(new[] { "reset started", "reset finished", "unavailable", "removed" }, cleanup);
            Assert.That(ghost.Stage, Is.EqualTo(GhostStage.Removed));
            Assert.That(ghost.gameObject.activeSelf, Is.False);
        }

        /// <summary>
        /// External destruction ends the managed stage while a later detection creates a fresh root; destroyed components
        /// receive no removal hook.
        /// </summary>
        [Test]
        public void ExternalDestruction_EndsTheStageWithoutCallingADestroyedComponent()
        {
            // Arrange. Make an existing Ghost available before destroying its component externally.
            _realm.RegisterPresenceInitializer<LifecycleGhost>(TestKind, (presence, root) =>
            {
            });
            Detector detector = new Detector();
            _realm.GetOrCreateAnchor("sdk", detector);
            Presence oldPresence = detector.Arrive("one");
            LifecycleGhost oldRoot = (LifecycleGhost)oldPresence.Root;
            _realm.Update();

            // Act. Destroy the component and update the Realm.
            UnityEngine.Object.DestroyImmediate(oldRoot);
            _realm.Update();

            // Assert. Tracking removes the handle without calling the destroyed component.
            Assert.That(oldRoot.Stage, Is.EqualTo(GhostStage.Removed));
            Assert.That(oldRoot.Anchor, Is.Null);
            Assert.That(oldRoot.Events, Does.Not.Contain("Removed"));
            Assert.That(oldPresence.IsRemoved, Is.True);

        }
    }
}
