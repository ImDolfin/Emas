using System;
using System.Collections;
using Emas.AircraftFormation;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Emas.Tests.Samples
{
    /// <summary>Exercises the cockpit sample through authored assets and public observation and presentation APIs.</summary>
    public sealed class AircraftFormationTests
    {
        private static readonly string[] EqualSpeedAndCameraRelativeProjectionThroughManeuversChecks =
        {
            "ReferenceSpeed",
            "WingmanSpeed",
            "FormationSeparation",
            "ReferenceAtUnityOrigin",
            "ReferenceRotation",
            "FixedCamera",
            "WingmanProjection",
            "WingmanForwardPosition",
            "AlignedTimestamps",
            "AngularObservation",
            "CombinedTurn"
        };

        private static readonly string[] IndependentTimestampsAndBoundedAngularPresentationChecks =
        {
            "WingmanViewsStayVisible",
            "MonotonicTimestamps",
            "ReferenceAtUnityOrigin",
            "WingmenStayForward",
            "MinimumSeparation",
            "MaximumSeparation",
            "FreshWingmanPackets",
            "IndependentTimestamps",
            "VariableTransportAge",
            "BoundedBearingError",
            "CombinedTurn"
        };

        private Scene _scene;

        /// <summary>Unloads the authored scene and its tracked aircraft after each consumer scenario.</summary>
        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (_scene.IsValid() && _scene.isLoaded)
            {
                yield return SceneManager.UnloadSceneAsync(_scene);
            }
        }

        /// <summary>
        /// All three aircraft retain equal Mach 1 velocity and forward separation through combined turns, pitch and bank with
        /// irregular manual steps.
        /// </summary>
        /// <param name="check">The observed result to verify.</param>
        [UnityTest]
        public IEnumerator CleanFlight_EqualSpeedAndCameraRelativeProjectionThroughManeuvers(
            [ValueSource(nameof(EqualSpeedAndCameraRelativeProjectionThroughManeuversChecks))] string check)
        {
            // Arrange
            yield return Load(false);
            RealmSetup setup = Find<RealmSetup>();
            Realm realm = setup.Realm;
            FlightSource source = Find<FlightSource>();
            Camera camera = Find<Camera>();
            SpatialSetup.For(realm).Timing.Playback = new SynchronousPlayback(null);
            foreach (IGhost entity in realm.Ghosts)
            {
                Ghost ghost = (Ghost)entity;
                ghost.GetRequired<Extrapolation>().enabled = false;
                ghost.GetRequired<Smoothing>().enabled = false;
                ghost.GetRequired<Spatial>().ResetPresentation();
            }
            realm.Update();
            double[] steps = { 0.011, 0.037, 0.016, 0.025 };
            Spatial reference = Aircraft(realm, "reference").GetRequired<Spatial>();
            Double3 previousPosition = reference.Position;
            Quaternion firstRotation = reference.Rotation;
            float maximumTurn = 0;
            double speedError = 0;
            double wingmanSpeedError = 0;
            double separationError = 0;
            float referenceDrift = 0;
            float referenceRotation = 0;
            float projectionError = 0;
            float smallestForwardPosition = float.PositiveInfinity;
            bool cameraStayedFixed = true;
            bool capturesAligned = true;
            bool angularMotionPresent = true;
            string[] wingmen = { "left", "right" };

            // Act. Measure formation errors across the full maneuver.
            for (int index = 0; index < 540; index++)
            {
                double step = steps[index % steps.Length];
                source.Advance(step);
                realm.Update();
                double measuredSpeed = Double3.Distance(reference.Position, previousPosition) / step;
                speedError = Math.Max(speedError, Math.Abs(measuredSpeed - 343));
                previousPosition = reference.Position;
                maximumTurn = Mathf.Max(maximumTurn, Quaternion.Angle(firstRotation, reference.Rotation));
                Ghost referenceGhost = Aircraft(realm, "reference");
                referenceDrift = Mathf.Max(referenceDrift, referenceGhost.transform.position.magnitude);
                referenceRotation = Mathf.Max(referenceRotation, Quaternion.Angle(referenceGhost.transform.rotation,
                    Quaternion.identity));
                cameraStayedFixed &= camera.transform.position.Equals(Vector3.zero)
                    && camera.transform.rotation.Equals(Quaternion.identity);
                foreach (string id in wingmen)
                {
                    // Check that following the reference rotates the target offset without changing its length or moving the
                    // camera.
                    Ghost wingman = Aircraft(realm, id);
                    Spatial spatial = wingman.GetRequired<Spatial>();
                    Vector3 offset = new Vector3(id == "left" ? -70 : 70, id == "left" ? 20 : -20, 350);
                    Double3 separation = spatial.Position - reference.Position;
                    separationError = Math.Max(separationError,
                        Double3.Distance(separation, new Double3(offset.x, offset.y, offset.z)));
                    Vector3 expected = Quaternion.Inverse(reference.Rotation) * offset;
                    projectionError = Mathf.Max(projectionError, Vector3.Distance(wingman.transform.position, expected));
                    smallestForwardPosition = Mathf.Min(smallestForwardPosition, wingman.transform.position.z);
                    capturesAligned &= Nullable.Equals(spatial.PositionTime, reference.PositionTime);
                    wingmanSpeedError = Math.Max(wingmanSpeedError,
                        Math.Abs(Double3.Distance(default, spatial.Velocity) - 343));
                    angularMotionPresent &= spatial.HasAngularVelocity;
                }
            }

            // Assert
            switch (check)
            {
                case "ReferenceSpeed":
                    Assert.That(speedError, Is.LessThanOrEqualTo(0.02));
                    break;
                case "WingmanSpeed":
                    Assert.That(wingmanSpeedError, Is.LessThanOrEqualTo(0.00001));
                    break;
                case "FormationSeparation":
                    Assert.That(separationError, Is.LessThan(0.00001));
                    break;
                case "ReferenceAtUnityOrigin":
                    Assert.That(referenceDrift, Is.LessThan(0.001f));
                    break;
                case "ReferenceRotation":
                    Assert.That(referenceRotation, Is.LessThan(0.02f));
                    break;
                case "FixedCamera":
                    Assert.That(cameraStayedFixed, Is.True);
                    break;
                case "WingmanProjection":
                    Assert.That(projectionError, Is.LessThan(0.002f));
                    break;
                case "WingmanForwardPosition":
                    Assert.That(smallestForwardPosition, Is.GreaterThan(200));
                    break;
                case "AlignedTimestamps":
                    Assert.That(capturesAligned, Is.True);
                    break;
                case "AngularObservation":
                    Assert.That(angularMotionPresent, Is.True);
                    break;
                case "CombinedTurn":
                    Assert.That(maximumTurn, Is.GreaterThan(35), "The scenario must actually exercise combined angular motion.");
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
            }
        }

        /// <summary>
        /// Independent noisy, delayed capture streams preserve forward wingmen, monotonic timestamps and bounded bearing error
        /// through irregular presentation frames.
        /// </summary>
        /// <param name="check">The observed result to verify.</param>
        [UnityTest]
        public IEnumerator DelayedFlight_IndependentTimestampsAndBoundedAngularPresentation(
            [ValueSource(nameof(IndependentTimestampsAndBoundedAngularPresentationChecks))] string check)
        {
            // Arrange
            yield return Load(true);
            Realm realm = Find<RealmSetup>().Realm;
            FlightSource source = Find<FlightSource>();
            source.AutomaticAdvance = true;
            double warmup = Time.realtimeSinceStartupAsDouble + 1;
            // Wait for the delayed streams and let smoothing settle before measuring.
            while (Time.realtimeSinceStartupAsDouble < warmup)
            {
                yield return null;
            }
            string[] ids = { "reference", "left", "right" };
            Timestamp[] previous = new Timestamp[3];
            int[] fresh = new int[3];
            bool independentCaptures = false;
            float maximumBearingError = 0;
            double minimumAge = double.MaxValue;
            double maximumAge = 0;
            Quaternion initial = FrameSource(realm).Rotation;
            float maximumTurn = 0;
            float maximumReferenceDrift = 0;
            float minimumForward = float.PositiveInfinity;
            float minimumDistance = float.PositiveInfinity;
            float maximumDistance = 0;
            bool viewsStayedVisible = true;
            bool samplesStayedMonotonic = true;
            double deadline = Time.realtimeSinceStartupAsDouble + 7;
            int frames = 0;

            // Act. Measure flight observations at varying frame intervals.
            do
            {
                yield return new WaitForSecondsRealtime(frames % 3 == 0 ? 0.031f : frames % 3 == 1 ? 0.005f : 0.017f);
                frames++;
                maximumTurn = Mathf.Max(maximumTurn, Quaternion.Angle(initial, FrameSource(realm).Rotation));
                for (int index = 0; index < ids.Length; index++)
                {
                    Ghost ghost = Aircraft(realm, ids[index]);
                    Spatial spatial = ghost.GetRequired<Spatial>();
                    viewsStayedVisible &= spatial.IsInRange && ghost.GetComponentInChildren<View>() != null;
                    Timestamp sample = spatial.PositionTime.Value;
                    // Check timestamps separately from displayed motion so a held sample is not counted as a new packet.
                    samplesStayedMonotonic &= sample.CompareTo(previous[index]) >= 0;
                    if (sample.CompareTo(previous[index]) > 0)
                    {
                        fresh[index]++;
                    }
                    previous[index] = sample;
                    double age = source.ElapsedSeconds - sample.ElapsedSince(new Timestamp(0, 0));
                    minimumAge = Math.Min(minimumAge, age);
                    maximumAge = Math.Max(maximumAge, age);
                    if (index == 0)
                    {
                        maximumReferenceDrift = Mathf.Max(maximumReferenceDrift, ghost.transform.position.magnitude);
                        continue;
                    }
                    independentCaptures |= sample.CompareTo(previous[0]) != 0;
                    // Check that target angles stay within limits while the three streams have different delays.
                    Vector3 offset = new Vector3(index == 1 ? -70 : 70, index == 1 ? 20 : -20, 350);
                    Vector3 expected = Quaternion.Inverse(FrameSource(realm).Rotation) * offset;
                    maximumBearingError = Mathf.Max(maximumBearingError, Vector3.Angle(expected, ghost.transform.position));
                    minimumForward = Mathf.Min(minimumForward, ghost.transform.position.z);
                    float distance = ghost.transform.position.magnitude;
                    minimumDistance = Mathf.Min(minimumDistance, distance);
                    maximumDistance = Mathf.Max(maximumDistance, distance);
                }
            }
            while (Time.realtimeSinceStartupAsDouble < deadline);
            TestContext.WriteLine("Noisy Mach 1: frames=" + frames + "; max bearing error=" + maximumBearingError
                + " deg; capture ages=" + minimumAge + ".." + maximumAge + " s; max turn=" + maximumTurn + " deg");

            // Assert
            switch (check)
            {
                case "WingmanViewsStayVisible":
                    Assert.That(viewsStayedVisible, Is.True);
                    break;
                case "MonotonicTimestamps":
                    Assert.That(samplesStayedMonotonic, Is.True);
                    break;
                case "ReferenceAtUnityOrigin":
                    Assert.That(maximumReferenceDrift, Is.LessThan(0.001f));
                    break;
                case "WingmenStayForward":
                    Assert.That(minimumForward, Is.GreaterThan(200));
                    break;
                case "MinimumSeparation":
                    Assert.That(minimumDistance, Is.GreaterThanOrEqualTo(290));
                    break;
                case "MaximumSeparation":
                    Assert.That(maximumDistance, Is.LessThanOrEqualTo(430));
                    break;
                case "FreshWingmanPackets":
                    Assert.That(fresh, Has.All.GreaterThan(25));
                    break;
                case "IndependentTimestamps":
                    Assert.That(independentCaptures, Is.True);
                    break;
                case "VariableTransportAge":
                    Assert.That(maximumAge - minimumAge,
                        Is.GreaterThan(0.02), "Transport age must vary across streams and frames.");
                    break;
                case "BoundedBearingError":
                    Assert.That(
                        maximumBearingError,
                        Is.LessThan(10),
                        "Wingmen must remain useful angular references under default impairments.");
                    break;
                case "CombinedTurn":
                    Assert.That(maximumTurn, Is.GreaterThan(20));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
            }
        }

        private IEnumerator Load(bool impairments)
        {
            const string path = "Assets/Samples/AircraftFormation/AircraftFormation.unity";
            yield return SceneManager.LoadSceneAsync(path, LoadSceneMode.Additive);
            _scene = SceneManager.GetSceneByPath(path);
            RealmSetup setup = Find<RealmSetup>();
            setup.StopRealm();
            // Restart after setting up the mock source so manual steps do not include loading time.
            FlightSource source = Find<FlightSource>();
            source.AutomaticAdvance = false;
            source.SimulateJitterAndDelay = impairments;
            setup.StartRealm();
            if (impairments)
            {
                source.Advance(0.25);
            }
            setup.Realm.Update();
        }

        private T Find<T>() where T : Component
        {
            foreach (GameObject root in _scene.GetRootGameObjects())
            {
                T component = root.GetComponentInChildren<T>();
                if (component != null)
                {
                    return component;
                }
            }
            throw new System.InvalidOperationException("Missing authored sample component: " + typeof(T).Name);
        }

        private static SpatialSource FrameSource(Realm realm)
        {
            if (!SpatialSetup.For(realm).TryGetFrameContext(realm.ReferenceFrame, out ProjectionContext context))
            {
                throw new System.InvalidOperationException("The authored reference has no projection context.");
            }
            return context.Source;
        }
        private static Ghost Aircraft(Realm realm, string id)
        {
            if (!realm.TryGetGhost(new Key("aircraft-formation", FlightSource.Kind, id), out IGhost ghost))
            {
                throw new System.InvalidOperationException("Missing published aircraft: " + id);
            }
            return (Ghost)ghost;
        }
    }
}
