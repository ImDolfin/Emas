using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Provides an isolated realm, lifecycle callbacks and temporary view assets.</summary>
    public abstract class LifecycleTestSetup
    {
        /// <summary>Marks the root data contract used by typed queries.</summary>
        protected interface IProbeData
        {
        }

        /// <summary>Marks a contract implemented only by the view.</summary>
        protected interface IViewOnly
        {
        }

        /// <summary>Carries data that can be observed through a query or a view.</summary>
        protected sealed class ProbeGhost : Ghost, IProbeData
        {
            /// <summary>Stores the value supplied during publication.</summary>
            internal int Value;
        }

        /// <summary>Observes Unity activation of a view.</summary>
        protected sealed class ProbeView : MonoBehaviour, IViewOnly
        {
            /// <summary>Stores the callback to invoke when Unity enables the component.</summary>
            internal static Action<ProbeView> Enabled;

            private void OnEnable()
            {
                if (Enabled != null)
                {
                    Enabled(this);
                }
            }
        }

        /// <summary>Publishes test roots and exposes detector lifecycle callbacks.</summary>
        protected sealed class ProbeSource : PresenceDetector
        {
            /// <summary>Stores the action to run at detector startup.</summary>
            internal Action Starting;

            /// <summary>Stores the action to run during each update.</summary>
            internal Action Updating;

            /// <summary>Counts detector updates.</summary>
            internal int UpdateCount;

            /// <summary>Counts detector shutdown callbacks.</summary>
            internal int StopCount;

            /// <summary>Publishes an entity with the first variant and a zero value.</summary>
            /// <param name="id">The entity ID.</param>
            /// <returns>The published root.</returns>
            internal ProbeGhost Publish(string id)
            {
                return Publish(id, First, 0);
            }

            /// <summary>Publishes an entity with the supplied variant and value.</summary>
            /// <param name="id">The entity ID.</param>
            /// <param name="variant">The variant to publish.</param>
            /// <param name="value">The value to store on the root.</param>
            /// <returns>The published root.</returns>
            internal ProbeGhost Publish(string id, Variant variant, int value)
            {
                ProbeGhost ghost = GetOrCreate<ProbeGhost>(id, Kind, variant);
                ghost.Value = value;
                return ghost;
            }

            /// <summary>Dispatches work for a future realm update.</summary>
            /// <param name="action">The action to run.</param>
            internal void Queue(Action action)
            {
                Dispatch(action);
            }

            /// <summary>Runs the optional startup action, allowing lifecycle callbacks to reenter the Realm.</summary>
            protected override void OnStart()
            {
                if (Starting != null)
                {
                    Starting();
                }
            }

            /// <summary>Counts updates and runs the optional update action.</summary>
            protected override void OnUpdate()
            {
                UpdateCount++;
                if (Updating != null)
                {
                    Updating();
                }
            }

            /// <summary>Counts completed shutdown callbacks.</summary>
            protected override void OnStop()
            {
                StopCount++;
            }
        }

        /// <summary>Identifies roots published by the test detector.</summary>
        protected static readonly Kind Kind = new Kind("tests.lifecycle");

        /// <summary>Identifies the first test view variant.</summary>
        protected static readonly Variant First = new Variant("first");

        /// <summary>Identifies the second test view variant.</summary>
        protected static readonly Variant Second = new Variant("second");

        private readonly List<UnityEngine.Object> _assets = new List<UnityEngine.Object>();

        /// <summary>Gets the realm owned by this test.</summary>
        protected Realm TestRealm { get; private set; }

        /// <summary>
        /// Creates an isolated realm and clears callback probes.
        /// </summary>
        [SetUp]
        public void SetUp()
        {
            ProbeView.Enabled = null;
            TestRealm = new Realm();
        }

        /// <summary>
        /// Disposes the realm and destroys temporary authoring assets.
        /// </summary>
        [TearDown]
        public void TearDown()
        {
            ProbeView.Enabled = null;
            TestRealm.Dispose();
            for (int index = 0; index < _assets.Count; index++)
            {
                if (_assets[index] != null)
                {
                    UnityEngine.Object.DestroyImmediate(_assets[index]);
                }
            }

            _assets.Clear();
        }

        /// <summary>Creates two view variants and tracks their assets for teardown.</summary>
        /// <returns>The configured blueprint.</returns>
        protected ManifestationBlueprint CreateManifestationBlueprint()
        {
            GameObject root = new GameObject("Ghost template");
            root.SetActive(false);
            ProbeGhost ghost = root.AddComponent<ProbeGhost>();
            GameObject first = new GameObject("First view");
            first.SetActive(false);
            first.AddComponent<ProbeView>();
            GameObject second = new GameObject("Second view");
            second.SetActive(false);
            second.AddComponent<ProbeView>();
            ManifestationVariant firstVariant = new ManifestationVariant(First.Id, first);
            ManifestationVariant secondVariant = new ManifestationVariant(Second.Id, second);
            ManifestationBlueprint blueprint = ScriptableObject.CreateInstance<ManifestationBlueprint>();
            blueprint.Configure(Kind, ghost, new[] { firstVariant, secondVariant }, first);
            _assets.Add(root);
            _assets.Add(first);
            _assets.Add(second);
            _assets.Add(blueprint);
            return blueprint;
        }
    }
}
