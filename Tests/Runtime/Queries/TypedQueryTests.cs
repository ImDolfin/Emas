using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Tests
{
    /// <summary>Verifies typed query results through live root contracts and copied enumeration membership.</summary>
    public sealed class TypedQueryTests
    {
        private interface IPosition
        {
            /// <summary>Gets the current test position.</summary>
            /// <value>The live component's position value.</value>
            int Position
            {
                get;
            }
        }

        private sealed class PositionPart : MonoBehaviour, IPosition
        {
            /// <summary>Gets or sets the live position exposed to the consumer.</summary>
            /// <value>The current test value.</value>
            public int Position
            {
                get;
                set;
            }
        }

        private sealed class OtherPositionPart : MonoBehaviour, IPosition
        {
            /// <summary>Gets the competing root contract value.</summary>
            /// <value>Zero for this ambiguity probe.</value>
            public int Position => 0;
        }

        private sealed class Probe : PresenceDetector
        {
            /// <summary>Publishes a root in the test Kind.</summary>
            /// <param name="id">The stable entity identifier.</param>
            /// <returns>The current root for that identifier.</returns>
            internal Ghost Publish(string id)
            {
                return GetOrCreate<Ghost>(id, TestKind);
            }

            /// <summary>Removes the selected tracked identity.</summary>
            /// <param name="id">The entity identifier to remove.</param>
            internal void RemoveId(string id)
            {
                Disappear(TestKind, id);
            }
        }

        private static readonly Kind TestKind = new Kind("tests.typed-query");
        private Realm _realm;
        private Probe _source;

        /// <summary>Creates one isolated source population.</summary>
        [SetUp]
        public void SetUp()
        {
            _realm = new Realm();
            _source = new Probe();
            _realm.GetOrCreateAnchor("typed", _source);
        }

        /// <summary>Releases roots and scene components after each consumer scenario.</summary>
        [TearDown]
        public void TearDown()
        {
            _realm.Dispose();
        }

        /// <summary>
        /// Typed enumeration includes disabled root providers and excludes prepared roots and child providers.
        /// </summary>
        [Test]
        public void Resolve_SelectsAvailableRootProviders()
        {
            // Arrange
            Ghost root = _source.Publish("selected");
            PositionPart position = root.gameObject.AddComponent<PositionPart>();
            position.enabled = false;
            Ghost childOnly = _source.Publish("child-only");
            GameObject child = new GameObject("visual child");
            child.transform.SetParent(childOnly.transform, false);
            child.AddComponent<PositionPart>();
            Ghost prepared = _realm.Prepare<Ghost>("typed", TestKind, "prepared");
            prepared.gameObject.AddComponent<PositionPart>();
            _realm.Update();

            Query query = _realm.Query().OfKind(TestKind).InAnchor("typed");
            IEnumerable<(IGhost Ghost, IPosition Part)> resolved = query.Resolve<IPosition>();

            // Act
            (IGhost Ghost, IPosition Part)[] matches = resolved.ToArray();

            // Assert
            Assert.That(matches, Is.EqualTo(new[] { ((IGhost)root, (IPosition)position) }));
        }

        /// <summary>A root with competing providers does not match a typed query.</summary>
        [Test]
        public void Resolve_ExcludesAmbiguousProviders()
        {
            Ghost root = _source.Publish("selected");
            root.gameObject.AddComponent<PositionPart>();
            root.gameObject.AddComponent<OtherPositionPart>();
            _realm.Update();
            IEnumerable<(IGhost Ghost, IPosition Part)> resolved = _realm.Query().Resolve<IPosition>();
            LogAssert.Expect(LogType.Error, new Regex("multiple root providers.*IPosition"));

            int matches = resolved.Count();

            Assert.That(matches, Is.Zero);
        }

        /// <summary>A typed query includes a root once removal of a competing provider makes it unique.</summary>
        [Test]
        public void Resolve_RecoversWhenProviderBecomesUnique()
        {
            Ghost root = _source.Publish("selected");
            PositionPart position = root.gameObject.AddComponent<PositionPart>();
            OtherPositionPart duplicate = root.gameObject.AddComponent<OtherPositionPart>();
            _realm.Update();
            IEnumerable<(IGhost Ghost, IPosition Part)> resolved = _realm.Query().Resolve<IPosition>();
            LogAssert.Expect(LogType.Error, new Regex("multiple root providers.*IPosition"));
            resolved.ToArray();

            Object.DestroyImmediate(duplicate);
            (IGhost Ghost, IPosition Part)[] matches = resolved.ToArray();

            Assert.That(matches, Is.EqualTo(new[] { ((IGhost)root, (IPosition)position) }));
        }

        /// <summary>A live typed query drops a root after its provider is destroyed.</summary>
        [Test]
        public void Resolve_ExcludesRootWithoutProvider()
        {
            Ghost root = _source.Publish("selected");
            PositionPart position = root.gameObject.AddComponent<PositionPart>();
            _realm.Update();
            IEnumerable<(IGhost Ghost, IPosition Part)> resolved = _realm.Query().Resolve<IPosition>();
            resolved.ToArray();

            Object.DestroyImmediate(position);
            int matches = resolved.Count();

            Assert.That(matches, Is.Zero);
        }

        /// <summary>A live typed query resolves an added replacement provider.</summary>
        [Test]
        public void Resolve_UsesReplacementProvider()
        {
            Ghost root = _source.Publish("selected");
            PositionPart position = root.gameObject.AddComponent<PositionPart>();
            _realm.Update();
            IEnumerable<(IGhost Ghost, IPosition Part)> resolved = _realm.Query().Resolve<IPosition>();
            resolved.ToArray();
            Object.DestroyImmediate(position);

            PositionPart replacement = root.gameObject.AddComponent<PositionPart>();
            (IGhost Ghost, IPosition Part)[] matches = resolved.ToArray();

            Assert.That(matches, Is.EqualTo(new[] { ((IGhost)root, (IPosition)replacement) }));
        }

        /// <summary>A live typed query excludes an entity immediately after removal.</summary>
        [Test]
        public void Resolve_ExcludesRemovedGhost()
        {
            Ghost root = _source.Publish("selected");
            root.gameObject.AddComponent<PositionPart>();
            _realm.Update();
            IEnumerable<(IGhost Ghost, IPosition Part)> resolved = _realm.Query().Resolve<IPosition>();
            resolved.ToArray();

            _source.RemoveId("selected");
            int matches = resolved.Count();

            Assert.That(matches, Is.Zero);
        }

        /// <summary>Requesting an enumerator copies typed membership immediately.</summary>
        [Test]
        public void Resolve_CapturesEnumerationMembership()
        {
            // Arrange
            Ghost first = _source.Publish("first");
            PositionPart firstPosition = first.gameObject.AddComponent<PositionPart>();
            _realm.Update();
            IEnumerable<(IGhost Ghost, IPosition Part)> resolved = _realm.Query().OfKind(TestKind).Resolve<IPosition>();

            // Act
            using (IEnumerator<(IGhost Ghost, IPosition Part)> captured = resolved.GetEnumerator())
            {
                // Add a competing provider after capturing the enumerator to check which component it returns.
                first.gameObject.AddComponent<OtherPositionPart>();
                Ghost second = _source.Publish("second");
                second.gameObject.AddComponent<PositionPart>();
                _realm.Update();

                var matches = new List<(IGhost Ghost, IPosition Part)>();
                while (captured.MoveNext())
                {
                    matches.Add(captured.Current);
                }

                // Assert
                Assert.That(matches, Is.EqualTo(new[] { ((IGhost)first, (IPosition)firstPosition) }));
            }
        }

        /// <summary>A captured typed enumerator returns the provider with its current component data.</summary>
        [Test]
        public void Resolve_CapturedProviderKeepsLiveComponentData()
        {
            Ghost first = _source.Publish("first");
            PositionPart position = first.gameObject.AddComponent<PositionPart>();
            position.Position = 1;
            _realm.Update();
            IEnumerable<(IGhost Ghost, IPosition Part)> resolved = _realm.Query().Resolve<IPosition>();

            using (IEnumerator<(IGhost Ghost, IPosition Part)> captured = resolved.GetEnumerator())
            {
                position.Position = 42;
                int? value = captured.MoveNext() ? captured.Current.Part.Position : (int?)null;

                Assert.That(value, Is.EqualTo(42));
            }
        }
    }
}
