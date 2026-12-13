using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Checks coherent playback and prediction across shared and local routes.</summary>
    public sealed class FramePlaybackTests : FrameCompositionTestFixture
    {
        private sealed class CountingPrediction : IExtrapolationStrategy
        {
            /// <summary>Stores the number of complete-pose evaluations.</summary>
            internal int Calls;

            /// <summary>Stores the last supplied position interval.</summary>
            internal double PositionSeconds;

            /// <summary>Stores the last source-space velocity.</summary>
            internal Double3? Velocity;

            /// <summary>Counts one evaluation and applies the supplied source-space velocity.</summary>
            /// <param name="request">The pose channels and their prediction intervals.</param>
            /// <returns>The pose predicted with constant velocity.</returns>
            public Prediction Predict(PredictionRequest request)
            {
                Calls++;
                PositionSeconds = request.PositionSeconds;
                Velocity = request.PositionContext.Velocity;
                Double3 velocity = Velocity.GetValueOrDefault();
                return request.CreatePrediction(velocity * request.PositionSeconds, Quaternion.identity, velocity);
            }
        }

        /// <summary>
        /// Runs source-space prediction with no outer manager and uses the injected clock for first and late data.
        /// </summary>
        [Test]
        public void NoOuterFrame_ProcessesLocalAndDirectInputsWithTheSameProvider()
        {
            // Arrange
            Source grouped = new Source();
            Source direct = new Source();
            Anchor local = Realm.GetOrCreateAnchor("local", grouped);
            Realm.GetOrCreateAnchor("direct", direct);
            local.ReferenceFrame = new ReferenceFrame { Position = new Double3(50, 0, 0) };
            Ghost a = grouped.Arrive("a");
            Ghost b = direct.ArrivePrepared("b");
            SetPose(a, new Double3(2, 0, 0), Quaternion.identity);
            CountingPrediction strategy = new CountingPrediction();
            b.GetComponent<Extrapolation>().Strategy = strategy;
            b.GetComponent<Spatial>().ResetPresentation();
            Realm.Update();

            // Act. Advance the injected clock before checking the first untimed observation.
            strategy.Calls = 0;
            Clock.ElapsedTime += 0.25;
            Realm.Update();

            // Assert
            AssertPosition(a.transform, new Vector3(52, 0, 0));
            AssertPosition(b.transform, new Vector3(11, 0, 0), 0.02f);
            Assert.That(strategy.Calls, Is.EqualTo(1));
            Assert.That(strategy.PositionSeconds, Is.EqualTo(0.25).Within(0.005));
            Assert.That(strategy.Velocity, Is.EqualTo(new Double3(4, 0, 0)));

            // Act and assert. A root that gains Spatial later uses the same clock for its receipt age.
            Ghost lateRoot = grouped.ArriveBare("late");
            Spatial late = lateRoot.gameObject.AddComponent<Spatial>();
            late.SetCartesianPosition(new Double3(3, 0, 0));
            late.SetCartesianVelocity(new Double3(2, 0, 0));
            lateRoot.gameObject.AddComponent<Extrapolation>().MaximumExtrapolation = 1;
            Realm.Update();
            Clock.ElapsedTime += 0.25;
            Realm.Update();
            AssertPosition(lateRoot.transform, new Vector3(53.5f, 0, 0), 0.02f);

            // Act and assert. Add a shared prediction lead.
            SpatialSetup.For(Realm).Timing.PredictionTime = 0.2f;
            Realm.Update();
            Assert.That(strategy.PositionSeconds, Is.EqualTo(0.7).Within(0.005),
                "Untimed observations use receipt age plus shared explicit lead.");
        }

        /// <summary>Buffers reference and population at one target, even when the same source serves three roles.</summary>
        [Test]
        public void BufferedPlayback_SamplesEachSourceOnceAtOneCoherentTarget()
        {
            // Arrange
            Source sources = new Source();
            Source grouped = new Source();
            Source direct = new Source();
            Realm.GetOrCreateAnchor("sources", sources);
            Anchor local = Realm.GetOrCreateAnchor("local", grouped);
            Realm.GetOrCreateAnchor("direct", direct);
            ISpatialSource reference = SpatialSetup.Source(Realm, new Key("sources", EntityKind, "reference"));
            ReferenceFrame outer = new ReferenceFrame { Source = reference };
            Realm.ReferenceFrame = outer;
            local.ReferenceFrame = new ReferenceFrame { Source = reference };
            SpatialRuntime runtime = SpatialSetup.For(Realm);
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
            Realm.Update();

            // Act. The second batch brackets the delayed target for the origin and both population routes.
            Clock.ElapsedTime += 1;
            Timestamp next = new Timestamp(long.MaxValue - 9, 0);
            SetPose(origin, new Double3(10, 0, 0), Quaternion.identity, next);
            SetPose(a, new Double3(4, 0, 0), Quaternion.identity, next);
            SetPose(b, new Double3(40, 0, 0), Quaternion.identity, next);
            strategy.Calls = 0;
            Realm.Update();

            // Assert
            Assert.That(runtime.Tick.SourceTime.Value.ElapsedSince(start), Is.EqualTo(1).Within(1e-8));
            Assert.That(runtime.ProjectedTime.Value.ElapsedSince(start), Is.EqualTo(0.5).Within(1e-8));
            ProjectionContext context;
            Assert.That(runtime.TryGetFrameContext(outer, out context), Is.True);
            Assert.That(context.Source.Position.X, Is.EqualTo(5).Within(1e-6));
            AssertPosition(a.transform, new Vector3(3, 0, 0));
            AssertPosition(b.transform, new Vector3(25, 0, 0));
            Assert.That(strategy.Calls, Is.EqualTo(1));

            // Act and assert. Read the observed pose without sampling again.
            Pose observed;
            Assert.That(b.GetComponent<Spatial>().TryGetObservedUnityPose(out observed), Is.True);
            Assert.That(observed.position.x, Is.EqualTo(35).Within(0.001));
            Assert.That(strategy.Calls, Is.EqualTo(1), "Passive diagnostics must not advance strategies.");
            Assert.That(a.GetComponent<Spatial>().Position.X, Is.EqualTo(4));
        }
    }
}
