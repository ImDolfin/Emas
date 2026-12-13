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
        /// Typed enumeration observes unique disabled root contracts, replacement, ambiguity and availability without changing
        /// its query.
        /// </summary>
        [Test]
        public void Resolve_ReevaluatesLiveRootContractsAndAvailability()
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

            // Act
            Query query = _realm.Query().OfKind(TestKind).InAnchor("typed");
            IEnumerable<(IGhost Ghost, IPosition Part)> resolved = query.Resolve<IPosition>();

            // Root-only resolution includes disabled components while excluding prepared roots and child contracts.
            (IGhost Ghost, IPosition Part) match = resolved.Single();

            // Assert
            Assert.That(match.Ghost, Is.SameAs(root));
            Assert.That(match.Part, Is.SameAs(position));
            Assert.That(query.Count, Is.EqualTo(2));
            Assert.That(query.With<IPosition>().Single(), Is.SameAs(root));

            // Act
            OtherPositionPart duplicate = root.gameObject.AddComponent<OtherPositionPart>();
            LogAssert.Expect(LogType.Error, new Regex("multiple root providers.*IPosition"));

            // Act and assert
            Assert.That(resolved.Count(), Is.Zero);

            // Act
            Object.DestroyImmediate(duplicate);

            // Act and assert
            Assert.That(resolved.Single().Part, Is.SameAs(position));

            // Act
            Object.DestroyImmediate(position);

            // Act and assert
            Assert.That(resolved.Count(), Is.Zero);

            // Act
            PositionPart replacement = root.gameObject.AddComponent<PositionPart>();

            // Act and assert
            Assert.That(resolved.Single().Part, Is.SameAs(replacement));

            // Act
            _source.RemoveId("selected");

            // Act and assert
            Assert.That(resolved.Count(), Is.Zero);
            Assert.That(query.Count, Is.EqualTo(1));

            // Act
            _realm.Dispose();

            // Act and assert
            Assert.That(resolved.Count(), Is.Zero);
        }

        /// <summary>Requesting an enumerator copies typed membership immediately while component data stays live.</summary>
        [Test]
        public void Resolve_CapturesEnumerationMembershipWithLiveComponentData()
        {
            // Arrange
            Ghost first = _source.Publish("first");
            PositionPart firstPosition = first.gameObject.AddComponent<PositionPart>();
            firstPosition.Position = 1;
            _realm.Update();
            IEnumerable<(IGhost Ghost, IPosition Part)> resolved = _realm.Query().OfKind(TestKind).Resolve<IPosition>();

            // Act
            using (IEnumerator<(IGhost Ghost, IPosition Part)> captured = resolved.GetEnumerator())
            {
                // Act. Later ambiguity must not replace the component reference already captured for this enumeration.
                OtherPositionPart duplicate = first.gameObject.AddComponent<OtherPositionPart>();
                firstPosition.Position = 42;
                Ghost second = _source.Publish("second");
                second.gameObject.AddComponent<PositionPart>();
                _realm.Update();

                // Act and assert
                Assert.That(captured.MoveNext(), Is.True);
                Assert.That(captured.Current.Ghost, Is.SameAs(first));
                Assert.That(captured.Current.Part, Is.SameAs(firstPosition));
                Assert.That(captured.Current.Part.Position, Is.EqualTo(42));
                Assert.That(captured.MoveNext(), Is.False);

                // Act
                Object.DestroyImmediate(duplicate);

                // Act and assert
                Assert.That(resolved.Select(match => match.Ghost), Is.EquivalentTo(new IGhost[] { first, second }));
            }
        }
    }
}
