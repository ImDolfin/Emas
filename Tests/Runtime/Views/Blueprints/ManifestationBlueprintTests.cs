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
                Variant lowVariant = new Variant(carLow.Name);
                Variant differentCase = new Variant("SMALL_CAR");
                Variant unknown = new Variant("unknown");
                blueprint.Configure(kind, null, new[] { car, carLow }, fallback);

                // Act and assert. Names match exactly. Other variants use the fallback.
                Assert.That(blueprint.ResolveViewPrefab(car.Variant), Is.SameAs(car.Prefab));
                Assert.That(blueprint.ResolveViewPrefab(lowVariant), Is.SameAs(low));
                Assert.That(blueprint.ResolveViewPrefab(differentCase), Is.SameAs(fallback));
                Assert.That(blueprint.ResolveViewPrefab(unknown), Is.SameAs(fallback));
                Assert.That(blueprint.ResolveViewPrefab(Variant.None), Is.SameAs(fallback));

                // Act. Without a fallback, a missing Variant must return no view.
                blueprint.Configure(kind, null, new[] { car }, null);

                // Act and assert
                Assert.That(blueprint.ResolveViewPrefab(carLow.Variant), Is.Null);
                Assert.That(blueprint.ResolveViewPrefab(Variant.None), Is.Null);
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
            string[] invalidNames = { null, "", "  " };
            try
            {
                // Act and assert
                foreach (string name in invalidNames)
                {
                    Assert.Throws<ArgumentException>(() => new ManifestationVariant(name, prefab));
                }

                Assert.Throws<ArgumentNullException>(() => new ManifestationVariant("car", null));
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

                // Act and assert. Both invalid changes must leave the old settings working.
                Assert.That(Assert.Throws<ArgumentException>(() => blueprint.Configure(kind, null,
                    duplicateRows, null)).Message, Does.Contain("duplicate").And.Contain("index 0"));
                Assert.That(Assert.Throws<ArgumentException>(() => blueprint.Configure(kind, null,
                    unconfiguredRows, null)).Message, Does.Contain("name"));

                // Assert
                Assert.That(blueprint.ResolveViewPrefab(first.Variant), Is.SameAs(original));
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

                // Act and assert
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
