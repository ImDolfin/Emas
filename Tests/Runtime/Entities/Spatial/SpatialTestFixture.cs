using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Owns the isolated Realm, test entities and shared pose assertions for spatial tests.</summary>
    public abstract class SpatialTestFixture
    {
        /// <summary>Stores application-specific articulation on the test Ghost.</summary>
        protected sealed class TestGhost : Ghost
        {
            /// <summary>Gets or sets the non-spatial value published alongside poses.</summary>
            internal float Articulation
            {
                get; set;
            }
        }

        /// <summary>Uses half of the estimated velocity and angular rate in consumer strategy tests.</summary>
        protected sealed class HalfSpeedExtrapolation : IExtrapolationStrategy
        {
            /// <summary>Receives the position context supplied to prediction.</summary>
            internal Action<ExtrapolationContext> PositionObserved;
            /// <summary>Receives the rotation context supplied to prediction.</summary>
            internal Action<ExtrapolationContext> RotationObserved;

            /// <summary>Demonstrates a complete prediction that halves linear and angular travel.</summary>
            /// <param name="request">Both independently timed channels.</param>
            /// <returns>A full pose and its motion, composed using the source convention.</returns>
            public Prediction Predict(PredictionRequest request)
            {
                PositionObserved?.Invoke(request.PositionContext);
                RotationObserved?.Invoke(request.RotationContext);
                Double3 velocity = request.PositionContext.Velocity.GetValueOrDefault() * 0.5d;
                Double3 angular = new Double3(0, request.RotationContext.AngularVelocity.GetValueOrDefault().Y * 0.5d, 0);
                Quaternion offset = Quaternion.AngleAxis(
                    (float)(angular.Y * request.RotationSeconds * 180d / Math.PI), Vector3.up);
                return request.CreatePrediction(velocity * request.PositionSeconds, offset, velocity, angular);
            }
        }

        /// <summary>Captures prediction requests while applying the built-in acceleration model.</summary>
        protected sealed class DistanceExtrapolation : IExtrapolationStrategy
        {
            /// <summary>Counts calls made to the prediction strategy.</summary>
            internal int Calls;
            /// <summary>Stores the latest complete prediction request.</summary>
            internal PredictionRequest Request;
            /// <summary>Stores the latest prediction result.</summary>
            internal Prediction Result;
            private readonly ConstantAccelerationExtrapolation _motion = new ConstantAccelerationExtrapolation();

            /// <summary>Records complete model evaluations through the consumer API.</summary>
            /// <param name="request">The complete independently timed prediction request.</param>
            /// <returns>The built-in acceleration model's full result.</returns>
            public Prediction Predict(PredictionRequest request)
            {
                Calls++;
                Request = request;
                Result = _motion.Predict(request);
                return Result;
            }
        }

        /// <summary>Records world position and activation count when Unity enables the object.</summary>
        protected sealed class EnableProbe : MonoBehaviour
        {
            /// <summary>Gets the number of times the object became active.</summary>
            internal int EnableCount
            {
                get; private set;
            }
            /// <summary>Gets the world position recorded when the object became active.</summary>
            internal Vector3 PositionOnEnable
            {
                get; private set;
            }

            private void OnEnable()
            {
                EnableCount++;
                PositionOnEnable = transform.position;
            }
        }

        /// <summary>Publishes test pose channels through the supported detector API.</summary>
        protected sealed class TestSource : PresenceDetector
        {
            /// <summary>Gets or sets a one-shot action for the next Realm update.</summary>
            internal Action NextUpdate
            {
                get; set;
            }

            /// <summary>Reports or reuses the tracked Ghost for an entity.</summary>
            /// <param name="entityId">The entity's source ID.</param>
            /// <returns>The tracked test Ghost.</returns>
            internal TestGhost Publish(string entityId)
            {
                return GetOrCreate<TestGhost>(entityId, SpatialKind);
            }

            /// <summary>Publishes a Cartesian position for an entity.</summary>
            /// <param name="entityId">The entity's source ID.</param>
            /// <param name="position">The source position.</param>
            /// <returns>The tracked test Ghost.</returns>
            internal TestGhost PublishPosition(string entityId, Double3 position)
            {
                TestGhost ghost = Publish(entityId);
                GetSpatial(ghost).SetCartesianPosition(position);
                return ghost;
            }

            /// <summary>Publishes an ECEF position for an entity.</summary>
            /// <param name="entityId">The entity's source ID.</param>
            /// <param name="position">The source position.</param>
            /// <returns>The tracked test Ghost.</returns>
            internal TestGhost PublishEarthCenteredPosition(string entityId, Double3 position)
            {
                TestGhost ghost = Publish(entityId);
                GetSpatial(ghost).SetEarthCenteredPosition(position);
                return ghost;
            }

            /// <summary>Publishes a source rotation for an entity.</summary>
            /// <param name="entityId">The entity's source ID.</param>
            /// <param name="rotation">The source orientation.</param>
            /// <returns>The tracked test Ghost.</returns>
            internal TestGhost PublishRotation(string entityId, Quaternion rotation)
            {
                TestGhost ghost = Publish(entityId);
                GetSpatial(ghost).SetSourceRotation(rotation);
                return ghost;
            }

            /// <summary>Publishes an independent articulation value.</summary>
            /// <param name="entityId">The entity's source ID.</param>
            /// <param name="articulation">The articulation value.</param>
            internal void PublishArticulation(string entityId, float articulation)
            {
                Publish(entityId).Articulation = articulation;
            }

            /// <summary>Reports that an entity disappeared.</summary>
            /// <param name="entityId">The entity's source ID.</param>
            internal void RemoveEntity(string entityId)
            {
                Disappear(SpatialKind, entityId);
            }

            /// <summary>Consumes the queued action once so the scenario can publish changes during a Realm update.</summary>
            protected override void OnUpdate()
            {
                Action update = NextUpdate;
                NextUpdate = null;
                if (update != null)
                {
                    update();
                }
            }

            private static Spatial GetSpatial(TestGhost ghost)
            {
                Spatial spatial = ghost.GetComponent<Spatial>();
                return spatial != null ? spatial : ghost.gameObject.AddComponent<Spatial>();
            }
        }

        /// <summary>Provides the simulation clock used by deterministic tests.</summary>
        protected sealed class SimulatedTimeSource : ITimeSource
        {
            /// <summary>Gets or sets the simulated elapsed time in seconds.</summary>
            public double ElapsedTime
            {
                get; set;
            }

            /// <summary>Gets UTC paired with the simulated elapsed time.</summary>
            public Timestamp UtcTime
            {
                get
                {
                    Timestamp elapsed = Timestamp.FromSeconds(ElapsedTime);
                    return new Timestamp(1800000000 + elapsed.Seconds, elapsed.Nanoseconds);
                }
            }
        }

        /// <summary>Identifies the Kind used by the spatial test blueprints and detectors.</summary>
        protected static readonly Kind SpatialKind = new Kind("spatial.entity");

        /// <summary>Advances a simulated frame by one sixtieth of a second.</summary>
        protected const double SimulationFrameSeconds = 1d / 60d;

        /// <summary>Stores scene objects and assets released after each test.</summary>
        protected readonly List<UnityEngine.Object> _assets = new List<UnityEngine.Object>();

        /// <summary>Owns the isolated Realm for the current test.</summary>
        protected Realm _realm;

        /// <summary>Publishes entities in the current test Realm.</summary>
        protected TestSource _source;

        /// <summary>Owns the default group of test entities.</summary>
        protected Anchor _anchor;

        /// <summary>
        /// Creates an isolated realm and source for each spatial scenario.
        /// </summary>
        [SetUp]
        public void SetUp()
        {
            _realm = CreateSynchronousRealm();
            _source = new TestSource();
            _anchor = _realm.GetOrCreateAnchor("simulation", _source);
        }

        /// <summary>
        /// Releases tracked entities and test presentation assets.
        /// </summary>
        [TearDown]
        public void TearDown()
        {
            _realm.Dispose();
            for (int index = _assets.Count - 1; index >= 0; index--)
            {
                UnityEngine.Object.DestroyImmediate(_assets[index]);
            }

            _assets.Clear();
        }

        /// <summary>Runs a test action and returns its exception, if any.</summary>
        /// <param name="action">The action to run.</param>
        /// <returns>The exception, or null when the action completes.</returns>
        internal static Exception CaptureException(TestDelegate action)
        {
            try
            {
                action();
                return null;
            }
            catch (Exception exception)
            {
                return exception;
            }
        }

        /// <summary>Creates a Realm that applies its selected playback pose before Update returns.</summary>
        /// <param name="timeSource">Optional test clock. Null uses Unity's realtime clock.</param>
        /// <returns>The new test Realm.</returns>
        protected static Realm CreateSynchronousRealm(ITimeSource timeSource = null)
        {
            Realm realm = timeSource != null ? new Realm(timeSource) : new Realm();
            SpatialSetup.For(realm).Timing.Playback = new SynchronousPlayback();
            return realm;
        }

        /// <summary>Recreates the fixture with a test-controlled clock.</summary>
        /// <returns>The clock that controls the replacement Realm.</returns>
        protected SimulatedTimeSource ReplaceRealmWithSimulatedClock()
        {
            _realm.Dispose();
            SimulatedTimeSource clock = new SimulatedTimeSource();
            _realm = CreateSynchronousRealm(clock);
            _source = new TestSource();
            _anchor = _realm.GetOrCreateAnchor("simulation", _source);
            return clock;
        }

        /// <summary>Advances smoothing across simulated Unity frames.</summary>
        /// <param name="seconds">Duration in simulated seconds.</param>
        /// <param name="clock">The fixture's simulated clock.</param>
        /// <returns>Unity frames while advancing simulated time.</returns>
        protected IEnumerator AdvanceSmoothing(double seconds, SimulatedTimeSource clock)
        {
            double deadline = clock.ElapsedTime + seconds;
            do
            {
                yield return null;
                clock.ElapsedTime += SimulationFrameSeconds;
                _realm.Update();
            }
            while (clock.ElapsedTime < deadline);
        }

        /// <summary>Converts a UTC sample to an Emas timestamp.</summary>
        /// <param name="utc">The UTC sample time.</param>
        /// <returns>The Unix timestamp at the sample time.</returns>
        protected static Timestamp UnixTime(DateTime utc)
        {
            long ticks = utc.Ticks - 621355968000000000L;
            return new Timestamp(ticks / TimeSpan.TicksPerSecond, (uint)((ticks % TimeSpan.TicksPerSecond) * 100L));
        }

        /// <summary>Publishes a position in the coordinate representation selected by a test case.</summary>
        /// <param name="spatial">The target Spatial component.</param>
        /// <param name="representation">The coordinate representation selected by the test.</param>
        /// <param name="position">The position to publish.</param>
        /// <param name="time">The source sample time.</param>
        protected static void SetRepresentationPosition(Spatial spatial, int representation, Double3 position, Timestamp time)
        {
            if (representation == 0)
            {
                spatial.SetCartesianPosition(position, time);
            }
            else
            {
                spatial.SetEarthCenteredPosition(position, time);
            }
        }

        /// <summary>Advances smoothing across real Unity frames.</summary>
        /// <param name="seconds">Duration in realtime seconds.</param>
        /// <returns>Unity frames while advancing the Realm.</returns>
        protected IEnumerator AdvanceSmoothing(double seconds)
        {
            double deadline = Time.realtimeSinceStartupAsDouble + seconds;
            do
            {
                yield return null;
                _realm.Update();
            }
            while (Time.realtimeSinceStartupAsDouble < deadline);
        }

        /// <summary>Registers a basic view prefab for the test Kind.</summary>
        /// <param name="observeEnable">Whether the view records its activation pose.</param>
        protected void RegisterView(bool observeEnable = false)
        {
            GameObject prefab = new GameObject("spatial view");
            prefab.SetActive(false);
            if (observeEnable)
            {
                prefab.AddComponent<EnableProbe>();
            }

            ManifestationBlueprint blueprint = ScriptableObject.CreateInstance<ManifestationBlueprint>();
            blueprint.Configure(SpatialKind, null, null, prefab);
            _assets.Add(prefab);
            _assets.Add(blueprint);
            _realm.RegisterManifestationBlueprint(blueprint);
        }

        /// <summary>Finds the current view beneath a test Ghost.</summary>
        /// <param name="ghost">The root whose children may contain a view.</param>
        /// <returns>The active view, or null.</returns>
        protected static View ActiveView(TestGhost ghost)
        {
            return ghost.GetComponentInChildren<View>();
        }

        /// <summary>Checks the distance between the actual and expected world positions.</summary>
        /// <param name="actual">The measured Unity position.</param>
        /// <param name="expected">The expected Unity position.</param>
        /// <param name="tolerance">The maximum distance error.</param>
        protected static void AssertPosition(Vector3 actual, Vector3 expected, float tolerance = 0.0001f)
        {
            Assert.That(Vector3.Distance(actual, expected), Is.LessThanOrEqualTo(tolerance),
                "Expected position " + expected.ToString("F6") + ", got " + actual.ToString("F6"));
        }

        /// <summary>Checks angular error between actual and expected orientations.</summary>
        /// <param name="actual">The measured orientation.</param>
        /// <param name="expected">The expected orientation.</param>
        protected static void AssertRotation(Quaternion actual, Quaternion expected)
        {
            Assert.That(Quaternion.Angle(actual, expected), Is.LessThan(0.05f));
        }
    }
}
