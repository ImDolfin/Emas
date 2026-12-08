using System.Collections.Generic;

namespace Emas
{
    // State for one root. Availability, visibility and requests for a view can change separately.
    internal sealed class Record
    {
        internal readonly Key Key;
        internal readonly Ghost Ghost;
        /// <summary>
        /// Freezes this root's construction contract and effective initializer for its whole tracked lifetime.
        /// </summary>
        internal readonly KindDefinition Definition;
        // Keep the owned container available when only its Ghost component is destroyed.
        internal readonly UnityEngine.GameObject RootObject;
        internal IdentityMap IdentityMap;
        internal Presence Presence;
        /// <summary>Owns typed reader caches for the current initializer generation.</summary>
        internal BindingScope Bindings;
        internal PresenceDetector Owner;
        /// <summary>Keeps independently replaceable visual settings for this root's Kind.</summary>
        internal AppearanceSnapshot Appearances;
        internal View View;
        internal UnityEngine.GameObject ViewPrefab;
        internal bool SpatialVisible = true;
        internal bool ViewRequested;
        internal bool PresenceInitialized;
        internal long? InitializingOwnership;
        internal bool ClearingBindings;
        /// <summary>Defers the loss hook until all readers have been released.</summary>
        internal bool UnavailableHookPending;
        /// <summary>Defers terminal cleanup while a lifecycle callback or reader cleanup is running.</summary>
        internal bool RemovalPending;
        /// <summary>Counts nested lifecycle callbacks that must finish before terminal cleanup.</summary>
        internal int LifecycleCallbackDepth;
        internal bool IsMissing;
        internal double MissingUntil;
        internal bool PendingActivation;
        internal bool ViewDirty;
        internal bool RefreshingView;
        internal long ViewVersion;
        // Owner changes stop old trait work. Source versions reject reports queued before a restart.
        internal long OwnershipVersion;
        internal long RegistrationGeneration;
        // Keep old roots until the next cleanup update and the queued startup work have both finished.
        internal long HandoverUpdate;
        internal long HandoverDispatchSequence;
        internal double LastPublishedAt;
        private Spatial _spatial;

        internal Spatial Spatial
        {
            get
            {
                // Keep a live component, but retry missing or destroyed components so
                // inactive roots and runtime replacements do not need lifecycle hooks.
                if (_spatial == null && Ghost != null)
                {
                    _spatial = Ghost.GetComponent<Spatial>();
                }

                return _spatial;
            }
        }

        /// <summary>Captures one root lifetime independently of future Kind re-registration.</summary>
        /// <param name="ghost">The registered entity root.</param>
        /// <param name="owner">The publishing detector, or null for preparation.</param>
        /// <param name="definition">The immutable construction and effective binding plan.</param>
        /// <param name="appearances">The current optional appearance snapshot.</param>
        internal Record(Ghost ghost, PresenceDetector owner, KindDefinition definition, AppearanceSnapshot appearances)
        {
            Key = ghost.Key;
            Ghost = ghost;
            Definition = definition;
            RootObject = ghost.gameObject;
            Owner = owner;
            Appearances = appearances;
            RegistrationGeneration = owner == null ? 0 : owner.RegistrationGeneration;
        }
    }
}
