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
        [Test]
        public void ResolveViewPrefab_UsesExactNameAndFallback()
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
                Variant differentCase = new Variant("SMALL_CAR");
                blueprint.Configure(kind, null, new[] { car, carLow }, fallback);

                // Act
                GameObject exact = blueprint.ResolveViewPrefab(car.Variant);
                GameObject lod = blueprint.ResolveViewPrefab(carLow.Variant);
                GameObject caseMismatch = blueprint.ResolveViewPrefab(differentCase);
                GameObject unspecified = blueprint.ResolveViewPrefab(Variant.None);

                // Remove the fallback and the LOD row to check how the missing variant resolves.
                blueprint.Configure(kind, null, new[] { car }, null);
                GameObject withoutFallback = blueprint.ResolveViewPrefab(carLow.Variant);

                // Assert
                Assert.That(exact, Is.SameAs(full));
                Assert.That(lod, Is.SameAs(low));
                Assert.That(caseMismatch, Is.SameAs(fallback));
                Assert.That(unspecified, Is.SameAs(fallback));
                Assert.That(withoutFallback, Is.Null);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(blueprint);
                UnityEngine.Object.DestroyImmediate(full);
                UnityEngine.Object.DestroyImmediate(low);
                UnityEngine.Object.DestroyImmediate(fallback);
            }
        }

        /// <summary>
        /// Invalid names and missing prefabs are rejected when constructing a named appearance in code.
        /// </summary>
        [Test]
        public void ManifestationVariant_RequiresNameAndPrefab()
        {
            // Arrange
            GameObject prefab = new GameObject("view");
            try
            {
                // Act
                Exception invalidName = Assert.Catch(() => new ManifestationVariant("  ", prefab));
                Exception missingPrefab = Assert.Catch(() => new ManifestationVariant("car", null));

                // Assert
                Assert.That(invalidName, Is.TypeOf<ArgumentException>());
                Assert.That(missingPrefab, Is.TypeOf<ArgumentNullException>());
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(prefab);
            }
        }

        /// <summary>
        /// Duplicate names and unconfigured rows leave the blueprint's previous mapping usable.
        /// </summary>
        [Test]
        public void Configure_RejectsInvalidRowsAtomically()
        {
            // Arrange
            ManifestationBlueprint blueprint = ScriptableObject.CreateInstance<ManifestationBlueprint>();
            GameObject original = new GameObject("original");
            GameObject replacement = new GameObject("replacement");
            try
            {
                ManifestationVariant first = new ManifestationVariant("car", original);
                ManifestationVariant duplicate = new ManifestationVariant("car", replacement);
                ManifestationVariant[] duplicateRows = { first, duplicate };
                ManifestationVariant[] unconfiguredRows = { default(ManifestationVariant) };
                Kind kind = new Kind("cars");
                blueprint.Configure(kind, null, new[] { first }, null);

                // Act
                Exception duplicateError = Assert.Catch(() => blueprint.Configure(kind, null, duplicateRows, null));
                Exception unconfiguredError = Assert.Catch(() => blueprint.Configure(kind, null, unconfiguredRows, null));
                GameObject retained = blueprint.ResolveViewPrefab(first.Variant);

                // Assert
                Assert.That(duplicateError, Is.TypeOf<ArgumentException>());
                Assert.That(unconfiguredError, Is.TypeOf<ArgumentException>());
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
    }
}
