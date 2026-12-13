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

            // Act. Try the duplicated axis, then correct it and start the Realm.
            Exception error = Assert.Catch(() => setup.StartRealm());
            Realm invalidRealm = setup.Realm;
            coordinates.FindPropertyRelative("_up").intValue = (int)Axis.NegativeZ;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            setup.StartRealm();
            LocalProjection projection = FrameProjection(setup.Realm);
            bool projected = projection.TryToUnityPosition(new Double3(2, 3, 5), out Vector3 position);
            Quaternion rotation = projection.ToUnityRotation(Quaternion.AngleAxis(90, Vector3.forward));

            // Assert
            Assert.That(error, Is.TypeOf<InvalidOperationException>());
            Assert.That(error.Message, Does.Contain("each source axis"));
            Assert.That(invalidRealm, Is.Null);
            Assert.That(projected, Is.True);
            Assert.That(position, Is.EqualTo(new Vector3(3, -5, 2)));
            Assert.That(Quaternion.Angle(rotation, Quaternion.AngleAxis(90, Vector3.up)), Is.LessThan(0.05f));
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

            // Act. Try the invalid latitude, then correct it and project a point above the origin.
            Exception error = Assert.Catch(() => setup.StartRealm());
            Realm invalidRealm = setup.Realm;
            geographic.FindPropertyRelative("_latitudeDegrees").doubleValue = 0;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            setup.StartRealm();
            ReferenceFrame frame = setup.Realm.ReferenceFrame;
            bool projected = FrameProjection(setup.Realm).TryToUnityPosition(new GeoPosition(0, 90, 102), out Vector3 position);

            // Assert
            Assert.That(error, Is.TypeOf<InvalidOperationException>());
            Assert.That(error.Message, Does.Contain("latitude"));
            Assert.That(invalidRealm, Is.Null);
            Assert.That(frame.Space, Is.EqualTo(ReferenceSpace.Geographic));
            Assert.That(projected, Is.True);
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

            // Act. Start and restart with the same authored target.
            setup.gameObject.SetActive(true);
            setup.StartRealm();
            UseSynchronousProcessing(setup.Realm);
            setup.Realm.Update();
            Key egoKey = new Key("world", TestKind, "ego");
            setup.Realm.TryGetGhost(egoKey, out IGhost ego);
            setup.Realm.TryGetGhost(new Key("world", TestKind, "traffic"), out IGhost traffic);
            Vector3 egoPosition = ((Ghost)ego).transform.position;
            Vector3 trafficPosition = ((Ghost)traffic).transform.position;
            ISpatialSource firstSource = setup.Realm.ReferenceFrame.Source;
            ISpatialSource expectedFirst = SpatialSetup.Source(setup.Realm, egoKey);
            setup.StopRealm();
            setup.StartRealm();
            UseSynchronousProcessing(setup.Realm);
            setup.Realm.Update();

            // Assert
            Assert.That(firstSource, Is.SameAs(expectedFirst));
            Assert.That(egoPosition.sqrMagnitude, Is.LessThan(0.000001f));
            Assert.That(trafficPosition.x, Is.EqualTo(20.25f).Within(0.0001f));
            Assert.That(setup.Realm.ReferenceFrame.Source, Is.Not.SameAs(firstSource));
            Assert.That(setup.Realm.ReferenceFrame.Source, Is.SameAs(SpatialSetup.Source(setup.Realm, egoKey)));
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

            setup.gameObject.SetActive(true);
            setup.StartRealm();
            Realm realm = setup.Realm;
            UseSynchronousProcessing(realm);
            realm.Update();

            // Act. Observe the waiting frame, select a target and replace its Realm.
            ReferenceFrame frame = realm.ReferenceFrame;
            bool hadNoTarget = frame.Source == null && !frame.HasPosition && !FrameSource(realm).IsAvailable;
            realm.TryGetGhost(new Key("world", TestKind, "ego"), out IGhost ego);
            realm.TryGetGhost(new Key("world", TestKind, "traffic"), out IGhost traffic);
            Ghost trafficRoot = (Ghost)traffic;
            bool trafficWasInRange = trafficRoot.GetComponent<Spatial>().IsInRange;
            View initialView = trafficRoot.GetComponentInChildren<View>(true);

            frame.Source = SpatialSetup.Source(realm, ego.Key);
            realm.Update();
            Vector3 positionRelativeToEgo = trafficRoot.transform.position;
            View view = trafficRoot.GetComponentInChildren<View>(true);
            LocalProjection projection = FrameProjection(realm);
            Double3 origin = FrameSource(realm).Position;
            bool projectsUp = projection.TryToUnityPosition(origin + new Double3(0, 0, 1), out Vector3 up);
            bool projectsOutside = projection.TryToUnityPosition(origin + new Double3(101, 0, 0), out _);

            frame.Source = SpatialSetup.Source(realm, traffic.Key);
            realm.Update();
            Vector3 positionAtTarget = trafficRoot.transform.position;
            Vector3 placement = frame.UnityPosition;
            View viewAtTarget = trafficRoot.GetComponentInChildren<View>(true);

            ISpatialSource runtimeOverride = frame.Source;
            setup.StopRealm();
            setup.StartRealm();
            UseSynchronousProcessing(setup.Realm);
            setup.Realm.Update();
            ISpatialSource restartedSource = setup.Realm.ReferenceFrame.Source;
            bool restartedWithPosition = setup.Realm.ReferenceFrame.HasPosition;

            frame.Source = SpatialSetup.Source(setup.Realm, new Key("world", TestKind, "traffic"));
            setup.Realm.Update();

            // Assert
            Assert.That(hadNoTarget, Is.True);
            Assert.That(trafficWasInRange, Is.False);
            Assert.That(ReferenceEquals(initialView, null), Is.True);
            Assert.That(Vector3.Distance(positionRelativeToEgo, new Vector3(5, 6, -13.25f)), Is.LessThan(0.0001f));
            Assert.That(projectsUp, Is.True);
            Assert.That(Vector3.Distance(up, new Vector3(5, 7, 7)), Is.LessThan(0.0001f));
            Assert.That(projectsOutside, Is.False);
            Assert.That(Vector3.Distance(positionAtTarget, placement), Is.LessThan(0.0001f));
            Assert.That(viewAtTarget, Is.SameAs(view).And.Not.Null);
            Assert.That(restartedSource, Is.SameAs(runtimeOverride));
            Assert.That(restartedWithPosition, Is.False);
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

            // Act. Try the incomplete target and retry with a complete key.
            Exception error = Assert.Catch(() => setup.StartRealm());
            Realm invalidRealm = setup.Realm;
            serialized.FindProperty("_referenceAnchorId").stringValue = "world";
            serialized.FindProperty("_referenceKind._id").stringValue = TestKind.Id;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            setup.StartRealm();

            // Assert
            Assert.That(error, Is.TypeOf<InvalidOperationException>());
            Assert.That(error.Message, Does.Contain("Anchor, Kind and entity identity"));
            Assert.That(invalidRealm, Is.Null);
            Assert.That(
                setup.Realm.ReferenceFrame.Source,
                Is.SameAs(SpatialSetup.Source(setup.Realm, new Key("world", TestKind, "ego"))));
            Assert.That(setup.Realm.ReferenceFrame.HasPosition, Is.False);
        }

        /// <summary>A frame keeps a runtime range override until the authored range changes.</summary>
        /// <returns>An iterator that allows Unity to apply the live edits.</returns>
        [UnityTest]
        public IEnumerator SerializedRange_LiveEditReplacesRuntimeOverride()
        {
            // Arrange
            yield return new EnterPlayMode();
            RealmSetup setup = CreateRealm();
            using (SerializedObject settings = new SerializedObject(setup.gameObject.AddComponent<ReferenceFrameSetup>()))
            {
                settings.FindProperty("_limitDistance").boolValue = true;
                settings.FindProperty("_maxDistance").doubleValue = 2000;
                settings.ApplyModifiedPropertiesWithoutUndo();
                setup.gameObject.SetActive(true);
                setup.StartRealm();
                ReferenceFrame frame = setup.Realm.ReferenceFrame;

                // Act. Change the range in code, then edit its serialized value.
                frame.MaxDistance = 400;
                yield return null;
                double? runtimeOverride = frame.MaxDistance;
                settings.Update();
                settings.FindProperty("_maxDistance").doubleValue = 500;
                settings.ApplyModifiedPropertiesWithoutUndo();
                yield return null;

                // Assert
                Assert.That(runtimeOverride, Is.EqualTo(400));
                Assert.That(frame.MaxDistance, Is.EqualTo(500));
            }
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

                // Act. Resolve conflicting targets and observe each frame through disable and restart.
                Exception error = Assert.Catch(() => setup.StartRealm());
                Realm invalidRealm = setup.Realm;
                using (SerializedObject settings = new SerializedObject(local))
                {
                    settings.FindProperty("_target").intValue = (int)ReferenceFrameTarget.Anchor;
                    settings.ApplyModifiedPropertiesWithoutUndo();
                }
                setup.StartRealm();
                setup.Realm.Update();
                ReferenceFrame firstOuter = setup.Realm.ReferenceFrame;
                ReferenceFrame firstLocal = anchor.Anchor.ReferenceFrame;

                local.enabled = false;
                ReferenceFrame disabledLocal = anchor.Anchor.ReferenceFrame;
                ReferenceFrame outerWithoutLocal = setup.Realm.ReferenceFrame;

                local.enabled = true;
                outer.enabled = false;
                ReferenceFrame disabledOuter = setup.Realm.ReferenceFrame;
                ReferenceFrame localWithoutOuter = anchor.Anchor.ReferenceFrame;

                setup.StopRealm();
                setup.StartRealm();

                // Assert
                Assert.That(error, Is.TypeOf<InvalidOperationException>());
                Assert.That(error.Message, Does.Contain("one enabled ReferenceFrameSetup"));
                Assert.That(invalidRealm, Is.Null);
                Assert.That(new[] { firstOuter, outerWithoutLocal }, Is.All.SameAs(outer.Frame));
                Assert.That(new[] { firstLocal, localWithoutOuter, anchor.Anchor.ReferenceFrame }, Is.All.SameAs(local.Frame));
                Assert.That(new[] { disabledLocal, disabledOuter, setup.Realm.ReferenceFrame }, Is.All.Null);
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
