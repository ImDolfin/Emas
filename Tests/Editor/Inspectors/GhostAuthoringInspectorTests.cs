using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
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
        /// Ghost authoring defers component-card changes until after Inspector creation and tracks trait ownership changes.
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

            // Act. Open the Inspector and change which components the Ghost owns.
            InspectorGhost ghost = root.AddComponent<InspectorGhost>();
            UnityEditor.Editor inspector = null;
            try
            {
                inspector = UnityEditor.Editor.CreateEditor(ghost);

                HideFlags flagsOnCreation = smoothing.hideFlags;
                List<string> serializedRows = ReadVisibleRows(ghost);
                yield return WaitForTraitVisibility(root, true);
                bool initiallyHasEachTrait = ghost.Traits.Count == 3 && ghost.Traits.Contains(smoothing)
                    && ghost.Traits.Contains(extrapolation) && ghost.Traits.Contains(custom);

                Undo.DestroyObjectImmediate(custom);
                Trait[] afterRemoval = ghost.Traits.ToArray();
                custom = Undo.AddComponent<InspectorTrait>(root);
                custom.enabled = false;
                yield return WaitForTraitVisibility(root, true);
                bool includesNewTrait = ghost.Traits.Contains(custom);

                UnityEngine.Object.DestroyImmediate(inspector);
                inspector = null;
                Undo.DestroyObjectImmediate(ghost);
                yield return WaitForTraitVisibility(root, false);
                HideFlags flagsWithoutGhost = smoothing.hideFlags;

                ghost = Undo.AddComponent<InspectorGhost>(root);
                yield return WaitForTraitVisibility(root, true);

                // Assert
                Assert.That(serializedRows, Does.Contain("_customValue"));
                Assert.That(serializedRows.Intersect(new[] { "_anchorId", "_entityId", "_kindId", "_name", "_variant",
                    "_isAvailable" }), Is.Empty);
                Assert.That(flagsOnCreation, Is.EqualTo(HideFlags.DontUnloadUnusedAsset));
                Assert.That(initiallyHasEachTrait, Is.True);
                Assert.That(afterRemoval, Is.EquivalentTo(new Trait[] { smoothing, extrapolation }));
                Assert.That(includesNewTrait, Is.True);
                Assert.That(flagsWithoutGhost, Is.EqualTo(HideFlags.DontUnloadUnusedAsset));
                Assert.That(ghost.Traits, Is.EquivalentTo(new Trait[] { smoothing, extrapolation, custom }));
                Assert.That(smoothing.hideFlags, Is.EqualTo(HideFlags.DontUnloadUnusedAsset | HideFlags.HideInInspector));
                Assert.That(spatial.hideFlags & HideFlags.HideInInspector, Is.EqualTo(HideFlags.None));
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
                // Act. Measure the layout before, during and after a type mismatch.
                SerializedProperty strategy = settings.FindProperty("_strategy");
                float singleHeight = drawer.GetPropertyHeight(single.FindProperty("_strategy"), GUIContent.none);
                float matchedHeight = drawer.GetPropertyHeight(strategy, GUIContent.none);
                bool mixedValues = strategy.FindPropertyRelative("_maneuverTimeConstant").hasMultipleDifferentValues;

                secondExtrapolation.Strategy = new NoExtrapolation();
                settings.Update();
                float mismatchedHeight = drawer.GetPropertyHeight(settings.FindProperty("_strategy"), GUIContent.none);
                secondExtrapolation.Strategy = new SingerExtrapolation { ManeuverTimeConstant = 0.6f };
                settings.Update();
                float restoredHeight = drawer.GetPropertyHeight(settings.FindProperty("_strategy"), GUIContent.none);

                // Assert
                Assert.That(singleHeight, Is.GreaterThan(EditorGUIUtility.singleLineHeight));
                Assert.That(mixedValues, Is.True);
                Assert.That(new[] { matchedHeight, restoredHeight }, Is.All.EqualTo(singleHeight));
                Assert.That(mismatchedHeight, Is.EqualTo(EditorGUIUtility.singleLineHeight));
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

                PrefabUtility.SaveAsPrefabAsset(root, path);
                UnityEngine.Object.DestroyImmediate(inspector);
                inspector = null;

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
        /// Verifies that one serialized edit group restores built-in and application trait settings and toggles.
        /// </summary>
        [Test]
        public void GhostAuthoring_GroupedTraitSettingsSupportUndo()
        {
            // Arrange
            GameObject root = new GameObject("Undo trait edits");
            Track(root);
            root.SetActive(false);
            root.AddComponent<Ghost>();
            Smoothing smoothing = root.AddComponent<Smoothing>();
            Extrapolation extrapolation = root.AddComponent<Extrapolation>();
            InspectorTrait custom = root.AddComponent<InspectorTrait>();
            smoothing.enabled = false;
            extrapolation.enabled = false;
            custom.enabled = false;
            var before = ReadTraitSettings(smoothing, extrapolation, custom);

            // Act. Edit built-in and custom fields in one group and replay it.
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
                var afterUndo = ReadTraitSettings(smoothing, extrapolation, custom);
                Undo.PerformRedo();

                // Assert
                Assert.That(afterUndo, Is.EqualTo(before));
                Assert.That(ReadTraitSettings(smoothing, extrapolation, custom),
                    Is.EqualTo((0.15f, 0.03f, 0.2f, typeof(CoordinatedTurnExtrapolation), 23, true, true, true)));
            }
            finally
            {
                Undo.ClearUndo(smoothing);
                Undo.ClearUndo(extrapolation);
                Undo.ClearUndo(custom);
            }
        }

        /// <summary>A serialized strategy retains its concrete type and fields when the prefab is reopened.</summary>
        /// <param name="strategy">The strategy written through Unity's managed reference field.</param>
        /// <param name="settingsRows">The number of settings rows below the Inspector's strategy selector.</param>
        [TestCaseSource(nameof(StrategyCases))]
        public void ExtrapolationAuthoring_SavedStrategyRetainsItsFields(IExtrapolationStrategy strategy, int settingsRows)
        {
            // Arrange
            GameObject root = new GameObject("strategy prefab");
            Track(root);
            root.SetActive(false);
            root.AddComponent<Ghost>();
            Extrapolation extrapolation = root.AddComponent<Extrapolation>();
            ExtrapolationStrategyDrawer drawer = new ExtrapolationStrategyDrawer();
            string path = AssetDatabase.GenerateUniqueAssetPath("Assets/EmasStrategyAuthoring.prefab");
            GameObject contents = null;
            string expectedFields = JsonUtility.ToJson(strategy);

            try
            {
                // Act. Save the edited managed reference and read it from a new prefab instance.
                float height;
                using (SerializedObject settings = new SerializedObject(extrapolation))
                {
                    SerializedProperty property = settings.FindProperty("_strategy");
                    property.managedReferenceValue = strategy;
                    settings.ApplyModifiedPropertiesWithoutUndo();
                    height = drawer.GetPropertyHeight(property, GUIContent.none);
                }

                PrefabUtility.SaveAsPrefabAsset(root, path);
                contents = PrefabUtility.LoadPrefabContents(path);
                IExtrapolationStrategy restored = contents.GetComponent<Extrapolation>().Strategy;

                // Assert
                Assert.That(restored, Is.TypeOf(strategy.GetType()));
                Assert.That(JsonUtility.ToJson(restored), Is.EqualTo(expectedFields));
                float line = EditorGUIUtility.singleLineHeight;
                Assert.That(height, Is.EqualTo(line + settingsRows * (line + EditorGUIUtility.standardVerticalSpacing)));
            }
            finally
            {
                if (contents != null)
                {
                    PrefabUtility.UnloadPrefabContents(contents);
                }

                AssetDatabase.DeleteAsset(path);
            }
        }

        private static IEnumerable<TestCaseData> StrategyCases()
        {
            yield return new TestCaseData(new SingerExtrapolation { ManeuverTimeConstant = 0.35f }, 1)
                .SetName("SingerStrategy_RetainsManeuverTimeConstant");
            yield return new TestCaseData(new SplineExtrapolation(), 0)
                .SetName("SplineStrategy_RetainsTypeWithoutSettings");
            yield return new TestCaseData(new ConstantTurnAccelerationExtrapolation
            {
                UseBankAngleWhenRatesUnavailable = false,
                Gravity = 12f
            }, 1).SetName("ConstantTurnAccelerationStrategy_RetainsBankAndGravity");
            yield return new TestCaseData(new ConstantTurnClimbAccelerationExtrapolation
            {
                UseBankAngleWhenRatesUnavailable = false,
                Gravity = 11f
            }, 1).SetName("ConstantTurnClimbAccelerationStrategy_RetainsBankAndGravity");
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

                if (EditorApplication.timeSinceStartup >= deadline)
                {
                    throw new TimeoutException("Trait component visibility did not follow its current Ghost ownership.");
                }

                yield return null;
            }
        }

        private static List<string> ReadVisibleRows(Ghost ghost)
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

                return visible;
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

        private static (float, float, float, Type, int, bool, bool, bool) ReadTraitSettings(
            Smoothing smoothing, Extrapolation extrapolation, InspectorTrait custom)
        {
            return (smoothing.PositionHalfLife, smoothing.RotationHalfLife, extrapolation.MaximumExtrapolation,
                extrapolation.Strategy?.GetType(), custom.Value, smoothing.enabled, extrapolation.enabled, custom.enabled);
        }
    }
}
