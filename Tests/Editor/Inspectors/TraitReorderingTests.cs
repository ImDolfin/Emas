using System;
using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Editor.Tests
{
    /// <summary>Exercises trait reordering through the Ghost Inspector's public GUI.</summary>
    public sealed class TraitReorderingTests
    {
        private sealed class InspectorWindow : EditorWindow
        {
            /// <summary>The Ghost Inspector rendered by the test window.</summary>
            internal UnityEditor.Editor Inspector;
            /// <summary>The most recent layout rectangle for the trait rows.</summary>
            internal Rect TraitsRect;
            /// <summary>The public drag payload injected during drag events.</summary>
            internal Trait DragSource;

            private void OnGUI()
            {
                if (Inspector == null)
                {
                    return;
                }

                if (DragSource != null
                    && (Event.current.type == EventType.DragUpdated || Event.current.type == EventType.DragPerform))
                {
                    // Inject public drag payloads at dispatch, without starting a desktop
                    // drag session whose real mouse position can interrupt a batch test.
                    DragAndDrop.objectReferences = new UnityEngine.Object[] { DragSource };
                }

                Inspector.OnInspectorGUI();
                if (Event.current.type == EventType.Repaint)
                {
                    TraitsRect = GUILayoutUtility.GetLastRect();
                }
            }
        }

        private sealed class DragScenario : IDisposable
        {
            /// <summary>Gets the GameObject whose component order is edited.</summary>
            internal GameObject Root { get; }

            /// <summary>Gets the Ghost displayed by the Inspector.</summary>
            internal Ghost Ghost { get; }

            /// <summary>Gets the initial first trait used as the drag source.</summary>
            internal Smoothing Smoothing { get; }

            /// <summary>Gets the filter initially following smoothing.</summary>
            internal PacketCorrection Packet { get; }

            /// <summary>Gets the final trait in the initial order.</summary>
            internal Extrapolation Extrapolation { get; }

            private readonly UnityEditor.Editor _inspector;
            private readonly InspectorWindow _window;

            /// <summary>Creates a Ghost with traits interleaved with an unrelated collider.</summary>
            internal DragScenario()
            {
                Root = new GameObject("trait drag root");
                Root.SetActive(false);
                Ghost = Root.AddComponent<Ghost>();
                Smoothing = Root.AddComponent<Smoothing>();
                Smoothing.enabled = false;
                Smoothing.PositionHalfLife = 0.17f;
                BoxCollider collider = Root.AddComponent<BoxCollider>();
                collider.hideFlags = HideFlags.HideInInspector | HideFlags.DontUnloadUnusedAsset;
                Packet = Root.AddComponent<PacketCorrection>();
                Extrapolation = Root.AddComponent<Extrapolation>();
                _inspector = UnityEditor.Editor.CreateEditor(Ghost);
                _window = ScriptableObject.CreateInstance<InspectorWindow>();
            }

            /// <summary>Opens the Inspector and waits for a drag target to be laid out.</summary>
            /// <returns>The Inspector layout coroutine.</returns>
            internal IEnumerator Open()
            {
                _window.Inspector = _inspector;
                _window.position = new Rect(100, 100, 500, 700);
                _window.ShowUtility();
                _window.Focus();
                for (int frame = 0; frame < 20 && _window.TraitsRect.height < 30; frame++)
                {
                    _window.Repaint();
                    _window.SendEvent(new Event { type = EventType.Layout });
                    _window.SendEvent(new Event { type = EventType.Repaint });
                    yield return null;
                }

                if (_window.TraitsRect.height < 30)
                {
                    throw new InvalidOperationException("The arranged Inspector did not lay out its trait rows.");
                }
            }

            /// <summary>Drags a trait through the Inspector GUI.</summary>
            /// <param name="source">The trait to drag.</param>
            /// <param name="first">Whether to drop at the first row.</param>
            internal void Drag(Trait source, bool first)
            {
                Drop(_window, source, first);
            }

            /// <summary>Waits for a deferred component move to make a trait first.</summary>
            /// <param name="expected">The trait expected to lead the list.</param>
            /// <returns>The coroutine waiting for the deferred move.</returns>
            internal IEnumerator WaitForFirst(Trait expected)
            {
                for (int frame = 0; frame < 20 && Ghost.Traits[0] != expected; frame++)
                {
                    yield return null;
                }
            }

            /// <summary>Closes the Inspector and removes its objects and Undo records.</summary>
            public void Dispose()
            {
                _window.Close();
                UnityEngine.Object.DestroyImmediate(_inspector);
                Undo.ClearUndo(Root);
                Undo.ClearUndo(Smoothing);
                Undo.ClearUndo(Packet);
                Undo.ClearUndo(Extrapolation);
                UnityEngine.Object.DestroyImmediate(Root);
                DragAndDrop.objectReferences = Array.Empty<UnityEngine.Object>();
            }
        }

        /// <summary>A trait move waits for the current Inspector GUI pass to finish.</summary>
        [UnityTest]
        public IEnumerator GhostInspector_DragDefersComponentMove()
        {
            using (var scenario = new DragScenario())
            {
                // Arrange
                yield return scenario.Open();

                // Act
                scenario.Drag(scenario.Smoothing, false);
                Trait firstDuringDrag = scenario.Ghost.Traits[0];
                yield return scenario.WaitForFirst(scenario.Packet);

                // Assert
                Assert.That(firstDuringDrag, Is.SameAs(scenario.Smoothing));
            }
        }

        /// <summary>Dragging the first trait to the last row updates the Ghost trait order.</summary>
        [UnityTest]
        public IEnumerator GhostInspector_DragMovesTraitToLastRow()
        {
            using (var scenario = new DragScenario())
            {
                // Arrange
                yield return scenario.Open();

                // Act
                scenario.Drag(scenario.Smoothing, false);
                yield return scenario.WaitForFirst(scenario.Packet);

                // Assert
                Assert.That(scenario.Ghost.Traits, Is.EqualTo(new Trait[]
                {
                    scenario.Packet, scenario.Extrapolation, scenario.Smoothing
                }));
            }
        }

        /// <summary>Dragging a filter changes the order in which the native components appear.</summary>
        [UnityTest]
        public IEnumerator GhostInspector_DragReordersNativeFilters()
        {
            using (var scenario = new DragScenario())
            {
                // Arrange
                yield return scenario.Open();

                // Act
                scenario.Drag(scenario.Smoothing, false);
                yield return scenario.WaitForFirst(scenario.Packet);

                // Assert
                Assert.That(scenario.Root.GetComponents<Filter>(), Is.EqualTo(new Filter[]
                {
                    scenario.Packet, scenario.Smoothing
                }));
            }
        }

        /// <summary>Undo restores the order of the original trait components.</summary>
        [UnityTest]
        public IEnumerator GhostInspector_UndoRestoresTraitOrder()
        {
            using (var scenario = new DragScenario())
            {
                // Arrange
                yield return scenario.Open();
                Trait[] original = scenario.Ghost.Traits.ToArray();
                scenario.Drag(scenario.Smoothing, false);
                yield return scenario.WaitForFirst(scenario.Packet);

                // Act
                Undo.PerformUndo();

                // Assert
                Assert.That(scenario.Ghost.Traits, Is.EqualTo(original));
            }
        }

        /// <summary>Redo reapplies the deferred trait move.</summary>
        [UnityTest]
        public IEnumerator GhostInspector_RedoReappliesTraitOrder()
        {
            using (var scenario = new DragScenario())
            {
                // Arrange
                yield return scenario.Open();
                scenario.Drag(scenario.Smoothing, false);
                yield return scenario.WaitForFirst(scenario.Packet);
                Undo.PerformUndo();

                // Act
                Undo.PerformRedo();

                // Assert
                Assert.That(scenario.Ghost.Traits, Is.EqualTo(new Trait[]
                {
                    scenario.Packet, scenario.Extrapolation, scenario.Smoothing
                }));
            }
        }

        /// <summary>Dragging the last trait to the first row restores its original position.</summary>
        [UnityTest]
        public IEnumerator GhostInspector_DragMovesTraitToFirstRow()
        {
            using (var scenario = new DragScenario())
            {
                // Arrange
                yield return scenario.Open();
                Trait[] original = scenario.Ghost.Traits.ToArray();
                scenario.Drag(scenario.Smoothing, false);
                yield return scenario.WaitForFirst(scenario.Packet);

                // Act
                scenario.Drag(scenario.Smoothing, true);
                yield return scenario.WaitForFirst(scenario.Smoothing);

                // Assert
                Assert.That(scenario.Ghost.Traits, Is.EqualTo(original));
            }
        }

        /// <summary>A drop from a different Ghost leaves the edited trait order intact.</summary>
        [UnityTest]
        public IEnumerator GhostInspector_DropRejectsTraitFromAnotherGhost()
        {
            using (var scenario = new DragScenario())
            {
                // Arrange
                GameObject otherRoot = new GameObject("other trait drag root");
                otherRoot.SetActive(false);
                otherRoot.AddComponent<Ghost>();
                Smoothing other = otherRoot.AddComponent<Smoothing>();
                try
                {
                    yield return scenario.Open();
                    Trait[] original = scenario.Ghost.Traits.ToArray();

                    // Act
                    scenario.Drag(other, false);
                    yield return null;

                    // Assert
                    Assert.That(scenario.Ghost.Traits, Is.EqualTo(original));
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(otherRoot);
                }
            }
        }

        /// <summary>Reordering traits preserves the order and identity of unrelated components.</summary>
        [UnityTest]
        public IEnumerator GhostInspector_DragPreservesUnrelatedComponents()
        {
            using (var scenario = new DragScenario())
            {
                // Arrange
                yield return scenario.Open();
                Component[] original = Array.FindAll(scenario.Root.GetComponents<Component>(), value => !(value is Trait));

                // Act
                scenario.Drag(scenario.Smoothing, false);
                yield return scenario.WaitForFirst(scenario.Packet);

                // Assert
                Component[] retained = Array.FindAll(scenario.Root.GetComponents<Component>(), value => !(value is Trait));
                Assert.That(retained, Is.EqualTo(original));
            }
        }

        /// <summary>A prefab reopened after reordering retains the edited component order.</summary>
        [UnityTest]
        public IEnumerator GhostInspector_SavedPrefabRetainsReorderedTraits()
        {
            using (var scenario = new DragScenario())
            {
                // Arrange
                yield return scenario.Open();
                scenario.Drag(scenario.Smoothing, false);
                yield return scenario.WaitForFirst(scenario.Packet);
                string path = AssetDatabase.GenerateUniqueAssetPath("Assets/EmasTraitReordering.prefab");
                GameObject contents = null;
                try
                {
                    // Act
                    PrefabUtility.SaveAsPrefabAsset(scenario.Root, path);
                    contents = PrefabUtility.LoadPrefabContents(path);

                    // Assert
                    Assert.That(contents.GetComponents<Trait>(), Is.EqualTo(new Trait[]
                    {
                        contents.GetComponent<PacketCorrection>(),
                        contents.GetComponent<Extrapolation>(),
                        contents.GetComponent<Smoothing>()
                    }));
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
        }

        private static void Drop(InspectorWindow window, Trait source, bool first)
        {
            Vector2 point = new Vector2(
                window.TraitsRect.center.x,
                first ? window.TraitsRect.yMin + 2f : window.TraitsRect.yMax - 2f);
            window.DragSource = source;
            window.SendEvent(new Event { type = EventType.MouseDown, mousePosition = point, button = 0 });
            window.SendEvent(new Event { type = EventType.MouseDrag, mousePosition = point, button = 0 });
            window.SendEvent(new Event { type = EventType.DragUpdated, mousePosition = point });
            window.SendEvent(new Event { type = EventType.DragPerform, mousePosition = point });
            window.SendEvent(new Event { type = EventType.DragExited, mousePosition = point });
            window.DragSource = null;
        }
    }
}
