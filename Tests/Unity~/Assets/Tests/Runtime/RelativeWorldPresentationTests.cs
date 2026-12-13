using System.Collections;
using System.Collections.Generic;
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

        private static readonly string[] BufferedPresentationFiltersNoiseAndPacketTimingChecks =
        {
            "AuthoredDelay",
            "AuthoredSpeed",
            "AuthoredImpairments",
            "AuthoredPredictionHorizon",
            "BufferedVisibility",
            "SharedTimestamp",
            "StopRestartAlignment",
            "StopRestartSpeed",
            "BufferReducesCadenceRipple",
            "SmoothingReducesDistanceError",
            "MaximumRelativeDistance"
        };

        private static readonly string[] FastMotionDoesNotDegradeOverTimeOrExtrapolateHeldBirdPacketsChecks =
        {
            "StartsWithImpairments",
            "InitialBirdView",
            "BirdIdentity",
            "TimedMotionData",
            "ViewRetained",
            "SustainedTravel",
            "InitialBirdViewWithoutPrediction",
            "VisibleWithoutPrediction",
            "MotionWithoutPrediction",
            "MonotonicWithoutPrediction",
            "RelativeDistanceWithoutPrediction",
            "FreshMotionWithoutPrediction",
            "HeldSampleAndRange",
            "HeldPoseDrift",
            "HeldPoseConvergence",
            "SourceClockRate",
            "ReferenceTravelRate",
            "ReferenceErrorBound",
            "ReferenceErrorGrowth",
            "RelativeDistanceErrorBound",
            "RelativeDistanceErrorGrowth",
            "RelativeVelocityErrorGrowth"
        };

        /// <summary>
        /// The authored shared buffer reduces packet stepping and observation noise at 100 m/s while keeping the bird aligned
        /// through abrupt stops and restarts.
        /// </summary>
        /// <param name="check">The observed result to verify.</param>
        /// <returns>An iterator that measures the actual sample at its requested presentation rate.</returns>
        [UnityTest]
        public IEnumerator RelativeWorld_BufferedPresentationFiltersNoiseAndPacketTiming(
            [ValueSource(nameof(BufferedPresentationFiltersNoiseAndPacketTimingChecks))] string check)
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
                float authoredDelay = ((BufferedInterpolation)SpatialSetup.For(realm).Timing.Playback).Delay;
                float authoredSpeed = source.SpeedKilometersPerHour;
                bool authoredImpairments = source.SimulateJitterAndDelay;

                switch (check)
                {
                    case "AuthoredDelay":
                        Assert.That(authoredDelay, Is.EqualTo(0.1f));
                        yield break;
                    case "AuthoredSpeed":
                        Assert.That(authoredSpeed, Is.EqualTo(360));
                        yield break;
                    case "AuthoredImpairments":
                        Assert.That(authoredImpairments, Is.True);
                        yield break;
                }
                SampleMotionMetrics immediate = new SampleMotionMetrics();
                SampleMotionMetrics buffered = new SampleMotionMetrics();
                List<string> deviations = new List<string>();

                // Act. Measure the same source with immediate and buffered playback.
                if (check == "BufferReducesCadenceRipple")
                {
                    yield return MeasureSampleMotion(realm, source, 0, immediate, deviations);
                }

                yield return MeasureSampleMotion(realm, source, 0.1f, buffered, deviations);

                switch (check)
                {
                    case "AuthoredPredictionHorizon":
                        Assert.That(deviations, Has.No.Member("Authored extrapolation horizon"));
                        yield break;
                    case "BufferedVisibility":
                        Assert.That(deviations, Has.No.Member("Buffered visibility"));
                        yield break;
                    case "SharedTimestamp":
                        Assert.That(deviations, Has.No.Member("Shared observation timestamp"));
                        yield break;
                    case "BufferReducesCadenceRipple":
                        immediate.WriteReport("Immediate timeline");
                        buffered.WriteReport("100 ms shared buffer");
                        Assert.That(buffered.VelocityError, Is.LessThan(immediate.VelocityError * 0.5),
                            "A shared playback timeline must substantially reduce visible packet-cadence ripple.");
                        yield break;
                    case "SmoothingReducesDistanceError":
                        Assert.That(buffered.DistanceError, Is.LessThan(buffered.RawDistanceError * 0.7),
                            "Residual smoothing must reduce positional measurement error, independently of packet stepping.");
                        yield break;
                    case "MaximumRelativeDistance":
                        Assert.That(buffered.MaximumRelativeDistance, Is.LessThan(25));
                        yield break;
                }
                yield return MeasureBufferedStopAndRestart(realm, source, deviations);

                // Assert
                switch (check)
                {
                    case "StopRestartAlignment":
                        Assert.That(deviations, Has.No.Member("Stop or restart alignment"));
                        break;
                    case "StopRestartSpeed":
                        Assert.That(deviations, Has.No.Member("Stop or restart speed"));
                        break;
                    default:
                        throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
                }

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
        /// <param name="check">The observed result to verify.</param>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator RelativeWorld_FastMotionDoesNotDegradeOverTimeOrExtrapolateHeldBirdPackets(
            [ValueSource(nameof(FastMotionDoesNotDegradeOverTimeOrExtrapolateHeldBirdPacketsChecks))] string check)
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
                bool startedWithImpairments = source.AutomaticAdvance && source.SimulateJitterAndDelay;

                if (check == "StartsWithImpairments")
                {
                    Assert.That(startedWithImpairments, Is.True);
                    yield break;
                }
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
                if (entity == null)
                {
                    throw new System.TimeoutException("The automatic feed did not deliver its first delayed observation.");
                }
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

                if (check == "InitialBirdView")
                {
                    Assert.That(bird.GetComponentInChildren<View>(), Is.Not.Null);
                    yield break;
                }

                List<string> deviations = new List<string>();
                switch (check)
                {
                    case "BirdIdentity":
                    case "TimedMotionData":
                    case "ViewRetained":
                    case "SustainedTravel":
                    case "SourceClockRate":
                    case "ReferenceTravelRate":
                    case "ReferenceErrorBound":
                    case "ReferenceErrorGrowth":
                    case "RelativeDistanceErrorBound":
                    case "RelativeDistanceErrorGrowth":
                    case "RelativeVelocityErrorGrowth":
                        yield return CheckSustainedFlight(realm, bird, origin, sdkStarted, check);
                        yield break;
                }

                // Arrange. Give the newly enabled filter time to settle on the available flight feed.
                yield return new WaitForSecondsRealtime(1.2f);

                // Act. Disable prediction for the bird while the origin continues to predict.
                bird.GetRequired<Extrapolation>().enabled = false;
                if (check == "InitialBirdViewWithoutPrediction")
                {
                    Assert.That(bird.GetComponentInChildren<View>(), Is.Not.Null);
                    yield break;
                }

                bool heldPacket = check == "HeldSampleAndRange" || check == "HeldPoseDrift" || check == "HeldPoseConvergence";
                if (!heldPacket)
                {
                    yield return MeasureMovingBirdWithoutExtrapolation(source, bird, origin, deviations);
                }

                switch (check)
                {
                    case "VisibleWithoutPrediction":
                        Assert.That(deviations, Has.No.Member("Visibility and view identity without bird extrapolation"));
                        yield break;
                    case "MotionWithoutPrediction":
                        Assert.That(deviations, Has.No.Member("Motion data without bird extrapolation"));
                        yield break;
                    case "MonotonicWithoutPrediction":
                        Assert.That(deviations, Has.No.Member("Sample time moved backwards"));
                        yield break;
                    case "RelativeDistanceWithoutPrediction":
                        Assert.That(deviations, Has.No.Member("Relative distance without bird extrapolation"));
                        yield break;
                    case "FreshMotionWithoutPrediction":
                        Assert.That(deviations, Has.No.Member("Fresh motion without bird extrapolation"));
                        yield break;
                }
                yield return MeasureHeldBirdPacket(realm, source, bird, deviations);

                // Assert
                switch (check)
                {
                    case "HeldSampleAndRange":
                        Assert.That(deviations, Has.No.Member("Held sample and range"));
                        break;
                    case "HeldPoseDrift":
                        Assert.That(deviations, Has.No.Member("Held pose drift"));
                        break;
                    case "HeldPoseConvergence":
                        Assert.That(deviations, Has.No.Member("Held pose convergence"));
                        break;
                    default:
                        throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
                }
            }
            finally
            {
                Application.targetFrameRate = targetFrameRate;
                QualitySettings.vSyncCount = verticalSync;
            }
        }

        private static IEnumerator MeasureSampleMotion(Realm realm, Emas.RelativeWorld.GeoSource source,
            float interpolationDelay, SampleMotionMetrics metrics, List<string> deviations)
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
            if (entity == null)
            {
                throw new System.TimeoutException("No bird observation arrived before the playback measurement deadline.");
            }
            Ghost bird = (Ghost)entity;
            Ghost origin = Car(realm, "origin");
            Extrapolation extrapolation = bird.GetRequired<Extrapolation>();
            RecordDeviation(deviations, extrapolation.MaximumExtrapolation == 0.05f, "Authored extrapolation horizon");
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
                RecordDeviation(deviations, spatial.IsInRange && originSpatial.IsInRange, "Buffered visibility");
                RecordDeviation(deviations, System.Nullable.Equals(spatial.PositionTime, originSpatial.PositionTime),
                    "Shared observation timestamp");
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

        private static IEnumerator MeasureBufferedStopAndRestart(Realm realm, Emas.RelativeWorld.GeoSource source,
            List<string> deviations)
        {
            Ghost origin = Car(realm, "origin");
            Ghost bird = (Ghost)realm.Query().OfKind(Emas.RelativeWorld.GeoSource.BirdKind).FirstOrDefault();
            Spatial spatial = bird.GetRequired<Spatial>();
            Spatial originSpatial = origin.GetRequired<Spatial>();
            foreach (float speed in new[] { 0f, 360f })
            {
                // Check that roots are reused while delayed samples switch the reference between stopped and moving.
                source.SpeedKilometersPerHour = speed;
                double deadline = Time.realtimeSinceStartupAsDouble + 0.6;
                do
                {
                    yield return null;
                    float distance = Vector3.Distance(bird.transform.position, origin.transform.position);
                    RecordDeviation(deviations, spatial.IsInRange && originSpatial.IsInRange && distance < 25,
                        "Stop or restart alignment");
                }
                while (Time.realtimeSinceStartupAsDouble < deadline);
                double velocityError = Double3.Distance(originSpatial.Velocity, default) - speed / 3.6;
                RecordDeviation(deviations, System.Math.Abs(velocityError) <= 0.001, "Stop or restart speed");
            }
        }

        private static IEnumerator CheckSustainedFlight(Realm realm, Ghost bird, Ghost origin, double sdkStarted,
            string check)
        {
            // Arrange
            List<string> deviations = new List<string>();
            SampleMotionMetrics early = new SampleMotionMetrics();
            SampleMotionMetrics late = new SampleMotionMetrics();

            // Act
            yield return MeasureFastMotion(realm, bird, origin, sdkStarted, early, late, deviations);

            // Assert
            switch (check)
            {
                case "BirdIdentity":
                    Assert.That(deviations, Has.No.Member("Bird identity during sustained flight"));
                    yield break;
                case "TimedMotionData":
                    Assert.That(deviations, Has.No.Member("Motion data during sustained flight"));
                    yield break;
                case "ViewRetained":
                    Assert.That(deviations, Has.No.Member("View retained during sustained flight"));
                    yield break;
                case "SustainedTravel":
                    Assert.That(deviations, Has.No.Member("Sustained flight travel"));
                    yield break;
                case "SourceClockRate":
                    Assert.That(
                        late.SourceProgress,
                            Is.InRange(0.95, 1.05), "SDK timestamps must advance at the realtime clock rate.");
                    yield break;
                case "ReferenceTravelRate":
                    Assert.That(late.ReferenceProgress,
                        Is.InRange(0.95, 1.05), "Reference travel must keep pace with the SDK.");
                    yield break;
                case "ReferenceErrorBound":
                    Assert.That(
                        late.ReferenceError, Is.LessThan(5), "Reference lag must remain bounded.");
                    yield break;
                case "ReferenceErrorGrowth":
                    Assert.That(late.ReferenceError, Is.LessThan(early.ReferenceError * 2 + 1));
                    yield break;
                case "RelativeDistanceErrorBound":
                    Assert.That(
                        late.DistanceError, Is.LessThan(1.5), "The bird must stay within its relative orbit.");
                    yield break;
                case "RelativeDistanceErrorGrowth":
                    Assert.That(late.DistanceError, Is.LessThan(early.DistanceError * 2 + 0.25));
                    yield break;
                case "RelativeVelocityErrorGrowth":
                    Assert.That(late.VelocityError, Is.LessThan(early.VelocityError * 2 + 2),
                        "Frame-to-frame jitter must not grow with time spent tracking the moving source.");
                    yield break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown sustained-flight case.");
            }
        }

        private static IEnumerator MeasureFastMotion(Realm realm, Ghost bird, Ghost origin, double sdkStarted,
            SampleMotionMetrics early, SampleMotionMetrics late, List<string> deviations)
        {
            Spatial spatial = bird.GetRequired<Spatial>();
            Spatial originSpatial = origin.GetRequired<Spatial>();
            Extrapolation originExtrapolation = origin.GetRequired<Extrapolation>();
            View view = bird.GetComponentInChildren<View>();
            Double3 initialObservation = spatial.Position;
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
                RecordDeviation(deviations, realm.TryGetGhost(bird.Key, out IGhost entity)
                    && ReferenceEquals(entity, bird), "Bird identity during sustained flight");
                retainedView &= object.ReferenceEquals(bird.GetComponentInChildren<View>(), view);
                Timestamp sample = spatial.PositionTime.Value;
                RecordDeviation(deviations, spatial.HasVelocity && System.Nullable.Equals(originSpatial.PositionTime, sample),
                    "Motion data during sustained flight");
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
            RecordDeviation(deviations, entire.SuppressedFrames == 0 && retainedView, "View retained during sustained flight");
            double travel = Double3.Distance(initialObservation, spatial.Position);
            RecordDeviation(deviations, travel > 5000, "Sustained flight travel");
        }

        private static IEnumerator MeasureMovingBirdWithoutExtrapolation(Emas.RelativeWorld.GeoSource source,
            Ghost bird, Ghost origin, List<string> deviations)
        {
            Spatial spatial = bird.GetRequired<Spatial>();
            Extrapolation extrapolation = bird.GetRequired<Extrapolation>();
            View view = bird.GetComponentInChildren<View>();
            Double3 initialObservation = spatial.Position;
            Timestamp previousSample = spatial.PositionTime.Value;
            int freshObservations = 0;
            float maximumDistance = 0;
            double deadline = Time.realtimeSinceStartupAsDouble + 1.2;
            // Check that fresh samples keep the bird moving when prediction is disabled only on the bird.
            do
            {
                yield return null;
                RecordDeviation(deviations, source.AutomaticAdvance && spatial.IsInRange
                    && origin.GetRequired<Spatial>().IsInRange && ReferenceEquals(bird.GetComponentInChildren<View>(), view),
                    "Visibility and view identity without bird extrapolation");
                RecordDeviation(deviations, !extrapolation.enabled && spatial.HasVelocity
                    && origin.GetRequired<Extrapolation>().enabled, "Motion data without bird extrapolation");
                maximumDistance = Mathf.Max(
                    maximumDistance, Vector3.Distance(bird.transform.position, origin.transform.position));
                Timestamp sample = spatial.PositionTime.Value;
                RecordDeviation(deviations, sample.CompareTo(previousSample) >= 0, "Sample time moved backwards");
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
            RecordDeviation(deviations, maximumDistance < 25, "Relative distance without bird extrapolation");
            RecordDeviation(deviations, freshObservations > 5 && travel > 250, "Fresh motion without bird extrapolation");
        }

        private static IEnumerator MeasureHeldBirdPacket(Realm realm, Emas.RelativeWorld.GeoSource source, Ghost bird,
            List<string> deviations)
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
            double initialError = Double3.Distance(heldObservation,
                FrameProjection(realm).ToSimulationPosition(bird.transform.position));
            double previousError = initialError;
            double deadline = Time.realtimeSinceStartupAsDouble + 0.6;
            do
            {
                yield return null;
                RecordDeviation(deviations, spatial.PositionTime.Value.Equals(heldSample)
                    && spatial.Position == heldObservation && spatial.IsInRange, "Held sample and range");
                // Compare in ECEF so prediction on the origin cannot hide extra motion added to the bird.
                double error = Double3.Distance(heldObservation,
                    FrameProjection(realm).ToSimulationPosition(bird.transform.position));
                RecordDeviation(deviations, error <= previousError + 0.001, "Held pose drift");
                previousError = error;
            }
            while (Time.realtimeSinceStartupAsDouble < deadline);
            RecordDeviation(deviations, previousError <= initialError * 0.65 + 0.001, "Held pose convergence");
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

            if (!origin.PositionTime.HasValue || !bird.PositionTime.HasValue || !origin.HasVelocity || !bird.HasVelocity)
            {
                throw new System.TimeoutException("The origin and bird observations did not include timed motion data.");
            }
        }

        private static void RecordDeviation(List<string> deviations, bool matched, string context)
        {
            if (!matched)
            {
                deviations.Add(context);
            }
        }
    }
}
