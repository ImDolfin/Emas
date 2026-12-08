using System;
using System.Collections.Generic;

namespace Emas
{
    /// <summary>Represents one detected entity independently of its optional visual manifestation.</summary>
    /// <remarks>
    /// A realm owns this stable handle from the first detection until removal. Detection metadata and
    /// capability interfaces originate with the detector; the realm attaches a Ghost root whose components own its data updates.
    /// Grace periods and successful detector handovers retain this handle. After removal, detecting the same Key creates a new
    /// handle.
    /// </remarks>
    public sealed class Presence
    {
        private readonly Realm _realm;
        private readonly Key _key;
        private readonly List<Type> _capabilities = new List<Type>();
        private string _name;
        private Variant _variant;
        private Ghost _root;
        private WeakReference<object> _source;
        private long _sourceVersion;
        private BindingScope _bindings;
        private bool _available;
        private bool _removed;
        private Exception _lastError;
        private string _lastErrorContext;

        /// <summary>Gets the stable anchor, kind and entity identity.</summary>
        /// <value>The identity retained for this handle's lifetime, including after removal.</value>
        public Key Key
        {
            get
            {
                return _key;
            }
        }

        /// <summary>Gets the application source supplied by Detect, held through a weak reference.</summary>
        /// <value>The live application source, or null when it is absent, released, collected or destroyed.</value>
        /// <remarks>
        /// May be a proxy, SDK client or another application object. Returns null when unassigned,
        /// collected, destroyed as a Unity object, or released on disappearance, handover or removal.
        /// Emas does not own or dispose it. Resolve this property inside trait readers rather than
        /// capturing its target if the binding should also avoid retaining the source.
        /// </remarks>
        public object Source
        {
            get
            {
                object source;
                if (_source == null || !_source.TryGetTarget(out source))
                {
                    return null;
                }

                // The weak reference may still find a Unity object that has already been destroyed.
                if (source is UnityEngine.Object unityObject && unityObject == null)
                {
                    return null;
                }

                return source;
            }
        }

        /// <summary>Gets the detector's label for this entity.</summary>
        /// <value>The latest source label, defaulting to the entity ID when no label was supplied.</value>
        public string Name
        {
            get
            {
                return _name;
            }
        }

        /// <summary>Gets the detected appearance used to select a view.</summary>
        /// <value>The latest detected variant, or <see cref="Variant.None"/> when unspecified.</value>
        public Variant Variant
        {
            get
            {
                return _variant;
            }
        }

        /// <summary>Gets whether the detector currently reports this entity as present and initialized.</summary>
        /// <value>True while the publication is available; false during disappearance, handover or removal.</value>
        public bool IsAvailable
        {
            get
            {
                return _available;
            }
        }

        /// <summary>Gets the callback failure that left this entity unavailable.</summary>
        /// <value>The original exception, or null when no entity failure is retained.</value>
        /// <remarks>
        /// Matches Root.LastError while tracked and remains readable after removal. A new detector attachment clears it when
        /// reporting this entity.
        /// </remarks>
        public Exception LastError => _lastError;

        /// <summary>Gets the source, operation and identity captured with the entity failure.</summary>
        /// <value>The context for LastError, or null when no entity failure is retained.</value>
        public string LastErrorContext => _lastErrorContext;

        /// <summary>Gets whether this presence has been removed from its realm.</summary>
        /// <value>True after permanent removal; later detection of the same key creates a different handle.</value>
        public bool IsRemoved
        {
            get
            {
                return _removed;
            }
        }

        /// <summary>Gets the realm-initialized Ghost root, or null before initialization or after removal.</summary>
        /// <value>The retained root, including during temporary unavailability, or null when no root is bound.</value>
        public Ghost Root
        {
            get
            {
                return _root;
            }
        }

        /// <summary>Gets a snapshot of capability interfaces reported by the detector.</summary>
        /// <value>A new read-only snapshot of the advertised interface types, with no duplicate entries.</value>
        public IReadOnlyList<Type> Capabilities
        {
            get
            {
                return new List<Type>(_capabilities).AsReadOnly();
            }
        }

        /// <summary>Gets the realm owning this integration handle.</summary>
        /// <value>The owning realm, including after removal.</value>
        internal Realm Realm
        {
            get
            {
                return _realm;
            }
        }

