using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Tests
{
    /// <summary>Specifies expiry and recovery using public detector settings and Unity time.</summary>
    public sealed class InactivityTests
    {
        private sealed class Probe : PresenceDetector
        {
            /// <summary>Publishes a test presence.</summary>
            /// <param name="id">The entity ID.</param>
            /// <returns>The resulting presence.</returns>
            internal Presence Publish(string id)
            {
                return Detect(id, TrackedKind);
            }

            /// <summary>Reports a cached root as published.</summary>
            /// <param name="ghost">The root to report.</param>
            internal void PublishCached(IGhost ghost)
            {
                MarkPublished(ghost);
            }

            /// <summary>Reports a test presence as missing.</summary>
            /// <param name="id">The entity ID.</param>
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

        /// <summary>An inactivity timeout must be greater than zero.</summary>
        [Test]
        public void InactivityTimeout_RejectsZero()
        {
            Probe detector = new Probe();

            Assert.Throws<ArgumentOutOfRangeException>(() => detector.InactivityTimeout = TimeSpan.Zero);
        }

        /// <summary>Disappearance grace cannot use a negative duration.</summary>
        [Test]
        public void DisappearanceGracePeriod_RejectsNegativeDuration()
        {
            Probe detector = new Probe();

            Assert.Throws<ArgumentOutOfRangeException>(() => detector.DisappearanceGracePeriod = TimeSpan.FromTicks(-1));
        }

        /// <summary>An attached detector cannot change its inactivity timeout.</summary>
        [Test]
        public void InactivityTimeout_RejectsChangesWhileAttached()
        {
            Probe detector = new Probe { InactivityTimeout = TimeSpan.FromSeconds(2) };
            _realm.GetOrCreateAnchor("sdk", detector);

            Assert.Throws<InvalidOperationException>(() => detector.InactivityTimeout = null);
        }

        /// <summary>An attached detector cannot change its disappearance grace.</summary>
        [Test]
        public void DisappearanceGracePeriod_RejectsChangesWhileAttached()
        {
            Probe detector = new Probe { DisappearanceGracePeriod = TimeSpan.FromSeconds(1) };
            _realm.GetOrCreateAnchor("sdk", detector);

            Assert.Throws<InvalidOperationException>(() => detector.DisappearanceGracePeriod = TimeSpan.Zero);
        }

        /// <summary>Detachment permits changes to inactivity timeout settings.</summary>
        [Test]
        public void InactivityTimeout_AllowsChangesAfterDetachment()
        {
            Probe detector = new Probe { InactivityTimeout = TimeSpan.FromSeconds(2) };
            Anchor anchor = _realm.GetOrCreateAnchor("sdk", detector);
            anchor.RemoveDetector(detector);

            detector.InactivityTimeout = null;

            Assert.That(detector.InactivityTimeout, Is.Null);
        }

        /// <summary>Detachment permits changes to disappearance grace settings.</summary>
        [Test]
        public void DisappearanceGracePeriod_AllowsChangesAfterDetachment()
        {
            Probe detector = new Probe { DisappearanceGracePeriod = TimeSpan.FromSeconds(1) };
            Anchor anchor = _realm.GetOrCreateAnchor("sdk", detector);
            anchor.RemoveDetector(detector);

            detector.DisappearanceGracePeriod = TimeSpan.Zero;

            Assert.That(detector.DisappearanceGracePeriod, Is.EqualTo(TimeSpan.Zero));
        }

        /// <summary>Inactivity expires a stale presence even while game time is paused.</summary>
        /// <returns>Unity frames while advancing the realm until expiry.</returns>
        [UnityTest]
        public IEnumerator Inactivity_ExpiresUsingUnscaledTime()
        {
            float previousTimeScale = Time.timeScale;
            try
            {
                Time.timeScale = 0;
                Presence stale = PublishExpiringPresence(out _);

                yield return AdvanceUntil(() => stale.IsRemoved);

                Assert.That(stale.IsRemoved, Is.True);
            }
            finally
            {
                Time.timeScale = previousTimeScale;
            }
        }

        /// <summary>A timed-out presence is removed from lookup.</summary>
        /// <returns>Unity frames while advancing the realm until expiry.</returns>
        [UnityTest]
        public IEnumerator Inactivity_RemovesStalePresenceFromLookup()
        {
            Presence stale = PublishExpiringPresence(out _);

            yield return AdvanceUntil(() => stale.IsRemoved);
            bool found = _realm.TryGetPresence(stale.Key, out _);

            Assert.That(found, Is.False);
        }

        /// <summary>Inactivity expiry keeps the publishing detector active.</summary>
        /// <returns>Unity frames while advancing the realm until expiry.</returns>
        [UnityTest]
        public IEnumerator Inactivity_KeepsDetectorActive()
        {
            Presence stale = PublishExpiringPresence(out Probe detector);

            yield return AdvanceUntil(() => stale.IsRemoved);

            Assert.That(detector.IsActive, Is.True);
        }

        /// <summary>A detector without a timeout retains its population when a timed presence expires.</summary>
        /// <returns>Unity frames while advancing the realm until expiry.</returns>
        [UnityTest]
        public IEnumerator Inactivity_RetainsUntimedPopulation()
        {
            Presence stale = PublishExpiringPresence(out _);
            Probe untimed = new Probe();
            _realm.GetOrCreateAnchor("untimed", untimed);
            Presence retained = untimed.Publish("retained");

            yield return AdvanceUntil(() => stale.IsRemoved);

            Assert.That(_realm.Query().Single(), Is.SameAs(retained.Root));
        }

        /// <summary>A cached report during grace makes the original root available again.</summary>
        /// <returns>Unity frames while waiting for the inactivity grace period.</returns>
        [UnityTest]
        public IEnumerator CachedPublication_RestoresOriginalRootDuringGrace()
        {
            Presence presence = PublishExpiringPresence(out Probe detector, TimeSpan.FromSeconds(2));
            Ghost root = presence.Root;
            yield return AdvanceUntil(() => !presence.IsAvailable);

            detector.PublishCached(root);
            _realm.Update();

            Assert.That(_realm.Query().Single(), Is.SameAs(root));
        }

        /// <summary>Observers receive a departure followed by an arrival after a cached report during grace.</summary>
        /// <returns>Unity frames while waiting for the inactivity grace period.</returns>
        [UnityTest]
        public IEnumerator CachedPublication_ReportsRecoveryDuringGrace()
        {
            Presence presence = PublishExpiringPresence(out Probe detector, TimeSpan.FromSeconds(2));
            Ghost root = presence.Root;
            List<string> events = new List<string>();
            using (_realm.Query().Observe(ghost => events.Add("enter"), key => events.Add("leave")))
            {
                yield return AdvanceUntil(() => !presence.IsAvailable);

                detector.PublishCached(root);
                _realm.Update();

                Assert.That(events, Is.EqualTo(new[] { "enter", "leave", "enter" }));
            }
        }

        /// <summary>A presence remains addressable while its root is hidden during disappearance grace.</summary>
        [Test]
        public void DisappearanceGrace_RetainsPresenceInLookup()
        {
            Presence presence = PublishGracePresence(out Probe detector);

            detector.Lose("one");
            bool found = _realm.TryGetPresence(presence.Key, out Presence missing);

            Assert.That((found, missing), Is.EqualTo((true, presence)));
        }

        /// <summary>The root is inactive during disappearance grace.</summary>
        [Test]
        public void DisappearanceGrace_HidesRoot()
        {
            Presence presence = PublishGracePresence(out Probe detector);
            Ghost root = presence.Root;

            detector.Lose("one");

            Assert.That(root.gameObject.activeSelf, Is.False);
        }

        /// <summary>The presence is unavailable while in disappearance grace.</summary>
        [Test]
        public void DisappearanceGrace_MakesPresenceUnavailable()
        {
            Presence presence = PublishGracePresence(out Probe detector);

            detector.Lose("one");

            Assert.That(presence.IsAvailable, Is.False);
        }

        /// <summary>Rediscovery during grace reuses the presence handle.</summary>
        [Test]
        public void DisappearanceGrace_RediscoveryReusesPresence()
        {
            Presence presence = PublishGracePresence(out Probe detector);
            detector.Lose("one");

            Presence recovered = detector.Publish("one");
            _realm.Update();

            Assert.That(recovered, Is.SameAs(presence));
        }

        /// <summary>Rediscovery during grace returns the original root to queries.</summary>
        [Test]
        public void DisappearanceGrace_RediscoveryRestoresOriginalRoot()
        {
            Presence presence = PublishGracePresence(out Probe detector);
            Ghost root = presence.Root;
            detector.Lose("one");

            detector.Publish("one");
            _realm.Update();

            Assert.That(_realm.Query().Single(), Is.SameAs(root));
        }

        /// <summary>An unreported presence is finally removed after its grace period.</summary>
        /// <returns>Unity frames while advancing the realm beyond grace.</returns>
        [UnityTest]
        public IEnumerator DisappearanceGrace_RemovesUnreportedPresence()
        {
            Presence presence = PublishGracePresence(out Probe detector);
            detector.Lose("one");

            yield return AdvanceUntil(() => presence.IsRemoved);

            Assert.That(presence.IsRemoved, Is.True);
        }

        /// <summary>The removed presence releases its root reference after grace.</summary>
        /// <returns>Unity frames while advancing the realm beyond grace.</returns>
        [UnityTest]
        public IEnumerator DisappearanceGrace_ReleasesRootAfterExpiry()
        {
            Presence presence = PublishGracePresence(out Probe detector);
            detector.Lose("one");

            yield return AdvanceUntil(() => presence.IsRemoved);

            Assert.That(presence.Root, Is.Null);
        }

        /// <summary>Lookup no longer finds the removed presence after grace.</summary>
        /// <returns>Unity frames while advancing the realm beyond grace.</returns>
        [UnityTest]
        public IEnumerator DisappearanceGrace_RemovesPresenceFromLookupAfterExpiry()
        {
            Presence presence = PublishGracePresence(out Probe detector);
            detector.Lose("one");

            yield return AdvanceUntil(() => presence.IsRemoved);
            bool found = _realm.TryGetPresence(presence.Key, out _);

            Assert.That(found, Is.False);
        }

        private Presence PublishExpiringPresence(out Probe detector, TimeSpan grace = default)
        {
            detector = new Probe
            {
                InactivityTimeout = TimeSpan.FromMilliseconds(100),
                DisappearanceGracePeriod = grace
            };
            _realm.GetOrCreateAnchor("sdk", detector);
            Presence presence = detector.Publish("stale");
            _realm.Update();
            return presence;
        }

        private Presence PublishGracePresence(out Probe detector)
        {
            detector = new Probe { DisappearanceGracePeriod = TimeSpan.FromMilliseconds(250) };
            _realm.GetOrCreateAnchor("sdk", detector);
            Presence presence = detector.Publish("one");
            _realm.Update();
            return presence;
        }

        private IEnumerator AdvanceUntil(Func<bool> condition)
        {
            // Wait for a public state transition instead of relying on frame duration.
            double deadline = Time.realtimeSinceStartupAsDouble + 5;
            while (!condition() && Time.realtimeSinceStartupAsDouble < deadline)
            {
                yield return null;
                _realm.Update();
            }
        }
    }
}
