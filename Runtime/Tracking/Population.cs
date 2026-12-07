using System;
using System.Collections.Generic;
using UnityEngine;

namespace Emas
{
    /// <summary>Owns tracked entity creation, initialization, ownership and availability transitions.</summary>
    internal sealed class Population
    {
        private interface IPresenceInitializer
        {
            /// <summary>Resolves or creates the root type selected by this registered initializer.</summary>
            /// <param name="population">The population that owns identity lookup and root creation.</param>
            /// <param name="detector">The source claiming the identity.</param>
            /// <param name="key">The full anchor, kind and entity identity.</param>
            /// <param name="variant">The requested appearance, or null to retain the existing value.</param>
            /// <param name="name">The display name, or null to retain the existing value.</param>
            /// <param name="anchor">The owning anchor and scene parent for a newly created root.</param>
            /// <param name="blueprint">The captured root and view configuration, or null when none is registered.</param>
            /// <returns>The tracking record for this identity, including removal requested by preparation hooks.</returns>
            Record GetOrCreate(Population population, PresenceDetector detector, Key key, Variant? variant,
                string name, Anchor anchor, ManifestationBlueprintSnapshot blueprint);

            /// <summary>Binds the configured root's traits to the detected source.</summary>
            /// <param name="presence">The presence whose root and weak source are ready for binding.</param>
            void Initialize(Presence presence);
        }

        private sealed class PresenceInitializer<TGhost> : IPresenceInitializer where TGhost : Ghost
        {
            private readonly Action<Presence, TGhost> _initialize;

            internal PresenceInitializer(Action<Presence, TGhost> initialize)
            {
                _initialize = initialize;
            }

            /// <summary>Resolves the root type selected by this initializer.</summary>
            /// <param name="population">The population that owns identity lookup and root creation.</param>
            /// <param name="detector">The source claiming the identity.</param>
            /// <param name="key">The full anchor, kind and entity identity.</param>
            /// <param name="variant">The requested appearance, or null to retain the existing value.</param>
            /// <param name="name">The display name, or null to retain the existing value.</param>
            /// <param name="anchor">The owning anchor and scene parent for a newly created root.</param>
            /// <param name="blueprint">The captured root and view configuration, or null when none is registered.</param>
            /// <returns>The tracking record for this identity, including removal requested by preparation hooks.</returns>
            public Record GetOrCreate(Population population, PresenceDetector detector, Key key, Variant? variant,
                string name, Anchor anchor, ManifestationBlueprintSnapshot blueprint)
            {
                return population.GetOrCreateRecord<TGhost>(detector, key.AnchorId, key.EntityId, key.Kind, variant,
                    name, anchor, blueprint, true);
            }

            /// <summary>Applies the registered trait setup to this presence.</summary>
            /// <param name="presence">The presence whose root is of the registered Ghost type.</param>
            public void Initialize(Presence presence)
            {
                _initialize(presence, (TGhost)presence.Root);
            }
        }

        private readonly Realm _realm;
        private readonly IdentityMap _identities;
        private readonly Func<double> _elapsedSeconds;
        private readonly ViewManager _views;
        private readonly Subscriptions _subscriptions;
        private readonly SceneChangeQueue _sceneChanges;
        private readonly Dictionary<string, IPresenceInitializer> _presenceInitializers =
            new Dictionary<string, IPresenceInitializer>(StringComparer.Ordinal);
        private int _entityCallbackDepth;

        internal bool IsInvokingEntityCallback => _entityCallbackDepth > 0;

        internal Population(Realm realm, IdentityMap identities, Func<double> elapsedSeconds,
            ViewManager views, Subscriptions subscriptions, SceneChangeQueue sceneChanges)
        {
            _realm = realm;
            _identities = identities;
            _elapsedSeconds = elapsedSeconds ?? throw new ArgumentNullException(nameof(elapsedSeconds));
            _views = views;
            _subscriptions = subscriptions;
            _sceneChanges = sceneChanges;
        }

        internal void RegisterPresenceInitializer<TGhost>(Kind kind, Action<Presence, TGhost> initialize)
            where TGhost : Ghost
        {
            if (!kind.IsValid)
            {
                throw new ArgumentException("A presence initializer requires a valid kind.", nameof(kind));
            }

            if (initialize == null)
            {
                throw new ArgumentNullException(nameof(initialize));
            }

            // Choose setup rules before creating roots so every root of this Kind follows the same rules.
            foreach (Record record in _identities.Values)
            {
                if (record.Key.Kind == kind)
                {
                    throw new InvalidOperationException("Register a presence initializer before creating ghosts of its kind.");
                }
            }

            _presenceInitializers[kind.Id] = new PresenceInitializer<TGhost>(initialize);
        }

