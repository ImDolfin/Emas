using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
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
        private static readonly string[] SourceReplacementPreservesConsumerContractsChecks =
        {
            "PopulationCount",
            "StatusAvailableCount",
            "SmallCarCount",
            "SmallCarIdentity",
            "SmallCarVariant",
            "CarRootsReused",
            "PositionTraitsBound",
            "SteeringTraitsBound",
            "RootPositionsPresented",
            "ViewsCreated",
            "ViewsBindToRoots",
            "ViewSteeringPresented"
        };

        private static readonly string[] QueryConsumerResubscribesOnEnableChecks =
        {
            "DisableClearsAvailableCount",
            "DisableClearsSmallCarCount",
            "DisableClearsMatch",
            "ReenableRestoresAvailableCount",
            "ReenableRestoresMatch"
        };

        private static readonly string[] RestartRestoresDefaultSourceChecks =
        {
            "ReplacementUsesSecondSdk",
            "RestartRestoresFirstSdk",
            "RestartRepublishesCars"
        };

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
        /// <param name="check">The observed result to verify.</param>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator Example_SourceReplacementPreservesConsumerContracts(
            [ValueSource(nameof(SourceReplacementPreservesConsumerContractsChecks))] string check)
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
            switch (check)
            {
                case "PopulationCount":
                    Assert.That(cars.Count, Is.EqualTo(3));
                    break;
                case "StatusAvailableCount":
                    Assert.That(status.AvailableCarCount, Is.EqualTo(roots.Count));
                    break;
                case "SmallCarCount":
                    Assert.That(status.SmallCarCount, Is.EqualTo(1));
                    break;
                case "SmallCarIdentity":
                    Assert.That(status.FirstSmallCar, Is.SameAs(smallCar).And.Not.Null);
                    break;
                case "SmallCarVariant":
                    Assert.That(status.FirstSmallCar.Variant, Is.EqualTo(Emas.Sample.CarVariants.SmallCar));
                    break;
                case "CarRootsReused":
                    Assert.That(cars.Select(ghost => roots.TryGetValue(ghost.Key, out IGhost old)
                        && ReferenceEquals(old, ghost)),
                        Is.All.True);
                    break;
                case "PositionTraitsBound":
                    Assert.That(cars.Select(ghost => ghost.TryGet(out Emas.Sample.I3DPosition _)), Is.All.True);
                    break;
                case "SteeringTraitsBound":
                    Assert.That(cars.Select(ghost => ghost.TryGet(out Emas.Sample.IArticulate _)), Is.All.True);
                    break;
                case "RootPositionsPresented":
                    Assert.That(cars.Select(HasPresentedCarPosition), Is.All.True);
                    break;
                case "ViewsCreated":
                    Assert.That(cars.Cast<Ghost>().Select(root => root.GetComponentInChildren<View>()), Is.All.Not.Null);
                    break;
                case "ViewsBindToRoots":
                    Assert.That(cars.Cast<Ghost>().Select(root =>
                         ReferenceEquals(root.GetComponentInChildren<View>()?.Ghost, root)),
                        Is.All.True);
                    break;
                case "ViewSteeringPresented":
                    Assert.That(cars.Select(CarSteeringError), Is.All.LessThan(0.01f));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
            }
        }

        /// <summary>The sample's query consumer releases its matches when disabled and restores them on re-enable.</summary>
        /// <param name="check">The observed result to verify.</param>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator Example_QueryConsumerResubscribesOnEnable(
            [ValueSource(nameof(QueryConsumerResubscribesOnEnableChecks))] string check)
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

            switch (check)
            {
                case "DisableClearsAvailableCount":
                    Assert.That(disabledCount, Is.Zero);
                    yield break;
                case "DisableClearsSmallCarCount":
                    Assert.That(disabledSmallCount, Is.Zero);
                    yield break;
                case "DisableClearsMatch":
                    Assert.That(disabledMatch, Is.Null);
                    yield break;
            }
            status.enabled = true;
            yield return null;

            // Assert
            switch (check)
            {
                case "ReenableRestoresAvailableCount":
                    Assert.That(status.AvailableCarCount, Is.EqualTo(initialCount).And.Positive);
                    break;
                case "ReenableRestoresMatch":
                    Assert.That(status.FirstSmallCar, Is.SameAs(initialMatch).And.Not.Null);
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
            }
        }

        /// <summary>Restart replaces the example's active SDK source and restores the default SDK.</summary>
        /// <param name="check">The observed result to verify.</param>
        /// <returns>An iterator that advances the scenario through Unity frames.</returns>
        [UnityTest]
        public IEnumerator Example_RestartRestoresDefaultSource(
            [ValueSource(nameof(RestartRestoresDefaultSourceChecks))] string check)
        {
            // Arrange
            yield return Load("Assets/Samples/Example/Scenes/Example.unity");
            Emas.Sample.CarSource source = Find<Emas.Sample.CarSource>();
            RealmSetup setup = Find<RealmSetup>();
            source.ReplaceCarSource();
            yield return null;
            bool usedSecondSdk = source.IsUsingSecondSdk;

            if (check == "ReplacementUsesSecondSdk")
            {
                Assert.That(usedSecondSdk, Is.True);
                yield break;
            }

            // Act
            setup.gameObject.SetActive(false);
            setup.gameObject.SetActive(true);
            yield return null;
            yield return null;

            // Assert
            switch (check)
            {
                case "RestartRestoresFirstSdk":
                    Assert.That(source.IsUsingSecondSdk, Is.False);
                    break;
                case "RestartRepublishesCars":
                    Assert.That(setup.Realm.Query().InAnchor("cars").Count, Is.Positive);
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
            }
        }

        private static bool HasPresentedCarPosition(IGhost ghost)
        {
            return ghost.TryGet(out Emas.Sample.I3DPosition position)
                && ((Ghost)ghost).transform.localPosition.Equals(position.Position);
        }

        private static float CarSteeringError(IGhost ghost)
        {
            View view = ((Ghost)ghost).GetComponentInChildren<View>();
            if (view == null || !ghost.TryGet(out Emas.Sample.IArticulate articulation))
            {
                return float.PositiveInfinity;
            }

            return Quaternion.Angle(view.transform.localRotation, Quaternion.Euler(0, articulation.Steering * 12f, 0));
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
