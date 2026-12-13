using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>
    /// Verifies appearance identifiers survive Unity serialization used by assets.
    /// </summary>
    public sealed class VariantTests
    {
        /// <summary>Unity serialization retains the exact appearance identifier.</summary>
        [Test]
        public void Serialization_RoundTrips()
        {
            // Arrange
            Variant value = new Variant("cars.truck");

            // Act
            Variant copy = JsonUtility.FromJson<Variant>(JsonUtility.ToJson(value));

            // Assert
            Assert.That(copy, Is.EqualTo(value));
        }

        /// <summary>An omitted appearance identifier deserializes as None.</summary>
        [Test]
        public void Serialization_OmittedIdentifierBecomesNone()
        {
            // Arrange
            const string emptyJson = "{}";

            // Act
            Variant missing = JsonUtility.FromJson<Variant>(emptyJson);

            // Assert
            Assert.That(missing, Is.EqualTo(Variant.None));
        }
    }
}
