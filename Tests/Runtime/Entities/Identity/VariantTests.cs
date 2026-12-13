using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>
    /// Verifies appearance identifiers survive Unity serialization used by assets.
    /// </summary>
    public sealed class VariantTests
    {
        /// <summary>
        /// Unity serialization must retain exact appearance identifiers and represent an omitted value as None.
        /// </summary>
        [Test]
        public void Serialization_RoundTrips()
        {
            // Arrange. Use a named variant and an empty serialized record.
            Variant value = new Variant("cars.truck");
            string emptyJson = "{}";

            // Act
            Variant copy = JsonUtility.FromJson<Variant>(JsonUtility.ToJson(value));
            Variant missing = JsonUtility.FromJson<Variant>(emptyJson);

            // Assert
            Assert.That(copy, Is.EqualTo(value));
            Assert.That(missing, Is.EqualTo(Variant.None));
        }

    }
}
