using System;
using System.Collections;
using Emas.Testing;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Tests.Samples
{
    /// <summary>Exercises the public Emas testing library from a consuming Unity project.</summary>
    public sealed class TestingLibraryTests
    {
        private sealed class GeographicDetector : TestDetector
        {
            /// <summary>Gets the test reading in WGS84 coordinates.</summary>
            internal GeoPosition Position { get; } = new GeoPosition(52.52, 13.405, 55);

            /// <summary>Gets the marker reported when this detector starts.</summary>
            internal Presence Marker { get; private set; }

            /// <summary>Reports a marker with geographic source data.</summary>
            protected override void OnStart()
            {
                Marker = Publish(MarkerId, MarkerKind, this);
            }
        }

        private sealed class GeographicInitializer : TestInitializer<Ghost>
        {
            /// <summary>Sets the test pose supplied by the detector.</summary>
            /// <param name="presence">The marker's reported Presence.</param>
            /// <param name="ghost">The marker's Ghost.</param>
            protected override void Initialize(Presence presence, Ghost ghost)
            {
                GeographicDetector source = (GeographicDetector)presence.Source;
                Spatial spatial = ghost.GetComponent<Spatial>();
                if (spatial == null)
                {
                    spatial = ghost.gameObject.AddComponent<Spatial>();
                }

                spatial.SetGeographicPosition(source.Position);
                spatial.SetGeographicRotation(90, 0, 0);
            }
        }

        private sealed class FailingDetector : TestDetector
        {
            /// <summary>Gets the failure raised during startup.</summary>
            internal InvalidOperationException Failure { get; } = new InvalidOperationException("Test detector startup failed.");

            /// <summary>Rejects startup after an earlier detector has attached to the Realm.</summary>
            protected override void OnStart()
            {
                throw Failure;
            }
        }

        private const string MarkerId = "marker-1";
        private static readonly Kind MarkerKind = new Kind("test.marker");

        /// <summary>Registers the geographic initializer before the detector publishes its first marker.</summary>
        /// <returns>Unity frames while the geographic pose is processed.</returns>
        [UnityTest]
        public IEnumerator Build_PublishesGeographicMarkerThroughNormalTracking()
        {
            // Arrange
            GeographicDetector detector = new GeographicDetector();

            // Act. Build the Realm, then remove the marker after its first processed pose.
            using (Realm realm = new TestRealmBuilder()
                .AddAnchor("test", detector)
                .AddInitializer(MarkerKind, new GeographicInitializer())
                .ConfigureRealm(value => value.ReferenceFrame = new ReferenceFrame
                {
                    Space = ReferenceSpace.Geographic,
                    GeographicPosition = new GeoPosition(52.52, 13.405, 45)
                })
                .Build())
            {
                Presence marker = detector.Marker;
                for (int frame = 0; frame < 60 && !marker.IsAvailable && marker.LastError == null; frame++)
                {
                    realm.Update();
                    yield return null;
                }

                bool available = marker.IsAvailable;
                string error = marker.LastError?.ToString();
                Transform root = marker.Root.transform;
                Vector3 position = root.position;
                Vector3 direction = root.forward;
                detector.Remove(MarkerKind, MarkerId);
                realm.Update();

                // Assert
                Assert.That(available, Is.True, error);
                Assert.That(Vector3.Distance(position, Vector3.up * 10), Is.LessThan(0.001f));
                Assert.That(Vector3.Angle(direction, Vector3.right), Is.LessThan(0.01f));
                Assert.That(realm.Query().OfKind(MarkerKind).Count, Is.Zero);
            }
        }

        /// <summary>Releases earlier Anchor attachments when a later detector rejects startup.</summary>
        [Test]
        public void Build_FailedDetectorStartupDisposesPartialRealm()
        {
            // Arrange
            TestDetector detector = new TestDetector();
            FailingDetector failing = new FailingDetector();
            Realm partial = null;
            TestRealmBuilder builder = new TestRealmBuilder()
                .ConfigureRealm(realm => partial = realm)
                .AddAnchor("first", detector)
                .AddAnchor("second", failing);

            // Act. Try the failing build and attempt to attach to the released Realm.
            Exception startup = Assert.Catch(() => builder.Build());
            Exception disposed = Assert.Catch(() => partial.GetOrCreateAnchor("late"));

            // Assert
            Assert.That(startup, Is.SameAs(failing.Failure));
            Assert.That(detector.IsAttached, Is.False);
            Assert.That(failing.IsAttached, Is.False);
            Assert.That(disposed, Is.TypeOf<ObjectDisposedException>());
        }
    }
}
