using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Editor.Tests
{
    /// <summary>
    /// Verifies Inspector trait editing and prefab serialization for authored Ghosts.
    /// </summary>
    public sealed class GhostAuthoringInspectorTests : InspectorTestFixture
    {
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

        /// <summary>
        /// Ghost authoring defers component-card changes until after Inspector creation while settings and component edits
        /// retain Undo.
        /// </summary>
        /// <returns>An iterator that waits for delayed editor visibility updates after component changes.</returns>
        [UnityTest]
        public IEnumerator GhostAuthoring_HidesOwnedTraitsAndKeepsSettingsEditable()
        {
            // Arrange
            GameObject root = new GameObject("ghost authoring");
            Track(root);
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

            // Act. Add the Ghost and open its Inspector.
            InspectorGhost ghost = root.AddComponent<InspectorGhost>();
            UnityEditor.Editor inspector = null;
            try
            {
                inspector = UnityEditor.Editor.CreateEditor(ghost);

                // Assert
                Assert.That(smoothing.hideFlags, Is.EqualTo(HideFlags.DontUnloadUnusedAsset),
                    "Creating an Inspector must not rebuild its component cards " +
                    "before Unity finishes creating the editor list.");
                AssertGhostAuthoringMetadata(ghost);
                yield return WaitForTraitVisibility(root, true);
                Assert.That(ghost.Traits, Is.EquivalentTo(new Trait[] { smoothing, extrapolation, custom }));
                Assert.That(spatial.hideFlags & HideFlags.HideInInspector, Is.EqualTo(HideFlags.None));
                Assert.That(smoothing.hideFlags & HideFlags.DontUnloadUnusedAsset, Is.EqualTo(HideFlags.DontUnloadUnusedAsset));
                AssertTraitSettingsSupportUndo(smoothing, extrapolation, custom);

                // Act and assert. Remove and add the custom trait through Unity's Undo API.
                Undo.DestroyObjectImmediate(custom);
                Assert.That(ghost.Traits, Is.EquivalentTo(new Trait[] { smoothing, extrapolation }));
                custom = Undo.AddComponent<InspectorTrait>(root);
                custom.enabled = false;
                yield return WaitForTraitVisibility(root, true);
                Assert.That(ghost.Traits, Has.Member(custom));
                Assert.That(custom.enabled, Is.False);

                // Act and assert. Remove the Ghost and restore visibility to the remaining traits.
                UnityEngine.Object.DestroyImmediate(inspector);
                inspector = null;
                Undo.DestroyObjectImmediate(ghost);
                yield return WaitForTraitVisibility(root, false);
                Assert.That(smoothing.hideFlags, Is.EqualTo(HideFlags.DontUnloadUnusedAsset));

                // Act and assert. Add the Ghost back and verify the trait rows and flags.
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
            // Arrange
            GameObject first = new GameObject("first strategy root");
            GameObject second = new GameObject("second strategy root");
            Track(first);
            Track(second);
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
                // Act. Measure the layout for compatible strategy selections.
                SerializedProperty strategy = settings.FindProperty("_strategy");
                float singleHeight = drawer.GetPropertyHeight(single.FindProperty("_strategy"), GUIContent.none);

                // Assert
                Assert.That(singleHeight, Is.GreaterThan(EditorGUIUtility.singleLineHeight));
                Assert.That(drawer.GetPropertyHeight(strategy, GUIContent.none), Is.EqualTo(singleHeight));
                Assert.That(strategy.FindPropertyRelative("_maneuverTimeConstant").hasMultipleDifferentValues, Is.True);

                // Act and assert. Use different strategy types and hide the shared settings.
                secondExtrapolation.Strategy = new NoExtrapolation();
                settings.Update();
                strategy = settings.FindProperty("_strategy");
                Assert.That(drawer.GetPropertyHeight(strategy, GUIContent.none), Is.EqualTo(EditorGUIUtility.singleLineHeight));

                // Act and assert. Restore compatible types with different values.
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
            // Arrange
            GameObject root = new GameObject("ghost trait prefab");
            Track(root);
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
                // Act. Apply Inspector edits before saving the prefab.
                inspector = UnityEditor.Editor.CreateEditor(ghost);
                yield return WaitForTraitVisibility(root, true);
                SetSerializedTraitSettings(smoothing, extrapolation, false);

                // Act and assert. Save the edited prefab.
                Assert.That(PrefabUtility.SaveAsPrefabAsset(root, path), Is.Not.Null);
                UnityEngine.Object.DestroyImmediate(inspector);
                inspector = null;

                // Act. Reopen the prefab contents in a new Inspector.
                contents = PrefabUtility.LoadPrefabContents(path);
                Ghost restored = contents.GetComponent<Ghost>();
                Smoothing restoredSmoothing = contents.GetComponent<Smoothing>();
                Extrapolation restoredExtrapolation = contents.GetComponent<Extrapolation>();
                inspector = UnityEditor.Editor.CreateEditor(restored);
                yield return WaitForTraitVisibility(contents, true);

                // Assert. Check the loaded values and visibility.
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

                // Act and assert. Round-trip Singer settings.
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

                // Act and assert. Round-trip the spline strategy.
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

                // Act and assert. Round-trip constant-turn acceleration settings.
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

                // Act and assert. Round-trip constant-turn climb acceleration settings.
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
    }
}
