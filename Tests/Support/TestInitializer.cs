namespace Emas.Testing
{
    /// <summary>Supplies data or binds traits on test Ghosts of a registered Kind.</summary>
    /// <typeparam name="TGhost">The Ghost component type expected by the initializer.</typeparam>
    public abstract class TestInitializer<TGhost> where TGhost : Ghost
    {
        /// <summary>Registers this initializer for roots subsequently created for the given Kind.</summary>
        /// <param name="realm">The test Realm being configured.</param>
        /// <param name="kind">The Kind that uses this initializer.</param>
        internal void Register(Realm realm, Kind kind)
        {
            realm.RegisterPresenceInitializer<TGhost>(kind, Initialize);
        }

        /// <summary>Supplies data or binds readers before the Ghost becomes available.</summary>
        /// <param name="presence">The reported Presence with its source and metadata assigned.</param>
        /// <param name="ghost">The retained Ghost to initialize.</param>
        /// <remarks>Runs on Unity's main thread. Rediscovery or a source change may call it again for the same Ghost.</remarks>
        protected abstract void Initialize(Presence presence, TGhost ghost);
    }
}
