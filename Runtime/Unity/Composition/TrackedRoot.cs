using System;

namespace Emas
{
    /// <summary>Provides guarded local access to tracking state without exporting a Record.</summary>
    internal readonly struct TrackedRoot
    {
        /// <summary>Reads per-call state without copying large spatial values into a closure or delegate call.</summary>
        /// <typeparam name="TState">The invocation state.</typeparam>
        /// <typeparam name="TResult">The callback result.</typeparam>
        /// <param name="root">The current tracked root.</param>
        /// <param name="state">The state borrowed for this invocation.</param>
        /// <returns>The callback result.</returns>
        internal delegate TResult Callback<TState, TResult>(Ghost root, in TState state);

        private readonly Realm _realm;
        private readonly Record _record;

        /// <summary>Gets the current Unity root.</summary>
        /// <value>The root, or null for a default or removed entry.</value>
        internal Ghost Root => _record != null ? _record.Ghost : null;

        /// <summary>Gets the source ownership revision.</summary>
        /// <value>A revision distinguishing attachment and ownership changes.</value>
        internal long Version => _record != null
            ? unchecked(_record.RegistrationGeneration * 397L ^ _record.OwnershipVersion) : 0;

        /// <summary>Gets whether this root can complete presentation.</summary>
        /// <value>True for a live current source with available or pending data.</value>
        internal bool IsCurrent => _realm != null && !_realm.IsDisposed && _record != null
            && _realm.ContainsTracked(_record) && _record.Ghost != null && _record.Owner != null
            && _record.Owner.IsRegistration(_realm, _record.RegistrationGeneration)
            && (_record.Ghost.IsAvailable || _record.PendingActivation);

        /// <summary>Gets whether first-data activation is pending.</summary>
        /// <value>True until the root completes first or recovery activation.</value>
        internal bool PendingActivation => _record != null && _record.PendingActivation;

        /// <summary>Creates a guarded tracking entry for a completion phase.</summary>
        /// <param name="realm">The owning Realm.</param>
        /// <param name="record">The privately retained tracking record.</param>
        internal TrackedRoot(Realm realm, Record record)
        {
            _realm = realm;
            _record = record;
        }

        /// <summary>Runs application processing under this entity's failure and ownership boundary.</summary>
        /// <typeparam name="TState">The per-call state passed without capturing a delegate.</typeparam>
        /// <typeparam name="TResult">The copied result type.</typeparam>
        /// <param name="state">The state used only by this invocation.</param>
        /// <param name="callback">The root callback to evaluate.</param>
        /// <param name="result">The callback result on success.</param>
        /// <param name="operation">The failure context.</param>
        /// <returns>True when the same ownership remains live after the callback.</returns>
        internal bool TryInvoke<TState, TResult>(in TState state, Callback<TState, TResult> callback,
            out TResult result, string operation)
        {
            result = default(TResult);
            if (!IsCurrent)
            {
                return false;
            }
            PresenceDetector owner = _record.Owner;
            long generation = _record.RegistrationGeneration;
            long ownership = _record.OwnershipVersion;
            _realm.BeginEntityCallback();
            try
            {
                result = callback(_record.Ghost, in state);
                return IsCurrent && _record.Owner == owner && _record.RegistrationGeneration == generation
                    && _record.OwnershipVersion == ownership;
            }
            catch (Exception exception)
            {
                _realm.FailGhost(_record, owner, generation, ownership, exception, operation);
                return false;
            }
            finally
            {
                _realm.EndEntityCallback();
            }
        }

        /// <summary>Publishes presentation visibility while preserving source availability.</summary>
        /// <param name="visible">Whether the completed pose permits presentation.</param>
        internal void SetPresentationVisible(bool visible)
        {
            if (_realm != null && _record != null && _realm.ContainsTracked(_record) && _record.SpatialVisible != visible)
            {
                _record.SpatialVisible = visible;
                _record.ViewVersion++;
                _record.ViewDirty = true;
            }
        }

        /// <summary>Reports a processing error against the current source attachment.</summary>
        /// <param name="exception">The original callback error.</param>
        /// <param name="operation">The failed operation.</param>
        internal void Fail(Exception exception, string operation)
        {
            if (IsCurrent)
            {
                _realm.FailGhost(_record, _record.Owner, _record.RegistrationGeneration,
                    _record.OwnershipVersion, exception, operation);
            }
        }
    }
}