        internal bool TryGetPresence(Key key, out Presence presence)
        {
            presence = null;
            if (_realm.IsDisposed)
            {
                return false;
            }

            Record record;
            if (!_identities.TryGetValue(key, out record) || record.Ghost == null || record.Presence == null)
            {
                return false;
            }

            presence = EnsurePresence(record);
            return true;
        }

        internal IGhost FindPresenceRoot(Presence presence)
        {
            if (presence == null || !ReferenceEquals(presence.Realm, _realm) || presence.IsRemoved)
            {
                return null;
            }

            Record record = _identities.Find(presence.Root);
            return record != null && ReferenceEquals(record.Presence, presence) ? record.Ghost : null;
        }

        internal IReadOnlyList<Presence> GetOwnedPresences(PresenceDetector detector)
        {
            List<Presence> result = new List<Presence>();
            foreach (Record record in _identities.Values)
            {
                if (record.Owner == detector && record.Ghost != null && record.Presence != null)
                {
                    result.Add(EnsurePresence(record));
                }
            }

            return result.AsReadOnly();
        }

        internal IReadOnlyList<IGhost> GetOwnedGhosts(PresenceDetector owner)
        {
            List<IGhost> result = new List<IGhost>();
            foreach (Record record in _identities.Values)
            {
                if (record.Owner == owner && record.Ghost != null)
                {
                    result.Add(record.Ghost);
                }
            }

            return result;
        }

        internal TGhost GetOrCreate<TGhost>(
            PresenceDetector owner,
            string anchorId,
            string entityId,
            Kind kind,
            Variant? variant,
            string nameValue,
            Anchor anchor,
            ManifestationBlueprintSnapshot blueprint) where TGhost : Ghost
        {
            return (TGhost)GetOrCreateRecord<TGhost>(owner, anchorId, entityId, kind, variant, nameValue,
                anchor, blueprint, false).Ghost;
        }

        internal Presence ApplyPresenceDetection(PresenceDetector detector, string anchorId, string entityId,
            Kind kind, string name, Variant? variant, List<Type> capabilitySnapshot, object source,
            Anchor anchor, ManifestationBlueprintSnapshot blueprint, Action<Presence, Ghost> localInitializer)
        {
            // Use the Anchor's setup callback when present. Otherwise use the Realm's setup rules.
            Key key = new Key(anchorId, kind, entityId);
            long detectedGeneration = detector.RegistrationGeneration;
            IPresenceInitializer initializer = null;
            Record record;
            if (localInitializer == null && _presenceInitializers.TryGetValue(kind.Id, out initializer))
            {
                record = initializer.GetOrCreate(this, detector, key, variant, name, anchor, blueprint);
            }
            else
            {
                record = GetOrCreateRecord<Ghost>(detector, anchorId, entityId, kind, variant, name, anchor, blueprint, true);
            }

            // Keep the same Presence and check whether a changed source needs new readers.
            Ghost root = record.Ghost;
            Presence presence = record.Presence ?? EnsurePresence(record);
            long generation = detectedGeneration;
            long ownership = record.OwnershipVersion;
            if (!IsCurrentOwnership(record, detector, generation, ownership) || record.IsMissing)
            {
                return presence;
            }
            bool sourceChanged = source != null && presence.SetSource(source);
            if (sourceChanged && root.LastError == null)
            {
                // Release readers that still use the old source before connecting the new source.
                ClearTraitBindings(record);
                if (!IsCurrentOwnership(record, detector, generation, ownership))
                {
                    return presence;
                }
            }

            bool capabilitiesChanged = presence.SetMetadata(root.Name, root.Variant, capabilitySnapshot);
            // Changing just the name or appearance does not need new readers.
            if (root.LastError == null && (!record.PresenceInitialized || capabilitiesChanged || sourceChanged))
            {
                InitializePresence(record, localInitializer, initializer);
            }

            return presence;
        }

        internal void Fail(Record record, PresenceDetector owner, long generation, long ownership,
            Exception exception, string operation)
        {
            string context = PresenceDetector.DescribeError(owner == null ? "realm" : owner.CaptureErrorContext(),
                operation, record.Key.Kind, record.Key.EntityId);
            // Old callbacks may finish after removal, restart or handover. Their errors cannot invalidate a new lifetime.
            if (!IsCurrentOwnership(record, owner, generation, ownership))
            {
                PresenceDetector.LogError(exception, context);
                return;
            }

            if (record.Ghost.LastError != null)
            {
                return;
            }

            // Save the primary error before cleanup invokes application code. Cleanup errors are logged separately.
            SetError(record, exception, context);
            PresenceDetector.LogError(exception, context, record.Ghost);
            InvalidateAvailability(record, releaseSource: false);
            if (_identities.Contains(record) && record.Ghost != null && !record.Ghost.IsAvailable)
            {
                _sceneChanges.SetActive(record.RootObject, false);
            }
        }

