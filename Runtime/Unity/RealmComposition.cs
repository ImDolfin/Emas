namespace Emas
{
    /// <summary>Wires locally owned tracking adapters to independent runtime features.</summary>
    internal static class RealmComposition
    {
        /// <summary>Connects the default feature adapters for a newly constructed Realm.</summary>
        /// <param name="realm">The tracking owner.</param>
        /// <param name="timeSource">The shared clock provider.</param>
        internal static void Connect(Realm realm, ITimeSource timeSource)
        {
            SpatialSetup.Connect(realm, timeSource);
        }
    }
}
