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

        /// <summary>The Ghost Inspector exposes the authored application field.</summary>
        [Test]
        public void GhostAuthoring_LeavesApplicationFieldVisible()
        {
            // Arrange
            InspectorGhost ghost = CreateGhostRoot().AddComponent<InspectorGhost>();

            // Act
            List<string> rows = ReadVisibleRows(ghost);

            // Assert
            Assert.That(rows, Does.Contain("_customValue"));
        }

        /// <summary>The Ghost Inspector hides identity and availability fields managed by tracking.</summary>
        [Test]
        public void GhostAuthoring_HidesTrackingFields()
        {
            // Arrange
            InspectorGhost ghost = CreateGhostRoot().AddComponent<InspectorGhost>();
            string[] trackingFields = { "_anchorId", "_entityId", "_kindId", "_name", "_variant", "_isAvailable" };

            // Act
            List<string> rows = ReadVisibleRows(ghost);

            // Assert
            Assert.That(rows.Intersect(trackingFields), Is.Empty);
        }

        /// <summary>Trait card visibility updates after Inspector creation returns.</summary>
        [UnityTest]
        public IEnumerator GhostAuthoring_DefersVisibilityWhileCreatingInspector()
        {
            // Arrange
            GameObject root = CreateGhostRoot();
            Smoothing smoothing = root.AddComponent<Smoothing>();
            smoothing.hideFlags = HideFlags.DontUnloadUnusedAsset;
            yield return WaitForTraitVisibility(root, false);
            InspectorGhost ghost = root.AddComponent<InspectorGhost>();

            // Act
            UnityEditor.Editor inspector = UnityEditor.Editor.CreateEditor(ghost);
            try
            {
                HideFlags flagsOnCreation = smoothing.hideFlags;
                yield return WaitForTraitVisibility(root, true);

                // Assert
                Assert.That(flagsOnCreation, Is.EqualTo(HideFlags.DontUnloadUnusedAsset));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(inspector);
            }
        }

        /// <summary>Adding Ghost ownership hides trait cards and preserves their prior flags.</summary>
        [UnityTest]
        public IEnumerator GhostAuthoring_HidesOwnedTraitCard()
        {
            // Arrange
            GameObject root = CreateGhostRoot();
            Smoothing smoothing = root.AddComponent<Smoothing>();
            smoothing.hideFlags = HideFlags.DontUnloadUnusedAsset;
            yield return WaitForTraitVisibility(root, false);
            InspectorGhost ghost = root.AddComponent<InspectorGhost>();

            // Act
            UnityEditor.Editor inspector = UnityEditor.Editor.CreateEditor(ghost);
            try
            {
                yield return WaitForTraitVisibility(root, true);

                // Assert
                Assert.That(smoothing.hideFlags, Is.EqualTo(HideFlags.DontUnloadUnusedAsset | HideFlags.HideInInspector));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(inspector);
            }
        }

        /// <summary>Removing Ghost ownership restores the trait's previous visibility flags.</summary>
        [UnityTest]
        public IEnumerator GhostAuthoring_RemovingGhostRestoresTraitVisibility()
        {
            // Arrange
            GameObject root = CreateGhostRoot();
            Smoothing smoothing = root.AddComponent<Smoothing>();
            smoothing.hideFlags = HideFlags.DontUnloadUnusedAsset;
            InspectorGhost ghost = root.AddComponent<InspectorGhost>();
            UnityEditor.Editor inspector = UnityEditor.Editor.CreateEditor(ghost);
            try
            {
                yield return WaitForTraitVisibility(root, true);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(inspector);
            }

            // Act
            try
            {
                Undo.DestroyObjectImmediate(ghost);
                yield return WaitForTraitVisibility(root, false);

                // Assert
                Assert.That(smoothing.hideFlags, Is.EqualTo(HideFlags.DontUnloadUnusedAsset));
            }
            finally
            {
                Undo.ClearUndo(root);
                Undo.ClearUndo(smoothing);
            }
        }

        /// <summary>The Ghost's trait list updates when an authored trait component is removed.</summary>
        [Test]
        public void GhostAuthoring_RemovingTraitUpdatesOwnedList()
        {
            // Arrange
            GameObject root = CreateGhostRoot();
            InspectorGhost ghost = root.AddComponent<InspectorGhost>();
            Smoothing retained = root.AddComponent<Smoothing>();
            InspectorTrait removed = root.AddComponent<InspectorTrait>();

            // Act
            UnityEngine.Object.DestroyImmediate(removed);

            // Assert
            Assert.That(ghost.Traits, Is.EqualTo(new Trait[] { retained }));
        }

        /// <summary>A trait added through the editor becomes part of the Ghost's trait list.</summary>
        [Test]
        public void GhostAuthoring_AddingTraitUpdatesOwnedList()
        {
            // Arrange
            GameObject root = CreateGhostRoot();
            InspectorGhost ghost = root.AddComponent<InspectorGhost>();
            root.AddComponent<Smoothing>();

            // Act
            InspectorTrait added = root.AddComponent<InspectorTrait>();

            // Assert
            Assert.That(ghost.Traits, Does.Contain(added));
        }

        /// <summary>Multi-object strategy layout shows model settings only when the selected types agree.</summary>
        /// <param name="compatible">Whether both selected components use Singer extrapolation.</param>
        /// <param name="rows">The expected number of rows.</param>
        [TestCase(true, 2, TestName = "ExtrapolationAuthoring_CompatibleSelectionShowsSettings")]
        [TestCase(false, 1, TestName = "ExtrapolationAuthoring_MixedStrategiesHideSettings")]
        public void ExtrapolationAuthoring_MultiObjectLayoutShowsApplicableSettings(bool compatible, int rows)
        {
            // Arrange
            Extrapolation first = CreateGhostRoot().AddComponent<Extrapolation>();
            Extrapolation second = CreateGhostRoot().AddComponent<Extrapolation>();
            first.Strategy = new SingerExtrapolation { ManeuverTimeConstant = 0.35f };
            second.Strategy = compatible
                ? (IExtrapolationStrategy)new SingerExtrapolation { ManeuverTimeConstant = 0.8f }
                : new NoExtrapolation();
            float line = EditorGUIUtility.singleLineHeight;
            float expectedHeight = line * rows + (rows - 1) * EditorGUIUtility.standardVerticalSpacing;
            using (SerializedObject settings = new SerializedObject(new UnityEngine.Object[] { first, second }))
            {
                // Act
                var drawer = new ExtrapolationStrategyDrawer();
                float height = drawer.GetPropertyHeight(settings.FindProperty("_strategy"), GUIContent.none);

                // Assert
                Assert.That(height, Is.EqualTo(expectedHeight));
            }
        }

        /// <summary>Compatible strategy selection exposes differing values as a mixed serialized field.</summary>
        [Test]
        public void ExtrapolationAuthoring_CompatibleSelectionReportsMixedValues()
        {
            // Arrange
            Extrapolation first = CreateGhostRoot().AddComponent<Extrapolation>();
            Extrapolation second = CreateGhostRoot().AddComponent<Extrapolation>();
            first.Strategy = new SingerExtrapolation { ManeuverTimeConstant = 0.35f };
            second.Strategy = new SingerExtrapolation { ManeuverTimeConstant = 0.8f };
            using (SerializedObject settings = new SerializedObject(new UnityEngine.Object[] { first, second }))
            {
                // Act
                SerializedProperty strategy = settings.FindProperty("_strategy");
                SerializedProperty timeConstant = strategy.FindPropertyRelative("_maneuverTimeConstant");

                // Assert
                Assert.That(timeConstant.hasMultipleDifferentValues, Is.True);
            }
        }

        /// <summary>A reopened prefab retains the edited position half-life.</summary>
        [Test]
        public void GhostAuthoring_SavedPrefabRetainsPositionHalfLife()
        {
            WithSavedTraitPrefab(contents =>
                Assert.That(contents.GetComponent<Smoothing>().PositionHalfLife, Is.EqualTo(0.15f)));
        }

        /// <summary>A reopened prefab retains the edited rotation half-life.</summary>
        [Test]
        public void GhostAuthoring_SavedPrefabRetainsRotationHalfLife()
        {
            WithSavedTraitPrefab(contents =>
                Assert.That(contents.GetComponent<Smoothing>().RotationHalfLife, Is.EqualTo(0.03f)));
        }

        /// <summary>A reopened prefab retains the edited extrapolation horizon.</summary>
        [Test]
        public void GhostAuthoring_SavedPrefabRetainsPredictionLimit()
        {
            WithSavedTraitPrefab(contents =>
                Assert.That(contents.GetComponent<Extrapolation>().MaximumExtrapolation, Is.EqualTo(0.2f)));
        }

        /// <summary>A reopened prefab retains the packet correction duration.</summary>
        [Test]
        public void GhostAuthoring_SavedPrefabRetainsPacketCorrectionDuration()
        {
            WithSavedTraitPrefab(contents =>
                Assert.That(contents.GetComponent<PacketCorrection>().Duration, Is.EqualTo(0.12f)));
        }

        /// <summary>A reopened prefab retains its disabled smoothing component.</summary>
        [Test]
        public void GhostAuthoring_SavedPrefabRetainsDisabledSmoothing()
        {
            WithSavedTraitPrefab(contents => Assert.That(contents.GetComponent<Smoothing>().enabled, Is.False));
        }

        /// <summary>A reopened prefab retains its disabled extrapolation component.</summary>
        [Test]
        public void GhostAuthoring_SavedPrefabRetainsDisabledExtrapolation()
        {
            WithSavedTraitPrefab(contents => Assert.That(contents.GetComponent<Extrapolation>().enabled, Is.False));
        }

        /// <summary>Undo restores a single editor transaction across the affected trait components.</summary>
        [Test]
        public void GhostAuthoring_UndoRestoresGroupedTraitEdit()
        {
            CheckGroupedTraitEdit(false);
        }

        /// <summary>Redo reapplies a single editor transaction across the affected trait components.</summary>
        [Test]
        public void GhostAuthoring_RedoReappliesGroupedTraitEdit()
        {
            CheckGroupedTraitEdit(true);
        }

        /// <summary>A serialized strategy retains its concrete type when the prefab is reopened.</summary>
        /// <param name="strategy">The strategy written through Unity's managed reference field.</param>
        /// <param name="settingsRows">The number of settings rows in the strategy drawer.</param>
        [TestCaseSource(nameof(StrategyTypeCases))]
        public void ExtrapolationAuthoring_SavedStrategyRetainsConcreteType(IExtrapolationStrategy strategy, int settingsRows)
        {
            WithSavedStrategy(strategy, restored => Assert.That(restored, Is.TypeOf(strategy.GetType())));
        }

        /// <summary>A serialized strategy retains its settings when the prefab is reopened.</summary>
        /// <param name="strategy">The strategy written through Unity's managed reference field.</param>
        /// <param name="settingsRows">The number of settings rows in the strategy drawer.</param>
        [TestCaseSource(nameof(StrategyFieldCases))]
        public void ExtrapolationAuthoring_SavedStrategyRetainsItsFields(IExtrapolationStrategy strategy, int settingsRows)
        {
            string expected = JsonUtility.ToJson(strategy);
            WithSavedStrategy(strategy, restored => Assert.That(JsonUtility.ToJson(restored), Is.EqualTo(expected)));
        }

        /// <summary>The strategy drawer displays the number of fields offered by the selected model.</summary>
        /// <param name="strategy">The selected motion model.</param>
        /// <param name="settingsRows">The expected number of rows beneath the model selector.</param>
        [TestCaseSource(nameof(StrategyLayoutCases))]
        public void ExtrapolationAuthoring_StrategyDrawerUsesModelRows(IExtrapolationStrategy strategy, int settingsRows)
        {
            // Arrange
            Extrapolation extrapolation = CreateGhostRoot().AddComponent<Extrapolation>();
            extrapolation.Strategy = strategy;
            using (SerializedObject settings = new SerializedObject(extrapolation))
            {
                // Act
                var drawer = new ExtrapolationStrategyDrawer();
                float height = drawer.GetPropertyHeight(settings.FindProperty("_strategy"), GUIContent.none);

                // Assert
                float line = EditorGUIUtility.singleLineHeight;
                Assert.That(height, Is.EqualTo(line + settingsRows * (line + EditorGUIUtility.standardVerticalSpacing)));
            }
        }

        private GameObject CreateGhostRoot()
        {
            GameObject root = new GameObject("ghost authoring");
            Track(root);
            root.SetActive(false);
            return root;
        }

        private void WithSavedTraitPrefab(Action<GameObject> verify)
        {
            // Arrange
            GameObject root = CreateGhostRoot();
            root.AddComponent<Ghost>();
            Smoothing smoothing = root.AddComponent<Smoothing>();
            Extrapolation extrapolation = root.AddComponent<Extrapolation>();
            root.AddComponent<PacketCorrection>().Duration = 0.12f;
            SetSerializedTraitSettings(smoothing, extrapolation, false);

            try
            {
                // Act and assert the relevant restored setting.
                WithReopenedPrefab(root, verify);
            }
            finally
            {
                Undo.ClearUndo(smoothing);
                Undo.ClearUndo(extrapolation);
            }
        }

        private void WithSavedStrategy(IExtrapolationStrategy strategy, Action<IExtrapolationStrategy> verify)
        {
            // Arrange
            GameObject root = CreateGhostRoot();
            root.AddComponent<Ghost>();
            Extrapolation extrapolation = root.AddComponent<Extrapolation>();
            using (SerializedObject settings = new SerializedObject(extrapolation))
            {
                settings.FindProperty("_strategy").managedReferenceValue = strategy;
                settings.ApplyModifiedPropertiesWithoutUndo();
            }

            // Act and assert the requested property of the restored model.
            WithReopenedPrefab(root, contents => verify(contents.GetComponent<Extrapolation>().Strategy));
        }

        private static void WithReopenedPrefab(GameObject root, Action<GameObject> verify)
        {
            string path = AssetDatabase.GenerateUniqueAssetPath("Assets/EmasTraitAuthoring.prefab");
            GameObject contents = null;
            try
            {
                PrefabUtility.SaveAsPrefabAsset(root, path);
                contents = PrefabUtility.LoadPrefabContents(path);
                verify(contents);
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

        private void CheckGroupedTraitEdit(bool redo)
        {
            // Arrange
            GameObject root = CreateGhostRoot();
            root.AddComponent<Ghost>();
            Smoothing smoothing = root.AddComponent<Smoothing>();
            Extrapolation extrapolation = root.AddComponent<Extrapolation>();
            InspectorTrait custom = root.AddComponent<InspectorTrait>();
            smoothing.enabled = false;
            extrapolation.enabled = false;
            custom.enabled = false;
            var before = ReadTraitSettings(smoothing, extrapolation, custom);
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
                var edited = ReadTraitSettings(smoothing, extrapolation, custom);
                if (redo)
                {
                    Undo.PerformUndo();
                }

                // Act
                if (redo)
                {
                    Undo.PerformRedo();
                }
                else
                {
                    Undo.PerformUndo();
                }

                // Assert. All trait settings participate in the same editor transaction.
                Assert.That(ReadTraitSettings(smoothing, extrapolation, custom), Is.EqualTo(redo ? edited : before));
            }
            finally
            {
                Undo.ClearUndo(smoothing);
                Undo.ClearUndo(extrapolation);
                Undo.ClearUndo(custom);
            }
        }

        private static IEnumerable<TestCaseData> StrategyTypeCases()
        {
            return StrategyCases("RetainsType");
        }

        private static IEnumerable<TestCaseData> StrategyFieldCases()
        {
            return StrategyCases("RetainsFields");
        }

        private static IEnumerable<TestCaseData> StrategyLayoutCases()
        {
            return StrategyCases("DrawsSettings");
        }

        private static IEnumerable<TestCaseData> StrategyCases(string contract)
        {
            yield return new TestCaseData(new SingerExtrapolation { ManeuverTimeConstant = 0.35f }, 1)
                .SetName("SingerStrategy_" + contract);
            yield return new TestCaseData(new SplineExtrapolation(), 0)
                .SetName("SplineStrategy_" + contract);
            yield return new TestCaseData(new ConstantTurnAccelerationExtrapolation
            {
                UseBankAngleWhenRatesUnavailable = false,
                Gravity = 12f
            }, 1).SetName("ConstantTurnAccelerationStrategy_" + contract);
            yield return new TestCaseData(new ConstantTurnClimbAccelerationExtrapolation
            {
                UseBankAngleWhenRatesUnavailable = false,
                Gravity = 11f
            }, 1).SetName("ConstantTurnClimbAccelerationStrategy_" + contract);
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
