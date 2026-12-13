using System;
using System.Collections;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Editor.Tests
{
    /// <summary>
    /// Verifies authored visibility limits and live presentation tuning.
    /// </summary>
    public sealed class SpatialTuningInspectorTests : InspectorTestFixture
    {
        /// <summary>
        /// Publishes coincident geographic roots so serialized and property tuning share one projection clock.
        /// </summary>
        private sealed class LiveTuningDetector : PresenceDetector
        {
            /// <summary>The parent-local offset of the attached part.</summary>
            internal static readonly Vector3 AttachmentOffset = new Vector3(2, 0.5f, -1);
            /// <summary>The source angular velocity in radians per second.</summary>
            internal static readonly Double3 AngularVelocity = new Double3(0, Math.PI / 6, 0);
            /// <summary>The Ghost tuned through Unity serialization.</summary>
            internal Ghost Edited;
            /// <summary>The Ghost tuned through public setters.</summary>
            internal Ghost Control;
            /// <summary>The part attached to the edited Ghost.</summary>
            internal Ghost Attachment;
            /// <summary>The last source position in Earth-centered metres.</summary>
            internal Double3 ObservedPosition;
            /// <summary>The last source velocity in Earth-centered metres per second.</summary>
            internal Double3 ObservedVelocity;
            /// <summary>The timestamp of the last source observation.</summary>
            internal Timestamp ObservedTime;
            private double _sampleSeconds = -1;
            private double _headingDegrees;

            /// <summary>Supplies identical WGS84 observations travelling east at 100 metres per second.</summary>
            /// <param name="seconds">Elapsed SDK time, advanced by at least one microsecond for each new sample.</param>
            /// <param name="correction">An optional positional observation correction in metres.</param>
            /// <param name="headingCorrection">An optional heading correction in degrees.</param>
            internal void Publish(double seconds, double correction = 0, double headingCorrection = 0)
            {
                double nextSample = Math.Max(seconds, _sampleSeconds + 0.000001);
                _sampleSeconds = nextSample;
                _headingDegrees = 30 * nextSample + headingCorrection;
                GeoPosition position = new GeoPosition(0, (100 * _sampleSeconds + correction) / 6378137.0 * 180.0 / Math.PI, 0);
                ObservedPosition = position.ToEarthCentered();
                ObservedTime = Timestamp.FromSeconds(_sampleSeconds);
                foreach (Ghost ghost in new[] { Edited, Control })
                {
                    Spatial spatial = ghost.GetComponent<Spatial>();
                    spatial.SetGeographicPosition(position, ObservedTime);
                    spatial.SetGeographicRotation(30 * _sampleSeconds + headingCorrection, 0, 0, ObservedTime);
                    Extrapolation extrapolation = ghost.GetComponent<Extrapolation>();
                    extrapolation.GetComponent<Spatial>().SetGeographicVelocity(new Double3(100, 0, 0), position, ObservedTime);
                    // Apply measurement error without changing the angular rate so the test checks tuning alone.
                    extrapolation.GetComponent<Spatial>().SetBodyAngularVelocity(
                        AngularVelocity,
                        CoordinateSystem.Unity,
                        ObservedTime);
                }

                double longitude = position.LongitudeDegrees * (Math.PI / 180d);
                ObservedVelocity = new Double3(-Math.Sin(longitude) * 100, Math.Cos(longitude) * 100, 0);
            }

            /// <summary>Calculates the rotation after a prediction interval.</summary>
            /// <param name="horizon">The prediction interval in seconds.</param>
            /// <returns>The expected rotation.</returns>
            internal Quaternion PredictedRotation(float horizon)
            {
                return Quaternion.AngleAxis((float)((_headingDegrees + 30 * horizon) % 360), Vector3.up);
            }

            /// <summary>Creates the edited origin, its property-controlled twin and a parent-local attached part.</summary>
            protected override void OnStart()
            {
                Edited = CreateMovingGhost("serialized");
                Control = CreateMovingGhost("property");
                Attachment = GetOrCreate<Ghost>("attachment", TestKind);
                Attachment.gameObject.AddComponent<Spatial>().Attach(Edited.Key, AttachmentOffset);
                Publish(0);
            }

            /// <summary>Authors the same independent position and rotation filters on each comparison root.</summary>
            /// <param name="id">The identity owned by this detector.</param>
            /// <returns>The newly authored moving Ghost.</returns>
            private Ghost CreateMovingGhost(string id)
            {
                Ghost ghost = GetOrCreate<Ghost>(id, TestKind);
                ghost.gameObject.AddComponent<Spatial>();
                Smoothing smoothing = ghost.gameObject.AddComponent<Smoothing>();
                smoothing.PositionHalfLife = 0.4f;
                smoothing.RotationHalfLife = 0.4f;
                ghost.gameObject.AddComponent<Extrapolation>();
                return ghost;
            }
        }

        /// <summary>A serialized visibility radius must be positive.</summary>
        [Test]
        public void SerializedVisibilityRange_ZeroRejectsStartup()
        {
            // Arrange
            RealmSetup setup = CreateRealm();
            using (SerializedObject settings = new SerializedObject(setup.gameObject.AddComponent<ReferenceFrameSetup>()))
            {
                settings.FindProperty("_limitDistance").boolValue = true;
                settings.FindProperty("_maxDistance").doubleValue = 0;
                settings.ApplyModifiedPropertiesWithoutUndo();
            }

            setup.gameObject.SetActive(true);

            // Act
            TestDelegate start = setup.StartRealm;

            // Assert
            Assert.That(start, Throws.InvalidOperationException.With.Message.Contains("positive and finite"));
        }

        /// <summary>A serialized negative playback delay prevents startup.</summary>
        [Test]
        public void SerializedPlaybackDelay_NegativeRejectsStartup()
        {
            // Arrange
            RealmSetup setup = CreateRealmWithPlaybackDelay(-0.1f);

            // Act
            TestDelegate start = setup.StartRealm;

            // Assert
            Assert.That(start, Throws.InvalidOperationException.With.Message.Contains("playback delay"));
        }

        /// <summary>A valid authored playback delay configures shared buffering.</summary>
        [Test]
        public void SerializedPlaybackDelay_ConfiguresSharedBuffer()
        {
            // Arrange
            RealmSetup setup = CreateRealmWithPlaybackDelay(0.1f);

            // Act
            setup.StartRealm();

            // Assert
            Assert.That(((BufferedInterpolation)SpatialSetup.For(setup.Realm).Timing.Playback).Delay, Is.EqualTo(0.1f));
        }

        /// <summary>Editing position smoothing in the Inspector matches the public property.</summary>
        [UnityTest]
        public IEnumerator SerializedLiveTuning_PositionHalfLifeMatchesPublicProperty()
        {
            return WithMovingSource((realm, source) => ComparePositionEdit(realm, source, "_positionHalfLife", 0.08f));
        }

        /// <summary>Editing the extrapolation limit in the Inspector matches the public property.</summary>
        [UnityTest]
        public IEnumerator SerializedLiveTuning_PredictionLimitMatchesPublicProperty()
        {
            return WithMovingSource((realm, source) => ComparePositionEdit(realm, source, "_maximumExtrapolation", 0.03f));
        }

        /// <summary>Editing rotation smoothing in the Inspector matches the public property.</summary>
        [UnityTest]
        public IEnumerator SerializedLiveTuning_RotationHalfLifeMatchesPublicProperty()
        {
            return WithMovingSource(CompareRotationEdit);
        }

        /// <summary>The displayed position converges on the held sample projected to the edited limit.</summary>
        [UnityTest]
        public IEnumerator SerializedLiveTuning_ReducedLimitChangesHeldTarget()
        {
            return WithMovingSource(CheckHeldTargetAfterReducingLimit);
        }

        /// <summary>A positive smoothing edit retains the current pose while the new decay rate takes effect.</summary>
        [UnityTest]
        public IEnumerator SerializedLiveTuning_PositionHalfLifeEditDoesNotJump()
        {
            return WithMovingSource(CheckPositionContinuity);
        }

        /// <summary>Editing rotation smoothing still converges on the held sample's predicted attitude.</summary>
        [UnityTest]
        public IEnumerator SerializedLiveTuning_RotationHalfLifeConvergesOnHeldAttitude()
        {
            return WithMovingSource(CheckHeldRotationAfterTuning);
        }

        /// <summary>Zero horizon authored in the Inspector clamps to the supported minimum.</summary>
        [UnityTest]
        public IEnumerator SerializedLiveTuning_ZeroHorizonClampsToMinimum()
        {
            return WithMovingSource(CheckZeroHorizon);
        }

        /// <summary>Editing prediction preserves the retained source position.</summary>
        [UnityTest]
        public IEnumerator SerializedLiveTuning_PreservesRawPosition()
        {
            return WithMovingSource(CheckRawPositionAfterEditingLimit);
        }

        /// <summary>A parented view remains at its local offset when its parent's prediction changes.</summary>
        [UnityTest]
        public IEnumerator SerializedLiveTuning_AttachmentFollowsEditedParent()
        {
            return WithMovingSource(CheckAttachmentAfterEditingLimit);
        }

        /// <summary>Repeated prediction edits allow fresh moving observations to keep advancing on screen.</summary>
        [UnityTest]
        public IEnumerator SerializedLiveTuning_DraggingLimitAllowsMotion()
        {
            return WithMovingSource(CheckMotionWhileEditingLimit);
        }

        private RealmSetup CreateRealmWithPlaybackDelay(float delay)
        {
            RealmSetup setup = CreateRealm();
            using (SerializedObject settings = new SerializedObject(setup))
            {
                settings.FindProperty("_bufferedPlayback").boolValue = true;
                settings.FindProperty("_playbackDelay").floatValue = delay;
                settings.ApplyModifiedPropertiesWithoutUndo();
            }

            setup.gameObject.SetActive(true);
            return setup;
        }

        private static IEnumerator WithMovingSource(Func<Realm, LiveTuningDetector, IEnumerator> test)
        {
            yield return new EnterPlayMode();
            using (Realm realm = new Realm())
            {
                UseSynchronousProcessing(realm);
                LiveTuningDetector source = new LiveTuningDetector();
                realm.ReferenceFrame = new ReferenceFrame
                {
                    Space = ReferenceSpace.Geographic,
                    Source = SpatialSetup.Source(realm, new Key("live tuning", TestKind, "serialized")),
                    UnityPosition = new Vector3(7, 2, -3),
                    UnityRotation = Quaternion.Euler(0, 15, 0)
                };
                SpatialSetup.For(realm).Timing.ClockReference = realm.ReferenceFrame.Source;
                realm.GetOrCreateAnchor("live tuning", source);
                double started = Time.realtimeSinceStartupAsDouble;
                for (int index = 0; index < 3; index++)
                {
                    yield return null;
                    source.Publish(Time.realtimeSinceStartupAsDouble - started);
                    realm.Update();
                }

                source.Publish(Time.realtimeSinceStartupAsDouble - started, 8, 45);
                realm.Update();
                yield return HoldSample(realm, 0.18);
                yield return test(realm, source);
            }
        }

        private static IEnumerator ComparePositionEdit(Realm realm, LiveTuningDetector source, string setting, float value)
        {
            // Act. Apply the same edit through serialized authoring and the public API.
            EditLiveTuning(source, setting, value);
            yield return HoldSample(realm, 0.12);

            // Assert
            Assert.That(Vector3.Distance(source.Edited.transform.position, source.Control.transform.position),
                Is.LessThan(0.001f));
        }

        private static IEnumerator CompareRotationEdit(Realm realm, LiveTuningDetector source)
        {
            // Act
            EditLiveTuning(source, "_rotationHalfLife", 0.06f);
            yield return HoldSample(realm, 0.12);

            // Assert
            Assert.That(Quaternion.Angle(source.Edited.transform.rotation, source.Control.transform.rotation),
                Is.LessThan(0.05f));
        }

        private static IEnumerator CheckHeldTargetAfterReducingLimit(Realm realm, LiveTuningDetector source)
        {
            // Arrange. Use a short position half-life to settle within the test window.
            EditLiveTuning(source, "_positionHalfLife", 0.08f);
            yield return HoldSample(realm, 0.2);

            // Act
            const float horizon = 0.03f;
            EditLiveTuning(source, "_maximumExtrapolation", horizon);
            yield return HoldSample(realm, 0.9);

            // Assert
            Double3 target = source.ObservedPosition + source.ObservedVelocity * horizon;
            Assert.That(Double3.Distance(FrameSource(realm).Position, target), Is.LessThan(0.1));
        }

        private static IEnumerator CheckPositionContinuity(Realm realm, LiveTuningDetector source)
        {
            // Arrange. Give the held sample another correction and measure the current smoothing error.
            source.Publish(source.ObservedTime.ElapsedSince(default(Timestamp)) + 0.01, 16, 45);
            realm.Update();
            Double3 before = FrameSource(realm).Position;
            float halfLife = source.Edited.GetComponent<Smoothing>().PositionHalfLife;
            float horizon = source.Edited.GetComponent<Extrapolation>().MaximumExtrapolation;
            Double3 target = source.ObservedPosition + source.ObservedVelocity * horizon;
            double error = Double3.Distance(before, target);
            double started = Time.realtimeSinceStartupAsDouble;

            // Act
            EditLiveTuning(source, "_positionHalfLife", 0.08f);
            realm.Update();
            Double3 after = FrameSource(realm).Position;

            // Assert
            double elapsed = Time.realtimeSinceStartupAsDouble - started;
            double normalProgress = error * Math.Log(2) * elapsed / halfLife;
            Assert.That(Double3.Distance(before, after), Is.LessThanOrEqualTo(0.01 + normalProgress));
            yield break;
        }

        private static IEnumerator CheckHeldRotationAfterTuning(Realm realm, LiveTuningDetector source)
        {
            // Arrange
            float horizon = source.Edited.GetComponent<Extrapolation>().MaximumExtrapolation;

            // Act
            EditLiveTuning(source, "_rotationHalfLife", 0.06f);
            yield return HoldSample(realm, 0.9);

            // Assert
            Assert.That(Quaternion.Angle(FrameSource(realm).Rotation, source.PredictedRotation(horizon)),
                Is.LessThan(0.1f));
        }

        private static IEnumerator CheckZeroHorizon(Realm realm, LiveTuningDetector source)
        {
            // Act
            EditLiveTuning(source, "_maximumExtrapolation", 0);
            yield return HoldSample(realm, 0.05);

            // Assert
            Assert.That(source.Edited.GetComponent<Extrapolation>().MaximumExtrapolation, Is.EqualTo(0.007f));
        }

        private static IEnumerator CheckRawPositionAfterEditingLimit(Realm realm, LiveTuningDetector source)
        {
            // Arrange
            Double3 observed = source.ObservedPosition;

            // Act
            EditLiveTuning(source, "_maximumExtrapolation", 0.03f);
            yield return HoldSample(realm, 0.12);

            // Assert
            Assert.That(source.Edited.GetComponent<Spatial>().Position, Is.EqualTo(observed));
        }

        private static IEnumerator CheckAttachmentAfterEditingLimit(Realm realm, LiveTuningDetector source)
        {
            // Act
            EditLiveTuning(source, "_maximumExtrapolation", 0.03f);
            yield return HoldSample(realm, 0.12);

            // Assert
            Vector3 expected = source.Edited.transform.TransformPoint(LiveTuningDetector.AttachmentOffset);
            Assert.That(Vector3.Distance(source.Attachment.transform.position, expected), Is.LessThan(0.001f));
        }

        private static IEnumerator CheckMotionWhileEditingLimit(Realm realm, LiveTuningDetector source)
        {
            // Arrange. Disable smoothing to measure whether new observations still progress.
            SetLiveTuningEnabled(source, false, false);
            yield return HoldSample(realm, 0.35);
            double started = Time.realtimeSinceStartupAsDouble;
            double sampleStarted = source.ObservedTime.ElapsedSince(default(Timestamp));
            Double3 initialPose = FrameSource(realm).Position;
            Double3 initialObservation = source.ObservedPosition;
            int index = 0;

            // Act
            do
            {
                yield return null;
                source.Publish(sampleStarted + Time.realtimeSinceStartupAsDouble - started, 8, 45);
                EditLiveTuning(source, "_maximumExtrapolation", index++ % 2 == 0 ? 0.24f : 0.25f);
                realm.Update();
            }
            while (Time.realtimeSinceStartupAsDouble - started < 0.12);

            // Assert
            double displayedTravel = Double3.Distance(FrameSource(realm).Position, initialPose);
            double observedTravel = Double3.Distance(source.ObservedPosition, initialObservation);
            Assert.That(displayedTravel, Is.GreaterThan(observedTravel * 0.5));
        }

        private static IEnumerator HoldSample(Realm realm, double seconds)
        {
            double deadline = Time.realtimeSinceStartupAsDouble + seconds;
            do
            {
                yield return null;
                realm.Update();
            }
            while (Time.realtimeSinceStartupAsDouble < deadline);
        }

        /// <summary>Compares serialized float controls with their corresponding public property setters.</summary>
        /// <param name="source">The paired ghosts receiving identical timestamped observations.</param>
        /// <param name="property">The serialized position, rotation or extrapolation setting to change.</param>
        /// <param name="value">The new setting applied to both authoring paths.</param>
        private static void EditLiveTuning(LiveTuningDetector source, string property, float value)
        {
            // Apply the same edit through Unity on one object and its public property on the other.
            bool extrapolation = property == "_maximumExtrapolation";
            Trait edited = extrapolation
                ? (Trait)source.Edited.GetComponent<Extrapolation>()
                : source.Edited.GetComponent<Smoothing>();
            using (SerializedObject settings = new SerializedObject(edited))
            {
                settings.FindProperty(property).floatValue = value;
                settings.ApplyModifiedPropertiesWithoutUndo();
            }

            if (property == "_maximumExtrapolation")
            {
                source.Control.GetComponent<Extrapolation>().MaximumExtrapolation = value;
            }
            else if (property == "_positionHalfLife")
            {
                source.Control.GetComponent<Smoothing>().PositionHalfLife = value;
            }
            else
            {
                source.Control.GetComponent<Smoothing>().RotationHalfLife = value;
            }
        }

        /// <summary>Compares the Inspector enabled toggle with the equivalent public component toggle.</summary>
        /// <param name="source">The paired ghosts being tuned.</param>
        /// <param name="extrapolation">True for Extrapolation; false for Smoothing.</param>
        /// <param name="enabled">The enabled state applied to both traits.</param>
        private static void SetLiveTuningEnabled(LiveTuningDetector source, bool extrapolation, bool enabled)
        {
            Trait edited = extrapolation
                ? (Trait)source.Edited.GetComponent<Extrapolation>()
                : source.Edited.GetComponent<Smoothing>();
            Trait control = extrapolation
                ? (Trait)source.Control.GetComponent<Extrapolation>()
                : source.Control.GetComponent<Smoothing>();
            using (SerializedObject settings = new SerializedObject(edited))
            {
                settings.FindProperty("m_Enabled").boolValue = enabled;
                settings.ApplyModifiedPropertiesWithoutUndo();
            }

            control.enabled = enabled;
        }

    }
}
