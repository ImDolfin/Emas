using System;

namespace Emas
{
    /// <summary>Reads a source-independent value and applies it to a Ghost on each realm update.</summary>
    /// <typeparam name="TData">The input value needed by this trait.</typeparam>
    public abstract class Trait<TData> : Trait
    {
        private Func<ReadResult<TData>> _read;
        private Func<bool> _isCurrent;
        private MissingData _missing;
        private Action _clear;
        private long _bindingVersion;

        /// <summary>Gets whether this trait has a bound reader.</summary>
        /// <value>True until the reader is cleared or replaced.</value>
        internal override bool NeedsRefresh => _read != null;

        /// <summary>Connects this trait to a value reader without depending on the SDK's proxy type.</summary>
        /// <param name="read">Reads the latest value on Unity's main thread.</param>
        /// <remarks>
        /// Bind in the registered Ghost initializer. Rebinding replaces the previous reader.
        /// The realm reads enabled traits before projection and availability notifications.
        /// Reads also run at successful detector startup; they do not count as detector activity for inactivity expiry.
        /// A reader or Apply exception leaves only this entity unavailable and releases its bindings.
        /// Ghost.LastError retains the exception. Correct the code and start a new attachment to bind readers again.
        /// Disappearance, source handover and removal release readers; rediscovery reruns initialization.
        /// </remarks>
        /// <exception cref="ArgumentNullException">The reader is null.</exception>
        public void Bind(Func<TData> read)
        {
            if (read == null)
            {
                throw new ArgumentNullException(nameof(read));
            }

            _bindingVersion++;
            _read = () => ReadResult<TData>.FromValue(read());
            _isCurrent = null;
            _missing = MissingData.Retain;
            _clear = null;
        }

        /// <summary>Applies a value without knowledge of where it came from.</summary>
        /// <param name="data">The source-independent trait input.</param>
        /// <remarks>
        /// The realm calls this after reading a bound, enabled trait. Direct calls require Unity's main thread.
        /// </remarks>
        public abstract void Apply(TData data);

        /// <summary>Connects a validated root-scoped typed reader.</summary>
        /// <param name="reader">The current initializer generation's reader.</param>
        /// <param name="missing">The policy for an Unavailable result.</param>
        /// <param name="clear">The explicit channel clear operation for MissingData.Clear.</param>
        internal void BindReader(Reader<TData> reader, MissingData missing, Action clear)
        {
            _bindingVersion++;
            _read = reader.ReadCurrent;
            _isCurrent = () => reader.IsCurrent;
            _missing = missing;
            _clear = clear;
        }

        /// <summary>Applies this binding's current observation or missing-data policy.</summary>
        internal override void Refresh()
        {
            // Capture the binding before callbacks so reentrant replacement cannot apply stale data or policy.
            long version = _bindingVersion;
            Func<ReadResult<TData>> read = _read;
            Func<bool> isCurrent = _isCurrent;
            MissingData missing = _missing;
            Action clear = _clear;
            if (read == null)
            {
                return;
            }

            ReadResult<TData> result = read();
            if (this == null || !enabled || _bindingVersion != version || (isCurrent != null && !isCurrent()))
            {
                return;
            }

            if (result.Status == ReadStatus.Value)
            {
                Apply(result.Value);
            }
            else if (result.Status == ReadStatus.Unavailable)
            {
                if (missing == MissingData.Clear)
                {
                    clear();
                }
                else if (missing == MissingData.Unavailable)
                {
                    throw new ReadingUnavailableException();
                }
            }
        }

        /// <summary>Releases the reader and invalidates unfinished reads before processing reset.</summary>
        internal override void ReleaseReader()
        {
            _bindingVersion++;
            _read = null;
            _isCurrent = null;
            _clear = null;
        }
    }
}
