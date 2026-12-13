using System;
using NUnit.Framework;

namespace Emas.Tests
{
    /// <summary>Provides an isolated realm and test sources for Presence scenarios.</summary>
    public abstract class PresenceTestSetup
    {
        /// <summary>Represents an application-owned source with a position.</summary>
        protected sealed class PositionSdk : IDisposable
        {
            /// <summary>Stores the SDK position read by a trait.</summary>
            internal Double3 Position;

            /// <summary>Records disposal by the application.</summary>
            internal bool IsDisposed;

            /// <summary>Records disposal initiated by the application.</summary>
            public void Dispose()
            {
                IsDisposed = true;
            }
        }

        /// <summary>Stores values supplied by the test source.</summary>
        protected sealed class Reading
        {
            /// <summary>Stores the measured position.</summary>
            internal Double3 Position;

            /// <summary>Stores the measured articulation.</summary>
            internal int Articulation;

            /// <summary>Creates a reading with both measured values.</summary>
            /// <param name="position">The measured position.</param>
            /// <param name="articulation">The measured articulation.</param>
            internal Reading(Double3 position, int articulation)
            {
                Position = position;
                Articulation = articulation;
            }
        }

        /// <summary>Reports source arrivals and departures through the detector extension API.</summary>
        protected sealed class Detector : PresenceDetector
        {
            /// <summary>Stores an action to invoke when this detector starts.</summary>
            internal Action<Detector> Starting;

            /// <summary>Reports an entity with its source object.</summary>
            /// <param name="entityId">The entity ID.</param>
            /// <param name="source">The application-owned source.</param>
            /// <returns>The current presence for the entity.</returns>
            internal Presence Arrive(string entityId, object source)
            {
                return Detect(entityId, TrackedKind, source: source);
            }

            /// <summary>Reports that an entity disappeared.</summary>
            /// <param name="entityId">The entity ID.</param>
            internal void Lose(string entityId)
            {
                Disappear(TrackedKind, entityId);
            }

            /// <summary>Marks an existing root as published.</summary>
            /// <param name="ghost">The root to mark as published.</param>
            internal void PublishCached(IGhost ghost)
            {
                MarkPublished(ghost);
            }

            /// <summary>Reports an entity described only by metadata.</summary>
            /// <param name="entityId">The entity ID.</param>
            /// <param name="name">The displayed name.</param>
            /// <param name="capabilities">The capability types to publish.</param>
            /// <returns>The current presence for the entity.</returns>
            internal Presence PublishMetadata(string entityId, string name, params Type[] capabilities)
            {
                return Detect(entityId, TrackedKind, name, capabilities: capabilities);
            }

            /// <inheritdoc />
            protected override void OnStart()
            {
                Starting?.Invoke(this);
            }
        }

        /// <summary>Identifies entities published by the test detector.</summary>
        protected static readonly Kind TrackedKind = new Kind("tests.presence.pipeline");

        /// <summary>Gets the realm owned by this test.</summary>
        protected Realm TestRealm { get; private set; }

        /// <summary>Creates an isolated realm through its public constructor.</summary>
        [SetUp]
        public void SetUp()
        {
            TestRealm = new Realm();
            SpatialSetup.For(TestRealm).Timing.Playback = new SynchronousPlayback();
        }

        /// <summary>Releases the realm and its tracked objects.</summary>
        [TearDown]
        public void TearDown()
        {
            TestRealm.Dispose();
        }
    }
}
