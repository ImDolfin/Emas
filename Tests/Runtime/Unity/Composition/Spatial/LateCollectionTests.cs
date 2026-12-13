using System;
using System.Collections;
using System.Diagnostics;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityEngine.PlayerLoop;
using UnityEngine.TestTools;

namespace Emas.Tests
{
    /// <summary>Verifies completed spatial work is collected after the realm's Ghost phase.</summary>
    public sealed class LateCollectionTests
    {
        private sealed class Detector : PresenceDetector
        {
            /// <summary>Counts source updates performed by Realm.Update.</summary>
            internal int UpdateCount;

            /// <summary>Publishes the test entity through the normal tracking contract.</summary>
            /// <param name="id">The entity identity.</param>
            /// <returns>The published pipeline Ghost.</returns>
            internal PipelineGhost Publish(string id)
            {
                return GetOrCreate<PipelineGhost>(id, TestKind);
            }

            /// <summary>Counts normal source lifecycle updates.</summary>
            protected override void OnUpdate()
            {
                UpdateCount++;
            }
        }

        private sealed class SimulatedTimeSource : ITimeSource
        {
            /// <summary>Stores elapsed test time in seconds.</summary>
            internal double Seconds;

            /// <summary>Gets elapsed monotonic time.</summary>
            /// <value>The manually advanced test time.</value>
            public double ElapsedTime => Seconds;

            /// <summary>Gets UTC time paired with the simulated clock.</summary>
            /// <value>A stable epoch advanced with elapsed seconds.</value>
            public Timestamp UtcTime => Timestamp.FromSeconds(1800000000 + Seconds);
        }

        private sealed class FrameDriver : MonoBehaviour
        {
            /// <summary>Stores the manually advanced Realm and source clock.</summary>
            internal Realm Realm;
            /// <summary>Stores the clock advanced before each input cycle.</summary>
            internal SimulatedTimeSource Time;
            /// <summary>Stores the tracked root observed at both presentation phases.</summary>
            internal PipelineGhost Target;
            /// <summary>Stores prediction settings replaced after capture, or null for unchanged settings.</summary>
            internal Extrapolation ChangedPrediction;
            /// <summary>Counts explicitly requested input cycles.</summary>
            internal int UpdateCount;
            /// <summary>Counts completed late observations.</summary>
            internal int LateCount;
            /// <summary>Counts late observations with output from the current input cycle.</summary>
            internal int FreshCount;
            /// <summary>Counts poses changed between the Ghost phase and LateUpdate.</summary>
            internal int LateWriteCount;

            /// <summary>Stores the entity pose after the ordinary Ghost update hook.</summary>
            internal Vector3 PoseAfterUpdate;

            /// <summary>Stores the pose after the PreLateUpdate collection barrier.</summary>
            internal Vector3 PoseAfterLateUpdate;

            /// <summary>Stores the last spatial tick observed after LateUpdate collection.</summary>
            internal double TickElapsedTime;

            /// <summary>Advances the Realm once, then leaves a short worker window.</summary>
            private void Update()
            {
                Time.Seconds += 1d / 60d;
                Realm.Update();
                UpdateCount++;
                PoseAfterUpdate = Target.transform.position;
                if (ChangedPrediction != null)
                {
                    ChangedPrediction.MaximumExtrapolation = UpdateCount % 2 == 0 ? 0.1f : 0.2f;
                }

                Stopwatch timer = Stopwatch.StartNew();
                while (timer.ElapsedMilliseconds < 3)
                {
                }
            }

            /// <summary>Samples the pose and tick after the late collection barrier.</summary>
            internal void ObserveLateCollection()
            {
                if (UpdateCount == 0)
                {
                    return;
                }
                PoseAfterLateUpdate = Target.transform.position;
                TickElapsedTime = SpatialSetup.For(Realm).Tick.ElapsedTime;
                LateCount++;
                if (Math.Abs(TickElapsedTime - Time.Seconds) < 0.000001)
                {
                    FreshCount++;
                }
                if (PoseAfterLateUpdate != PoseAfterUpdate)
                {
                    LateWriteCount++;
                }
            }

        }

        private static readonly Kind TestKind = new Kind("tests.spatial.late-collection");
        private static readonly string[] CollectionChecks =
        {
            "TraitReadOnce", "GhostUpdatedOnce", "DetectorUpdatedOnce", "FreshOutput", "LatePoseWrite"
        };

        private static PlayerLoopSystem _originalPlayerLoop;
        private static FrameDriver _activeDriver;

        /// <summary>Completed spatial work is collected after Ghost hooks without repeating work.</summary>
        /// <param name="check">The collection property to verify.</param>
        /// <returns>The Unity frame observations.</returns>
        [UnityTest]
        public IEnumerator LateCollection_CollectsCompletedSpatialWork([ValueSource(nameof(CollectionChecks))] string check)
        {
            return ObserveLateCollection(false, check);
        }

        /// <summary>Changing prediction settings after input capture prevents an obsolete late pose write.</summary>
        /// <returns>The Unity frame observations.</returns>
        [UnityTest]
        public IEnumerator LateCollection_RejectsReplacedPredictionSettings()
        {
            // Change prediction settings during the frame and check that the old pose is discarded.
            return ObserveLateCollection(true, "RejectObsoletePose");
        }

