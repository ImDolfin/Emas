using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using NUnit.Framework.Constraints;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace Emas.Tests.Samples
{
    /// <summary>Protects the imported test samples and the assets shipped with them.</summary>
    public sealed class SampleAssetsTests
    {
        private static readonly string[] Samples = { "Minimal", "Example", "RelativeWorld", "AircraftFormation" };

        /// <summary>Each imported sample contains the same files as the package.</summary>
        /// <param name="sample">The sample directory name.</param>
        [Test]
        public void ImportedSample_MatchesPackageFileList([ValueSource(nameof(Samples))] string sample)
        {
            string source = PackageDirectory(sample);
            string imported = ImportedDirectory(sample);
            string[] expected = RelativeFiles(source);

            string[] actual = Directory.Exists(imported) ? RelativeFiles(imported) : Array.Empty<string>();

            Assert.That(actual, Is.EquivalentTo(expected), "Reimport the updated sample.");
        }

        /// <summary>Each imported sample file has the same contents as the package copy.</summary>
        /// <param name="sample">The sample directory name.</param>
        [Test]
        public void ImportedSample_MatchesPackageFileContents([ValueSource(nameof(Samples))] string sample)
        {
            string source = PackageDirectory(sample);
            string imported = ImportedDirectory(sample);
            string[] actual = Directory.Exists(imported) ? RelativeFiles(imported) : Array.Empty<string>();

            string[] changed = RelativeFiles(source).Intersect(actual).Where(relative =>
                File.ReadAllText(Path.Combine(imported, relative)).Replace("\r\n", "\n")
                != File.ReadAllText(Path.Combine(source, relative)).Replace("\r\n", "\n")).ToArray();

            Assert.That(changed, Is.Empty, sample + " contains changed files. Reimport the updated sample.");
        }

        /// <summary>Reads one authored asset property from an imported sample scene.</summary>
        /// <param name="sample">The sample directory name.</param>
        /// <param name="check">The authored asset property check.</param>
        [TestCaseSource(nameof(AuthoredAssetChecks))]
        public void SampleScene_UsesAuthoredTrackingAssets(string sample, Action<Scene, string> check)
        {
            string directory = "Assets/Samples/" + sample + "/";
            Scene scene = EditorSceneManager.OpenScene(directory + SceneFile(sample), OpenSceneMode.Additive);
            try
            {
                check(scene, directory);
            }
            finally
            {
                EditorSceneManager.CloseScene(scene, true);
            }
        }

        private static IEnumerable<TestCaseData> AuthoredAssetChecks()
        {
            foreach (string sample in Samples)
            {
                string directory = "Assets/Samples/" + sample + "/";
                bool buffered = sample == "RelativeWorld" || sample == "AircraftFormation";
                foreach (TestCaseData test in GeneralAssetChecks(sample, directory, buffered))
                {
                    yield return test;
                }

                if (buffered)
                {
                    foreach (TestCaseData test in MovingOriginChecks(sample))
                    {
                        yield return test;
                    }
                }

                if (sample == "RelativeWorld")
                {
                    foreach (TestCaseData test in RelativeWorldMotionChecks(sample))
                    {
                        yield return test;
                    }
                }
            }
        }

        private static IEnumerable<TestCaseData> GeneralAssetChecks(string sample, string directory, bool buffered)
        {
            yield return AssetCheck(sample, "HasOneRealmSetup", RealmSetups, Has.Length.EqualTo(1));
            yield return SetupCheck(sample, "UsesRealmPrefabInstance",
                setup => PrefabUtility.IsPartOfPrefabInstance(setup),
                Is.True);
            yield return SetupCheck(sample, "UsesSampleRealmPrefab", setup =>
                AssetDatabase.GetAssetPath(PrefabUtility.GetCorrespondingObjectFromSource(setup)), Does.StartWith(directory));
            yield return SetupCheck(sample, "UsesAuthoredPlaybackMode", setup =>
                Property(setup, "_bufferedPlayback").boolValue, Is.EqualTo(buffered));
            yield return SetupCheck(sample, "HasExpectedFrameCount", setup =>
                setup.GetComponents<ReferenceFrameSetup>(), Has.Length.EqualTo(buffered ? 1 : 0));
            yield return SetupCheck(sample, "HasAuthoredAnchors", Anchors, Is.Not.Empty);
            yield return SetupCheck(sample, "UsesAutomaticViews",
                setup => Property(setup, "_automaticViews").boolValue,
                Is.True);
            yield return SetupCheck(sample, "HasOneEnabledDetectorPerAnchor", setup => Anchors(setup).Select(anchor =>
                anchor.GetComponents<MonoBehaviour>().Count(component =>
                    component != null && component.enabled && component is PresenceDetectorComponent)), Is.All.EqualTo(1));
            yield return SetupCheck(sample, "HasOneEnabledInitializerPerAnchor", setup => Anchors(setup).Select(anchor =>
                anchor.GetComponents<GhostInitializer>().Count(component => component.enabled)), Is.All.EqualTo(1));
            yield return SetupCheck(sample, "HasAuthoredBlueprints", Blueprints, Is.Not.Empty);
            yield return SetupCheck(sample, "HasValidBlueprintReferences", Blueprints, Is.All.Not.Null);
            yield return BlueprintCheck(sample, "UsesSampleBlueprints", blueprint => AssetDatabase.GetAssetPath(blueprint),
                Is.All.Matches(Does.StartWith(directory)));
            yield return BlueprintCheck(sample, "HasValidBlueprintKinds", blueprint => blueprint.Kind.IsValid, Is.All.True);
            yield return BlueprintCheck(sample, "UsesPlainGhostPrefabs",
                blueprint => blueprint.GhostPrefab,
                Is.All.TypeOf<Ghost>());
            yield return BlueprintCheck(sample, "UsesPersistentGhostPrefabs", blueprint =>
                PrefabUtility.IsPartOfPrefabAsset(blueprint.GhostPrefab), Is.All.True);
            yield return BlueprintCheck(sample, "UsesSampleGhostPrefabs", blueprint =>
                AssetDatabase.GetAssetPath(blueprint.GhostPrefab), Is.All.Matches(Does.StartWith(directory)));
            yield return BlueprintCheck(sample, "HasTraitsOnGhostPrefabs", blueprint =>
                blueprint.GhostPrefab.GetComponents<Trait>(), Is.All.Not.Empty);
            yield return BlueprintCheck(sample, "HasVariantsPerBlueprint", Variants, Is.All.Not.Empty);
            yield return SetupCheck(sample, "HasNamedVariants", setup => Blueprints(setup).SelectMany(Variants).Select(variant =>
                variant.FindPropertyRelative("_name").stringValue), Is.All.Not.Empty);
            yield return SetupCheck(sample, "HasViewReferences", Views, Is.All.Not.Null);
            yield return SetupCheck(sample, "UsesPersistentViewPrefabs", setup =>
                Views(setup).Select(view => PrefabUtility.IsPartOfPrefabAsset(view)), Is.All.True);
            yield return SetupCheck(sample, "UsesSampleViewPrefabs", setup =>
                Views(setup).Select(view => AssetDatabase.GetAssetPath(view)), Is.All.Matches(Does.StartWith(directory)));
            yield return SetupCheck(sample, "HasRenderersOnViewPrefabs", setup =>
                Views(setup).Select(view => view.GetComponentsInChildren<Renderer>(true)), Is.All.Not.Empty);
        }

        private static IEnumerable<TestCaseData> MovingOriginChecks(string sample)
        {
            bool geographic = sample == "RelativeWorld";
            yield return SetupCheck(sample, "UsesAuthoredBufferDelay", setup =>
                Property(setup, "_playbackDelay").floatValue, Is.EqualTo(geographic ? 0.1f : 0.15f));
            yield return SetupCheck(sample, "HasValidReferenceFrame", setup =>
                setup.GetComponent<ReferenceFrameSetup>().GetConfigurationError(), Is.Null);
            yield return SetupCheck(sample, "FollowsReferenceGhost", setup =>
                FrameProperty(setup, "_followGhost").boolValue, Is.True);
            yield return SetupCheck(sample, "FollowsAuthoredGhost", setup =>
                FrameProperty(setup, "_referenceEntityId").stringValue, Is.EqualTo(geographic ? "origin" : "reference"));
            yield return SetupCheck(sample, "UsesAuthoredReferenceSpace", setup =>
                FrameProperty(setup, "_referenceSpace").enumValueIndex,
                Is.EqualTo((int)(geographic ? ReferenceSpace.Geographic : ReferenceSpace.Cartesian)));
        }

        private static IEnumerable<TestCaseData> RelativeWorldMotionChecks(string sample)
        {
            yield return BlueprintCheck(sample, "EnablesExtrapolation", blueprint =>
                blueprint.GhostPrefab.GetRequired<Extrapolation>().enabled, Is.All.True);
            yield return BlueprintCheck(sample, "LimitsExtrapolation", blueprint =>
                blueprint.GhostPrefab.GetRequired<Extrapolation>().MaximumExtrapolation, Is.All.EqualTo(0.05f));
            yield return BlueprintCheck(sample, "EnablesSmoothing", blueprint =>
                blueprint.GhostPrefab.GetRequired<Smoothing>().enabled, Is.All.True);
            yield return BlueprintCheck(sample, "UsesAuthoredPositionHalfLife", blueprint =>
                blueprint.GhostPrefab.GetRequired<Smoothing>().PositionHalfLife, Is.All.EqualTo(0.08f));
            yield return BlueprintCheck(sample, "UsesAuthoredRotationHalfLife", blueprint =>
                blueprint.GhostPrefab.GetRequired<Smoothing>().RotationHalfLife, Is.All.EqualTo(0.04f));
            yield return BlueprintCheck(sample, "EnablesGeographicVelocity", blueprint =>
                blueprint.GhostPrefab.GetRequired<Emas.RelativeWorld.GeoVelocityTrait>().enabled, Is.All.True);
            yield return BlueprintCheck(sample, "EnablesGeographicAngularVelocity", blueprint =>
                blueprint.GhostPrefab.GetRequired<Emas.RelativeWorld.GeoAngularVelocityTrait>().enabled, Is.All.True);
        }

        private static TestCaseData BlueprintCheck<T>(string sample, string name, Func<ManifestationBlueprint, T> read,
            IResolveConstraint expected)
        {
            return SetupCheck(sample, name, setup => Blueprints(setup).Select(read), expected);
        }

        private static TestCaseData SetupCheck<T>(string sample, string name, Func<RealmSetup, T> read,
            IResolveConstraint expected)
        {
            return AssetCheck(sample, name, scene => read(RealmSetups(scene).Single()), expected);
        }

        private static TestCaseData AssetCheck<T>(string sample, string name, Func<Scene, T> read, IResolveConstraint expected)
        {
            Action<Scene, string> check = (scene, directory) => Assert.That(read(scene), expected, directory);
            return new TestCaseData(sample, check).SetName(sample + "_" + name);
        }

        private static RealmSetup[] RealmSetups(Scene scene)
        {
            return scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<RealmSetup>(true)).ToArray();
        }

        private static AnchorSetup[] Anchors(RealmSetup setup)
        {
            return setup.GetComponentsInChildren<AnchorSetup>(true);
        }

        private static IEnumerable<ManifestationBlueprint> Blueprints(RealmSetup setup)
        {
            return Elements(Property(setup, "_blueprints"))
                .Select(element => element.objectReferenceValue as ManifestationBlueprint);
        }

        private static IEnumerable<SerializedProperty> Variants(ManifestationBlueprint blueprint)
        {
            return Elements(Property(blueprint, "_variants"));
        }

        private static IEnumerable<GameObject> Views(RealmSetup setup)
        {
            return Blueprints(setup).SelectMany(Variants)
                .Select(variant => variant.FindPropertyRelative("_prefab").objectReferenceValue as GameObject);
        }

        private static IEnumerable<SerializedProperty> Elements(SerializedProperty array)
        {
            for (int index = 0; index < array.arraySize; index++)
            {
                yield return array.GetArrayElementAtIndex(index);
            }
        }

        private static SerializedProperty FrameProperty(RealmSetup setup, string name)
        {
            return Property(setup.GetComponent<ReferenceFrameSetup>(), name);
        }

        private static SerializedProperty Property(UnityEngine.Object target, string name)
        {
            return new SerializedObject(target).FindProperty(name);
        }

        private static string SceneFile(string sample)
        {
            switch (sample)
            {
                case "Minimal":
                    return "QuickStart.unity";
                case "Example":
                    return "Scenes/Example.unity";
                default:
                    return sample + ".unity";
            }
        }

        private static string PackageDirectory(string sample)
        {
            PackageInfo package = PackageInfo.FindForAssembly(typeof(Realm).Assembly);
            return Path.Combine(package.resolvedPath, "Samples~", sample);
        }

        private static string ImportedDirectory(string sample)
        {
            return Path.Combine(Application.dataPath, "Samples", sample);
        }

        private static string[] RelativeFiles(string directory)
        {
            return Directory.GetFiles(directory, "*", SearchOption.AllDirectories)
                .Select(path => path.Substring(directory.Length + 1)).ToArray();
        }
    }
}
