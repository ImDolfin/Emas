using System;
using System.Collections.Generic;
using NUnit.Framework;

namespace Emas.Tests
{
    /// <summary>Provides an isolated spatial realm and probes for filter tests.</summary>
    public abstract class FilterTestSetup
    {
        /// <summary>Publishes filter test entities.</summary>
        protected sealed class Detector : PresenceDetector
        {
            /// <summary>Stores an application action for the next source update.</summary>
            internal Action NextUpdate;

            /// <summary>Reports a presence of the filter test kind.</summary>
            /// <param name="id">The entity ID.</param>
            /// <returns>The reported presence.</returns>
            internal Presence Report(string id)
            {
                return Detect(id, new Kind("filtered"));
            }

            /// <summary>Creates or retrieves a root of the filter test kind.</summary>
            /// <param name="id">The entity ID.</param>
            /// <returns>The published root.</returns>
            internal Ghost Publish(string id)
            {
                return GetOrCreate<Ghost>(id, new Kind("filtered"));
            }

            /// <summary>Runs a queued SDK-style update callback once.</summary>
            protected override void OnUpdate()
            {
                Action update = NextUpdate;
                NextUpdate = null;
                update?.Invoke();
            }
        }

        /// <summary>Captures the request sent to an application predictor.</summary>
        protected sealed class Probe : IExtrapolationStrategy
        {
            /// <summary>Stores the error to throw on prediction.</summary>
            internal Exception Failure;

            /// <summary>Stores the strategy used to calculate the result.</summary>
            internal IExtrapolationStrategy Model = new ConstantAccelerationExtrapolation();

            /// <summary>Counts calls that reach the prediction strategy.</summary>
            internal int Calls;

            /// <summary>Stores the last prediction request.</summary>
            internal PredictionRequest Request;

            /// <summary>Stores the last prediction result.</summary>
            internal Prediction Result;

            /// <summary>Stores the first position sample in the last request.</summary>
            internal Double3 HistoryPosition;

            /// <summary>Captures the exact state/history visible to an application predictor.</summary>
            /// <param name="request">Filtered observations and independent bounded horizons.</param>
            /// <returns>The delegated full prediction.</returns>
            public Prediction Predict(PredictionRequest request)
            {
                if (Failure != null)
                {
                    throw Failure;
                }
                Calls++;
                Request = request;
                request.PositionContext.TryGetPositionSample(0, out _, out HistoryPosition);
                Result = Model.Predict(request);
                return Result;
            }
        }

        /// <summary>Records the states passed to a filter.</summary>
        protected sealed class Capture : Filter
        {
            /// <summary>Stores the latest estimate for each observed position timestamp.</summary>
            internal readonly Dictionary<Timestamp, FilterState> Samples = new Dictionary<Timestamp, FilterState>();

            /// <summary>Stores processing order, including repeated held-input calls.</summary>
            internal readonly List<Timestamp> Times = new List<Timestamp>();

            /// <summary>Runs a one-shot SDK-style callback during processing.</summary>
            internal Action Processing;

            /// <summary>Records the observation estimates visible to the next filter.</summary>
            /// <param name="input">The preceding filter's corrected observations.</param>
            /// <param name="context">Source coordinates and local processing time.</param>
            /// <returns>The unchanged observations.</returns>
            protected override FilterState Process(FilterState input, FilterContext context)
            {
                if (input.PositionTime.HasValue)
                {
                    Samples[input.PositionTime.Value] = input;
                    Times.Add(input.PositionTime.Value);
                }
                Action processing = Processing;
                Processing = null;
                processing?.Invoke();
                return input;
            }
        }

        /// <summary>Gets the realm owned by this test.</summary>
        protected Realm TestRealm { get; private set; }

        /// <summary>Gets the detector attached to this test's realm.</summary>
        protected Detector Source { get; private set; }

        /// <summary>Creates an isolated Cartesian consumer with synchronous spatial computation.</summary>
        [SetUp]
        public void SetUp()
        {
            TestRealm = new Realm { ReferenceFrame = new ReferenceFrame { Position = default(Double3) } };
            SpatialSetup.For(TestRealm).Timing.Playback = new SynchronousPlayback();
            Source = new Detector();
            TestRealm.GetOrCreateAnchor("filters", Source);
        }

        /// <summary>Releases all filter instances and their Ghosts.</summary>
        [TearDown]
        public void TearDown()
        {
            TestRealm.Dispose();
        }

        /// <summary>Publishes a spatial root with a prediction probe.</summary>
        /// <param name="id">The entity ID.</param>
        /// <param name="model">Receives the installed prediction probe.</param>
        /// <returns>The spatial component on the published root.</returns>
        protected Spatial Create(string id, out Probe model)
        {
            Spatial spatial = Source.Publish(id).gameObject.AddComponent<Spatial>();
            Extrapolation extrapolation = spatial.gameObject.AddComponent<Extrapolation>();
            model = new Probe();
            extrapolation.Strategy = model;
            SpatialSetup.For(TestRealm).Timing.PredictionTime = 0.2f;
            extrapolation.MaximumExtrapolation = 1;
            return spatial;
        }
    }
}
