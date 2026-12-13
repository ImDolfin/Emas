using System;
using System.Collections;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Editor.Tests
{
    /// <summary>
    /// Verifies blueprint editing and serialized Realm and Anchor startup settings.
    /// </summary>
    public sealed class BlueprintInspectorTests : InspectorTestFixture
    {
        /// <summary>
        /// Incomplete and duplicate inline rows identify the offending name or prefab before registration.
        /// </summary>
        [Test]
        public void SerializedBlueprint_RejectsInvalidVariants()
        {
            // Fix the table one step at a time so each check tests a separate error.
            ManifestationBlueprint blueprint = CreateBlueprint(null);
            GameObject prefab = new GameObject("row prefab");
            Track(prefab);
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
            Track(full);
            Track(low);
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

            // Start the authored setup before reading any runtime state.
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

            yield return AssertLiveViewPolicy(setup, serialized, frameSettings);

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

        private static IEnumerator AssertLiveViewPolicy(
            RealmSetup setup, SerializedObject serialized, SerializedObject frameSettings)
        {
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
        }
    }
}
