using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Tests
{
    /// <summary>
    /// Specifies expiry and recovery visible to applications using detector timeout settings.
    /// Tests use the public Unity clock and wait for observable state changes rather than exact timestamps.
    /// </summary>
    public sealed class InactivityTests
    {
        private sealed class Probe : PresenceDetector
        {
            internal Presence Publish(string id)
            {
                return Detect(id, TrackedKind);
            }

            internal void PublishCached(IGhost ghost)
            {
                MarkPublished(ghost);
            }

            internal void Lose(string id)
            {
                Disappear(TrackedKind, id);
            }
        }

        private sealed class ProbeGhost : Ghost
        {
        }

        private static readonly Kind TrackedKind = new Kind("tests.expiry");
        private Realm _realm;

        /// <summary>Creates a public realm with an application-defined root type.</summary>
        [SetUp]
        public void SetUp()
        {
            _realm = new Realm();
            _realm.RegisterPresenceInitializer<ProbeGhost>(TrackedKind, (presence, root) => { });
        }

        /// <summary>Releases the detector population and its scene objects.</summary>
        [TearDown]
        public void TearDown()
        {
            _realm.Dispose();
        }

        /// <summary>
        /// Expiry settings reject invalid durations and cannot change during an active attachment.
        /// A detached detector can be configured again before reuse.
        /// </summary>
        [Test]
        public void ExpirySettings_RequireValidDurationsAndDetachedDetector()
        {
            // Arrange
            Probe detector = new Probe();

            // Act
            Exception zeroTimeout = Assert.Catch(() => detector.InactivityTimeout = TimeSpan.Zero);
            Exception negativeGrace = Assert.Catch(
                () => detector.DisappearanceGracePeriod = TimeSpan.FromTicks(-1));
            detector.InactivityTimeout = TimeSpan.FromSeconds(2);
            detector.DisappearanceGracePeriod = TimeSpan.FromSeconds(1);
            // Timeout settings cannot change while attached. Allow changes again after removal.
            Anchor anchor = _realm.GetOrCreateAnchor("sdk", detector);

            Exception attachedTimeout = Assert.Catch(() => detector.InactivityTimeout = null);
            Exception attachedGrace = Assert.Catch(
                () => detector.DisappearanceGracePeriod = TimeSpan.Zero);

            anchor.RemoveDetector(detector);
            detector.InactivityTimeout = null;
            detector.DisappearanceGracePeriod = TimeSpan.Zero;

            // Assert
            Assert.That(zeroTimeout, Is.TypeOf<ArgumentOutOfRangeException>());
            Assert.That(negativeGrace, Is.TypeOf<ArgumentOutOfRangeException>());
            Assert.That(attachedTimeout, Is.TypeOf<InvalidOperationException>());
            Assert.That(attachedGrace, Is.TypeOf<InvalidOperationException>());
            Assert.That(detector.InactivityTimeout, Is.Null);
            Assert.That(detector.DisappearanceGracePeriod, Is.EqualTo(TimeSpan.Zero));
        }

        /// <summary>
        /// Pausing Unity game time does not retain stale SDK data. A detector without an inactivity timeout
        /// keeps its population while a timed detector's silent entity is removed.
        /// </summary>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator Inactivity_UsesUnscaledTimeAndLeavesUntimedEntitiesAvailable()
        {
            // Arrange
            float previousTimeScale = Time.timeScale;
            try
            {
                // Pause game time. Detector timeouts must still use real time.
                Time.timeScale = 0;
                Probe timed = new Probe { InactivityTimeout = TimeSpan.FromMilliseconds(100) };
                Probe untimed = new Probe();
                _realm.GetOrCreateAnchor("sdk", timed, untimed);
                Presence stale = timed.Publish("stale");
                Presence retained = untimed.Publish("retained");
                _realm.Update();

                // Act
                yield return AdvanceUntil(() => stale.IsRemoved);

                // Assert
                Assert.That(stale.IsRemoved, Is.True);
                Assert.That(_realm.TryGetPresence(stale.Key, out Presence ignored), Is.False);
                Assert.That(_realm.Query().Single(), Is.SameAs(retained.Root));
                Assert.That(timed.IsActive, Is.True);
            }
            finally
            {
                Time.timeScale = previousTimeScale;
            }
        }

        /// <summary>
        /// Applications updating a cached root can resume it during grace without replacing its identity.
        /// Observers receive a departure followed by a new arrival.
        /// </summary>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator CachedPublication_RestoresPresenceDuringGrace()
        {
            // Arrange
            Probe detector = new Probe
            {
                InactivityTimeout = TimeSpan.FromMilliseconds(100),
                DisappearanceGracePeriod = TimeSpan.FromSeconds(2)
            };
            _realm.GetOrCreateAnchor("sdk", detector);
            Presence presence = detector.Publish("one");
            Ghost root = presence.Root;
            _realm.Update();
            List<string> events = new List<string>();
            using (_realm.Query().Observe(ghost => events.Add("enter"), key => events.Add("leave")))
            {
                // Act. Stop during the grace period. Lookup still finds the object, but queries and the scene must hide it.
                yield return AdvanceUntil(() => !presence.IsAvailable);

                bool wasRetained = !presence.IsRemoved && !root.gameObject.activeSelf;

                // Refresh the cached root without another detection report.
                detector.PublishCached(root);
                _realm.Update();

                // Assert
                Assert.That(wasRetained, Is.True);
                Assert.That(_realm.TryGetPresence(presence.Key, out Presence recovered), Is.True);
                Assert.That(recovered, Is.SameAs(presence));
                Assert.That(_realm.Query().Single(), Is.SameAs(root));
                Assert.That(events, Is.EqualTo(new[] { "enter", "leave", "enter" }));
            }
        }

        /// <summary>
        /// A disappearing entity remains addressable during grace and can be detected again with the same handle.
        /// If it stays missing, the public lookup and handle eventually report final removal.
        /// </summary>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator DisappearanceGrace_AllowsRediscoveryThenRemovesUnreportedEntity()
        {
            // Arrange
            Probe detector = new Probe { DisappearanceGracePeriod = TimeSpan.FromMilliseconds(250) };
            _realm.GetOrCreateAnchor("sdk", detector);
            Presence presence = detector.Publish("one");
            Ghost root = presence.Root;
            _realm.Update();

            // Act
            detector.Lose("one");
            bool availableWhileMissing = presence.IsAvailable;
            bool foundWhileMissing = _realm.TryGetPresence(presence.Key, out Presence missing);

            // Restore the object during grace, then let a second disappearance run past grace.
            Presence recovered = detector.Publish("one");
            _realm.Update();
            IGhost recoveredRoot = _realm.Query().Single();

            detector.Lose("one");
            yield return AdvanceUntil(() => presence.IsRemoved);

            // Assert
            Assert.That(availableWhileMissing, Is.False);
            Assert.That(foundWhileMissing, Is.True);
            Assert.That(missing, Is.SameAs(presence));
            Assert.That(recovered, Is.SameAs(presence));
            Assert.That(recoveredRoot, Is.SameAs(root));
            Assert.That(presence.IsRemoved, Is.True);
            Assert.That(presence.Root, Is.Null);
            Assert.That(_realm.TryGetPresence(presence.Key, out Presence ignored), Is.False);
            Assert.That(_realm.Query().Count, Is.Zero);
        }

        private IEnumerator AdvanceUntil(Func<bool> condition)
        {
            // Wait for the expected state change instead of guessing how long one frame takes.
            double deadline = Time.realtimeSinceStartupAsDouble + 5;
            while (!condition() && Time.realtimeSinceStartupAsDouble < deadline)
            {
                yield return null;
                _realm.Update();
            }
        }
    }
}
