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
        /// The minimal prefab starts without application orchestration and recreates its visible population after reactivation.
        /// </summary>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator MinimalPrefab_AutomaticallyStartsAndRestarts()
        {
            // Arrange
            yield return Load("Assets/Samples/Minimal/QuickStart.unity");
            RealmSetup setup = Find<RealmSetup>();
            AnchorSetup anchor = Find<AnchorSetup>();
            Realm originalRealm = setup.Realm;

            // Assert. Verify the initial automatic start and view.
            AssertView(originalRealm, "quick-start");

            // Act and assert. Disable the setup and release its tracking.
            setup.gameObject.SetActive(false);
            Assert.That(anchor.Anchor, Is.Null);
            Assert.That(originalRealm.Query().Count, Is.Zero);

            // Act and assert. Re-enable the setup and check its replacement Realm.
            setup.gameObject.SetActive(true);
            yield return null;
            yield return null;
            Assert.That(setup.Realm, Is.Not.SameAs(originalRealm));
            AssertView(setup.Realm, "quick-start");
        }

        /// <summary>
        /// Switching the example's SDK source preserves identities and root contracts; its query consumer filters small cars and
        /// releases/rebinds observations when disabled or restarted.
        /// </summary>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator Example_SourceReplacementPreservesConsumerContracts()
        {
            // Arrange
            yield return Load("Assets/Samples/Example/Scenes/Example.unity");
            Emas.Sample.CarSource source = Find<Emas.Sample.CarSource>();
            Emas.Sample.SampleStatus status = Find<Emas.Sample.SampleStatus>();
            Realm realm = Find<RealmSetup>().Realm;
            Query cars = realm.Query().InAnchor("cars").OfKind(Emas.Sample.SampleKinds.Car);
            Dictionary<Key, IGhost> roots = new Dictionary<Key, IGhost>();
            // Save the IDs and roots so the test can tell whether handover reused or recreated them.
            foreach (IGhost ghost in cars)
            {
                roots.Add(ghost.Key, ghost);
                AssertCarView(ghost);
            }

            Assert.That(roots.Count, Is.EqualTo(3));
            Assert.That(status.AvailableCarCount, Is.EqualTo(3));
            Assert.That(status.SmallCarCount, Is.EqualTo(1));
            IGhost smallCar = status.FirstSmallCar;
            Assert.That(smallCar, Is.Not.Null);
            Assert.That(smallCar.Variant, Is.EqualTo(Emas.Sample.CarVariants.SmallCar));
            AssertCarView(smallCar);
            Assert.That(realm.Anchors.Count, Is.EqualTo(1));

            // Act. Replace the source and allow the scene to update.
            source.ReplaceCarSource();
            yield return null;
            yield return null;

            // Assert
            Assert.That(cars.Count, Is.EqualTo(roots.Count));
            Assert.That(status.AvailableCarCount, Is.EqualTo(roots.Count));
            Assert.That(status.SmallCarCount, Is.EqualTo(1));
            Assert.That(status.FirstSmallCar, Is.SameAs(smallCar));
            foreach (IGhost ghost in cars)
            {
                Assert.That(ghost, Is.SameAs(roots[ghost.Key]));
                AssertCarView(ghost);
            }

            // Act and assert. Disable the query consumer and verify that it clears its matches.
            RealmSetup setup = Find<RealmSetup>();
            status.enabled = false;
            Assert.That(status.AvailableCarCount, Is.Zero);
            Assert.That(status.SmallCarCount, Is.Zero);
            Assert.That(status.FirstSmallCar, Is.Null);

            // Act and assert. Re-enable the query consumer and restore its matches.
            status.enabled = true;
            yield return null;
            Assert.That(status.AvailableCarCount, Is.EqualTo(roots.Count));

            // Act and assert. Stop the Realm and clear its population.
            setup.gameObject.SetActive(false);
            Assert.That(realm.Query().Count, Is.Zero);
            Assert.That(status.AvailableCarCount, Is.Zero);

            // Act and assert. Restart and restore the original SDK source.
            setup.gameObject.SetActive(true);
            yield return null;
            yield return null;
            Assert.That(setup.Realm, Is.Not.SameAs(realm));
            Assert.That(source.IsUsingSecondSdk, Is.False);
            Assert.That(setup.Realm.Query().InAnchor("cars").Count, Is.EqualTo(roots.Count));
            Assert.That(status.AvailableCarCount, Is.EqualTo(roots.Count));
            Assert.That(status.SmallCarCount, Is.EqualTo(1));
            Assert.That(status.FirstSmallCar, Is.Not.SameAs(smallCar));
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
            Assert.That(_scene.IsValid(), Is.True, path);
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

            Assert.Fail("Missing sample component: " + typeof(T).Name);
            return null;
        }

        private static Ghost AssertView(Realm realm, string anchor)
        {
            Assert.That(realm, Is.Not.Null);
            Ghost ghost = (Ghost)realm.Query().InAnchor(anchor).Single();
            Assert.That(ghost.GetComponentInChildren<View>(), Is.Not.Null);
            return ghost;
        }
    }
}
