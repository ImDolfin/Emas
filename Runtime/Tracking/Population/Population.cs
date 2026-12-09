using System;
using System.Collections.Generic;
using UnityEngine;

namespace Emas
{
    /// <summary>Owns tracked entity creation, initialization, ownership and availability transitions.</summary>
    internal sealed class Population
    {
        private const string StagingObjectName = "[Emas Staging]";
        private const string UpdateTraitsOperation = "Update traits";
        private const string GhostLifecycleOperationPrefix = nameof(Ghost) + ".On";
        private const string GhostUpdateOperation = GhostLifecycleOperationPrefix + "Update";
        private const string ActivationOperation = "Activate";
        private const string GhostInitializationOperation = "Initialize Ghost";

        private const long NoHandoverUpdate = 0;
        private const long AwaitingSourceRegistration = -1;
        private const long UnstartedBindingPass = 0;

        private readonly Realm _realm;
        private readonly IdentityMap _identities;
        private readonly Func<double> _elapsedSeconds;
        private readonly ViewManager _views;
        private readonly Subscriptions _subscriptions;
        private readonly SceneChangeQueue _sceneChanges;
        private readonly Dictionary<string, KindDefinition> _definitions =
            new Dictionary<string, KindDefinition>(StringComparer.Ordinal);
        private readonly Dictionary<string, (Type RootType, Action<Presence, Ghost> Callback)> _initializerPlans =
            new Dictionary<string, (Type RootType, Action<Presence, Ghost> Callback)>(StringComparer.Ordinal);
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

        /// <summary>Replaces the default binding plan for roots created after this registration.</summary>
        /// <typeparam name="TGhost">The Ghost component required by the callback.</typeparam>
        /// <param name="kind">The valid Kind to configure.</param>
        /// <param name="initialize">The callback captured by future roots.</param>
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

            KindDefinition definition = DefinitionForKind(kind).WithInitializer(initialize);
            _initializerPlans[kind.Id] = (typeof(TGhost), (presence, root) => initialize(presence, (TGhost)root));
            _definitions[kind.Id] = definition;
        }

        /// <summary>Validates updated root authoring against the currently registered binding plan.</summary>
        /// <param name="blueprint">The asset whose root settings are being captured.</param>
        /// <returns>A validated replacement used only by future root creation.</returns>
        internal KindDefinition CaptureBlueprintDefinition(ManifestationBlueprint blueprint)
        {
            KindDefinition current;
            if (_definitions.TryGetValue(blueprint.Kind.Id, out current))
            {
                return current.WithPrefab(blueprint, blueprint.GhostPrefab);
            }
            (Type RootType, Action<Presence, Ghost> Callback) plan;
            bool configured = _initializerPlans.TryGetValue(blueprint.Kind.Id, out plan);
            return new KindDefinition(blueprint.Kind, blueprint, blueprint.GhostPrefab,
                configured ? plan.RootType : typeof(Ghost), configured ? plan.Callback : null, null);
        }

        /// <summary>Publishes a validated root definition without changing retained Record definitions.</summary>
        /// <param name="definition">The complete future-root definition.</param>
        /// <param name="staleKinds">Old asset mappings released by a Kind retarget, or null.</param>
        /// <param name="replaceInitializerPlan">
        /// True when a combined registration replaces any separate default initializer.
        /// </param>
        internal void RegisterDefinition(KindDefinition definition, IReadOnlyList<Kind> staleKinds, bool replaceInitializerPlan)
        {
            if (staleKinds != null)
            {
                foreach (Kind kind in staleKinds)
                {
                    KindDefinition previous;
                    if (_definitions.TryGetValue(kind.Id, out previous) && ReferenceEquals(previous.Asset, definition.Asset))
                    {
                        _definitions.Remove(kind.Id);
                    }
                }
            }
            if (replaceInitializerPlan)
            {
                _initializerPlans.Remove(definition.Kind.Id);
            }
            _definitions[definition.Kind.Id] = definition;
        }

        /// <summary>Checks an Anchor initializer's declarations against known Kinds before source startup.</summary>
        /// <param name="requirements">Captures root requirements independently for each Kind.</param>
        internal void ValidateInitializer(Func<Kind, IEnumerable<Type>> requirements)
        {
            foreach (KindDefinition definition in new List<KindDefinition>(_definitions.Values))
            {
                definition.WithOverride(null, requirements(definition.Kind));
            }
        }

        /// <summary>Releases application callbacks and authoring references after realm disposal.</summary>
        internal void ClearDefinitions()
        {
            _definitions.Clear();
            _initializerPlans.Clear();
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
            AppearanceSnapshot appearances) where TGhost : Ghost
        {
            return (TGhost)GetOrCreateRecord<TGhost>(owner, anchorId, entityId, kind, variant, nameValue,
                anchor, appearances, false).Ghost;
        }

