namespace Emas.Tests
{
    /// <summary>Exposes application data used to verify declared Kind root contracts.</summary>
    internal interface IRegistrationValue
    {
        /// <summary>Gets the last value applied by the root's captured binding plan.</summary>
        /// <value>The mapped application value.</value>
        int Value
        {
            get;
        }
    }
}
