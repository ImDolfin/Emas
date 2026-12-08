using System;

namespace Emas
{
    /// <summary>Shares a typed observation within one root read pass without owning its SDK source.</summary>
    /// <typeparam name="T">The source-independent observation type.</typeparam>
    /// <remarks>Create through Presence.Read and bind authored traits through Presence.Bind on Unity's main thread.</remarks>
    public sealed class Reader<T>
    {
        private const long UncachedReadPass = -1;

        private readonly BindingScope _scope;
        private Func<bool> _isCurrent;
        private Func<ReadResult<T>> _read;
        private ReadResult<T> _cached;
        private long _cachedPass = UncachedReadPass;

        /// <summary>Gets the tracking-owned initializer scope for this reader.</summary>
        /// <value>The scope that invalidates this reader on release.</value>
        internal BindingScope Scope
        {
            get
            {
                return _scope;
            }
        }

        /// <summary>Gets whether the reader still belongs to the current source and initializer generation.</summary>
        /// <value>False after source replacement, removal or scope release.</value>
        internal bool IsCurrent
        {
            get
            {
                return _scope.IsActive && _read != null && _isCurrent != null && _isCurrent();
            }
        }

        /// <summary>Creates one cached reader in the tracking-owned initializer scope.</summary>
        /// <param name="scope">The scope owning cache and mapper cleanup.</param>
        /// <param name="isCurrent">Checks source-generation and root ownership without calling application code.</param>
        /// <param name="read">Maps one current observation.</param>
        internal Reader(BindingScope scope, Func<bool> isCurrent, Func<ReadResult<T>> read)
        {
            _scope = scope;
            _isCurrent = isCurrent;
            _read = read;
            _scope.Register(Invalidate);
        }

        /// <summary>Maps supplied values while preserving missing and unchanged outcomes.</summary>
        /// <typeparam name="TResult">The projected observation type.</typeparam>
        /// <param name="select">Maps a supplied immutable observation without capturing its SDK source.</param>
        /// <returns>A reader sharing this reader's cached observation and initializer lifetime.</returns>
        /// <exception cref="ArgumentNullException">The selector is null.</exception>
        /// <exception cref="InvalidOperationException">
        /// This reader no longer belongs to the current source generation.
        /// </exception>
        public Reader<TResult> Select<TResult>(Func<T, TResult> select)
        {
            if (select == null)
            {
                throw new ArgumentNullException(nameof(select));
            }

            return SelectResult(value => ReadResult<TResult>.FromValue(select(value)));
        }

        /// <summary>Maps a supplied packet to an independent channel outcome.</summary>
        /// <typeparam name="TResult">The channel's observation type.</typeparam>
        /// <param name="select">Maps a supplied packet to a value, unchanged observation or unavailable channel.</param>
        /// <returns>A reader sharing packet capture while retaining its own channel outcome and mapped timestamps.</returns>
        /// <exception cref="ArgumentNullException">The selector is null.</exception>
        /// <exception cref="InvalidOperationException">
        /// This reader no longer belongs to the current source generation.
        /// </exception>
        public Reader<TResult> SelectResult<TResult>(Func<T, ReadResult<TResult>> select)
        {
            if (select == null)
            {
                throw new ArgumentNullException(nameof(select));
            }

            if (!IsCurrent)
            {
                throw new InvalidOperationException("This reader no longer belongs to the current source generation.");
            }

            return new Reader<TResult>(_scope, () => IsCurrent, () =>
            {
                ReadResult<T> input = ReadCurrent();
                if (input.Status == ReadStatus.Value)
                {
                    return select(input.Value);
                }

                return input.Status == ReadStatus.NoNewObservation
                    ? ReadResult<TResult>.NoNewObservation : ReadResult<TResult>.Unavailable;
            });
        }

        /// <summary>Reads or reuses this pass's observation while rejecting reentrant source changes.</summary>
        /// <returns>The current observation, or NoNewObservation if this reader was superseded during the read.</returns>
        internal ReadResult<T> ReadCurrent()
        {
            if (!IsCurrent)
            {
                return ReadResult<T>.NoNewObservation;
            }

            long pass = _scope.Pass;
            if (_cachedPass == pass)
            {
                return _cached;
            }

            ReadResult<T> result;
            try
            {
                result = _read();
            }
            catch
            {
                // A superseded mapper cannot fail the replacement source's bindings.
                if (!IsCurrent || _scope.Pass != pass)
                {
                    return ReadResult<T>.NoNewObservation;
                }

                throw;
            }

            if (!IsCurrent || _scope.Pass != pass)
            {
                return ReadResult<T>.NoNewObservation;
            }

            _cached = result;
            _cachedPass = pass;
            return result;
        }

        private void Invalidate(bool release)
        {
            _cached = default(ReadResult<T>);
            _cachedPass = UncachedReadPass;
            if (release)
            {
                _read = null;
                _isCurrent = null;
            }
        }
    }
}
