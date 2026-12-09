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

        /// <summary>Identifies one source attachment immediately after its reported failure.</summary>
        internal readonly struct FailureToken
        {
            private readonly TrackedRoot _tracked;
            private readonly Ghost _ghost;
            private readonly PresenceDetector _owner;
            private readonly long _generation;
            private readonly long _ownership;
            private readonly Exception _exception;

            /// <summary>Gets whether the exact failed attachment still belongs to this realm.</summary>
            internal bool IsCurrent
            {
                get
                {
                    Record record = _tracked._record;
                    Realm realm = _tracked._realm;
                    return realm != null && !realm.IsDisposed && realm.ContainsTracked(record)
                        && _ghost != null && ReferenceEquals(record.Ghost, _ghost)
                        && ReferenceEquals(record.Owner, _owner) && _owner.IsRegistration(realm, _generation)
                        && record.RegistrationGeneration == _generation && record.OwnershipVersion == _ownership
                        && !_ghost.IsAvailable && !record.PendingActivation && ReferenceEquals(_ghost.LastError, _exception);
                }
            }

            /// <summary>Captures the ownership expected after reporting one failure.</summary>
            /// <param name="tracked">The live attachment about to fail.</param>
            /// <param name="exception">The original failure.</param>
            internal FailureToken(TrackedRoot tracked, Exception exception)
            {
                Record record = tracked._record;
                _tracked = tracked;
                _ghost = record.Ghost;
                _owner = record.Owner;
                _generation = record.RegistrationGeneration;
                _ownership = unchecked(record.OwnershipVersion + 1);
                _exception = exception;
            }
        }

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

        /// <summary>Checks whether another guard identifies this exact tracking record.</summary>
        /// <param name="other">The guard to compare.</param>
        /// <returns>True when both guards refer to the same Realm and record.</returns>
        internal bool RefersTo(TrackedRoot other)
        {
            return ReferenceEquals(_realm, other._realm) && ReferenceEquals(_record, other._record);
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

        /// <summary>Reports a failure and identifies the resulting unavailable attachment when it remains unchanged.</summary>
        /// <param name="exception">The original callback error.</param>
        /// <param name="operation">The failed operation.</param>
        /// <param name="token">The exact post-failure ownership on success.</param>
        /// <returns>True when the failure caused one availability transition for the same attachment.</returns>
        internal bool TryReportFailure(Exception exception, string operation, out FailureToken token)
        {
            token = default;
            if (!IsCurrent)
            {
                return false;
            }
            FailureToken expected = new FailureToken(this, exception);
            _realm.FailGhost(_record, _record.Owner, _record.RegistrationGeneration,
                _record.OwnershipVersion, exception, operation);
            if (!expected.IsCurrent)
            {
                return false;
            }
            token = expected;
            return true;
        }
    }
}
