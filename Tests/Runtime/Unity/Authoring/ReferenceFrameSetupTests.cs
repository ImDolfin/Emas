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

            // Act
            first.Update();

            // Assert
            Assert.That(root.transform.position.x, Is.EqualTo(5).Within(0.001));

            // Act and assert. Disable the frame and project directly.
            component.enabled = false;
            Assert.That(first.ReferenceFrame, Is.Null);
            first.Update();
            Assert.That(root.transform.position.x, Is.EqualTo(105).Within(0.001));

            // Act and assert. Re-enable the frame and recover its edited origin.
            component.enabled = true;
            Assert.That(first.ReferenceFrame, Is.SameAs(frame));
            Assert.That(frame.Position, Is.EqualTo(new Double3(100, 0, 0)));
            first.Update();
            Assert.That(root.transform.position.x, Is.EqualTo(5).Within(0.001));

            // Act and assert. Stop the Realm and verify disposal.
            setup.StopRealm();
            Assert.Throws<ObjectDisposedException>(() => SpatialSetup.For(first));
            Assert.Throws<ObjectDisposedException>(firstRuntime.Update);

            // Act and assert. Restart the Realm and project with the same edited origin.
            setup.StartRealm();
            Assert.That(setup.Realm, Is.Not.SameAs(first));
            SpatialSetup.For(setup.Realm).Timing.Playback = new SynchronousPlayback();
            Assert.That(setup.Realm.ReferenceFrame, Is.SameAs(frame));
            Assert.That(frame.Position, Is.EqualTo(new Double3(100, 0, 0)));
            Source replacement = new Source();
            setup.Realm.GetOrCreateAnchor("source", replacement);
            Ghost next = replacement.Arrive();
            next.gameObject.AddComponent<Spatial>().SetCartesianPosition(new Double3(107, 0, 0));
            setup.Realm.Update();
            Assert.That(next.transform.position.x, Is.EqualTo(7).Within(0.001));

            // Act and assert. Destroy the frame component and project directly again.
            UnityEngine.Object.DestroyImmediate(component);
            Assert.That(setup.Realm.ReferenceFrame, Is.Null);
            setup.Realm.Update();
            Assert.That(next.transform.position.x, Is.EqualTo(107).Within(0.001));
        }
    }
}