        internal void BeginEntityCallback()
        {
            _entityCallbackDepth++;
        }

        internal void EndEntityCallback()
        {
            _entityCallbackDepth--;
        }

        internal void MarkPublished(PresenceDetector owner, IGhost ghost)
        {
            if (ghost == null)
            {
                throw new ArgumentNullException(nameof(ghost));
            }

            Record record = _identities.Find(ghost);
            if (record == null || record.Ghost == null || record.Owner != owner
                || !owner.IsRegistration(_realm, record.RegistrationGeneration))
            {
                throw new ArgumentException("The ghost is not owned by this source's current attachment.", nameof(ghost));
            }

            record.LastPublishedAt = _elapsedSeconds();
            if (record.IsMissing)
            {
                // Mark the root for recovery, but wait until the caller finishes its data before activating it.
                record.IsMissing = false;
                record.MissingUntil = 0;
                record.PendingActivation = record.Ghost.LastError == null;
            }
        }

        internal void RemoveExpiredGhosts()
        {
            // Use one time reading and one root list for all timeout checks in this pass.
            double now = _elapsedSeconds();
            IReadOnlyList<Record> records = _identities.Snapshot();
            for (int index = 0; index < records.Count && !_realm.IsDisposed; index++)
            {
                Record record = records[index];
                if (!_identities.Contains(record))
                {
                    continue;
                }

                // Destruction ends prepared and unavailable lifetimes too, regardless of expiry settings.
                if (record.Ghost == null)
                {
                    RemoveRecord(record);
                    continue;
                }

                PresenceDetector owner = record.Owner;
                if (owner == null
                    || !owner.IsRegistration(_realm, record.RegistrationGeneration))
                {
                    continue;
                }

                // Missing roots wait for grace to end. Other roots disappear after their source's timeout.
                if (record.IsMissing)
                {
                    if (now >= record.MissingUntil)
                    {
                        RemoveRecord(record);
                    }

                    continue;
                }

                TimeSpan? timeout = owner.InactivityTimeout;
                if (timeout.HasValue && now - record.LastPublishedAt >= timeout.Value.TotalSeconds)
                {
                    RemoveGhost(owner, record.Key);
                }
            }
        }

        internal void RemoveGhost(PresenceDetector owner, Key key)
        {
            Record record;
            if (!_identities.TryGetValue(key, out record) || record.Owner != owner)
            {
                return;
            }

            if (record.IsMissing)
            {
                return;
            }

            TimeSpan grace = owner.DisappearanceGracePeriod;
            if (grace <= TimeSpan.Zero)
            {
                RemoveRecord(record);
                return;
            }

            // Hide the root now, but keep it and its view request in case the source reports it again.
            record.IsMissing = true;
            record.MissingUntil = _elapsedSeconds() + grace.TotalSeconds;
            InvalidateAvailability(record);
            if (record.Ghost != null)
            {
                _sceneChanges.SetActive(record.Ghost.gameObject, false);
            }
        }

        internal void RemoveSourceGhosts(PresenceDetector owner)
        {
            long generation = owner.RegistrationGeneration;
            List<Record> records = _identities.OwnedBy(owner);
            // Hide all owned roots before cleanup callbacks can use or report them again.
            for (int index = 0; index < records.Count; index++)
            {
                InvalidateAvailability(records[index]);
            }

            for (int index = 0; index < records.Count; index++)
            {
                Record record = records[index];
                // An earlier scene callback may restart this source and report a root we have not removed yet.
                if (_identities.Contains(record) && record.Owner == owner && record.RegistrationGeneration <= generation)
                {
                    RemoveRecord(record);
                }
            }
        }

        internal void CompleteSourceHandover(PresenceDetector owner, long updateNumber, long dispatchSequence)
        {
            List<Record> records = _identities.OwnedBy(owner);
            for (int index = 0; index < records.Count; index++)
            {
                Record record = records[index];
                if (record.RegistrationGeneration != owner.RegistrationGeneration)
                {
                    // Allow one update and the queued startup work for the new source to report each old root.
                    record.HandoverUpdate = updateNumber + 1;
                    record.HandoverDispatchSequence = dispatchSequence;
                }
            }
        }

        internal void RemoveUnpublishedHandoverGhosts(long updateNumber, Func<long, bool> hasPendingThrough)
        {
            IReadOnlyList<Record> records = _identities.Snapshot();
            for (int index = 0; index < records.Count; index++)
            {
                Record record = records[index];
                if (!_identities.Contains(record) || record.HandoverUpdate == 0 || updateNumber < record.HandoverUpdate)
                {
                    continue;
                }

                // Wait only for startup work. Later queued work must not keep old roots alive forever.
                if (hasPendingThrough(record.HandoverDispatchSequence))
                {
                    continue;
                }

                record.HandoverUpdate = 0;
                if (!record.PendingActivation && record.Ghost != null && !record.Ghost.IsAvailable)
                {
                    RemoveRecord(record);
                }
            }
        }

