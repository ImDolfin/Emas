using System;
using System.Collections.Generic;
using UnityEngine;

namespace Emas
{
    /// <summary>Identifies an entity root and exposes contracts provided by its components.</summary>
    /// <remarks>
    /// Author a plain Ghost with traits; subclass only for combined entity behavior. Emas owns identity and
    /// lifetime, names the GameObject by entity ID, and activates it after initialization. Awake can precede source
    /// binding. Views are optional children; root contracts exclude children.
    /// External destruction ends this entity's lifetime at the next Realm update or report of its identity.
    /// A later detection creates a new Ghost and Presence with the same Key.
    /// </remarks>
    [DisallowMultipleComponent]
    [AddComponentMenu("Emas/Ghost")]
    public class Ghost : MonoBehaviour, IGhost
    {
        [SerializeField, HideInInspector]
        private string _anchorId;
        [SerializeField, HideInInspector]
        private string _entityId;
        [SerializeField, HideInInspector]
        private string _kindId;
        [SerializeField, HideInInspector]
        private string _name;
        [SerializeField, HideInInspector]
        private Variant _variant;
        [SerializeField, HideInInspector]
        private GhostStage _stage;
        private GhostPartResolver _partResolver;
        private List<Trait> _traitBuffer;
        private IReadOnlyList<Trait> _traits = Array.AsReadOnly(Array.Empty<Trait>());
        private Exception _lastError;
        private string _lastErrorContext;

        /// <summary>Gets the identity assigned by the owning realm.</summary>
        /// <value>The anchor, kind and entity IDs; the identity is incomplete before realm initialization.</value>
        public Key Key
        {
            get
            {
                Kind kind = string.IsNullOrEmpty(_kindId) ? default(Kind) : new Kind(_kindId);
                return new Key(_anchorId, kind, _entityId);
            }
        }

        /// <summary>Gets the display name supplied by the source.</summary>
        /// <value>The source label, defaulting to the entity ID when the source supplies no name.</value>
        public string Name
        {
            get
            {
                return _name;
            }
        }

        /// <summary>Gets the source-selected appearance used to resolve a manifestation prefab.</summary>
        /// <value>The current appearance, or <see cref="Variant.None"/> when unspecified.</value>
        public Variant Variant
        {
            get
            {
                return _variant;
            }
        }

        /// <summary>Gets whether initialized source data is currently available to queries.</summary>
        /// <value>True while the source publication is available, independently of spatial visibility or view requests.</value>
        public bool IsAvailable
        {
            get
            {
                return _stage == GhostStage.Available;
            }
        }

        /// <summary>Gets the current tracked lifecycle stage.</summary>
        /// <value>Untracked before registration; Removed permanently ends this component's tracked lifetime.</value>
        public GhostStage Stage
        {
            get
            {
                return _stage;
            }
        }

        /// <summary>Gets the callback failure that left this entity unavailable.</summary>
        /// <value>The original exception, or null when no entity failure is retained.</value>
        /// <remarks>
        /// Retained until a new detector attachment reports this entity. Repeated reports do not rerun failed callbacks.
        /// </remarks>
        public Exception LastError => _lastError;

        /// <summary>Gets the source, operation and identity captured with the entity failure.</summary>
        /// <value>The context for LastError, or null when no entity failure is retained.</value>
        public string LastErrorContext => _lastErrorContext;

        /// <summary>Gets a read-only snapshot of the root's current trait components.</summary>
        /// <value>All root traits, including disabled and unbound traits, without child or view traits.</value>
        /// <remarks>
        /// Each access observes added or removed components. Previously returned snapshots retain their membership.
        /// </remarks>
        public IReadOnlyList<Trait> Traits
        {
            get
            {
                if (_traitBuffer == null)
                {
                    _traitBuffer = new List<Trait>();
                }

                // Compare the components themselves, since replacing a trait can leave the count unchanged.
                GetComponents(_traitBuffer);
                bool changed = _traitBuffer.Count != _traits.Count;
                for (int index = 0; !changed && index < _traitBuffer.Count; index++)
                {
                    changed = !ReferenceEquals(_traitBuffer[index], _traits[index]);
                }

                if (changed)
                {
                    // Make a new list so a reader can check changed traits without changing a loop already in progress.
                    _traits = Array.AsReadOnly(_traitBuffer.ToArray());
                }

                return _traits;
            }
        }

        /// <summary>Gets the anchor that owns this root.</summary>
        /// <value>The owning anchor, or null before realm initialization or after final removal.</value>
        /// <remarks>
        /// Assigned before application initialization and retained while prepared, unavailable or handed to another detector.
        /// Scene reparenting does not change ownership. Read on Unity's main thread; use Anchor.Realm.ReferenceFrame to access
        /// projection settings.
        /// </remarks>
        public Anchor Anchor
        {
            get;
            private set;
        }

        /// <summary>Resolves a single root component that implements the requested contract.</summary>
        /// <typeparam name="T">The interface or MonoBehaviour class to resolve.</typeparam>
        /// <param name="part">The matching component, or null when no unique match exists.</param>
        /// <returns>
        /// True when exactly one root MonoBehaviour matches, including disabled components and the Ghost itself.
        /// </returns>
        /// <remarks>Does not search children or create components. Multiple matches log a contextual ambiguity error.</remarks>
        public bool TryGet<T>(out T part) where T : class
        {
            if (_partResolver == null)
            {
                _partResolver = new GhostPartResolver();
            }

            return _partResolver.TryGet(this, out part);
        }

