using System;
using System.Collections;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Editor.Tests
{
    /// <summary>
    /// Verifies blueprint and Realm settings authored through Unity serialization.
    /// </summary>
    public sealed class BlueprintInspectorTests : InspectorTestFixture
    {
        /// <summary>
        /// Startup rejects an incomplete serialized variant before exposing the Realm or starting an Anchor.
        /// </summary>
        [Test]
        public void SerializedBlueprint_IncompleteRowPreventsRealmStartup()
        {
            // Arrange. Serialized authoring can leave a named row without its prefab.
            ManifestationBlueprint blueprint = CreateBlueprint(null);
            using (SerializedObject serialized = new SerializedObject(blueprint))
            {
                SerializedProperty rows = serialized.FindProperty("_variants");
                rows.arraySize = 1;
                rows.GetArrayElementAtIndex(0).FindPropertyRelative("_name").stringValue = "car";
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }

            RealmSetup setup = CreateRealm();
            SetBlueprint(setup, blueprint);
            AnchorSetup anchor = CreateAnchor(setup, "cars");
            setup.gameObject.SetActive(true);

            // Act
            Exception error = Assert.Catch(() => setup.StartRealm());

            // Assert
            Assert.That(error, Is.TypeOf<InvalidOperationException>());
            Assert.That(error.Message, Does.Contain("car").And.Contain("prefab"));
            Assert.That(setup.Realm, Is.Null);
            Assert.That(anchor.Anchor, Is.Null);
        }

        /// <summary>
        /// Undo restores a removed inline row, with its original name and prefab, at its reordered index.
        /// </summary>
        [Test]
        public void SerializedBlueprint_UndoRestoresRemovedInlineRow()
        {
            // Arrange
            ManifestationBlueprint blueprint = CreateBlueprint(null);
            GameObject full = new GameObject("full");
            GameObject low = new GameObject("low");
            Track(full);
            Track(low);
            blueprint.Configure(TestKind, null, new[]
            {
                new ManifestationVariant("car", full),
                new ManifestationVariant("car_low", low)
            }, null);

            ManifestationBlueprint copy = CreateBlueprint(null);
            EditorUtility.CopySerialized(blueprint, copy);
            using (SerializedObject serialized = new SerializedObject(copy))
            {
                SerializedProperty rows = serialized.FindProperty("_variants");
                rows.MoveArrayElement(1, 0);
                serialized.ApplyModifiedPropertiesWithoutUndo();
                Undo.IncrementCurrentGroup();
                rows.DeleteArrayElementAtIndex(0);
                serialized.ApplyModifiedProperties();
                Undo.FlushUndoRecordObjects();

                try
                {
                    // Act. Capture all three states of the same serialized edit.
                    var afterDelete = ReadRows(serialized);
                    Undo.PerformUndo();
                    var afterUndo = ReadRows(serialized);
                    Undo.PerformRedo();
                    var afterRedo = ReadRows(serialized);

                    // Assert
                    Assert.That(afterDelete, Is.EqualTo(new[] { ("car", full) }));
                    Assert.That(afterUndo, Is.EqualTo(new[] { ("car_low", low), ("car", full) }));
                    Assert.That(afterRedo, Is.EqualTo(afterDelete));
                }
                finally
                {
                    Undo.ClearUndo(copy);
                }
            }
        }

        /// <summary>
        /// Prefab startup rejects an anchor without a provider before exposing a partially configured Realm.
        /// </summary>
        [Test]
        public void AnchorWithoutProvider_FailsBeforeRealmCreation()
        {
            // Arrange
            RealmSetup setup = CreateRealm();
            AnchorSetup anchor = setup.gameObject.AddComponent<AnchorSetup>();
            setup.gameObject.SetActive(true);

            // Act
            Exception error = Assert.Catch(() => setup.StartRealm());

            // Assert
            Assert.That(error, Is.TypeOf<InvalidOperationException>());
            Assert.That(error.Message, Does.Contain("IDetectorProvider"));
            Assert.That(setup.Realm, Is.Null);
            Assert.That(anchor.Anchor, Is.Null);
        }

        /// <summary>
        /// Live edits to the Realm's automatic view setting affect every Anchor and preserve explicit view requests.
        /// </summary>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator SerializedAutomaticViews_AppliesAcrossAnchors()
        {
            // Arrange
            yield return new EnterPlayMode();
            RealmSetup setup = CreateRealm();
            SetBlueprint(setup, CreateBlueprint("realm view"));
            CreateAnchor(setup, "first");
            CreateAnchor(setup, "second");
            using (SerializedObject settings = new SerializedObject(setup))
            {
                SetAutomaticViews(settings, false);
                setup.gameObject.SetActive(true);
                setup.StartRealm();
                setup.Realm.Update();

                Ghost first = (Ghost)setup.Realm.Query().InAnchor("first").Single();
                Ghost second = (Ghost)setup.Realm.Query().InAnchor("second").Single();
                View firstBeforeEnable = first.GetComponentInChildren<View>(true);
                View secondBeforeEnable = second.GetComponentInChildren<View>(true);
                View manual = setup.Realm.Manifest(first);

                // Act. Toggle automatic views with a new Anchor attached while the policy is off.
                SetAutomaticViews(settings, true);
                yield return null;
                View secondAfterEnable = second.GetComponentInChildren<View>(true);
                SetAutomaticViews(settings, false);
                yield return null;
                CreateAnchor(setup, "later");
                yield return null;
                Ghost later = (Ghost)setup.Realm.Query().InAnchor("later").Single();
                View laterWhileDisabled = later.GetComponentInChildren<View>(true);
                View manualAfterDisable = first.GetComponentInChildren<View>(true);
                SetAutomaticViews(settings, true);
                yield return null;

                // Assert
                Assert.That(new[] { firstBeforeEnable, secondBeforeEnable, laterWhileDisabled }, Is.All.Null);
                Assert.That(manual, Is.Not.Null);
                Assert.That(manualAfterDisable, Is.SameAs(manual));
                Assert.That(secondAfterEnable, Is.Not.Null);
                View laterView = later.GetComponentInChildren<View>(true);
                Assert.That(laterView, Is.Not.Null);
                Assert.That(new[] { secondAfterEnable.gameObject.name, laterView.gameObject.name },
                    Is.All.EqualTo("realm view"));
            }
        }

        /// <summary>
        /// A live processing distance edit follows Unity Undo and Redo and persists through restart.
        /// </summary>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator SerializedProcessingDistance_LiveEditsSupportUndo()
        {
            // Arrange
            yield return new EnterPlayMode();
            RealmSetup setup = CreateRealm();
            using (SerializedObject settings = new SerializedObject(setup))
            {
                settings.FindProperty("_limitPoseProcessing").boolValue = true;
                settings.FindProperty("_poseProcessingDistance").doubleValue = 250;
                settings.ApplyModifiedPropertiesWithoutUndo();
                setup.gameObject.SetActive(true);
                setup.StartRealm();
                yield return null;

                try
                {
                    // Act. Edit the running Realm and replay that edit.
                    Undo.IncrementCurrentGroup();
                    settings.Update();
                    Undo.RegisterCompleteObjectUndo(setup, "Edit processing distance");
                    settings.FindProperty("_poseProcessingDistance").doubleValue = 125;
                    settings.ApplyModifiedPropertiesWithoutUndo();
                    yield return null;
                    double? edited = SpatialSetup.For(setup.Realm).ProcessingDistance;

                    SpatialSetup.For(setup.Realm).ProcessingDistance = 90;
                    yield return null;
                    double? runtimeOverride = SpatialSetup.For(setup.Realm).ProcessingDistance;

                    Undo.PerformUndo();
                    yield return null;
                    double? undone = SpatialSetup.For(setup.Realm).ProcessingDistance;
                    settings.Update();
                    double undoAuthored = settings.FindProperty("_poseProcessingDistance").doubleValue;

                    Undo.PerformRedo();
                    yield return null;
                    double? redone = SpatialSetup.For(setup.Realm).ProcessingDistance;
                    settings.Update();
                    double redoAuthored = settings.FindProperty("_poseProcessingDistance").doubleValue;

                    settings.Update();
                    settings.FindProperty("_limitPoseProcessing").boolValue = false;
                    settings.ApplyModifiedPropertiesWithoutUndo();
                    yield return null;
                    double? cleared = SpatialSetup.For(setup.Realm).ProcessingDistance;

                    settings.Update();
                    settings.FindProperty("_limitPoseProcessing").boolValue = true;
                    settings.ApplyModifiedPropertiesWithoutUndo();
                    setup.StopRealm();
                    setup.StartRealm();
                    double? restarted = SpatialSetup.For(setup.Realm).ProcessingDistance;

                    // Assert
                    Assert.That(edited, Is.EqualTo(125));
                    Assert.That(runtimeOverride, Is.EqualTo(90));
                    Assert.That(undone, Is.EqualTo(250), "Authored distance after Undo: " + undoAuthored);
                    Assert.That(redone, Is.EqualTo(edited), "Authored distance after Redo: " + redoAuthored);
                    Assert.That(cleared, Is.Null);
                    Assert.That(restarted, Is.EqualTo(edited));
                }
                finally
                {
                    Undo.ClearUndo(setup);
                }
            }
        }

        /// <summary>Invalid Realm processing radii prevent startup before any source population is created.</summary>
        /// <param name="invalid">The invalid authored distance.</param>
        [TestCase(0d)]
        [TestCase(double.NaN)]
        [TestCase(double.PositiveInfinity)]
        public void SerializedRealmProcessingDistance_ValidatesBeforeStartingSources(double invalid)
        {
            // Arrange
            RealmSetup setup = CreateRealm();
            CreateAnchor(setup, "limited processing");
            using (SerializedObject settings = new SerializedObject(setup))
            {
                settings.FindProperty("_limitPoseProcessing").boolValue = true;
                settings.FindProperty("_poseProcessingDistance").doubleValue = invalid;
                settings.ApplyModifiedPropertiesWithoutUndo();
            }
            setup.gameObject.SetActive(true);

            // Act
            Exception error = Assert.Catch(() => setup.StartRealm());

            // Assert
            Assert.That(error, Is.TypeOf<InvalidOperationException>());
            Assert.That(error.Message, Does.Contain("pose processing distance must be positive and finite"));
            Assert.That(setup.Realm, Is.Null);
        }

        private static (string Name, GameObject Prefab)[] ReadRows(SerializedObject blueprint)
        {
            blueprint.Update();
            SerializedProperty rows = blueprint.FindProperty("_variants");
            var values = new (string Name, GameObject Prefab)[rows.arraySize];
            for (int index = 0; index < rows.arraySize; index++)
            {
                SerializedProperty row = rows.GetArrayElementAtIndex(index);
                values[index] = (row.FindPropertyRelative("_name").stringValue,
                    (GameObject)row.FindPropertyRelative("_prefab").objectReferenceValue);
            }

            return values;
        }

        private static void SetAutomaticViews(SerializedObject settings, bool enabled)
        {
            settings.Update();
            settings.FindProperty("_automaticViews").boolValue = enabled;
            settings.ApplyModifiedPropertiesWithoutUndo();
        }
    }
}
