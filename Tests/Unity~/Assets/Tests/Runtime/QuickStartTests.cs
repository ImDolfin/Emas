using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Emas.Tests.Samples
{
    /// <summary>
    /// Exercises the public behavior demonstrated by the shipped quick-start scenes in Editor and player runs.
    /// </summary>
    public sealed class QuickStartTests
    {
        private Scene _scene;
        private float _timeScale;

        /// <summary>
        /// Keeps sample positions stable while verifying startup and source replacement.
        /// </summary>
        [SetUp]
        public void SetUp()
        {
            _timeScale = Time.timeScale;
            Time.timeScale = 0f;
            Realm.Default.Dispose();
        }

        /// <summary>
        /// Unloads the sample and releases its owned scene objects after each scenario.
        /// </summary>
        /// <returns>An iterator that waits for Unity to finish releasing the scenario assets.</returns>
        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (_scene.IsValid() && _scene.isLoaded)
            {
                yield return SceneManager.UnloadSceneAsync(_scene);
            }

            Realm.Default.Dispose();
            Time.timeScale = _timeScale;
        }

        /// <summary>
        /// The shipped minimal prefab starts without application orchestration and creates its view.
        /// </summary>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator MinimalPrefab_LoadCreatesView()
        {
            // Arrange
            const string path = "Assets/Samples/Minimal/QuickStart.unity";

            // Act
            yield return Load(path);
            Realm realm = Find<RealmSetup>().Realm;
            Ghost ghost = (Ghost)realm.Query().InAnchor("quick-start").Single();

            // Assert
            Assert.That(ghost.GetComponentInChildren<View>(), Is.Not.Null);
        }

        /// <summary>
        /// Switching the example's SDK source preserves the rendered cars and the filtered query result.
        /// </summary>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator Example_SourceReplacementPreservesConsumerContracts()
        {
            // Arrange
            yield return Load("Assets/Samples/Example/Scenes/Example.unity");
            Emas.Sample.CarSource source = Find<Emas.Sample.CarSource>();
            Emas.Sample.SampleStatus status = Find<Emas.Sample.SampleStatus>();
            Query cars = Find<RealmSetup>().Realm.Query().InAnchor("cars").OfKind(Emas.Sample.SampleKinds.Car);
            Dictionary<Key, IGhost> roots = new Dictionary<Key, IGhost>();
            // Save the IDs and roots so the test can tell whether handover reused or recreated them.
            foreach (IGhost ghost in cars)
            {
                roots.Add(ghost.Key, ghost);
            }

            IGhost smallCar = status.FirstSmallCar;

            // Act. Replace the source and allow the scene to update.
            source.ReplaceCarSource();
            yield return null;
            yield return null;

            // Assert
            Assert.That(cars.Count, Is.EqualTo(3));
            Assert.That(status.AvailableCarCount, Is.EqualTo(roots.Count));
            Assert.That(status.SmallCarCount, Is.EqualTo(1));
            Assert.That(status.FirstSmallCar, Is.SameAs(smallCar).And.Not.Null);
            Assert.That(status.FirstSmallCar.Variant, Is.EqualTo(Emas.Sample.CarVariants.SmallCar));
            foreach (IGhost ghost in cars)
            {
                Assert.That(ghost, Is.SameAs(roots[ghost.Key]));
                AssertCarView(ghost);
            }
        }

        /// <summary>The sample's query consumer releases its matches when disabled and restores them on re-enable.</summary>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator Example_QueryConsumerResubscribesOnEnable()
        {
            // Arrange
            yield return Load("Assets/Samples/Example/Scenes/Example.unity");
            Emas.Sample.SampleStatus status = Find<Emas.Sample.SampleStatus>();
            int initialCount = status.AvailableCarCount;
            IGhost initialMatch = status.FirstSmallCar;

            // Act
            status.enabled = false;
            int disabledCount = status.AvailableCarCount;
            int disabledSmallCount = status.SmallCarCount;
            IGhost disabledMatch = status.FirstSmallCar;
            status.enabled = true;
            yield return null;

            // Assert
            Assert.That(disabledCount, Is.Zero);
            Assert.That(disabledSmallCount, Is.Zero);
            Assert.That(disabledMatch, Is.Null);
            Assert.That(status.AvailableCarCount, Is.EqualTo(initialCount).And.Positive);
            Assert.That(status.FirstSmallCar, Is.SameAs(initialMatch).And.Not.Null);
        }

        /// <summary>Restart replaces the example's active SDK source and restores the default SDK.</summary>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator Example_RestartRestoresDefaultSource()
        {
            // Arrange
            yield return Load("Assets/Samples/Example/Scenes/Example.unity");
            Emas.Sample.CarSource source = Find<Emas.Sample.CarSource>();
            RealmSetup setup = Find<RealmSetup>();
            source.ReplaceCarSource();
            yield return null;
            bool usedSecondSdk = source.IsUsingSecondSdk;

            // Act
            setup.gameObject.SetActive(false);
            setup.gameObject.SetActive(true);
            yield return null;
            yield return null;

            // Assert
            Assert.That(usedSecondSdk, Is.True);
            Assert.That(source.IsUsingSecondSdk, Is.False);
            Assert.That(setup.Realm.Query().InAnchor("cars").Count, Is.Positive);
        }

        private static void AssertCarView(IGhost ghost)
        {
            // Check that roots provide position and articulation data with either SDK.
            Emas.Sample.I3DPosition position;
            Emas.Sample.IArticulate articulation;
            Assert.That(ghost.TryGet(out position), Is.True);
            Assert.That(ghost.TryGet(out articulation), Is.True);
            Ghost root = (Ghost)ghost;
            Assert.That(root.transform.localPosition, Is.EqualTo(position.Position));
            View view = root.GetComponentInChildren<View>();
            Assert.That(view, Is.Not.Null);
            Assert.That(view.Ghost, Is.SameAs(ghost));
            Assert.That(Quaternion.Angle(view.transform.localRotation,
                Quaternion.Euler(0f, articulation.Steering * 12f, 0f)), Is.LessThan(0.01f));
        }

        private IEnumerator Load(string path)
        {
            yield return SceneManager.LoadSceneAsync(path, LoadSceneMode.Additive);
            _scene = SceneManager.GetSceneByPath(path);
            if (!_scene.IsValid())
            {
                throw new InvalidOperationException("The sample scene did not load: " + path);
            }
            yield return null;
            yield return null;
        }

        private T Find<T>() where T : Component
        {
            foreach (GameObject root in _scene.GetRootGameObjects())
            {
                T component = root.GetComponentInChildren<T>();
                if (component != null)
                {
                    return component;
                }
            }

            throw new InvalidOperationException("Missing sample component: " + typeof(T).Name);
        }
    }
}
