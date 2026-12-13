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

        private static readonly string[] MarkerChecks = { "Available", "Position", "Heading" };

        /// <summary>Registers the geographic initializer before the detector publishes its first marker.</summary>
        /// <param name="check">The marker property to verify.</param>
        /// <returns>Unity frames while the geographic pose is processed.</returns>
        [UnityTest]
        public IEnumerator Build_PublishesGeographicMarker([ValueSource(nameof(MarkerChecks))] string check)
        {
            // Arrange
            GeographicDetector detector = new GeographicDetector();
            using (Realm realm = BuildGeographicRealm(detector))
            {
                // Act
                Presence marker = detector.Marker;
                yield return ProcessMarker(realm, marker);

                // Assert
                switch (check)
                {
                    case "Available":
                        Assert.That(marker.IsAvailable, Is.True, marker.LastError?.ToString());
                        break;
                    case "Position":
                        Assert.That(Vector3.Distance(marker.Root.transform.position, Vector3.up * 10), Is.LessThan(0.001f));
                        break;
                    case "Heading":
                        Assert.That(Vector3.Angle(marker.Root.transform.forward, Vector3.right), Is.LessThan(0.01f));
                        break;
                    default:
                        throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
                }
            }
        }

        /// <summary>The test detector removes its marker through normal tracking.</summary>
        /// <returns>Unity frames while the initial marker is processed.</returns>
        [UnityTest]
        public IEnumerator Remove_WithdrawsPublishedMarker()
        {
            // Arrange
            GeographicDetector detector = new GeographicDetector();
            using (Realm realm = BuildGeographicRealm(detector))
            {
                yield return ProcessMarker(realm, detector.Marker);

                // Act
                detector.Remove(MarkerKind, MarkerId);
                realm.Update();

                // Assert
                Assert.That(realm.Query().OfKind(MarkerKind).Count, Is.Zero);
            }
        }

        /// <summary>Build propagates the failure from detector startup.</summary>
        [Test]
        public void Build_PropagatesDetectorStartupFailure()
        {
            FailingDetector failing = new FailingDetector();
            TestRealmBuilder builder = FailingBuilder(new TestDetector(), failing, _ => { });

            Exception error = TryBuild(builder);

            Assert.That(error, Is.SameAs(failing.Failure));
        }

        /// <summary>Failed builds release both attempted and completed detector attachments.</summary>
        /// <param name="failed">Whether to observe the failing detector.</param>
        [TestCase(false, TestName = "BuildFailure_DetachesEarlierDetector")]
        [TestCase(true, TestName = "BuildFailure_DetachesFailingDetector")]
        public void BuildFailure_DetachesDetector(bool failed)
        {
            TestDetector first = new TestDetector();
            FailingDetector failing = new FailingDetector();
            TestRealmBuilder builder = FailingBuilder(first, failing, _ => { });

            Exception error = TryBuild(builder);
            if (error == null)
            {
                throw new InvalidOperationException("The failing detector did not reject startup.");
            }

            Assert.That((failed ? failing : first).IsAttached, Is.False);
        }

        /// <summary>Failed builds dispose the partially configured Realm.</summary>
        [Test]
        public void BuildFailure_DisposesPartialRealm()
        {
            Realm partial = null;
            TestRealmBuilder builder = FailingBuilder(new TestDetector(), new FailingDetector(), realm => partial = realm);

            Exception error = TryBuild(builder);
            if (error == null || partial == null)
            {
                throw new InvalidOperationException("The build did not fail after configuring the Realm.");
            }

            Assert.Throws<ObjectDisposedException>(() => partial.GetOrCreateAnchor("late"));
        }

        private static Realm BuildGeographicRealm(GeographicDetector detector)
        {
            return new TestRealmBuilder()
                .AddAnchor("test", detector)
                .AddInitializer(MarkerKind, new GeographicInitializer())
                .ConfigureRealm(value => value.ReferenceFrame = new ReferenceFrame
                {
                    Space = ReferenceSpace.Geographic,
                    GeographicPosition = new GeoPosition(52.52, 13.405, 45)
                })
                .Build();
        }

        private static IEnumerator ProcessMarker(Realm realm, Presence marker)
        {
            for (int frame = 0; frame < 60 && !marker.IsAvailable && marker.LastError == null; frame++)
            {
                realm.Update();
                yield return null;
            }
        }

        private static TestRealmBuilder FailingBuilder(TestDetector first, FailingDetector failing, Action<Realm> configure)
        {
            return new TestRealmBuilder()
                .ConfigureRealm(configure)
                .AddAnchor("first", first)
                .AddAnchor("second", failing);
        }

        private static Exception TryBuild(TestRealmBuilder builder)
        {
            try
            {
                using (builder.Build())
                {
                    return null;
                }
            }
            catch (Exception error)
            {
                return error;
            }
        }
    }
}
