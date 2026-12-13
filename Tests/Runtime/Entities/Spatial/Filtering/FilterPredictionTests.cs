using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Tests
{
    /// <summary>Covers prediction from corrected observations and filtered state times.</summary>
    public sealed class FilterPredictionTests : FilterTestSetup
    {
        /// <summary>
        /// Pose-only packet correction preserves steady movement and blends an isolated correction at the automatic target,
        /// while supplied zero motion remains authoritative and reset starts a new trajectory.
        /// </summary>
        [Test]
        public void PacketCorrection_PreservesEstimatedMotionAndBlendsMeasurementJumps()
        {
            // Arrange
            Spatial inferred = Create("estimated packet motion", out Probe model);
            SpatialSetup.For(TestRealm).Timing.PredictionTime = 0;
            inferred.gameObject.AddComponent<PacketCorrection>().Duration = 0.1f;
            Capture capture = inferred.gameObject.AddComponent<Capture>();
            Spatial stopped = Create("explicit zero packet motion", out Probe stoppedModel);
            SpatialSetup.For(TestRealm).Timing.PredictionTime = 0;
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
            Assert.That(before.Position.Value.X, Is.EqualTo(15.5d).Within(0.002d));
            Assert.That(Quaternion.Angle(before.Rotation.Value, Quaternion.AngleAxis(69.75f, axis)), Is.LessThan(0.03f));
            Assert.That(model.Request.Position.X, Is.EqualTo(inferred.Position.X).Within(0.002d));
            Assert.That(Quaternion.Angle(model.Request.Rotation, inferred.Rotation), Is.LessThan(0.03f));
            Assert.That(model.Request.PositionContext.PositionTime, Is.EqualTo(inferred.PositionTime));
            Assert.That(model.Request.RotationContext.RotationTime, Is.EqualTo(inferred.RotationTime));
            Assert.That(
                model.Result.Position.X,
                Is.EqualTo(inferred.Position.X + 10d * model.Request.PositionSeconds).Within(0.005d));
            Assert.That(inferred.HasVelocity || inferred.HasAngularVelocity, Is.False);
            Assert.That(inferred.Position.X - stoppedModel.Request.Position.X, Is.GreaterThan(0.3d));
            Assert.That(Quaternion.Angle(stoppedModel.Request.Rotation, stopped.Rotation), Is.GreaterThan(1f));

            // Assert. A single correction must not create a speed spike that overshoots on the next packet.
            FilterState arrival = capture.Samples[Timestamp.FromSeconds(1001.6d)];
            FilterState next = capture.Samples[Timestamp.FromSeconds(1001.65d)];
            Assert.That(arrival.Position.Value.X, Is.EqualTo(16d).Within(0.002d));
            Assert.That(Quaternion.Angle(arrival.Rotation.Value, Quaternion.AngleAxis(72f, axis)), Is.LessThan(0.03f));
            Assert.That(26.5d - next.Position.Value.X, Is.InRange(2d, 8d));
            Assert.That(Quaternion.Angle(next.Rotation.Value, Quaternion.AngleAxis(74.25f, axis)), Is.InRange(4f, 16f));

            // Act. Replace the pose and reset presentation.
            inferred.SetCartesianPosition(new Double3(500, 0, 0), new Timestamp(1003, 0));
            inferred.SetSourceRotation(Quaternion.identity, new Timestamp(1003, 0));
            inferred.ResetPresentation();
            TestRealm.Update();

            // Assert
            Assert.That(model.Request.Position.X, Is.EqualTo(500d));
            Assert.That(Quaternion.Angle(model.Request.Rotation, Quaternion.identity), Is.LessThan(0.01f));
        }

        /// <summary>
        /// Untimed observations preserve estimated movement through packet correction without manual prediction lead or invented
        /// SDK motion.
        /// </summary>
        /// <returns>An iterator delivering untimed observations at real packet intervals.</returns>
        [UnityTest]
        public IEnumerator PacketCorrection_PreservesUntimedMovementAtAutomaticTarget()
        {
            // Arrange
            Spatial spatial = Create("untimed estimated motion", out Probe model);
            model.Model = new ConstantVelocityExtrapolation();
            SpatialSetup.For(TestRealm).Timing.PredictionTime = 0;
            spatial.gameObject.AddComponent<PacketCorrection>().Duration = 0.1f;
            double started = Time.realtimeSinceStartupAsDouble;
            double elapsed;
            int checkedPackets = 0;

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
                    // Assert. Check each packet once the correction settles.
                    Assert.That(model.Request.Position.X, Is.EqualTo(position.X).Within(0.03d));
                    Assert.That(Quaternion.Angle(model.Request.Rotation, rotation), Is.LessThan(0.15f));
                    Assert.That(spatial.transform.position.x, Is.EqualTo(position.X).Within(0.04d));
                    checkedPackets++;
                }
                yield return new WaitForSecondsRealtime(0.025f);
            }
            while (elapsed < 0.65d);

            // Assert
            Assert.That(checkedPackets, Is.GreaterThan(2));
            Assert.That(spatial.HasVelocity || spatial.HasAngularVelocity, Is.False);
        }

        /// <summary>
        /// Pose-only smoothing declares its effective age, so filtered-history prediction recovers sustained translation and
        /// bank without manual extra lead.
        /// </summary>
        /// <returns>An iterator that supplies observations across real filter updates.</returns>
        [UnityTest]
        public IEnumerator Smoothing_PredictsFromTheFilteredStateTime()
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

            // Act. Publish the next pose and process it across frames.
            Timestamp creation = new Timestamp(1000, 100000000);
            spatial.SetCartesianPosition(new Double3(1, 0, 0), creation);
            spatial.SetSourceRotation(Quaternion.AngleAxis(9, Vector3.forward), creation);
            for (int frame = 0; frame < 4; frame++)
            {
                model.Calls = 0;
                TestRealm.Update();

                // Assert
                Assert.That(model.Calls, Is.EqualTo(1));
                double positionDelay = creation.ElapsedSince(model.Request.PositionContext.PositionTime.Value);
                double rotationDelay = creation.ElapsedSince(model.Request.RotationContext.RotationTime.Value);
                Assert.That(positionDelay, Is.GreaterThan(0));
                Assert.That(rotationDelay, Is.EqualTo(0));
                Assert.That(spatial.HasAngularVelocity, Is.False, "Filter-derived motion must remain separate from SDK data.");
                Assert.That(model.Request.Position.X, Is.InRange(0d, 1d));
                Assert.That(model.Result.Position.X,
                    Is.EqualTo(1 + 10 * (model.Request.PositionSeconds - positionDelay)).Within(0.001d));
                Quaternion expected = Quaternion.AngleAxis(
                    (float)(9 + 90 * (model.Request.RotationSeconds - rotationDelay)),
                    Vector3.forward);
                Assert.That(Quaternion.Angle(model.Result.Rotation, expected), Is.LessThan(0.05f));
                Assert.That(spatial.Position.X, Is.EqualTo(1));
                Assert.That(spatial.PositionTime, Is.EqualTo(creation));
                yield return null;
            }
        }
    }
}
