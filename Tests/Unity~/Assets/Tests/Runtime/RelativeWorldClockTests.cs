using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Tests.Samples
{
    /// <summary>
    /// Verifies that automatic SDK time follows real time in the sample scene.
    /// </summary>
    public sealed class RelativeWorldClockTests : RelativeWorldTestFixture
    {
        private static readonly string[] AutomaticClockTracksRealtimeAcrossAStalledFrameChecks =
        {
            "StartsAutomatically",
            "RealtimeThroughStall",
            "PredictionCapTransition",
            "RealtimeWhileScaledTimePaused",
            "ManualModeHoldsSample",
            "ManualAdvanceMovesOrigin",
            "AutomaticResumeKeepsPosition",
            "ClockChangesRebaseProjection"
        };

        /// <summary>
        /// Automatic SDK timestamps follow real elapsed time across a stalled frame, so changing the extrapolation cap does not
        /// introduce a large reference offset.
        /// </summary>
        /// <param name="check">The observed result to verify.</param>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator RelativeWorld_AutomaticClockTracksRealtimeAcrossAStalledFrame(
            [ValueSource(nameof(AutomaticClockTracksRealtimeAcrossAStalledFrameChecks))] string check)
        {
            // Arrange
            float maximumDeltaTime = Time.maximumDeltaTime;
            try
            {
                Time.timeScale = 1f;
                yield return Load(true, true);
                Realm realm = Find<RealmSetup>().Realm;
                SpatialSetup.For(realm).Timing.Playback = null;
                Emas.RelativeWorld.GeoSource source = Find<Emas.RelativeWorld.GeoSource>();
                bool startedAutomatic = source.AutomaticAdvance;

                if (check == "StartsAutomatically")
                {
                    Assert.That(startedAutomatic, Is.True);
                    yield break;
                }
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

                // Act. Stall Unity, pause scaled time and switch the SDK clock between automatic and manual modes.
                System.Threading.Thread.Sleep(120);
                yield return null;
                yield return WaitForSampleAfter(spatial, beforeSample);
                double elapsed = Time.realtimeSinceStartupAsDouble - beforeStall;
                double sourceElapsed = spatial.PositionTime.Value.ElapsedSince(beforeSample);

                if (check == "RealtimeThroughStall")
                {
                    Assert.That(sourceElapsed, Is.EqualTo(elapsed).Within(0.04));
                    yield break;
                }

                extrapolation.MaximumExtrapolation = 0.5f;
                Timestamp beforeCapChange = spatial.PositionTime.Value;
                yield return WaitForSampleAfter(spatial, beforeCapChange);
                double capChangeLead = Double3.Distance(FrameContext(realm).Source.Position, spatial.Position);

                if (check == "PredictionCapTransition")
                {
                    Assert.That(capChangeLead, Is.LessThan(5));
                    yield break;
                }

                Time.timeScale = 0f;
                Timestamp beforeScaledPause = spatial.PositionTime.Value;
                double scaledPauseStarted = Time.realtimeSinceStartupAsDouble;
                yield return WaitForSampleAfter(spatial, beforeScaledPause);
                double scaledPauseElapsed = Time.realtimeSinceStartupAsDouble - scaledPauseStarted;
                double elapsedWhilePaused = spatial.PositionTime.Value.ElapsedSince(beforeScaledPause);

                if (check == "RealtimeWhileScaledTimePaused")
                {
                    Assert.That(elapsedWhilePaused, Is.EqualTo(scaledPauseElapsed).Within(0.04).And.GreaterThan(0));
                    yield break;
                }

                source.AutomaticAdvance = false;
                realm.Update();
                yield return WaitForStableSample(spatial);
                Timestamp heldSample = spatial.PositionTime.Value;
                Double3 heldPosition = spatial.Position;
                yield return null;
                yield return null;
                Timestamp heldAfterFrames = spatial.PositionTime.Value;

                if (check == "ManualModeHoldsSample")
                {
                    Assert.That(heldAfterFrames, Is.EqualTo(heldSample));
                    yield break;
                }

                source.Advance(1.0);
                realm.Update();
                yield return WaitForSampleAfter(spatial, heldSample);
                Double3 manuallyAdvancedPosition = spatial.Position;

                if (check == "ManualAdvanceMovesOrigin")
                {
                    Assert.That(Double3.Distance(manuallyAdvancedPosition, heldPosition), Is.EqualTo(100).Within(0.001));
                    yield break;
                }

                source.AutomaticAdvance = true;
                realm.Update();
                Timestamp manualSample = spatial.PositionTime.Value;
                yield return WaitForSampleAfter(spatial, manualSample);

                // Assert
                switch (check)
                {
                    case "AutomaticResumeKeepsPosition":
                        Assert.That(Double3.Distance(spatial.Position, manuallyAdvancedPosition), Is.LessThan(1),
                            "Resuming automatic mode preserves distance travelled instead of restarting the SDK.");
                        break;
                    case "ClockChangesRebaseProjection":
                        Assert.That(Double3.Distance(FrameContext(realm).Source.Position, spatial.Position), Is.LessThan(5),
                            "Changing clock modes must rebase the Realm projection without a prediction spike.");
                        break;
                    default:
                        throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
                }
            }
            finally
            {
                Time.maximumDeltaTime = maximumDeltaTime;
            }
        }

        private static IEnumerator WaitForSample(Spatial spatial)
        {
            int frame = 0;
            while (!spatial.PositionTime.HasValue && frame < 120)
            {
                frame++;
                yield return null;
            }

            if (!spatial.PositionTime.HasValue)
            {
                throw new System.TimeoutException("The asynchronous spatial result did not arrive within 120 frames.");
            }
        }
    }
}