        /// <summary>Creates a detector integration handle retained for one tracked root lifetime.</summary>
        /// <param name="realm">The owning realm.</param>
        /// <param name="key">The root's stable identity.</param>
        /// <param name="name">The source label, or null to use the entity identifier.</param>
        /// <param name="variant">The source-selected appearance.</param>
        internal Presence(Realm realm, Key key, string name, Variant variant)
        {
            _realm = realm;
            _key = key;
            _name = name ?? key.EntityId;
            _variant = variant;
        }

        /// <summary>Checks whether the detector reported a capability interface.</summary>
        /// <typeparam name="T">The capability interface.</typeparam>
        /// <returns>True when the exact interface was reported.</returns>
        /// <remarks>
        /// This checks advertised metadata, not root components. Use Root.TryGet to resolve a component contract.
        /// </remarks>
        public bool HasCapability<T>() where T : class
        {
            return _capabilities.Contains(typeof(T));
        }

        /// <summary>Creates a typed reader that resolves this handle's weak source for each root read pass.</summary>
        /// <typeparam name="TSource">The expected application source class.</typeparam>
        /// <typeparam name="TReading">The immutable source-independent reading type.</typeparam>
        /// <param name="read">Maps the current source and Key to an explicit observation outcome.</param>
        /// <returns>A reader valid for the current initializer and source generation.</returns>
        /// <remarks>
        /// Create in the Ghost initializer on Unity's main thread. A missing, collected or destroyed source yields
        /// Unavailable; a wrong source type or current mapper exception remains an entity error. Do not capture the SDK source
        /// in the delegate or return it as cached reading data. Shared Select projections retain mapped channel timestamps.
        /// </remarks>
        /// <exception cref="ArgumentNullException">The mapper is null.</exception>
        /// <exception cref="InvalidOperationException">No current root binding scope exists.</exception>
        public Reader<TReading> Read<TSource, TReading>(Func<TSource, Key, ReadResult<TReading>> read)
            where TSource : class
        {
            if (read == null)
            {
                throw new ArgumentNullException(nameof(read));
            }

            BindingScope scope = RequireBindingScope();
            long version = _sourceVersion;
            return new Reader<TReading>(scope, () => IsBindingScopeCurrent(scope, version), () =>
            {
                object source = Source;
                if (source == null)
                {
                    return ReadResult<TReading>.Unavailable;
                }

                TSource typed = source as TSource;
                if (typed == null)
                {
                    throw new InvalidOperationException("Presence '" + Key + "' source is " + source.GetType().FullName
                        + ", but the typed reader requires " + typeof(TSource).FullName + ".");
                }

                return read(typed, Key);
            });
        }

        /// <summary>Binds an authored root trait to a typed reader from this initializer generation.</summary>
        /// <typeparam name="TData">The trait's mapped input type.</typeparam>
        /// <param name="trait">An existing trait on this handle's Ghost root.</param>
        /// <param name="reader">A current reader created from this Presence, or its Select projection.</param>
        /// <param name="missing">
        /// Unavailable-result handling; Retain is the default. NoNewObservation always retains without Apply.
        /// </param>
        /// <param name="clear">Required for Clear; explicitly clears the channel instead of applying default(TData).</param>
        /// <remarks>
        /// Unavailable releases this root's readers without a callback error. A new detector publication reruns initialization
        /// to recover.
        /// </remarks>
        /// <exception cref="ArgumentNullException">The trait, reader, or required clear callback is null.</exception>
        /// <exception cref="ArgumentException">The trait or reader belongs to another root or initializer scope.</exception>
        /// <exception cref="ArgumentOutOfRangeException">The missing-data policy is invalid.</exception>
        /// <exception cref="InvalidOperationException">The reader or binding scope has been superseded.</exception>
        public void Bind<TData>(
            Trait<TData> trait, Reader<TData> reader, MissingData missing = MissingData.Retain, Action clear = null)
        {
            if (trait == null)
            {
                throw new ArgumentNullException(nameof(trait));
            }

            if (reader == null)
            {
                throw new ArgumentNullException(nameof(reader));
            }

            if (missing != MissingData.Retain && missing != MissingData.Clear && missing != MissingData.Unavailable)
            {
                throw new ArgumentOutOfRangeException(nameof(missing));
            }

            if (missing == MissingData.Clear && clear == null)
            {
                throw new ArgumentNullException(nameof(clear), "Clear handling requires an explicit channel-clear callback.");
            }

            BindingScope scope = RequireBindingScope();
            if (!reader.IsCurrent)
            {
                throw new InvalidOperationException("This reader no longer belongs to the current source generation.");
            }

            if (!ReferenceEquals(reader.Scope, scope) || !ReferenceEquals(trait.Ghost, _root))
            {
                throw new ArgumentException("The trait and reader must belong to this Presence's current root binding scope.");
            }

            trait.BindReader(reader, missing, clear);
        }

