using System;
using System.Collections;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Editor.Tests
{
    /// <summary>Verifies how authored coordinates and frame targets affect a running Realm.</summary>
    public sealed class ReferenceFrameInspectorTests : InspectorTestFixture
    {
        private sealed class SpatialDetector : PresenceDetector
        {
            /// <inheritdoc />
            protected override void OnStart()
            {
                SpatialGhost ego = GetOrCreate<SpatialGhost>("ego", TestKind);
                ego.GetComponent<Spatial>().SetCartesianPosition(new Double3(1000000000.125, 0, 1000000000.375));
                SpatialGhost traffic = GetOrCreate<SpatialGhost>("traffic", TestKind);
                traffic.GetComponent<Spatial>().SetCartesianPosition(new Double3(1000000020.375, 0, 1000000000.375));
            }
        }

        [RequireComponent(typeof(Spatial))]
        private sealed class SpatialGhost : Ghost
        {
        }

        private static readonly Key EgoKey = new Key("world", TestKind, "ego");
        private static readonly Key TrafficKey = new Key("world", TestKind, "traffic");
        private static readonly bool[] LocalAndRealmHosts = { true, false };

        /// <summary>Startup rejects duplicate axes in a serialized coordinate mapping.</summary>
        [Test]
        public void SerializedCoordinates_DuplicateAxesRejectStartup()
        {
            // Arrange
            RealmSetup setup = RealmWithAuthoredAxes(Axis.NegativeY);

            // Act
            TestDelegate start = setup.StartRealm;

            // Assert
            Assert.That(start, Throws.InvalidOperationException.With.Message.Contains("each source axis"));
        }

        /// <summary>The authored axes map source positions into Unity axes.</summary>
        [Test]
        public void SerializedCoordinates_MapPosition()
        {
            // Arrange
            RealmSetup setup = RealmWithAuthoredAxes(Axis.NegativeZ);
            setup.StartRealm();
            LocalProjection projection = FrameProjection(setup.Realm);

            // Act
            Vector3 position = Project(projection, new Double3(2, 3, 5));

            // Assert
            Assert.That(position, Is.EqualTo(new Vector3(3, -5, 2)));
        }

        /// <summary>The authored axes map a source rotation around the corresponding Unity axis.</summary>
        [Test]
        public void SerializedCoordinates_MapRotation()
        {
            // Arrange
            RealmSetup setup = RealmWithAuthoredAxes(Axis.NegativeZ);
            setup.StartRealm();
            LocalProjection projection = FrameProjection(setup.Realm);

            // Act
            Quaternion rotation = projection.ToUnityRotation(Quaternion.AngleAxis(90, Vector3.forward));

            // Assert
            Assert.That(Quaternion.Angle(rotation, Quaternion.AngleAxis(90, Vector3.up)), Is.LessThan(0.05f));
        }

        /// <summary>Startup identifies an invalid serialized geographic latitude.</summary>
        [Test]
        public void SerializedGeographicReference_InvalidLatitudeRejectsStartup()
        {
            // Arrange
            RealmSetup setup = RealmWithGeographicOrigin(91);

            // Act
            TestDelegate start = setup.StartRealm;

            // Assert
            Assert.That(start, Throws.InvalidOperationException.With.Message.Contains("latitude"));
        }

        /// <summary>An authored WGS84 origin projects altitude above the Unity placement.</summary>
        [Test]
        public void SerializedGeographicReference_ProjectsAboveAuthoredOrigin()
        {
            // Arrange
            RealmSetup setup = RealmWithGeographicOrigin(0);
            setup.StartRealm();
            LocalProjection projection = FrameProjection(setup.Realm);

            // Act
            bool projected = projection.TryToUnityPosition(new GeoPosition(0, 90, 102), out Vector3 position);
            Vector3? result = projected ? position : (Vector3?)null;

            // Assert
            Assert.That(result, Is.EqualTo(new Vector3(3, 6, 5)));
        }

        /// <summary>An authored followed target resolves against the running Realm.</summary>
        [UnityTest]
        public IEnumerator SerializedReferenceFrame_SelectsAuthoredTarget()
        {
            // Arrange
            yield return new EnterPlayMode();
            RealmSetup setup = RealmWithFollowedTarget(true);

            // Act
            StartWithProjection(setup);

            // Assert
            Assert.That(setup.Realm.ReferenceFrame.Source, Is.SameAs(SpatialSetup.Source(setup.Realm, EgoKey)));
        }

        /// <summary>A followed target places traffic relative to its high-precision position.</summary>
        [UnityTest]
        public IEnumerator SerializedReferenceFrame_ProjectsRelativeToAuthoredTarget()
        {
            // Arrange
            yield return new EnterPlayMode();
            RealmSetup setup = RealmWithFollowedTarget(true);

            // Act
            StartWithProjection(setup);

            // Assert
            Assert.That(RootPosition(setup.Realm, TrafficKey).x, Is.EqualTo(20.25f).Within(0.0001f));
        }

        /// <summary>Restart resolves an authored target in the new Realm.</summary>
        [UnityTest]
        public IEnumerator SerializedReferenceFrame_RestartResolvesAuthoredTarget()
        {
            // Arrange
            yield return new EnterPlayMode();
            RealmSetup setup = RealmWithFollowedTarget(true);
            StartWithProjection(setup);

            // Act
            setup.StopRealm();
            StartWithProjection(setup);

            // Assert
            Assert.That(setup.Realm.ReferenceFrame.Source, Is.SameAs(SpatialSetup.Source(setup.Realm, EgoKey)));
        }

        /// <summary>A frame with no authored identity waits for a source to be assigned in code.</summary>
        [UnityTest]
        public IEnumerator SerializedReferenceFrame_EmptyIdentityLeavesSourceUnassigned()
        {
            // Arrange
            yield return new EnterPlayMode();
            RealmSetup setup = RealmWithFollowedTarget(false);

            // Act
            StartWithProjection(setup);

            // Assert
            Assert.That(setup.Realm.ReferenceFrame.Source, Is.Null);
        }

        /// <summary>An unresolved authored follow frame prevents automatic manifestation.</summary>
        [UnityTest]
        public IEnumerator SerializedReferenceFrame_UnresolvedTargetDefersView()
        {
            // Arrange
            yield return new EnterPlayMode();
            RealmSetup setup = RealmWithFollowedTarget(false);
            SetBlueprint(setup, CreateBlueprint("runtime reference view"));

            // Act
            StartWithProjection(setup);

            // Assert
            Assert.That(FindRoot(setup.Realm, TrafficKey).GetComponentInChildren<View>(true), Is.Null);
        }

        /// <summary>Assigning a runtime target projects traffic using the authored axes and Unity placement.</summary>
        [UnityTest]
        public IEnumerator SerializedReferenceFrame_RuntimeTargetProjectsTraffic()
        {
            // Arrange
            yield return new EnterPlayMode();
            RealmSetup setup = RealmWithFollowedTarget(false);
            StartWithProjection(setup);

            // Act
            Follow(setup.Realm, EgoKey);

            // Assert
            Assert.That(Vector3.Distance(RootPosition(setup.Realm, TrafficKey), new Vector3(5, 6, -13.25f)),
                Is.LessThan(0.0001f));
        }

        /// <summary>The authored range limits positions relative to a target selected at runtime.</summary>
        [UnityTest]
        public IEnumerator SerializedReferenceFrame_RuntimeTargetUsesAuthoredRange()
        {
            // Arrange
            yield return new EnterPlayMode();
            RealmSetup setup = RealmWithFollowedTarget(false);
            StartWithProjection(setup);
            Follow(setup.Realm, EgoKey);
            LocalProjection projection = FrameProjection(setup.Realm);
            Double3 origin = FrameSource(setup.Realm).Position;

            // Act
            bool projected = projection.TryToUnityPosition(origin + new Double3(101, 0, 0), out _);

            // Assert
            Assert.That(projected, Is.False);
        }

        /// <summary>Changing the followed target preserves an already manifested view.</summary>
        [UnityTest]
        public IEnumerator SerializedReferenceFrame_RetargetingPreservesView()
        {
            // Arrange
            yield return new EnterPlayMode();
            RealmSetup setup = RealmWithFollowedTarget(false);
            SetBlueprint(setup, CreateBlueprint("runtime reference view"));
            StartWithProjection(setup);
            Follow(setup.Realm, EgoKey);
            Ghost root = FindRoot(setup.Realm, TrafficKey);
            View view = root.GetComponentInChildren<View>(true);

            // Act
            Follow(setup.Realm, TrafficKey);

            // Assert
            Assert.That(root.GetComponentInChildren<View>(true), Is.SameAs(view).And.Not.Null);
        }

        /// <summary>A restarted frame waits for a fresh observation from its retained runtime source.</summary>
        [UnityTest]
        public IEnumerator SerializedReferenceFrame_RestartedRuntimeSourceWaitsForPosition()
        {
            // Arrange
            yield return new EnterPlayMode();
            RealmSetup setup = RealmWithFollowedTarget(false);
            StartWithProjection(setup);
            Follow(setup.Realm, TrafficKey);

            // Act
            setup.StopRealm();
            StartWithProjection(setup);

            // Assert
            Assert.That(setup.Realm.ReferenceFrame.HasPosition, Is.False);
        }

        /// <summary>Startup rejects a partially configured followed identity.</summary>
        [Test]
        public void SerializedReferenceFrame_ConfiguredTargetRequiresAnchorAndKind()
        {
            // Arrange
            RealmSetup setup = CreateRealm();
            using (SerializedObject serialized = NewFrameSettings(setup))
            {
                serialized.FindProperty("_referenceSpace").intValue = (int)ReferenceSpace.Geographic;
                serialized.FindProperty("_followGhost").boolValue = true;
                serialized.FindProperty("_referenceEntityId").stringValue = "ego";
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }

            setup.gameObject.SetActive(true);

            // Act
            TestDelegate start = setup.StartRealm;

            // Assert
            Assert.That(start, Throws.InvalidOperationException.With.Message.Contains("Anchor, Kind and entity identity"));
        }

        /// <summary>An unchanged authoring range preserves a range set directly on the frame.</summary>
        [UnityTest]
        public IEnumerator SerializedRange_UnchangedAuthoringPreservesOverride()
        {
            // Arrange
            yield return new EnterPlayMode();
            RealmSetup setup = StartRealmWithRange(out ReferenceFrameSetup authoring);

            // Act
            authoring.Frame.MaxDistance = 400;
            yield return null;

            // Assert
            Assert.That(setup.Realm.ReferenceFrame.MaxDistance, Is.EqualTo(400));
        }

        /// <summary>An authored range edit takes effect after a direct runtime override.</summary>
        [UnityTest]
        public IEnumerator SerializedRange_LiveEditReplacesRuntimeOverride()
        {
            // Arrange
            yield return new EnterPlayMode();
            RealmSetup setup = StartRealmWithRange(out ReferenceFrameSetup authoring);
            authoring.Frame.MaxDistance = 400;
            yield return null;

            // Act
            SetRange(authoring, 500);
            yield return null;

            // Assert
            Assert.That(setup.Realm.ReferenceFrame.MaxDistance, Is.EqualTo(500));
        }

        /// <summary>Starting two enabled reference components for one host is rejected.</summary>
        [Test]
        public void ReferenceFrameComponents_RejectDuplicateHost()
        {
            // Arrange
            RealmSetup setup = CreateRealm();
            setup.gameObject.AddComponent<ReferenceFrameSetup>();
            setup.gameObject.AddComponent<ReferenceFrameSetup>();
            setup.gameObject.SetActive(true);

            // Act
            TestDelegate start = setup.StartRealm;

            // Assert
            Assert.That(start, Throws.InvalidOperationException.With.Message.Contains("one enabled ReferenceFrameSetup"));
        }

        /// <summary>Disabling the frame on one colocated host preserves the other host's registration.</summary>
        /// <param name="disableLocal">Whether to disable the local frame rather than the Realm frame.</param>
        [UnityTest]
        public IEnumerator ReferenceFrameComponents_DisablingOnePreservesTheOther(
            [ValueSource(nameof(LocalAndRealmHosts))] bool disableLocal)
        {
            // Arrange
            yield return new EnterPlayMode();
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
            using (SerializedObject settings = new SerializedObject(local))
            {
                settings.FindProperty("_target").intValue = (int)ReferenceFrameTarget.Anchor;
                settings.ApplyModifiedPropertiesWithoutUndo();
            }

            setup.gameObject.SetActive(true);
            setup.StartRealm();

            // Act
            ReferenceFrameSetup disabled = disableLocal ? local : outer;
            disabled.enabled = false;

            // Assert
            ReferenceFrame remaining = disableLocal ? setup.Realm.ReferenceFrame : anchor.Anchor.ReferenceFrame;
            Assert.That(remaining, Is.SameAs(disableLocal ? outer.Frame : local.Frame));
        }

        private RealmSetup RealmWithAuthoredAxes(Axis up)
        {
            RealmSetup setup = CreateRealm();
            using (SerializedObject serialized = NewFrameSettings(setup))
            {
                SerializedProperty coordinates = serialized.FindProperty("_coordinates");
                coordinates.FindPropertyRelative("_right").intValue = (int)Axis.PositiveY;
                coordinates.FindPropertyRelative("_up").intValue = (int)up;
                coordinates.FindPropertyRelative("_forward").intValue = (int)Axis.PositiveX;
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }

            setup.gameObject.SetActive(true);
            return setup;
        }

        private RealmSetup RealmWithGeographicOrigin(double latitude)
        {
            RealmSetup setup = CreateRealm();
            using (SerializedObject serialized = NewFrameSettings(setup))
            {
                serialized.FindProperty("_referenceSpace").intValue = (int)ReferenceSpace.Geographic;
                SerializedProperty geographic = serialized.FindProperty("_geographicPosition");
                geographic.FindPropertyRelative("_latitudeDegrees").doubleValue = latitude;
                geographic.FindPropertyRelative("_longitudeDegrees").doubleValue = 90;
                geographic.FindPropertyRelative("_heightMeters").doubleValue = 100;
                serialized.FindProperty("_unityPosition").vector3Value = new Vector3(3, 4, 5);
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }

            setup.gameObject.SetActive(true);
            return setup;
        }

        private RealmSetup RealmWithFollowedTarget(bool hasAuthoredTarget)
        {
            RealmSetup setup = CreateRealm();
            AnchorSetup anchor = CreateAnchor(setup, "world");
            anchor.GetComponent<InspectorProvider>().Factory = () => new SpatialDetector();
            using (SerializedObject serialized = NewFrameSettings(setup))
            {
                serialized.FindProperty("_followGhost").boolValue = true;
                if (hasAuthoredTarget)
                {
                    serialized.FindProperty("_referenceAnchorId").stringValue = "world";
                    serialized.FindProperty("_referenceKind").FindPropertyRelative("_id").stringValue = TestKind.Id;
                    serialized.FindProperty("_referenceEntityId").stringValue = "ego";
                }
                else
                {
                    serialized.FindProperty("_unityPosition").vector3Value = new Vector3(5, 6, 7);
                    serialized.FindProperty("_unityRotation").quaternionValue = Quaternion.AngleAxis(90, Vector3.up);
                    serialized.FindProperty("_followRotation").boolValue = false;
                    serialized.FindProperty("_limitDistance").boolValue = true;
                    serialized.FindProperty("_maxDistance").doubleValue = 100;
                    SerializedProperty coordinates = serialized.FindProperty("_coordinates");
                    coordinates.FindPropertyRelative("_right").intValue = (int)Axis.PositiveX;
                    coordinates.FindPropertyRelative("_up").intValue = (int)Axis.PositiveZ;
                    coordinates.FindPropertyRelative("_forward").intValue = (int)Axis.PositiveY;
                }

                serialized.ApplyModifiedPropertiesWithoutUndo();
            }

            return setup;
        }

        private RealmSetup StartRealmWithRange(out ReferenceFrameSetup authoring)
        {
            RealmSetup setup = CreateRealm();
            authoring = setup.gameObject.AddComponent<ReferenceFrameSetup>();
            SetRange(authoring, 2000);
            setup.gameObject.SetActive(true);
            setup.StartRealm();
            return setup;
        }

        private static void SetRange(ReferenceFrameSetup authoring, double range)
        {
            using (SerializedObject settings = new SerializedObject(authoring))
            {
                settings.FindProperty("_limitDistance").boolValue = true;
                settings.FindProperty("_maxDistance").doubleValue = range;
                settings.ApplyModifiedPropertiesWithoutUndo();
            }
        }

        private static SerializedObject NewFrameSettings(RealmSetup setup)
        {
            return new SerializedObject(setup.gameObject.AddComponent<ReferenceFrameSetup>());
        }

        private static void StartWithProjection(RealmSetup setup)
        {
            setup.gameObject.SetActive(true);
            setup.StartRealm();
            UseSynchronousProcessing(setup.Realm);
            setup.Realm.Update();
        }

        private static void Follow(Realm realm, Key key)
        {
            realm.ReferenceFrame.Source = SpatialSetup.Source(realm, key);
            realm.Update();
        }

        private static Ghost FindRoot(Realm realm, Key key)
        {
            if (!realm.TryGetGhost(key, out IGhost root))
            {
                throw new InvalidOperationException("The arranged detector did not publish the expected root.");
            }

            return (Ghost)root;
        }

        private static Vector3 RootPosition(Realm realm, Key key)
        {
            return FindRoot(realm, key).transform.position;
        }

        private static Vector3 Project(LocalProjection projection, Double3 position)
        {
            if (!projection.TryToUnityPosition(position, out Vector3 projected))
            {
                throw new InvalidOperationException("The arranged point could not be projected.");
            }

            return projected;
        }

        private static LocalProjection FrameProjection(Realm realm)
        {
            UseSynchronousProcessing(realm);
            realm.Update();
            if (!SpatialSetup.For(realm).TryGetFrameContext(realm.ReferenceFrame, out ProjectionContext context))
            {
                throw new InvalidOperationException("The arranged frame did not supply a projection context.");
            }

            return new LocalProjection(context.Local.HasPosition, context.Source.Position,
                realm.ReferenceFrame.UnityPosition, context.Local.ToUnityRotation(Quaternion.identity),
                context.Source.Context.Coordinates, realm.ReferenceFrame.MaxDistance, realm.ReferenceFrame.Space);
        }
    }
}