        internal void TransferSource(PresenceDetector current, PresenceDetector replacement)
        {
            List<Record> records = _identities.OwnedBy(current);
            for (int index = 0; index < records.Count; index++)
            {
                Record record = records[index];
                record.Owner = replacement;
                // Change the owner now. The new source must report the root before it belongs to the new source version.
                record.RegistrationGeneration = -1;
                InvalidateAvailability(record);
            }

            DeactivateRecords(records, replacement);
        }

        internal void MarkUnavailable(PresenceDetector owner)
        {
            // Mark all roots unavailable before OnDisable callbacks can inspect other roots.
            List<Record> records = _identities.OwnedBy(owner);
            for (int index = 0; index < records.Count; index++)
            {
                InvalidateAvailability(records[index]);
            }

            DeactivateRecords(records, owner);
        }

        internal void RemoveAnchorGhosts(string anchorId)
        {
            IReadOnlyList<Record> records = _identities.Snapshot();
            for (int index = 0; index < records.Count; index++)
            {
                Record record = records[index];
                if (string.Equals(record.Key.AnchorId, anchorId, StringComparison.Ordinal))
                {
                    RemoveRecord(record);
                }
            }
        }

        internal HashSet<Record> CaptureGhosts()
        {
            return new HashSet<Record>(_identities.Values);
        }

        internal void RollbackSource(PresenceDetector owner, HashSet<Record> previous)
        {
            long generation = owner.RegistrationGeneration;
            List<Record> records = _identities.OwnedBy(owner);
            for (int index = 0; index < records.Count; index++)
            {
                Record record = records[index];
                // Keep roots already reported again by a restarted source during scene cleanup.
                if (!_identities.Contains(record) || record.Owner != owner || record.RegistrationGeneration > generation)
                {
                    continue;
                }

                // Remove new roots. Keep previously prepared roots for another source to use.
                if (!previous.Contains(record))
                {
                    RemoveRecord(record);
                }
                else if (_identities.Contains(record) && record.Owner == owner)
                {
                    record.Owner = null;
                    InvalidateAvailability(record);
                    if (record.Ghost != null)
                    {
                        _sceneChanges.SetActive(record.Ghost.gameObject, false);
                    }
                }
            }
        }

        internal void RemoveRecord(Record record)
        {
            // Remove the Key first so cleanup callbacks can create a new root with that Key.
            if (!_identities.Remove(record))
            {
                return;
            }

            if (!ReferenceEquals(record.Ghost, null))
            {
                // Managed ownership can be cleared even after Unity has destroyed the component.
                record.Ghost.ClearAnchor();
            }

            if (record.Presence != null)
            {
                record.Presence.MarkRemoved();
            }
            record.RemovalPending = true;
            InvalidateAvailability(record);
            CompletePendingLifecycle(record);
        }

        internal bool CanFinalize(Record record, PresenceDetector onlyOwner)
        {
            return !_realm.IsDisposed && _identities.Contains(record) && record.Ghost != null
                && record.Ghost.LastError == null && !record.ClearingBindings && !record.InitializingOwnership.HasValue
                && record.Owner != null && (onlyOwner == null || record.Owner == onlyOwner)
                && record.Owner.IsRegistration(_realm, record.RegistrationGeneration);
        }

        internal void RefreshTraits(IReadOnlyList<Record> records, PresenceDetector onlyOwner)
        {
            // Use the saved root list, but check that each source still owns the root before reading its data.
            for (int recordIndex = 0; recordIndex < records.Count; recordIndex++)
            {
                Record record = records[recordIndex];
                if (!CanFinalize(record, onlyOwner) || (!record.PendingActivation && !record.Ghost.IsAvailable))
                {
                    continue;
                }

                PresenceDetector owner = record.Owner;
                long generation = record.RegistrationGeneration;
                long ownership = record.OwnershipVersion;
                _entityCallbackDepth++;
                try
                {
                    // Clear every cached packet, including readers whose traits are disabled in this pass.
                    record.Bindings?.BeginReadPass();
                    IReadOnlyList<Trait> traits = record.Ghost.Traits;
                    for (int index = 0; index < traits.Count; index++)
                    {
                        Trait trait = traits[index];
                        // Unbound traits and presentation-only traits cannot call user code.
                        // Check ownership immediately before each actual reader instead.
                        if (trait == null || !trait.enabled || !trait.NeedsRefresh)
                        {
                            continue;
                        }

                        // An earlier reader may restart the detector or change owners. Stop using the old readers then.
                        if (!CanFinalize(record, onlyOwner) || record.Owner != owner
                            || record.RegistrationGeneration != generation || record.OwnershipVersion != ownership)
                        {
                            break;
                        }

                        trait.Refresh();
                    }
                }
                catch (ReadingUnavailableException)
                {
                    SuspendUnavailableReading(record, owner, generation, ownership);
                }
                catch (Exception exception)
                {
                    Fail(record, owner, generation, ownership, exception, "Update traits");
                }
                finally
                {
                    _entityCallbackDepth--;
                }
            }
        }

