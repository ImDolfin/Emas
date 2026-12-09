using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.EditorTools;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Editor.Tests
{
    /// <summary>
    /// Verifies that Unity-authored settings produce the documented public runtime behavior.
    /// </summary>
    public sealed class InspectorTests
    {
        private sealed class SynchronousPlayback : IPlaybackStrategy
        {
            private readonly IPlaybackStrategy _inner;

            /// <summary>Wraps the current playback timing to select the synchronous spatial engine.</summary>
            /// <param name="inner">The configured strategy to preserve, or null for direct source time.</param>
            public SynchronousPlayback(IPlaybackStrategy inner)
            {
                _inner = inner;
            }

            /// <summary>Selects the presentation time used by the wrapped strategy.</summary>
            /// <param name="tick">The shared pre-playback target capture.</param>
            /// <returns>The wrapped selection, or source time when playback is null.</returns>
            public Timestamp? SelectTime(SpatialTick tick)
            {
                return _inner == null ? tick.SourceTime : _inner.SelectTime(tick);
            }
        }

        private sealed class DiagnosticsProbe : PresenceDetector
        {
            internal int Updates;

            internal Ghost Publish()
            {
                return GetOrCreate<Ghost>("diagnostic pose", TestKind);
            }

            /// <inheritdoc />
            protected override void OnUpdate()
            {
                Updates++;
            }
        }

        private sealed class InspectorProvider : MonoBehaviour, IDetectorProvider
        {
            internal Func<PresenceDetector> Factory;

            /// <summary>
            /// Creates the detector used by the authored prefab.
            /// </summary>
            /// <returns>The detector created by the configured test factory.</returns>
            public PresenceDetector CreateDetector()
            {
                return Factory();
            }
        }

        private sealed class InspectorGhost : Ghost
        {
            [SerializeField]
            private int _customValue = 7;
        }

        /// <summary>Represents an application-owned trait with an ordinary serialized setting.</summary>
        private sealed class InspectorTrait : Trait<int>
        {
            [SerializeField]
            private int _customValue = 7;

            /// <summary>Gets the setting authored through Unity serialization.</summary>
            /// <value>The application value retained independently of the trait's enabled state.</value>
            public int Value => _customValue;

            /// <summary>Applies an application value without depending on editor visibility.</summary>
            /// <param name="data">The new application value.</param>
            public override void Apply(int data)
            {
                _customValue = data;
            }
        }

        private sealed class PublishingDetector : PresenceDetector
        {
            /// <inheritdoc />
            protected override void OnStart()
            {
                GetOrCreate<InspectorGhost>("one", TestKind);
            }
        }

        private sealed class SpatialDetector : PresenceDetector
        {
            /// <inheritdoc />
            protected override void OnStart()
            {
                SpatialGhost ego = GetOrCreate<SpatialGhost>("ego", TestKind);
                ego.GetComponent<Spatial>().SetCartesianPosition(new Double3(1000000000.125, 0.0, 1000000000.375));
                SpatialGhost traffic = GetOrCreate<SpatialGhost>("traffic", TestKind);
                traffic.GetComponent<Spatial>().SetCartesianPosition(new Double3(1000000020.375, 0.0, 1000000000.375));
            }
        }

        /// <summary>
        /// Publishes coincident geographic roots so serialized and property tuning share one projection clock.
        /// </summary>
        private sealed class LiveTuningDetector : PresenceDetector
        {
            internal static readonly Vector3 AttachmentOffset = new Vector3(2, 0.5f, -1);
            internal static readonly Double3 AngularVelocity = new Double3(0, Math.PI / 6, 0);
            internal Ghost Edited;
            internal Ghost Control;
            internal Ghost Attachment;
            internal Double3 ObservedPosition;
            internal Double3 ObservedVelocity;
            internal Quaternion ObservedRotation;
            internal Timestamp ObservedTime;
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

        [RequireComponent(typeof(Spatial))]
        private sealed class SpatialGhost : Ghost
        {
        }

        private static readonly Kind TestKind = new Kind("authoring.entity");
        private readonly List<UnityEngine.Object> _objects = new List<UnityEngine.Object>();

        /// <summary>
        /// Releases authored objects and returns to Edit Mode even when a runtime assertion fails.
        /// </summary>
        /// <returns>An iterator that waits for Unity to finish releasing the scenario assets.</returns>
        [UnityTearDown]
        public IEnumerator TearDown()
        {
            foreach (UnityEngine.Object value in _objects)
            {
                if (value != null)
                {
                    UnityEngine.Object.DestroyImmediate(value);
                }
            }

            _objects.Clear();
            if (EditorApplication.isPlaying)
            {
                yield return new ExitPlayMode();
            }
        }

        /// <summary>
        /// Incomplete and duplicate inline rows identify the offending name or prefab before registration.
        /// </summary>
        [Test]
        public void SerializedBlueprint_RejectsInvalidVariants()
        {
            // Fix the table one step at a time so each check tests a separate error.
            ManifestationBlueprint blueprint = CreateBlueprint(null);
            GameObject prefab = new GameObject("row prefab");
            _objects.Add(prefab);
            SerializedObject serialized = new SerializedObject(blueprint);
            SerializedProperty rows = serialized.FindProperty("_variants");
            rows.arraySize = 1;
            serialized.ApplyModifiedPropertiesWithoutUndo();

            using (Realm realm = new Realm())
            {
                Assert.That(Assert.Throws<ArgumentException>(() =>
                    realm.RegisterManifestationBlueprint(blueprint)).Message,
                    Does.Contain("index 0").And.Contain("name"));

                rows.GetArrayElementAtIndex(0).FindPropertyRelative("_name").stringValue = "car";
                serialized.ApplyModifiedPropertiesWithoutUndo();
                Assert.That(Assert.Throws<ArgumentException>(() =>
                    realm.RegisterManifestationBlueprint(blueprint)).Message,
                    Does.Contain("car").And.Contain("prefab"));

                rows.GetArrayElementAtIndex(0).FindPropertyRelative("_prefab").objectReferenceValue = prefab;
                rows.arraySize = 2;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                Assert.That(Assert.Throws<ArgumentException>(() =>
                    realm.RegisterManifestationBlueprint(blueprint)).Message,
                    Does.Contain("index 1").And.Contain("duplicate"));

                rows.GetArrayElementAtIndex(1).FindPropertyRelative("_name").stringValue = "car_low";
                serialized.ApplyModifiedPropertiesWithoutUndo();
                Assert.DoesNotThrow(() => realm.RegisterManifestationBlueprint(blueprint));
            }
        }

        /// <summary>
        /// Inline rows retain their names and prefab references through serialization, reordering, removal and undo.
        /// </summary>
        [Test]
        public void SerializedBlueprint_InlineRowsSupportEditingAndUndo()
        {
            ManifestationBlueprint blueprint = CreateBlueprint(null);
            GameObject full = new GameObject("full");
            GameObject low = new GameObject("low");
            _objects.Add(full);
            _objects.Add(low);
            blueprint.Configure(TestKind, null, new[]
            {
                new ManifestationVariant("car", full),
                new ManifestationVariant("car_low", low)
            }, null);
            ManifestationBlueprint copy = CreateBlueprint(null);
            // Save and reload through Unity before editing rows to check saved data as well as Configure input.
            EditorUtility.CopySerialized(blueprint, copy);
            Assert.That(copy.ResolveViewPrefab(new Variant("car_low")), Is.SameAs(low));

            SerializedObject serialized = new SerializedObject(copy);
            SerializedProperty rows = serialized.FindProperty("_variants");
            rows.MoveArrayElement(1, 0);
            serialized.ApplyModifiedPropertiesWithoutUndo();
            Assert.That(copy.ResolveViewPrefab(new Variant("car")), Is.SameAs(full));
            Assert.That(copy.ResolveViewPrefab(new Variant("car_low")), Is.SameAs(low));

            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            rows.DeleteArrayElementAtIndex(0);
            // Remove one row, keep the other mapping, and check that one Undo restores it.
            serialized.ApplyModifiedProperties();
            Undo.FlushUndoRecordObjects();
            Undo.CollapseUndoOperations(group);
            Assert.That(copy.ResolveViewPrefab(new Variant("car_low")), Is.Null);
            Assert.That(copy.ResolveViewPrefab(new Variant("car")), Is.SameAs(full));
            Undo.PerformUndo();
            Assert.That(copy.ResolveViewPrefab(new Variant("car_low")), Is.SameAs(low));
            Undo.PerformRedo();
            Assert.That(copy.ResolveViewPrefab(new Variant("car_low")), Is.Null);
            Undo.ClearUndo(copy);
        }

        /// <summary>
        /// Prefab startup rejects an anchor without a provider before exposing a partially configured realm.
        /// </summary>
        [Test]
        public void AnchorWithoutProvider_FailsBeforeRealmCreation()
        {
            RealmSetup setup = CreateRealm();
            AnchorSetup anchor = setup.gameObject.AddComponent<AnchorSetup>();
            setup.gameObject.SetActive(true);

            InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => setup.StartRealm());
            Assert.That(error.Message, Does.Contain("IDetectorProvider"));
            Assert.That(setup.Realm, Is.Null);
            Assert.That(anchor.Anchor, Is.Null);
        }

        /// <summary>
        /// Realm presentation policy applies across Anchors through live automatic view requests, distance edits, Undo/Redo and
        /// restart.
        /// </summary>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator SerializedRealmBlueprint_AppliesAcrossAnchors()
        {
            yield return new EnterPlayMode();
            RealmSetup setup = CreateRealm();
            SetBlueprint(setup, CreateBlueprint("realm view"));
            CreateAnchor(setup, "first");
            CreateAnchor(setup, "second");
            CreateAnchor(setup, "third");
            SerializedObject serialized = new SerializedObject(setup);
            serialized.FindProperty("_automaticViews").boolValue = false;
            serialized.FindProperty("_limitPoseProcessing").boolValue = true;
            serialized.FindProperty("_poseProcessingDistance").doubleValue = 250;
            SerializedObject frameSettings = new SerializedObject(setup.gameObject.AddComponent<ReferenceFrameSetup>());
            frameSettings.FindProperty("_limitDistance").boolValue = true;
            frameSettings.FindProperty("_maxDistance").doubleValue = 2000;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            frameSettings.ApplyModifiedPropertiesWithoutUndo();
            setup.gameObject.SetActive(true);
            setup.StartRealm();
            setup.Realm.Update();

            foreach (string id in new[] { "first", "second", "third" })
            {
                Ghost ghost = (Ghost)setup.Realm.Query().InAnchor(id).Single();
                Assert.That(ghost.GetComponentInChildren<View>(true), Is.Null);
                Assert.That(SpatialSetup.For(ghost.Anchor.Realm).ProcessingDistance, Is.EqualTo(250));
            }

            Ghost manualGhost = (Ghost)setup.Realm.Query().InAnchor("first").Single();
            // Explicit view requests remain available while the Realm's automatic policy is off.
            Assert.That(manualGhost.IsAvailable, Is.True);
            Assert.That(manualGhost.GetComponentInChildren<View>(true), Is.Null);
            Assert.That(setup.Realm.Manifest(manualGhost).gameObject.name, Is.EqualTo("realm view"));
            View manualView = manualGhost.GetComponentInChildren<View>();
            serialized.Update();
            serialized.FindProperty("_automaticViews").boolValue = true;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            frameSettings.ApplyModifiedPropertiesWithoutUndo();
            yield return null;
            foreach (Ghost ghost in setup.Realm.Query())
            {
                Assert.That(ghost.GetComponentInChildren<View>().gameObject.name, Is.EqualTo("realm view"));
            }
            Assert.That(manualGhost.GetComponentInChildren<View>(), Is.SameAs(manualView));

            // Disable future requests, then attach another source while earlier views stay in place.
            serialized.Update();
            serialized.FindProperty("_automaticViews").boolValue = false;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            frameSettings.ApplyModifiedPropertiesWithoutUndo();
            yield return null;
            CreateAnchor(setup, "later");
            yield return null;
            Ghost later = (Ghost)setup.Realm.Query().InAnchor("later").Single();
            Assert.That(later.GetComponentInChildren<View>(true), Is.Null);
            Assert.That(manualGhost.GetComponentInChildren<View>(), Is.SameAs(manualView));
            serialized.Update();
            serialized.FindProperty("_automaticViews").boolValue = true;
            frameSettings.FindProperty("_maxDistance").doubleValue = 500;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            frameSettings.ApplyModifiedPropertiesWithoutUndo();
            yield return null;
            Assert.That(later.GetComponentInChildren<View>().gameObject.name, Is.EqualTo("realm view"));
            Assert.That(setup.Realm.ReferenceFrame.MaxDistance, Is.EqualTo(500));

            // Live distance authoring is independent of view requests and survives Undo, Redo and restart.
            Assert.That(SpatialSetup.For(setup.Realm).ProcessingDistance, Is.EqualTo(250));
            Undo.IncrementCurrentGroup();
            serialized.Update();
            serialized.FindProperty("_poseProcessingDistance").doubleValue = 125;
            serialized.ApplyModifiedProperties();
            Undo.FlushUndoRecordObjects();
            yield return null;
            Assert.That(SpatialSetup.For(setup.Realm).ProcessingDistance, Is.EqualTo(125));
            SpatialSetup.For(setup.Realm).ProcessingDistance = 90;
            setup.Realm.ReferenceFrame.MaxDistance = 400;
            yield return null;
            Assert.That(
                SpatialSetup.For(setup.Realm).ProcessingDistance,
                Is.EqualTo(90),
                "Unchanged authoring settings must preserve direct runtime Realm edits.");
            Assert.That(setup.Realm.ReferenceFrame.MaxDistance, Is.EqualTo(400));
            Undo.PerformUndo();
            yield return null;
            Assert.That(SpatialSetup.For(setup.Realm).ProcessingDistance, Is.EqualTo(250));
            Undo.PerformRedo();
            yield return null;
            Assert.That(SpatialSetup.For(setup.Realm).ProcessingDistance, Is.EqualTo(125));
            serialized.Update();
            serialized.FindProperty("_limitPoseProcessing").boolValue = false;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            frameSettings.ApplyModifiedPropertiesWithoutUndo();
            yield return null;
            Assert.That(SpatialSetup.For(setup.Realm).ProcessingDistance, Is.Null);
            serialized.Update();
            serialized.FindProperty("_limitPoseProcessing").boolValue = true;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            frameSettings.ApplyModifiedPropertiesWithoutUndo();
            yield return null;
            Assert.That(SpatialSetup.For(setup.Realm).ProcessingDistance, Is.EqualTo(125));
            setup.StopRealm();
            setup.StartRealm();
            Assert.That(SpatialSetup.For(setup.Realm).ProcessingDistance, Is.EqualTo(125));
            Undo.ClearUndo(setup);
        }

        /// <summary>Invalid Realm processing radii prevent startup before any source population is created.</summary>
        [Test]
        public void SerializedRealmProcessingDistance_ValidatesBeforeStartingSources()
        {
            RealmSetup setup = CreateRealm();
            CreateAnchor(setup, "limited processing");
            setup.gameObject.SetActive(true);
            using (SerializedObject settings = new SerializedObject(setup))
            {
                settings.FindProperty("_limitPoseProcessing").boolValue = true;
                foreach (double invalid in new[] { 0d, double.NaN, double.PositiveInfinity })
                {
                    settings.FindProperty("_poseProcessingDistance").doubleValue = invalid;
                    settings.ApplyModifiedPropertiesWithoutUndo();
                    Assert.That(Assert.Throws<InvalidOperationException>(() => setup.StartRealm()).Message,
                        Does.Contain("pose processing distance must be positive and finite"));
                    Assert.That(setup.Realm, Is.Null);
                }
            }
        }

        /// <summary>
        /// Authored coordinate axes reject ambiguous mappings before startup and configure projection once corrected.
        /// </summary>
        [Test]
        public void SerializedCoordinates_ValidateAndConfigureReference()
        {
            RealmSetup setup = CreateRealm();
            SerializedObject serialized = new SerializedObject(setup.gameObject.AddComponent<ReferenceFrameSetup>());
            SerializedProperty coordinates = serialized.FindProperty("_coordinates");
            coordinates.FindPropertyRelative("_right").intValue = (int)Axis.PositiveY;
            coordinates.FindPropertyRelative("_up").intValue = (int)Axis.NegativeY;
            coordinates.FindPropertyRelative("_forward").intValue = (int)Axis.PositiveX;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            setup.gameObject.SetActive(true);
            Assert.That(Assert.Throws<InvalidOperationException>(() => setup.StartRealm()).Message,
                Does.Contain("each source axis"));
            Assert.That(setup.Realm, Is.Null);

            coordinates.FindPropertyRelative("_up").intValue = (int)Axis.NegativeZ;
            // Fix the invalid axis, then check the resulting position and rotation after startup.
            serialized.ApplyModifiedPropertiesWithoutUndo();
            setup.StartRealm();
            ReferenceFrame frame = setup.Realm.ReferenceFrame;
            Assert.That(FrameProjection(setup.Realm).TryToUnityPosition(new Double3(2, 3, 5), out Vector3 position), Is.True);
            Assert.That(position, Is.EqualTo(new Vector3(3, -5, 2)));
            Assert.That(Quaternion.Angle(FrameProjection(setup.Realm).ToUnityRotation(Quaternion.AngleAxis(90, Vector3.forward)),
                Quaternion.AngleAxis(90, Vector3.up)), Is.LessThan(0.05f));
        }

        /// <summary>
        /// A manually authored geographic reference validates WGS84 fields and projects around that location.
        /// </summary>
        [Test]
        public void SerializedGeographicReference_ValidatesAndUsesWgs84Origin()
        {
            RealmSetup setup = CreateRealm();
            SerializedObject serialized = new SerializedObject(setup.gameObject.AddComponent<ReferenceFrameSetup>());
            serialized.FindProperty("_referenceSpace").intValue = (int)ReferenceSpace.Geographic;
            SerializedProperty geographic = serialized.FindProperty("_geographicPosition");
            geographic.FindPropertyRelative("_latitudeDegrees").doubleValue = 91;
            geographic.FindPropertyRelative("_longitudeDegrees").doubleValue = 90;
            geographic.FindPropertyRelative("_heightMeters").doubleValue = 100;
            serialized.FindProperty("_unityPosition").vector3Value = new Vector3(3, 4, 5);
            serialized.ApplyModifiedPropertiesWithoutUndo();
            setup.gameObject.SetActive(true);
            Assert.That(Assert.Throws<InvalidOperationException>(() => setup.StartRealm()).Message, Does.Contain("latitude"));
            Assert.That(setup.Realm, Is.Null);

            geographic.FindPropertyRelative("_latitudeDegrees").doubleValue = 0;
            // Retry with the same setup and check that its Unity placement offset is applied.
            serialized.ApplyModifiedPropertiesWithoutUndo();
            setup.StartRealm();
            ReferenceFrame frame = setup.Realm.ReferenceFrame;
            Assert.That(frame.Space, Is.EqualTo(ReferenceSpace.Geographic));
            Assert.That(
                FrameProjection(setup.Realm).TryToUnityPosition(new GeoPosition(0, 90, 102), out Vector3 position),
                Is.True);
            Assert.That(Vector3.Distance(position, new Vector3(3, 6, 5)), Is.LessThan(0.0001f));
        }

        /// <summary>
        /// A followed reference authored on the prefab projects distant double coordinates near the Unity origin.
        /// </summary>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator SerializedReferenceFrame_FollowsConfiguredGhost()
        {
            yield return new EnterPlayMode();
            RealmSetup setup = CreateRealm();
            AnchorSetup anchor = CreateAnchor(setup, "world");
            anchor.GetComponent<InspectorProvider>().Factory = () => new SpatialDetector();
            SerializedObject serialized = new SerializedObject(setup.gameObject.AddComponent<ReferenceFrameSetup>());
            serialized.FindProperty("_followGhost").boolValue = true;
            serialized.FindProperty("_referenceAnchorId").stringValue = "world";
            serialized.FindProperty("_referenceKind").FindPropertyRelative("_id").stringValue = TestKind.Id;
            serialized.FindProperty("_referenceEntityId").stringValue = "ego";
            serialized.ApplyModifiedPropertiesWithoutUndo();
            setup.gameObject.SetActive(true);
            setup.StartRealm();
            UseSynchronousProcessing(setup.Realm);
            setup.Realm.Update();

            IGhost ego;
            IGhost traffic;
            Assert.That(setup.Realm.TryGetGhost(new Key("world", TestKind, "ego"), out ego), Is.True);
            Assert.That(setup.Realm.TryGetGhost(new Key("world", TestKind, "traffic"), out traffic), Is.True);
            Assert.That(setup.Realm.ReferenceFrame.Source, Is.SameAs(SpatialSetup.Source(setup.Realm, ego.Key)));
            Assert.That(FrameSource(setup.Realm).IsAvailable, Is.True);
            Assert.That(((Ghost)ego).transform.position.sqrMagnitude, Is.LessThan(0.000001f));
            Assert.That(((Ghost)traffic).transform.position.x, Is.EqualTo(20.25f).Within(0.0001f));

            ISpatialSource firstSource = setup.Realm.ReferenceFrame.Source;
            setup.StopRealm();
            setup.StartRealm();
            UseSynchronousProcessing(setup.Realm);
            setup.Realm.Update();
            Assert.That(setup.Realm.ReferenceFrame.Source, Is.Not.SameAs(firstSource));
            Assert.That(setup.Realm.ReferenceFrame.Source,
                Is.SameAs(SpatialSetup.Source(setup.Realm, new Key("world", TestKind, "ego"))));
            Assert.That(FrameSource(setup.Realm).IsAvailable, Is.True);
        }

        /// <summary>
        /// An empty authored target waits for runtime selection and preserves frame settings and views when the target changes.
        /// </summary>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator SerializedReferenceFrame_WaitsForRuntimeTarget()
        {
            yield return new EnterPlayMode();
            RealmSetup setup = CreateRealm();
            SetBlueprint(setup, CreateBlueprint("runtime reference view"));
            AnchorSetup anchor = CreateAnchor(setup, "world");
            anchor.GetComponent<InspectorProvider>().Factory = () => new SpatialDetector();
            SerializedObject serialized = new SerializedObject(setup.gameObject.AddComponent<ReferenceFrameSetup>());
            serialized.FindProperty("_followGhost").boolValue = true;
            serialized.FindProperty("_unityPosition").vector3Value = new Vector3(5, 6, 7);
            serialized.FindProperty("_unityRotation").quaternionValue = Quaternion.AngleAxis(90, Vector3.up);
            serialized.FindProperty("_followRotation").boolValue = false;
            serialized.FindProperty("_limitDistance").boolValue = true;
            serialized.FindProperty("_maxDistance").doubleValue = 100;
            SerializedProperty coordinates = serialized.FindProperty("_coordinates");
            coordinates.FindPropertyRelative("_right").intValue = (int)Axis.PositiveX;
            coordinates.FindPropertyRelative("_up").intValue = (int)Axis.PositiveZ;
            coordinates.FindPropertyRelative("_forward").intValue = (int)Axis.PositiveY;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            setup.gameObject.SetActive(true);
            setup.StartRealm();
            Realm realm = setup.Realm;
            UseSynchronousProcessing(realm);
            realm.Update();

            ReferenceFrame frame = realm.ReferenceFrame;
            Assert.That(frame.Source, Is.Null);
            Assert.That(frame.HasPosition, Is.False);
            Assert.That(FrameSource(realm).IsAvailable, Is.False);
            Assert.That(realm.Query().Count, Is.EqualTo(2));
            Assert.That(realm.TryGetGhost(new Key("world", TestKind, "ego"), out IGhost ego), Is.True);
            Assert.That(realm.TryGetGhost(new Key("world", TestKind, "traffic"), out IGhost traffic), Is.True);
            Ghost trafficRoot = (Ghost)traffic;
            Assert.That(trafficRoot.GetComponent<Spatial>().IsInRange, Is.False);
            Assert.That(trafficRoot.GetComponentInChildren<View>(true), Is.Null);

            // Choose a reference after startup and check that the frame and views are reused.
            frame.Source = SpatialSetup.Source(realm, ego.Key);
            realm.Update();
            Assert.That(FrameSource(realm).IsAvailable, Is.True);
            Assert.That(Vector3.Distance(trafficRoot.transform.position, new Vector3(5, 6, -13.25f)), Is.LessThan(0.0001f));
            View view = trafficRoot.GetComponentInChildren<View>(true);
            Assert.That(view, Is.Not.Null);
            Assert.That(
                FrameProjection(setup.Realm).TryToUnityPosition(
                    FrameSource(realm).Position + new Double3(0, 0, 1),
                    out Vector3 up),
                Is.True);
            Assert.That(Vector3.Distance(up, new Vector3(5, 7, 7)), Is.LessThan(0.0001f));
            Assert.That(
                FrameProjection(setup.Realm).TryToUnityPosition(
                    FrameSource(realm).Position + new Double3(101, 0, 0),
                    out Vector3 outside),
                Is.False);

            frame.Source = SpatialSetup.Source(realm, traffic.Key);
            // Switch the reference and check that the frame keeps its placement and range settings.
            realm.Update();
            Assert.That(realm.ReferenceFrame, Is.SameAs(frame));
            Assert.That(Vector3.Distance(trafficRoot.transform.position, frame.UnityPosition), Is.LessThan(0.0001f));
            Assert.That(trafficRoot.GetComponentInChildren<View>(true), Is.SameAs(view));

            ISpatialSource runtimeOverride = frame.Source;
            setup.StopRealm();
            setup.StartRealm();
            UseSynchronousProcessing(setup.Realm);
            setup.Realm.Update();
            // A runtime override is retained; its application chooses a source from the replacement Realm.
            Assert.That(setup.Realm.ReferenceFrame.Source, Is.SameAs(runtimeOverride));
            Assert.That(setup.Realm.ReferenceFrame.HasPosition, Is.False);
            frame.Source = SpatialSetup.Source(setup.Realm, new Key("world", TestKind, "traffic"));
            setup.Realm.Update();
            Assert.That(FrameSource(setup.Realm).IsAvailable, Is.True);
        }

        /// <summary>
        /// A nonempty authored target still requires a complete identity and can start after its missing fields are supplied.
        /// </summary>
        [Test]
        public void SerializedReferenceFrame_ConfiguredTargetRequiresAnchorAndKind()
        {
            RealmSetup setup = CreateRealm();
            SerializedObject serialized = new SerializedObject(setup.gameObject.AddComponent<ReferenceFrameSetup>());
            serialized.FindProperty("_referenceSpace").intValue = (int)ReferenceSpace.Geographic;
            serialized.FindProperty("_followGhost").boolValue = true;
            serialized.FindProperty("_referenceEntityId").stringValue = "ego";
            serialized.ApplyModifiedPropertiesWithoutUndo();
            setup.gameObject.SetActive(true);
            Assert.That(Assert.Throws<InvalidOperationException>(() => setup.StartRealm()).Message,
                Does.Contain("Anchor, Kind and entity identity"));
            Assert.That(setup.Realm, Is.Null);

            serialized.FindProperty("_referenceAnchorId").stringValue = "world";
            serialized.FindProperty("_referenceKind._id").stringValue = TestKind.Id;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            setup.StartRealm();
            Assert.That(
                setup.Realm.ReferenceFrame.Source,
                Is.SameAs(SpatialSetup.Source(setup.Realm, new Key("world", TestKind, "ego"))));
            Assert.That(setup.Realm.ReferenceFrame.HasPosition, Is.False);
        }

        /// <summary>Colocated Realm and Anchor frames select distinct hosts and release only their own registrations.</summary>
        /// <returns>An iterator entering Play Mode for component enable and disable callbacks.</returns>
        [UnityTest]
        public IEnumerator ReferenceFrameComponents_SelectDistinctHostsAndPreserveRegistrationOwnership()
        {
            yield return new EnterPlayMode();
            {
                RealmSetup setup = CreateRealm();
                InspectorProvider provider = setup.gameObject.AddComponent<InspectorProvider>();
                provider.Factory = () => new PublishingDetector();
                AnchorSetup anchor = setup.gameObject.AddComponent<AnchorSetup>();
                using (SerializedObject settings = new SerializedObject(anchor))
                {
                    settings.FindProperty("_anchorId").stringValue = "combined hosts";
                    settings.ApplyModifiedPropertiesWithoutUndo();
                }
                ReferenceFrameSetup outer = setup.gameObject.AddComponent<ReferenceFrameSetup>();
                ReferenceFrameSetup local = setup.gameObject.AddComponent<ReferenceFrameSetup>();
                setup.gameObject.SetActive(true);

                // Both automatic targets select the Realm; choose Anchor explicitly to separate them.
                Assert.That(Assert.Throws<InvalidOperationException>(() => setup.StartRealm()).Message,
                    Does.Contain("one enabled ReferenceFrameSetup"));
                Assert.That(setup.Realm, Is.Null);
                using (SerializedObject settings = new SerializedObject(local))
                {
                    settings.FindProperty("_target").intValue = (int)ReferenceFrameTarget.Anchor;
                    settings.ApplyModifiedPropertiesWithoutUndo();
                }
                setup.StartRealm();
                setup.Realm.Update();
                Assert.That(setup.Realm.ReferenceFrame, Is.SameAs(outer.Frame));
                Assert.That(anchor.Anchor.ReferenceFrame, Is.SameAs(local.Frame));

                local.enabled = false;
                Assert.That(anchor.Anchor.ReferenceFrame, Is.Null);
                Assert.That(setup.Realm.ReferenceFrame, Is.SameAs(outer.Frame));
                local.enabled = true;
                outer.enabled = false;
                Assert.That(setup.Realm.ReferenceFrame, Is.Null);
                Assert.That(anchor.Anchor.ReferenceFrame, Is.SameAs(local.Frame));

                setup.StopRealm();
                setup.StartRealm();
                Assert.That(setup.Realm.ReferenceFrame, Is.Null);
                Assert.That(anchor.Anchor.ReferenceFrame, Is.SameAs(local.Frame));
            }
        }

        /// <summary>
        /// Opening the pose debugger and overlay, activating its Scene tool and changing selection leave an explicitly managed
        /// Realm and its observed pose untouched.
        /// </summary>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator DiagnosticsAndOverlay_ObserveWithoutAdvancingTracking()
        {
            // Update the Realm manually so an extra update from the Editor can be detected.
            yield return new EnterPlayMode();
            using (Realm realm = new Realm())
            {
                DiagnosticsProbe detector = new DiagnosticsProbe();
                realm.GetOrCreateAnchor("passive", detector);
                Ghost ghost = detector.Publish();
                Spatial spatial = ghost.gameObject.AddComponent<Spatial>();
                spatial.SetCartesianPosition(new Double3(10, 20, 30), new Timestamp(1000, 0));
                UnityEngine.Object[] previousSelection = Selection.objects;
                Emas.Editor.PoseTool tool = ScriptableObject.CreateInstance<Emas.Editor.PoseTool>();
                HashSet<GameObject> sceneObjects = new HashSet<GameObject>(FindApplicationSceneObjects());
                Emas.Editor.DiagnosticsWindow window = ScriptableObject.CreateInstance<Emas.Editor.DiagnosticsWindow>();
                try
                {
                    Emas.Editor.RealmOverlay overlay = new Emas.Editor.RealmOverlay();
                    window.rootVisualElement.Add(overlay.CreatePanelContent());
                    Selection.activeGameObject = ghost.gameObject;
                    // Activate the Scene tool and pin the root before clearing selection.
                    ToolManager.SetActiveTool(tool);
                    Assert.That(ToolManager.activeToolType, Is.EqualTo(typeof(Emas.Editor.PoseTool)));
                    using (SerializedObject settings = new SerializedObject(tool))
                    {
                        settings.FindProperty("_pinnedGhost").objectReferenceValue = ghost;
                        settings.ApplyModifiedPropertiesWithoutUndo();
                    }
                    Selection.objects = new UnityEngine.Object[0];
                    if (SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Null)
                    {
                        window.ShowUtility();
                        window.Repaint();
                    }
                    yield return null;
                    yield return null;
                    // Let the UI repaint, then check that it did not read sources, move roots or create scene objects.
                    Assert.That(detector.Updates, Is.Zero);
                    Assert.That(realm.Anchors.Count, Is.EqualTo(1));
                    // Graphics-backed Scene handles lazily create hidden editor meshes.
                    // The debugger must not create application scene objects or advance tracking.
                    Assert.That(FindApplicationSceneObjects(), Is.SubsetOf(sceneObjects));
                    Assert.That(spatial.Position, Is.EqualTo(new Double3(10, 20, 30)));
                    Assert.That(ghost.transform.position, Is.EqualTo(Vector3.zero));
                    Assert.That(
                        ToolManager.activeToolType,
                        Is.EqualTo(typeof(Emas.Editor.PoseTool)),
                        "Pinned inspection remains active after selection changes.");
                }
                finally
                {
                    if (ToolManager.activeToolType == typeof(Emas.Editor.PoseTool))
                    {
                        // Restore the previous Editor tool before destroying this test's tool.
                        ToolManager.RestorePreviousTool();
                    }
                    Selection.objects = previousSelection;
                    UnityEngine.Object.DestroyImmediate(tool);
                    if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                    {
                        UnityEngine.Object.DestroyImmediate(window);
                    }
                    else
                    {
                        window.Close();
                    }
                }
            }
        }

        /// <summary>
        /// Authored visibility radii and playback delays reject invalid values before startup and pass valid shared timing to
        /// the Realm.
        /// </summary>
        [Test]
        public void SerializedVisibilityRange_RequiresPositiveFiniteSharedUnits()
        {
            // Check that invalid visibility settings prevent the Realm from starting.
            RealmSetup setup = CreateRealm();
            SerializedObject settings = new SerializedObject(setup);
            SerializedObject frameSettings = new SerializedObject(setup.gameObject.AddComponent<ReferenceFrameSetup>());
            frameSettings.FindProperty("_limitDistance").boolValue = true;
            frameSettings.FindProperty("_maxDistance").doubleValue = 0;
            settings.ApplyModifiedPropertiesWithoutUndo();
            frameSettings.ApplyModifiedPropertiesWithoutUndo();
            setup.gameObject.SetActive(true);
            Assert.That(Assert.Throws<InvalidOperationException>(() => setup.StartRealm()).Message,
                Does.Contain("positive and finite"));
            Assert.That(setup.Realm, Is.Null);

            settings.Update();
            frameSettings.FindProperty("_maxDistance").doubleValue = double.PositiveInfinity;
            settings.ApplyModifiedPropertiesWithoutUndo();
            frameSettings.ApplyModifiedPropertiesWithoutUndo();
            Assert.That(Assert.Throws<InvalidOperationException>(() => setup.StartRealm()).Message,
                Does.Contain("positive and finite"));
            Assert.That(setup.Realm, Is.Null);

            settings.Update();
            frameSettings.FindProperty("_maxDistance").doubleValue = 100;
            // Fix the range, then check invalid playback delays using the same setup.
            foreach (float invalidDelay in new[] { -0.1f, float.NaN })
            {
                settings.FindProperty("_playbackDelay").floatValue = invalidDelay;
                settings.ApplyModifiedPropertiesWithoutUndo();
                frameSettings.ApplyModifiedPropertiesWithoutUndo();
                Assert.That(Assert.Throws<InvalidOperationException>(() => setup.StartRealm()).Message,
                    Does.Contain("playback delay"));
                Assert.That(setup.Realm, Is.Null);
            }

            settings.FindProperty("_bufferedPlayback").boolValue = true;
            settings.FindProperty("_playbackDelay").floatValue = 0.1f;
            // Start successfully and check that the Realm uses the delay saved through Unity.
            settings.ApplyModifiedPropertiesWithoutUndo();
            frameSettings.ApplyModifiedPropertiesWithoutUndo();
            setup.StartRealm();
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
                // Move the source first so the filters have history, then stop source updates before editing settings.
                for (int index = 0; index < 3; index++)
                {
                    yield return null;
                    source.Publish(Time.realtimeSinceStartupAsDouble - started);
                    AssertLiveTuningUpdate(realm, source, "Moving before tuning");
                }

                // Hold a corrected sample past the prediction limit so motion cannot hide a jump caused by an edit.
                double heldReceiptBefore = Time.realtimeSinceStartupAsDouble;
                source.Publish(Time.realtimeSinceStartupAsDouble - started, 8, 45);
                double heldReceiptAfter = Time.realtimeSinceStartupAsDouble;
                AssertLiveTuningUpdate(realm, source, "Corrected observation");
                yield return HoldLiveTuningSample(realm, source, 0.18);
                // Use the held pose for tuning checks, so ordinary motion before the
                // prediction cap cannot be mistaken for movement caused by an edit.
                Timestamp automaticTime = SpatialSetup.For(realm).ProjectedTime.Value;
                double automaticCapturedAt = source.LastProjectionStarted;
                AssertContinuousLiveTuning(realm, source, () => SpatialSetup.For(realm).Timing.PredictionTime = 0.1f,
                    "Editing shared timing during Play Mode with an explicit clock reference");
                Assert.That(SpatialSetup.For(realm).Timing.PredictionTime, Is.EqualTo(0.1f));
                Timestamp manualTime = SpatialSetup.For(realm).ProjectedTime.Value;
                double manualCapturedAt = source.LastProjectionStarted;
                double manualInterval = manualTime.ElapsedSince(source.ObservedTime) - (manualCapturedAt - heldReceiptBefore);
                Assert.That(manualInterval, Is.InRange(0.1d - (heldReceiptAfter - heldReceiptBefore) - 0.002d, 0.102d),
                    "The independent timing edit must select the shared manual interval.");
                SpatialSetup.For(realm).Timing.PredictionTime = 0;
                AssertLiveTuningUpdate(realm, source, "Returning shared timing to automatic clock alignment");
                Assert.That(
                    SpatialSetup.For(realm).ProjectedTime.Value.ElapsedSince(automaticTime)
                        - (source.LastProjectionStarted - automaticCapturedAt),
                    Is.EqualTo(0d).Within(0.005d),
                    "Zero must restore the original automatic clock baseline.");

                AssertContinuousLiveTuning(realm, source, () =>
                {
                    EditLiveTuning(source, "_positionHalfLife", 0.1f);
                    EditLiveTuning(source, "_positionHalfLife", 0.4f);
                }, "Coalescing edits restored before projection");
                AssertContinuousLiveTuning(realm, source, () => EditLiveTuning(source, "_positionHalfLife", 0.08f),
                    "Changing positive position half-life");
                yield return HoldLiveTuningSample(realm, source, 0.25 + 8 * 0.08);
                AssertLiveTuningTarget(realm, source, 0.15f, false);

                AssertContinuousLiveTuning(realm, source, () => EditLiveTuning(source, "_maximumExtrapolation", 0.03f),
                    "Reducing the capped extrapolation horizon");
                yield return HoldLiveTuningSample(realm, source, 0.25 + 8 * 0.08);
                AssertLiveTuningTarget(realm, source, 0.03f, false);
                AssertContinuousLiveTuning(realm, source, () => EditLiveTuning(source, "_rotationHalfLife", 0.06f),
                    "Changing positive rotation half-life");
                yield return HoldLiveTuningSample(realm, source, 0.25 + 8 * 0.06);
                AssertLiveTuningTarget(realm, source, 0.03f);

                // Send another packet with position and rotation error before testing modes that apply poses directly.
                source.Publish(source.ObservedTime.ElapsedSince(default(Timestamp)) + 0.01, 16, 90);
                AssertLiveTuningUpdate(realm, source, "Fresh correction before direct modes");
                AssertContinuousLiveTuning(realm, source, () =>
                {
                    EditLiveTuning(source, "_positionHalfLife", 0);
                    EditLiveTuning(source, "_rotationHalfLife", 0);
                }, "Zero half-lives preserve the displayed pose before settling");
                yield return HoldLiveTuningSample(realm, source, 0.35);
                AssertLiveTuningTarget(realm, source, 0.03f);
                AssertContinuousLiveTuning(realm, source, () => EditLiveTuning(source, "_maximumExtrapolation", 0),
                    "Clamping a zero horizon to the minimum prediction limit");
                yield return HoldLiveTuningSample(realm, source, 0.35);
                Assert.That(source.Edited.GetComponent<Extrapolation>().MaximumExtrapolation, Is.EqualTo(0.007f));
                AssertLiveTuningTarget(realm, source, 0.007f);

                AssertContinuousLiveTuning(realm, source, () =>
                {
                    EditLiveTuning(source, "_positionHalfLife", 0.4f);
                    // Restore positive settings, then toggle each component separately.
                    EditLiveTuning(source, "_rotationHalfLife", 0.4f);
                    EditLiveTuning(source, "_maximumExtrapolation", 0.25f);
                }, "Restoring positive settings");
                yield return HoldLiveTuningSample(realm, source, 0.3);
                AssertContinuousLiveTuning(realm, source, () => SetLiveTuningEnabled(source, false, false),
                    "Disabling smoothing with correction history");
                yield return HoldLiveTuningSample(realm, source, 0.35);
                AssertLiveTuningTarget(realm, source, 0.25f);
                AssertContinuousLiveTuning(realm, source, () => SetLiveTuningEnabled(source, true, false),
                    "Disabling extrapolation");
                yield return HoldLiveTuningSample(realm, source, 0.35);
                AssertLiveTuningTarget(realm, source, 0);
                AssertContinuousLiveTuning(realm, source, () => SetLiveTuningEnabled(source, true, true),
                    "Re-enabling extrapolation");
                yield return HoldLiveTuningSample(realm, source, 0.35);
                AssertLiveTuningTarget(realm, source, 0.25f);

                // Edit sliders repeatedly and check that both moving and held input stay smooth.
                yield return DragLiveTuningWhileMoving(realm, source);
                yield return HoldLiveTuningSample(realm, source, 0.35);
                AssertLiveTuningTarget(realm, source, source.Control.GetComponent<Extrapolation>().MaximumExtrapolation);
                AssertContinuousLiveTuning(realm, source, () => SetLiveTuningEnabled(source, false, true),
                    "Re-enabling smoothing");
                yield return HoldLiveTuningSample(realm, source, 0.35);
                AssertLiveTuningTarget(realm, source, source.Control.GetComponent<Extrapolation>().MaximumExtrapolation);
            }
        }

        /// <summary>
        /// Ghost authoring defers component-card changes until after Inspector creation while settings and component edits
        /// retain Undo.
        /// </summary>
        /// <returns>An iterator that waits for delayed editor visibility updates after component changes.</returns>
        [UnityTest]
        public IEnumerator GhostAuthoring_HidesOwnedTraitsAndKeepsSettingsEditable()
        {
            GameObject root = new GameObject("ghost authoring");
            _objects.Add(root);
            root.SetActive(false);
            Spatial spatial = root.AddComponent<Spatial>();
            Smoothing smoothing = root.AddComponent<Smoothing>();
            Extrapolation extrapolation = root.AddComponent<Extrapolation>();
            InspectorTrait custom = root.AddComponent<InspectorTrait>();
            smoothing.enabled = false;
            extrapolation.enabled = false;
            custom.enabled = false;
            smoothing.hideFlags = HideFlags.DontUnloadUnusedAsset;
            yield return WaitForTraitVisibility(root, false);

            // Add a Ghost and check that traits move into its Inspector without changing other component flags.
            InspectorGhost ghost = root.AddComponent<InspectorGhost>();
            UnityEditor.Editor inspector = null;
            try
            {
                inspector = UnityEditor.Editor.CreateEditor(ghost);
                Assert.That(smoothing.hideFlags, Is.EqualTo(HideFlags.DontUnloadUnusedAsset),
                    "Creating an Inspector must not rebuild its component cards " +
                    "before Unity finishes creating the editor list.");
                AssertGhostAuthoringMetadata(ghost);
                yield return WaitForTraitVisibility(root, true);
                Assert.That(ghost.Traits, Is.EquivalentTo(new Trait[] { smoothing, extrapolation, custom }));
                Assert.That(spatial.hideFlags & HideFlags.HideInInspector, Is.EqualTo(HideFlags.None));
                Assert.That(smoothing.hideFlags & HideFlags.DontUnloadUnusedAsset, Is.EqualTo(HideFlags.DontUnloadUnusedAsset));
                AssertTraitSettingsSupportUndo(smoothing, extrapolation, custom);

                Undo.DestroyObjectImmediate(custom);
                // Undo component changes and check that the trait list and visibility update without enabling traits.
                Assert.That(ghost.Traits, Is.EquivalentTo(new Trait[] { smoothing, extrapolation }));
                custom = Undo.AddComponent<InspectorTrait>(root);
                custom.enabled = false;
                yield return WaitForTraitVisibility(root, true);
                Assert.That(ghost.Traits, Has.Member(custom));
                Assert.That(custom.enabled, Is.False);

                UnityEngine.Object.DestroyImmediate(inspector);
                inspector = null;
                Undo.DestroyObjectImmediate(ghost);
                // Remove the Ghost and check that its remaining traits can be inspected again.
                yield return WaitForTraitVisibility(root, false);
                Assert.That(smoothing.hideFlags, Is.EqualTo(HideFlags.DontUnloadUnusedAsset));

                ghost = Undo.AddComponent<InspectorGhost>(root);
                yield return WaitForTraitVisibility(root, true);
                Assert.That(ghost.Traits, Is.EquivalentTo(new Trait[] { smoothing, extrapolation, custom }));
                Assert.That(smoothing.hideFlags, Is.EqualTo(HideFlags.DontUnloadUnusedAsset | HideFlags.HideInInspector));
                Assert.That(spatial.hideFlags & HideFlags.HideInInspector, Is.EqualTo(HideFlags.None));
                Assert.That(smoothing.enabled, Is.True);
                Assert.That(extrapolation.enabled, Is.True);
                Assert.That(custom.enabled, Is.False);
            }
            finally
            {
                if (inspector != null)
                {
                    UnityEngine.Object.DestroyImmediate(inspector);
                }

                Undo.ClearUndo(root);
                foreach (Component component in root.GetComponents<Component>())
                {
                    Undo.ClearUndo(component);
                }
            }
        }

        /// <summary>
        /// Multi-object strategy layout keeps compatible settings editable and hides fields belonging to different models.
        /// </summary>
        [Test]
        public void ExtrapolationAuthoring_MultiObjectLayoutKeepsCompatibleSettingsEditable()
        {
            GameObject first = new GameObject("first strategy root");
            GameObject second = new GameObject("second strategy root");
            _objects.Add(first);
            _objects.Add(second);
            first.SetActive(false);
            second.SetActive(false);
            Extrapolation firstExtrapolation = first.AddComponent<Extrapolation>();
            Extrapolation secondExtrapolation = second.AddComponent<Extrapolation>();
            firstExtrapolation.Strategy = new SingerExtrapolation { ManeuverTimeConstant = 0.35f };
            secondExtrapolation.Strategy = new SingerExtrapolation { ManeuverTimeConstant = 0.8f };
            ExtrapolationStrategyDrawer drawer = new ExtrapolationStrategyDrawer();

            using (SerializedObject settings = new SerializedObject(
                new UnityEngine.Object[] { firstExtrapolation, secondExtrapolation }))
            using (SerializedObject single = new SerializedObject(firstExtrapolation))
            {
                SerializedProperty strategy = settings.FindProperty("_strategy");
                float singleHeight = drawer.GetPropertyHeight(single.FindProperty("_strategy"), GUIContent.none);
                Assert.That(singleHeight, Is.GreaterThan(EditorGUIUtility.singleLineHeight));
                Assert.That(drawer.GetPropertyHeight(strategy, GUIContent.none), Is.EqualTo(singleHeight));
                Assert.That(strategy.FindPropertyRelative("_maneuverTimeConstant").hasMultipleDifferentValues, Is.True);

                secondExtrapolation.Strategy = new NoExtrapolation();
                // Hide settings for different strategy types, but allow edits when only their values differ.
                settings.Update();
                strategy = settings.FindProperty("_strategy");
                Assert.That(drawer.GetPropertyHeight(strategy, GUIContent.none), Is.EqualTo(EditorGUIUtility.singleLineHeight));

                secondExtrapolation.Strategy = new SingerExtrapolation { ManeuverTimeConstant = 0.6f };
                settings.Update();
                Assert.That(drawer.GetPropertyHeight(settings.FindProperty("_strategy"), GUIContent.none),
                    Is.EqualTo(singleHeight));
            }
        }

        /// <summary>
        /// Hidden built-in traits retain serialized settings and enabled states when an authored Ghost prefab is saved and
        /// reopened.
        /// </summary>
        /// <returns>An iterator that waits for safe component-card refreshes before saving and inspecting the prefab.</returns>
        [UnityTest]
        public IEnumerator GhostAuthoring_PersistsTraitSettingsInPrefabs()
        {
            GameObject root = new GameObject("ghost trait prefab");
            _objects.Add(root);
            root.SetActive(false);
            Ghost ghost = root.AddComponent<Ghost>();
            Smoothing smoothing = root.AddComponent<Smoothing>();
            Extrapolation extrapolation = root.AddComponent<Extrapolation>();
            PacketCorrection packet = root.AddComponent<PacketCorrection>();
            packet.Duration = 0.12f;
            string path = AssetDatabase.GenerateUniqueAssetPath("Assets/EmasTraitAuthoring.prefab");
            GameObject contents = null;
            UnityEditor.Editor inspector = null;
            try
            {
                inspector = UnityEditor.Editor.CreateEditor(ghost);
                yield return WaitForTraitVisibility(root, true);
                SetSerializedTraitSettings(smoothing, extrapolation, false);
                Assert.That(PrefabUtility.SaveAsPrefabAsset(root, path), Is.Not.Null);
                UnityEngine.Object.DestroyImmediate(inspector);
                inspector = null;

                contents = PrefabUtility.LoadPrefabContents(path);
                // Create a fresh prefab instance to check saved values rather than values still in memory.
                Ghost restored = contents.GetComponent<Ghost>();
                Smoothing restoredSmoothing = contents.GetComponent<Smoothing>();
                Extrapolation restoredExtrapolation = contents.GetComponent<Extrapolation>();
                inspector = UnityEditor.Editor.CreateEditor(restored);
                yield return WaitForTraitVisibility(contents, true);
                Assert.That(
                    restored.Traits,
                    Is.EquivalentTo(
                        new Trait[] { restoredSmoothing, restoredExtrapolation, contents.GetComponent<PacketCorrection>() }));
                Assert.That(restoredSmoothing.PositionHalfLife, Is.EqualTo(0.15f));
                Assert.That(restoredSmoothing.RotationHalfLife, Is.EqualTo(0.03f));
                Assert.That(restoredExtrapolation.MaximumExtrapolation, Is.EqualTo(0.2f));
                Assert.That(restoredExtrapolation.Strategy, Is.TypeOf<CoordinatedTurnExtrapolation>());
                CoordinatedTurnExtrapolation restoredStrategy = (CoordinatedTurnExtrapolation)restoredExtrapolation.Strategy;
                Assert.That(contents.GetComponent<PacketCorrection>().Duration, Is.EqualTo(0.12f));
                Assert.That(restoredStrategy.Gravity, Is.EqualTo(10f));
                Assert.That(restoredStrategy.UseBankAngleWhenRatesUnavailable, Is.False);
                Assert.That(restoredSmoothing.enabled, Is.False);
                Assert.That(restoredExtrapolation.enabled, Is.False);
                Assert.That(restoredSmoothing.hideFlags & HideFlags.HideInInspector, Is.EqualTo(HideFlags.HideInInspector));
                Assert.That(restoredExtrapolation.hideFlags & HideFlags.HideInInspector, Is.EqualTo(HideFlags.HideInInspector));

                UnityEngine.Object.DestroyImmediate(inspector);
                inspector = null;
                PrefabUtility.UnloadPrefabContents(contents);
                contents = null;
                using (SerializedObject settings = new SerializedObject(extrapolation))
                {
                    SerializedProperty strategy = settings.FindProperty("_strategy");
                    // Change the strategy type and check that its new settings are saved too.
                    strategy.managedReferenceValue = new SingerExtrapolation();
                    strategy.FindPropertyRelative("_maneuverTimeConstant").floatValue = 0.35f;
                    settings.ApplyModifiedProperties();
                }

                Assert.That(PrefabUtility.SaveAsPrefabAsset(root, path), Is.Not.Null);
                contents = PrefabUtility.LoadPrefabContents(path);
                Extrapolation singerExtrapolation = contents.GetComponent<Extrapolation>();
                Assert.That(singerExtrapolation.Strategy, Is.TypeOf<SingerExtrapolation>());
                Assert.That(((SingerExtrapolation)singerExtrapolation.Strategy).ManeuverTimeConstant, Is.EqualTo(0.35f));

                PrefabUtility.UnloadPrefabContents(contents);
                contents = null;
                using (SerializedObject settings = new SerializedObject(extrapolation))
                {
                    settings.FindProperty("_strategy").managedReferenceValue = new SplineExtrapolation();
                    settings.ApplyModifiedProperties();
                    // Stateless strategies persist by type and add no settings rows.
                    ExtrapolationStrategyDrawer drawer = new ExtrapolationStrategyDrawer();
                    Assert.That(drawer.GetPropertyHeight(settings.FindProperty("_strategy"), GUIContent.none),
                        Is.EqualTo(EditorGUIUtility.singleLineHeight));
                }

                Assert.That(PrefabUtility.SaveAsPrefabAsset(root, path), Is.Not.Null);
                contents = PrefabUtility.LoadPrefabContents(path);
                Assert.That(contents.GetComponent<Extrapolation>().Strategy, Is.TypeOf<SplineExtrapolation>());

                PrefabUtility.UnloadPrefabContents(contents);
                contents = null;
                using (SerializedObject settings = new SerializedObject(extrapolation))
                {
                    settings.FindProperty("_strategy").managedReferenceValue = new ConstantTurnAccelerationExtrapolation
                    {
                        UseBankAngleWhenRatesUnavailable = false,
                        Gravity = 12f
                    };
                    settings.ApplyModifiedProperties();
                    // CTA shows the selector and bank fallback.
                    // Gravity stays serialized without adding an Inspector row.
                    ExtrapolationStrategyDrawer drawer = new ExtrapolationStrategyDrawer();
                    Assert.That(drawer.GetPropertyHeight(settings.FindProperty("_strategy"), GUIContent.none),
                        Is.EqualTo(2f * EditorGUIUtility.singleLineHeight + EditorGUIUtility.standardVerticalSpacing));
                }

                Assert.That(PrefabUtility.SaveAsPrefabAsset(root, path), Is.Not.Null);
                contents = PrefabUtility.LoadPrefabContents(path);
                ConstantTurnAccelerationExtrapolation restoredCta = contents.GetComponent<Extrapolation>().Strategy
                    as ConstantTurnAccelerationExtrapolation;
                Assert.That(restoredCta, Is.Not.Null);
                Assert.That(restoredCta.UseBankAngleWhenRatesUnavailable, Is.False);
                Assert.That(restoredCta.Gravity, Is.EqualTo(12f));

                PrefabUtility.UnloadPrefabContents(contents);
                contents = null;
                using (SerializedObject settings = new SerializedObject(extrapolation))
                {
                    settings.FindProperty("_strategy").managedReferenceValue = new ConstantTurnClimbAccelerationExtrapolation
                    {
                        UseBankAngleWhenRatesUnavailable = false,
                        Gravity = 11f
                    };
                    settings.ApplyModifiedProperties();
                    ExtrapolationStrategyDrawer drawer = new ExtrapolationStrategyDrawer();
                    Assert.That(drawer.GetPropertyHeight(settings.FindProperty("_strategy"), GUIContent.none),
                        Is.EqualTo(2f * EditorGUIUtility.singleLineHeight + EditorGUIUtility.standardVerticalSpacing));
                }

                Assert.That(PrefabUtility.SaveAsPrefabAsset(root, path), Is.Not.Null);
                contents = PrefabUtility.LoadPrefabContents(path);
                ConstantTurnClimbAccelerationExtrapolation restoredCtca = contents.GetComponent<Extrapolation>().Strategy
                    as ConstantTurnClimbAccelerationExtrapolation;
                Assert.That(restoredCtca, Is.Not.Null);
                Assert.That(restoredCtca.UseBankAngleWhenRatesUnavailable, Is.False);
                Assert.That(restoredCtca.Gravity, Is.EqualTo(11f));
            }
            finally
            {
                if (inspector != null)
                {
                    UnityEngine.Object.DestroyImmediate(inspector);
                }

                if (contents != null)
                {
                    PrefabUtility.UnloadPrefabContents(contents);
                }

                Undo.ClearUndo(smoothing);
                Undo.ClearUndo(extrapolation);
                AssetDatabase.DeleteAsset(path);
            }
        }

        /// <summary>
        /// Rejects tuning jumps while allowing the old filter's ordinary progress during the elapsed projection interval.
        /// </summary>
        /// <param name="realm">The realm whose followed reference exposes absolute presentation.</param>
        /// <param name="source">The paired source holding an observation past its previous extrapolation cap.</param>
        /// <param name="edit">The equivalent serialized and public configuration edits.</param>
        /// <param name="context">The configuration change described by assertion failures.</param>
        private static void AssertContinuousLiveTuning(Realm realm, LiveTuningDetector source, Action edit, string context)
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
            AssertLiveTuningUpdate(realm, source, context);
            double elapsed = Time.realtimeSinceStartupAsDouble - previousProjection;
            // Use the starting error and decay rate to limit how far smoothing can move the pose.
            double positionProgress = positionHalfLife > 0 ? positionError * Math.Log(2) * elapsed / positionHalfLife : 0;
            double rotationProgress = rotationHalfLife > 0 ? rotationError * Math.Log(2) * elapsed / rotationHalfLife : 0;
            Assert.That(Double3.Distance(frame.Position, position), Is.LessThanOrEqualTo(0.01 + positionProgress),
                context + " must not jump the absolute displayed position.");
            double rotationDistance = RotationDistance(frame.Rotation, rotation);
            Assert.That(rotationDistance, Is.LessThanOrEqualTo(0.1 + rotationProgress),
                context + " must not jump the absolute displayed rotation.");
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
        private static void AssertLiveTuningTarget(
            Realm realm,
            LiveTuningDetector source,
            float horizon,
            bool checkRotation = true)
        {
            Double3 target = source.ObservedPosition + source.ObservedVelocity * horizon;
            Assert.That(Double3.Distance(FrameSource(realm).Position, target), Is.LessThan(0.1),
                "Live settings must converge to their new extrapolation behavior instead of retaining the previous offset.");
            if (checkRotation)
            {
                Assert.That(Quaternion.Angle(FrameSource(realm).Rotation, source.PredictedRotation(horizon)), Is.LessThan(0.1),
                    "Live rotation settings must converge without retaining a permanent presentation offset.");
            }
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
                AssertLiveTuningUpdate(realm, source, "Continuously dragging the horizon while moving");
            }
            while (Time.realtimeSinceStartupAsDouble - started < 0.12);

            Assert.That(Double3.Distance(FrameSource(realm).Position, position),
                Is.GreaterThan(Double3.Distance(source.ObservedPosition, observed) * 0.5),
                "Repeated configuration edits must preserve ordinary movement " +
                "instead of pinning each update to its previous pose.");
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
        private static void AssertLiveTuningUpdate(Realm realm, LiveTuningDetector source, string context)
        {
            // Update both roots with the same reference and check that their source poses were not changed.
            source.LastProjectionStarted = Time.realtimeSinceStartupAsDouble;
            realm.Update();
            foreach (Ghost ghost in new[] { source.Edited, source.Control })
            {
                Spatial spatial = ghost.GetComponent<Spatial>();
                Extrapolation extrapolation = ghost.GetComponent<Extrapolation>();
                Assert.That(spatial.Position, Is.EqualTo(source.ObservedPosition), context);
                Assert.That(spatial.Rotation, Is.EqualTo(source.ObservedRotation), context);
                Assert.That(spatial.PositionTime, Is.EqualTo(source.ObservedTime), context);
                Assert.That(spatial.RotationTime, Is.EqualTo(source.ObservedTime), context);
                Assert.That(extrapolation.GetComponent<Spatial>().Velocity, Is.EqualTo(source.ObservedVelocity), context);
                Assert.That(extrapolation.GetComponent<Spatial>().HasVelocity, Is.True, context);
                Assert.That(
                    extrapolation.GetComponent<Spatial>().AngularVelocity,
                    Is.EqualTo(LiveTuningDetector.AngularVelocity),
                    context);
                Assert.That(extrapolation.GetComponent<Spatial>().HasAngularVelocity, Is.True, context);
            }

            ReferenceFrame frame = realm.ReferenceFrame;
            Assert.That(FrameSource(realm).IsAvailable, Is.True, context);
            // Check that the followed origin, unchanged twin and attached part use the same displayed reference pose.
            Assert.That(Vector3.Distance(source.Edited.transform.position, frame.UnityPosition), Is.LessThan(0.001f), context);
            Assert.That(Quaternion.Angle(source.Edited.transform.rotation, frame.UnityRotation), Is.LessThan(0.05f), context);
            Assert.That(Double3.Distance(FrameSource(realm).Position, source.ObservedPosition), Is.LessThan(50), context);
            Vector3 attachment = source.Edited.transform.position
                + source.Edited.transform.rotation * LiveTuningDetector.AttachmentOffset;
            Assert.That(Vector3.Distance(source.Attachment.transform.position, attachment), Is.LessThan(0.001f), context);
            Assert.That(
                Quaternion.Angle(source.Attachment.transform.rotation, source.Edited.transform.rotation),
                Is.LessThan(0.05f),
                context);
            Assert.That(
                Vector3.Distance(source.Control.transform.position, source.Edited.transform.position),
                Is.LessThan(0.001f),
                context);
            Assert.That(
                Quaternion.Angle(source.Control.transform.rotation, source.Edited.transform.rotation),
                Is.LessThan(0.05f),
                context);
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
                AssertLiveTuningUpdate(realm, source, "Holding a timestamped observation");
            }
            while (Time.realtimeSinceStartupAsDouble < deadline);
        }

        /// <summary>Waits for Unity's delayed editor callbacks to apply the observable component visibility policy.</summary>
        /// <param name="root">The GameObject whose trait cards are checked.</param>
        /// <param name="hidden">Whether every trait should be hidden from the ordinary component Inspector.</param>
        /// <returns>An iterator that fails if visibility does not settle within five seconds.</returns>
        private static IEnumerator WaitForTraitVisibility(GameObject root, bool hidden)
        {
            double deadline = EditorApplication.timeSinceStartup + 5.0;
            while (true)
            {
                bool ready = true;
                foreach (Trait trait in root.GetComponents<Trait>())
                {
                    ready &= ((trait.hideFlags & HideFlags.HideInInspector) != 0) == hidden;
                }

                if (ready)
                {
                    yield break;
                }

                Assert.That(EditorApplication.timeSinceStartup, Is.LessThan(deadline),
                    "Trait component visibility did not follow its current Ghost ownership.");
                yield return null;
            }
        }

        /// <summary>Checks that authored Ghost fields remain visible while runtime-owned metadata stays hidden.</summary>
        /// <param name="ghost">The application-defined Ghost inspected through Unity serialization.</param>
        private static void AssertGhostAuthoringMetadata(Ghost ghost)
        {
            // Read rows through Unity's public saved-property API without accessing private fields.
            using (SerializedObject serialized = new SerializedObject(ghost))
            {
                List<string> visible = new List<string>();
                SerializedProperty property = serialized.GetIterator();
                bool enterChildren = true;
                while (property.NextVisible(enterChildren))
                {
                    visible.Add(property.propertyPath);
                    enterChildren = false;
                }

                Assert.That(visible, Does.Contain("_customValue"));
                Assert.That(visible, Does.Not.Contain("_anchorId"));
                Assert.That(visible, Does.Not.Contain("_entityId"));
                Assert.That(visible, Does.Not.Contain("_kindId"));
                Assert.That(visible, Does.Not.Contain("_name"));
                Assert.That(visible, Does.Not.Contain("_variant"));
                Assert.That(visible, Does.Not.Contain("_isAvailable"));
            }
        }

        /// <summary>Edits hidden traits through the same serialized controls used by the Ghost Inspector.</summary>
        /// <param name="smoothing">The trait receiving position and rotation half-lives.</param>
        /// <param name="extrapolation">The trait receiving its extrapolation horizon.</param>
        /// <param name="enabled">The enabled state authored for both traits.</param>
        private static void SetSerializedTraitSettings(Smoothing smoothing, Extrapolation extrapolation, bool enabled)
        {
            using (SerializedObject settings = new SerializedObject(smoothing))
            {
                settings.FindProperty("_positionHalfLife").floatValue = 0.15f;
                settings.FindProperty("_rotationHalfLife").floatValue = 0.03f;
                settings.FindProperty("m_Enabled").boolValue = enabled;
                settings.ApplyModifiedProperties();
            }

            using (SerializedObject settings = new SerializedObject(extrapolation))
            {
                settings.FindProperty("_maximumExtrapolation").floatValue = 0.2f;
                settings.FindProperty("_strategy").managedReferenceValue = new CoordinatedTurnExtrapolation
                {

                    Gravity = 10f,
                    UseBankAngleWhenRatesUnavailable = false
                };
                settings.FindProperty("m_Enabled").boolValue = enabled;
                settings.ApplyModifiedProperties();
            }
        }

        /// <summary>
        /// Verifies that one serialized edit group restores built-in and application trait settings and toggles.
        /// </summary>
        /// <param name="smoothing">The initially disabled smoothing trait with default settings.</param>
        /// <param name="extrapolation">The initially disabled extrapolation trait with default settings.</param>
        /// <param name="custom">The initially disabled application trait with its default value.</param>
        private static void AssertTraitSettingsSupportUndo(
            Smoothing smoothing,
            Extrapolation extrapolation,
            InspectorTrait custom)
        {
            // Group both kinds of edits so one Undo reverses one user action.
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            try
            {
                SetSerializedTraitSettings(smoothing, extrapolation, true);
                using (SerializedObject settings = new SerializedObject(custom))
                {
                    settings.FindProperty("_customValue").intValue = 23;
                    settings.FindProperty("m_Enabled").boolValue = true;
                    settings.ApplyModifiedProperties();
                }

                Undo.FlushUndoRecordObjects();
                Undo.CollapseUndoOperations(group);
                Undo.PerformUndo();
                Assert.That(smoothing.PositionHalfLife, Is.EqualTo(0.08f));
                Assert.That(smoothing.RotationHalfLife, Is.Zero);
                Assert.That(extrapolation.MaximumExtrapolation, Is.EqualTo(0.15f));
                Assert.That(extrapolation.Strategy, Is.TypeOf<ConstantAccelerationExtrapolation>());
                Assert.That(custom.Value, Is.EqualTo(7));
                Assert.That(smoothing.enabled, Is.False);
                Assert.That(extrapolation.enabled, Is.False);
                Assert.That(custom.enabled, Is.False);

                Undo.PerformRedo();
                // Check that Redo restores strategy settings and enabled states as well as numeric values.
                Assert.That(smoothing.PositionHalfLife, Is.EqualTo(0.15f));
                Assert.That(smoothing.RotationHalfLife, Is.EqualTo(0.03f));
                Assert.That(extrapolation.MaximumExtrapolation, Is.EqualTo(0.2f));
                Assert.That(extrapolation.Strategy, Is.TypeOf<CoordinatedTurnExtrapolation>());
                Assert.That(custom.Value, Is.EqualTo(23));
                Assert.That(smoothing.enabled, Is.True);
                Assert.That(extrapolation.enabled, Is.True);
                Assert.That(custom.enabled, Is.True);
            }
            finally
            {
                Undo.ClearUndo(smoothing);
                Undo.ClearUndo(extrapolation);
                Undo.ClearUndo(custom);
            }
        }

        private static SpatialSource FrameSource(Realm realm)
        {
            ProjectionContext context;
            return SpatialSetup.For(realm).TryGetFrameContext(realm.ReferenceFrame, out context)
                ? context.Source : default(SpatialSource);
        }

        private static LocalProjection FrameProjection(Realm realm)
        {
            UseSynchronousProcessing(realm);
            realm.Update();
            ProjectionContext context;
            Assert.That(SpatialSetup.For(realm).TryGetFrameContext(realm.ReferenceFrame, out context), Is.True);
            return new LocalProjection(context.Local.HasPosition, context.Source.Position,
                realm.ReferenceFrame.UnityPosition, context.Local.ToUnityRotation(Quaternion.identity),
                context.Source.Context.Coordinates, realm.ReferenceFrame.MaxDistance, realm.ReferenceFrame.Space);
        }

        private static void UseSynchronousProcessing(Realm realm)
        {
            SpatialTiming timing = SpatialSetup.For(realm).Timing;
            if (!(timing.Playback is SynchronousPlayback))
            {
                timing.Playback = new SynchronousPlayback(timing.Playback);
            }
        }

        private RealmSetup CreateRealm()
        {
            GameObject root = new GameObject("authored realm");
            _objects.Add(root);
            root.SetActive(false);
            return root.AddComponent<RealmSetup>();
        }

        private static AnchorSetup CreateAnchor(RealmSetup realm, string id)
        {
            GameObject owner = new GameObject(id);
            // Finish identity and provider configuration before OnEnable can attach
            // this source to an already running Realm.
            owner.SetActive(false);
            owner.transform.SetParent(realm.transform, false);
            InspectorProvider provider = owner.AddComponent<InspectorProvider>();
            provider.Factory = () => new PublishingDetector();
            AnchorSetup anchor = owner.AddComponent<AnchorSetup>();
            SerializedObject serialized = new SerializedObject(anchor);
            serialized.FindProperty("_anchorId").stringValue = id;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            owner.SetActive(true);
            return anchor;
        }

        private ManifestationBlueprint CreateBlueprint(string viewName)
        {
            GameObject prefab = null;
            if (viewName != null)
            {
                prefab = new GameObject(viewName);
                prefab.SetActive(false);
                _objects.Add(prefab);
            }

            ManifestationBlueprint blueprint = ScriptableObject.CreateInstance<ManifestationBlueprint>();
            blueprint.Configure(TestKind, null, null, prefab);
            _objects.Add(blueprint);
            return blueprint;
        }

        private static GameObject[] FindApplicationSceneObjects()
        {
            return Array.FindAll(Resources.FindObjectsOfTypeAll<GameObject>(), value => value != null
                && value.scene.IsValid() && (value.hideFlags & HideFlags.HideAndDontSave) != HideFlags.HideAndDontSave);
        }

        private static void SetBlueprint(UnityEngine.Object target, ManifestationBlueprint blueprint)
        {
            SerializedObject serialized = new SerializedObject(target);
            SerializedProperty entries = serialized.FindProperty("_blueprints");
            entries.arraySize = 1;
            entries.GetArrayElementAtIndex(0).objectReferenceValue = blueprint;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }
    }
}
