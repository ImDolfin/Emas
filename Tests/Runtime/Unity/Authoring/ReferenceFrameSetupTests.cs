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

        /// <summary>Disabling the frame adapter restores direct placement for retained Cartesian input.</summary>
        [Test]
        public void DisableFrame_RestoresDirectUnityPlacement()
        {
            // Arrange
            RealmSetup setup = StartFramedRealm(out ReferenceFrameSetup component);
            Ghost root = PublishPosition(setup.Realm, 105);
            setup.Realm.Update();

            // Act
            component.enabled = false;
            setup.Realm.Update();

            // Assert
            Assert.That(root.transform.position.x, Is.EqualTo(105).Within(0.001));
        }

        /// <summary>Restart binds the existing frame and retains its live origin configuration.</summary>
        [Test]
        public void RestartRealm_UsesFrameWithLiveOrigin()
        {
            // Arrange
            RealmSetup setup = StartFramedRealm(out _);
            setup.StopRealm();

            // Act
            setup.StartRealm();
            Ghost next = PublishPosition(setup.Realm, 107);
            setup.Realm.Update();

            // Assert
            Assert.That(next.transform.position.x, Is.EqualTo(7).Within(0.001));
        }

        private RealmSetup StartFramedRealm(out ReferenceFrameSetup component)
        {
            _host = new GameObject("framed realm");
            _host.SetActive(false);
            RealmSetup setup = _host.AddComponent<RealmSetup>();
            component = _host.AddComponent<ReferenceFrameSetup>();
            _host.SetActive(true);
            setup.StartRealm();
            component.Frame.Position = new Double3(100, 0, 0);
            return setup;
        }

        private static Ghost PublishPosition(Realm realm, double x)
        {
            SpatialSetup.For(realm).Timing.Playback = new SynchronousPlayback();
            Source source = new Source();
            realm.GetOrCreateAnchor("source", source);
            Ghost root = source.Arrive();
            root.gameObject.AddComponent<Spatial>().SetCartesianPosition(new Double3(x, 0, 0));
            return root;
        }
    }
}