        internal void UpdateGhosts(IReadOnlyList<Record> records)
        {
            // All trait reads are finished. Run Ghost.OnUpdate only on enabled roots that still have an owner.
            for (int recordIndex = 0; recordIndex < records.Count; recordIndex++)
            {
                Record record = records[recordIndex];
                if (!CanFinalize(record, null) || !record.Ghost.enabled
                    || (!record.PendingActivation && !record.Ghost.IsAvailable))
                {
                    continue;
                }

                PresenceDetector owner = record.Owner;
                long generation = record.RegistrationGeneration;
                long ownership = record.OwnershipVersion;
                _entityCallbackDepth++;
                try
                {
                    record.Ghost.Tick();
                }
                catch (Exception exception)
                {
                    Fail(record, owner, generation, ownership, exception, "Ghost.OnUpdate");
                }
                finally
                {
                    _entityCallbackDepth--;
                }
            }
        }

        internal void ActivateRoots(IReadOnlyList<Record> records, PresenceDetector onlyOwner)
        {
            // Make ready roots available before the Realm updates their views.
            for (int index = 0; index < records.Count; index++)
            {
                Record record = records[index];
                if (!CanFinalize(record, onlyOwner) || !record.PendingActivation
                    || (record.Bindings != null && record.Bindings.Pass == 0))
                {
                    continue;
                }

                PresenceDetector owner = record.Owner;
                long generation = record.RegistrationGeneration;
                long ownership = record.OwnershipVersion;
                try
                {
                    // Set IsAvailable before OnEnable so callbacks see a ready root.
                    record.PendingActivation = false;
                    record.ViewDirty = true;
                    record.Ghost.SetStage(GhostStage.Available);
                    if (record.Presence != null)
                    {
                        record.Presence.SetAvailable(true);
                    }
                    InvokeLifecycleHook(record, GhostStage.Available);
                    if (!CanFinalize(record, onlyOwner) || record.Owner != owner
                        || record.RegistrationGeneration != generation || record.OwnershipVersion != ownership)
                    {
                        continue;
                    }
                    _sceneChanges.SetActive(record.Ghost.gameObject, true);
                    if (!CanFinalize(record, onlyOwner) || record.OwnershipVersion != ownership)
                    {
                        continue;
                    }
                }
                catch (Exception exception)
                {
                    Fail(record, owner, generation, ownership, exception, "Activate");
                }
            }
        }

        private Record GetOrCreateRecord<TGhost>(PresenceDetector owner, string anchorId, string entityId,
            Kind kind, Variant? variant, string nameValue, Anchor anchor,
            ManifestationBlueprintSnapshot blueprint, bool createPresence) where TGhost : Ghost
        {
            _realm.ThrowIfDisposed();
            if (owner != null && !owner.IsActive)
            {
                throw new InvalidOperationException("A stopped source cannot publish ghosts.");
            }

            if (!kind.IsValid || string.IsNullOrEmpty(anchorId) || string.IsNullOrEmpty(entityId))
            {
                throw new ArgumentException("Anchor, kind and entity identifiers are required.");
            }

            // Cleanup can report a replacement with this Key, so inspect ownership again after each removal.
            Key key = new Key(anchorId, kind, entityId);
            long generation = owner == null ? 0 : owner.RegistrationGeneration;
            Record record;
            while (_identities.TryGetValue(key, out record))
            {
                if (record.Ghost != null)
                {
                    if (record.InitializingOwnership == record.OwnershipVersion || record.ClearingBindings)
                    {
                        throw new InvalidOperationException("Cannot report an entity while its initializer or binding cleanup is running: " + key);
                    }

                    ReuseRoot<TGhost>(record, owner, variant, nameValue, blueprint);
                    if (createPresence)
                    {
                        EnsurePresence(record);
                    }
                    return record;
                }

                RemoveRecord(record);
                _realm.ThrowIfDisposed();
                if (anchor != null)
                {
                    anchor.ThrowIfDisposed();
                }
                if (owner != null && !owner.IsRegistration(_realm, generation))
                {
                    throw new InvalidOperationException("The source attachment changed while removing a destroyed ghost.");
                }
            }

            return CreateRoot<TGhost>(owner, key, variant, nameValue, anchor, blueprint, createPresence);
        }

