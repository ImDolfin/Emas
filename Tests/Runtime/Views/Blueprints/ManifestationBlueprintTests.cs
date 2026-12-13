using System;
using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>
    /// Verifies named appearance selection and atomic blueprint configuration.
    /// </summary>
    public sealed class ManifestationBlueprintTests
    {
        /// <summary>
        /// Exact names select independent appearances, including LOD variants; unknown or unspecified names use the fallback.
        /// </summary>
        /// <param name="variantName">The requested appearance name, or null for an unspecified appearance.</param>
        /// <param name="expectedName">The expected prefab name.</param>
        [TestCase("small_car", "car", TestName = "ResolveViewPrefab_SelectsExactName")]
        [TestCase("small_car_low", "car low", TestName = "ResolveViewPrefab_SelectsNamedLod")]
        [TestCase("SMALL_CAR", "fallback", TestName = "ResolveViewPrefab_UsesFallbackForCaseMismatch")]
        [TestCase(null, "fallback", TestName = "ResolveViewPrefab_UsesFallbackForUnspecifiedVariant")]
        public void ResolveViewPrefab_SelectsConfiguredAppearance(string variantName, string expectedName)
        {
            // Arrange
            ManifestationBlueprint blueprint = ScriptableObject.CreateInstance<ManifestationBlueprint>();
            GameObject full = new GameObject("car");
            GameObject low = new GameObject("car low");
            GameObject fallback = new GameObject("fallback");
            try
            {
                ManifestationVariant car = new ManifestationVariant("small_car", full);
                ManifestationVariant carLow = new ManifestationVariant("small_car_low", low);
                Kind kind = new Kind("cars");
                blueprint.Configure(kind, null, new[] { car, carLow }, fallback);
                Variant variant = variantName == null ? Variant.None : new Variant(variantName);
                GameObject expected = Array.Find(new[] { full, low, fallback }, prefab => prefab.name == expectedName);

                // Act
                GameObject selected = blueprint.ResolveViewPrefab(variant);

                // Assert
                Assert.That(selected, Is.SameAs(expected));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(blueprint);
                UnityEngine.Object.DestroyImmediate(full);
                UnityEngine.Object.DestroyImmediate(low);
                UnityEngine.Object.DestroyImmediate(fallback);
            }
        }

        /// <summary>An unknown appearance resolves to null when no fallback is configured.</summary>
        [Test]
        public void ResolveViewPrefab_ReturnsNullWithoutFallback()
        {
            ManifestationBlueprint blueprint = ScriptableObject.CreateInstance<ManifestationBlueprint>();
            GameObject prefab = new GameObject("car");
            try
            {
                blueprint.Configure(
                    new Kind("cars"), null, new[] { new ManifestationVariant("small_car", prefab) }, null);

                GameObject selected = blueprint.ResolveViewPrefab(new Variant("small_car_low"));

                Assert.That(selected, Is.Null);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(blueprint);
                UnityEngine.Object.DestroyImmediate(prefab);
            }
        }

        /// <summary>
        /// An appearance name cannot be blank.
        /// </summary>
        [Test]
        public void ManifestationVariant_RejectsBlankName()
        {
            // Arrange
            GameObject prefab = new GameObject("view");
            try
            {
                Assert.Throws<ArgumentException>(() => new ManifestationVariant("  ", prefab));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(prefab);
            }
        }

        /// <summary>A named appearance requires a prefab.</summary>
        [Test]
        public void ManifestationVariant_RejectsMissingPrefab()
        {
            Assert.Throws<ArgumentNullException>(() => new ManifestationVariant("car", null));
        }

        /// <summary>Configuration rejects invalid appearance rows.</summary>
        /// <param name="duplicateName">Whether to supply duplicate names instead of an unconfigured row.</param>
        [TestCase(true, TestName = "Configure_RejectsDuplicateNames")]
        [TestCase(false, TestName = "Configure_RejectsUnconfiguredRow")]
        public void Configure_RejectsInvalidRows(bool duplicateName)
        {
            ManifestationBlueprint blueprint = ScriptableObject.CreateInstance<ManifestationBlueprint>();
            GameObject prefab = new GameObject("car");
            try
            {
                ManifestationVariant[] rows = CreateInvalidRows(prefab, duplicateName);

                Assert.Throws<ArgumentException>(() => blueprint.Configure(new Kind("cars"), null, rows, null));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(blueprint);
                UnityEngine.Object.DestroyImmediate(prefab);
            }
        }

        /// <summary>
        /// Duplicate names and unconfigured rows leave the blueprint's previous mapping usable.
        /// </summary>
        /// <param name="duplicateName">Whether to supply duplicate names instead of an unconfigured row.</param>
        [TestCase(true, TestName = "Configure_PreservesMappingAfterDuplicateNames")]
        [TestCase(false, TestName = "Configure_PreservesMappingAfterUnconfiguredRow")]
        public void Configure_InvalidRowsPreservePreviousMapping(bool duplicateName)
        {
            // Arrange
            ManifestationBlueprint blueprint = ScriptableObject.CreateInstance<ManifestationBlueprint>();
            GameObject original = new GameObject("original");
            GameObject replacement = new GameObject("replacement");
            try
            {
                ManifestationVariant first = new ManifestationVariant("car", original);
                ManifestationVariant[] rows = CreateInvalidRows(replacement, duplicateName);
                Kind kind = new Kind("cars");
                blueprint.Configure(kind, null, new[] { first }, null);

                // Act
                try
                {
                    blueprint.Configure(kind, null, rows, null);
                }
                catch (ArgumentException)
                {
                    // Inspect the previously configured mapping after rejection.
                }

                GameObject retained = blueprint.ResolveViewPrefab(first.Variant);

                // Assert
                Assert.That(retained, Is.SameAs(original));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(blueprint);
                UnityEngine.Object.DestroyImmediate(original);
                UnityEngine.Object.DestroyImmediate(replacement);
            }
        }

        /// <summary>
        /// Mutating a caller-owned row collection does not silently reconfigure a blueprint.
        /// </summary>
        [Test]
        public void Configure_CopiesRows()
        {
            // Arrange
            ManifestationBlueprint blueprint = ScriptableObject.CreateInstance<ManifestationBlueprint>();
            GameObject original = new GameObject("original");
            GameObject replacement = new GameObject("replacement");
            try
            {
                ManifestationVariant[] rows = { new ManifestationVariant("car", original) };
                blueprint.Configure(new Kind("cars"), null, rows, null);

                // Act. The caller still owns the array. The blueprint must keep a separate copy of its rows.
                rows[0] = new ManifestationVariant("car", replacement);

                // Assert
                Assert.That(blueprint.ResolveViewPrefab(new Variant("car")), Is.SameAs(original));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(blueprint);
                UnityEngine.Object.DestroyImmediate(original);
                UnityEngine.Object.DestroyImmediate(replacement);
            }
        }

        private static ManifestationVariant[] CreateInvalidRows(GameObject prefab, bool duplicateName)
        {
            if (duplicateName)
            {
                ManifestationVariant row = new ManifestationVariant("car", prefab);
                return new[] { row, row };
            }

            return new[] { default(ManifestationVariant) };
        }
    }
}
