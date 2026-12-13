using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>
    /// Exercises anchor reuse and detector startup against Unity scene objects.
    /// </summary>
    public sealed class IntegrationTests
    {
        private sealed class SeedDetector : PresenceDetector
        {
            internal int Starts;
            private readonly string _id;

            internal SeedDetector(string id)
            {
                _id = id;
            }

            /// <summary>Counts startup and publishes the configured entity for the integration scenario.</summary>
            protected override void OnStart()
            {
                Starts++;
                Detect(_id, Population);
            }
        }

        private static readonly Kind Population = new Kind("tests.anchor.integration");
        private readonly List<UnityEngine.Object> _objects = new List<UnityEngine.Object>();
        private Realm _realm;

        /// <summary>
        /// Creates an empty default realm for scene integration.
        /// </summary>
        [SetUp]
        public void SetUp()
        {
            Realm.Default.Dispose();
            _realm = Realm.Default;
        }

        /// <summary>
        /// Releases test objects and tracking state.
        /// </summary>
        [TearDown]
        public void TearDown()
        {
            _realm.Dispose();
            foreach (UnityEngine.Object value in _objects)
            {
                if (value != null)
                {
                    UnityEngine.Object.DestroyImmediate(value);
                }
            }

            _objects.Clear();
        }

        /// <summary>
        /// Reusing an anchor returns the existing attachment.
        /// </summary>
        [Test]
        public void GetOrCreateAnchor_ReturnsExistingAnchor()
        {
            SeedDetector first = new SeedDetector("a");
            Anchor anchor = _realm.GetOrCreateAnchor("shared", first);

            Anchor reused = _realm.GetOrCreateAnchor("shared", first, new SeedDetector("b"));

            Assert.That(reused, Is.SameAs(anchor));
        }

        /// <summary>Reusing an anchor preserves its authored parent transform.</summary>
        [Test]
        public void GetOrCreateAnchor_PreservesExistingParent()
        {
            GameObject frame = new GameObject("source frame");
            _objects.Add(frame);
            _realm.GetOrCreateAnchor("shared", frame.transform, new SeedDetector("a"));

            Anchor reused = _realm.GetOrCreateAnchor("shared", frame.transform, new SeedDetector("b"));

            Assert.That(reused.Transform.parent, Is.SameAs(frame.transform));
        }

        /// <summary>Reusing an anchor starts only the newly attached detector.</summary>
        [Test]
        public void GetOrCreateAnchor_StartsOnlyNewDetector()
        {
            SeedDetector first = new SeedDetector("a");
            SeedDetector second = new SeedDetector("b");
            _realm.GetOrCreateAnchor("shared", first);

            _realm.GetOrCreateAnchor("shared", first, second);

            Assert.That(new[] { first.Starts, second.Starts }, Is.EqualTo(new[] { 1, 1 }));
        }

        /// <summary>Publication by another detector adds to the reused anchor's population.</summary>
        [Test]
        public void GetOrCreateAnchor_RetainsExistingDetectorPopulation()
        {
            SeedDetector first = new SeedDetector("a");
            SeedDetector second = new SeedDetector("b");
            _realm.GetOrCreateAnchor("shared", first);

            _realm.GetOrCreateAnchor("shared", first, second);

            Assert.That(_realm.Query().Count, Is.EqualTo(2));
        }
    }
}
