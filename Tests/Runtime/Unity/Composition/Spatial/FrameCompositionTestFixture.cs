using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Supplies deterministic timing and tracked roots for frame composition contracts.</summary>
    public abstract class FrameCompositionTestFixture
    {
        /// <summary>Publishes the roots used to test local and shared composition.</summary>
        protected sealed class Source : PresenceDetector
        {
            /// <summary>Publishes a root with Spatial.</summary>
            /// <param name="id">The source identity.</param>
            /// <returns>The tracked root.</returns>
            internal Ghost Arrive(string id)
            {
                return GetOrCreate<Root>(id, EntityKind);
            }

            /// <summary>Publishes a root that supplies data during preparation.</summary>
            /// <param name="id">The source identity.</param>
            /// <returns>The tracked root.</returns>
            internal Ghost ArrivePrepared(string id)
            {
                return GetOrCreate<PreparedRoot>(id, EntityKind);
            }

            /// <summary>Publishes a root that permits Spatial to be added later.</summary>
            /// <param name="id">The source identity.</param>
            /// <returns>The tracked root.</returns>
            internal Ghost ArriveBare(string id)
            {
                return GetOrCreate<Ghost>(id, new Kind("frame.bare"));
            }

            /// <summary>Removes one current source identity.</summary>
            /// <param name="id">The source identity.</param>
            internal void Leave(string id)
            {
                Disappear(EntityKind, id);
            }
        }

        /// <summary>Provides deterministic time for frame processing.</summary>
        protected internal sealed class TestClock : ITimeSource
        {
            /// <summary>Gets or sets the deterministic monotonic test clock.</summary>
            public double ElapsedTime { get; set; } = 100;

            /// <summary>Gets paired UTC without reading Unity time.</summary>
            public Timestamp UtcTime => Timestamp.FromSeconds(1800000000 + ElapsedTime);
        }

        [RequireComponent(typeof(Spatial))]
        private sealed class Root : Ghost
        {
        }

        [RequireComponent(typeof(Spatial))]
        private sealed class PreparedRoot : Ghost
        {
            /// <summary>Supplies an untimed first observation before composition registration.</summary>
            protected override void OnPrepared()
            {
                Spatial spatial = GetComponent<Spatial>();
                spatial.SetCartesianPosition(new Double3(10, 0, 0));
                spatial.SetCartesianVelocity(new Double3(4, 0, 0));
                gameObject.AddComponent<Extrapolation>().MaximumExtrapolation = 1;
            }
        }

        /// <summary>Identifies the tracked roots that are eligible to supply frames.</summary>
        protected static readonly Kind EntityKind = new Kind("frame.entity");

        /// <summary>Gets the realm under test.</summary>
        protected Realm Realm { get; private set; }

        /// <summary>Gets the deterministic clock used by the realm.</summary>
        protected TestClock Clock { get; private set; }

        /// <summary>Creates a Realm using a deterministic provider.</summary>
        [SetUp]
        public void SetUp()
        {
            Clock = new TestClock();
            Realm = new Realm(Clock);
            SpatialSetup.For(Realm).Timing.Playback = new SynchronousPlayback();
        }

        /// <summary>Releases tracking and any remaining scene parents.</summary>

        [TearDown]
        public void TearDown()
        {
            Realm.Dispose();
            AfterRealmDisposed();
        }

        /// <summary>Releases scene objects held by the derived fixture after realm disposal.</summary>
        protected virtual void AfterRealmDisposed()
        {
        }

        /// <summary>Publishes Cartesian position and rotation with the same timestamp.</summary>
        /// <param name="root">The tracked root with a Spatial component.</param>
        /// <param name="position">The Cartesian position.</param>
        /// <param name="rotation">The source rotation.</param>
        /// <param name="time">The observation time, or null to use receipt time.</param>
        protected static void SetPose(Ghost root, Double3 position, Quaternion rotation, Timestamp? time = null)
        {
            Spatial spatial = root.GetComponent<Spatial>();
            spatial.SetCartesianPosition(position, time);
            spatial.SetSourceRotation(rotation, time);
        }

        /// <summary>Checks the presented Unity world position.</summary>
        /// <param name="transform">The presented transform.</param>
        /// <param name="expected">The expected world position.</param>
        /// <param name="tolerance">The upper bound on the error in meters.</param>
        protected static void AssertPosition(Transform transform, Vector3 expected, float tolerance = 0.001f)
        {
            Assert.That(Vector3.Distance(transform.position, expected), Is.LessThan(tolerance));
        }
    }
}
