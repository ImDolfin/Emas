using UnityEngine;

namespace Emas
{
    /// <summary>Owns the shared Realm and its persistent Unity update component.</summary>
    internal static class DefaultRuntime
    {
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

        internal static Realm Realm
        {
            get
            {
                EnsureRealm();
                return _realm;
            }
        }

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
        }
    }
}