        internal Presence ApplyPresenceDetection(PresenceDetector detector, string anchorId, string entityId,
            Kind kind, string name, Variant? variant, List<Type> capabilitySnapshot, object source,
            Anchor anchor, AppearanceSnapshot appearances)
        {
            long detectedGeneration = detector.RegistrationGeneration;
            Record record = GetOrCreateRecord<Ghost>(
                detector, anchorId, entityId, kind, variant, name, anchor, appearances, true);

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
                InitializePresence(record);
            }

            return presence;
        }

        internal void Fail(Record record, PresenceDetector owner, long generation, long ownership,
            Exception exception, string operation)
        {
            string sourceContext = owner == null ? PresenceDetector.RealmErrorContext : owner.CaptureErrorContext();
            string context = PresenceDetector.DescribeError(sourceContext, operation, record.Key.Kind, record.Key.EntityId);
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
                if (!_identities.Contains(record) || record.HandoverUpdate == NoHandoverUpdate
                    || updateNumber < record.HandoverUpdate)
                {
                    continue;
                }

                // Wait only for startup work. Later queued work must not keep old roots alive forever.
                if (hasPendingThrough(record.HandoverDispatchSequence))
                {
                    continue;
                }

                record.HandoverUpdate = NoHandoverUpdate;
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
                record.RegistrationGeneration = AwaitingSourceRegistration;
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
            for (int recordIndex = 0; recordIndex < records.Count; recordIndex++)
            {
                RefreshEntityTraits(records[recordIndex], onlyOwner);
            }
        }

        internal void UpdateGhosts(IReadOnlyList<Record> records)
        {
            for (int recordIndex = 0; recordIndex < records.Count; recordIndex++)
            {
                UpdateEntityGhost(records[recordIndex]);
            }
        }

        /// <summary>Reads one entity's traits and then runs its eligible Ghost hook.</summary>
        /// <param name="record">The current membership snapshot entry.</param>
        /// <param name="onlyOwner">The source being finalized, or null for all sources.</param>
        /// <param name="updateGhost">Whether this is a frame update that invokes Ghost behavior.</param>
        internal void RefreshEntity(Record record, PresenceDetector onlyOwner, bool updateGhost)
        {
            RefreshEntityTraits(record, onlyOwner);
            if (updateGhost)
            {
                UpdateEntityGhost(record);
            }
        }

        internal void ActivateRoots(IReadOnlyList<Record> records, PresenceDetector onlyOwner)
        {
            // Make ready roots available before the Realm updates their views.
            for (int index = 0; index < records.Count; index++)
            {
                Record record = records[index];
                if (!CanFinalize(record, onlyOwner) || !record.PendingActivation
                    || (record.Bindings != null && record.Bindings.Pass == UnstartedBindingPass))
                {
                    continue;
                }

                Spatial spatial = record.Ghost.GetComponent<Spatial>();
                if (spatial != null && spatial.enabled && spatial.IsWaitingForProcessing)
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
                    Fail(record, owner, generation, ownership, exception, ActivationOperation);
                }
            }
        }

        private void RefreshEntityTraits(Record record, PresenceDetector onlyOwner)
        {
            if (!CanFinalize(record, onlyOwner) || (!record.PendingActivation && !record.Ghost.IsAvailable))
            {
                return;
            }
            PresenceDetector owner = record.Owner;
            long generation = record.RegistrationGeneration;
            long ownership = record.OwnershipVersion;
            _entityCallbackDepth++;
            try
            {
                // One entity's readers share a packet, including its disabled traits.
                record.Bindings?.BeginReadPass();
                ReadEntityTraits(record, onlyOwner, owner, generation, ownership);
            }
            catch (ReadingUnavailableException)
            {
                SuspendUnavailableReading(record, owner, generation, ownership);
            }
            catch (Exception exception)
            {
                Fail(record, owner, generation, ownership, exception, UpdateTraitsOperation);
            }
            finally
            {
                _entityCallbackDepth--;
            }
        }

        private void ReadEntityTraits(Record record, PresenceDetector onlyOwner, PresenceDetector owner,
            long generation, long ownership)
        {
            IReadOnlyList<Trait> traits = record.Ghost.Traits;
            for (int index = 0; index < traits.Count; index++)
            {
                Trait trait = traits[index];
                if (trait == null || !trait.enabled || !trait.NeedsRefresh)
                {
                    continue;
                }
                // An earlier reader may replace the source. Never continue through old bindings.
                if (!CanFinalize(record, onlyOwner) || record.Owner != owner
                    || record.RegistrationGeneration != generation || record.OwnershipVersion != ownership)
                {
                    break;
                }
                trait.Refresh();
            }
        }

        private void UpdateEntityGhost(Record record)
        {
            if (!CanFinalize(record, null) || !record.Ghost.enabled
                || (!record.PendingActivation && !record.Ghost.IsAvailable))
            {
                return;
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
                Fail(record, owner, generation, ownership, exception, GhostUpdateOperation);
            }
            finally
            {
                _entityCallbackDepth--;
            }
        }

        private KindDefinition DefinitionForKind(Kind kind)
        {
            KindDefinition definition;
            if (_definitions.TryGetValue(kind.Id, out definition))
            {
                return definition;
            }

            (Type RootType, Action<Presence, Ghost> Callback) plan;
            bool configured = _initializerPlans.TryGetValue(kind.Id, out plan);
            return new KindDefinition(kind, null, null, configured ? plan.RootType : typeof(Ghost),
                configured ? plan.Callback : null, null);
        }

        private Record GetOrCreateRecord<TGhost>(PresenceDetector owner, string anchorId, string entityId,
            Kind kind, Variant? variant, string nameValue, Anchor anchor,
            AppearanceSnapshot appearances, bool createPresence) where TGhost : Ghost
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
                        throw new InvalidOperationException(
                            "Cannot report an entity while its initializer or binding cleanup is running: " + key);
                    }

                    ReuseRoot<TGhost>(record, owner, variant, nameValue, appearances);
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

            KindDefinition definition = DefinitionForKind(kind).ForRootType(typeof(TGhost));
            if (anchor.InitializeGhost != null)
            {
                definition = definition.WithOverride(anchor.InitializeGhost, anchor.RequiredGhostContracts(kind));
            }
            return CreateRoot<TGhost>(owner, key, variant, nameValue, anchor, definition, appearances, createPresence);
        }

        private TGhost ReuseRoot<TGhost>(Record record, PresenceDetector owner, Variant? variant,
            string nameValue, AppearanceSnapshot appearances) where TGhost : Ghost
        {
            TGhost existingTyped = RequireGhost<TGhost>(record.Ghost);
            if (owner != null && record.Owner != null && record.Owner != owner)
            {
                throw new InvalidOperationException("The ghost is owned by another source.");
            }

            // Update changed view settings even when the root and owner stay the same.
            if (!ReferenceEquals(record.Appearances, appearances))
            {
                record.Appearances = appearances;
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
                record.HandoverUpdate = NoHandoverUpdate;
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
            Anchor anchor, KindDefinition definition, AppearanceSnapshot appearances, bool createPresence) where TGhost : Ghost
        {
            Ghost prefab = definition.GhostPrefab;
            Type rootType = definition.ResolveRootType(typeof(TGhost));
            if (anchor == null || anchor.Transform == null)
            {
                throw new InvalidOperationException("The anchor '" + key.AnchorId + "' does not exist.");
            }

            Transform anchorTransform = anchor.Transform;

            // Keep the root inactive until its Key and first data are ready.
            GameObject staging = new GameObject(StagingObjectName);
            staging.transform.SetParent(anchorTransform, false);
            staging.SetActive(false);

            Ghost typed;
            try
            {
                // Create under an inactive parent so OnEnable cannot run before the root gets its Key.
                if (prefab == null)
                {
                    GameObject gameObject = new GameObject(key.EntityId);
                    gameObject.transform.SetParent(staging.transform, false);
                    typed = (Ghost)gameObject.AddComponent(rootType);
                }
                else
                {
                    Ghost clone = UnityEngine.Object.Instantiate(prefab, staging.transform, false);
                    typed = clone.GetComponent(rootType) as Ghost;
                    if (typed == null)
                    {
                        throw new InvalidOperationException(
                            "Kind definition for kind " + key.Kind.Id + " prefab " + prefab.name
                            + " does not contain required component " + rootType.FullName + ".");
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
            Record newRecord = new Record(typed, owner, definition, appearances);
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

        private void InitializePresence(Record record)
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
                record.Definition.Initialize(record.Presence, record.Ghost);

                // Application code can remove a root or restart its detector during initialization.
                if (IsCurrentOwnership(record, owner, generation, ownership))
                {
                    record.PresenceInitialized = true;
                }
            }
            catch (Exception exception)
            {
                Fail(record, owner, generation, ownership, exception, GhostInitializationOperation);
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
            string operation = GhostLifecycleOperationPrefix + stage;
            record.LifecycleCallbackDepth++;
            _entityCallbackDepth++;
            _sceneChanges.BeginDeferredChanges();
            try
            {
                record.Ghost.InvokeStageHook(stage);
            }
            catch (Exception exception)
            {
                string sourceContext = owner == null ? PresenceDetector.RealmErrorContext : owner.CaptureErrorContext();
                string context = PresenceDetector.DescribeError(sourceContext, operation, record.Key.Kind, record.Key.EntityId);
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
                const int releaseReadersPass = 0;
                const int cleanupPassCount = 2;
                for (int pass = releaseReadersPass; pass < cleanupPassCount; pass++)
                {
                    foreach (Trait trait in traits)
                    {
                        if (trait == null)
                        {
                            continue;
                        }

                        try
                        {
                            if (pass == releaseReadersPass)
                            {
                                trait.ReleaseReader();
                            }
                            else
                            {
                                trait.ResetProcessing();
                            }
                        }
                        catch (Exception exception)
                        {
                            // A broken reset must not prevent the remaining readers or roots from being released.
                            PresenceDetector.LogError(
                                exception, "Clear trait bindings for " + record.Key + " (" + trait.GetType().Name + ")");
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
