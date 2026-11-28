using System;

namespace Emas
{
    /// <summary>Reads a source-independent value and applies it to a Ghost on each realm update.</summary>
    /// <typeparam name="TData">The input value needed by this trait.</typeparam>
    public abstract class Trait<TData> : Trait
    {
        private Func<TData> _read;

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
            _read = read ?? throw new ArgumentNullException(nameof(read));
        }

        /// <summary>Applies a value without knowledge of where it came from.</summary>
        /// <param name="data">The source-independent trait input.</param>
        /// <remarks>The realm calls this after reading a bound, enabled trait. Direct calls require Unity's main thread.</remarks>
        public abstract void Apply(TData data);

        internal override void Refresh()
        {
            // Save this reader's binding so its result cannot overwrite a new binding set during the read.
            Func<TData> read = _read;
            if (read == null)
            {
                return;
            }

            TData data = read();
            // The reader may remove, disable or reconnect its own trait before returning.
            if (this != null && enabled && ReferenceEquals(_read, read))
            {
                Apply(data);
            }
        }

        internal override void ClearBinding()
        {
            _read = null;
        }
    }
}
