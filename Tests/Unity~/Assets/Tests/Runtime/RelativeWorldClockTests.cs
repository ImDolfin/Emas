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
        /// <summary>
        /// Automatic SDK timestamps follow real elapsed time across a stalled frame, so changing the extrapolation cap does not
        /// introduce a large reference offset.
        /// </summary>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator RelativeWorld_AutomaticClockTracksRealtimeAcrossAStalledFrame()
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

                // Act. Stall Unity, then wait for a fresh SDK sample.
                System.Threading.Thread.Sleep(120);
                yield return null;
                yield return WaitForSampleAfter(spatial, beforeSample);
                double elapsed = Time.realtimeSinceStartupAsDouble - beforeStall;
                double sourceElapsed = spatial.PositionTime.Value.ElapsedSince(beforeSample);

                // Assert
                Assert.That(sourceElapsed, Is.EqualTo(elapsed).Within(0.04),
                    "A clamped Unity frame duration must not leave fresh source packets permanently behind the extrapolation "
                    + "clock.");

                // Act and assert. Raise the prediction limit and check that fresh samples do not gain extra lead.
                extrapolation.MaximumExtrapolation = 0.5f;
                Timestamp beforeCapChange = spatial.PositionTime.Value;
                yield return WaitForSampleAfter(spatial, beforeCapChange);
                Assert.That(Double3.Distance(FrameContext(realm).Source.Position, spatial.Position), Is.LessThan(5),
                    "Fresh 100 m/s observations must not jump toward a larger cap when changing it from 0.15 s to 0.5 s.");
                AssertOriginPose(origin);

                // Act and assert. Pause scaled time and check that SDK sample time still advances.
                Time.timeScale = 0f;
                Timestamp beforeScaledPause = spatial.PositionTime.Value;
                double scaledPauseStarted = Time.realtimeSinceStartupAsDouble;
                yield return WaitForSampleAfter(spatial, beforeScaledPause);
                double scaledPauseElapsed = Time.realtimeSinceStartupAsDouble - scaledPauseStarted;
                Assert.That(spatial.PositionTime.Value.ElapsedSince(beforeScaledPause), Is.GreaterThan(0));
                Assert.That(spatial.PositionTime.Value.ElapsedSince(beforeScaledPause),
                    Is.EqualTo(scaledPauseElapsed).Within(0.04),
                    "The independent SDK clock continues when scaled scene time is paused.");

                // Act and assert. Switch to manual mode and check that samples stay held.
                source.AutomaticAdvance = false;
                realm.Update();
                yield return WaitForStableSample(spatial);
                Timestamp heldSample = spatial.PositionTime.Value;
                Double3 heldPosition = spatial.Position;
                yield return null;
                yield return null;
                Assert.That(spatial.PositionTime.Value, Is.EqualTo(heldSample), "Manual mode holds the last SDK observation.");

                // Act and assert. Advance the source by one second in manual mode.
                source.Advance(1.0);
                realm.Update();
                yield return WaitForSampleAfter(spatial, heldSample);
                Assert.That(Double3.Distance(spatial.Position, heldPosition), Is.EqualTo(100).Within(0.001));
                Double3 manuallyAdvancedPosition = spatial.Position;

                // Act and assert. Resume automatic mode and check that it continues from the manual pose.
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
    }
}
