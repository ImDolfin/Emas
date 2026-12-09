using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Protects independent local groups, shared playback and frame-registration recovery.</summary>
    public sealed class FrameCompositionTests
    {
        [RequireComponent(typeof(Spatial))]
        private sealed class Root : Ghost
        {
        }

        [RequireComponent(typeof(Spatial))]
        private sealed class PreparedRoot : Ghost
        {
            /// <summary>Supplies an untimed first observation before composition registration.</summary>
            protected override void OnPrepared()
            {
                Spatial spatial = GetComponent<Spatial>();
                spatial.SetCartesianPosition(new Double3(10, 0, 0));
                spatial.SetCartesianVelocity(new Double3(4, 0, 0));
                gameObject.AddComponent<Extrapolation>().MaximumExtrapolation = 1;
            }
        }

        private sealed class Source : PresenceDetector
        {
            /// <summary>Publishes a root with Spatial.</summary>
            internal Ghost Arrive(string id)
            {
                return GetOrCreate<Root>(id, EntityKind);
            }

            /// <summary>Publishes a root that supplies data during preparation.</summary>
            internal Ghost ArrivePrepared(string id)
            {
                return GetOrCreate<PreparedRoot>(id, EntityKind);
            }

            /// <summary>Publishes a root that permits Spatial to be added later.</summary>
            internal Ghost ArriveBare(string id)
            {
                return GetOrCreate<Ghost>(id, new Kind("frame.bare"));
            }

            /// <summary>Removes one current source identity.</summary>
            internal void Leave(string id)
            {
                Disappear(EntityKind, id);
            }
        }

        private sealed class TimeSource : ITimeSource
        {
            /// <summary>Gets or sets the deterministic monotonic test clock.</summary>
            public double ElapsedTime { get; set; } = 100;

            /// <summary>Gets paired UTC without reading Unity time.</summary>
            public Timestamp UtcTime => Timestamp.FromSeconds(1800000000 + ElapsedTime);
        }

        private sealed class CountingPrediction : IExtrapolationStrategy
        {
            /// <summary>Stores the number of complete-pose evaluations.</summary>
            internal int Calls;

            /// <summary>Stores the last supplied position interval.</summary>
            internal double PositionSeconds;

            /// <summary>Stores the last source-space velocity.</summary>
            internal Double3? Velocity;

            /// <summary>Counts one evaluation and applies the supplied source-space velocity.</summary>
            public Prediction Predict(PredictionRequest request)
            {
                Calls++;
                PositionSeconds = request.PositionSeconds;
                Velocity = request.PositionContext.Velocity;
                Double3 velocity = Velocity.GetValueOrDefault();
                return request.CreatePrediction(velocity * request.PositionSeconds, Quaternion.identity, velocity);
            }
        }

        private sealed class FrameSource : ISpatialSource
        {
            /// <summary>Stores an application callback invoked during sampling.</summary>
            internal Action Sampled;

            /// <summary>Copies one independent Cartesian origin.</summary>
            /// <returns>A valid origin with no tracking host.</returns>
            public SpatialSource Observe()
            {
                return new SpatialSource(default(Double3), Quaternion.identity, SpatialInputContext.Identity);
            }

            /// <summary>Allows a graph edit while the runtime is evaluating its captured graph.</summary>
            /// <param name="evaluation">The immutable shared evaluation.</param>
            /// <returns>The same source origin.</returns>
            public SpatialSource Sample(SpatialEvaluation evaluation)
            {
                Sampled?.Invoke();
                return Observe();
            }

            /// <summary>Keeps this stateless source unchanged at reset boundaries.</summary>
            /// <param name="reason">The requested reset.</param>
            public void Reset(SpatialResetReason reason)
            {
            }
        }

        private static readonly Kind EntityKind = new Kind("frame.entity");
        private readonly List<GameObject> _objects = new List<GameObject>();
        private Realm _realm;
        private TimeSource _time;

        /// <summary>Creates a Realm using a deterministic provider.</summary>
        [SetUp]
        public void SetUp()
        {
            _time = new TimeSource();
            _realm = new Realm(_time);
            SpatialSetup.For(_realm).Timing.Playback = new SynchronousPlayback();
        }

        /// <summary>Releases tracking and temporary scene parents.</summary>
        [TearDown]
        public void TearDown()
        {
            _realm.Dispose();
            foreach (GameObject item in _objects)
            {
                UnityEngine.Object.DestroyImmediate(item);
            }
            _objects.Clear();
        }

        /// <summary>Composes independent local groups in doubles and compensates actual scene parents once.</summary>
        [Test]
        public void MixedGroups_CancelSharedOriginAndPreserveIndependentFrames()
        {
            Double3 origin = new Double3(1000000000000, -2000000000000, 3000000000000);
            Quaternion heading = Quaternion.AngleAxis(37, Vector3.up);
            _realm.ReferenceFrame = new ReferenceFrame { Position = origin, Rotation = heading };
            Source first = new Source();
            Source second = new Source();
            Source direct = new Source();
            Anchor a = _realm.GetOrCreateAnchor("a", first);
            Anchor b = _realm.GetOrCreateAnchor("b", second);
            _realm.GetOrCreateAnchor("direct", direct);
            a.ReferenceFrame = new ReferenceFrame { Position = origin, Rotation = heading };
            b.ReferenceFrame = new ReferenceFrame { Position = origin + new Double3(100, 0, 0) };
            GameObject sceneParent = new GameObject("rotated scaled parent");
            _objects.Add(sceneParent);
            sceneParent.transform.SetPositionAndRotation(new Vector3(200, 30, -40), Quaternion.Euler(12, 45, 7));
            sceneParent.transform.localScale = new Vector3(2, 3, 4);
            a.Transform.SetParent(sceneParent.transform, false);

            Ghost localA = first.Arrive("local");
            Ghost localB = second.Arrive("local");
            Ghost shared = direct.Arrive("shared");
            SetPose(localA, new Double3(2.25, 3, 4), Quaternion.AngleAxis(20, Vector3.right));
            SetPose(localB, new Double3(5, 0, 0), Quaternion.identity);
            SetPose(shared, origin + new Double3(7, 0, 0), heading);
            _realm.Update();

            AssertPosition(localA.transform, new Vector3(2.25f, 3, 4), 0.002f);
            AssertRotation(localA.transform, Quaternion.AngleAxis(20, Vector3.right));
            AssertPosition(a.Transform, Vector3.zero, 0.002f);
            AssertPosition(localB.transform, Quaternion.Inverse(heading) * new Vector3(105, 0, 0), 0.002f);
            AssertPosition(shared.transform, Quaternion.Inverse(heading) * new Vector3(7, 0, 0), 0.002f);
            AssertRotation(shared.transform, Quaternion.identity);
            Assert.That(localA.transform.parent, Is.SameAs(a.Transform));

            b.ReferenceFrame.Position = origin + new Double3(110, 0, 0);
            _realm.Update();
            AssertPosition(localB.transform, Quaternion.Inverse(heading) * new Vector3(115, 0, 0), 0.002f);
            AssertPosition(localA.transform, new Vector3(2.25f, 3, 4), 0.002f);

            _realm.ReferenceFrame.Position = origin + new Double3(1, 0, 0);
            _realm.Update();
            AssertPosition(localA.transform, new Vector3(2.25f, 3, 4) - Quaternion.Inverse(heading) * Vector3.right, 0.002f);
            Assert.That(localA.GetComponent<Spatial>().Position, Is.EqualTo(new Double3(2.25, 3, 4)));

            // Valid finite input may overflow only after group composition; healthy siblings still complete.
            Double3 extreme = new Double3(1e308, 0, 0);
            _realm.ReferenceFrame = new ReferenceFrame { Position = extreme };
            a.ReferenceFrame.Position = extreme;
            a.ReferenceFrame.Rotation = Quaternion.identity;
            b.ReferenceFrame.Position = extreme;
            SetPose(localA, extreme, Quaternion.identity);
            SetPose(localB, default(Double3), Quaternion.identity);
            SetPose(shared, extreme, Quaternion.identity);
            _realm.Update();
            Assert.That(localA.IsAvailable, Is.True);
            Assert.That(localA.GetComponent<Spatial>().IsInRange, Is.False);
            Assert.That(localB.GetComponent<Spatial>().IsInRange, Is.True);
            AssertPosition(localB.transform, Vector3.zero);
            AssertPosition(shared.transform, Vector3.zero);
        }

        /// <summary>
        /// Runs source-space prediction with no outer manager and uses the injected clock for first and late data.
        /// </summary>
        [Test]
        public void NoOuterFrame_ProcessesLocalAndDirectInputsWithTheSameProvider()
        {
            Source grouped = new Source();
            Source direct = new Source();
            Anchor local = _realm.GetOrCreateAnchor("local", grouped);
            _realm.GetOrCreateAnchor("direct", direct);
            local.ReferenceFrame = new ReferenceFrame { Position = new Double3(50, 0, 0) };
            Ghost a = grouped.Arrive("a");
            Ghost b = direct.ArrivePrepared("b");
            SetPose(a, new Double3(2, 0, 0), Quaternion.identity);
            CountingPrediction strategy = new CountingPrediction();
            b.GetComponent<Extrapolation>().Strategy = strategy;
            b.GetComponent<Spatial>().ResetPresentation();
            _realm.Update();
            strategy.Calls = 0;
            _time.ElapsedTime += 0.25;
            _realm.Update();

            AssertPosition(a.transform, new Vector3(52, 0, 0));
            AssertPosition(b.transform, new Vector3(11, 0, 0), 0.02f);
            Assert.That(strategy.Calls, Is.EqualTo(1));
            Assert.That(strategy.PositionSeconds, Is.EqualTo(0.25).Within(0.005));
            Assert.That(strategy.Velocity, Is.EqualTo(new Double3(4, 0, 0)));

            Ghost lateRoot = grouped.ArriveBare("late");
            Spatial late = lateRoot.gameObject.AddComponent<Spatial>();
            late.SetCartesianPosition(new Double3(3, 0, 0));
            late.SetCartesianVelocity(new Double3(2, 0, 0));
            lateRoot.gameObject.AddComponent<Extrapolation>().MaximumExtrapolation = 1;
            _realm.Update();
            _time.ElapsedTime += 0.25;
            _realm.Update();
            AssertPosition(lateRoot.transform, new Vector3(53.5f, 0, 0), 0.02f);
            SpatialSetup.For(_realm).Timing.PredictionTime = 0.2f;
            _realm.Update();
            Assert.That(strategy.PositionSeconds, Is.EqualTo(0.7).Within(0.005),
                "Untimed observations use receipt age plus shared explicit lead.");
        }

        /// <summary>Buffers reference and population at one target, even when the same source serves three roles.</summary>
        [Test]
        public void BufferedPlayback_SamplesEachSourceOnceAtOneCoherentTarget()
        {
            Source sources = new Source();
            Source grouped = new Source();
            Source direct = new Source();
            _realm.GetOrCreateAnchor("sources", sources);
            Anchor local = _realm.GetOrCreateAnchor("local", grouped);
            _realm.GetOrCreateAnchor("direct", direct);
            ISpatialSource reference = SpatialSetup.Source(_realm, new Key("sources", EntityKind, "reference"));
            ReferenceFrame outer = new ReferenceFrame { Source = reference };
            _realm.ReferenceFrame = outer;
            local.ReferenceFrame = new ReferenceFrame { Source = reference };
            SpatialRuntime runtime = SpatialSetup.For(_realm);
            runtime.Timing.ClockReference = reference;
            runtime.Timing.ClockMode = TimestampClock.Simulation;
            runtime.Timing.Playback = new SynchronousPlayback(0.5f);
            Ghost origin = sources.Arrive("reference");
            Ghost a = grouped.Arrive("a");
            Ghost b = direct.Arrive("b");
            Timestamp start = new Timestamp(long.MaxValue - 10, 0);
            SetPose(origin, new Double3(0, 0, 0), Quaternion.identity, start);
            SetPose(a, new Double3(2, 0, 0), Quaternion.identity, start);
            SetPose(b, new Double3(20, 0, 0), Quaternion.identity, start);
            CountingPrediction strategy = new CountingPrediction();
            origin.gameObject.AddComponent<Extrapolation>().Strategy = strategy;
            _realm.Update();

            _time.ElapsedTime += 1;
            Timestamp next = new Timestamp(long.MaxValue - 9, 0);
            SetPose(origin, new Double3(10, 0, 0), Quaternion.identity, next);
            SetPose(a, new Double3(4, 0, 0), Quaternion.identity, next);
            SetPose(b, new Double3(40, 0, 0), Quaternion.identity, next);
            strategy.Calls = 0;
            _realm.Update();

            Assert.That(runtime.Tick.SourceTime.Value.ElapsedSince(start), Is.EqualTo(1).Within(1e-8));
            Assert.That(runtime.ProjectedTime.Value.ElapsedSince(start), Is.EqualTo(0.5).Within(1e-8));
            ProjectionContext context;
            Assert.That(runtime.TryGetFrameContext(outer, out context), Is.True);
            Assert.That(context.Source.Position.X, Is.EqualTo(5).Within(1e-6));
            AssertPosition(a.transform, new Vector3(3, 0, 0));
            AssertPosition(b.transform, new Vector3(25, 0, 0));
            Assert.That(strategy.Calls, Is.EqualTo(1));
            Pose observed;
            Assert.That(b.GetComponent<Spatial>().TryGetObservedUnityPose(out observed), Is.True);
            Assert.That(observed.position.x, Is.EqualTo(35).Within(0.001));
            Assert.That(strategy.Calls, Is.EqualTo(1), "Passive diagnostics must not advance strategies.");
            Assert.That(a.GetComponent<Spatial>().Position.X, Is.EqualTo(4));
        }

        /// <summary>
        /// Waits for the first origin, holds a lost origin, and requires compatible data after removing a local route.
        /// </summary>
        [Test]
        public void MissingSource_RecoversWithoutReinterpretingRetainedLocalOffsets()
        {
            Source sources = new Source();
            Source grouped = new Source();
            _realm.GetOrCreateAnchor("sources", sources);
            Anchor local = _realm.GetOrCreateAnchor("local", grouped);
            ReferenceFrame frame = new ReferenceFrame
            {
                Source = SpatialSetup.Source(_realm, new Key("sources", EntityKind, "origin"))
            };
            local.ReferenceFrame = frame;
            Ghost a = grouped.Arrive("a");
            SetPose(a, new Double3(2, 0, 0), Quaternion.identity);
            _realm.Update();
            Assert.That(a.IsAvailable, Is.True);
            Assert.That(a.GetComponent<Spatial>().IsInRange, Is.False);

            Ghost origin = sources.Arrive("origin");
            SetPose(origin, new Double3(10, 0, 0), Quaternion.identity);
            _realm.Update();
            AssertPosition(a.transform, new Vector3(12, 0, 0));
            sources.Leave("origin");
            _realm.Update();
            AssertPosition(a.transform, new Vector3(12, 0, 0));
            ProjectionContext held;
            Assert.That(SpatialSetup.For(_realm).TryGetFrameContext(frame, out held), Is.True);
            Assert.That(held.Source.IsAvailable, Is.False);

            frame.Source = null;
            frame.Position = new Double3(20, 0, 0);
            _realm.Update();
            AssertPosition(a.transform, new Vector3(22, 0, 0));

            // An incompatible attitude cannot relabel a Cartesian source or stop its SDK attachment.
            origin = sources.Arrive("origin");
            SetPose(origin, new Double3(30, 0, 0), Quaternion.identity);
            frame.Source = SpatialSetup.Source(_realm, origin.Key);
            _realm.Update();
            AssertPosition(a.transform, new Vector3(32, 0, 0));
            origin.GetComponent<Spatial>().SetGeographicRotation(0, 0, 0);
            _realm.Update();
            Assert.That(origin.IsAvailable, Is.True);
            Assert.That(SpatialSetup.For(_realm).TryGetFrameContext(frame, out held), Is.True);
            Assert.That(held.Source.IsAvailable, Is.False);
            AssertPosition(a.transform, new Vector3(32, 0, 0));
            origin.GetComponent<Spatial>().SetSourceRotation(Quaternion.identity);
            _realm.Update();
            Assert.That(SpatialSetup.For(_realm).TryGetFrameContext(frame, out held), Is.True);
            Assert.That(held.Source.IsAvailable, Is.True);
            local.ReferenceFrame = null;
            _realm.Update();
            Assert.That(a.GetComponent<Spatial>().IsInRange, Is.False);
            SetPose(a, new Double3(32, 0, 0), Quaternion.identity);
            _realm.Update();
            AssertPosition(a.transform, new Vector3(32, 0, 0));
            Assert.That(a.GetComponent<Spatial>().IsInRange, Is.True);
        }

        /// <summary>Rejects graph cycles and makes disposed registration handles harmless after replacement.</summary>
        [Test]
        public void Registration_DisallowsCyclesAndKeepsReplacementOwnership()
        {
            using (SpatialRuntime runtime = new SpatialRuntime(_time))
            {
                ReferenceFrame definition = new ReferenceFrame { Position = new Double3(1, 2, 3) };
                FrameRegistration first = runtime.RegisterFrame(definition, SpatialInputBasis.FrameLocal);
                FrameRegistration other = runtime.RegisterFrame(new ReferenceFrame { Position = new Double3(4, 5, 6) },
                    SpatialInputBasis.FrameLocal);
                runtime.Connect(first, other);
                Assert.Throws<InvalidOperationException>(() => runtime.Connect(other, first));
                first.Dispose();
                FrameRegistration replacement = runtime.RegisterFrame(definition, SpatialInputBasis.FrameLocal);
                first.Dispose();
                runtime.Update();
                Assert.That(first.IsActive, Is.False);
                Assert.That(replacement.IsActive, Is.True);
                Assert.That(replacement.IsAvailable, Is.True);
                Assert.That(replacement.Id, Is.Not.EqualTo(first.Id));
                Assert.Throws<InvalidOperationException>(() => runtime.Connect(first, replacement));
                replacement.Dispose();
                other.Dispose();
            }
        }

        /// <summary>
        /// Embeds local offsets at a geographic source and composes ECEF body attitudes before the outer tangent projection.
        /// </summary>
        [Test]
        public void GeographicGroup_PreservesLocalPoseAndRawMotionWhenOriginsMatch()
        {
            GeoPosition origin = new GeoPosition(52.52, 13.405, 45);
            ReferenceFrame outer = new ReferenceFrame { Space = ReferenceSpace.Geographic, GeographicPosition = origin };
            outer.SetGeographicRotation(40, 10, 5);
            _realm.ReferenceFrame = outer;
            Source grouped = new Source();
            Anchor local = _realm.GetOrCreateAnchor("local", grouped);
            ReferenceFrame inner = new ReferenceFrame { Space = ReferenceSpace.Geographic, GeographicPosition = origin };
            inner.SetGeographicRotation(40, 10, 5);
            local.ReferenceFrame = inner;
            Ghost a = grouped.Arrive("a");
            Quaternion rotation = Quaternion.Euler(7, 15, 3);
            SetPose(a, new Double3(0.125, 3, 4), rotation);
            a.GetComponent<Spatial>().SetCartesianVelocity(new Double3(1, 2, 3));
            _realm.Update();
            AssertPosition(a.transform, new Vector3(0.125f, 3, 4), 0.0001f);
            AssertRotation(a.transform, rotation);
            Assert.That(a.GetComponent<Spatial>().Velocity, Is.EqualTo(new Double3(1, 2, 3)));
            Assert.That(a.GetComponent<Spatial>().InputContext.Space, Is.EqualTo(ReferenceSpace.Cartesian));
        }

        /// <summary>Rejects cycles across multiple queued graph edits made by one source callback.</summary>
        [Test]
        public void SourceCallback_ValidatesQueuedGraphChangesBeforePublication()
        {
            using (SpatialRuntime runtime = new SpatialRuntime(_time))
            {
                FrameSource source = new FrameSource();
                runtime.RegisterFrame(new ReferenceFrame { Source = source }, SpatialInputBasis.Shared);
                FrameRegistration a = runtime.RegisterFrame(
                    new ReferenceFrame { Position = default(Double3) },
                    SpatialInputBasis.FrameLocal);
                FrameRegistration b = runtime.RegisterFrame(
                    new ReferenceFrame { Position = default(Double3) },
                    SpatialInputBasis.FrameLocal);
                bool called = false;
                bool rejected = false;
                source.Sampled = () =>
                {
                    called = true;
                    runtime.Connect(a, b);
                    try
                    {
                        runtime.Connect(b, a);
                    }
                    catch (InvalidOperationException)
                    {
                        rejected = true;
                    }
                    source.Sampled = null;
                };
                runtime.Update();
                Assert.That(called, Is.True);
                Assert.That(rejected, Is.True, "The second queued edge must be rejected during the callback.");
                runtime.Update();
                Assert.Throws<InvalidOperationException>(() => runtime.Connect(b, a));
            }
        }

        /// <summary>Cross-frame attachments inherit one final parent pose and detach back to their own local route.</summary>
        [Test]
        public void CrossFrameAttachment_BypassesChildFrameAndIgnoresSceneAnchorNesting()
        {
            _realm.ReferenceFrame = new ReferenceFrame { Position = new Double3(100, 0, 0) };
            Source first = new Source();
            Source second = new Source();
            Anchor a = _realm.GetOrCreateAnchor("a", first);
            Anchor b = _realm.GetOrCreateAnchor("b", second);
            a.ReferenceFrame = new ReferenceFrame { Position = new Double3(200, 0, 0) };
            b.ReferenceFrame = new ReferenceFrame { Position = new Double3(500, 0, 0) };
            b.Transform.SetParent(a.Transform, false);
            b.Transform.localScale = new Vector3(3, 4, 5);
            Ghost parent = first.Arrive("parent");
            Ghost child = second.Arrive("child");
            SetPose(parent, new Double3(2, 0, 0), Quaternion.AngleAxis(90, Vector3.up));
            SetPose(child, new Double3(7, 0, 0), Quaternion.identity);
            Spatial spatial = child.GetComponent<Spatial>();
            spatial.Attach(parent.Key, Vector3.forward);
            _realm.Update();
            AssertPosition(parent.transform, new Vector3(102, 0, 0));
            AssertPosition(child.transform, new Vector3(103, 0, 0));
            AssertRotation(child.transform, parent.transform.rotation);
            Assert.That(child.transform.parent, Is.SameAs(b.Transform));
            AssertPosition(b.Transform, new Vector3(400, 0, 0));

            spatial.Detach();
            _realm.Update();
            AssertPosition(child.transform, new Vector3(407, 0, 0));
            AssertRotation(child.transform, Quaternion.identity);
            Assert.That(spatial.Position, Is.EqualTo(new Double3(7, 0, 0)));
        }

        private static void SetPose(Ghost root, Double3 position, Quaternion rotation, Timestamp? time = null)
        {
            Spatial spatial = root.GetComponent<Spatial>();
            spatial.SetCartesianPosition(position, time);
            spatial.SetSourceRotation(rotation, time);
        }

        private static void AssertPosition(Transform transform, Vector3 expected, float tolerance = 0.001f)
        {
            Assert.That(Vector3.Distance(transform.position, expected), Is.LessThan(tolerance));
        }

        private static void AssertRotation(Transform transform, Quaternion expected)
        {
            Assert.That(Quaternion.Angle(transform.rotation, expected), Is.LessThan(0.04f));
        }
    }
}