        private TGhost ReuseRoot<TGhost>(Record record, PresenceDetector owner, Variant? variant,
            string nameValue, ManifestationBlueprintSnapshot blueprint) where TGhost : Ghost
        {
            TGhost existingTyped = RequireGhost<TGhost>(record.Ghost);
            if (owner != null && record.Owner != null && record.Owner != owner)
            {
                throw new InvalidOperationException("The ghost is owned by another source.");
            }

            // Update changed view settings even when the root and owner stay the same.
            if (!ReferenceEquals(record.ManifestationBlueprint, blueprint))
            {
                record.ManifestationBlueprint = blueprint;
                if (record.ViewRequested)
                {
                    record.ViewVersion++;
                    record.ViewDirty = true;
                }
            }

            // Set the owner and refresh the timeout now. Activate only after the source finishes its data.
            bool variantChanged = variant.HasValue && record.Ghost.Variant != variant.Value;
            record.Owner = owner ?? record.Owner;
            if (owner != null)
            {
                if (record.RegistrationGeneration != owner.RegistrationGeneration)
                {
                    SetError(record, null, null);
                }
                record.HandoverUpdate = 0;
                record.RegistrationGeneration = owner.RegistrationGeneration;
                record.LastPublishedAt = _elapsedSeconds();
                record.IsMissing = false;
                record.MissingUntil = 0;
            }

            // A changed appearance needs a view refresh even when the Ghost stays the same.
            record.Ghost.SetMetadata(nameValue, variant);
            if (variantChanged)
            {
                record.ViewVersion++;
                record.ViewDirty = true;
            }

            if (owner != null)
            {
                if (!record.Ghost.IsAvailable && record.Ghost.LastError == null)
                {
                    record.PendingActivation = true;
                }
            }

            if (record.Presence != null)
            {
                EnsurePresence(record);
            }

            return existingTyped;
        }

        private Record CreateRoot<TGhost>(PresenceDetector owner, Key key, Variant? variant, string nameValue,
            Anchor anchor, ManifestationBlueprintSnapshot blueprint, bool createPresence) where TGhost : Ghost
        {
            Ghost prefab = blueprint == null ? null : blueprint.GhostPrefab;
            if (anchor == null || anchor.Transform == null)
            {
                throw new InvalidOperationException("The anchor '" + key.AnchorId + "' does not exist.");
            }

            Transform anchorTransform = anchor.Transform;

            // Keep the root inactive until its Key and first data are ready.
            GameObject staging = new GameObject("[Emas Staging]");
            staging.transform.SetParent(anchorTransform, false);
            staging.SetActive(false);

            TGhost typed;
            try
            {
                // Create under an inactive parent so OnEnable cannot run before the root gets its Key.
                if (prefab == null)
                {
                    GameObject gameObject = new GameObject(key.EntityId);
                    gameObject.transform.SetParent(staging.transform, false);
                    typed = gameObject.AddComponent<TGhost>();
                }
                else
                {
                    Ghost clone = UnityEngine.Object.Instantiate(prefab, staging.transform, false);
                    typed = clone.GetComponent<TGhost>();
                    if (typed == null)
                    {
                        throw new InvalidOperationException("ManifestationBlueprint for kind " + key.Kind.Id + " prefab " + prefab.name + " does not contain required component " + typeof(TGhost).FullName + ".");
                    }
                }

                // Set the Key, then move the inactive root under its Anchor.
                typed.gameObject.name = key.EntityId;
                typed.gameObject.SetActive(false);
                typed.Initialize(anchor, key, nameValue ?? key.EntityId, variant ?? Variant.None);
                typed.transform.SetParent(anchorTransform, false);
                typed.gameObject.SetActive(false);
            }
            catch
            {
                UnityEngine.Object.Destroy(staging);
                throw;
            }

            UnityEngine.Object.Destroy(staging);
            // Add the ready root to tracking so failed startup can undo it or restore a prepared root.
            Record newRecord = new Record(typed, owner, blueprint);
            newRecord.LastPublishedAt = owner == null ? 0 : _elapsedSeconds();
            newRecord.PendingActivation = owner != null;
            newRecord.ViewDirty = true;
            _identities.Add(newRecord);
            if (createPresence)
            {
                EnsurePresence(newRecord);
            }
            typed.SetStage(GhostStage.Prepared);
            long? previousInitialization = newRecord.InitializingOwnership;
            newRecord.InitializingOwnership = newRecord.OwnershipVersion;
            try
            {
                InvokeLifecycleHook(newRecord, GhostStage.Prepared, owner == null);
            }
            catch
            {
                RemoveRecord(newRecord);
                throw;
            }
            finally
            {
                newRecord.InitializingOwnership = previousInitialization;
            }
            return newRecord;
        }

