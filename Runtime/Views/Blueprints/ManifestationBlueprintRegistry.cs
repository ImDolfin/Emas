using System;
using System.Collections.Generic;

namespace Emas
{
    /// <summary>Tracks snapshots by kind and removes old keys when an asset is re-registered under another kind.</summary>
    internal sealed class ManifestationBlueprintRegistry
    {
        private readonly Dictionary<string, AppearanceSnapshot> _byKind =
            new Dictionary<string, AppearanceSnapshot>(StringComparer.Ordinal);

        /// <summary>Publishes captured views and releases prior Kind mappings owned by the same asset.</summary>
        /// <param name="snapshot">The validated appearance snapshot.</param>
        /// <returns>The old Kinds released by an asset retarget, or null when none changed.</returns>
        internal List<Kind> Register(AppearanceSnapshot snapshot)
        {
            // Find old registrations of this asset before publishing the replacement appearance snapshot.
            ManifestationBlueprint blueprint = snapshot.Asset;
            string kindId = snapshot.Kind.Id;
            List<Kind> staleKinds = null;
            foreach (KeyValuePair<string, AppearanceSnapshot> entry in _byKind)
            {
                if (!ReferenceEquals(entry.Value.Asset, blueprint) || string.Equals(entry.Key, kindId, StringComparison.Ordinal))
                {
                    continue;
                }

                if (staleKinds == null)
                {
                    staleKinds = new List<Kind>();
                }

                staleKinds.Add(new Kind(entry.Key));
            }

            // Remove old registrations after the search. The Realm will refresh views for each affected Kind.
            if (staleKinds != null)
            {
                for (int index = 0; index < staleKinds.Count; index++)
                {
                    _byKind.Remove(staleKinds[index].Id);
                }
            }

            _byKind[kindId] = snapshot;
            return staleKinds;
        }

        /// <summary>Resolves the current captured views while their authoring asset remains alive.</summary>
        /// <param name="kindId">The case-sensitive Kind identifier.</param>
        /// <param name="blueprint">The current appearance snapshot, or null when unavailable.</param>
        /// <returns>True when a live asset supplies this Kind's captured appearances.</returns>
        internal bool TryGet(string kindId, out AppearanceSnapshot blueprint)
        {
            if (!_byKind.TryGetValue(kindId, out blueprint) || blueprint.Asset == null)
            {
                blueprint = null;
                return false;
            }

            return true;
        }

        /// <summary>Releases every appearance registration owned by this realm.</summary>
        internal void Clear()
        {
            _byKind.Clear();
        }
    }
}
