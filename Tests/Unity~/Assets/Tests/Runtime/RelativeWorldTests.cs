using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Emas.Tests.Samples
{
    /// <summary>
    /// Verifies the moving-reference behavior demonstrated by the imported geodetic sample.
    /// </summary>
    public sealed class RelativeWorldTests
    {
        private sealed class ConflictingDetector : PresenceDetector
        {
            /// <summary>Claims the next parking bay so the sample detector encounters an ownership error.</summary>
            protected override void OnStart()
            {
                GetOrCreate<Ghost>("parked-1", CarKind);
            }
        }

        private sealed class SampleMotionMetrics
        {
            private double _duration;
            private int _frames;
            private double _velocityErrorSquared;
            private double _distanceErrorSquared;
            private double _rawDistanceErrorSquared;
            private float _maximumFrameDistance;
            private double _firstSample = double.NaN;
            private double _lastSample;
            private double _firstSourceElapsed;
            private double _lastSourceElapsed;
            private int _heldFrames;
            private int _freshSamples;
            private double _maximumSampleInterval;
            private double _maximumPacketAge;
            private double _staleDuration;
            private double _beyondCapDuration;
            private double _referenceErrorSquared;
            private Double3 _firstReference;
            private Double3 _lastReference;
            private Double3 _firstRawReference;
            private Double3 _lastRawReference;

            internal float MaximumRelativeDistance
            {
                get; private set;
            }
            internal int SuppressedFrames
            {
                get; private set;
            }
            internal double VelocityError => System.Math.Sqrt(_velocityErrorSquared / _duration);
            internal double DistanceError => System.Math.Sqrt(_distanceErrorSquared / _duration);
            internal double RawDistanceError => System.Math.Sqrt(_rawDistanceErrorSquared / _duration);
            internal double ReferenceError => System.Math.Sqrt(_referenceErrorSquared / _duration);
            internal double SourceProgress => (_lastSample - _firstSample) / (_lastSourceElapsed - _firstSourceElapsed);
            internal double ReferenceProgress => Double3.Distance(_lastReference, _firstReference)
                / Double3.Distance(_lastRawReference, _firstRawReference);

            internal void Record(Vector3 previous, Vector3 current, double seconds, double rawDistance)
            {
                // Compare displayed motion with the calculated orbit. Weight each error by the time it was shown.
                Vector3 midpoint = (previous + current) * 0.5f;
                Vector3 expectedVelocity = new Vector3(-midpoint.z, 0, midpoint.x) * (Mathf.PI / 4f);
                Vector3 velocityError = (current - previous) / (float)seconds - expectedVelocity;
                double orbitDistance = System.Math.Sqrt(4 * 4 + 3.2 * 3.2);
                double distanceError = current.magnitude - orbitDistance;
                double rawError = rawDistance - orbitDistance;
                _duration += seconds;
                _frames++;
                _velocityErrorSquared += velocityError.sqrMagnitude * seconds;
                _distanceErrorSquared += distanceError * distanceError * seconds;
                _rawDistanceErrorSquared += rawError * rawError * seconds;
                _maximumFrameDistance = Mathf.Max(_maximumFrameDistance, Vector3.Distance(previous, current));
                MaximumRelativeDistance = Mathf.Max(MaximumRelativeDistance, current.magnitude);
            }

            internal void RecordTiming(Timestamp sample, double sourceElapsed, double seconds, bool beyondCap,
                bool visible, Double3 rawReference, Double3 reference, Double3 target)
            {
                double sampleSeconds = sample.ElapsedSince(new Timestamp(0, 0));
                // Check for new samples before measuring clock progress and packet age.
                if (double.IsNaN(_firstSample))
                {
                    _firstSample = sampleSeconds;
                    _firstSourceElapsed = sourceElapsed;
                    _firstReference = reference;
                    _firstRawReference = rawReference;
                }
                else if (sampleSeconds == _lastSample)
                {
                    _heldFrames++;
                }
                else
                {
                    _freshSamples++;
                    _maximumSampleInterval = System.Math.Max(_maximumSampleInterval, sampleSeconds - _lastSample);
                }
                _lastSample = sampleSeconds;
                _lastSourceElapsed = sourceElapsed;
                _lastReference = reference;
                _lastRawReference = rawReference;
                double age = sourceElapsed - sampleSeconds;
                _maximumPacketAge = System.Math.Max(_maximumPacketAge, age);
                _staleDuration += age > 0.15 ? seconds : 0;
                _beyondCapDuration += beyondCap ? seconds : 0;
                SuppressedFrames += visible ? 0 : 1;
                double error = Double3.Distance(reference, target);
                _referenceErrorSquared += error * error * seconds;
            }

            internal void WriteReport(string label)
            {
                TestContext.WriteLine(label + ": observed updates=" + (_frames / _duration)
                    + " Hz; velocity ripple RMS=" + VelocityError + " m/s; orbit distance error RMS=" + DistanceError
                    + " m; raw distance error RMS=" + RawDistanceError + " m; largest frame displacement="
                    + _maximumFrameDistance + " m; maximum relative distance=" + MaximumRelativeDistance + " m");
                if (!double.IsNaN(_firstSample))
                {
                    TestContext.WriteLine(label + ": source progress/realtime=" + SourceProgress
                        + "; reference/raw travel=" + ReferenceProgress + "; capped reference target error RMS="
                        + ReferenceError + " m; fresh observations=" + (_freshSamples / _duration)
                        + " Hz; held frame ratio=" + ((double)_heldFrames / _frames) + "; max sample interval="
                        + (_maximumSampleInterval * 1000) + " ms; max SDK packet age=" + (_maximumPacketAge * 1000)
                        + " ms; age>150ms ratio=" + (_staleDuration / _duration) + "; shared age>50ms cap ratio="
                        + (_beyondCapDuration / _duration) + "; suppressed frames=" + SuppressedFrames);
                }
            }
        }

        private sealed class VelocityDetector : PresenceDetector
        {
            internal Ghost Publish()
            {
                return Detect("optional", CarKind).Root;
            }
        }

        private static readonly Kind CarKind = new Kind("relative.car");
        private Scene _scene;
        private float _timeScale;

        /// <summary>
        /// Pauses scaled scene time while each scenario chooses automatic or manual SDK advancement.
        /// </summary>
        [SetUp]
        public void SetUp()
        {
            _timeScale = Time.timeScale;
            Time.timeScale = 0f;
        }

        /// <summary>
        /// Unloads the sample and its owned realm after the scenario.
        /// </summary>
        /// <returns>An iterator that waits for Unity to finish releasing the scenario assets.</returns>
        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (_scene.IsValid() && _scene.isLoaded)
            {
                yield return SceneManager.UnloadSceneAsync(_scene);
            }

            Time.timeScale = _timeScale;
        }

        /// <summary>
        /// A failed attachment retains its Realm for diagnostics but accepts only configuration edits until restart.
        /// Stopped controls do not publish old SDK readings, and explicit restart applies the retained settings.
        /// </summary>
        [Test]
        public void RelativeWorld_FailedSourceControlsRemainSafeUntilRestart()
        {
            GameObject owner = new GameObject("Geo source failure controls");
            owner.SetActive(false);
            try
            {
                Emas.RelativeWorld.GeoSource source = owner.AddComponent<Emas.RelativeWorld.GeoSource>();
                source.AutomaticAdvance = false;
                source.SimulateJitterAndDelay = false;
                using (Realm realm = new Realm())
                {
                    Anchor anchor = realm.GetOrCreateAnchor("control-failure", source.Detector);
                    Assert.That(realm.Query().OfKind(CarKind).Count, Is.EqualTo(2));

                    // Membership errors still stop the detector; entity callback failures are isolated separately.
                    ConflictingDetector competitor = new ConflictingDetector();
                    anchor.AddDetector(competitor);
                    LogAssert.Expect(LogType.Exception, new System.Text.RegularExpressions.Regex(
                        "Emas: anchor 'control-failure', source 'GeoSource' \\(ComponentDetector\\), operation 'Detect', "
                        + "kind 'relative\\.car', entity 'parked-1'\\. InvalidOperationException: The ghost is owned by "
                        + "another source"));
                    Assert.Throws<System.InvalidOperationException>(() => source.Advance(1.0));
                    Assert.That(source.Detector.IsAttached, Is.True);
                    Assert.That(source.Detector.IsActive, Is.False);
                    Assert.That(source.Realm, Is.SameAs(realm));
                    Assert.That(realm.Ghosts.Count, Is.EqualTo(1));

                    // A retained Realm must not make stopped controls advance or publish the old SDK.
                    Assert.DoesNotThrow(() =>
                    {
                        source.Advance(0.5);
                        source.SetBirdFeetAttached(false);
                        source.SpeedKilometersPerHour = 72f;
                        source.SimulateJitterAndDelay = true;
                        source.AutomaticAdvance = true;
                        source.AutomaticAdvance = false;
                        source.SimulateJitterAndDelay = false;
                    });
                    Assert.That(realm.Ghosts.Count, Is.EqualTo(1));

                    // Explicit recovery starts a fresh attachment with the stored control settings.
                    anchor.RemoveDetector(competitor);
                    anchor.RestartDetector(source.Detector);
                    Assert.That(source.Detector.IsActive, Is.True);
                    Assert.That(source.Detector.LastError, Is.Null);
                    Assert.That(source.AutomaticAdvance, Is.False);
                    Assert.That(source.SimulateJitterAndDelay, Is.False);
                    Assert.That(source.SpeedKilometersPerHour, Is.EqualTo(72f));
                    Assert.That(realm.Query().OfKind(CarKind).Count, Is.EqualTo(2));
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(owner);
            }
        }

        /// <summary>
        /// Stationary roadside cars pass on alternating sides; scoped query consumers report parking arrivals/departures and
        /// measured bird distance across a setup restart, while driving speed preserves distance and matching velocity.
        /// </summary>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator RelativeWorld_PassesStationaryCarsOnBothSides()
        {
            yield return Load();
            RealmSetup setup = Find<RealmSetup>();
            Emas.RelativeWorld.GeoSource source = Find<Emas.RelativeWorld.GeoSource>();
            Realm realm = setup.Realm;
            Ghost origin = Car(realm, "origin");
            Ghost parked = Car(realm, "parked-0");
            Emas.RelativeWorld.GeoQueryExample queries = Find<Emas.RelativeWorld.GeoQueryExample>();
            Spatial originSpatial = origin.GetComponent<Spatial>();
            Spatial parkedSpatial = parked.GetComponent<Spatial>();
            Double3 parkedPosition = parkedSpatial.Position;
            Double3 initialOrigin = originSpatial.Position;
            // Save the stationary target and view to check that later screen motion does not come from source motion or
            // recreation.
            View parkedView = parked.GetComponentInChildren<View>();
            Assert.That(parkedView, Is.Not.Null);
            Assert.That(parked.transform.position.x, Is.EqualTo(-6f).Within(0.001f));
            Assert.That(parked.transform.position.z, Is.EqualTo(24f).Within(0.001f));
            Assert.That(parked.transform.position.y, Is.EqualTo(0f).Within(0.001f));
            AssertOriginPose(origin);
            Assert.That(queries.AvailableCarCount, Is.EqualTo(2));
            Assert.That(queries.ParkedCarCount, Is.EqualTo(1));
            IGhost bird = queries.Bird;
            Assert.That(bird, Is.Not.Null);
            Assert.That(bird.Key.Kind, Is.EqualTo(Emas.RelativeWorld.GeoSource.BirdKind));
            Assert.That(queries.BirdDistanceMeters, Is.EqualTo(System.Math.Sqrt(4 * 4 + 3.2 * 3.2)).Within(0.01));

            source.Advance(5.0);
            realm.Update();
            // Check that the followed origin stays in place while the stationary roadside target moves behind it.
            AssertOriginPose(origin);
            Assert.That(Double3.Distance(initialOrigin, originSpatial.Position), Is.EqualTo(40.0).Within(0.001));
            Assert.That(Double3.Distance(parkedSpatial.Position, parkedPosition), Is.LessThan(0.000001));
            Assert.That(parked.transform.position.z, Is.EqualTo(-16f).Within(0.001f));
            Assert.That(parked.transform.position.x, Is.EqualTo(-6f).Within(0.001f));
            AssertProjectedTarget(realm, parked, parkedSpatial);
            Assert.That(parked.GetComponentInChildren<View>(), Is.SameAs(parkedView));

            source.Advance(1.0);
            realm.Update();
            Assert.That(realm.TryGetGhost(new Key("relative-world", CarKind, "parked-0"), out IGhost removed), Is.False);
            // Check that the query removes the passed parking bay and later reports a different one.
            Assert.That(realm.Query().OfKind(CarKind).Count, Is.EqualTo(1));
            Assert.That(queries.AvailableCarCount, Is.EqualTo(1));
            Assert.That(queries.ParkedCarCount, Is.Zero, "Observer departures remove the previously reported parked car.");
            source.Advance(3.0);
            realm.Update();
            Ghost right = Car(realm, "parked-1");
            Assert.That(queries.ParkedCarCount, Is.EqualTo(1), "A later parking bay enters the same cached query.");
            Assert.That(right.transform.position.x, Is.EqualTo(3f).Within(0.001f));
            Assert.That(right.transform.position.z, Is.EqualTo(32f).Within(0.001f));
            Double3 rightPosition = right.GetComponent<Spatial>().Position;
            source.Advance(5.0);
            realm.Update();
            Assert.That(right.transform.position.z, Is.EqualTo(-8f).Within(0.001f));
            Assert.That(Double3.Distance(right.GetComponent<Spatial>().Position, rightPosition), Is.LessThan(0.000001));
            AssertOriginPose(origin);

            Double3 beforeSpeedChange = originSpatial.Position;
            // Change speed and check that future travel changes while the distance already travelled stays the same.
            Assert.Throws<System.ArgumentOutOfRangeException>(() => source.SpeedKilometersPerHour = -1);
            Assert.Throws<System.ArgumentOutOfRangeException>(() => source.SpeedKilometersPerHour = float.NaN);
            source.SpeedKilometersPerHour = 360;
            realm.Update();
            Assert.That(
                originSpatial.Position, Is.EqualTo(beforeSpeedChange), "Changing speed must not reinterpret past travel.");
            source.Advance(0.25);
            realm.Update();
            Assert.That(Double3.Distance(beforeSpeedChange, originSpatial.Position), Is.EqualTo(25).Within(0.001));
            Assert.That(
                Double3.Distance(origin.GetRequired<Spatial>().Velocity, default(Double3)), Is.EqualTo(100).Within(0.001));
            Double3 stoppedPosition = originSpatial.Position;
            source.SpeedKilometersPerHour = 0;
            source.Advance(0.25);
            realm.Update();
            Assert.That(originSpatial.Position, Is.EqualTo(stoppedPosition));
            Assert.That(origin.GetRequired<Spatial>().Velocity, Is.EqualTo(default(Double3)));
            source.SpeedKilometersPerHour = 28.8f;

            setup.gameObject.SetActive(false);
            Assert.That(queries.AvailableCarCount, Is.Zero);
            Assert.That(queries.ParkedCarCount, Is.Zero);
            Assert.That(queries.Bird, Is.Null);
            Assert.That(queries.BirdDistanceMeters, Is.Null);
            Assert.That(realm.Query().Count, Is.Zero);
            setup.gameObject.SetActive(true);
            yield return null;
            yield return null;
            UseDirectPresentation(setup.Realm);
            Assert.That(setup.Realm, Is.Not.SameAs(realm));
            Assert.That(setup.Realm.Query().OfKind(CarKind).Count, Is.EqualTo(2));
            Assert.That(Car(setup.Realm, "parked-0").transform.position.z, Is.EqualTo(24f).Within(0.001f));
            Assert.That(queries.AvailableCarCount, Is.EqualTo(2));
            Assert.That(queries.ParkedCarCount, Is.EqualTo(1));
            Assert.That(queries.Bird, Is.Not.SameAs(bird));
            Assert.That(queries.BirdDistanceMeters, Is.EqualTo(System.Math.Sqrt(4 * 4 + 3.2 * 3.2)).Within(0.01));
        }

        /// <summary>
        /// Road markings follow actual reference travel, and large time jumps keep a bounded, level population.
        /// </summary>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator RelativeWorld_RoadTracksTravelWithoutAccumulatingPassedCars()
        {
            yield return Load();
            RealmSetup setup = Find<RealmSetup>();
            Emas.RelativeWorld.GeoSource source = Find<Emas.RelativeWorld.GeoSource>();
            Emas.RelativeWorld.RoadMotion road = Find<Emas.RelativeWorld.RoadMotion>();
            Transform marking = road.transform.Find("Distance Marker 0 m");
            Assert.That(marking, Is.Not.Null);
            source.Advance(0.25);
            setup.Realm.Update();
            yield return null;
            Assert.That(marking.localPosition.z, Is.EqualTo(-2f).Within(0.001f));
            source.Advance(3600.0);
            // Jump forward in time and check that only nearby cars remain, rather than every car passed.
            setup.Realm.Update();
            Assert.That(setup.Realm.Query().OfKind(CarKind).Count, Is.InRange(1, 2));
            Assert.That(setup.Realm.TryGetGhost(new Key("relative-world", CarKind, "parked-0"), out IGhost removed), Is.False);
            AssertOriginPose(Car(setup.Realm, "origin"));
            foreach (IGhost ghost in setup.Realm.Query().OfKind(CarKind))
            {
                Assert.That(((Ghost)ghost).transform.position.y,
                    Is.EqualTo(0f).Within(0.001f));
            }
        }

        /// <summary>
        /// The bird and its feet follow the moving reference, with trait-driven detach preserving the release pose and reattach
        /// retaining identities.
        /// </summary>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator RelativeWorld_BirdAndFeetMoveTogetherAndDetachToWorldPoses()
        {
            yield return Load();
            Realm realm = Find<RealmSetup>().Realm;
            Emas.RelativeWorld.GeoSource source = Find<Emas.RelativeWorld.GeoSource>();
            Assert.That(realm.TryGetGhost(new Key("relative-world", Emas.RelativeWorld.GeoSource.BirdKind, "bird"),
                out IGhost entity), Is.True);
            Ghost bird = (Ghost)entity;
            Spatial spatial = bird.GetComponent<Spatial>();
            View view = bird.GetComponentInChildren<View>();
            Ghost leftFoot = Foot(realm, "bird-left-foot");
            Ghost rightFoot = Foot(realm, "bird-right-foot");
            View leftView = leftFoot.GetComponentInChildren<View>();
            View rightView = rightFoot.GetComponentInChildren<View>();
            Assert.That(leftView, Is.Not.Null);
            Assert.That(rightView, Is.Not.Null);
            AssertFeetAttached(bird, leftFoot, rightFoot);
            Assert.That(view, Is.Not.Null);
            Assert.That(Vector3.Distance(bird.transform.position, new Vector3(4f, 3.2f, 0f)), Is.LessThan(0.001f));
            Quaternion heading = bird.transform.rotation;
            Double3 worldPosition = spatial.Position;
            source.Advance(2.0);
            realm.Update();
            Assert.That(Vector3.Distance(bird.transform.position, new Vector3(0f, 3.2f, 4f)), Is.LessThan(0.001f));
            Assert.That(Quaternion.Angle(heading, bird.transform.rotation), Is.EqualTo(90f).Within(0.01f));
            Assert.That(Vector3.Dot(bird.transform.forward, Vector3.left), Is.GreaterThan(0.999f));
            AssertProjectedTarget(realm, bird, spatial);
            AssertFeetAttached(bird, leftFoot, rightFoot);
            AssertOriginPose(Car(realm, "origin"));
            source.Advance(6.0);
            realm.Update();
            Assert.That(Vector3.Distance(bird.transform.position, new Vector3(4f, 3.2f, 0f)), Is.LessThan(0.001f));
            Assert.That(Quaternion.Angle(heading, bird.transform.rotation), Is.LessThan(0.01f));
            Assert.That(Double3.Distance(spatial.Position, worldPosition), Is.EqualTo(64.0).Within(0.001));
            Assert.That(bird.GetComponentInChildren<View>(), Is.SameAs(view));
            AssertFeetAttached(bird, leftFoot, rightFoot);

            Vector3 releasePosition = leftFoot.transform.position;
            // Detach at the current SDK pose, then move the reference and check the released foot's screen position.
            source.SetBirdFeetAttached(false);
            realm.Update();
            Spatial leftSpatial = leftFoot.GetComponent<Spatial>();
            Spatial rightSpatial = rightFoot.GetComponent<Spatial>();
            Assert.That(leftSpatial.AttachedTo, Is.Null);
            Assert.That(rightSpatial.AttachedTo, Is.Null);
            Assert.That(Vector3.Distance(leftFoot.transform.position, releasePosition), Is.LessThan(0.001f));
            Double3 releasedWorldPosition = leftSpatial.Position;
            AssertProjectedTarget(realm, leftFoot, leftSpatial);
            AssertProjectedTarget(realm, rightFoot, rightSpatial);

            source.Advance(1.0);
            realm.Update();
            Assert.That(leftSpatial.Position, Is.EqualTo(releasedWorldPosition));
            Assert.That(Vector3.Distance(leftFoot.transform.position, releasePosition), Is.EqualTo(8f).Within(0.001f));
            Assert.That(Vector3.Distance(leftFoot.transform.position, bird.transform.position), Is.GreaterThan(2f));
            AssertProjectedTarget(realm, leftFoot, leftSpatial);
            source.SetBirdFeetAttached(true);
            realm.Update();
            // Reattach and check that placement changes while roots and requested views are reused.
            Assert.That(Foot(realm, "bird-left-foot"), Is.SameAs(leftFoot));
            Assert.That(Foot(realm, "bird-right-foot"), Is.SameAs(rightFoot));
            Assert.That(leftFoot.GetComponentInChildren<View>(), Is.SameAs(leftView));
            Assert.That(rightFoot.GetComponentInChildren<View>(), Is.SameAs(rightView));
            AssertFeetAttached(bird, leftFoot, rightFoot);
        }

        /// <summary>
        /// Authored extrapolation and smoothing handle metre-scale noise at 360 km/h, preserve source identity through packet
        /// gaps and recover from control changes.
        /// </summary>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator RelativeWorld_PredictsAndSmoothsDelayedNoisyPackets()
        {
            yield return Load(true);
            Realm realm = Find<RealmSetup>().Realm;
            SpatialTiming timing = SpatialSetup.For(realm).Timing;
            timing.Playback = new SynchronousPlayback(timing.Playback);
            Emas.RelativeWorld.GeoSource source = Find<Emas.RelativeWorld.GeoSource>();
            Assert.That(source.SimulateJitterAndDelay, Is.True);
            Assert.That(source.SpeedKilometersPerHour, Is.EqualTo(360));
            double started = Time.realtimeSinceStartupAsDouble;
            double previousTime = started;
            double elapsed = 0;
            Timestamp? previousSample = null;
            Double3 previousParked = default(Double3);
            string previousParkedId = null;
            Ghost firstOrigin = null;
            bool sawMeasurementJitter = false;
            bool sawDelayedObservation = false;
            bool sawProcessedPresentation = false;
            // Measure real frame times while the SDK sends delayed samples with random measurement error.
            do
            {
                yield return null;
                double now = Time.realtimeSinceStartupAsDouble;
                double step = now - previousTime;
                elapsed += step;
                previousTime = now;
                source.Advance(step);
                realm.Update();
                if (!realm.TryGetGhost(new Key("relative-world", CarKind, "origin"), out IGhost entity))
                {
                    continue;
                }

                Ghost origin = (Ghost)entity;
                Ghost parked = null;
                foreach (IGhost car in realm.Query().OfKind(CarKind))
                {
                    if (car.Key.EntityId != "origin")
                    {
                        parked = (Ghost)car;
                        break;
                    }
                }
                Ghost bird = (Ghost)realm.Query().OfKind(Emas.RelativeWorld.GeoSource.BirdKind).FirstOrDefault();
                Assert.That(bird, Is.Not.Null);
                Spatial spatial = origin.GetRequired<Spatial>();
                Spatial parkedSpatial = parked == null ? null : parked.GetRequired<Spatial>();
                Assert.That(spatial.PositionTime.HasValue, Is.True);
                Timestamp sample = spatial.PositionTime.Value;
                sawDelayedObservation |= elapsed - sample.ElapsedSince(new Timestamp(0, 0)) > 0.025;
                Assert.That(origin.GetRequired<Spatial>().HasVelocity, Is.True);
                Assert.That(
                    Double3.Distance(origin.GetRequired<Spatial>().Velocity, default(Double3)), Is.EqualTo(100).Within(0.001));
                Assert.That(origin.GetRequired<Smoothing>().enabled, Is.True);
                Assert.That(origin.GetRequired<Smoothing>().RotationHalfLife, Is.GreaterThan(0));
                Assert.That(bird.GetRequired<Spatial>().HasVelocity, Is.True);
                Assert.That(origin.GetRequired<Spatial>().HasAngularVelocity, Is.True);
                Assert.That(origin.GetRequired<Spatial>().AngularVelocity, Is.EqualTo(default(Double3)));
                Assert.That(bird.GetRequired<Spatial>().HasAngularVelocity, Is.True);
                Assert.That(Double3.Distance(bird.GetRequired<Spatial>().AngularVelocity, default(Double3)),
                    Is.EqualTo(System.Math.PI / 4).Within(0.000001),
                    "The fake SDK supplies the bird's analytical body turn rate.");
                AssertOriginPose(origin);
                AssertFeetAttached(bird, Foot(realm, "bird-left-foot"), Foot(realm, "bird-right-foot"));
                Assert.That(FrameProjection(realm).TryToUnityPosition(bird.GetRequired<Spatial>().Position,
                    out Vector3 rawBirdPosition), Is.True);
                sawProcessedPresentation |= Vector3.Distance(rawBirdPosition, bird.transform.position) > 0.001f;
                if (previousSample.HasValue)
                {
                    Assert.That(origin, Is.SameAs(firstOrigin), "Packet gaps must retain membership and the Ghost.");
                    Assert.That(sample.CompareTo(previousSample.Value), Is.GreaterThanOrEqualTo(0));
                    if (!sample.Equals(previousSample.Value) && parked != null && parked.Key.EntityId == previousParkedId)
                    {
                        double displacement = Double3.Distance(previousParked, parkedSpatial.Position);
                        Assert.That(
                            displacement,
                            Is.LessThanOrEqualTo(4.01),
                            "Two bounded 2 m errors cannot move a stationary car by more than 4 m.");
                        sawMeasurementJitter |= displacement > 1.0;
                    }
                }

                firstOrigin = origin;
                // Save packet values between frames to tell new noisy samples from held samples.
                previousSample = sample;
                previousParkedId = parked == null ? null : parked.Key.EntityId;
                previousParked = parkedSpatial == null ? default(Double3) : parkedSpatial.Position;
            }
            while (elapsed < 1.2);

            Assert.That(firstOrigin, Is.Not.Null);
            Assert.That(sawDelayedObservation, Is.True, "Capture timestamps must survive delivery delay.");
            Assert.That(sawMeasurementJitter, Is.True, "The parked cars must receive metre-scale measurement noise.");
            Assert.That(sawProcessedPresentation, Is.True, "The saved behaviors process raw SDK observations.");
            Timestamp heldSample = firstOrigin.GetRequired<Spatial>().PositionTime.Value;
            Double3 beforeHold = FrameContext(realm).Source.Position;
            // Pause SDK updates so the check also works when frames are slower than packets.
            yield return null;
            realm.Update();
            Assert.That(firstOrigin.GetRequired<Spatial>().PositionTime.Value, Is.EqualTo(heldSample));
            Assert.That(Double3.Distance(beforeHold, FrameContext(realm).Source.Position), Is.GreaterThan(0.00001),
                "Presentation continues between packets without refreshing the raw timestamp.");
            source.SimulateJitterAndDelay = false;
            // Switch transport mode and check that the delayed sample is replaced immediately while objects are reused.
            realm.Update();
            Assert.That(firstOrigin.GetRequired<Spatial>().PositionTime.Value.ElapsedSince(new Timestamp(0, 0)),
                Is.EqualTo(elapsed).Within(0.000001), "Clean mode immediately exposes the latest observation.");

            Ghost left = Foot(realm, "bird-left-foot");
            Timestamp beforeDetach = left.GetRequired<Spatial>().PositionTime.Value;
            source.SetBirdFeetAttached(false);
            realm.Update();
            Assert.That(left.GetRequired<Spatial>().AttachedTo, Is.Null);
            Assert.That(left.GetRequired<Spatial>().PositionTime.Value.CompareTo(beforeDetach), Is.GreaterThan(0));
            Assert.That(left.GetRequired<Spatial>().HasVelocity, Is.True);
            Assert.That(left.GetRequired<Spatial>().Velocity, Is.EqualTo(default(Double3)),
                "A paused manual detach must replace the attached bird velocity immediately.");
            source.SetBirdFeetAttached(true);
            realm.Update();
            Ghost attachedBird = (Ghost)realm.Query().OfKind(Emas.RelativeWorld.GeoSource.BirdKind).FirstOrDefault();
            AssertFeetAttached(attachedBird, left, Foot(realm, "bird-right-foot"));

            source.enabled = false;
            Assert.That(source.Detector.IsActive, Is.False);
            Assert.That(source.Realm, Is.Null);
            // Scene controls can change configuration while the detector is detached without publishing.
            Assert.DoesNotThrow(() =>
            {
                source.Advance(0.5);
                source.SetBirdFeetAttached(false);
                source.SpeedKilometersPerHour = 72f;
                source.SimulateJitterAndDelay = true;
                source.AutomaticAdvance = true;
                source.AutomaticAdvance = false;
                source.SimulateJitterAndDelay = false;
            });
            Assert.That(realm.Ghosts, Is.Empty);
            source.enabled = true;
            realm.Update();
            // Restart only the source clock and check that the same Realm forgets the old sample age.
            Assert.That(Find<RealmSetup>().Realm, Is.SameAs(realm));
            Ghost restarted = Car(realm, "origin");
            Spatial restartedSpatial = restarted.GetRequired<Spatial>();
            Assert.That(restartedSpatial.PositionTime, Is.EqualTo(new Timestamp(0, 0)));
            Assert.That(source.AutomaticAdvance, Is.False);
            Assert.That(source.SimulateJitterAndDelay, Is.False);
            Assert.That(source.SpeedKilometersPerHour, Is.EqualTo(72f));
            Assert.That(Double3.Distance(restartedSpatial.Velocity, default(Double3)), Is.EqualTo(20d).Within(0.001));
            Assert.Throws<System.ArgumentOutOfRangeException>(() => source.Advance(-1d));
            double extrapolationRange = source.SpeedKilometersPerHour / 3.6
                * restarted.GetRequired<Extrapolation>().MaximumExtrapolation;
            Assert.That(
                Double3.Distance(FrameContext(realm).Source.Position, restartedSpatial.Position),
                Is.LessThan(extrapolationRange * 0.25),
                "Restarting just the source resets its clock; the origin must not immediately extrapolate by the full horizon.");
        }

        /// <summary>
        /// The authored shared buffer reduces packet stepping and observation noise at 100 m/s while keeping the bird aligned
        /// through abrupt stops and restarts.
        /// </summary>
        /// <returns>An iterator that measures the actual sample at its requested presentation rate.</returns>
        [UnityTest]
        public IEnumerator RelativeWorld_BufferedPresentationFiltersNoiseAndPacketTiming()
        {
            int targetFrameRate = Application.targetFrameRate;
            int verticalSync = QualitySettings.vSyncCount;
            try
            {
                QualitySettings.vSyncCount = 0;
                Application.targetFrameRate = 90;
                yield return Load(true, true);
                Realm realm = Find<RealmSetup>().Realm;
                Emas.RelativeWorld.GeoSource source = Find<Emas.RelativeWorld.GeoSource>();
                Assert.That(((BufferedInterpolation)SpatialSetup.For(realm).Timing.Playback).Delay, Is.EqualTo(0.1f));
                Assert.That(source.SpeedKilometersPerHour, Is.EqualTo(360));
                Assert.That(source.SimulateJitterAndDelay, Is.True);
                SampleMotionMetrics immediate = new SampleMotionMetrics();
                // Measure the same repeatable source with two playback settings, then compare their errors.
                SampleMotionMetrics buffered = new SampleMotionMetrics();
                yield return MeasureSampleMotion(realm, source, 0, immediate);
                yield return MeasureSampleMotion(realm, source, 0.1f, buffered);
                immediate.WriteReport("Immediate timeline");
                buffered.WriteReport("100 ms shared buffer");
                Assert.That(buffered.VelocityError, Is.LessThan(immediate.VelocityError * 0.5),
                    "A shared playback timeline must substantially reduce visible packet-cadence ripple.");
                Assert.That(buffered.DistanceError, Is.LessThan(buffered.RawDistanceError * 0.7),
                    "Residual smoothing must reduce positional measurement error, independently of packet stepping.");
                Assert.That(buffered.MaximumRelativeDistance, Is.LessThan(25));
                yield return AssertBufferedStopAndRestart(realm, source);
            }
            finally
            {
                Application.targetFrameRate = targetFrameRate;
                QualitySettings.vSyncCount = verticalSync;
            }
        }

        /// <summary>
        /// Noisy 560-knot motion retains extrapolation and smoothing quality over time; disabling bird extrapolation preserves
        /// moving observations and only settles corrections once a packet is held.
        /// </summary>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator RelativeWorld_FastMotionDoesNotDegradeOverTimeOrExtrapolateHeldBirdPackets()
        {
            int targetFrameRate = Application.targetFrameRate;
            int verticalSync = QualitySettings.vSyncCount;
            try
            {
                QualitySettings.vSyncCount = 0;
                Application.targetFrameRate = 90;
                yield return Load(true, true);
                Realm realm = Find<RealmSetup>().Realm;
                SpatialSetup.For(realm).Timing.Playback = null;
                Emas.RelativeWorld.GeoSource source = Find<Emas.RelativeWorld.GeoSource>();
                Assert.That(source.AutomaticAdvance, Is.True);
                Assert.That(source.SimulateJitterAndDelay, Is.True);
                source.SpeedKilometersPerHour = 1037.12f;
                source.enabled = false;
                double sdkStarted = Time.realtimeSinceStartupAsDouble;
                source.enabled = true;
                Key birdKey = new Key("relative-world", Emas.RelativeWorld.GeoSource.BirdKind, "bird");
                double startupDeadline = Time.realtimeSinceStartupAsDouble + 5;
                IGhost entity;
                while (!realm.TryGetGhost(birdKey, out entity) && Time.realtimeSinceStartupAsDouble < startupDeadline)
                {
                    yield return null;
                }
                Assert.That(entity, Is.Not.Null, "The automatic feed must deliver its first delayed observation.");
                Ghost bird = (Ghost)entity;
                Ghost origin = Car(realm, "origin");
                yield return WaitForMotionData(origin.GetRequired<Spatial>(), bird.GetRequired<Spatial>());
                foreach (Ghost ghost in new[] { origin, bird })
                {
                    Extrapolation extrapolation = ghost.GetRequired<Extrapolation>();
                    extrapolation.enabled = true;
                    extrapolation.MaximumExtrapolation = 0.05f;
                    ghost.GetRequired<Smoothing>().PositionHalfLife = 0.3f;
                }
                yield return AssertFastMotionRemainsStable(realm, bird, origin, sdkStarted);
                // Disable bird prediction without restarting the source, then pause on one packet.
                bird.GetRequired<Extrapolation>().enabled = false;
                yield return AssertMovingBirdWithoutExtrapolation(realm, source, bird, origin);
                yield return AssertHeldBirdPacketOnlySettles(realm, source, bird);
            }
            finally
            {
                Application.targetFrameRate = targetFrameRate;
                QualitySettings.vSyncCount = verticalSync;
            }
        }

        /// <summary>
        /// Automatic SDK timestamps follow real elapsed time across a stalled frame, so changing the extrapolation cap does not
        /// introduce a large reference offset.
        /// </summary>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator RelativeWorld_AutomaticClockTracksRealtimeAcrossAStalledFrame()
        {
            float maximumDeltaTime = Time.maximumDeltaTime;
            try
            {
                Time.timeScale = 1f;
                yield return Load(true, true);
                Realm realm = Find<RealmSetup>().Realm;
                SpatialSetup.For(realm).Timing.Playback = null;
                Emas.RelativeWorld.GeoSource source = Find<Emas.RelativeWorld.GeoSource>();
                Assert.That(source.AutomaticAdvance, Is.True);
                source.SimulateJitterAndDelay = false;
                source.enabled = false;
                source.enabled = true;
                yield return null;
                Ghost origin = Car(realm, "origin");
                Spatial spatial = origin.GetRequired<Spatial>();
                Extrapolation extrapolation = origin.GetRequired<Extrapolation>();
                origin.GetRequired<Smoothing>().enabled = false;
                extrapolation.MaximumExtrapolation = 0.15f;
                spatial.ResetPresentation(); // Establish extrapolation-only setup before measuring the independent SDK clock.
                yield return WaitForSample(spatial);

                Timestamp beforeSample = spatial.PositionTime.Value;
                double beforeStall = Time.realtimeSinceStartupAsDouble;
                Time.maximumDeltaTime = 0.02f;
                // Pause the Editor and check that delivery waits while the SDK clock keeps running.
                System.Threading.Thread.Sleep(120);
                yield return null;
                yield return WaitForSampleAfter(spatial, beforeSample);
                double elapsed = Time.realtimeSinceStartupAsDouble - beforeStall;
                double sourceElapsed = spatial.PositionTime.Value.ElapsedSince(beforeSample);
                Assert.That(sourceElapsed, Is.EqualTo(elapsed).Within(0.04),
                    "A clamped Unity frame duration must not leave fresh source packets permanently behind the extrapolation "
                    + "clock.");

                extrapolation.MaximumExtrapolation = 0.5f;
                // Increase the prediction limit and check that fresh samples do not gain extra lead.
                Timestamp beforeCapChange = spatial.PositionTime.Value;
                yield return WaitForSampleAfter(spatial, beforeCapChange);
                Assert.That(Double3.Distance(FrameContext(realm).Source.Position, spatial.Position), Is.LessThan(5),
                    "Fresh 100 m/s observations must not jump toward a larger cap when changing it from 0.15 s to 0.5 s.");
                AssertOriginPose(origin);

                Time.timeScale = 0f;
                // Check that the SDK keeps sampling in real time when the scene's scaled time is paused.
                Timestamp beforeScaledPause = spatial.PositionTime.Value;
                double scaledPauseStarted = Time.realtimeSinceStartupAsDouble;
                yield return WaitForSampleAfter(spatial, beforeScaledPause);
                double scaledPauseElapsed = Time.realtimeSinceStartupAsDouble - scaledPauseStarted;
                Assert.That(spatial.PositionTime.Value.ElapsedSince(beforeScaledPause), Is.GreaterThan(0));
                Assert.That(spatial.PositionTime.Value.ElapsedSince(beforeScaledPause),
                    Is.EqualTo(scaledPauseElapsed).Within(0.04),
                    "The independent SDK clock continues when scaled scene time is paused.");

                source.AutomaticAdvance = false;
                realm.Update();
                // Step manually, then resume automatic time and check that distance and clock timing remain correct.
                yield return WaitForStableSample(spatial);
                Timestamp heldSample = spatial.PositionTime.Value;
                Double3 heldPosition = spatial.Position;
                yield return null;
                yield return null;
                Assert.That(spatial.PositionTime.Value, Is.EqualTo(heldSample), "Manual mode holds the last SDK observation.");
                source.Advance(1.0);
                realm.Update();
                yield return WaitForSampleAfter(spatial, heldSample);
                Assert.That(Double3.Distance(spatial.Position, heldPosition), Is.EqualTo(100).Within(0.001));
                Double3 manuallyAdvancedPosition = spatial.Position;
                source.AutomaticAdvance = true;
                realm.Update();
                Timestamp manualSample = spatial.PositionTime.Value;
                yield return WaitForSampleAfter(spatial, manualSample);
                Assert.That(Double3.Distance(spatial.Position, manuallyAdvancedPosition), Is.LessThan(1),
                    "Resuming automatic mode preserves distance travelled instead of restarting the SDK.");
                Assert.That(Double3.Distance(FrameContext(realm).Source.Position, spatial.Position), Is.LessThan(5),
                    "Changing source clock modes rebases the Realm clock without predicting through the manual pause or jump.");
            }
            finally
            {
                Time.maximumDeltaTime = maximumDeltaTime;
            }
        }

        /// <summary>
        /// Separate optional motion traits convert ENU linear motion and aircraft body angular rates independently of
        /// pose-reader order and clear unavailable channels.
        /// </summary>
        /// <returns>An iterator that waits for the worker result from direct spatial input.</returns>
        [UnityTest]
        public IEnumerator GeoMotionReaders_ApplyOptionalLinearAndAngularMotionThroughRealmTraitUpdates()
        {
            GameObject prefab = new GameObject("optional velocity root");
            prefab.SetActive(false);
            Ghost root = prefab.AddComponent<Ghost>();
            prefab.AddComponent<Emas.RelativeWorld.GeoVelocityTrait>();
            prefab.AddComponent<Emas.RelativeWorld.GeoAccelerationTrait>();
            prefab.AddComponent<Emas.RelativeWorld.GeoAngularVelocityTrait>();
            ManifestationBlueprint blueprint = ScriptableObject.CreateInstance<ManifestationBlueprint>();
            try
            {
                using (Realm realm = new Realm())
                {
                    blueprint.Configure(CarKind, root, null, null);
                    realm.RegisterManifestationBlueprint(blueprint);
                    Emas.RelativeWorld.GeoPoseReading reading = new Emas.RelativeWorld.GeoPoseReading(
                        "optional", "Optional motion", CarKind, default, 0, 90, 40, 0, 0, 0);
                    realm.RegisterPresenceInitializer<Ghost>(CarKind, (presence, ghost) =>
                    {
                        ghost.GetRequired<Emas.RelativeWorld.GeoVelocityTrait>().Bind(() => reading);
                        ghost.GetRequired<Emas.RelativeWorld.GeoAccelerationTrait>().Bind(() => reading);
                        ghost.GetRequired<Emas.RelativeWorld.GeoAngularVelocityTrait>().Bind(() => reading);
                    });
                    VelocityDetector detector = new VelocityDetector();
                    realm.GetOrCreateAnchor("sdk", detector);
                    Ghost ghost = detector.Publish();
                    Spatial spatial = ghost.GetRequired<Spatial>();
                    GeoPosition position = new GeoPosition(52, 13, 40);
                    spatial.SetGeographicPosition(position);
                    ghost.gameObject.AddComponent<Smoothing>().PositionHalfLife = 0.1f;
                    Assert.That(
                        ghost.GetComponent<Extrapolation>(),
                        Is.Null,
                        "Input traits require only Spatial, not a prediction component.");
                    realm.ReferenceFrame = new ReferenceFrame
                    {
                        Space = ReferenceSpace.Geographic,
                        Source = SpatialSetup.Source(realm, ghost.Key)
                    };
                    realm.Update();
                    SpatialSetup.For(realm).Timing.Playback = new SynchronousPlayback(null);
                    Assert.That(spatial.HasVelocity, Is.False);
                    // Check that missing motion stays missing instead of being supplied as zero.
                    Assert.That(spatial.HasAcceleration, Is.False);
                    Assert.That(spatial.HasAngularVelocity, Is.False);
                    reading = new Emas.RelativeWorld.GeoPoseReading("optional", "Optional motion", CarKind,
                        default, 0, 90, 40, 0, 0, 0, eastNorthUpVelocity: new Double3(1, 2, 3),
                        eastNorthUpAcceleration: new Double3(4, 5, 6), bodyAngularVelocity: new Double3(1, 2, 3));
                    realm.Update();
                    Assert.That(spatial.HasVelocity, Is.True);
                    Assert.That(Double3.Distance(spatial.Velocity, new Double3(-1, 3, 2)), Is.LessThan(1e-12));
                    Assert.That(spatial.HasAcceleration, Is.True);
                    Assert.That(Double3.Distance(spatial.Acceleration, new Double3(-4, 6, 5)), Is.LessThan(1e-12));
                    Assert.That(spatial.HasAngularVelocity, Is.True);
                    Assert.That(spatial.AngularVelocity, Is.EqualTo(new Double3(-2, 3, -1)));
                    Assert.That(
                        spatial.Position,
                        Is.EqualTo(position.ToEarthCentered()),
                        "Motion traits do not overwrite pose or use its location implicitly.");
                    // Supply both rate formats to check that world rates win and conversion uses the packet's origin.
                    reading = new Emas.RelativeWorld.GeoPoseReading("optional", "World angular motion", CarKind,
                        default, 0, 90, 40, 0, 0, 0, bodyAngularVelocity: new Double3(100, 0, 0),
                        eastNorthUpAngularVelocity: new Double3(1, 2, 3));
                    realm.Update();
                    Assert.That(Double3.Distance(spatial.AngularVelocity, new Double3(-1, 3, 2)), Is.LessThan(1e-12),
                        "World ENU input uses the reading's origin and takes precedence over optional body input.");
                    reading = null;
                    // Remove optional motion data and check that the supplied rate is cleared while the Ghost remains.
                    realm.Update();
                    Assert.That(spatial.HasVelocity, Is.False);
                    Assert.That(spatial.HasAcceleration, Is.False);
                    Assert.That(spatial.HasAngularVelocity, Is.False);
                    Assert.That(spatial.IsInRange, Is.True);
                    ghost.GetRequired<Emas.RelativeWorld.GeoAccelerationTrait>().enabled = false;
                    spatial.SetEarthCenteredAcceleration(new Double3(7, 8, 9));
                    realm.Update();
                    for (int frame = 0; frame < 120
                        && (!spatial.HasAcceleration || spatial.Acceleration != new Double3(7, 8, 9)); frame++)
                    {
                        yield return null;
                        realm.Update();
                    }
                    Assert.That(spatial.Acceleration, Is.EqualTo(new Double3(7, 8, 9)));
                    AssertOriginPose(ghost);
                }
            }
            finally
            {
                Object.DestroyImmediate(blueprint);
                Object.DestroyImmediate(prefab);
            }
        }

        private static IEnumerator MeasureSampleMotion(Realm realm, Emas.RelativeWorld.GeoSource source,
            float interpolationDelay, SampleMotionMetrics metrics)
        {
            // Restart the same repeatable feed for each playback setting, then let corrections settle.
            SpatialSetup.For(realm).Timing.Playback = new BufferedInterpolation(interpolationDelay);
            source.enabled = false;
            source.enabled = true;
            Key birdKey = new Key("relative-world", Emas.RelativeWorld.GeoSource.BirdKind, "bird");
            double deadline = Time.realtimeSinceStartupAsDouble + 5;
            IGhost entity;
            while (!realm.TryGetGhost(birdKey, out entity) && Time.realtimeSinceStartupAsDouble < deadline)
            {
                yield return null;
            }
            Assert.That(entity, Is.Not.Null);
            Ghost bird = (Ghost)entity;
            Ghost origin = Car(realm, "origin");
            Extrapolation extrapolation = bird.GetRequired<Extrapolation>();
            Assert.That(extrapolation.MaximumExtrapolation, Is.EqualTo(0.05f));
            extrapolation.enabled = false;
            Spatial spatial = bird.GetRequired<Spatial>();
            Spatial originSpatial = origin.GetRequired<Spatial>();
            deadline = Time.realtimeSinceStartupAsDouble + 0.6;
            do
            {
                yield return null;
            }
            while (Time.realtimeSinceStartupAsDouble < deadline);

            Vector3 previous = bird.transform.position - origin.transform.position;
            double previousTime = Time.realtimeSinceStartupAsDouble;
            deadline = previousTime + 2;
            // Compare the displayed target offset with the raw source offset for a fixed amount of real time.
            do
            {
                yield return null;
                double now = Time.realtimeSinceStartupAsDouble;
                Vector3 current = bird.transform.position - origin.transform.position;
                Assert.That(spatial.IsInRange, Is.True);
                Assert.That(originSpatial.IsInRange, Is.True);
                Assert.That(spatial.PositionTime, Is.EqualTo(originSpatial.PositionTime),
                    "The feed publishes each complete observation frame with one shared timestamp.");
                double step = now - previousTime;
                if (step > 0)
                {
                    metrics.Record(previous, current, step, Double3.Distance(spatial.Position, originSpatial.Position));
                }
                previous = current;
                previousTime = now;
            }
            while (previousTime < deadline);
        }

        private static IEnumerator AssertBufferedStopAndRestart(Realm realm, Emas.RelativeWorld.GeoSource source)
        {
            Ghost origin = Car(realm, "origin");
            Ghost bird = (Ghost)realm.Query().OfKind(Emas.RelativeWorld.GeoSource.BirdKind).FirstOrDefault();
            Spatial spatial = bird.GetRequired<Spatial>();
            foreach (float speed in new[] { 0f, 360f })
            {
                // Check that roots are reused while delayed samples switch the reference between stopped and moving.
                source.SpeedKilometersPerHour = speed;
                double deadline = Time.realtimeSinceStartupAsDouble + 0.6;
                do
                {
                    yield return null;
                    Assert.That(spatial.IsInRange, Is.True);
                    Assert.That(origin.GetRequired<Spatial>().IsInRange, Is.True);
                    Assert.That(Vector3.Distance(bird.transform.position, origin.transform.position), Is.LessThan(25),
                        "Shared motion must remain aligned while delayed packets describe an abrupt stop or restart.");
                    AssertOriginPose(origin);
                }
                while (Time.realtimeSinceStartupAsDouble < deadline);
                Assert.That(Double3.Distance(origin.GetRequired<Spatial>().Velocity, default(Double3)),
                    Is.EqualTo(speed / 3.6).Within(0.001));
            }
        }

        private static IEnumerator AssertFastMotionRemainsStable(Realm realm, Ghost bird, Ghost origin, double sdkStarted)
        {
            Spatial spatial = bird.GetRequired<Spatial>();
            Spatial originSpatial = origin.GetRequired<Spatial>();
            Extrapolation originExtrapolation = origin.GetRequired<Extrapolation>();
            View view = bird.GetComponentInChildren<View>();
            Assert.That(view, Is.Not.Null);
            Double3 initialObservation = spatial.Position;
            SampleMotionMetrics early = new SampleMotionMetrics();
            // Measure early and late in the run to catch errors that grow during long travel.
            SampleMotionMetrics late = new SampleMotionMetrics();
            SampleMotionMetrics entire = new SampleMotionMetrics();
            bool retainedView = true;
            double minimumArrivalAge = double.PositiveInfinity;
            double started = Time.realtimeSinceStartupAsDouble;
            double previousTime = started;
            Vector3 previous = bird.transform.position - origin.transform.position;
            do
            {
                yield return null;
                double now = Time.realtimeSinceStartupAsDouble;
                double elapsed = now - started;
                double step = now - previousTime;
                Assert.That(realm.TryGetGhost(bird.Key, out IGhost entity), Is.True);
                Assert.That(entity, Is.SameAs(bird));
                retainedView &= object.ReferenceEquals(bird.GetComponentInChildren<View>(), view);
                Assert.That(bird.GetRequired<Spatial>().HasVelocity, Is.True);
                Timestamp sample = spatial.PositionTime.Value;
                Assert.That(originSpatial.PositionTime, Is.EqualTo(sample));
                double sourceElapsed = now - sdkStarted;
                double arrivalAge = sourceElapsed - sample.ElapsedSince(new Timestamp(0, 0));
                minimumArrivalAge = System.Math.Min(minimumArrivalAge, arrivalAge);
                double sharedAge = System.Math.Max(0, arrivalAge - minimumArrivalAge);
                // Measure delay against the fastest arrival seen so far, as required by the public clock API.
                Double3 target = originSpatial.Position
                    + originExtrapolation.GetComponent<Spatial>().Velocity * System.Math.Min(sharedAge, 0.05);
                Vector3 current = bird.transform.position - origin.transform.position;
                SampleMotionMetrics window = elapsed >= 2 && elapsed < 6 ? early : elapsed >= 16 ? late : null;
                // Add each frame to the full-run totals and to the matching comparison period.
                foreach (SampleMotionMetrics metrics in new[] { entire, window })
                {
                    if (metrics != null && step > 0)
                    {
                        metrics.Record(previous, current, step, Double3.Distance(spatial.Position, originSpatial.Position));
                        metrics.RecordTiming(sample, sourceElapsed, step, sharedAge > 0.05,
                            spatial.IsInRange
                                && originSpatial.IsInRange, originSpatial.Position, FrameContext(realm).Source.Position, target);
                    }
                }
                previous = current;
                previousTime = now;
            }
            while (previousTime - started < 20);

            early.WriteReport("560 kt early window (2-6 s)");
            late.WriteReport("560 kt late window (16-20 s)");
            entire.WriteReport("560 kt complete 20 s run");
            Assert.That(entire.SuppressedFrames, Is.Zero);
            Assert.That(retainedView, Is.True);
            Assert.That(Double3.Distance(initialObservation, spatial.Position), Is.GreaterThan(5000));
            AssertFastMotionWindows(early, late);
        }

        private static void AssertFastMotionWindows(SampleMotionMetrics early, SampleMotionMetrics late)
        {
            Assert.That(
                late.SourceProgress, Is.InRange(0.95, 1.05), "Fresh SDK timestamps must retain the realtime clock rate.");
            Assert.That(late.ReferenceProgress, Is.InRange(0.95, 1.05), "The reference must continue travelling with the SDK.");
            Assert.That(
                late.ReferenceError, Is.LessThan(5), "Strong filtering must not accumulate lag behind the capped SDK target.");
            Assert.That(late.ReferenceError, Is.LessThan(early.ReferenceError * 2 + 1));
            Assert.That(
                late.DistanceError, Is.LessThan(1.5), "The noisy bird must remain on its relative orbit after long travel.");
            Assert.That(late.DistanceError, Is.LessThan(early.DistanceError * 2 + 0.25));
            Assert.That(late.VelocityError, Is.LessThan(early.VelocityError * 2 + 2),
                "Frame-to-frame jitter must not grow with time spent tracking the moving source.");
        }

        private static IEnumerator AssertMovingBirdWithoutExtrapolation(Realm realm, Emas.RelativeWorld.GeoSource source,
            Ghost bird, Ghost origin)
        {
            Spatial spatial = bird.GetRequired<Spatial>();
            Extrapolation extrapolation = bird.GetRequired<Extrapolation>();
            View view = bird.GetComponentInChildren<View>();
            Assert.That(view, Is.Not.Null);
            Double3 initialObservation = spatial.Position;
            Timestamp previousSample = spatial.PositionTime.Value;
            int freshObservations = 0;
            float maximumDistance = 0;
            double deadline = Time.realtimeSinceStartupAsDouble + 1.2;
            // Check that fresh samples keep the bird moving when prediction is disabled only on the bird.
            do
            {
                yield return null;
                Assert.That(
                    source.AutomaticAdvance, Is.True, "This phase must retain the running SDK and presentation history.");
                Assert.That(spatial.IsInRange, Is.True);
                Assert.That(origin.GetRequired<Spatial>().IsInRange, Is.True);
                Assert.That(bird.GetComponentInChildren<View>(), Is.SameAs(view));
                Assert.That(extrapolation.enabled, Is.False);
                Assert.That(
                    extrapolation.GetComponent<Spatial>().HasVelocity,
                    Is.True,
                    "Observation smoothing retains the supplied SDK velocity.");
                Assert.That(origin.GetRequired<Extrapolation>().enabled, Is.True);
                maximumDistance = Mathf.Max(
                    maximumDistance, Vector3.Distance(bird.transform.position, origin.transform.position));
                Assert.That(maximumDistance, Is.LessThan(25),
                    "Turning extrapolation off must not reintroduce speed-dependent smoothing lag or range suppression.");
                Timestamp sample = spatial.PositionTime.Value;
                Assert.That(sample.CompareTo(previousSample), Is.GreaterThanOrEqualTo(0));
                if (sample.CompareTo(previousSample) > 0)
                {
                    freshObservations++;
                    previousSample = sample;
                }
            }
            while (Time.realtimeSinceStartupAsDouble < deadline);

            double travel = Double3.Distance(initialObservation, spatial.Position);
            TestContext.WriteLine("560 kt with bird extrapolation disabled: maximum relative distance=" + maximumDistance
                + " m; fresh observations=" + freshObservations + "; raw travel=" + travel + " m");
            Assert.That(freshObservations, Is.GreaterThan(5));
            Assert.That(travel, Is.GreaterThan(250));
        }

        private static IEnumerator AssertHeldBirdPacketOnlySettles(Realm realm, Emas.RelativeWorld.GeoSource source, Ghost bird)
        {
            Spatial spatial = bird.GetRequired<Spatial>();
            // Manual mode resets the clock baseline and pose history. Deliver one more
            // noisy sample to create a correction, then hold that SDK packet without advancing time.
            source.AutomaticAdvance = false;
            realm.Update();
            yield return WaitForStableSample(spatial);
            Timestamp beforeManualPacket = spatial.PositionTime.Value;
            source.Advance(0.2);
            realm.Update();
            yield return WaitForSampleAfter(spatial, beforeManualPacket);
            Timestamp heldSample = spatial.PositionTime.Value;
            Double3 heldObservation = spatial.Position;
            Assert.That(heldSample.CompareTo(beforeManualPacket), Is.GreaterThan(0));
            double initialError = Double3.Distance(heldObservation,
                FrameProjection(realm).ToSimulationPosition(bird.transform.position));
            double previousError = initialError;
            double deadline = Time.realtimeSinceStartupAsDouble + 0.6;
            do
            {
                yield return null;
                Assert.That(spatial.PositionTime.Value, Is.EqualTo(heldSample));
                Assert.That(spatial.Position, Is.EqualTo(heldObservation));
                Assert.That(spatial.IsInRange, Is.True);
                // Compare in ECEF so prediction on the origin cannot hide extra motion added to the bird.
                double error = Double3.Distance(heldObservation,
                    FrameProjection(realm).ToSimulationPosition(bird.transform.position));
                Assert.That(error, Is.LessThanOrEqualTo(previousError + 0.001),
                    "Without a new packet or enabled extrapolation, only the existing smoothing correction may settle.");
                previousError = error;
            }
            while (Time.realtimeSinceStartupAsDouble < deadline);
            Assert.That(previousError, Is.LessThanOrEqualTo(initialError * 0.65 + 0.001),
                "A held noisy observation must converge instead of continuing to integrate the SDK velocity.");
        }

        private IEnumerator Load(bool withImpairments = false, bool automaticAdvance = false)
        {
            const string path = "Assets/Samples/RelativeWorld/RelativeWorld.unity";
            yield return SceneManager.LoadSceneAsync(path, LoadSceneMode.Additive);
            _scene = SceneManager.GetSceneByPath(path);
            Emas.RelativeWorld.GeoSource source = Find<Emas.RelativeWorld.GeoSource>();
            source.AutomaticAdvance = automaticAdvance;
            if (!withImpairments)
            {
                source.SpeedKilometersPerHour = 28.8f;
                source.SimulateJitterAndDelay = false;
            }

            // Loading may take time before this coroutine resumes. Restart tracking so manual
            // tests start at SDK time zero and RoadMotion starts from the new reference frame.
            RealmSetup setup = Find<RealmSetup>();
            setup.gameObject.SetActive(false);
            setup.gameObject.SetActive(true);
            setup.StartRealm();
            if (!withImpairments)
            {
                // Disable filters before RoadMotion reads this frame. Even a small prediction lead could
                // otherwise be counted as travel when these tests switch to raw poses.
                UseDirectPresentation(setup.Realm);
            }
            yield return null;
            yield return null; // Let RoadMotion capture the initial reference before manually advancing the SDK.
        }

        private static void UseDirectPresentation(Realm realm)
        {
            // These mapping tests advance SDK time in jumps, independently of the display clock.
            SpatialSetup.For(realm).Timing.Playback = new SynchronousPlayback(null);
            foreach (IGhost entity in realm.Ghosts)
            {
                Ghost ghost = (Ghost)entity;
                ghost.GetRequired<Extrapolation>().enabled = false;
                ghost.GetRequired<Smoothing>().enabled = false;
                // Exact mapping setup deliberately bypasses live-tuning transitions.
                ghost.GetRequired<Spatial>().ResetPresentation();
            }
            realm.Update();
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
            Assert.Fail("Missing authored sample component: " + typeof(T).Name);
            return null;
        }

        private static Ghost Car(Realm realm, string id)
        {
            Assert.That(realm.TryGetGhost(new Key("relative-world", CarKind, id), out IGhost ghost), Is.True, id);
            return (Ghost)ghost;
        }

        private static Ghost Foot(Realm realm, string id)
        {
            Assert.That(realm.TryGetGhost(new Key("relative-world", Emas.RelativeWorld.GeoSource.BirdFootKind, id),
                out IGhost ghost), Is.True, id);
            return (Ghost)ghost;
        }

        private static void AssertFeetAttached(Ghost bird, Ghost left, Ghost right)
        {
            Ghost[] feet = { left, right };
            for (int index = 0; index < feet.Length; index++)
            {
                Ghost foot = feet[index];
                Assert.That(foot.GetComponent<Spatial>().AttachedTo, Is.EqualTo(bird.Key));
                Vector3 offset = Quaternion.Inverse(
                    bird.transform.rotation) * (foot.transform.position - bird.transform.position);
                Assert.That(Vector3.Distance(offset, new Vector3(index == 0 ? -0.085f : 0.085f, -0.09f, 0.02f)),
                    Is.LessThan(0.0001f));
                Assert.That(Quaternion.Angle(foot.transform.rotation, bird.transform.rotation), Is.LessThan(0.01f));
                Assert.That(foot.transform.parent, Is.SameAs(bird.transform.parent));
            }
        }

        private static void AssertOriginPose(Ghost origin)
        {
            Assert.That(origin.transform.position.sqrMagnitude, Is.LessThan(0.000001f));
            Assert.That(Quaternion.Angle(origin.transform.rotation, Quaternion.identity), Is.LessThan(0.01f));
        }

        private static ProjectionContext FrameContext(Realm realm)
        {
            Assert.That(
                SpatialSetup.For(realm).TryGetFrameContext(realm.ReferenceFrame, out ProjectionContext context), Is.True);
            return context;
        }

        private static LocalProjection FrameProjection(Realm realm)
        {
            ProjectionContext context = FrameContext(realm);
            ReferenceFrame frame = realm.ReferenceFrame;
            return new LocalProjection(context.Local.HasPosition, context.Source.Position, frame.UnityPosition,
                context.Local.ToUnityRotation(Quaternion.identity), context.Source.Context.Coordinates,
                frame.MaxDistance, frame.Space);
        }

        private static IEnumerator WaitForSample(Spatial spatial)
        {
            int frame = 0;
            while (!spatial.PositionTime.HasValue && frame < 120)
            {
                frame++;
                yield return null;
            }

            Assert.That(spatial.PositionTime.HasValue, Is.True,
                "The asynchronous spatial result must arrive within the frame bound.");
        }

        private static IEnumerator WaitForSampleAfter(Spatial spatial, Timestamp previous)
        {
            int frame = 0;
            while ((!spatial.PositionTime.HasValue
                || spatial.PositionTime.Value.CompareTo(previous) <= 0) && frame < 120)
            {
                frame++;
                yield return null;
            }

            Assert.That(spatial.PositionTime.HasValue, Is.True);
            Assert.That(spatial.PositionTime.Value.CompareTo(previous), Is.GreaterThan(0),
                "The asynchronous spatial result must advance beyond the previous sample.");
        }

        private static IEnumerator WaitForStableSample(Spatial spatial)
        {
            Timestamp? previous = spatial.PositionTime;
            int stableFrames = 0;
            for (int frame = 0; frame < 120 && stableFrames < 3; frame++)
            {
                yield return null;
                Timestamp? current = spatial.PositionTime;
                if (previous.HasValue && current.HasValue && current.Value.Equals(previous.Value))
                {
                    stableFrames++;
                }
                else
                {
                    stableFrames = 0;
                }

                previous = current;
            }

            Assert.That(stableFrames, Is.EqualTo(3),
                "The stopped SDK sample must remain stable for consecutive Unity frames.");
        }

        private static IEnumerator WaitForMotionData(Spatial origin, Spatial bird)
        {
            int frame = 0;
            while ((!origin.PositionTime.HasValue || !bird.PositionTime.HasValue
                || !origin.HasVelocity || !bird.HasVelocity) && frame < 120)
            {
                frame++;
                yield return null;
            }

            Assert.That(origin.PositionTime.HasValue, Is.True);
            Assert.That(bird.PositionTime.HasValue, Is.True);
            Assert.That(origin.HasVelocity, Is.True,
                "The asynchronous origin observation must include velocity within the frame bound.");
            Assert.That(bird.HasVelocity, Is.True,
                "The asynchronous bird observation must include velocity within the frame bound.");
        }

        private static void AssertProjectedTarget(Realm realm, Ghost target, Spatial spatial)
        {
            LocalProjection frame = FrameProjection(realm);
            Assert.That(frame.HasPosition, Is.True);
            Assert.That(frame.TryToUnityPosition(spatial.Position, out Vector3 expectedPosition), Is.True);
            Assert.That(Vector3.Distance(target.transform.position, expectedPosition), Is.LessThan(0.001f));
            Assert.That(
                Quaternion.Angle(target.transform.rotation,
                    frame.ToUnityRotation(spatial.Rotation, GeoPosition.FromEarthCentered(spatial.Position))),
                Is.LessThan(0.01f));
        }
    }
}
