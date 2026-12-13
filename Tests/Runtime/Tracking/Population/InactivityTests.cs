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
            internal int Value;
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

            // Act and assert
            Assert.Throws<ArgumentOutOfRangeException>(() => detector.InactivityTimeout = TimeSpan.Zero);
            Assert.Throws<ArgumentOutOfRangeException>(() => detector.DisappearanceGracePeriod = TimeSpan.FromTicks(-1));

            // Arrange
            detector.InactivityTimeout = TimeSpan.FromSeconds(2);
            detector.DisappearanceGracePeriod = TimeSpan.FromSeconds(1);
            // Timeout settings cannot change while attached. Allow changes again after removal.
            Anchor anchor = _realm.GetOrCreateAnchor("sdk", detector);

            // Act and assert
            Assert.Throws<InvalidOperationException>(() => detector.InactivityTimeout = null);
            Assert.Throws<InvalidOperationException>(() => detector.DisappearanceGracePeriod = TimeSpan.Zero);

            // Act
            anchor.RemoveDetector(detector);
            detector.InactivityTimeout = null;
            detector.DisappearanceGracePeriod = TimeSpan.Zero;

            // Assert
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
                Assert.That(stale.IsAvailable, Is.True);

                // Act
                yield return AdvanceUntil(() => stale.IsRemoved);

                // Assert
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
        /// Observers receive a departure followed by a new arrival with the updated application data.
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
            ProbeGhost root = (ProbeGhost)presence.Root;
            _realm.Update();
            List<string> events = new List<string>();
            using (_realm.Query().Observe(ghost => events.Add("enter"), key => events.Add("leave")))
            {
                // Act. Stop during the grace period. Lookup still finds the object, but queries and the scene must hide it.
                yield return AdvanceUntil(() => !presence.IsAvailable);

                // Assert
                Assert.That(presence.IsRemoved, Is.False);
                Assert.That(root.gameObject.activeSelf, Is.False);

                // Act. Publishing the saved Ghost tells Emas it is still present. It does not need to be detected again.
                root.Value = 7;
                detector.PublishCached(root);
                _realm.Update();

                // Act and assert
                Assert.That(_realm.TryGetPresence(presence.Key, out Presence recovered), Is.True);
                Assert.That(recovered, Is.SameAs(presence));
                Assert.That(_realm.Query().Single(), Is.SameAs(root));
                Assert.That(root.Value, Is.EqualTo(7));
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

            // Act and assert
            Assert.That(presence.IsAvailable, Is.False);
            Assert.That(presence.IsRemoved, Is.False);
            Assert.That(_realm.Query().Count, Is.Zero);
            Assert.That(_realm.TryGetPresence(presence.Key, out Presence missing), Is.True);
            Assert.That(missing, Is.SameAs(presence));

            // Act and assert. Restore the object during grace, then let it disappear again until grace runs out.
            Assert.That(detector.Publish("one"), Is.SameAs(presence));

            // Act
            _realm.Update();

            // Assert
            Assert.That(_realm.Query().Single(), Is.SameAs(root));

            // Act
            detector.Lose("one");
            yield return AdvanceUntil(() => presence.IsRemoved);

            // Act and assert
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

            Assert.That(condition(), Is.True, "The public expiry transition did not complete within five seconds.");
        }
    }
}
