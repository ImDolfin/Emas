using System;
using System.Collections.Generic;
using UnityEngine;

namespace Emas
{
    /// <summary>Groups detectors and entity identities beneath a realm-owned scene transform.</summary>
    /// <remarks>
    /// Owned by its realm; all operations use the Unity thread. Ghosts are parented here, while enabled Spatial
    /// components assign world poses through the realm's reference frame. Dispose stops detectors and removes owned and prepared
    /// ghosts.
    /// </remarks>
    public sealed class Anchor : IDisposable
    {
        private struct SourceTick
        {
            internal readonly PresenceDetector Source;
            internal readonly long Generation;

            internal SourceTick(PresenceDetector source)
            {
                Source = source;
                Generation = source.RegistrationGeneration;
            }
        }

        private sealed class AnchorLifetime : MonoBehaviour
        {
            private Anchor _anchor;

            internal void Initialize(Anchor anchor)
            {
                _anchor = anchor;
            }

            private void OnDestroy()
            {
                // Clear the link before cleanup can try to destroy this scene object again.
                Anchor anchor = _anchor;
                _anchor = null;
                if (anchor != null)
                {
                    anchor.Realm.NotifyAnchorDestroyed(anchor);
                }
            }
        }

        private const string SceneObjectNamePrefix = "[Emas Anchor] ";

        private readonly List<PresenceDetector> _sources = new List<PresenceDetector>();
        private readonly List<SourceTick> _sourceTicks = new List<SourceTick>();
        private readonly HashSet<PresenceDetector> _restarting = new HashSet<PresenceDetector>();
        private readonly GameObject _gameObject;
        private bool _disposed;
        private ReferenceFrame _referenceFrame;

        private GhostInitializer _ghostInitializer;

        /// <summary>Gets whether this Anchor has released its detectors and scene group.</summary>
        /// <value>True after disposal begins.</value>
        internal bool IsDisposed => _disposed;

        /// <summary>Gets the owning realm.</summary>
        /// <value>The realm that owns this anchor.</value>
        public Realm Realm
        {
            get;
            private set;
        }

        /// <summary>Gets the stable anchor identifier.</summary>
        /// <value>The exact anchor identifier.</value>
        public string Id
        {
            get;
            private set;
        }

        /// <summary>Gets the scene transform for this anchor.</summary>
        /// <value>The anchor scene transform.</value>
        public Transform Transform
        {
            get;
            private set;
        }

        /// <summary>Gets or sets the optional frame for this Anchor's already-local population.</summary>
        /// <value>A frame definition, or null to route compatible shared inputs directly to the outer reference.</value>
        /// <remarks>Changes take effect at a composition boundary. The Anchor owns no conversion or manager state.</remarks>
        /// <exception cref="ObjectDisposedException">The Anchor was disposed.</exception>
        public ReferenceFrame ReferenceFrame
        {
            get => _referenceFrame;
            set
            {
                if (_disposed)
                {
                    throw new ObjectDisposedException(nameof(Anchor));
                }
                _referenceFrame = value;
            }
        }

        /// <summary>Gets a copied, read-only snapshot of the registered sources, including failed ones.</summary>
        /// <remarks>
        /// Read on the Unity thread. Earlier snapshots do not change; disposed anchors return an empty snapshot.
        /// </remarks>
        /// <value>
        /// The registered detectors captured when the property is read, including inactive registrations retained for retry.
        /// </value>
        public IReadOnlyList<PresenceDetector> Detectors
        {
            get
            {
                return new List<PresenceDetector>(_sources).AsReadOnly();
            }
        }

        internal Action<Presence, Ghost> InitializeGhost
        {
            get; private set;
        }

        internal Anchor(Realm realm, string id, Transform frame)
        {
            Realm = realm;
            Id = id;
            _gameObject = new GameObject(SceneObjectNamePrefix + id);
            Transform = _gameObject.transform;
            AnchorLifetime lifetime = _gameObject.AddComponent<AnchorLifetime>();
            lifetime.Initialize(this);
            if (frame != null)
            {
                Transform.SetParent(frame, false);
            }
        }

        /// <summary>Adds and starts a source.</summary>
        /// <param name="source">The source to add.</param>
        /// <remarks>
        /// Already present on this anchor is a no-op. Startup failure rolls back new ghosts, detaches the source and rethrows
        /// the primary error.
        /// </remarks>
        /// <exception cref="ArgumentNullException">The source is null.</exception>
        /// <exception cref="InvalidOperationException">
        /// The source belongs to another anchor, or startup rejects its configuration.
        /// </exception>
        /// <exception cref="ObjectDisposedException">The anchor or realm was disposed.</exception>
        public void AddDetector(PresenceDetector source)
        {
            ThrowIfDisposed();
            if (source == null)
            {
                throw new ArgumentNullException(nameof(source));
            }

            if (_sources.Contains(source))
            {
                return;
            }

            if (source.IsAttached)
            {
                throw new InvalidOperationException("The source is already attached to an anchor.");
            }

            // Save existing roots so failed startup can leave prepared roots intact.
            HashSet<Record> previous = Realm.CaptureGhosts();
            _sources.Add(source);
            long generation = source.RegistrationGeneration + 1;
            try
            {
                source.Attach(this);
            }
            catch
            {
                // OnStart may remove and attach this source again before throwing an error.
                if (source.RegistrationGeneration == generation)
                {
                    _sources.Remove(source);
                    if (source.IsAttachedTo(this))
                    {
                        source.Detach();
                        Realm.RollbackSource(source, previous);
                    }
                }

                throw;
            }
        }

