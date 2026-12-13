using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Creates an isolated realm and supplies tracked roots for realm contract tests.</summary>
    public abstract class RealmTestFixture
    {
        /// <summary>Marks a root that matches typed queries.</summary>
        protected interface ITestPart
        {
        }

        /// <summary>Marks a component that can be added to a tracked root.</summary>
        protected interface IExtraPart
        {
        }

        /// <summary>Represents a tracked root with the test query contract.</summary>
        protected sealed class TestGhost : Ghost, ITestPart
        {
        }

        /// <summary>Supplies the optional component contract on a tracked root.</summary>
        protected sealed class ExtraPart : MonoBehaviour, IExtraPart
        {
        }

        /// <summary>Publishes tracked roots through the supported detector API.</summary>
        protected sealed class TestSource : PresenceDetector
        {
            /// <summary>Gets the kind published by this detector.</summary>
            internal Kind Kind
            {
                get;
                private set;
            }

            /// <summary>Creates a detector for one kind.</summary>
            /// <param name="kind">The kind to publish.</param>
            internal TestSource(Kind kind)
            {
                Kind = kind;
            }

            /// <summary>Publishes or reuses a tracked root.</summary>
            /// <param name="entityId">The source identity.</param>
            /// <param name="variant">The appearance variant.</param>
            /// <returns>The tracked root.</returns>
            internal TestGhost Publish(string entityId, Variant variant)
            {
                return GetOrCreate<TestGhost>(entityId, Kind, variant);
            }

            /// <summary>Publishes or reuses a tracked root with a display name.</summary>
            /// <param name="entityId">The source identity.</param>
            /// <param name="name">The queryable display name.</param>
            /// <param name="variant">The appearance variant, or null to retain the current variant.</param>
            /// <returns>The tracked root.</returns>
            internal TestGhost PublishNamed(string entityId, string name, Variant? variant)
            {
                return GetOrCreate<TestGhost>(entityId, Kind, variant, name);
            }
        }

        /// <summary>Gets the isolated realm for the test.</summary>
        protected Realm Realm { get; private set; }

        /// <summary>
        /// Creates an isolated realm.
        /// </summary>
        [SetUp]
        public void SetUp()
        {
            Realm = new Realm();
        }

        /// <summary>
        /// Releases tracked scene objects.
        /// </summary>
        [TearDown]
        public void TearDown()
        {
            Realm.Dispose();
        }
    }
}
