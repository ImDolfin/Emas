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


            /// <summary>Counts one evaluation and applies the supplied source-space velocity.</summary>
            /// <param name="request">The pose channels and their prediction intervals.</param>
            /// <returns>The pose predicted with constant velocity.</returns>
            public Prediction Predict(PredictionRequest request)
            {
                Calls++;
                Double3 velocity = request.PositionContext.Velocity.GetValueOrDefault();
                return request.CreatePrediction(velocity * request.PositionSeconds, Quaternion.identity, velocity);
            }
        }

        /// <summary>Direct and local roots still present Unity poses when the Realm has no outer frame.</summary>
        [Test]
        public void NoOuterFrame_ProjectsLocalAndDirectRoots()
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
            b.GetComponent<Extrapolation>().Strategy = new ConstantVelocityExtrapolation();
            b.GetComponent<Spatial>().ResetPresentation();
            Realm.Update();

            // Act. Advance the clock so the direct root predicts from its observed pose.
            Clock.ElapsedTime += 0.25;
            Realm.Update();

            // Assert
            Assert.That(new[] { a.transform.position.x, b.transform.position.x },
                Is.EqualTo(new[] { 52f, 11f }).Within(0.02f));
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
            bool frameRead = runtime.TryGetFrameContext(outer, out _);
            bool poseRead = b.GetRequired<Spatial>().TryGetObservedUnityPose(out Pose observed);

            // Assert. Diagnostics preserve the observed pose and reuse the published frame without evaluating again.
            Assert.That(new[] { frameRead, poseRead }, Is.All.True);
            Assert.That(new[] { a.transform.position.x, b.transform.position.x, observed.position.x },
                Is.EqualTo(new[] { 3f, 25f, 35f }).Within(0.001f));
            Assert.That(strategy.Calls, Is.EqualTo(1));
        }
    }
}