        private Presence EnsurePresence(Record record)
        {
            // Name and appearance changes keep the same Presence. Only removal ends its lifetime.
            if (record.Presence == null)
            {
                record.Presence = new Presence(_realm, record.Key, record.Ghost.Name, record.Ghost.Variant);
                record.Presence.BindRoot(record.Ghost);
                record.Presence.SetError(record.Ghost.LastError, record.Ghost.LastErrorContext);
            }
            else
            {
                record.Presence.SetMetadata(record.Ghost.Name, record.Ghost.Variant, null);
            }

            record.Presence.SetAvailable(record.Ghost.IsAvailable);
            return record.Presence;
        }

        private TGhost RequireGhost<TGhost>(IGhost ghost) where TGhost : Ghost
        {
            TGhost typed = ghost as TGhost;
            if (typed == null)
            {
                throw new InvalidOperationException("The existing ghost does not contain " + typeof(TGhost).FullName + ".");
            }

            return typed;
        }

        private void InitializePresence(Record record, Action<Presence, Ghost> localInitializer, IPresenceInitializer initializer)
        {
            PresenceDetector owner = record.Owner;
            long generation = record.RegistrationGeneration;
            long ownership = record.OwnershipVersion;
            long? previousInitialization = record.InitializingOwnership;
            record.InitializingOwnership = ownership;
            _entityCallbackDepth++;
            try
            {
                // Capability-only reinitialization replaces the complete preceding binding generation too.
                if (record.Bindings != null)
                {
                    ClearTraitBindings(record);
                    if (!IsCurrentOwnership(record, owner, generation, ownership))
                    {
                        return;
                    }
                }

                record.Bindings = new BindingScope();
                record.Presence.SetBindingScope(record.Bindings);
                if (localInitializer != null)
                {
                    localInitializer(record.Presence, record.Ghost);
                }
                else if (initializer != null)
                {
                    initializer.Initialize(record.Presence);
                }

                // Application code can remove a root or restart its detector during initialization.
                if (IsCurrentOwnership(record, owner, generation, ownership))
                {
                    record.PresenceInitialized = true;
                }
            }
            catch (Exception exception)
            {
                Fail(record, owner, generation, ownership, exception, "Initialize Ghost");
            }
            finally
            {
                _entityCallbackDepth--;
                record.InitializingOwnership = previousInitialization;
            }
        }

        private bool IsCurrentOwnership(Record record, PresenceDetector owner, long generation, long ownership)
        {
            return !_realm.IsDisposed && _identities.Contains(record) && record.Ghost != null
                && record.Owner == owner && record.RegistrationGeneration == generation
                && record.OwnershipVersion == ownership && owner != null && owner.IsRegistration(_realm, generation);
        }

        private void InvokeLifecycleHook(Record record, GhostStage stage, bool propagateFailure = false)
        {
            if (record.Ghost == null)
            {
                return;
            }

            PresenceDetector owner = record.Owner;
            long generation = record.RegistrationGeneration;
            long ownership = record.OwnershipVersion;
            string operation = "Ghost.On" + stage;
            record.LifecycleCallbackDepth++;
            _entityCallbackDepth++;
            _sceneChanges.BeginDeferredChanges();
            try
            {
                record.Ghost.InvokeStageHook(stage);
            }
            catch (Exception exception)
            {
                string context = PresenceDetector.DescribeError(owner == null ? "realm" : owner.CaptureErrorContext(),
                    operation, record.Key.Kind, record.Key.EntityId);
                if (propagateFailure)
                {
                    SetError(record, exception, context);
                    throw;
                }

                if (stage == GhostStage.Removed || !IsCurrentOwnership(record, owner, generation, ownership))
                {
                    // Cleanup for a stopped or removed root keeps its own diagnostics without touching a new attachment.
                    if ((stage == GhostStage.Removed || stage == GhostStage.Unavailable)
                        && record.Ghost.LastError == null && record.Owner == owner
                        && record.RegistrationGeneration == generation && record.OwnershipVersion == ownership)
                    {
                        SetError(record, exception, context);
                    }
                    PresenceDetector.LogError(exception, context, record.Ghost);
                }
                else if (record.Ghost.LastError != null)
                {
                    PresenceDetector.LogError(exception, context, record.Ghost);
                }
                else
                {
                    Fail(record, owner, generation, ownership, exception, operation);
                }
            }
            finally
            {
                _entityCallbackDepth--;
                record.LifecycleCallbackDepth--;
                try
                {
                    CompletePendingLifecycle(record);
                }
                finally
                {
                    _sceneChanges.EndDeferredChanges();
                }
            }
        }