        /// <summary>Associates tracking's current initializer scope with this handle.</summary>
        /// <param name="bindings">The new scope; tracking releases the preceding scope before replacement.</param>
        internal void SetBindingScope(BindingScope bindings)
        {
            _bindings = bindings;
        }

        /// <summary>Replaces the weak source and invalidates readers from the preceding source generation.</summary>
        /// <param name="source">The application-owned source, or null to release it.</param>
        /// <returns>True when the source reference changed.</returns>
        internal bool SetSource(object source)
        {
            if (ReferenceEquals(Source, source))
            {
                return false;
            }

            _sourceVersion++;
            _source = source == null ? null : new WeakReference<object>(source);
            return true;
        }

        /// <summary>Associates the stable handle with its initialized root.</summary>
        /// <param name="root">The live tracked root.</param>
        internal void BindRoot(Ghost root)
        {
            _root = root;
        }

        /// <summary>Updates reported metadata and validates advertised capability interfaces.</summary>
        /// <param name="name">The new label, or null to retain it.</param>
        /// <param name="variant">The new appearance, or null to retain it.</param>
        /// <param name="capabilities">The new capability set, or null to retain it.</param>
        /// <returns>True when capability membership changed.</returns>
        /// <exception cref="ArgumentException">A capability is null or is not an interface.</exception>
        internal bool SetMetadata(string name, Variant? variant, IEnumerable<Type> capabilities)
        {
            // Update the label and appearance even when no new capabilities were supplied.
            if (name != null)
            {
                _name = name;
            }

            if (variant.HasValue)
            {
                _variant = variant.Value;
            }

            if (capabilities != null)
            {
                // Check all new capabilities before changing the set, so bad input leaves the old set intact.
                List<Type> next = new List<Type>();
                foreach (Type capability in capabilities)
                {
                    if (capability == null || !capability.IsInterface)
                    {
                        throw new ArgumentException(
                            "Presence capabilities must be non-null interface types.", nameof(capabilities));
                    }

                    if (!next.Contains(capability))
                    {
                        next.Add(capability);
                    }
                }

                // A different order means the same capabilities and must not run setup again.
                bool changed = next.Count != _capabilities.Count;
                if (!changed)
                {
                    foreach (Type capability in next)
                    {
                        if (!_capabilities.Contains(capability))
                        {
                            changed = true;
                            break;
                        }
                    }
                }

                if (changed)
                {
                    _capabilities.Clear();
                    _capabilities.AddRange(next);
                }

                return changed;
            }

            return false;
        }

        /// <summary>Updates integration availability alongside the root stage.</summary>
        /// <param name="available">Whether initialized source data is available.</param>
        internal void SetAvailable(bool available)
        {
            _available = available;
        }

        /// <summary>Retains the root's callback failure for detector diagnostics.</summary>
        /// <param name="exception">The original failure, or null to clear it.</param>
        /// <param name="context">The captured operation context, or null to clear it.</param>
        internal void SetError(Exception exception, string context)
        {
            _lastError = exception;
            _lastErrorContext = context;
        }

        /// <summary>Ends this handle's tracked lifetime while retaining identity and diagnostics.</summary>
        internal void MarkRemoved()
        {
            // Keep the Key and metadata for callers, but release the scene root and source.
            _available = false;
            _removed = true;
            _root = null;
            _source = null;
            _bindings = null;
            _sourceVersion++;
        }

        private BindingScope RequireBindingScope()
        {
            if (_bindings == null || !_bindings.IsActive || _removed || _root == null || _realm.IsDisposed)
            {
                throw new InvalidOperationException("This Presence has no current root binding scope.");
            }

            return _bindings;
        }

        private bool IsBindingScopeCurrent(BindingScope scope, long version)
        {
            return !_removed && _root != null && !_realm.IsDisposed && ReferenceEquals(_bindings, scope)
                && _sourceVersion == version && scope.IsActive;
        }
    }
}
