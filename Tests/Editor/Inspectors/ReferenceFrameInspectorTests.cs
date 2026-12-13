using System;
using System.Collections;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Editor.Tests
{
    /// <summary>
    /// Verifies how authored coordinates and frame targets affect a running Realm.
    /// </summary>
    public sealed class ReferenceFrameInspectorTests : InspectorTestFixture
    {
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

        [RequireComponent(typeof(Spatial))]
        private sealed class SpatialGhost : Ghost
        {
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
    }
}
