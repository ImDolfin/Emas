namespace Emas.Tests
{
    /// <summary>Provides an authored root component for Kind registration and source-handover scenarios.</summary>
    public sealed class RegistrationValueTrait : Trait<int>, IRegistrationValue
    {
        /// <summary>Gets the most recently applied application value.</summary>
        /// <value>The mapped value, initially zero.</value>
        public int Value
        {
            get;
            private set;
        }

        /// <summary>Stores an application value independently of its source.</summary>
        /// <param name="data">The mapped application value.</param>
        public override void Apply(int data)
        {
            Value = data;
        }
    }
}
