using UnityEngine;

namespace Emas
{
    /// <summary>Keeps one registration's named views separate from root construction and source binding.</summary>
    internal sealed class AppearanceSnapshot
    {
        /// <summary>References the application-owned authoring asset.</summary>
        internal readonly ManifestationBlueprint Asset;

        /// <summary>Identifies the Kind whose visual requests use these settings.</summary>
        internal readonly Kind Kind;

        private readonly ManifestationVariant[] _views;
        private readonly GameObject _fallbackViewPrefab;

        /// <summary>Gets whether any named or fallback view is configured.</summary>
        /// <value>True when a named view or fallback was captured.</value>
        internal bool HasManifestationPrefab
        {
            get
            {
                return _views.Length > 0 || _fallbackViewPrefab != null;
            }
        }

        /// <summary>Captures appearance rows without capturing a root prefab or binding callback.</summary>
        /// <param name="asset">The application-owned authoring asset.</param>
        /// <param name="kind">The configured Kind.</param>
        /// <param name="views">The named appearance rows copied by this constructor.</param>
        /// <param name="fallbackViewPrefab">The optional fallback prefab.</param>
        internal AppearanceSnapshot(ManifestationBlueprint asset, Kind kind, ManifestationVariant[] views,
            GameObject fallbackViewPrefab)
        {
            Asset = asset;
            Kind = kind;
            _views = (ManifestationVariant[])views.Clone();
            _fallbackViewPrefab = fallbackViewPrefab;
        }

        /// <summary>Resolves an exact named appearance or its optional fallback.</summary>
        /// <param name="variant">The source-selected appearance.</param>
        /// <returns>The selected prefab, or null when this appearance has no view.</returns>
        internal GameObject ResolveViewPrefab(Variant variant)
        {
            return ManifestationBlueprint.ResolveViewPrefab(_views, _fallbackViewPrefab, variant);
        }
    }
}
