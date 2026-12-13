using System;
using System.Collections;
using System.Collections.Generic;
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
            /// <summary>Records observed discontinuities and differences between the two editing paths.</summary>
            internal readonly List<string> Deviations = new List<string>();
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
            /// <summary>The last source rotation.</summary>
            internal Quaternion ObservedRotation;
            /// <summary>The timestamp of the last source observation.</summary>
            internal Timestamp ObservedTime;
            /// <summary>The realtime timestamp captured before the last projection, in seconds.</summary>
            internal double LastProjectionStarted;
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

                var orientation = new ReferenceFrame { Space = ReferenceSpace.Geographic };
                orientation.SetGeographicRotation(_headingDegrees, 0, 0);
                ObservedRotation = orientation.Rotation;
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

        /// <summary>A zero visibility radius rejects startup before a Realm is exposed.</summary>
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
            Assert.That(setup.Realm, Is.Null);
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
            Assert.That(setup.Realm, Is.Null);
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

        /// <summary>
        /// Live serialized tuning preserves continuous presentation, matches public setters and converges without changing SDK
        /// observations or attachments.
        /// </summary>
        /// <returns>
        /// An iterator that advances moving geographic observations and held extrapolation samples in Play Mode.
        /// </returns>
        [UnityTest]
        public IEnumerator SerializedLiveTuning_MatchesPropertyEditsAndPreservesSharedPresentation()
        {
            // Arrange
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

                // Arrange. Build filter history before exercising live edits.
                for (int index = 0; index < 3; index++)
                {
                    yield return null;
                    source.Publish(Time.realtimeSinceStartupAsDouble - started);
                    SampleLiveTuning(realm, source, "Moving before tuning");
                }

                // Act. Change shared timing and tune the filters while samples are held and while they advance.
                yield return SampleSharedTimingTuning(realm, source, started);
                yield return SampleHeldTuning(realm, source);
                yield return DragLiveTuningWhileMoving(realm, source);
                yield return HoldLiveTuningSample(realm, source, 0.35);
                SampleTuningTarget(realm, source, source.Control.GetComponent<Extrapolation>().MaximumExtrapolation);
                SampleTuningTransition(realm, source, () => SetLiveTuningEnabled(source, false, true),
                    "Re-enabling smoothing");
                yield return HoldLiveTuningSample(realm, source, 0.35);
                SampleTuningTarget(realm, source, source.Control.GetComponent<Extrapolation>().MaximumExtrapolation);

                // Assert
                Assert.That(source.Deviations, Is.Empty);
            }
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

        private static IEnumerator SampleSharedTimingTuning(Realm realm, LiveTuningDetector source, double started)
        {
            // Let the held sample reach its prediction limit before checking shared timing edits.
            double heldReceiptBefore = Time.realtimeSinceStartupAsDouble;
            source.Publish(Time.realtimeSinceStartupAsDouble - started, 8, 45);
            double heldReceiptAfter = Time.realtimeSinceStartupAsDouble;
            SampleLiveTuning(realm, source, "Corrected observation");
            yield return HoldLiveTuningSample(realm, source, 0.18);
            // Use the held pose for tuning checks, so ordinary motion before the
            // prediction cap cannot be mistaken for movement caused by an edit.
            Timestamp automaticTime = SpatialSetup.For(realm).ProjectedTime.Value;
            double automaticCapturedAt = source.LastProjectionStarted;
            SampleTuningTransition(realm, source, () => SpatialSetup.For(realm).Timing.PredictionTime = 0.1f,
                "Editing shared timing during Play Mode with an explicit clock reference");
            Timestamp manualTime = SpatialSetup.For(realm).ProjectedTime.Value;
            double manualCapturedAt = source.LastProjectionStarted;
            double manualInterval = manualTime.ElapsedSince(source.ObservedTime) - (manualCapturedAt - heldReceiptBefore);
            RecordDeviation(source, manualInterval >= 0.1d - (heldReceiptAfter - heldReceiptBefore) - 0.002d
                && manualInterval <= 0.102d, "Shared manual interval");
            SpatialSetup.For(realm).Timing.PredictionTime = 0;
            SampleLiveTuning(realm, source, "Returning shared timing to automatic clock alignment");
            double baselineError = SpatialSetup.For(realm).ProjectedTime.Value.ElapsedSince(automaticTime)
                - (source.LastProjectionStarted - automaticCapturedAt);
            RecordDeviation(source, Math.Abs(baselineError) <= 0.005d, "Restored automatic clock baseline");
        }

        private static IEnumerator SampleHeldTuning(Realm realm, LiveTuningDetector source)
        {
            SampleTuningTransition(realm, source, () =>
            {
                EditLiveTuning(source, "_positionHalfLife", 0.1f);
                EditLiveTuning(source, "_positionHalfLife", 0.4f);
            }, "Coalescing edits restored before projection");
            SampleTuningTransition(realm, source, () => EditLiveTuning(source, "_positionHalfLife", 0.08f),
                "Changing positive position half-life");
            yield return HoldLiveTuningSample(realm, source, 0.25 + 8 * 0.08);
            SampleTuningTarget(realm, source, 0.15f, false);

            SampleTuningTransition(realm, source, () => EditLiveTuning(source, "_maximumExtrapolation", 0.03f),
                "Reducing the capped extrapolation horizon");
            yield return HoldLiveTuningSample(realm, source, 0.25 + 8 * 0.08);
            SampleTuningTarget(realm, source, 0.03f, false);
            SampleTuningTransition(realm, source, () => EditLiveTuning(source, "_rotationHalfLife", 0.06f),
                "Changing positive rotation half-life");
            yield return HoldLiveTuningSample(realm, source, 0.25 + 8 * 0.06);
            SampleTuningTarget(realm, source, 0.03f);

            // Send another packet with position and rotation error before testing modes that apply poses directly.
            source.Publish(source.ObservedTime.ElapsedSince(default(Timestamp)) + 0.01, 16, 90);
            SampleLiveTuning(realm, source, "Fresh correction before direct modes");
            SampleTuningTransition(realm, source, () =>
            {
                EditLiveTuning(source, "_positionHalfLife", 0);
                EditLiveTuning(source, "_rotationHalfLife", 0);
            }, "Zero half-lives preserve the displayed pose before settling");
            yield return HoldLiveTuningSample(realm, source, 0.35);
            SampleTuningTarget(realm, source, 0.03f);
            SampleTuningTransition(realm, source, () => EditLiveTuning(source, "_maximumExtrapolation", 0),
                "Clamping a zero horizon to the minimum prediction limit");
            yield return HoldLiveTuningSample(realm, source, 0.35);
            RecordDeviation(source, source.Edited.GetComponent<Extrapolation>().MaximumExtrapolation == 0.007f,
                "Minimum extrapolation horizon");
            SampleTuningTarget(realm, source, 0.007f);

            SampleTuningTransition(realm, source, () =>
            {
                EditLiveTuning(source, "_positionHalfLife", 0.4f);
                // Restore positive settings, then toggle each component separately.
                EditLiveTuning(source, "_rotationHalfLife", 0.4f);
                EditLiveTuning(source, "_maximumExtrapolation", 0.25f);
            }, "Restoring positive settings");
            yield return HoldLiveTuningSample(realm, source, 0.3);
            SampleTuningTransition(realm, source, () => SetLiveTuningEnabled(source, false, false),
                "Disabling smoothing with correction history");
            yield return HoldLiveTuningSample(realm, source, 0.35);
            SampleTuningTarget(realm, source, 0.25f);
            SampleTuningTransition(realm, source, () => SetLiveTuningEnabled(source, true, false),
                "Disabling extrapolation");
            yield return HoldLiveTuningSample(realm, source, 0.35);
            SampleTuningTarget(realm, source, 0);
            SampleTuningTransition(realm, source, () => SetLiveTuningEnabled(source, true, true),
                "Re-enabling extrapolation");
            yield return HoldLiveTuningSample(realm, source, 0.35);
            SampleTuningTarget(realm, source, 0.25f);
        }

        /// <summary>
        /// Rejects tuning jumps while allowing the old filter's ordinary progress during the elapsed projection interval.
        /// </summary>
        /// <param name="realm">The realm whose followed reference exposes absolute presentation.</param>
        /// <param name="source">The paired source holding an observation past its previous extrapolation cap.</param>
        /// <param name="edit">The equivalent serialized and public configuration edits.</param>
        /// <param name="context">The configuration change described by assertion failures.</param>
        private static void SampleTuningTransition(Realm realm, LiveTuningDetector source, Action edit, string context)
        {
            // Estimate how far the old settings can move the pose before applying the same edits in two ways.
            ReferenceFrame frame = realm.ReferenceFrame;
            Double3 position = frame.Position;
            Quaternion rotation = frame.Rotation;
            double previousProjection = source.LastProjectionStarted;
            Smoothing smoothing = source.Control.GetComponent<Smoothing>();
            Extrapolation extrapolation = source.Control.GetComponent<Extrapolation>();
            float positionHalfLife = smoothing.enabled ? smoothing.PositionHalfLife : 0;
            float rotationHalfLife = smoothing.enabled ? smoothing.RotationHalfLife : 0;
            float horizon = extrapolation.enabled ? extrapolation.MaximumExtrapolation : 0;
            Double3 target = source.ObservedPosition + source.ObservedVelocity * horizon;
            double positionError = Double3.Distance(position, target);
            double rotationError = RotationDistance(rotation, source.PredictedRotation(horizon));

            edit();
            SampleLiveTuning(realm, source, context);
            double elapsed = Time.realtimeSinceStartupAsDouble - previousProjection;
            // Use the starting error and decay rate to limit how far smoothing can move the pose.
            double positionProgress = positionHalfLife > 0 ? positionError * Math.Log(2) * elapsed / positionHalfLife : 0;
            double rotationProgress = rotationHalfLife > 0 ? rotationError * Math.Log(2) * elapsed / rotationHalfLife : 0;
            RecordDeviation(source, Double3.Distance(frame.Position, position) <= 0.01 + positionProgress,
                context + ": position discontinuity");
            double rotationDistance = RotationDistance(frame.Rotation, rotation);
            RecordDeviation(source, rotationDistance <= 0.1 + rotationProgress, context + ": rotation discontinuity");
        }

        /// <summary>Measures small orientation changes without float-dot rounding appearing as a tuning jump.</summary>
        /// <param name="first">The earlier public orientation.</param>
        /// <param name="second">The later public orientation.</param>
        /// <returns>The shortest normalized quaternion distance in degrees.</returns>
        private static double RotationDistance(Quaternion first, Quaternion second)
        {
            // Normalize the dot product before finding the shortest rotation. Opposite quaternion signs mean the same pose.
            double dot = (double)first.x * second.x + (double)first.y * second.y
                + (double)first.z * second.z + (double)first.w * second.w;
            double firstLength = (double)first.x * first.x + (double)first.y * first.y
                + (double)first.z * first.z + (double)first.w * first.w;
            double secondLength = (double)second.x * second.x + (double)second.y * second.y
                + (double)second.z * second.z + (double)second.w * second.w;
            return 2 * Math.Acos(Math.Min(1d, Math.Abs(dot) / Math.Sqrt(firstLength * secondLength))) * 180 / Math.PI;
        }

        /// <summary>
        /// Checks convergence to the held observation's requested cap after filter and tuning-transition time has elapsed.
        /// </summary>
        /// <param name="realm">The realm whose followed reference exposes absolute presentation.</param>
        /// <param name="source">The source whose original observation remains unchanged.</param>
        /// <param name="horizon">The expected capped extrapolation age, or zero for disabled extrapolation.</param>
        /// <param name="checkRotation">Whether the independent rotation channel has also been allowed to settle.</param>
        private static void SampleTuningTarget(
            Realm realm,
            LiveTuningDetector source,
            float horizon,
            bool checkRotation = true)
        {
            Double3 target = source.ObservedPosition + source.ObservedVelocity * horizon;
            SpatialSource frame = FrameSource(realm);
            RecordDeviation(source, Double3.Distance(frame.Position, target) < 0.1, "Tuned position convergence");
            RecordDeviation(source, !checkRotation || Quaternion.Angle(frame.Rotation, source.PredictedRotation(horizon)) < 0.1,
                "Tuned rotation convergence");
        }

        /// <summary>
        /// Checks that repeated horizon edits cannot freeze a reference receiving fresh 100 metre-per-second observations.
        /// </summary>
        /// <param name="realm">The isolated realm advanced once for each new observation.</param>
        /// <param name="source">The paired moving roots with smoothing disabled for this part of the scenario.</param>
        /// <returns>An iterator that keeps the slider moving across at least 120 milliseconds of source motion.</returns>
        private static IEnumerator DragLiveTuningWhileMoving(Realm realm, LiveTuningDetector source)
        {
            double started = Time.realtimeSinceStartupAsDouble;
            double sampleStarted = source.ObservedTime.ElapsedSince(default(Timestamp));
            Double3 position = FrameSource(realm).Position;
            Double3 observed = source.ObservedPosition;
            int index = 0;
            do
            {
                yield return null;
                source.Publish(sampleStarted + Time.realtimeSinceStartupAsDouble - started, 16, 90);
                EditLiveTuning(source, "_maximumExtrapolation", index++ % 2 == 0 ? 0.24f : 0.25f);
                SampleLiveTuning(realm, source, "Continuously dragging the horizon while moving");
            }
            while (Time.realtimeSinceStartupAsDouble - started < 0.12);

            double displayedTravel = Double3.Distance(FrameSource(realm).Position, position);
            double observedTravel = Double3.Distance(source.ObservedPosition, observed);
            RecordDeviation(source, displayedTravel > observedTravel * 0.5, "Movement during successive live edits");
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
                settings.ApplyModifiedProperties();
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
                settings.ApplyModifiedProperties();
            }

            control.enabled = enabled;
        }

        /// <summary>
        /// Advances one shared projection and checks parity, raw observation preservation and attachment coherence.
        /// </summary>
        /// <param name="realm">The isolated realm providing one projection timestamp for both ghosts.</param>
        /// <param name="source">The geographic source and its paired presentation roots.</param>
        /// <param name="context">The consumer action described if an assertion fails.</param>
        private static void SampleLiveTuning(Realm realm, LiveTuningDetector source, string context)
        {
            // Update both roots with the same reference and check that their source poses were not changed.
            source.LastProjectionStarted = Time.realtimeSinceStartupAsDouble;
            realm.Update();
            foreach (Ghost ghost in new[] { source.Edited, source.Control })
            {
                Spatial spatial = ghost.GetComponent<Spatial>();
                RecordDeviation(source, spatial.Position == source.ObservedPosition
                    && spatial.Rotation.Equals(source.ObservedRotation), context + ": observed pose changed");
                RecordDeviation(source, Nullable.Equals(spatial.PositionTime, source.ObservedTime)
                    && Nullable.Equals(spatial.RotationTime, source.ObservedTime), context + ": observed timestamps changed");
                RecordDeviation(source, spatial.HasVelocity && spatial.Velocity == source.ObservedVelocity
                    && spatial.HasAngularVelocity && spatial.AngularVelocity == LiveTuningDetector.AngularVelocity,
                    context + ": observed motion changed");
            }

            ReferenceFrame frame = realm.ReferenceFrame;
            SpatialSource projectedFrame = FrameSource(realm);
            // Check that the followed origin, unchanged twin and attached part use the same displayed reference pose.
            RecordDeviation(source, projectedFrame.IsAvailable
                && Double3.Distance(projectedFrame.Position, source.ObservedPosition) < 50, context + ": projected origin");
            RecordDeviation(source, Vector3.Distance(source.Edited.transform.position, frame.UnityPosition) < 0.001f
                && Quaternion.Angle(source.Edited.transform.rotation, frame.UnityRotation) < 0.05f,
                context + ": displayed origin");
            Vector3 attachment = source.Edited.transform.position
                + source.Edited.transform.rotation * LiveTuningDetector.AttachmentOffset;
            RecordDeviation(source, Vector3.Distance(source.Attachment.transform.position, attachment) < 0.001f
                && Quaternion.Angle(source.Attachment.transform.rotation, source.Edited.transform.rotation) < 0.05f,
                context + ": attachment pose");
            RecordDeviation(source, Vector3.Distance(source.Control.transform.position, source.Edited.transform.position)
                < 0.001f && Quaternion.Angle(source.Control.transform.rotation, source.Edited.transform.rotation) < 0.05f,
                context + ": serialized and public setters diverged");
        }

        /// <summary>Checks bounded presentation while the SDK holds an unchanged timestamped sample.</summary>
        /// <param name="realm">The isolated realm to advance.</param>
        /// <param name="source">The source whose latest observation remains unchanged.</param>
        /// <param name="seconds">The minimum elapsed real time to let extrapolation reach its cap.</param>
        /// <returns>An iterator that advances public Realm updates across Unity frames.</returns>
        private static IEnumerator HoldLiveTuningSample(Realm realm, LiveTuningDetector source, double seconds)
        {
            double deadline = Time.realtimeSinceStartupAsDouble + seconds;
            do
            {
                yield return null;
                SampleLiveTuning(realm, source, "Holding a timestamped observation");
            }
            while (Time.realtimeSinceStartupAsDouble < deadline);
        }

        private static void RecordDeviation(LiveTuningDetector source, bool matched, string context)
        {
            if (!matched)
            {
                source.Deviations.Add(context);
            }
        }
    }
}
