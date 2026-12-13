using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Tests
{
    /// <summary>Covers prediction from corrected observations and filtered state times.</summary>
    public sealed class FilterPredictionTests : FilterTestSetup
    {
        private static readonly string[] PreservesUntimedMovementAtAutomaticTargetObservations =
        {
            "ObservesSeveralPackets",
            "PositionCorrectionKeepsMovement",
            "RotationCorrectionKeepsMovement",
            "PresentedPositionKeepsMoving",
            "RawVelocityRemainsUnset",
            "RawAngularVelocityRemainsUnset",
        };

        private static readonly string[] PredictsFromTheFilteredStateTimeObservations =
        {
            "FilteredPositionAge",
            "FilteredRotationAge",
            "PositionIsFiltered",
            "PositionPredictionUsesFilteredSampleTime",
            "RotationPredictionUsesRotationSampleTime",
            "AngularVelocityRemainsUnset",
        };

        /// <summary>
        /// Pose-only packet correction preserves steady movement and blends an isolated correction at the automatic target,
        /// while supplied zero motion remains authoritative.
        /// </summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("BeforeCorrectionPosition")]
        [TestCase("BeforeCorrectionRotation")]
        [TestCase("PredictionUsesEstimatedPosition")]
        [TestCase("PredictionUsesEstimatedRotation")]
        [TestCase("PredictionUsesEstimatedPositionTime")]
        [TestCase("PredictionUsesEstimatedRotationTime")]
        [TestCase("PredictedPositionRetainsVelocity")]
        [TestCase("RawVelocityRemainsUnset")]
        [TestCase("RawAngularVelocityRemainsUnset")]
        [TestCase("StoppedMotionKeepsPositionCorrection")]
        [TestCase("StoppedMotionKeepsRotationCorrection")]
        [TestCase("ArrivalPositionContinuous")]
        [TestCase("ArrivalRotationContinuous")]
        [TestCase("NextPositionBlends")]
        [TestCase("NextRotationBlends")]
        public void PacketCorrection_PreservesEstimatedMotionAndBlendsMeasurementJumps(string observation)
        {
            bool checkedObservation = false;

            // Arrange
            Spatial inferred = Create("estimated packet motion", out Probe model);
            SpatialSetup.For(TestRealm).Timing.PredictionTime = 0;
            inferred.gameObject.AddComponent<PacketCorrection>().Duration = 0.1f;
            Capture capture = inferred.gameObject.AddComponent<Capture>();
            Spatial stopped = Create("explicit zero packet motion", out Probe stoppedModel);
            stopped.gameObject.AddComponent<PacketCorrection>().Duration = 0.1f;
            stopped.SetCartesianVelocity(default(Double3), new Timestamp(1000, 0));
            stopped.SetBodyAngularVelocity(default(Double3), sampleTime: new Timestamp(1000, 0));
            Vector3 axis = new Vector3(1, 2, -1).normalized;

            // Act. Replay a complete stream in one update so packet cadence and the correction curve are deterministic.
            for (int index = 0; index < 48; index++)
            {
                double seconds = index * 0.05d;
                double positionJump = index >= 32 ? 10d : 0;
                float rotationJump = index >= 32 ? 20f : 0;
                Timestamp time = Timestamp.FromSeconds(1000d + seconds);
                Double3 position = new Double3(10d * seconds + positionJump, 0, 0);
                Quaternion rotation = Quaternion.AngleAxis((float)(45d * seconds) + rotationJump, axis);
                inferred.SetCartesianPosition(position, time);
                inferred.SetSourceRotation(rotation, time);
                stopped.SetCartesianPosition(position, time);
                stopped.SetSourceRotation(rotation, time);
            }
            TestRealm.Update();

            // Assert. Correction must preserve sustained movement before and after the measurement jump.
            FilterState before = capture.Samples[Timestamp.FromSeconds(1001.55d)];
            switch (observation)
            {
                case "BeforeCorrectionPosition":
                    checkedObservation = true;
                    Assert.That(before.Position.Value.X, Is.EqualTo(15.5d).Within(0.002d));
                    break;
                case "BeforeCorrectionRotation":
                    checkedObservation = true;
                    Assert.That(Quaternion.Angle(before.Rotation.Value, Quaternion.AngleAxis(69.75f, axis)), Is.LessThan(0.03f));
                    break;
                case "PredictionUsesEstimatedPosition":
                    checkedObservation = true;
                    Assert.That(model.Request.Position.X, Is.EqualTo(inferred.Position.X).Within(0.002d));
                    break;
                case "PredictionUsesEstimatedRotation":
                    checkedObservation = true;
                    Assert.That(Quaternion.Angle(model.Request.Rotation, inferred.Rotation), Is.LessThan(0.03f));
                    break;
                case "PredictionUsesEstimatedPositionTime":
                    checkedObservation = true;
                    Assert.That(model.Request.PositionContext.PositionTime, Is.EqualTo(inferred.PositionTime));
                    break;
                case "PredictionUsesEstimatedRotationTime":
                    checkedObservation = true;
                    Assert.That(model.Request.RotationContext.RotationTime, Is.EqualTo(inferred.RotationTime));
                    break;
                case "PredictedPositionRetainsVelocity":
                    checkedObservation = true;
                    Assert.That(
                        model.Result.Position.X,
                        Is.EqualTo(inferred.Position.X + 10d * model.Request.PositionSeconds).Within(0.005d));
                    break;
                case "RawVelocityRemainsUnset":
                    checkedObservation = true;
                    Assert.That(inferred.HasVelocity, Is.False);
                    break;
                case "RawAngularVelocityRemainsUnset":
                    checkedObservation = true;
                    Assert.That(inferred.HasAngularVelocity, Is.False);
                    break;
                case "StoppedMotionKeepsPositionCorrection":
                    checkedObservation = true;
                    Assert.That(inferred.Position.X - stoppedModel.Request.Position.X, Is.GreaterThan(0.3d));
                    break;
                case "StoppedMotionKeepsRotationCorrection":
                    checkedObservation = true;
                    Assert.That(Quaternion.Angle(stoppedModel.Request.Rotation, stopped.Rotation), Is.GreaterThan(1f));
                    break;
            }

            // Check that the isolated correction does not create an overshoot on the next packet.
            FilterState arrival = capture.Samples[Timestamp.FromSeconds(1001.6d)];
            FilterState next = capture.Samples[Timestamp.FromSeconds(1001.65d)];
            switch (observation)
            {
                case "ArrivalPositionContinuous":
                    checkedObservation = true;
                    Assert.That(arrival.Position.Value.X, Is.EqualTo(16d).Within(0.002d));
                    break;
                case "ArrivalRotationContinuous":
                    checkedObservation = true;
                    Assert.That(Quaternion.Angle(arrival.Rotation.Value, Quaternion.AngleAxis(72f, axis)), Is.LessThan(0.03f));
                    break;
                case "NextPositionBlends":
                    checkedObservation = true;
                    Assert.That(26.5d - next.Position.Value.X, Is.InRange(2d, 8d));
                    break;
                case "NextRotationBlends":
                    checkedObservation = true;
                    Assert.That(Quaternion.Angle(next.Rotation.Value, Quaternion.AngleAxis(74.25f, axis)), Is.InRange(4f, 16f));
                    break;
            }


            if (!checkedObservation)
            {
                throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>
        /// Untimed observations preserve estimated movement through packet correction without manual prediction lead or invented
        /// SDK motion.
        /// </summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        /// <returns>An iterator delivering untimed observations at real packet intervals.</returns>
        [UnityTest]
        public IEnumerator PacketCorrection_PreservesUntimedMovementAtAutomaticTarget(
            [ValueSource(nameof(PreservesUntimedMovementAtAutomaticTargetObservations))] string observation)
        {
            // Arrange
            Spatial spatial = Create("untimed estimated motion", out Probe model);
            model.Model = new ConstantVelocityExtrapolation();
            SpatialSetup.For(TestRealm).Timing.PredictionTime = 0;
            spatial.gameObject.AddComponent<PacketCorrection>().Duration = 0.1f;
            double started = Time.realtimeSinceStartupAsDouble;
            double elapsed;
            int checkedPackets = 0;
            double maximumCorrectionError = 0;
            float maximumRotationError = 0;
            double maximumPresentationError = 0;

            // Act. Replay untimed packets at a steady cadence.
            do
            {
                elapsed = Time.realtimeSinceStartupAsDouble - started;
                Double3 position = new Double3(10d * elapsed, 0, 0);
                Quaternion rotation = Quaternion.AngleAxis((float)(45d * elapsed), Vector3.up);
                spatial.SetCartesianPosition(position);
                spatial.SetSourceRotation(rotation);
                TestRealm.Update();
                if (elapsed > 0.4d)
                {
                    maximumCorrectionError = Math.Max(maximumCorrectionError, Math.Abs(model.Request.Position.X - position.X));
                    maximumRotationError = Mathf.Max(maximumRotationError, Quaternion.Angle(model.Request.Rotation, rotation));
                    maximumPresentationError = Math.Max(maximumPresentationError,
                        Math.Abs(spatial.transform.position.x - position.X));
                    checkedPackets++;
                }
                yield return new WaitForSecondsRealtime(0.025f);
            }
            while (elapsed < 0.65d);

            // Assert
            switch (observation)
            {
                case "ObservesSeveralPackets":
                    Assert.That(checkedPackets, Is.GreaterThan(2));
                    break;
                case "PositionCorrectionKeepsMovement":
                    Assert.That(maximumCorrectionError, Is.LessThanOrEqualTo(0.03d));
                    break;
                case "RotationCorrectionKeepsMovement":
                    Assert.That(maximumRotationError, Is.LessThan(0.15f));
                    break;
                case "PresentedPositionKeepsMoving":
                    Assert.That(maximumPresentationError, Is.LessThanOrEqualTo(0.04d));
                    break;
                case "RawVelocityRemainsUnset":
                    Assert.That(spatial.HasVelocity, Is.False);
                    break;
                case "RawAngularVelocityRemainsUnset":
                    Assert.That(spatial.HasAngularVelocity, Is.False);
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>
        /// Pose-only smoothing declares its effective age, so filtered-history prediction recovers sustained translation and
        /// bank without manual extra lead.
        /// </summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        /// <returns>An iterator that supplies observations across real filter updates.</returns>
        [UnityTest]
        public IEnumerator Smoothing_PredictsFromTheFilteredStateTime(
            [ValueSource(nameof(PredictsFromTheFilteredStateTimeObservations))] string observation)
        {
            // Arrange
            Spatial spatial = Create("smooth before predict", out Probe model);
            model.Model = new ConstantVelocityExtrapolation();
            Smoothing smoothing = spatial.gameObject.AddComponent<Smoothing>();
            smoothing.PositionHalfLife = 0.2f;
            smoothing.RotationHalfLife = 0.15f;
            spatial.SetCartesianPosition(default(Double3), new Timestamp(1000, 0));
            spatial.SetSourceRotation(Quaternion.identity, new Timestamp(1000, 0));
            TestRealm.Update();
            yield return new WaitForSecondsRealtime(0.03f);
            var predictions = new List<(PredictionRequest Request, Prediction Result)>();

            // Act. Publish the next pose and process it across frames.
            Timestamp creation = new Timestamp(1000, 100000000);
            spatial.SetCartesianPosition(new Double3(1, 0, 0), creation);
            spatial.SetSourceRotation(Quaternion.AngleAxis(9, Vector3.forward), creation);
            for (int frame = 0; frame < 4; frame++)
            {
                TestRealm.Update();
                predictions.Add((model.Request, model.Result));
                yield return null;
            }

            // Assert. Each bound applies to the complete sequence of observed frames.
            switch (observation)
            {
                case "FilteredPositionAge":
                    Assert.That(predictions.Select(prediction =>
                        creation.ElapsedSince(prediction.Request.PositionContext.PositionTime.Value)), Is.All.GreaterThan(0));
                    break;
                case "FilteredRotationAge":
                    Assert.That(predictions.Select(prediction =>
                        creation.ElapsedSince(prediction.Request.RotationContext.RotationTime.Value)), Is.All.EqualTo(0));
                    break;
                case "PositionIsFiltered":
                    Assert.That(predictions.Select(prediction => prediction.Request.Position.X), Is.All.InRange(0d, 1d));
                    break;
                case "PositionPredictionUsesFilteredSampleTime":
                    Assert.That(predictions.Select(prediction =>
                    {
                        double age = creation.ElapsedSince(prediction.Request.PositionContext.PositionTime.Value);
                        double expected = 1 + 10 * (prediction.Request.PositionSeconds - age);
                        return Math.Abs(prediction.Result.Position.X - expected);
                    }), Is.All.LessThanOrEqualTo(0.001d));
                    break;
                case "RotationPredictionUsesRotationSampleTime":
                    Assert.That(predictions.Select(prediction =>
                    {
                        double age = creation.ElapsedSince(prediction.Request.RotationContext.RotationTime.Value);
                        double angle = 9 + 90 * (prediction.Request.RotationSeconds - age);
                        Quaternion expected = Quaternion.AngleAxis((float)angle, Vector3.forward);
                        return Quaternion.Angle(prediction.Result.Rotation, expected);
                    }), Is.All.LessThan(0.05f));
                    break;
                case "AngularVelocityRemainsUnset":
                    Assert.That(spatial.HasAngularVelocity, Is.False);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }
    }
}
