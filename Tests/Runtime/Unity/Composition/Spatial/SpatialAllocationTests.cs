using System;
using NUnit.Framework;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Tests
{
    /// <summary>Protects warmed Player allocation behavior for bound geographic motion presentation.</summary>
    [UnityPlatform(exclude = new[] { RuntimePlatform.WindowsEditor, RuntimePlatform.OSXEditor, RuntimePlatform.LinuxEditor })]
    public sealed class SpatialAllocationTests
    {
        [RequireComponent(typeof(Spatial))]
        private sealed class Root : Ghost
        {
        }

        private sealed class Source : PresenceDetector
        {
            /// <summary>Publishes a root whose input traits are supplied by the registered initializer.</summary>
            /// <param name="id">The application identity.</param>
            /// <returns>The tracked root.</returns>
            internal Ghost Arrive(string id)
            {
                return GetOrCreate<Root>(id, EntityKind);
            }
        }

        private sealed class Clock : ITimeSource
        {
            /// <summary>Gets or sets the deterministic monotonic test time in seconds.</summary>
            public double ElapsedTime { get; set; } = 100;

            /// <summary>Gets UTC in the same simulated clock domain.</summary>
            public Timestamp UtcTime => Timestamp.FromSeconds(1800000000 + ElapsedTime);
        }

        private static readonly Kind EntityKind = new Kind("allocation.motion");

        /// <summary>
        /// Fresh and held bound observations retain zero warmed allocations with smoothing and active prediction.
        /// </summary>
        [Test]
        public void GeographicMotion_ReusesStorageForFreshAndHeldObservations()
        {
            // Arrange. Check that the allocation recorder can distinguish an allocation from an empty call.
            long emptyAllocations = CountAllocations(() => { });
            byte[] probe = null;
            long probeAllocations = CountAllocations(() => probe = new byte[4096]);
            GC.KeepAlive(probe);

            Clock clock = new Clock();
            Timestamp stamp = Timestamp.FromSeconds(1000);
            using (Realm realm = new Realm(clock))
            {
                realm.RegisterPresenceInitializer<Root>(EntityKind, (presence, root) =>
                {
                    int index = int.Parse(presence.Key.EntityId);
                    GeoPosition origin = new GeoPosition(52 + index * 0.0001, 13, 1000);
                    Spatial spatial = root.GetRequired<Spatial>();
                    Extrapolation prediction = root.gameObject.AddComponent<Extrapolation>();
                    prediction.MaximumExtrapolation = 0.5f;
                    Smoothing smoothing = root.gameObject.AddComponent<Smoothing>();
                    smoothing.PositionHalfLife = 0.08f;
                    smoothing.RotationHalfLife = 0.04f;
                    Action[] channels =
                    {
                        () => spatial.SetGeographicPosition(origin, stamp),
                        () => spatial.SetGeographicRotation(20, 5, clock.ElapsedTime * 20, stamp),
                        () => spatial.SetGeographicVelocity(new Double3(100, 0, 0), origin, stamp),
                        () => spatial.SetGeographicAcceleration(new Double3(0.1, 0, 0), origin, stamp),
                        () => spatial.SetGeographicAngularVelocity(new Double3(0, 0, 0.35), origin, stamp)
                    };
                    foreach (Action channel in channels)
                    {
                        PipelineActionTrait reader = root.gameObject.AddComponent<PipelineActionTrait>();
                        reader.Applying = channel;
                        reader.Bind(() => 0);
                    }
                });
                Source source = new Source();
                realm.GetOrCreateAnchor("motion", source);
                realm.ReferenceFrame = new ReferenceFrame
                {
                    Space = ReferenceSpace.Geographic,
                    Source = SpatialSetup.Source(realm, new Key("motion", EntityKind, "0"))
                };
                SpatialSetup.For(realm).Timing.ClockMode = TimestampClock.Simulation;
                SpatialSetup.For(realm).Timing.ClockReference = realm.ReferenceFrame.Source;
                SpatialSetup.For(realm).Timing.PredictionTime = 0.1f;
                for (int index = 0; index < 8; index++)
                {
                    source.Arrive(index.ToString());
                }

                Action fresh = () =>
                {
                    clock.ElapsedTime += 1d / 90d;
                    stamp = Timestamp.FromSeconds(900d + clock.ElapsedTime);
                    realm.Update();
                };
                Action held = () =>
                {
                    clock.ElapsedTime += 1d / 90d;
                    realm.Update();
                };

                // Arrange. Warm both update paths before measuring.
                for (int index = 0; index < 160; index++)
                {
                    fresh();
                }

                // Act. Measure both warmed paths repeatedly.
                long[] freshAllocations = new long[8];
                long[] heldAllocations = new long[8];
                for (int index = 0; index < freshAllocations.Length; index++)
                {
                    freshAllocations[index] = CountAllocations(fresh);
                    heldAllocations[index] = CountAllocations(held);
                }

                // Assert
                Assert.That(emptyAllocations, Is.Zero);
                Assert.That(probeAllocations, Is.GreaterThan(0));
                Assert.That(freshAllocations, Is.All.Zero);
                Assert.That(heldAllocations, Is.All.Zero);
                Assert.That(realm.Query().Count, Is.EqualTo(8));
                Assert.That(source.LastError, Is.Null);
            }
        }

        private static long CountAllocations(Action operation)
        {
            using (ProfilerRecorder recorder = ProfilerRecorder.StartNew(ProfilerCategory.Internal, "GC.Alloc", 1,
                ProfilerRecorderOptions.SumAllSamplesInFrame | ProfilerRecorderOptions.CollectOnlyOnCurrentThread))
            {
                operation();
                recorder.Stop();
                if (!recorder.Valid)
                {
                    throw new InvalidOperationException("This contract requires the GC.Alloc profiler counter.");
                }

                return recorder.Count == 0 ? 0 : recorder.GetSample(0).Count;
            }
        }
    }
}
