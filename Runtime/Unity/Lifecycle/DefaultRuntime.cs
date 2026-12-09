using System.Collections.Generic;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityEngine.PlayerLoop;

namespace Emas
{
    /// <summary>Owns the shared Realm and its persistent Unity update component.</summary>
    internal static class DefaultRuntime
    {
        private sealed class LateSpatialCollection
        {
        }

        [DefaultExecutionOrder(TrackingExecutionOrder)]
        private sealed class Runner : MonoBehaviour
        {
            private void Update()
            {
                if (_realm != null)
                {
                    _realm.Update();
                }
            }
        }

        /// <summary>Runs tracking before ordinary scene update callbacks.</summary>
        internal const int TrackingExecutionOrder = -32000;

        private const string RunnerObjectName = "[Emas Runner]";

        private static Realm _realm;
        private static Runner _runner;

        /// <summary>Gets the shared Realm, creating its Unity update owner when needed.</summary>
        internal static Realm Realm
        {
            get
            {
                EnsureRealm();
                return _realm;
            }
        }

        /// <summary>Gets an existing shared Realm without creating an update owner.</summary>
        /// <param name="realm">The current shared Realm, or null if unavailable.</param>
        /// <returns>True when the shared Realm is live.</returns>
        internal static bool TryGetRealm(out Realm realm)
        {
            // Debug code uses this lookup so reading state does not create the shared update component.
            realm = _realm != null && !_realm.IsDisposed ? _realm : null;
            return realm != null;
        }

        private static void EnsureRealm()
        {
            if (_realm != null && !_realm.IsDisposed)
            {
                return;
            }

            // Keep the update component across scene changes so loading a scene does not reset tracking.
            _realm = new Realm();
            if (_runner == null)
            {
                GameObject runnerObject = new GameObject(RunnerObjectName);
                Object.DontDestroyOnLoad(runnerObject);
                _runner = runnerObject.AddComponent<Runner>();
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            ConfigureLateCollection(false);
            // Clear state from the previous play session even when Unity keeps static fields between sessions.
            if (_runner != null)
            {
                Object.Destroy(_runner.gameObject);
                _runner = null;
            }

            if (_realm != null)
            {
                _realm.Dispose();
                _realm = null;
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Initialize()
        {
            EnsureRealm();
            ConfigureLateCollection(true);
        }

        private static void ConfigureLateCollection(bool install)
        {
            PlayerLoopSystem loop = PlayerLoop.GetCurrentPlayerLoop();
            if (UpdateLateCollection(ref loop, ref install))
            {
                PlayerLoop.SetPlayerLoop(loop);
            }
        }

        private static bool UpdateLateCollection(ref PlayerLoopSystem system, ref bool install)
        {
            if (system.subSystemList == null)
            {
                return false;
            }

            var children = new List<PlayerLoopSystem>(system.subSystemList);
            bool changed = false;
            for (int index = children.Count - 1; index >= 0; index--)
            {
                PlayerLoopSystem child = children[index];
                if (child.type == typeof(LateSpatialCollection))
                {
                    children.RemoveAt(index);
                    changed = true;
                }
                else if (UpdateLateCollection(ref child, ref install))
                {
                    children[index] = child;
                    changed = true;
                }
            }

            if (install && system.type == typeof(PreLateUpdate) && InsertLateCollection(children))
            {
                install = false;
                changed = true;
            }
            if (changed)
            {
                system.subSystemList = children.ToArray();
            }
            return changed;
        }

        private static bool InsertLateCollection(List<PlayerLoopSystem> children)
        {
            int scriptIndex = children.FindIndex(child => child.type == typeof(PreLateUpdate.ScriptRunBehaviourLateUpdate));
            if (scriptIndex < 0)
            {
                return false;
            }

            // The barrier runs after all scripts have finished their LateUpdate callbacks.
            children.Insert(scriptIndex + 1, new PlayerLoopSystem
            {
                type = typeof(LateSpatialCollection),
                updateDelegate = SpatialSetup.CollectCompleted
            });
            return true;
        }
    }
}
