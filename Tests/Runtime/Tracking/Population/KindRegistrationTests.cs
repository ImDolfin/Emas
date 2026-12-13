using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Protects validated Kind setup, frozen root binding plans and independently replaceable appearances.</summary>
    public sealed class KindRegistrationTests
    {
        private sealed class OtherValue : MonoBehaviour, IRegistrationValue
        {
            /// <summary>Gets the alternative contract value used to verify ambiguous authoring.</summary>
            /// <value>Always two.</value>
            public int Value
            {
                get
                {
                    return 2;
                }
            }
        }

        [RequireComponent(typeof(RegistrationValueTrait))]
        private sealed class OriginalGhost : Ghost
        {
        }

        [RequireComponent(typeof(RegistrationValueTrait))]
        private sealed class ReplacementGhost : Ghost
        {
        }

        [RequireComponent(typeof(RegistrationValueTrait))]
        private sealed class DeclaredGhost : Ghost
        {
            /// <summary>Counts actual Unity construction rather than metadata-only validation.</summary>
            internal static int AwakeCount;

            private void Awake()
            {
                AwakeCount++;
            }
        }

        private sealed class Detector : PresenceDetector
        {
            /// <summary>Runs optional publication logic when this attachment starts.</summary>
            internal Action Starting;

            /// <summary>Reports a Kind identity through the supported detector extension point.</summary>
            /// <param name="id">The stable entity ID.</param>
            /// <param name="source">The optional replacement source object.</param>
            /// <returns>The stable handle for the reported identity.</returns>
            internal Presence Arrive(string id, object source = null)
            {
                return Detect(id, TestKind, source: source);
            }

            /// <summary>Reports loss while preserving the configured grace behavior.</summary>
            /// <param name="id">The identity to lose.</param>
            internal void Lose(string id)
            {
                Disappear(TestKind, id);
            }

            /// <inheritdoc />
            protected override void OnStart()
            {
                Starting?.Invoke();
            }
        }

        private sealed class SceneConfiguration : MonoBehaviour, IRealmConfigurator
        {
            /// <summary>Supplies the application-owned Kind authoring used by this setup.</summary>
            internal ManifestationBlueprint Blueprint;

            /// <summary>Counts fallback initialization when no Anchor override is selected.</summary>
            internal int GlobalInitializations;

            /// <summary>Registers the Kind before any scene detector starts.</summary>
            /// <param name="realm">The realm being configured.</param>
            public void ConfigureRealm(Realm realm)
            {
                realm.RegisterKind<Ghost>(Blueprint, (presence, root) => GlobalInitializations++);
            }
        }

        private sealed class SceneSource : PresenceDetectorComponent
        {
            /// <summary>Counts source starts after authoring validation has succeeded.</summary>
            internal int Starts;

            /// <summary>Retains the source's currently detected handle.</summary>
            internal Presence Current;

            /// <inheritdoc />
            protected override void OnStart()
            {
                Starts++;
                Current = Detect("one", TestKind);
            }
        }

        private sealed class SceneMapping : GhostInitializer
        {
            /// <inheritdoc />
            protected override IEnumerable<Type> GetRequiredContracts(Kind kind)
            {
                return kind == TestKind ? new[] { typeof(IRegistrationValue) } : Array.Empty<Type>();
            }

            /// <inheritdoc />
            protected override void Initialize(Presence presence, Ghost ghost)
            {
                ghost.Trait<RegistrationValueTrait>().Bind(() => 42);
            }
        }

        private static readonly Kind TestKind = new Kind("tests.kind.registration");
        private readonly List<UnityEngine.Object> _assets = new List<UnityEngine.Object>();
        private Realm _realm;

        /// <summary>Creates an isolated runtime scope for each registration scenario.</summary>
        [SetUp]
        public void SetUp()
        {
            DeclaredGhost.AwakeCount = 0;
            _realm = new Realm();
        }

        /// <summary>Releases runtime roots before destroying their application-owned authoring assets.</summary>
        [TearDown]
        public void TearDown()
        {
            _realm.Dispose();
            foreach (UnityEngine.Object asset in _assets)
            {
                if (asset != null)
                {
                    UnityEngine.Object.DestroyImmediate(asset);
                }
            }
            _assets.Clear();
        }

        /// <summary>A disabled provider on the root satisfies registration validation.</summary>
        [Test]
        public void RegisterKind_AcceptsDisabledRootProvider()
        {
            RegisterOriginal(out _);
            Detector detector = AttachDetector();

            Presence current = detector.Arrive("one");
            _realm.Update();

            Assert.That(current.Root.GetRequired<IRegistrationValue>().Value, Is.EqualTo(3));
        }

        /// <summary>Registration requires one matching provider on the root itself.</summary>
        /// <param name="competingProviders">Whether the root has competing providers instead of only a child provider.</param>
        /// <param name="expectedCount">The count reported in the diagnostic.</param>
        [TestCase(false, 0, TestName = "RegisterKind_RejectsChildOnlyProvider")]
        [TestCase(true, 2, TestName = "RegisterKind_RejectsCompetingRootProviders")]
        public void RegisterKind_RequiresUniqueRootProvider(bool competingProviders, int expectedCount)
        {
            ManifestationBlueprint blueprint = CreateInvalidComposition(competingProviders);
            string contract = System.Text.RegularExpressions.Regex.Escape(typeof(IRegistrationValue).FullName);
            TestDelegate register = () => _realm.RegisterKind<Ghost>(blueprint, null, typeof(IRegistrationValue));

            Assert.That(register, Throws.ArgumentException.With.Message.Matches(
                $"(?s)^(?=.*{contract})(?=.*{expectedCount} matching)"));
        }

        /// <summary>The declared ghost type must match the configured root.</summary>
        [Test]
        public void RegisterKind_RejectsMismatchedGhostType()
        {
            ManifestationBlueprint blueprint = Blueprint(Root<OriginalGhost>("original"), null);
            TestDelegate register = () => _realm.RegisterKind<ReplacementGhost>(blueprint);

            Assert.That(register, Throws.ArgumentException.With.Message.Contains(typeof(ReplacementGhost).FullName));
        }

        /// <summary>A required root contract must be a supported component type or interface.</summary>
        [Test]
        public void RegisterKind_RejectsUnsupportedRootContract()
        {
            ManifestationBlueprint blueprint = Blueprint(Root<OriginalGhost>("original"), null);

            Assert.Throws<ArgumentException>(() => _realm.RegisterKind<OriginalGhost>(blueprint, null, typeof(string)));
        }

        /// <summary>Invalid replacement registration preserves the previous root definition.</summary>
        [Test]
        public void RegisterKind_RejectedReplacementPreservesRoot()
        {
            RegisterOriginal(out _);
            RejectReplacementRegistration();
            Detector detector = AttachDetector();

            Presence current = detector.Arrive("one");

            Assert.That(current.Root, Is.TypeOf<OriginalGhost>());
        }

        /// <summary>Invalid replacement registration preserves the previous appearance.</summary>
        [Test]
        public void RegisterKind_RejectedReplacementPreservesAppearance()
        {
            RegisterOriginal(out GameObject originalView);
            RejectReplacementRegistration();
            Detector detector = AttachDetector();
            Presence current = detector.Arrive("one");
            _realm.Update();

            View shown = _realm.Manifest(current.Root);

            Assert.That(shown.gameObject.name, Is.EqualTo(originalView.name));
        }

        /// <summary>A registered appearance changes for an already manifested root.</summary>
        [Test]
        public void ReRegistration_RefreshesExistingAppearance()
        {
            ManifestationBlueprint blueprint = RegisterOriginal(out _);
            Detector detector = AttachDetector();
            Presence retained = detector.Arrive("retained");
            _realm.Update();
            _realm.Manifest(retained);

            RegisterReplacement(blueprint);
            _realm.Update();

            Assert.That(retained.Root.GetComponentInChildren<View>()?.gameObject.name, Is.EqualTo("second view"));
        }

        /// <summary>Roots created after re-registration use the replacement root definition.</summary>
        [Test]
        public void ReRegistration_UsesReplacementRootForFuturePresence()
        {
            ManifestationBlueprint blueprint = RegisterOriginal(out _);
            Detector detector = AttachDetector();
            RegisterReplacement(blueprint);

            Presence newer = detector.Arrive("new");

            Assert.That(newer.Root, Is.TypeOf<ReplacementGhost>());
        }

        /// <summary>Roots created after re-registration use the replacement binding plan.</summary>
        [Test]
        public void ReRegistration_UsesReplacementBindingForFuturePresence()
        {
            ManifestationBlueprint blueprint = RegisterOriginal(out _);
            Detector detector = AttachDetector();
            RegisterReplacement(blueprint);

            Presence newer = detector.Arrive("new");
            _realm.Update();

            Assert.That(newer.Root.GetRequired<IRegistrationValue>().Value, Is.EqualTo(9));
        }

        /// <summary>Claiming a root prepared before re-registration retains its identity.</summary>
        [Test]
        public void ReRegistration_RetainsPreparedRoot()
        {
            ManifestationBlueprint blueprint = RegisterOriginal(out _);
            Detector detector = AttachDetector();
            OriginalGhost prepared = _realm.Prepare<OriginalGhost>("sdk", TestKind, "prepared");
            RegisterReplacement(blueprint);

            Presence claimed = detector.Arrive("prepared");

            Assert.That(claimed.Root, Is.SameAs(prepared));
        }

        /// <summary>Claiming a root prepared before re-registration retains its binding plan.</summary>
        [Test]
        public void ReRegistration_RetainsPreparedRootBinding()
        {
            ManifestationBlueprint blueprint = RegisterOriginal(out _);
            Detector detector = AttachDetector();
            OriginalGhost prepared = _realm.Prepare<OriginalGhost>("sdk", TestKind, "prepared");
            RegisterReplacement(blueprint);

            detector.Arrive("prepared");
            _realm.Update();

            Assert.That(prepared.GetRequired<IRegistrationValue>().Value, Is.EqualTo(3));
        }

        /// <summary>Rediscovery retains the old root after Kind re-registration.</summary>
        [Test]
        public void ReRegistration_RediscoveryRetainsExistingRoot()
        {
            ManifestationBlueprint blueprint = RegisterOriginal(out _);
            Detector detector = AttachDetector();
            Presence retained = detector.Arrive("retained");
            Ghost original = retained.Root;
            _realm.Update();
            RegisterReplacement(blueprint);

            detector.Lose("retained");
            Presence rediscovered = detector.Arrive("retained");
            _realm.Update();

            Assert.That(rediscovered.Root, Is.SameAs(original));
        }

        /// <summary>A detector handover retains the old binding plan after Kind re-registration.</summary>
        [Test]
        public void ReRegistration_HandoverRetainsExistingBinding()
        {
            ManifestationBlueprint blueprint = RegisterOriginal(out _);
            Detector detector = AttachDetector();
            Presence retained = detector.Arrive("retained");
            _realm.Update();
            RegisterReplacement(blueprint);
            Detector handover = new Detector();
            handover.Starting = () => handover.Arrive("retained");

            detector.Anchor.ReplaceDetector(detector, handover);
            _realm.Update();

            Assert.That(retained.Root.GetRequired<IRegistrationValue>().Value, Is.EqualTo(3));
        }

        /// <summary>Prefab-free validation uses RequireComponent metadata without constructing a test root.</summary>
        [Test]
        public void PrefabFreeDefinition_ValidatesWithoutConstructingRoot()
        {
            ManifestationBlueprint blueprint = Blueprint(null, null);

            _realm.RegisterKind<DeclaredGhost>(blueprint, null, typeof(IRegistrationValue));

            Assert.That(DeclaredGhost.AwakeCount, Is.Zero);
        }

        /// <summary>Prefab-free registration freezes caller-owned requirements for future roots.</summary>
        [Test]
        public void PrefabFreeDefinition_CopiesRequirements()
        {
            ManifestationBlueprint blueprint = Blueprint(null, null);
            Type[] requirements = { typeof(IRegistrationValue) };
            _realm.RegisterKind<DeclaredGhost>(blueprint,
                (presence, root) => root.Trait<RegistrationValueTrait>().Bind(() => 6), requirements);
            Detector detector = AttachDetector();

            requirements[0] = typeof(OtherValue);
            Presence current = detector.Arrive("one");
            _realm.Update();

            Assert.That(current.Root.GetRequired<IRegistrationValue>().Value, Is.EqualTo(6));
        }

        /// <summary>A new standalone initializer leaves an existing root's binding plan intact.</summary>
        [Test]
        public void RegisterPresenceInitializer_RediscoveryRetainsExistingBinding()
        {
            RegisterInitialBinding();
            Detector detector = AttachDetector();
            Presence original = detector.Arrive("old");
            _realm.Update();
            RegisterNewBinding();

            detector.Lose("old");
            detector.Arrive("old");
            _realm.Update();

            Assert.That(original.Root.GetRequired<IRegistrationValue>().Value, Is.EqualTo(2));
        }

        /// <summary>A new standalone initializer leaves a prepared root's binding plan intact.</summary>
        [Test]
        public void RegisterPresenceInitializer_PreparedRootRetainsBinding()
        {
            RegisterInitialBinding();
            Detector detector = AttachDetector();
            OriginalGhost prepared = _realm.Prepare<OriginalGhost>("sdk", TestKind, "prepared");
            RegisterNewBinding();

            detector.Arrive("prepared");
            _realm.Update();

            Assert.That(prepared.GetRequired<IRegistrationValue>().Value, Is.EqualTo(2));
        }

        /// <summary>A new standalone initializer binds future roots.</summary>
        [Test]
        public void RegisterPresenceInitializer_FutureRootsUseNewBinding()
        {
            RegisterInitialBinding();
            Detector detector = AttachDetector();
            RegisterNewBinding();

            Presence newer = detector.Arrive("new");
            _realm.Update();

            Assert.That(newer.Root.GetRequired<IRegistrationValue>().Value, Is.EqualTo(8));
        }

        /// <summary>Scene validation reports the missing required root provider.</summary>
        [Test]
        public void SceneRequirements_RejectMissingContract()
        {
            RealmSetup setup = SetupScene(Root<Ghost>("missing scene contract"), out _, out _, out _);
            TestDelegate start = setup.StartRealm;
            string contract = System.Text.RegularExpressions.Regex.Escape(typeof(IRegistrationValue).FullName);

            Assert.That(start, Throws.ArgumentException.With.Message.Matches(
                $"(?s)^(?=.*{contract})(?=.*0 matching)"));
        }

        /// <summary>Scene validation rejects invalid roots before detector startup.</summary>
        [Test]
        public void SceneRequirements_RejectInvalidRootBeforeDetectorStart()
        {
            RealmSetup setup = SetupScene(Root<Ghost>("missing scene contract"), out SceneSource source, out _, out _);

            AttemptSceneStart(setup);

            Assert.That(source.Starts, Is.Zero);
        }

        /// <summary>A failed scene startup does not retain the created realm.</summary>
        [Test]
        public void SceneRequirements_FailedStartupRollsBackRealm()
        {
            RealmSetup setup = SetupScene(Root<Ghost>("missing scene contract"), out _, out _, out _);

            AttemptSceneStart(setup);

            Assert.That(setup.Realm, Is.Null);
        }

        /// <summary>A failed scene startup removes the initializer's anchor attachment.</summary>
        [Test]
        public void SceneRequirements_FailedStartupRollsBackAnchor()
        {
            RealmSetup setup = SetupScene(Root<Ghost>("missing scene contract"), out _, out SceneMapping mapping, out _);

            AttemptSceneStart(setup);

            Assert.That(mapping.Anchor, Is.Null);
        }

        /// <summary>Correcting invalid scene authoring permits a detector's first startup.</summary>
        [Test]
        public void SceneRequirements_CorrectionPermitsRetry()
        {
            RealmSetup setup = SetupScene(
                Root<Ghost>("missing scene contract"), out SceneSource source, out _, out SceneConfiguration configuration);
            AttemptSceneStart(setup);

            configuration.Blueprint.Configure(TestKind, Root<OriginalGhost>("valid scene root"), null, null);
            setup.StartRealm();

            Assert.That(source.Starts, Is.EqualTo(1));
        }

        /// <summary>A valid anchor initializer takes precedence over the Kind binder.</summary>
        [Test]
        public void SceneRequirements_AnchorInitializerTakesPrecedence()
        {
            RealmSetup setup = SetupScene(Root<OriginalGhost>("valid scene root"), out SceneSource source, out _, out _);

            setup.StartRealm();

            Assert.That(source.Current.Root.GetRequired<IRegistrationValue>().Value, Is.EqualTo(42));
        }

        /// <summary>The Kind binder is skipped when the anchor initializer handles the ghost.</summary>
        [Test]
        public void SceneRequirements_AnchorInitializerSkipsKindBinder()
        {
            RealmSetup setup = SetupScene(
                Root<OriginalGhost>("valid scene root"), out _, out _, out SceneConfiguration configuration);

            setup.StartRealm();

            Assert.That(configuration.GlobalInitializations, Is.Zero);
        }

        private Detector AttachDetector()
        {
            Detector detector = new Detector { DisappearanceGracePeriod = TimeSpan.FromMinutes(1) };
            _realm.GetOrCreateAnchor("sdk", detector);
            return detector;
        }

        private ManifestationBlueprint RegisterOriginal(out GameObject view)
        {
            OriginalGhost original = Root<OriginalGhost>("original");
            view = Asset(new GameObject("original view"));
            ManifestationBlueprint blueprint = Blueprint(original, view);
            original.Trait<RegistrationValueTrait>().enabled = false;
            _realm.RegisterKind<OriginalGhost>(blueprint,
                (presence, root) =>
                {
                    RegistrationValueTrait trait = root.Trait<RegistrationValueTrait>();
                    trait.enabled = true;
                    trait.Bind(() => 3);
                }, typeof(IRegistrationValue));
            return blueprint;
        }

        private void RegisterReplacement(ManifestationBlueprint blueprint)
        {
            ReplacementGhost replacement = Root<ReplacementGhost>("replacement");
            GameObject view = Asset(new GameObject("second view"));
            blueprint.Configure(TestKind, replacement, null, view);
            _realm.RegisterKind<ReplacementGhost>(blueprint,
                (presence, root) => root.Trait<RegistrationValueTrait>().Bind(() => 9), typeof(IRegistrationValue));
        }

        private ManifestationBlueprint CreateInvalidComposition(bool competingProviders)
        {
            Ghost root;
            if (competingProviders)
            {
                root = Root<OriginalGhost>("ambiguous root");
                root.gameObject.AddComponent<OtherValue>();
            }
            else
            {
                root = Root<Ghost>("missing root trait");
                GameObject child = new GameObject("child provider");
                child.transform.SetParent(root.transform, false);
                child.AddComponent<RegistrationValueTrait>();
            }

            return Blueprint(root, Asset(new GameObject("rejected view")));
        }

        private void RejectReplacementRegistration()
        {
            ManifestationBlueprint blueprint = CreateInvalidComposition(false);
            try
            {
                _realm.RegisterKind<Ghost>(blueprint, null, typeof(IRegistrationValue));
            }
            catch (ArgumentException)
            {
                // Inspect the previously registered root or appearance.
            }
        }

        private void RegisterInitialBinding()
        {
            _realm.RegisterPresenceInitializer<OriginalGhost>(TestKind,
                (presence, root) => root.Trait<RegistrationValueTrait>().Bind(() => 2));
        }

        private void RegisterNewBinding()
        {
            _realm.RegisterPresenceInitializer<ReplacementGhost>(TestKind,
                (presence, root) => root.Trait<RegistrationValueTrait>().Bind(() => 8));
        }

        private RealmSetup SetupScene(
            Ghost configuredRoot, out SceneSource source, out SceneMapping mapping, out SceneConfiguration configuration)
        {
            ManifestationBlueprint blueprint = Blueprint(configuredRoot, null);
            GameObject scene = Asset(new GameObject("authored realm"));
            scene.SetActive(false);
            RealmSetup setup = scene.AddComponent<RealmSetup>();
            configuration = scene.AddComponent<SceneConfiguration>();
            configuration.Blueprint = blueprint;
            GameObject owner = new GameObject("authored anchor");
            owner.transform.SetParent(scene.transform, false);
            owner.AddComponent<AnchorSetup>();
            source = owner.AddComponent<SceneSource>();
            mapping = owner.AddComponent<SceneMapping>();
            scene.SetActive(true);
            return setup;
        }

        private static void AttemptSceneStart(RealmSetup setup)
        {
            try
            {
                setup.StartRealm();
            }
            catch (ArgumentException)
            {
                // Inspect the rollback after validation rejects scene authoring.
            }
        }

        private T Asset<T>(T asset) where T : UnityEngine.Object
        {
            _assets.Add(asset);
            return asset;
        }

        private TGhost Root<TGhost>(string name) where TGhost : Ghost
        {
            GameObject container = Asset(new GameObject(name));
            container.SetActive(false);
            return container.AddComponent<TGhost>();
        }

        private ManifestationBlueprint Blueprint(Ghost root, GameObject view)
        {
            ManifestationBlueprint blueprint = Asset(ScriptableObject.CreateInstance<ManifestationBlueprint>());
            blueprint.Configure(TestKind, root, null, view);
            return blueprint;
        }
    }
}
