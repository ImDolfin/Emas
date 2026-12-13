using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.EditorTools;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Editor.Tests
{
    /// <summary>
    /// Verifies that diagnostics and scene overlays only observe tracking state.
    /// </summary>
    public sealed class DiagnosticsInspectorTests : InspectorTestFixture
    {
        private sealed class DiagnosticsProbe : PresenceDetector
        {
            /// <summary>Counts source updates during the scenario.</summary>
            internal int Updates;

            /// <summary>Publishes the Ghost shown in diagnostics.</summary>
            /// <returns>The observed Ghost.</returns>
            internal Ghost Publish()
            {
                return GetOrCreate<Ghost>("diagnostic pose", TestKind);
            }

            /// <inheritdoc />
            protected override void OnUpdate()
            {
                Updates++;
            }
        }

        /// <summary>Inspecting a manually managed Realm does not advance source tracking.</summary>
        [UnityTest]
        public IEnumerator DiagnosticsAndOverlay_ObserveWithoutAdvancingTracking()
        {
            return OpenDiagnostics((detector, ghost, sceneObjects) => Assert.That(detector.Updates, Is.Zero));
        }

        /// <summary>Repainting diagnostics does not create application scene objects.</summary>
        [UnityTest]
        public IEnumerator DiagnosticsAndOverlay_LeaveApplicationSceneObjectsUnchanged()
        {
            return OpenDiagnostics((detector, ghost, sceneObjects) =>
                Assert.That(FindApplicationSceneObjects(), Is.SubsetOf(sceneObjects)));
        }

        /// <summary>Inspecting a source observation does not apply its pose to the Ghost transform.</summary>
        [UnityTest]
        public IEnumerator DiagnosticsAndOverlay_DoNotApplyObservedPose()
        {
            return OpenDiagnostics((detector, ghost, sceneObjects) =>
                Assert.That(ghost.transform.position, Is.EqualTo(Vector3.zero)));
        }

        /// <summary>A pinned tool stays active when the Inspector selection is cleared.</summary>
        [UnityTest]
        public IEnumerator PoseTool_PinnedGhostKeepsToolActiveAfterSelectionChanges()
        {
            return OpenDiagnostics((detector, ghost, sceneObjects) =>
                Assert.That(ToolManager.activeToolType, Is.EqualTo(typeof(Emas.Editor.PoseTool))));
        }

        private static IEnumerator OpenDiagnostics(Action<DiagnosticsProbe, Ghost, HashSet<GameObject>> verify)
        {
            // Arrange. Update the Realm manually so an extra update from the Editor can be detected.
            yield return new EnterPlayMode();
            using (Realm realm = new Realm())
            {
                DiagnosticsProbe detector = new DiagnosticsProbe();
                realm.GetOrCreateAnchor("passive", detector);
                Ghost ghost = detector.Publish();
                Spatial spatial = ghost.gameObject.AddComponent<Spatial>();
                spatial.SetCartesianPosition(new Double3(10, 20, 30), new Timestamp(1000, 0));
                UnityEngine.Object[] previousSelection = Selection.objects;
                Emas.Editor.PoseTool tool = ScriptableObject.CreateInstance<Emas.Editor.PoseTool>();
                HashSet<GameObject> sceneObjects = new HashSet<GameObject>(FindApplicationSceneObjects());
                Emas.Editor.DiagnosticsWindow window = ScriptableObject.CreateInstance<Emas.Editor.DiagnosticsWindow>();
                try
                {
                    Emas.Editor.RealmOverlay overlay = new Emas.Editor.RealmOverlay();
                    window.rootVisualElement.Add(overlay.CreatePanelContent());
                    Selection.activeGameObject = ghost.gameObject;

                    // Act. Activate the Scene tool and pin the root before clearing selection.
                    ToolManager.SetActiveTool(tool);
                    using (SerializedObject settings = new SerializedObject(tool))
                    {
                        settings.FindProperty("_pinnedGhost").objectReferenceValue = ghost;
                        settings.ApplyModifiedPropertiesWithoutUndo();
                    }
                    Selection.objects = new UnityEngine.Object[0];
                    if (SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Null)
                    {
                        window.ShowUtility();
                        window.Repaint();
                    }
                    yield return null;
                    yield return null;

                    // Assert
                    verify(detector, ghost, sceneObjects);
                }
                finally
                {
                    if (ToolManager.activeToolType == typeof(Emas.Editor.PoseTool))
                    {
                        // Restore the previous Editor tool before destroying this test's tool.
                        ToolManager.RestorePreviousTool();
                    }
                    Selection.objects = previousSelection;
                    UnityEngine.Object.DestroyImmediate(tool);
                    if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                    {
                        UnityEngine.Object.DestroyImmediate(window);
                    }
                    else
                    {
                        window.Close();
                    }
                }
            }
        }

        private static GameObject[] FindApplicationSceneObjects()
        {
            return Array.FindAll(Resources.FindObjectsOfTypeAll<GameObject>(), value => value != null
                && value.scene.IsValid() && (value.hideFlags & HideFlags.HideAndDontSave) != HideFlags.HideAndDontSave);
        }
    }
}