        private IEnumerator ObserveLateCollection(bool replaceSettings, string check)
        {
            // Arrange
            SimulatedTimeSource time = new SimulatedTimeSource();
            Realm realm = new Realm(time);
            GameObject driverObject = null;
            _originalPlayerLoop = PlayerLoop.GetCurrentPlayerLoop();

            try
            {
                PlayerLoopSystem playerLoop = _originalPlayerLoop;
                if (!AppendLateObserver(ref playerLoop))
                {
                    throw new InvalidOperationException("The Unity player loop has no late collection phase.");
                }
                PlayerLoop.SetPlayerLoop(playerLoop);

                Detector detector = new Detector();
                realm.GetOrCreateAnchor("sdk", detector);
                int reads = 0;
                PipelineGhost ghost = detector.Publish("moving");
                ghost.GetComponent<Spatial>().SetCartesianPosition(default(Double3));
                Extrapolation prediction = replaceSettings ? ghost.gameObject.AddComponent<Extrapolation>() : null;
                for (int frame = 0; frame < 60 && !ghost.IsAvailable; frame++)
                {
                    yield return new WaitForSecondsRealtime(0.005f);
                    time.Seconds += 1d / 60d;
                    realm.Update();
                }

                Spatial diagnostic = ghost.GetComponent<Spatial>();
                SpatialTick tick = SpatialSetup.For(realm).Tick;
                if (!ghost.IsAvailable || ghost.UpdateCount == 0)
                {
                    throw new InvalidOperationException(
                        $"Warmup tick {tick.Number} at {tick.ElapsedTime:F3}. HasPosition {diagnostic.HasPosition}. "
                        + $"Ghost updates {ghost.UpdateCount}. Detector updates {detector.UpdateCount}. "
                        + $"Error {ghost.LastError}.");
                }
                ghost.GetComponent<PipelinePositionTrait>().Bind(() =>
                {
                    reads++;
                    return new Double3(reads, 0, 0);
                });
                int baselineReads = reads;
                int baselineGhostUpdates = ghost.UpdateCount;
                int baselineDetectorUpdates = detector.UpdateCount;
                driverObject = new GameObject("Late collection frame driver");
                FrameDriver driver = driverObject.AddComponent<FrameDriver>();
                driver.Realm = realm;
                driver.Time = time;
                driver.Target = ghost;
                driver.ChangedPrediction = prediction;
                _activeDriver = driver;

                // Act. Track whether late collection repeats any work within a frame.
                int mismatchedReads = 0;
                int mismatchedGhostUpdates = 0;
                int mismatchedDetectorUpdates = 0;
                for (int frame = 0; frame < 120 && driver.LateCount < 60; frame++)
                {
                    yield return null;
                    mismatchedReads += reads == baselineReads + driver.UpdateCount ? 0 : 1;
                    mismatchedGhostUpdates += ghost.UpdateCount == baselineGhostUpdates + driver.UpdateCount ? 0 : 1;
                    mismatchedDetectorUpdates += detector.UpdateCount == baselineDetectorUpdates + driver.UpdateCount ? 0 : 1;
                }
                driver.enabled = false;

                if (driver.LateCount < 60)
                {
                    throw new InvalidOperationException("The late collection observer did not record 60 frames.");
                }

                // Assert
                switch (check)
                {
                    case "TraitReadOnce":
                        Assert.That(mismatchedReads, Is.Zero);
                        break;
                    case "GhostUpdatedOnce":
                        Assert.That(mismatchedGhostUpdates, Is.Zero);
                        break;
                    case "DetectorUpdatedOnce":
                        Assert.That(mismatchedDetectorUpdates, Is.Zero);
                        break;
                    case "FreshOutput":
                        Assert.That(driver.FreshCount, Is.GreaterThan(0));
                        break;
                    case "LatePoseWrite":
                        Assert.That(driver.LateWriteCount, Is.GreaterThan(0));
                        break;
                    case "RejectObsoletePose":
                        Assert.That(driver.LateWriteCount, Is.Zero);
                        break;
                    default:
                        throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
                }
            }
            finally
            {
                _activeDriver = null;
                PlayerLoop.SetPlayerLoop(_originalPlayerLoop);
                realm.Dispose();
                if (driverObject != null)
                {
                    UnityEngine.Object.Destroy(driverObject);
                }
            }
        }

        private static bool AppendLateObserver(ref PlayerLoopSystem system)
        {
            if (system.type == typeof(PreLateUpdate))
            {
                PlayerLoopSystem[] children = system.subSystemList ?? new PlayerLoopSystem[0];
                Array.Resize(ref children, children.Length + 1);
                children[children.Length - 1] = new PlayerLoopSystem
                {
                    type = typeof(LateCollectionTests),
                    updateDelegate = ObserveLateCollection
                };
                system.subSystemList = children;
                return true;
            }

            PlayerLoopSystem[] systems = system.subSystemList;
            if (systems == null)
            {
                return false;
            }

            for (int index = 0; index < systems.Length; index++)
            {
                PlayerLoopSystem child = systems[index];
                if (!AppendLateObserver(ref child))
                {
                    continue;
                }

                systems[index] = child;
                system.subSystemList = systems;
                return true;
            }

            return false;
        }

        private static void ObserveLateCollection()
        {
            if (_activeDriver != null)
            {
                _activeDriver.ObserveLateCollection();
            }
        }
    }
}
