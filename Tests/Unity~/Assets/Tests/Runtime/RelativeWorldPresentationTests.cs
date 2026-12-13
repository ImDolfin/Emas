using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Tests.Samples
{
    /// <summary>
    /// Measures buffered and extrapolated motion in the sample scene.
    /// </summary>
    public sealed class RelativeWorldPresentationTests : RelativeWorldTestFixture
    {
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

            /// <summary>The largest displayed distance from the origin, in metres.</summary>
            internal float MaximumRelativeDistance
            {
                get; private set;
            }
            /// <summary>The number of measured frames where the target is out of range.</summary>
            internal int SuppressedFrames
            {
                get; private set;
            }
            /// <summary>The time-weighted RMS velocity error, in metres per second.</summary>
            internal double VelocityError => System.Math.Sqrt(_velocityErrorSquared / _duration);
            /// <summary>The time-weighted RMS displayed distance error, in metres.</summary>
            internal double DistanceError => System.Math.Sqrt(_distanceErrorSquared / _duration);
            /// <summary>The time-weighted RMS raw distance error, in metres.</summary>
            internal double RawDistanceError => System.Math.Sqrt(_rawDistanceErrorSquared / _duration);
            /// <summary>The time-weighted RMS reference position error, in metres.</summary>
            internal double ReferenceError => System.Math.Sqrt(_referenceErrorSquared / _duration);
            /// <summary>The ratio of sample time advanced to elapsed SDK time.</summary>
            internal double SourceProgress => (_lastSample - _firstSample) / (_lastSourceElapsed - _firstSourceElapsed);
            /// <summary>The ratio of presented reference travel to raw travel.</summary>
            internal double ReferenceProgress => Double3.Distance(_lastReference, _firstReference)
                / Double3.Distance(_lastRawReference, _firstRawReference);

            /// <summary>Records the displayed and raw motion error for a frame.</summary>
            /// <param name="previous">The previous displayed position in metres.</param>
            /// <param name="current">The current displayed position in metres.</param>
            /// <param name="seconds">The frame interval in seconds.</param>
            /// <param name="rawDistance">The raw distance from the origin in metres.</param>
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

            /// <summary>Records packet timing, reference error and visibility for a frame.</summary>
            /// <param name="sample">The capture timestamp.</param>
            /// <param name="sourceElapsed">Elapsed SDK time in seconds.</param>
            /// <param name="seconds">The frame interval in seconds.</param>
            /// <param name="beyondCap">Whether packet age exceeds the prediction limit.</param>
            /// <param name="visible">Whether the target stays visible.</param>
            /// <param name="rawReference">The raw reference position.</param>
            /// <param name="reference">The presented reference position.</param>
            /// <param name="target">The expected reference position.</param>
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

            /// <summary>Writes measurements to the test output.</summary>
            /// <param name="label">The scenario label.</param>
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

        /// <summary>
        /// The authored shared buffer reduces packet stepping and observation noise at 100 m/s while keeping the bird aligned
        /// through abrupt stops and restarts.
        /// </summary>
        /// <returns>An iterator that measures the actual sample at its requested presentation rate.</returns>
        [UnityTest]
        public IEnumerator RelativeWorld_BufferedPresentationFiltersNoiseAndPacketTiming()
        {
            // Arrange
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
                SampleMotionMetrics buffered = new SampleMotionMetrics();

                // Act. Measure the same source with immediate and buffered playback.
                yield return MeasureSampleMotion(realm, source, 0, immediate);
                yield return MeasureSampleMotion(realm, source, 0.1f, buffered);
                immediate.WriteReport("Immediate timeline");
                buffered.WriteReport("100 ms shared buffer");

                // Assert. Compare presentation errors under the two playback settings.
                Assert.That(buffered.VelocityError, Is.LessThan(immediate.VelocityError * 0.5),
                    "A shared playback timeline must substantially reduce visible packet-cadence ripple.");
                Assert.That(buffered.DistanceError, Is.LessThan(buffered.RawDistanceError * 0.7),
                    "Residual smoothing must reduce positional measurement error, independently of packet stepping.");
                Assert.That(buffered.MaximumRelativeDistance, Is.LessThan(25));

                // Act and assert. Verify buffered playback through stop and restart.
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
            // Arrange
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

                // Act and assert. Measure how fast motion behaves over time.
                yield return AssertFastMotionRemainsStable(realm, bird, origin, sdkStarted);

                // Act and assert. Disable prediction for the bird and check how it presents fresh samples.
                bird.GetRequired<Extrapolation>().enabled = false;
                yield return AssertMovingBirdWithoutExtrapolation(realm, source, bird, origin);

                // Act and assert. Hold one packet and check that the bird only settles toward it.
                yield return AssertHeldBirdPacketOnlySettles(realm, source, bird);
            }
            finally
            {
                Application.targetFrameRate = targetFrameRate;
                QualitySettings.vSyncCount = verticalSync;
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
    }
}
