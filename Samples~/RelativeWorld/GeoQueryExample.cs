using System;
using System.Collections.Generic;
using UnityEngine;

namespace Emas.RelativeWorld
{
    /// <summary>Queries the sample's cars and bird and observes parked-car membership.</summary>
    /// <remarks>Queries read available Ghosts independently of their views and range.</remarks>
    public sealed class GeoQueryExample : MonoBehaviour
    {
        [Tooltip("Tracking setup supplying the Realm observed by these queries.")]
        [SerializeField]
        private RealmSetup _setup;

        [Tooltip("Anchor containing the reference car, parked cars and bird.")]
        [SerializeField]
        private AnchorSetup _anchor;

        private readonly HashSet<Key> _parkedCars = new HashSet<Key>();
        private Realm _observedRealm;

        private Query _carQuery;
        private Query _parkedCarQuery;
        private Query _originQuery;
        private Query _birdQuery;

        private IDisposable _parkedCarSubscription;

        /// <summary>Gets the current number of available car Ghosts, including the driving reference.</summary>
        /// <value>A freshly evaluated count in this setup's Realm and Anchor, independently of view or range state.</value>
        public int AvailableCarCount => _carQuery == null ? 0 : _carQuery.Count;

        /// <summary>Gets the number of parked-car identities maintained by paired query callbacks.</summary>
        /// <value>The observed target-variant count; zero when disabled or after observation stops.</value>
        public int ParkedCarCount => _parkedCars.Count;

        /// <summary>Gets an available bird with the root Spatial contract, when one has arrived.</summary>
        /// <value>A matching Ghost or null; no result ordering is guaranteed.</value>
        public IGhost Bird => _birdQuery == null ? null : _birdQuery.FirstOrDefault();

        /// <summary>Gets the SDK-observed ECEF chord distance between the bird and the driving reference in metres.</summary>
        /// <value>The raw-pose separation in metres, or null until both available roots have position observations.</value>
        /// <remarks>The sample captures both raw poses together, before extrapolation and smoothing.</remarks>
        public double? BirdDistanceMeters
        {
            get
            {
                IGhost origin = _originQuery == null ? null : _originQuery.FirstOrDefault();
                IGhost bird = Bird;

                if (origin == null || bird == null || !origin.TryGet<Spatial>(out Spatial originSpatial)
                    || !bird.TryGet<Spatial>(out Spatial birdSpatial) || !originSpatial.HasPosition || !birdSpatial.HasPosition)
                {
                    return null;
                }

                return Double3.Distance(originSpatial.Position, birdSpatial.Position);
            }
        }

        private void Update()
        {
            Realm realm = _setup == null || _anchor == null ? null : _setup.Realm;

            if (ReferenceEquals(realm, _observedRealm))
            {
                return;
            }

            // Restarting replaces the Realm. Dispose old subscriptions before subscribing to the new Realm.
            StopObserving();

            if (realm != null)
            {
                StartObserving(realm);
            }
        }

        private void OnDisable()
        {
            StopObserving();
        }

        private void StartObserving(Realm realm)
        {
            _observedRealm = realm;

            // Variant filters create new queries and leave the full car query available for counts.
            _carQuery = realm.Query().InAnchor(_anchor.Id).OfKind(GeoSource.Kind).With<Spatial>();
            _parkedCarQuery = _carQuery.WithVariant(new Variant(GeoSource.TargetVariantId));
            _originQuery = _carQuery.WithVariant(new Variant(GeoSource.OriginVariantId));
            _birdQuery = realm.Query().InAnchor(_anchor.Id).OfKind(GeoSource.BirdKind).With<Spatial>();

            // Observe can report current matches immediately. Departures use keys even after a Ghost is destroyed.
            _parkedCarSubscription = _parkedCarQuery.Observe(
                ghost => _parkedCars.Add(ghost.Key), key => _parkedCars.Remove(key));
        }

        private void StopObserving()
        {
            _parkedCarSubscription?.Dispose();
            _parkedCarSubscription = null;
            _observedRealm = null;
            _carQuery = null;
            _parkedCarQuery = null;
            _originQuery = null;
            _birdQuery = null;

            // Disposing the subscription does not report departures, so clear this component's saved matches.
            _parkedCars.Clear();
        }

        [ContextMenu("Log queried parked cars")]
        private void LogParkedCars()
        {
            if (_parkedCarQuery == null)
            {
                return;
            }

            foreach (IGhost ghost in _parkedCarQuery)
            {
                if (ghost.TryGet<Spatial>(out Spatial spatial) && spatial.HasPosition)
                {
                    Debug.Log(ghost.Key + ": " + GeoPosition.FromEarthCentered(spatial.Position), this);
                }
            }
        }

        private void OnGUI()
        {
            GUI.Label(new Rect(16f, 16f, 900f, 24f),
                "Available cars: " + AvailableCarCount + "    Parked cars: " + ParkedCarCount);
            double? distance = BirdDistanceMeters;
            GUI.Label(new Rect(16f, 40f, 900f, 24f),
                distance.HasValue ? "Bird separation: " + distance.Value.ToString("F1") + " m" : "Waiting for bird position");
        }
    }
}
