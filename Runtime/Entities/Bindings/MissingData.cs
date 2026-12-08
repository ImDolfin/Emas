namespace Emas
{
    /// <summary>Selects how a binding handles an Unavailable reading.</summary>
    public enum MissingData
    {
        /// <summary>Retain the trait's preceding value without invoking Apply; this is the default.</summary>
        Retain,

        /// <summary>Invoke the binding's explicit channel-clear callback.</summary>
        Clear,

        /// <summary>
        /// Release the root's readers and retain it unavailable until a new detector publication reinitializes it.
        /// </summary>
        Unavailable
    }
}
