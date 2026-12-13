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

        /// <summary>
        /// Hooks bracket fresh data and activation, skip metadata/rebinding noise, and repeat only availability after grace
        /// recovery.
        /// </summary>
        [Test]
        public void Hooks_BracketDataActivationRecoveryAndFinalRemoval()
        {
            // Arrange. Record lifecycle hooks, data readiness, and query arrivals.
            int initializations = 0;
            int arrivals = 0;
            _realm.RegisterPresenceInitializer<LifecycleGhost>(TestKind, (presence, root) =>
            {
                initializations++;
                root.Trait<PipelinePositionTrait>().Bind(() => new Double3(7, 0, 0));
            });
            Detector detector = new Detector { DisappearanceGracePeriod = TimeSpan.FromMinutes(1) };
            Anchor anchor = _realm.GetOrCreateAnchor("sdk", detector);
            LifecycleGhost.Preparing = root =>
            {
                Assert.That(root.Stage, Is.EqualTo(GhostStage.Prepared));
                Assert.That(root.IsAvailable, Is.False);
                Assert.That(root.gameObject.activeSelf, Is.False);
                Assert.That(root.Anchor, Is.SameAs(anchor));
                Assert.That(root.Trait<PipelinePositionTrait>(), Is.Not.Null);
                Assert.That(_realm.TryGetGhost(root.Key, out IGhost current), Is.True);
                Assert.That(current, Is.SameAs(root));
                root.BecomingAvailable = () =>
                {
                    Assert.That(root.Stage, Is.EqualTo(GhostStage.Available));
                    Assert.That(root.IsAvailable, Is.True);
                    Assert.That(root.gameObject.activeSelf, Is.False);
                    Assert.That(root.GetRequired<Spatial>().Position, Is.EqualTo(new Double3(7, 0, 0)));
                    Assert.That(root.transform.position, Is.EqualTo(new Vector3(7, 0, 0)));
                };
                root.BecomingUnavailable = () =>
                {
                    Assert.That(root.Stage, Is.EqualTo(GhostStage.Unavailable));
                    Assert.That(root.IsAvailable, Is.False);
                };
                root.Removing = () =>
                {
                    Assert.That(root.Stage, Is.EqualTo(GhostStage.Removed));
                    Assert.That(root.Anchor, Is.Null);
                    Assert.That(root.gameObject.activeSelf, Is.False);
                    Assert.That(_realm.TryGetGhost(root.Key, out IGhost ignored), Is.False);
                    Assert.That(root.Trait<PipelinePositionTrait>(), Is.Not.Null);
                };
            };

            // Act and assert. A prepared root reports its hook before source discovery.
            LifecycleGhost ghost = _realm.Prepare<LifecycleGhost>("sdk", TestKind, "one");
            Assert.That(_realm.TryGetPresence(ghost.Key, out Presence absent), Is.False);
            CollectionAssert.AreEqual(new[] { "Prepared" }, ghost.Events);
            Presence presence = detector.Arrive("one");
            Assert.That(presence.Root, Is.SameAs(ghost));

            // Arrange. Subscribe before processing the first detector report.
            using (_realm.Query().OnAvailable(root =>
            {
                Assert.That(root.Stage, Is.EqualTo(GhostStage.Available));
                Assert.That(ghost.Events[ghost.Events.Count - 1], Is.EqualTo("Enabled"));
                arrivals++;
            }))
            {
                // Act. Flush the first pending detection.
                _realm.Update();

                // Assert. The arrival follows activation and ready trait data.
                CollectionAssert.AreEqual(new[] { "Prepared", "Available", "Enabled" }, ghost.Events);
                Assert.That(arrivals, Is.EqualTo(1));

                // Metadata and a new weak source may replace bindings without another availability transition.
                object replacementSource = new object();
                detector.Arrive("one", replacementSource, "Renamed", new Variant("alternate"));
                _realm.Update();
                Assert.That(initializations, Is.EqualTo(2));
                Assert.That(ghost.Events.Count, Is.EqualTo(3));

                // Act and assert. Disappearance keeps the Ghost on the original Anchor during grace.
                detector.Lose("one");
                Assert.That(ghost.Stage, Is.EqualTo(GhostStage.Unavailable));
                Assert.That(ghost.Anchor, Is.SameAs(anchor));
                CollectionAssert.AreEqual(new[] { "Prepared", "Available", "Enabled", "Unavailable", "Disabled" }, ghost.Events);

                // Act and assert. Rediscovery activates the retained Ghost and reports a new arrival.
                detector.Arrive("one", replacementSource);
                _realm.Update();
                Assert.That(arrivals, Is.EqualTo(2));
                CollectionAssert.AreEqual(
                    new[] { "Prepared", "Available", "Enabled", "Unavailable", "Disabled", "Available", "Enabled" },
                    ghost.Events);
                GC.KeepAlive(replacementSource);
            }

            // Act. Remove the owning Anchor.
            _realm.RemoveAnchor("sdk");

            // Assert. Final removal follows unavailability and deactivation.
            CollectionAssert.AreEqual(
                new[]
                {
                    "Prepared",
                    "Available",
                    "Enabled",
                    "Unavailable",
                    "Disabled",
                    "Available",
                    "Enabled",
                    "Unavailable",
                    "Disabled",
                    "Removed"
                },
                ghost.Events);
            Assert.That(presence.IsRemoved, Is.True);
            Assert.That(presence.Root, Is.Null);
        }

        /// <summary>
        /// An unowned preparation error propagates and rolls back only its root; prepared-only removal skips unavailable.
        /// </summary>
        [Test]
        public void PreparedFailure_RollsBackAndPermitsFreshPreparation()
        {
            // Arrange. Make the preparation hook fail and retain the failing root for inspection.
            _realm.GetOrCreateAnchor("sdk");
            LifecycleGhost failed = null;
            InvalidOperationException error = new InvalidOperationException("prepared hook failed");
            LifecycleGhost.Preparing = root =>
            {
                failed = root;
                throw error;
            };

            // Act. Attempt preparation and capture the error.
            InvalidOperationException actual = Assert.Throws<InvalidOperationException>(
                () => _realm.Prepare<LifecycleGhost>("sdk", TestKind, "one"));

            // Assert. Rollback ends the root's lifetime and leaves the key free.
            Assert.That(actual, Is.SameAs(error));
            Assert.That(_realm.TryGetGhost(new Key("sdk", TestKind, "one"), out IGhost absent), Is.False);
            Assert.That(failed.Stage, Is.EqualTo(GhostStage.Removed));
            Assert.That(failed.LastError, Is.SameAs(error));
            CollectionAssert.AreEqual(new[] { "Prepared", "Removed" }, failed.Events);

            // Act and assert. A later preparation for the same key gets a new root.
            LifecycleGhost.Preparing = null;
            LifecycleGhost prepared = _realm.Prepare<LifecycleGhost>("sdk", TestKind, "one");
            Assert.That(prepared, Is.Not.SameAs(failed));
            Assert.That(prepared.Stage, Is.EqualTo(GhostStage.Prepared));
            _realm.RemoveAnchor("sdk");
            CollectionAssert.AreEqual(new[] { "Prepared", "Removed" }, prepared.Events);
        }

        /// <summary>
        /// Lifecycle failures retain the primary entity error, do not repeat failed hooks, and cannot stop sibling roots or
        /// terminal cleanup.
        /// </summary>
        [Test]
        public void HookFailures_IsolateTheEntityAndFinishCleanup()
        {
            // Arrange. Inject failures into one Ghost's availability and removal hooks.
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

            // Act. Trigger the availability failure.
            ExpectedErrors.Verify(_realm.Update,
                "operation 'Ghost.OnAvailable'.*available hook failed",
                "operation 'Ghost.OnUnavailable'.*unavailable hook failed");

            // Assert. The affected Ghost is unavailable, while the healthy sibling and source continue.
            Assert.That(detector.IsActive, Is.True);
            Assert.That(detector.LastError, Is.Null);
            Assert.That(bad.Stage, Is.EqualTo(GhostStage.Unavailable));
            Assert.That(bad.LastError, Is.SameAs(primary));
            Assert.That(failedPresence.LastError, Is.SameAs(primary));
            Assert.That(healthy.Stage, Is.EqualTo(GhostStage.Available));
            CollectionAssert.AreEqual(new[] { "Prepared", "Available", "Unavailable" }, bad.Events);
            detector.Arrive("bad");
            _realm.Update();
            Assert.That(bad.Events.Count, Is.EqualTo(3));

            // Act and assert. Final cleanup preserves the original error when removal also fails.
            ExpectedErrors.Verify(() => _realm.RemoveAnchor("sdk"), "operation 'Ghost.OnRemoved'.*removed hook failed");
            Assert.That(bad.Stage, Is.EqualTo(GhostStage.Removed));
            Assert.That(bad.LastError, Is.SameAs(primary));
            Assert.That(failedPresence.IsRemoved, Is.True);
            CollectionAssert.AreEqual(new[] { "Prepared", "Available", "Unavailable", "Removed" }, bad.Events);
        }

        /// <summary>
        /// Failures before initial availability enter Unavailable cleanup and keep healthy source publications running.
        /// </summary>
        [Test]
        public void PreAvailabilityFailures_RunUnavailableCleanupWithoutAvailable()
        {
            // Arrange. Inject separate preparation and initialization failures.
            int initializations = 0;
            _realm.RegisterPresenceInitializer<LifecycleGhost>(TestKind, (presence, root) =>
            {
                initializations++;
                if (presence.Key.EntityId == "init-bad")
                {
                    throw new InvalidOperationException("initializer failed");
                }
            });
            LifecycleGhost.Preparing = root =>
            {
                if (root.Key.EntityId == "bad")
                {
                    throw new InvalidOperationException("detected prepared failure");
                }
            };
            Detector detector = new Detector();
            _realm.GetOrCreateAnchor("sdk", detector);
            Presence bad = null;

            // Act and assert. A detected preparation failure runs unavailable cleanup before initialization.
            ExpectedErrors.Verify(() => bad = detector.Arrive("bad"), "operation 'Ghost.OnPrepared'.*detected prepared failure");
            LifecycleGhost failed = (LifecycleGhost)bad.Root;
            Assert.That(failed.Stage, Is.EqualTo(GhostStage.Unavailable));
            CollectionAssert.AreEqual(new[] { "Prepared", "Unavailable" }, failed.Events);
            Assert.That(initializations, Is.Zero);

            // Act and assert. An initialization failure also skips availability.
            Presence initializationFailure = null;
            ExpectedErrors.Verify(
                () => initializationFailure = detector.Arrive("init-bad"),
                "operation 'Initialize Ghost'.*initializer failed");
            LifecycleGhost uninitialized = (LifecycleGhost)initializationFailure.Root;
            Assert.That(uninitialized.Stage, Is.EqualTo(GhostStage.Unavailable));
            CollectionAssert.AreEqual(new[] { "Prepared", "Unavailable" }, uninitialized.Events);

            // Act and assert. Another entity can still become available.
            LifecycleGhost healthy = (LifecycleGhost)detector.Arrive("healthy").Root;
            _realm.Update();
            Assert.That(healthy.Stage, Is.EqualTo(GhostStage.Available));
            Assert.That(initializations, Is.EqualTo(2));
            Assert.That(detector.IsActive, Is.True);
        }

        /// <summary>
        /// Removal requested during a Ghost hook or Unity activation completes hooks in order and never activates a removed
        /// lifetime again.
        /// </summary>
        [Test]
        public void ReentrantRemoval_OrdersUnavailableDisableAndRemoved()
        {
            // Arrange. Remove the Anchor from the Ghost's availability hook.
            _realm.RegisterPresenceInitializer<LifecycleGhost>(TestKind, (presence, root) =>
            {
            });
            Detector detector = new Detector();
            _realm.GetOrCreateAnchor("sdk", detector);
            LifecycleGhost duringHook = (LifecycleGhost)detector.Arrive("hook").Root;
            duringHook.BecomingAvailable = () => _realm.RemoveAnchor("sdk");

            // Act. Run the removal during the hook.
            _realm.Update();

            // Assert. Cleanup completes without activating the removed Ghost.
            CollectionAssert.AreEqual(new[] { "Prepared", "Available", "Unavailable", "Removed" }, duringHook.Events);
            Assert.That(duringHook.Stage, Is.EqualTo(GhostStage.Removed));
            Assert.That(duringHook.gameObject.activeSelf, Is.False);

            // Arrange. Move the same removal into Unity activation for a new attachment.
            Detector restarted = new Detector();
            _realm.GetOrCreateAnchor("sdk", restarted);
            LifecycleGhost duringActivation = (LifecycleGhost)restarted.Arrive("activation").Root;
            duringActivation.Enabling = () => _realm.RemoveAnchor("sdk");
            duringActivation.Removing = () => Assert.That(duringActivation.gameObject.activeSelf, Is.False);

            // Act. Run an update that triggers removal during activation.
            _realm.Update();

            // Assert. Removal callbacks observe the root already disabled.
            CollectionAssert.AreEqual(
                new[] { "Prepared", "Available", "Enabled", "Unavailable", "Disabled", "Removed" },
                duringActivation.Events);
            Assert.That(_realm.Ghosts.Count, Is.Zero);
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

            // Act and assert. A later report prepares a fresh root for the same identity.
            Presence replacement = detector.Arrive("one");
            Assert.That(replacement, Is.Not.SameAs(oldPresence));
            Assert.That(replacement.Root.Stage, Is.EqualTo(GhostStage.Prepared));
        }
    }
}
