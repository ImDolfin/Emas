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

        /// <summary>Releases the setup and all tracking it owns.</summary>
        [TearDown]
        public void TearDown()
        {
            UnityEngine.Object.DestroyImmediate(_host);
        }

        /// <summary>
        /// Enabling, disabling, restarting and destroying the adapter changes only its own optional frame slot.
        /// </summary>
        [Test]
        public void ComponentLifetime_RebindsFramesAndPreservesLiveOriginEdits()
        {
            // Arrange
            _host = new GameObject("framed realm");
            _host.SetActive(false);
            RealmSetup setup = _host.AddComponent<RealmSetup>();
            ReferenceFrameSetup component = _host.AddComponent<ReferenceFrameSetup>();
            _host.SetActive(true);
            setup.StartRealm();
            ReferenceFrame frame = component.Frame;
            frame.Position = new Double3(100, 0, 0);
            Realm first = setup.Realm;
            SpatialRuntime firstRuntime = SpatialSetup.For(first);
            firstRuntime.Timing.Playback = new SynchronousPlayback();
            Source source = new Source();
            first.GetOrCreateAnchor("source", source);
            Ghost root = source.Arrive();
            root.gameObject.AddComponent<Spatial>().SetCartesianPosition(new Double3(105, 0, 0));

            first.Update();
            float initialPosition = root.transform.position.x;

            // Act. Change the frame component's lifetime across two Realms.
            component.enabled = false;
            ReferenceFrame disabledFrame = first.ReferenceFrame;
            first.Update();
            float disabledPosition = root.transform.position.x;

            component.enabled = true;
            ReferenceFrame enabledFrame = first.ReferenceFrame;
            first.Update();
            float enabledPosition = root.transform.position.x;

            setup.StopRealm();
            Exception oldRealmError = Assert.Catch(() => SpatialSetup.For(first));
            Exception oldRuntimeError = Assert.Catch(firstRuntime.Update);
            setup.StartRealm();
            SpatialSetup.For(setup.Realm).Timing.Playback = new SynchronousPlayback();
            ReferenceFrame restartedFrame = setup.Realm.ReferenceFrame;
            Source replacement = new Source();
            setup.Realm.GetOrCreateAnchor("source", replacement);
            Ghost next = replacement.Arrive();
            next.gameObject.AddComponent<Spatial>().SetCartesianPosition(new Double3(107, 0, 0));
            setup.Realm.Update();
            float restartedPosition = next.transform.position.x;

            UnityEngine.Object.DestroyImmediate(component);
            setup.Realm.Update();

            // Assert
            Assert.That(new[] { initialPosition, enabledPosition }, Is.All.EqualTo(5).Within(0.001));
            Assert.That(disabledFrame, Is.Null);
            Assert.That(disabledPosition, Is.EqualTo(105).Within(0.001));
            Assert.That(oldRealmError, Is.TypeOf<ObjectDisposedException>());
            Assert.That(oldRuntimeError, Is.TypeOf<ObjectDisposedException>());
            Assert.That(setup.Realm, Is.Not.SameAs(first));
            Assert.That(new[] { enabledFrame, restartedFrame }, Is.All.SameAs(frame));
            Assert.That(restartedPosition, Is.EqualTo(7).Within(0.001));
            Assert.That(setup.Realm.ReferenceFrame, Is.Null);
            Assert.That(next.transform.position.x, Is.EqualTo(107).Within(0.001));
        }
    }
}
