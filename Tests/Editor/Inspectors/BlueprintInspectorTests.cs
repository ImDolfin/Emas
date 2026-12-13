using System.Collections;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Editor.Tests
{
    /// <summary>Verifies blueprint and Realm settings authored through Unity serialization.</summary>
    public sealed class BlueprintInspectorTests : InspectorTestFixture
    {
        /// <summary>An incomplete serialized variant identifies the missing prefab during startup.</summary>
        [Test]
        public void SerializedBlueprint_IncompleteRowIdentifiesMissingPrefab()
        {
            // Arrange
            RealmSetup setup = RealmWithIncompleteBlueprint();

            // Act
            TestDelegate start = setup.StartRealm;

            // Assert
            Assert.That(start, Throws.InvalidOperationException.With.Message.Matches("car.*prefab"));
        }

        /// <summary>A rejected blueprint leaves the Realm unpublished.</summary>
        [Test]
        public void SerializedBlueprint_IncompleteRowLeavesRealmUnpublished()
        {
            // Arrange
            RealmSetup setup = RealmWithIncompleteBlueprint();

            // Act
            RecordRejectedStartup(setup);

            // Assert
            Assert.That(setup.Realm, Is.Null);
        }

        /// <summary>A rejected blueprint leaves its Anchor unstarted.</summary>
        [Test]
        public void SerializedBlueprint_IncompleteRowLeavesAnchorUnstarted()
        {
            // Arrange
            RealmSetup setup = RealmWithIncompleteBlueprint();
            AnchorSetup anchor = CreateAnchor(setup, "cars");

            // Act
            RecordRejectedStartup(setup);

            // Assert
            Assert.That(anchor.Anchor, Is.Null);
        }

        /// <summary>Removing an inline variant preserves the other row in the serialized blueprint.</summary>
        [Test]
        public void SerializedBlueprint_DeletingInlineRowPreservesOtherRows()
        {
            // Arrange
            ManifestationBlueprint blueprint = CreateReorderedBlueprint(out GameObject full, out _);
            try
            {
                // Act
                DeleteFirstRow(blueprint);

                // Assert
                Assert.That(ReadRows(blueprint), Is.EqualTo(new[] { ("car", full) }));
            }
            finally
            {
                Undo.ClearUndo(blueprint);
            }
        }

        /// <summary>Undo restores a deleted variant at its reordered index with its name and prefab.</summary>
        [Test]
        public void SerializedBlueprint_UndoRestoresRemovedInlineRow()
        {
            // Arrange
            ManifestationBlueprint blueprint = CreateReorderedBlueprint(out GameObject full, out GameObject low);
            try
            {
                DeleteFirstRow(blueprint);

                // Act
                Undo.PerformUndo();

                // Assert
                Assert.That(ReadRows(blueprint), Is.EqualTo(new[] { ("car_low", low), ("car", full) }));
            }
            finally
            {
                Undo.ClearUndo(blueprint);
            }
        }

        /// <summary>Redo removes the restored inline variant again.</summary>
        [Test]
        public void SerializedBlueprint_RedoRemovesRestoredInlineRow()
        {
            // Arrange
            ManifestationBlueprint blueprint = CreateReorderedBlueprint(out GameObject full, out _);
            try
            {
                DeleteFirstRow(blueprint);
                Undo.PerformUndo();

                // Act
                Undo.PerformRedo();

                // Assert
                Assert.That(ReadRows(blueprint), Is.EqualTo(new[] { ("car", full) }));
            }
            finally
            {
                Undo.ClearUndo(blueprint);
            }
        }

        /// <summary>Startup identifies the missing provider on an authored Anchor.</summary>
        [Test]
        public void AnchorWithoutProvider_RejectsStartup()
        {
            // Arrange
            RealmSetup setup = CreateRealm();
            setup.gameObject.AddComponent<AnchorSetup>();
            setup.gameObject.SetActive(true);

            // Act
            TestDelegate start = setup.StartRealm;

            // Assert
            Assert.That(start, Throws.InvalidOperationException.With.Message.Contains("IDetectorProvider"));
        }

        /// <summary>Enabling automatic views applies the authored prefab across existing Anchors.</summary>
        [UnityTest]
        public IEnumerator SerializedAutomaticViews_EnabledUsesBlueprintAcrossAnchors()
        {
            // Arrange
            yield return new EnterPlayMode();
            RealmSetup setup = StartRealmWithViewBlueprint();

            // Act
            SetAutomaticViews(setup, true);
            yield return null;

            // Assert
            string[] prefabNames = { ViewInAnchor(setup, "first")?.name, ViewInAnchor(setup, "second")?.name };
            Assert.That(prefabNames, Is.All.EqualTo("realm view"));
        }

        /// <summary>An Anchor added while automatic requests are disabled does not create an automatic view.</summary>
        [UnityTest]
        public IEnumerator SerializedAutomaticViews_DisabledSkipsNewAnchor()
        {
            // Arrange
            yield return new EnterPlayMode();
            RealmSetup setup = StartRealmWithViewBlueprint();

            // Act
            CreateAnchor(setup, "later");
            yield return null;

            // Assert
            Assert.That(ViewInAnchor(setup, "later"), Is.Null);
        }

        /// <summary>Re-enabling automatic requests applies the authored prefab to a recently added Anchor.</summary>
        [UnityTest]
        public IEnumerator SerializedAutomaticViews_ReenabledIncludesNewAnchor()
        {
            // Arrange
            yield return new EnterPlayMode();
            RealmSetup setup = StartRealmWithViewBlueprint();
            CreateAnchor(setup, "later");
            yield return null;

            // Act
            SetAutomaticViews(setup, true);
            yield return null;

            // Assert
            Assert.That(ViewInAnchor(setup, "later")?.name, Is.EqualTo("realm view"));
        }

        /// <summary>Turning off automatic requests preserves an explicitly requested view.</summary>
        [UnityTest]
        public IEnumerator SerializedAutomaticViews_DisablingPreservesExplicitView()
        {
            // Arrange
            yield return new EnterPlayMode();
            RealmSetup setup = StartRealmWithViewBlueprint();
            View manual = setup.Realm.Manifest(setup.Realm.Query().InAnchor("first").Single());
            SetAutomaticViews(setup, true);
            yield return null;

            // Act
            SetAutomaticViews(setup, false);
            yield return null;

            // Assert
            Assert.That(ViewInAnchor(setup, "first"), Is.SameAs(manual).And.Not.Null);
        }

        private RealmSetup RealmWithIncompleteBlueprint()
        {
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
            setup.gameObject.SetActive(true);
            return setup;
        }

        private static void RecordRejectedStartup(RealmSetup setup)
        {
            try
            {
                setup.StartRealm();
            }
            catch (System.InvalidOperationException)
            {
                // The caller verifies the state left behind by a rejected startup.
            }
        }

        private ManifestationBlueprint CreateReorderedBlueprint(out GameObject full, out GameObject low)
        {
            ManifestationBlueprint blueprint = CreateBlueprint(null);
            full = new GameObject("full");
            low = new GameObject("low");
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
                serialized.FindProperty("_variants").MoveArrayElement(1, 0);
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }

            return copy;
        }

        private static void DeleteFirstRow(ManifestationBlueprint blueprint)
        {
            using (SerializedObject serialized = new SerializedObject(blueprint))
            {
                Undo.IncrementCurrentGroup();
                serialized.FindProperty("_variants").DeleteArrayElementAtIndex(0);
                serialized.ApplyModifiedProperties();
                Undo.FlushUndoRecordObjects();
            }
        }

        private static (string Name, GameObject Prefab)[] ReadRows(ManifestationBlueprint blueprint)
        {
            using (SerializedObject serialized = new SerializedObject(blueprint))
            {
                SerializedProperty rows = serialized.FindProperty("_variants");
                var values = new (string Name, GameObject Prefab)[rows.arraySize];
                for (int index = 0; index < rows.arraySize; index++)
                {
                    SerializedProperty row = rows.GetArrayElementAtIndex(index);
                    values[index] = (row.FindPropertyRelative("_name").stringValue,
                        (GameObject)row.FindPropertyRelative("_prefab").objectReferenceValue);
                }

                return values;
            }
        }

        private RealmSetup StartRealmWithViewBlueprint()
        {
            RealmSetup setup = CreateRealm();
            SetBlueprint(setup, CreateBlueprint("realm view"));
            CreateAnchor(setup, "first");
            CreateAnchor(setup, "second");
            SetAutomaticViews(setup, false);
            setup.gameObject.SetActive(true);
            setup.StartRealm();
            setup.Realm.Update();
            return setup;
        }

        private static View ViewInAnchor(RealmSetup setup, string anchorId)
        {
            Ghost root = (Ghost)setup.Realm.Query().InAnchor(anchorId).Single();
            return root.GetComponentInChildren<View>(true);
        }

        private static void SetAutomaticViews(RealmSetup setup, bool enabled)
        {
            using (SerializedObject serialized = new SerializedObject(setup))
            {
                serialized.FindProperty("_automaticViews").boolValue = enabled;
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }
        }
    }
}
