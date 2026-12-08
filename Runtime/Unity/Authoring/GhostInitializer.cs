using System;
using System.Collections.Generic;
using UnityEngine;

namespace Emas
{
    /// <summary>Maps an Anchor's detected sources to the traits configured on its Ghosts.</summary>
    /// <remarks>
    /// Add beside AnchorSetup to override its Realm initializer. Bind existing traits through Presence.Source;
    /// resolve Source inside readers to preserve weak ownership. Initialization repeats on source/capability
    /// changes, rediscovery and handover. Restart the Anchor after changing initializer configuration.
    /// </remarks>
    [DisallowMultipleComponent]
    public abstract class GhostInitializer : MonoBehaviour
    {
        private readonly Dictionary<Kind, Type[]> _requirements = new Dictionary<Kind, Type[]>();

        /// <summary>Gets the Anchor using this initializer, or null while unbound.</summary>
        /// <remarks>
        /// Bound before detector startup and Initialize callbacks. Remains bound until that Anchor is disposed,
        /// including across detector restart or replacement. Scene reparenting does not change the current owner.
        /// </remarks>
        /// <value>The anchor whose roots use this initializer, or null when unbound.</value>
        public Anchor Anchor
        {
            get; private set;
        }

        /// <summary>Gets the bound Anchor's Realm, or null while unbound.</summary>
        /// <value>The realm owning <see cref="Anchor"/>, or null when no anchor is bound.</value>
        public Realm Realm
        {
            get
            {
                return Anchor == null ? null : Anchor.Realm;
            }
        }

        /// <summary>Connects the authoring callback and starts a fresh set of declared Kind requirements.</summary>
        /// <param name="anchor">The Anchor starting this initializer's authoring lifetime.</param>
        internal void Bind(Anchor anchor)
        {
            _requirements.Clear();
            Anchor = anchor;
        }

        /// <summary>Releases authoring state when the matching Anchor is removed.</summary>
        /// <param name="anchor">The Anchor whose lifetime ended.</param>
        internal void Unbind(Anchor anchor)
        {
            // Cleanup for an old run must not clear a new binding created by a stop callback.
            if (ReferenceEquals(Anchor, anchor))
            {
                Anchor = null;
                _requirements.Clear();
            }
        }

        /// <summary>Invokes a retained root's captured Anchor binding callback.</summary>
        /// <param name="presence">The handle whose weak source is ready for reading.</param>
        /// <param name="ghost">The retained Ghost to initialize.</param>
        /// <exception cref="InvalidOperationException">The authoring component was destroyed.</exception>
        internal void Apply(Presence presence, Ghost ghost)
        {
            if (this == null)
            {
                throw new InvalidOperationException(
                    "The Anchor's GhostInitializer was destroyed. Restart the Anchor after changing its configuration.");
            }

            Initialize(presence, ghost);
        }

        /// <summary>Captures the requirements for one Kind until the Anchor is rebound.</summary>
        /// <param name="kind">The Kind being validated or created.</param>
        /// <returns>A copied declaration containing required interfaces or MonoBehaviour types.</returns>
        internal IEnumerable<Type> CaptureRequiredContracts(Kind kind)
        {
            Type[] requirements;
            if (!_requirements.TryGetValue(kind, out requirements))
            {
                requirements = new List<Type>(GetRequiredContracts(kind) ?? Array.Empty<Type>()).ToArray();
                _requirements.Add(kind, requirements);
            }
            return requirements;
        }

        /// <summary>Declares the root contracts required by this initializer for one Kind.</summary>
        /// <param name="kind">The Kind whose authored root is being checked.</param>
        /// <returns>Required interfaces or MonoBehaviour types; the default declares no additional requirements.</returns>
        /// <remarks>
        /// Known Kinds are checked before detector startup; unregistered dynamic Kinds are checked before root creation.
        /// Requirements use unique root providers, including inactive and disabled components, and exclude children.
        /// </remarks>
        protected virtual IEnumerable<Type> GetRequiredContracts(Kind kind)
        {
            return Array.Empty<Type>();
        }

        /// <summary>Binds the detected source to existing Ghost traits before their next refresh.</summary>
        /// <param name="presence">The stable handle with detection metadata and the weak Source already assigned.</param>
        /// <param name="ghost">The initialized root with its authored trait components.</param>
        /// <remarks>
        /// Runs on Unity's main thread and may run again for the same root when its source or ownership changes.
        /// Reinitializing an already-available root does not make it unavailable.
        /// Bind existing traits here; the realm reads them after initialization. An exception leaves only this entity
        /// unavailable and releases its bindings. Inspect Presence.LastError, correct the code and start a new attachment.
        /// </remarks>
        protected abstract void Initialize(Presence presence, Ghost ghost);
    }
}