        private void CompletePendingLifecycle(Record record)
        {
            if (record.ClearingBindings || record.LifecycleCallbackDepth > 0)
            {
                return;
            }

            if (record.UnavailableHookPending)
            {
                record.UnavailableHookPending = false;
                if (record.Ghost != null && record.Ghost.Stage == GhostStage.Unavailable)
                {
                    InvokeLifecycleHook(record, GhostStage.Unavailable);
                }
            }

            if (!record.RemovalPending)
            {
                return;
            }

            record.RemovalPending = false;
            _views.Destroy(record);
            // Scene callbacks can queue deactivation; enter Removed only after that queued change actually completes.
            _sceneChanges.Destroy(record.RootObject, () =>
            {
                if (!ReferenceEquals(record.Ghost, null) && record.Ghost.SetStage(GhostStage.Removed)
                    && record.Ghost != null)
                {
                    InvokeLifecycleHook(record, GhostStage.Removed);
                }
            });
        }

        private static void SetError(Record record, Exception exception, string context)
        {
            record.Ghost.SetError(exception, context);
            if (record.Presence != null)
            {
                record.Presence.SetError(exception, context);
            }
        }

        private void InvalidateAvailability(Record record, bool releaseSource = true)
        {
            // Release old readers before hiding the root, even when keeping it for a restart or grace period.
            record.PendingActivation = false;
            record.PresenceInitialized = false;

            // Change these versions so unfinished reader and view work knows it must stop using old data.
            record.OwnershipVersion++;
            record.ViewVersion++;
            record.ViewDirty = true;
            if (!ReferenceEquals(record.Ghost, null))
            {
                if (!record.RemovalPending || record.Ghost.Stage != GhostStage.Prepared)
                {
                    record.UnavailableHookPending |= record.Ghost.SetStage(GhostStage.Unavailable);
                }
            }

            if (record.Presence != null)
            {
                record.Presence.SetAvailable(false);
                if (releaseSource)
                {
                    record.Presence.SetSource(null);
                }
            }

            // Report the loss to queries even if the source reports the same Key again right away.
            _subscriptions.Forget(record.Key);
            ClearTraitBindings(record);
            CompletePendingLifecycle(record);
        }

        private void ClearTraitBindings(Record record)
        {
            if (record.ClearingBindings)
            {
                return;
            }

            // Typed readers must lose cached packets even when Unity has already destroyed the root container.
            record.Bindings?.Release();
            record.Bindings = null;
            record.Presence?.SetBindingScope(null);
            if (record.RootObject == null)
            {
                return;
            }

            // A destroyed marker can leave live traits on its owned GameObject until cleanup finishes.
            IReadOnlyList<Trait> traits = record.Ghost != null
                ? record.Ghost.Traits : record.RootObject.GetComponents<Trait>();
            record.ClearingBindings = true;
            _entityCallbackDepth++;
            _sceneChanges.BeginDeferredChanges();
            try
            {
                // Release readers before resetting processing traits, whose reset hooks may call application code.
                for (int pass = 0; pass < 2; pass++)
                {
                    foreach (Trait trait in traits)
                    {
                        bool processing = trait is Filter || trait is Extrapolation;
                        if (trait == null || processing != (pass == 1))
                        {
                            continue;
                        }

                        try
                        {
                            trait.ClearBinding();
                        }
                        catch (Exception exception)
                        {
                            // A broken reset must not prevent the remaining readers or roots from being released.
                            PresenceDetector.LogError(exception, "Clear trait bindings for " + record.Key + " (" + trait.GetType().Name + ")");
                        }
                    }
                }
            }
            finally
            {
                _entityCallbackDepth--;
                record.ClearingBindings = false;
                try
                {
                    CompletePendingLifecycle(record);
                }
                finally
                {
                    _sceneChanges.EndDeferredChanges();
                }
            }
        }

        private void DeactivateRecords(IReadOnlyList<Record> records, PresenceDetector owner)
        {
            // An earlier OnDisable may report another root again. Check its owner and availability before hiding it.
            for (int index = 0; index < records.Count; index++)
            {
                Record record = records[index];
                if (_identities.Contains(record) && record.Owner == owner && record.Ghost != null
                    && !record.Ghost.IsAvailable)
                {
                    _sceneChanges.SetActive(record.Ghost.gameObject, false);
                }
            }
        }

        private void SuspendUnavailableReading(Record record, PresenceDetector owner, long generation, long ownership)
        {
            if (!IsCurrentOwnership(record, owner, generation, ownership))
            {
                return;
            }

            // Missing data is an availability transition; it does not retain an exception or stop the detector.
            InvalidateAvailability(record, releaseSource: false);
            if (_identities.Contains(record) && record.Ghost != null && !record.Ghost.IsAvailable)
            {
                _sceneChanges.SetActive(record.RootObject, false);
            }
        }
    }
}
