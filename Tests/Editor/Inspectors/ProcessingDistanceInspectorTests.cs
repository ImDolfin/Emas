using System.Collections;
using NUnit.Framework;
using UnityEditor;
using UnityEngine.TestTools;

namespace Emas.Editor.Tests
{
    /// <summary>Verifies the processing radius authored on a Realm setup.</summary>
    public sealed class ProcessingDistanceInspectorTests : InspectorTestFixture
    {
        /// <summary>A serialized radius edit applies to the running Realm.</summary>
        [UnityTest]
        public IEnumerator SerializedProcessingDistance_LiveEditApplies()
        {
            // Arrange
            yield return new EnterPlayMode();
            RealmSetup setup = StartRealmWithProcessingDistance();

            // Act
            SetProcessingDistance(setup, 125);
            yield return null;

            // Assert
            Assert.That(SpatialSetup.For(setup.Realm).ProcessingDistance, Is.EqualTo(125));
        }

        /// <summary>An unchanged authored radius allows a direct runtime override to persist.</summary>
        [UnityTest]
        public IEnumerator SerializedProcessingDistance_UnchangedAuthoringPreservesRuntimeOverride()
        {
            // Arrange
            yield return new EnterPlayMode();
            RealmSetup setup = StartRealmWithProcessingDistance();
            SetProcessingDistance(setup, 125);
            yield return null;

            // Act
            SpatialSetup.For(setup.Realm).ProcessingDistance = 90;
            yield return null;

            // Assert
            Assert.That(SpatialSetup.For(setup.Realm).ProcessingDistance, Is.EqualTo(90));
        }

        /// <summary>Undo restores the running Realm's previous authored radius.</summary>
        [UnityTest]
        public IEnumerator SerializedProcessingDistance_UndoRestoresPreviousRadius()
        {
            // Arrange
            yield return new EnterPlayMode();
            RealmSetup setup = StartRealmWithProcessingDistance();
            yield return null;
            try
            {
                EditProcessingDistanceWithUndo(setup);
                yield return null;

                // Act
                Undo.PerformUndo();
                yield return null;

                // Assert
                Assert.That(SpatialSetup.For(setup.Realm).ProcessingDistance, Is.EqualTo(250));
            }
            finally
            {
                Undo.ClearUndo(setup);
            }
        }

        /// <summary>Redo reapplies the edited radius to the running Realm.</summary>
        [UnityTest]
        public IEnumerator SerializedProcessingDistance_RedoReappliesEditedRadius()
        {
            // Arrange
            yield return new EnterPlayMode();
            RealmSetup setup = StartRealmWithProcessingDistance();
            yield return null;
            try
            {
                EditProcessingDistanceWithUndo(setup);
                yield return null;
                Undo.PerformUndo();
                yield return null;

                // Act
                Undo.PerformRedo();
                yield return null;

                // Assert
                Assert.That(SpatialSetup.For(setup.Realm).ProcessingDistance, Is.EqualTo(125));
            }
            finally
            {
                Undo.ClearUndo(setup);
            }
        }

        /// <summary>Turning off the authored processing limit clears the live radius.</summary>
        [UnityTest]
        public IEnumerator SerializedProcessingDistance_DisablingLimitClearsRadius()
        {
            // Arrange
            yield return new EnterPlayMode();
            RealmSetup setup = StartRealmWithProcessingDistance();

            // Act
            SetProcessingDistance(setup, null);
            yield return null;

            // Assert
            Assert.That(SpatialSetup.For(setup.Realm).ProcessingDistance, Is.Null);
        }

        /// <summary>A restarted Realm uses the edited authored radius.</summary>
        [UnityTest]
        public IEnumerator SerializedProcessingDistance_RestartUsesEditedRadius()
        {
            // Arrange
            yield return new EnterPlayMode();
            RealmSetup setup = StartRealmWithProcessingDistance();
            SetProcessingDistance(setup, 125);

            // Act
            setup.StopRealm();
            setup.StartRealm();

            // Assert
            Assert.That(SpatialSetup.For(setup.Realm).ProcessingDistance, Is.EqualTo(125));
        }

        /// <summary>Invalid serialized processing radii are rejected at startup.</summary>
        /// <param name="invalid">The invalid authored radius.</param>
        [TestCase(0d)]
        [TestCase(double.NaN)]
        [TestCase(double.PositiveInfinity)]
        public void SerializedProcessingDistance_InvalidRadiusRejectsStartup(double invalid)
        {
            // Arrange
            RealmSetup setup = CreateRealmWithInvalidRadius(invalid);

            // Act
            TestDelegate start = setup.StartRealm;

            // Assert
            Assert.That(start,
                Throws.InvalidOperationException.With.Message.Contains("pose processing distance must be positive and finite"));
        }

        /// <summary>A rejected radius leaves the Realm unpublished.</summary>
        [Test]
        public void SerializedProcessingDistance_InvalidRadiusLeavesRealmUnpublished()
        {
            // Arrange
            RealmSetup setup = CreateRealmWithInvalidRadius(0);

            // Act
            try
            {
                setup.StartRealm();
            }
            catch (System.InvalidOperationException)
            {
                // Inspect the Realm left behind by the rejected startup.
            }

            // Assert
            Assert.That(setup.Realm, Is.Null);
        }

        private RealmSetup CreateRealmWithInvalidRadius(double invalid)
        {
            RealmSetup setup = CreateRealm();
            CreateAnchor(setup, "limited processing");
            SetProcessingDistance(setup, invalid);
            setup.gameObject.SetActive(true);
            return setup;
        }

        private RealmSetup StartRealmWithProcessingDistance()
        {
            RealmSetup setup = CreateRealm();
            SetProcessingDistance(setup, 250);
            setup.gameObject.SetActive(true);
            setup.StartRealm();
            return setup;
        }

        private static void EditProcessingDistanceWithUndo(RealmSetup setup)
        {
            Undo.IncrementCurrentGroup();
            Undo.RegisterCompleteObjectUndo(setup, "Edit processing distance");
            SetProcessingDistance(setup, 125);
        }

        private static void SetProcessingDistance(RealmSetup setup, double? distance)
        {
            using (SerializedObject serialized = new SerializedObject(setup))
            {
                serialized.FindProperty("_limitPoseProcessing").boolValue = distance.HasValue;
                if (distance.HasValue)
                {
                    serialized.FindProperty("_poseProcessingDistance").doubleValue = distance.Value;
                }

                serialized.ApplyModifiedPropertiesWithoutUndo();
            }
        }
    }
}
