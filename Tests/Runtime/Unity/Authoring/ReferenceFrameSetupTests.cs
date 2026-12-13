using System;
using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Verifies automatic authored frame ownership across component and Realm lifetimes.</summary>
    public sealed class ReferenceFrameSetupTests
    {
        private sealed class Source : PresenceDetector
        {
            /// <summary>Publishes a root whose position is supplied after preparation.</summary>
            /// <returns>The tracked root.</returns>
            internal Ghost Arrive()
            {
                return GetOrCreate<Ghost>("entity", new Kind("setup.frame"));
            }
        }

        private GameObject _host;
        private RealmSetup _setup;
        private ReferenceFrameSetup _component;
        private ReferenceFrame _frame;

        /// <summary>Starts a Realm with an authored reference and a live origin edit.</summary>
        [SetUp]
        public void SetUp()
        {
            _host = new GameObject("framed realm");
            _host.SetActive(false);
            _setup = _host.AddComponent<RealmSetup>();
            _component = _host.AddComponent<ReferenceFrameSetup>();
            _host.SetActive(true);
            _setup.StartRealm();
            _frame = _component.Frame;
            _frame.Position = new Double3(100, 0, 0);
        }

        /// <summary>Releases the setup and all tracking it owns.</summary>
        [TearDown]
        public void TearDown()
        {
            UnityEngine.Object.DestroyImmediate(_host);
        }

        /// <summary>A live origin edit affects presented positions before and after the component is re-enabled.</summary>
        /// <param name="reenable">Whether to disable and re-enable the component before updating.</param>
        [TestCase(false, TestName = "AuthoredFrame_UsesLiveOriginEdit")]
        [TestCase(true, TestName = "ReenabledFrame_RetainsLiveOriginEdit")]
        public void AuthoredFrame_PresentsRelativePosition(bool reenable)
        {
            Realm realm = _setup.Realm;
            Ghost entity = Publish(realm, 105);
            if (reenable)
            {
                _component.enabled = false;
                _component.enabled = true;
            }

            realm.Update();

            Assert.That(entity.transform.position.x, Is.EqualTo(5).Within(0.001));
        }

        /// <summary>Disabling the frame component releases the Realm frame slot.</summary>
        [Test]
        public void Disable_ClearsFrameSlot()
        {
            _component.enabled = false;

            Assert.That(_setup.Realm.ReferenceFrame, Is.Null);
        }

        /// <summary>Disabling the frame restores frame-free presentation.</summary>
        [Test]
        public void Disable_PresentsAbsolutePosition()
        {
            Realm realm = _setup.Realm;
            Ghost entity = Publish(realm, 105);
            realm.Update();

            _component.enabled = false;
            realm.Update();

            Assert.That(entity.transform.position.x, Is.EqualTo(105).Within(0.001));
        }

        /// <summary>Re-enabling the frame component reinstalls the authored frame.</summary>
        [Test]
        public void Reenable_ReinstallsAuthoredFrame()
        {
            _component.enabled = false;

            _component.enabled = true;

            Assert.That(_setup.Realm.ReferenceFrame, Is.SameAs(_frame));
        }

        /// <summary>Stopping the setup disposes its Realm.</summary>
        [Test]
        public void Stop_DisposesRealm()
        {
            Realm old = _setup.Realm;

            _setup.StopRealm();

            Assert.Throws<ObjectDisposedException>(() => SpatialSetup.For(old));
        }

        /// <summary>Stopping the setup disposes the Realm's spatial runtime.</summary>
        [Test]
        public void Stop_DisposesSpatialRuntime()
        {
            SpatialRuntime old = SpatialSetup.For(_setup.Realm);

            _setup.StopRealm();

            Assert.Throws<ObjectDisposedException>(old.Update);
        }

        /// <summary>Restarting the setup creates a new Realm.</summary>
        [Test]
        public void Restart_CreatesNewRealm()
        {
            Realm old = _setup.Realm;

            Restart();

            Assert.That(_setup.Realm, Is.Not.SameAs(old));
        }

        /// <summary>Restarting the setup installs the same authored frame on the new Realm.</summary>
        [Test]
        public void Restart_ReinstallsAuthoredFrame()
        {
            Restart();

            Assert.That(_setup.Realm.ReferenceFrame, Is.SameAs(_frame));
        }

        /// <summary>Restarting preserves the component's live origin edit.</summary>
        [Test]
        public void Restart_RetainsLiveOriginEdit()
        {
            Restart();
            Realm realm = _setup.Realm;
            Ghost entity = Publish(realm, 107);

            realm.Update();

            Assert.That(entity.transform.position.x, Is.EqualTo(7).Within(0.001));
        }

        /// <summary>Destroying the frame component releases its frame slot.</summary>
        [Test]
        public void Destroy_ClearsFrameSlot()
        {
            UnityEngine.Object.DestroyImmediate(_component);

            Assert.That(_setup.Realm.ReferenceFrame, Is.Null);
        }

        /// <summary>Destroying the frame component restores frame-free presentation.</summary>
        [Test]
        public void Destroy_PresentsAbsolutePosition()
        {
            Realm realm = _setup.Realm;
            Ghost entity = Publish(realm, 107);
            realm.Update();

            UnityEngine.Object.DestroyImmediate(_component);
            realm.Update();

            Assert.That(entity.transform.position.x, Is.EqualTo(107).Within(0.001));
        }

        private void Restart()
        {
            _setup.StopRealm();
            _setup.StartRealm();
        }

        private static Ghost Publish(Realm realm, double x)
        {
            SpatialSetup.For(realm).Timing.Playback = new SynchronousPlayback();
            Source source = new Source();
            realm.GetOrCreateAnchor("source", source);
            Ghost entity = source.Arrive();
            entity.gameObject.AddComponent<Spatial>().SetCartesianPosition(new Double3(x, 0, 0));
            return entity;
        }
    }
}
