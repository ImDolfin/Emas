using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine.SceneManagement;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;
using UnityEngine;

namespace Emas.Tests.Samples
{
    /// <summary>
    /// Prevents the imported test samples from drifting away from the shipped package.
    /// </summary>
    public sealed class SampleAssetsTests
    {
        /// <summary>
        /// Every imported sample file matches the package, including scene and prefab metadata.
        /// </summary>
        /// <param name="sample">The directory name of the sample under the package and imported sample roots.</param>
        [TestCase("Minimal")]
        [TestCase("Example")]
        [TestCase("RelativeWorld")]
        [TestCase("AircraftFormation")]
        public void ImportedSample_MatchesPackage(string sample)
        {
            // Arrange
            PackageInfo package = PackageInfo.FindForAssembly(typeof(Realm).Assembly);
            string source = Path.Combine(package.resolvedPath, "Samples~", sample);
            string imported = Path.Combine(Application.dataPath, "Samples", sample);
            string[] expected = RelativeFiles(source);

            // Act. Normalize Git line endings when comparing files present in both copies.
            string[] actual = Directory.Exists(imported) ? RelativeFiles(imported) : Array.Empty<string>();
            string[] changed = expected.Intersect(actual).Where(relative =>
                File.ReadAllText(Path.Combine(imported, relative)).Replace("\r\n", "\n")
                != File.ReadAllText(Path.Combine(source, relative)).Replace("\r\n", "\n")).ToArray();

            // Assert
            Assert.That(actual, Is.EquivalentTo(expected), "Reimport the updated sample.");
            Assert.That(changed, Is.Empty, sample + " contains changed files. Reimport the updated sample.");
        }

        /// <summary>
        /// Each sample opens with a reusable tracking prefab and persistent blueprint, root and variant view assets.
        /// </summary>
        /// <param name="sample">The directory name of the sample under the package and imported sample roots.</param>
        /// <param name="sceneFile">The scene path relative to the sample directory.</param>
        [TestCase("Minimal", "QuickStart.unity")]
        [TestCase("Example", "Scenes/Example.unity")]
        [TestCase("RelativeWorld", "RelativeWorld.unity")]
        [TestCase("AircraftFormation", "AircraftFormation.unity")]
        public void SampleScene_UsesAuthoredTrackingAssets(string sample, string sceneFile)
        {
            // Arrange
            string directory = "Assets/Samples/" + sample + "/";

            // Act
            Scene scene = EditorSceneManager.OpenScene(directory + sceneFile, OpenSceneMode.Additive);
            try
            {
                // Assert. Check the shared setup first, then check each entity and view asset.
                RealmSetup[] setups = scene.GetRootGameObjects()
                    .SelectMany(root => root.GetComponentsInChildren<RealmSetup>(true)).ToArray();
                Assert.That(setups, Has.Length.EqualTo(1));
                RealmSetup setup = setups[0];
                Assert.That(PrefabUtility.IsPartOfPrefabInstance(setup), Is.True,
                    "The configured tracking setup should be reusable as a prefab.");
                Assert.That(AssetDatabase.GetAssetPath(PrefabUtility.GetCorrespondingObjectFromSource(setup)),
                    Does.StartWith(directory));
                using (var settings = new SerializedObject(setup))
                {
                    AssertPlaybackAndFrame(setup, settings, sample);
                    AssertAnchors(setup, settings);
                    SerializedProperty blueprints = settings.FindProperty("_blueprints");
                    Assert.That(blueprints.arraySize, Is.GreaterThan(0));
                    for (int index = 0; index < blueprints.arraySize; index++)
                    {
                        var blueprint = blueprints.GetArrayElementAtIndex(index)
                            .objectReferenceValue as ManifestationBlueprint;
                        AssertBlueprint(blueprint, directory, sample == "RelativeWorld");
                    }
                }
            }

            finally
            {
                EditorSceneManager.CloseScene(scene, true);
            }
        }

