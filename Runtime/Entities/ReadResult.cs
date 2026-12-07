using System;

namespace Emas
{
    /// <summary>Contains one typed observation or an explicit missing-data outcome.</summary>
    /// <typeparam name="T">The source-independent observation type.</typeparam>
    public readonly struct ReadResult<T>
    {
        private readonly ReadStatus _status;
        private readonly T _value;

        /// <summary>Gets the outcome of this read.</summary>
        /// <value>Unavailable for a default result; otherwise, the explicitly selected outcome.</value>
        public ReadStatus Status
        {
            get
            {
                return _status;
            }
        }

        /// <summary>Gets the supplied observation.</summary>
        /// <value>The value supplied by FromValue, including explicit zero or null.</value>
        /// <exception cref="InvalidOperationException">This result does not contain a value.</exception>
        public T Value
        {
            get
            {
                if (_status != ReadStatus.Value)
                {
                    throw new InvalidOperationException("This read did not supply a value.");
                }

                return _value;
            }
        }

        /// <summary>Gets an outcome that retains the preceding observation without applying it again.</summary>
        /// <value>A result with NoNewObservation status.</value>
        public static ReadResult<T> NoNewObservation
        {
            get
            {
                return new ReadResult<T>(ReadStatus.NoNewObservation, default(T));
            }
        }

        /// <summary>Gets an outcome handled by the binding's missing-data policy.</summary>
        /// <value>A result with Unavailable status and no observation.</value>
        public static ReadResult<T> Unavailable
        {
            get
            {
                return default(ReadResult<T>);
            }
        }

        private ReadResult(ReadStatus status, T value)
        {
            _status = status;
            _value = value;
        }

        /// <summary>Creates a result containing an observation.</summary>
        /// <param name="value">The observation; zero and null are explicit values.</param>
        /// <returns>A result with Value status.</returns>
        public static ReadResult<T> FromValue(T value)
        {
            return new ReadResult<T>(ReadStatus.Value, value);
        }
    }
}