        /// <summary>Gets the single required trait of the requested type on this Ghost root.</summary>
        /// <typeparam name="TTrait">The trait component class to retrieve.</typeparam>
        /// <returns>The single matching root trait, including disabled or unbound traits.</returns>
        /// <remarks>
        /// Read on Unity's main thread. Works while the root is inactive; does not search children or create components.
        /// The returned trait is a live component; check IsAvailable before treating its data as current.
        /// </remarks>
        /// <exception cref="InvalidOperationException">
        /// No root trait or multiple root traits match the requested type. The error identifies the Ghost and matching
        /// components.
        /// </exception>
        public TTrait Trait<TTrait>() where TTrait : Trait
        {
            return this.GetRequired<TTrait>();
        }

        /// <summary>Invokes the entity's update hook during the realm's behavior phase.</summary>
        internal void Tick()
        {
            OnUpdate();
        }

        /// <summary>Releases the owning anchor when tracking permanently removes this root.</summary>
        internal void ClearAnchor()
        {
            Anchor = null;
        }

        /// <summary>Initializes Emas-owned identity and metadata.</summary>
        /// <param name="anchor">The anchor that owns this root independently of its scene parenting.</param>
        /// <param name="key">The ghost key.</param>
        /// <param name="nameValue">The display name.</param>
        /// <param name="variantValue">The visual variant.</param>
        internal void Initialize(Anchor anchor, Key key, string nameValue, Variant variantValue)
        {
            Anchor = anchor;
            _anchorId = key.AnchorId;
            _entityId = key.EntityId;
            _kindId = key.Kind.Id;
            _name = nameValue ?? key.EntityId;
            _variant = variantValue;
            _stage = GhostStage.Untracked;

            // Clear warnings from lookups made before the root received its Key and ran setup.
            if (_partResolver != null)
            {
                _partResolver.Reset();
            }
        }

        /// <summary>Assigns a stage before its callback observes the transition.</summary>
        /// <param name="stage">The next tracked stage.</param>
        /// <returns>True when the stage changed; a removed root cannot enter another stage.</returns>
        internal bool SetStage(GhostStage stage)
        {
            if (_stage == stage || _stage == GhostStage.Removed)
            {
                return false;
            }

            _stage = stage;
            return true;
        }

        /// <summary>Invokes the optional callback for a stage already assigned by tracking.</summary>
        /// <param name="stage">The stage whose entry callback is ready to run.</param>
        internal void InvokeStageHook(GhostStage stage)
        {
            switch (stage)
            {
                case GhostStage.Prepared:
                    OnPrepared();
                    break;
                case GhostStage.Available:
                    OnAvailable();
                    break;
                case GhostStage.Unavailable:
                    OnUnavailable();
                    break;
                case GhostStage.Removed:
                    OnRemoved();
                    break;
            }
        }

        /// <summary>Retains the callback failure and its source context.</summary>
        /// <param name="exception">The original error, or null when beginning a fresh attachment.</param>
        /// <param name="context">The operation and entity context, or null when clearing diagnostics.</param>
        internal void SetError(Exception exception, string context)
        {
            _lastError = exception;
            _lastErrorContext = context;
        }

        /// <summary>Updates source-provided display metadata.</summary>
        /// <param name="nameValue">The new name, or null to retain the current name.</param>
        /// <param name="variantValue">The new variant, or null to retain the current variant.</param>
        internal void SetMetadata(string nameValue, Variant? variantValue)
        {
            if (nameValue != null)
            {
                _name = nameValue;
            }

            if (variantValue.HasValue)
            {
                _variant = variantValue.Value;
            }
        }

        /// <summary>Runs entity behavior after its trait reads and before its spatial packet is dispatched.</summary>
        /// <remarks>
        /// The realm calls this once per Update for each enabled, owned Ghost that is available or awaiting activation.
        /// It may run before the root's first activation. Prepared or disappeared Ghosts do not update.
        /// Startup finalization and view requests do not invoke this hook. The reference-frame entity runs before dependent
        /// entities; other hook ordering is unspecified. The packet includes this Ghost's Spatial writes and is released
        /// after this hook, while remaining entities continue. Completed poses are applied after Unity's late callbacks.
        /// An exception leaves only this entity unavailable, releases its readers and retains LastError.
        /// Correct the code and start a new attachment to run initialization again.
        /// </remarks>
        protected virtual void OnUpdate()
        {
        }

        /// <summary>Runs once after inactive root registration and before source initialization.</summary>
        /// <remarks>Key, Anchor and authored components are ready. Current source data is not promised.</remarks>
        protected virtual void OnPrepared()
        {
        }

        /// <summary>Runs when initialized data becomes available, after projection and before activation.</summary>
        /// <remarks>
        /// Runs again after recovery. Spatial visibility and view creation remain independent of availability.
        /// </remarks>
        protected virtual void OnAvailable()
        {
        }

        /// <summary>Runs after availability invalidation and reader release, before deactivation.</summary>
        /// <remarks>
        /// Can follow initialization failure before the first OnAvailable. Cleanup must tolerate partial setup.
        /// </remarks>
        protected virtual void OnUnavailable()
        {
        }

        /// <summary>Runs after tracking removal and deactivation, before normal Emas destruction.</summary>
        /// <remarks>
        /// Anchor is cleared. External Unity destruction cannot guarantee this callback; use OnDestroy for Unity cleanup.
        /// </remarks>
        protected virtual void OnRemoved()
        {
        }
    }
}
