namespace Emas
{
    /// <summary>Describes whether a typed reader supplied an observation.</summary>
    public enum ReadStatus
    {
        /// <summary>The source or channel cannot currently supply a value.</summary>
        Unavailable,

        /// <summary>The reader supplied a value, including an explicit zero or null.</summary>
        Value,

        /// <summary>No new observation arrived; retain the preceding channel value.</summary>
        NoNewObservation
    }
}
