namespace Emas.Tests
{
    /// <summary>Retains an independently timed numeric channel for typed-binding consumer scenarios.</summary>
    public sealed class BindingNumberTrait : Trait<(int Value, Timestamp Time)>
    {
        /// <summary>Counts explicitly applied observations.</summary>
        internal int Applies;

        /// <summary>Counts explicit channel clear operations.</summary>
        internal int Clears;

        /// <summary>Gets the retained numeric channel value.</summary>
        /// <value>The last supplied value.</value>
        internal int Value
        {
            get;
            private set;
        }

        /// <summary>Gets the independently retained numeric timestamp.</summary>
        /// <value>The last numeric SDK sample time.</value>
        internal Timestamp Time
        {
            get;
            private set;
        }

        /// <summary>Gets whether this channel currently has data.</summary>
        /// <value>False initially and after an explicit clear.</value>
        internal bool HasValue
        {
            get;
            private set;
        }

        /// <summary>Applies a supplied numeric observation, including zero.</summary>
        /// <param name="data">The channel value and its independent SDK timestamp.</param>
        public override void Apply((int Value, Timestamp Time) data)
        {
            Applies++;
            Value = data.Value;
            Time = data.Time;
            HasValue = true;
        }

        /// <summary>Marks this channel unavailable without applying a synthetic zero.</summary>
        internal void Clear()
        {
            Clears++;
            HasValue = false;
        }
    }
}
