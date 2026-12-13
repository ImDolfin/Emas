using System;
using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Tests
{
    /// <summary>Checks live strategy and prediction settings changes on an existing Ghost.</summary>
    public sealed class ExtrapolationSettingsTests : SpatialTestFixture
    {
        /// <summary>
        /// Consumers can switch built-in and application strategies on held observations without replacing traits or losing
        /// motion; immediate, buffered and untimed presentation converge through live transitions.
        /// </summary>
        /// <returns>An iterator that lets extrapolation caps and live-setting transitions complete.</returns>
        [UnityTest]
        public IEnumerator ExtrapolationStrategies_SwitchAtRuntimeWithoutLosingObservations()
        {
            // Arrange. Keep input poses and motion fixed. Change only the strategy and its settings-change blend.
            for (int mode = 0; mode < 3; mode++)
            {
                SpatialSetup.For(_realm).Timing.Playback = new SynchronousPlayback(mode == 1 ? 0.1f : 0);
                TestGhost ghost = _source.Publish("strategies-" + mode);
                Spatial spatial = ghost.gameObject.AddComponent<Spatial>();
                Extrapolation extrapolation = ghost.gameObject.AddComponent<Extrapolation>();
                Smoothing smoothing = ghost.gameObject.AddComponent<Smoothing>();
                smoothing.PositionHalfLife = 0.02f;
                smoothing.RotationHalfLife = 0.02f;
                extrapolation.MaximumExtrapolation = 0.1f;
                Timestamp? time = mode == 2 ? (Timestamp?)null : new Timestamp(1000, 0);
                spatial.SetCartesianPosition(default(Double3), time);
                spatial.SetSourceRotation(Quaternion.identity, time);
                extrapolation.GetComponent<Spatial>().SetCartesianVelocity(new Double3(8, 0, 0), time);
                extrapolation.GetComponent<Spatial>().SetCartesianAcceleration(new Double3(4, 0, 0), time);
                extrapolation.GetComponent<Spatial>()
                    .SetBodyAngularVelocity(new Double3(0, Math.PI / 2, 0), CoordinateSystem.Unity, time);
                TestGhost witness = _source.Publish("strategy-clock-" + mode);
                witness.gameObject.AddComponent<Spatial>()
                    .SetCartesianPosition(default(Double3), new Timestamp(1002 + mode, 0));

                // Act
                _realm.Update();
                yield return AdvanceSmoothing(0.4d);

                // Assert
                Assert.That(extrapolation.Strategy, Is.TypeOf<ConstantAccelerationExtrapolation>());
                AssertPosition(ghost.transform.position, new Vector3(0.82f, 0, 0), 0.005f);
                AssertRotation(ghost.transform.rotation, Quaternion.Euler(0, 9, 0));

                IExtrapolationStrategy[] strategies =
                {
                    new ConstantVelocityExtrapolation(),
                    new SingerExtrapolation { ManeuverTimeConstant = 0.05f },
                    new HalfSpeedExtrapolation(),
                    new NoExtrapolation(), new ConstantAccelerationExtrapolation()
                };
                float[] distances = { 0.8f, 0.8113534f, 0.4f, 0, 0.82f };
                float[] angles = { 9, 9, 4.5f, 0, 9 };

                // Act and assert. Switch strategies while the pose and motion remain fixed.
                for (int index = 0; index < strategies.Length; index++)
                {
                    Vector3 before = ghost.transform.position;
                    extrapolation.Strategy = strategies[index];
                    _realm.Update();
                    AssertPosition(ghost.transform.position, before, 0.005f);
                    Assert.That(extrapolation.Strategy, Is.SameAs(strategies[index]));
                    yield return AdvanceSmoothing(0.4d);
                    AssertPosition(ghost.transform.position, new Vector3(distances[index], 0, 0), 0.005f);
                    AssertRotation(ghost.transform.rotation, Quaternion.Euler(0, angles[index], 0));
                    Assert.That(spatial.Position, Is.EqualTo(default(Double3)));
                    Assert.That(spatial.PositionTime, Is.EqualTo(time));
                    Assert.That(extrapolation.GetComponent<Spatial>().Velocity, Is.EqualTo(new Double3(8, 0, 0)));
                    Assert.That(extrapolation.GetComponent<Spatial>().Acceleration, Is.EqualTo(new Double3(4, 0, 0)));
                }

                // Act and assert. Reject a null replacement.
                Assert.Throws<ArgumentNullException>(() => extrapolation.Strategy = null);
                Assert.That(extrapolation.Strategy, Is.TypeOf<ConstantAccelerationExtrapolation>());
            }
        }

        /// <summary>
        /// Enabled extrapolation clamps small and saved zero limits to 7 ms for both pose channels, while disabling retains
        /// motion data without predicting.
        /// </summary>
        [Test]
        public void Extrapolation_MinimumLimitPredictsUntilTheTraitIsDisabled()
        {
            // Arrange
            TestGhost ghost = _source.Publish("minimum prediction");
            Spatial spatial = ghost.gameObject.AddComponent<Spatial>();
            Extrapolation motion = ghost.gameObject.AddComponent<Extrapolation>();
            Timestamp sample = new Timestamp(1000, 0);
            spatial.SetCartesianPosition(default(Double3), sample);
            spatial.SetSourceRotation(Quaternion.identity, sample);
            motion.GetComponent<Spatial>().SetCartesianVelocity(new Double3(100, 0, 0), sample);
            motion.GetComponent<Spatial>().SetBodyAngularVelocity(new Double3(0, 1, 0), CoordinateSystem.Unity, sample);
            TestGhost clock = _source.Publish("minimum prediction clock");
            clock.gameObject.AddComponent<Spatial>().SetCartesianPosition(default(Double3), new Timestamp(1001, 0));

            // Act and assert. Known sample age exceeds every requested cap. Each fresh presentation
            // must therefore use exactly the minimum limit for position and attitude.
            foreach (float limit in new[] { 0f, 0.001f, 0.007f })
            {
                motion.MaximumExtrapolation = limit;
                Assert.That(motion.MaximumExtrapolation, Is.EqualTo(0.007f));
                spatial.ResetPresentation();
                _realm.Update();
                AssertPosition(ghost.transform.position, new Vector3(0.7f, 0, 0), 0.001f);
                AssertRotation(ghost.transform.rotation, Quaternion.AngleAxis(0.007f * Mathf.Rad2Deg, Vector3.up));
            }

            // Act. Runtime deserialization can bypass the setter and editor validation.
            JsonUtility.FromJsonOverwrite("{\"_maximumExtrapolation\":0}", motion);

            // Assert
            Assert.That(motion.MaximumExtrapolation, Is.EqualTo(0.007f));

            // Act and assert. Reject invalid values passed through the setter.
            Assert.Throws<ArgumentOutOfRangeException>(() => motion.MaximumExtrapolation = -1);
            Assert.Throws<ArgumentOutOfRangeException>(() => motion.MaximumExtrapolation = float.NaN);
            Assert.Throws<ArgumentOutOfRangeException>(() => motion.MaximumExtrapolation = float.PositiveInfinity);
            spatial.ResetPresentation();
            _realm.Update();
            AssertPosition(ghost.transform.position, new Vector3(0.7f, 0, 0), 0.001f);

            // Act. Disable prediction.
            motion.enabled = false;
            spatial.ResetPresentation();
            _realm.Update();

            // Assert
            AssertPosition(ghost.transform.position, Vector3.zero);
            AssertRotation(ghost.transform.rotation, Quaternion.identity);
            Assert.That(motion.GetComponent<Spatial>().HasVelocity
                && motion.GetComponent<Spatial>().HasAngularVelocity, Is.True);

            // Act. Restore prediction for the same observation.
            motion.enabled = true;
            spatial.ResetPresentation();
            _realm.Update();

            // Assert
            AssertPosition(ghost.transform.position, new Vector3(0.7f, 0, 0), 0.001f);
        }

        /// <summary>
        /// Extrapolation and shared-delay tuning preserve the displayed pose, settle to the new timeline and keep a moving
        /// stream advancing through repeated edits without changing raw observations.
        /// </summary>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator TimestampedExtrapolation_LiveTuningRemainsContinuousWithoutSmoothing()
        {
            // Arrange
            const double origin = 1e9;
            _realm.ReferenceFrame = new ReferenceFrame { Position = new Double3(origin, 0, 0) };
            TestGhost ghost = _source.Publish("tuned");
            Spatial spatial = ghost.gameObject.AddComponent<Spatial>();
            Extrapolation extrapolation = ghost.gameObject.AddComponent<Extrapolation>();
            extrapolation.MaximumExtrapolation = 0.15f;
            Timestamp observationTime = new Timestamp(1000, 0);
            Double3 observation = new Double3(origin, 0, 0);
            spatial.SetCartesianPosition(observation, observationTime);
            extrapolation.GetComponent<Spatial>().SetCartesianVelocity(new Double3(100, 0, 0), observationTime);
            TestGhost clock = _source.Publish("current-clock");
            Spatial clockSpatial = clock.gameObject.AddComponent<Spatial>();
            clockSpatial.SetCartesianPosition(observation, new Timestamp(1001, 0));

            // Act
            _realm.Update();

            // Assert
            Assert.That(ghost.GetComponent<Smoothing>(), Is.Null);
            AssertPosition(ghost.transform.position, new Vector3(15, 0, 0), 0.001f);

            void ChangeAndAssertContinuity(Action change)
            {
                float before = ghost.transform.position.x;
                change();
                _realm.Update();
                Assert.That(ghost.transform.position.x, Is.EqualTo(before).Within(0.05),
                    "Changing treatment of the same observation must not introduce a position jump.");
            }

            // Act and assert. Edit prediction limits, then disable and restore the trait.
            ChangeAndAssertContinuity(() => extrapolation.MaximumExtrapolation = 0.03f);
            yield return AdvanceSmoothing(0.3);
            AssertPosition(ghost.transform.position, new Vector3(3, 0, 0), 0.001f);
            ChangeAndAssertContinuity(() => extrapolation.MaximumExtrapolation = 0);
            yield return AdvanceSmoothing(0.3);
            AssertPosition(ghost.transform.position, new Vector3(0.7f, 0, 0), 0.001f);

            ChangeAndAssertContinuity(() => extrapolation.MaximumExtrapolation = 0.15f);
            yield return AdvanceSmoothing(0.08);
            Assert.That(ghost.transform.position.x, Is.GreaterThan(0).And.LessThan(15));
            ChangeAndAssertContinuity(() => extrapolation.MaximumExtrapolation = 0.03f);
            yield return AdvanceSmoothing(0.04);
            ChangeAndAssertContinuity(() => extrapolation.MaximumExtrapolation = 0.09f);
            yield return AdvanceSmoothing(0.3);
            AssertPosition(ghost.transform.position, new Vector3(9, 0, 0), 0.001f);
            ChangeAndAssertContinuity(() => extrapolation.enabled = false);
            yield return AdvanceSmoothing(0.3);
            AssertPosition(ghost.transform.position, Vector3.zero);
            ChangeAndAssertContinuity(() => extrapolation.enabled = true);
            yield return AdvanceSmoothing(0.3);
            AssertPosition(ghost.transform.position, new Vector3(9, 0, 0), 0.001f);
            Assert.That(spatial.Position, Is.EqualTo(observation));
            Assert.That(spatial.PositionTime, Is.EqualTo(observationTime));
            Assert.That(extrapolation.GetComponent<Spatial>().Velocity, Is.EqualTo(new Double3(100, 0, 0)));

            // Arrange. Seed a buffered stream for the live edits.
            SpatialSetup.For(_realm).ResetTime();
            void PublishMovingObservation(double seconds)
            {
                Timestamp sampleTime = Timestamp.FromSeconds(1002 + seconds);
                spatial.SetCartesianPosition(new Double3(origin + 100 * seconds, 0, 0), sampleTime);
                extrapolation.GetComponent<Spatial>().SetCartesianVelocity(new Double3(100, 0, 0), sampleTime);
                // A second source observation establishes that this entity's packets are 200 ms old.
                clockSpatial.SetCartesianPosition(observation, Timestamp.FromSeconds(1002.2 + seconds));
            }

            PublishMovingObservation(0);
            _realm.Update();
            double started = Time.realtimeSinceStartupAsDouble;
            float initialPresentation = ghost.transform.position.x;
            double elapsed;
            float[] horizons = { 0.03f, 0.15f, 0.06f };
            int edit = 0;

            // Act. Change the prediction settings while packets arrive.
            do
            {
                yield return null;
                elapsed = Time.realtimeSinceStartupAsDouble - started;
                PublishMovingObservation(elapsed);
                _realm.Update();
                float horizon = horizons[edit % horizons.Length];
                ChangeAndAssertContinuity(() => extrapolation.MaximumExtrapolation = horizon);
                edit++;
            }
            while (elapsed < 0.35);

            // Assert
            Assert.That(ghost.transform.position.x - initialPresentation,
                Is.InRange(100 * elapsed - 16, 100 * elapsed + 16),
                "Repeated slider edits must not freeze motion or accumulate error beyond the bounded extrapolation range.");

            // Act. Tighten the prediction cap during buffered playback.
            Double3 lastObservation = spatial.Position;
            Timestamp? lastObservationTime = spatial.PositionTime;
            ChangeAndAssertContinuity(() => extrapolation.MaximumExtrapolation = 0.03f);
            yield return AdvanceSmoothing(0.3);

            // Assert
            Assert.That(ghost.transform.position.x, Is.EqualTo(lastObservation.X - origin + 3).Within(0.001),
                "The transition fully settles to the new estimate without a residual tuning offset.");
            Assert.That(spatial.Position, Is.EqualTo(lastObservation));
            Assert.That(spatial.PositionTime, Is.EqualTo(lastObservationTime));

            // Act. Set a known playback pose so this check does not depend on how much older motion is still stored.
            spatial.ResetPresentation();
            _realm.Update();

            // Assert
            Assert.That(ghost.transform.position.x, Is.EqualTo(lastObservation.X - origin + 3).Within(0.001));

            // Act and assert. Apply a longer delay and then restore immediate playback.
            ChangeAndAssertContinuity(() => SpatialSetup.For(_realm).Timing.Playback = new SynchronousPlayback(2));
            yield return AdvanceSmoothing(0.3);
            Assert.That(ghost.transform.position.x, Is.EqualTo(lastObservation.X - origin).Within(0.001));
            ChangeAndAssertContinuity(() => SpatialSetup.For(_realm).Timing.Playback = new SynchronousPlayback(0));
            yield return AdvanceSmoothing(0.3);
            Assert.That(ghost.transform.position.x, Is.EqualTo(lastObservation.X - origin + 3).Within(0.001));
            Assert.That(spatial.Position, Is.EqualTo(lastObservation));
            Assert.That(spatial.PositionTime, Is.EqualTo(lastObservationTime));
        }
    }
}
