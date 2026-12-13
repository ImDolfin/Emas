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
            // Arrange
            RealmSetup setup = CreateRealm();
            SerializedObject serialized = new SerializedObject(setup.gameObject.AddComponent<ReferenceFrameSetup>());
            SerializedProperty coordinates = serialized.FindProperty("_coordinates");
            coordinates.FindPropertyRelative("_right").intValue = (int)Axis.PositiveY;
            coordinates.FindPropertyRelative("_up").intValue = (int)Axis.NegativeY;
            coordinates.FindPropertyRelative("_forward").intValue = (int)Axis.PositiveX;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            setup.gameObject.SetActive(true);

            // Act and assert. Reject the duplicated source axis.
            Assert.That(Assert.Throws<InvalidOperationException>(() => setup.StartRealm()).Message,
                Does.Contain("each source axis"));
            Assert.That(setup.Realm, Is.Null);

            // Act and assert. Correct the axis and verify position and rotation after startup.
            coordinates.FindPropertyRelative("_up").intValue = (int)Axis.NegativeZ;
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
            // Arrange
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

            // Act and assert. Reject the out-of-range latitude.
            Assert.That(Assert.Throws<InvalidOperationException>(() => setup.StartRealm()).Message, Does.Contain("latitude"));
            Assert.That(setup.Realm, Is.Null);

            // Act and assert. Correct the latitude and verify the Unity placement.
            geographic.FindPropertyRelative("_latitudeDegrees").doubleValue = 0;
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
            // Arrange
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

            // Act
            setup.gameObject.SetActive(true);
            setup.StartRealm();
            UseSynchronousProcessing(setup.Realm);
            setup.Realm.Update();

            // Assert. Check the configured source and projected ghost positions.
            IGhost ego;
            IGhost traffic;
            Assert.That(setup.Realm.TryGetGhost(new Key("world", TestKind, "ego"), out ego), Is.True);
            Assert.That(setup.Realm.TryGetGhost(new Key("world", TestKind, "traffic"), out traffic), Is.True);
            Assert.That(setup.Realm.ReferenceFrame.Source, Is.SameAs(SpatialSetup.Source(setup.Realm, ego.Key)));
            Assert.That(FrameSource(setup.Realm).IsAvailable, Is.True);
            Assert.That(((Ghost)ego).transform.position.sqrMagnitude, Is.LessThan(0.000001f));
            Assert.That(((Ghost)traffic).transform.position.x, Is.EqualTo(20.25f).Within(0.0001f));

            // Act and assert. Restart and resolve the target in the new Realm.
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
            // Arrange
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

            // Act
            setup.gameObject.SetActive(true);
            setup.StartRealm();
            Realm realm = setup.Realm;
            UseSynchronousProcessing(realm);
            realm.Update();

            // Assert. Check that the reference and views wait for a target.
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

            // Act and assert. Select a target and check position, view, axes, and range.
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

            // Act and assert. Switch targets and keep the frame placement and view.
            frame.Source = SpatialSetup.Source(realm, traffic.Key);
            realm.Update();
            Assert.That(realm.ReferenceFrame, Is.SameAs(frame));
            Assert.That(Vector3.Distance(trafficRoot.transform.position, frame.UnityPosition), Is.LessThan(0.0001f));
            Assert.That(trafficRoot.GetComponentInChildren<View>(true), Is.SameAs(view));

            // Act and assert. Restart and retain the runtime override until it is replaced.
            ISpatialSource runtimeOverride = frame.Source;
            setup.StopRealm();
            setup.StartRealm();
            UseSynchronousProcessing(setup.Realm);
            setup.Realm.Update();
            Assert.That(setup.Realm.ReferenceFrame.Source, Is.SameAs(runtimeOverride));
            Assert.That(setup.Realm.ReferenceFrame.HasPosition, Is.False);

            // Act and assert. Select a source from the replacement Realm.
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
            // Arrange
            RealmSetup setup = CreateRealm();
            SerializedObject serialized = new SerializedObject(setup.gameObject.AddComponent<ReferenceFrameSetup>());
            serialized.FindProperty("_referenceSpace").intValue = (int)ReferenceSpace.Geographic;
            serialized.FindProperty("_followGhost").boolValue = true;
            serialized.FindProperty("_referenceEntityId").stringValue = "ego";
            serialized.ApplyModifiedPropertiesWithoutUndo();
            setup.gameObject.SetActive(true);

            // Act and assert. Reject the incomplete target identity.
            Assert.That(Assert.Throws<InvalidOperationException>(() => setup.StartRealm()).Message,
                Does.Contain("Anchor, Kind and entity identity"));
            Assert.That(setup.Realm, Is.Null);

            // Act and assert. Complete the target identity and wait for its position.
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
            // Arrange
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

                // Act and assert. Reject the pair of automatic targets on the same Realm.
                Assert.That(Assert.Throws<InvalidOperationException>(() => setup.StartRealm()).Message,
                    Does.Contain("one enabled ReferenceFrameSetup"));
                Assert.That(setup.Realm, Is.Null);

                // Act and assert. Give the second frame an explicit Anchor target.
                using (SerializedObject settings = new SerializedObject(local))
                {
                    settings.FindProperty("_target").intValue = (int)ReferenceFrameTarget.Anchor;
                    settings.ApplyModifiedPropertiesWithoutUndo();
                }
                setup.StartRealm();
                setup.Realm.Update();
                Assert.That(setup.Realm.ReferenceFrame, Is.SameAs(outer.Frame));
                Assert.That(anchor.Anchor.ReferenceFrame, Is.SameAs(local.Frame));

                // Act and assert. Disable the Anchor frame without changing the Realm frame.
                local.enabled = false;
                Assert.That(anchor.Anchor.ReferenceFrame, Is.Null);
                Assert.That(setup.Realm.ReferenceFrame, Is.SameAs(outer.Frame));

                // Act and assert. Enable the Anchor frame and disable the Realm frame.
                local.enabled = true;
                outer.enabled = false;
                Assert.That(setup.Realm.ReferenceFrame, Is.Null);
                Assert.That(anchor.Anchor.ReferenceFrame, Is.SameAs(local.Frame));

                // Act and assert. Restart and preserve ownership of the remaining frame.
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
