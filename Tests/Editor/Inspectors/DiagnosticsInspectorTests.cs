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

        /// <summary>
        /// Opening the pose debugger and overlay, activating its Scene tool and changing selection leave an explicitly managed
        /// Realm and its observed pose untouched.
        /// </summary>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator DiagnosticsAndOverlay_ObserveWithoutAdvancingTracking()
        {
            // Update the Realm manually so an extra update from the Editor can be detected.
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
                    // Activate the Scene tool and pin the root before clearing selection.
                    ToolManager.SetActiveTool(tool);
                    Assert.That(ToolManager.activeToolType, Is.EqualTo(typeof(Emas.Editor.PoseTool)));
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
                    // Let the UI repaint, then check that it did not read sources, move roots or create scene objects.
                    Assert.That(detector.Updates, Is.Zero);
                    Assert.That(realm.Anchors.Count, Is.EqualTo(1));
                    // Graphics-backed Scene handles lazily create hidden editor meshes.
                    // The debugger must not create application scene objects or advance tracking.
                    Assert.That(FindApplicationSceneObjects(), Is.SubsetOf(sceneObjects));
                    Assert.That(spatial.Position, Is.EqualTo(new Double3(10, 20, 30)));
                    Assert.That(ghost.transform.position, Is.EqualTo(Vector3.zero));
                    Assert.That(
                        ToolManager.activeToolType,
                        Is.EqualTo(typeof(Emas.Editor.PoseTool)),
                        "Pinned inspection remains active after selection changes.");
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
