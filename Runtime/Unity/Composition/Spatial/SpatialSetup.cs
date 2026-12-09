using System;
using System.Collections.Generic;

namespace Emas
{
    /// <summary>Connects tracking hosts and identities to the spatial runtime's public contracts.</summary>
    public static class SpatialSetup
    {
        private static readonly Dictionary<Realm, TrackingSpatialAdapter> Adapters =
            new Dictionary<Realm, TrackingSpatialAdapter>();

        /// <summary>Gets the spatial runtime composed for an existing Realm.</summary>
        /// <param name="realm">The tracking owner.</param>
        /// <returns>The owner's shared spatial runtime and timing configuration.</returns>
        /// <exception cref="ArgumentNullException">The Realm is null.</exception>
        /// <exception cref="ObjectDisposedException">The Realm was disposed.</exception>
        public static SpatialRuntime For(Realm realm)
        {
            return Adapter(realm).Runtime;
        }

        /// <summary>Creates a host-independent source port for a tracked identity.</summary>
        /// <param name="realm">The Realm resolving the identity.</param>
        /// <param name="key">The complete tracked identity, which may not exist yet.</param>
        /// <returns>A stable source that follows replacement roots with that identity.</returns>
        /// <exception cref="ArgumentException">The identity is incomplete.</exception>
        /// <exception cref="ArgumentNullException">The Realm is null.</exception>
        /// <exception cref="ObjectDisposedException">The Realm was disposed.</exception>
        public static ISpatialSource Source(Realm realm, Key key)
        {
            if (string.IsNullOrEmpty(key.AnchorId) || !key.Kind.IsValid || string.IsNullOrEmpty(key.EntityId))
            {
                throw new ArgumentException("A complete source identity is required.", nameof(key));
            }
            return Adapter(realm).Source(key);
        }

        /// <summary>Synchronizes optional host references before a detector can start.</summary>
        /// <param name="realm">The configured tracking owner.</param>
        internal static void Synchronize(Realm realm)
        {
            Adapter(realm).SynchronizeFrames();
        }

        /// <summary>Assigns the tracking provider before an attached component accepts its first observation.</summary>
        /// <param name="spatial">The locally owned observation component.</param>
        internal static void Initialize(Spatial spatial)
        {
            Ghost root = spatial.Ghost;
            if (root == null || root.Anchor == null || root.Anchor.Realm.IsDisposed)
            {
                return;
            }
            Adapter(root.Anchor.Realm).Initialize(spatial);
        }

        /// <summary>Constructs the shared runtime and tracking-owned phase adapter.</summary>
        /// <param name="realm">The newly constructed owner.</param>
        /// <param name="timeSource">The provider used by tracking.</param>
        internal static void Connect(Realm realm, ITimeSource timeSource)
        {
            Adapters.Add(realm, new TrackingSpatialAdapter(realm, timeSource));
        }

        /// <summary>Releases only the adapter belonging to a disposed Realm.</summary>
        /// <param name="realm">The disposed owner.</param>
        internal static void Disconnect(Realm realm)
        {
            Adapters.Remove(realm);
        }

        /// <summary>Collects completed spatial results for live Realms without advancing their input cycle.</summary>
        internal static void CollectCompleted()
        {
            foreach (Realm realm in RealmRegistry.Snapshot())
            {
                realm.CollectCompletedSpatial();
            }
        }

        /// <summary>Collects an existing owner's output under its finalization guard.</summary>
        /// <param name="realm">The guarded tracking owner.</param>
        internal static void CollectCompleted(Realm realm)
        {
            if (Adapters.TryGetValue(realm, out TrackingSpatialAdapter adapter))
            {
                adapter.CollectCompleted();
            }
        }

        /// <summary>Copies source identities that establish the shared reference before other entity packets.</summary>
        /// <param name="realm">The tracking owner.</param>
        /// <param name="destination">The reusable reference-first key list.</param>
        internal static void CopyPriorityKeys(Realm realm, List<Key> destination)
        {
            Adapter(realm).CopyPriorityKeys(destination);
        }

        private static TrackingSpatialAdapter Adapter(Realm realm)
        {
            if (realm == null)
            {
                throw new ArgumentNullException(nameof(realm));
            }
            realm.ThrowIfDisposed();
            return Adapters[realm];
        }
    }
}