        /// <summary>Stops and removes a source and its owned ghosts.</summary>
        /// <param name="source">The source to remove.</param>
        /// <remarks>
        /// Null and unknown sources are ignored. Cleanup errors are logged and retained in LastError; removal still completes.
        /// </remarks>
        /// <exception cref="ObjectDisposedException">The anchor or realm was disposed.</exception>
        public void RemoveDetector(PresenceDetector source)
        {
            ThrowIfDisposed();
            if (source == null || !_sources.Remove(source))
            {
                return;
            }

            source.Detach();

            Realm.RemoveSourceGhosts(source);
        }

        /// <summary>Restarts an attached source while retaining its ghost identities and view requests.</summary>
        /// <param name="source">The active or failed source to restart with its current configuration.</param>
        /// <remarks>
        /// Stops the old registration once and discards its queued work. Retained ghosts become unavailable until republished.
        /// Unreported ghosts are removed after the next update and the queued initial publications have been processed.
        /// Startup errors propagate and remove the population; the source remains attached for another retry.
        /// Cleanup errors are logged; the new attachment clears LastError and LastErrorContext before startup.
        /// </remarks>
        /// <exception cref="ArgumentNullException">The source is null.</exception>
        /// <exception cref="InvalidOperationException">
        /// The source is absent, is starting or stopping, or is already being restarted.
        /// Source startup can also throw application-specific exceptions.
        /// </exception>
        /// <exception cref="ObjectDisposedException">The anchor or realm was disposed.</exception>
        public void RestartDetector(PresenceDetector source)
        {
            ThrowIfDisposed();
            if (source == null)
            {
                throw new ArgumentNullException(nameof(source));
            }

            if (!_sources.Contains(source) || !source.IsAttachedTo(this))
            {
                throw new InvalidOperationException("The source is not attached to this anchor.");
            }

            if (source.IsInLifecycle || !_restarting.Add(source))
            {
                throw new InvalidOperationException("A source cannot restart during startup, cleanup or another restart.");
            }

            // Save this source version. Cleanup callbacks may attach a new version while we wait.
            long generation = source.RegistrationGeneration;
            try
            {
                source.Detach();
                if (!CanContinueRestart(source, generation))
                {
                    return;
                }

                // Keep the roots, but hide their data until the restarted source reports them again.
                Realm.MarkUnavailable(source);
                if (!CanContinueRestart(source, generation))
                {
                    return;
                }

                try
                {
                    // Let the restarted source report which old roots it will keep.
                    source.Attach(this);
                    if (source.IsAttachedTo(this) && source.RegistrationGeneration == generation + 1)
                    {
                        Realm.CompleteSourceHandover(source);
                    }
                }
                catch
                {
                    if (source.IsAttachedTo(this) && source.RegistrationGeneration == generation + 1)
                    {
                        Realm.RemoveSourceGhosts(source);
                    }

                    throw;
                }
            }
            finally
            {
                _restarting.Remove(source);
            }
        }

        /// <summary>Replaces one source while preserving its compatible ghosts.</summary>
        /// <param name="current">The source being replaced.</param>
        /// <param name="replacement">The replacement source.</param>
        /// <remarks>
        /// Transferred ghosts become unavailable until republished. Unreported ghosts are removed after the next update
        /// and the queued initial publications have been processed. Failed startup removes ghosts and retains the replacement
        /// for retry.
        /// </remarks>
        /// <exception cref="ArgumentNullException">Either source is null.</exception>
        /// <exception cref="ArgumentException">Both arguments refer to the same source.</exception>
        /// <exception cref="InvalidOperationException">
        /// The current source is absent, replacement is attached, or replacement startup fails.
        /// </exception>
        /// <exception cref="ObjectDisposedException">The anchor or realm was disposed.</exception>
        public void ReplaceDetector(PresenceDetector current, PresenceDetector replacement)
        {
            ThrowIfDisposed();
            if (current == null || replacement == null)
            {
                throw new ArgumentNullException(current == null ? nameof(current) : nameof(replacement));
            }

            int index = _sources.IndexOf(current);
            if (index < 0)
            {
                throw new InvalidOperationException("The current source is not attached to this anchor.");
            }

            if (current == replacement)
            {
                throw new ArgumentException("The replacement must be a different source.", nameof(replacement));
            }

            if (_sources.Contains(replacement) || replacement.IsAttached)
            {
                throw new InvalidOperationException("The replacement source is already registered with an anchor.");
            }

            // Store the replacement before old cleanup can remove this Anchor.
            _sources[index] = replacement;
            current.Detach();

            if (_disposed || !_sources.Contains(replacement))
            {
                Realm.RemoveSourceGhosts(current);
                return;
            }

            // Give old roots to the replacement. They become available when it reports them again.
            Realm.TransferSource(current, replacement);
            if (_disposed || !_sources.Contains(replacement))
            {
                Realm.RemoveSourceGhosts(replacement);
                return;
            }

            long generation = replacement.RegistrationGeneration + 1;
            try
            {
                replacement.Attach(this);
                if (replacement.IsAttachedTo(this) && replacement.RegistrationGeneration == generation)
                {
                    Realm.CompleteSourceHandover(replacement);
                }
            }
            catch
            {
                // If replacement startup fails, remove both old roots and any roots it just created.
                if (replacement.IsAttachedTo(this) && replacement.RegistrationGeneration == generation)
                {
                    Realm.RemoveSourceGhosts(replacement);
                }

                throw;
            }
        }