        private static void AssertPlaybackAndFrame(RealmSetup setup, SerializedObject settings, string sample)
        {
            bool geographic = sample == "RelativeWorld";
            bool buffered = geographic || sample == "AircraftFormation";
            Assert.That(settings.FindProperty("_bufferedPlayback").boolValue, Is.EqualTo(buffered));
            ReferenceFrameSetup[] frames = setup.GetComponents<ReferenceFrameSetup>();
            Assert.That(frames.Length, Is.EqualTo(buffered ? 1 : 0));
            if (!buffered)
            {
                return;
            }

            Assert.That(settings.FindProperty("_playbackDelay").floatValue, Is.EqualTo(geographic ? 0.1f : 0.15f));
            Assert.That(frames[0].GetConfigurationError(), Is.Null);
            using (var frame = new SerializedObject(frames[0]))
            {
                Assert.That(frame.FindProperty("_followGhost").boolValue, Is.True);
                Assert.That(frame.FindProperty("_referenceEntityId").stringValue,
                    Is.EqualTo(geographic ? "origin" : "reference"));
                ReferenceSpace space = geographic ? ReferenceSpace.Geographic : ReferenceSpace.Cartesian;
                Assert.That(frame.FindProperty("_referenceSpace").enumValueIndex, Is.EqualTo((int)space));
            }
        }

        private static void AssertAnchors(RealmSetup setup, SerializedObject settings)
        {
            AnchorSetup[] anchors = setup.GetComponentsInChildren<AnchorSetup>(true);
            Assert.That(anchors, Is.Not.Empty);
            Assert.That(settings.FindProperty("_automaticViews").boolValue, Is.True);
            foreach (AnchorSetup anchor in anchors)
            {
                Assert.That(anchor.GetComponents<MonoBehaviour>().Count(component =>
                    component != null && component.enabled && component is PresenceDetectorComponent), Is.EqualTo(1));
                Assert.That(anchor.GetComponents<GhostInitializer>().Count(component => component.enabled), Is.EqualTo(1));
            }
        }

        private static void AssertBlueprint(ManifestationBlueprint blueprint, string directory, bool geographic)
        {
            Assert.That(blueprint, Is.Not.Null);
            Assert.That(AssetDatabase.GetAssetPath(blueprint), Does.StartWith(directory));
            Assert.That(blueprint.Kind.IsValid, Is.True);
            Ghost root = blueprint.GhostPrefab;
            Assert.That(root, Is.TypeOf<Ghost>());
            Assert.That(PrefabUtility.IsPartOfPrefabAsset(root), Is.True);
            Assert.That(AssetDatabase.GetAssetPath(root), Does.StartWith(directory));
            Assert.That(root.GetComponents<Trait>(), Is.Not.Empty);
            if (geographic)
            {
                AssertGeographicMotionDefaults(root);
            }

            using (var settings = new SerializedObject(blueprint))
            {
                SerializedProperty variants = settings.FindProperty("_variants");
                Assert.That(variants.arraySize, Is.GreaterThan(0));
                for (int index = 0; index < variants.arraySize; index++)
                {
                    SerializedProperty variant = variants.GetArrayElementAtIndex(index);
                    Assert.That(variant.FindPropertyRelative("_name").stringValue, Is.Not.Empty);
                    var view = variant.FindPropertyRelative("_prefab").objectReferenceValue as GameObject;
                    Assert.That(view, Is.Not.Null);
                    Assert.That(PrefabUtility.IsPartOfPrefabAsset(view), Is.True);
                    Assert.That(AssetDatabase.GetAssetPath(view), Does.StartWith(directory));
                    Assert.That(view.GetComponentsInChildren<Renderer>(true), Is.Not.Empty);
                }
            }
        }

        private static void AssertGeographicMotionDefaults(Ghost root)
        {
            Extrapolation extrapolation = root.GetRequired<Extrapolation>();
            Smoothing smoothing = root.GetRequired<Smoothing>();
            Assert.That(extrapolation.enabled, Is.True);
            Assert.That(extrapolation.MaximumExtrapolation, Is.EqualTo(0.05f));
            Assert.That(smoothing.enabled, Is.True);
            Assert.That(smoothing.PositionHalfLife, Is.EqualTo(0.08f));
            Assert.That(smoothing.RotationHalfLife, Is.EqualTo(0.04f));
            Assert.That(root.GetRequired<Emas.RelativeWorld.GeoVelocityTrait>().enabled, Is.True);
            Assert.That(root.GetRequired<Emas.RelativeWorld.GeoAngularVelocityTrait>().enabled, Is.True);
        }

        private static string[] RelativeFiles(string directory)
        {
            return Directory.GetFiles(directory, "*", SearchOption.AllDirectories)
                .Select(path => path.Substring(directory.Length + 1)).ToArray();
        }
    }
}
