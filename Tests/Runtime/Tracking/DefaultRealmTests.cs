using System.Collections;
using NUnit.Framework;
using UnityEngine.TestTools;

namespace Emas.Tests
{
    /// <summary>
    /// Verifies the shared realm entry point and its Unity update integration.
    /// </summary>
    public sealed class DefaultRealmTests
    {
        private sealed class CountingSource : PresenceDetector
        {
            internal int Updates;

            /// <summary>Counts the automatic updates delivered by the default Realm.</summary>
            protected override void OnUpdate()
            {
                Updates++;
            }
        }

        /// <summary>
        /// A disposed shared realm is replaced on next access and accepts active detectors.
        /// </summary>
        [Test]
        public void Default_RecreatesDisposedRealm()
        {
            // Arrange
            Realm previous = Realm.Default;

            // Act
            previous.Dispose();
            Realm current = Realm.Default;

            // Assert
            Assert.That(current, Is.Not.SameAs(previous));
            CountingSource source = new CountingSource();

            // Act
            using (Anchor anchor = current.GetOrCreateAnchor("tests.default.recreated", source))
            {
                // Assert
                Assert.That(source.IsAttached && source.IsActive, Is.True);

                // Act
                current.Update();

                // Assert
                Assert.That(source.Updates, Is.EqualTo(1));
            }
        }

        /// <summary>
        /// Unity advances a source without a manual realm update.
        /// </summary>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator Default_UpdatesAutomatically()
        {
            // Arrange
            Realm realm = Realm.Default;
            CountingSource source = new CountingSource();
            Anchor anchor = realm.GetOrCreateAnchor("tests.default", source);
            try
            {
                // Act. Let Unity run the updates. Do not call Realm.Update from the test.
                yield return null;
                yield return null;

                // Assert
                Assert.That(source.Updates, Is.GreaterThan(0));
                Assert.That(Realm.Default, Is.SameAs(realm));
            }
            finally
            {
                anchor.Dispose();
            }
        }
    }
}