        /// <summary>Stops the anchor and destroys its scene objects.</summary>
        /// <remarks>
        /// Idempotent. Unregisters the anchor before cleanup callbacks, stops its detectors and removes their identities.
        /// Application-owned SDK clients are not disposed. Scene destruction follows Unity's deferred destruction rules.
        /// </remarks>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            List<PresenceDetector> sources = new List<PresenceDetector>(_sources);
            _sources.Clear();
            // Remove the Anchor and its roots before scene callbacks can call back into the Realm.
            Realm.NotifyAnchorDisposed(this);
            for (int index = sources.Count - 1; index >= 0; index--)
            {
                sources[index].Detach();

                Realm.RemoveSourceGhosts(sources[index]);
            }

            // Disconnect the root setup callback after all detectors have finished cleanup.
            GhostInitializer initializer = _ghostInitializer;
            _ghostInitializer = null;
            InitializeGhost = null;
            if (initializer != null)
            {
                initializer.Unbind(this);
            }

            if (_gameObject != null)
            {
                Realm.DestroySceneObject(_gameObject);
            }
        }

        /// <summary>Binds and validates the Anchor's source mapping before its detector starts.</summary>
        /// <param name="initializer">The enabled authoring component selected for this Anchor.</param>
        /// <exception cref="ArgumentException">A known Kind cannot satisfy the initializer's declared contracts.</exception>
        internal void SetGhostInitializer(GhostInitializer initializer)
        {
            _ghostInitializer = initializer;
            InitializeGhost = initializer.Apply;
            initializer.Bind(this);
            Realm.ValidateInitializer(initializer.CaptureRequiredContracts);
        }

        /// <summary>Captures this Anchor's declared requirements for a new root of one Kind.</summary>
        /// <param name="kind">The Kind about to create a root.</param>
        /// <returns>The captured root requirements, or an empty array without an Anchor override.</returns>
        internal IEnumerable<Type> RequiredGhostContracts(Kind kind)
        {
            return _ghostInitializer == null ? Array.Empty<Type>() : _ghostInitializer.CaptureRequiredContracts(kind);
        }

        internal bool ContainsSource(PresenceDetector source)
        {
            return _sources.Contains(source);
        }

        internal void RollbackAddedSource(PresenceDetector source, HashSet<Record> previous)
        {
            if (!_sources.Remove(source) || !source.IsAttachedTo(this))
            {
                return;
            }

            long generation = source.RegistrationGeneration;
            source.Detach();
            if (source.RegistrationGeneration == generation && !source.IsAttached)
            {
                // Keep roots prepared before these sources were added.
                Realm.RollbackSource(source, previous);
            }
        }

        internal void ThrowIfDisposed()
        {
            Realm.ThrowIfDisposed();
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(Anchor));
            }
        }

        internal IReadOnlyList<IGhost> GetOwnedGhosts(PresenceDetector source)
        {
            return Realm.GetOwnedGhosts(source);
        }

        internal void Tick()
        {
            if (_disposed)
            {
                return;
            }

            List<SourceTick> sources = _sourceTicks;
            // Save source versions so a detector restarted by another callback waits for the next tick.
            for (int index = 0; index < _sources.Count; index++)
            {
                sources.Add(new SourceTick(_sources[index]));
            }

            try
            {
                // Earlier callbacks may remove the Anchor or replace a saved source version.
                for (int index = 0; index < sources.Count; index++)
                {
                    if (_disposed)
                    {
                        break;
                    }

                    SourceTick current = sources[index];
                    if (_sources.Contains(current.Source) && current.Source.RegistrationGeneration == current.Generation)
                    {
                        current.Source.Tick();
                    }
                }
            }
            finally
            {
                // Keep capacity without retaining detached detectors between updates.
                sources.Clear();
            }
        }

        private bool CanContinueRestart(PresenceDetector source, long generation)
        {
            return !_disposed && _sources.Contains(source) && !source.IsAttached
                && source.RegistrationGeneration == generation;
        }
    }
}
