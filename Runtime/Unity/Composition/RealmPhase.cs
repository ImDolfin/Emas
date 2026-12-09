namespace Emas
{
    /// <summary>Identifies a composition boundary in a Realm update.</summary>
    internal enum RealmPhase
    {
        /// <summary>Roots are known, before readers publish values for this pass.</summary>
        BeforeData,

        /// <summary>One entity finished its trait and Ghost updates and can publish its spatial input.</summary>
        EntityReady,

        /// <summary>All entity input was published, before availability and activation.</summary>
        DataReady,

        /// <summary>Roots and requested views were activated, before query notification.</summary>
        ActivationComplete,

        /// <summary>A view was explicitly requested outside normal finalization.</summary>
        ViewRequested,

        /// <summary>The owning Realm is releasing its composition resources.</summary>
        Disposed
    }
}
