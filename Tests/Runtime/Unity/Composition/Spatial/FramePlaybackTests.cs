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
        /// <param name="check">The observed result to verify.</param>
        [TestCase("LocalPosition")]
        [TestCase("DirectPosition")]
        [TestCase("LateRootPosition")]
        [TestCase("PredictionCalledOnce")]
        [TestCase("FirstReceiptInterval")]
        [TestCase("RawVelocity")]
        [TestCase("ReceiptAgeIncludesLead")]
        public void NoOuterFrame_ProcessesLocalAndDirectInputsWithTheSameProvider(string check)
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

            // Act. Advance the clock before and after a late root, then apply a shared prediction lead.
            strategy.Calls = 0;
            Clock.ElapsedTime += 0.25;
            Realm.Update();

            Vector3 localPosition = a.transform.position;
            Vector3 directPosition = b.transform.position;
            int calls = strategy.Calls;
            double firstInterval = strategy.PositionSeconds;
            Double3? velocity = strategy.Velocity;

            switch (check)
            {
                case "LocalPosition":
                    Assert.That(Vector3.Distance(localPosition, new Vector3(52, 0, 0)), Is.LessThan(0.001f));
                    return;
                case "DirectPosition":
                    Assert.That(Vector3.Distance(directPosition, new Vector3(11, 0, 0)), Is.LessThan(0.02f));
                    return;
                case "PredictionCalledOnce":
                    Assert.That(calls, Is.EqualTo(1));
                    return;
                case "FirstReceiptInterval":
                    Assert.That(firstInterval, Is.EqualTo(0.25).Within(0.005));
                    return;
                case "RawVelocity":
                    Assert.That(velocity, Is.EqualTo(new Double3(4, 0, 0)));
                    return;
            }

            Ghost lateRoot = grouped.ArriveBare("late");
            Spatial late = lateRoot.gameObject.AddComponent<Spatial>();
            late.SetCartesianPosition(new Double3(3, 0, 0));
            late.SetCartesianVelocity(new Double3(2, 0, 0));
            lateRoot.gameObject.AddComponent<Extrapolation>().MaximumExtrapolation = 1;
            Realm.Update();
            Clock.ElapsedTime += 0.25;
            Realm.Update();
            Vector3 latePosition = lateRoot.transform.position;

            if (check == "LateRootPosition")
            {
                Assert.That(Vector3.Distance(latePosition, new Vector3(53.5f, 0, 0)), Is.LessThan(0.02f));
                return;
            }

            SpatialSetup.For(Realm).Timing.PredictionTime = 0.2f;
            Realm.Update();

            // Assert
            if (check != "ReceiptAgeIncludesLead")
            {
                throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
            }

            Assert.That(strategy.PositionSeconds, Is.EqualTo(0.7).Within(0.005),
                "Untimed observations use receipt age plus shared explicit lead.");
        }

        /// <summary>Buffers reference and population at one target, even when the same source serves three roles.</summary>
        /// <param name="check">The observed result to verify.</param>
        [TestCase("SourceTime")]
        [TestCase("PlaybackTime")]
        [TestCase("FrameContextAvailable")]
        [TestCase("InterpolatedOrigin")]
        [TestCase("LocalRootPosition")]
        [TestCase("DirectRootPosition")]
        [TestCase("SamplesOnce")]
        [TestCase("ObservedPoseAvailable")]
        [TestCase("ObservedPosition")]
        [TestCase("DiagnosticsDoNotSample")]
        [TestCase("RawPosition")]
        public void BufferedPlayback_SamplesEachSourceOnceAtOneCoherentTarget(string check)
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
            int evaluatedCalls = strategy.Calls;
            bool hasFrameContext = runtime.TryGetFrameContext(outer, out ProjectionContext context);
            bool hasObservedPose = b.GetComponent<Spatial>().TryGetObservedUnityPose(out Pose observed);

            // Assert
            switch (check)
            {
                case "SourceTime":
                    Assert.That(runtime.Tick.SourceTime.Value.ElapsedSince(start), Is.EqualTo(1).Within(1e-8));
                    break;
                case "PlaybackTime":
                    Assert.That(runtime.ProjectedTime.Value.ElapsedSince(start), Is.EqualTo(0.5).Within(1e-8));
                    break;
                case "FrameContextAvailable":
                    Assert.That(hasFrameContext, Is.True);
                    break;
                case "InterpolatedOrigin":
                    Assert.That(context.Source.Position.X, Is.EqualTo(5).Within(1e-6));
                    break;
                case "LocalRootPosition":
                    AssertPosition(a.transform, new Vector3(3, 0, 0));
                    break;
                case "DirectRootPosition":
                    AssertPosition(b.transform, new Vector3(25, 0, 0));
                    break;
                case "SamplesOnce":
                    Assert.That(evaluatedCalls, Is.EqualTo(1));
                    break;
                case "ObservedPoseAvailable":
                    Assert.That(hasObservedPose, Is.True);
                    break;
                case "ObservedPosition":
                    Assert.That(observed.position.x, Is.EqualTo(35).Within(0.001));
                    break;
                case "DiagnosticsDoNotSample":
                    Assert.That(strategy.Calls, Is.EqualTo(evaluatedCalls), "Passive diagnostics must not advance strategies.");
                    break;
                case "RawPosition":
                    Assert.That(a.GetComponent<Spatial>().Position.X, Is.EqualTo(4));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
            }
        }
    }
}
