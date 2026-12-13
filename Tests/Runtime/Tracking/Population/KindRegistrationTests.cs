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

        /// <summary>
        /// Registration validates actual root composition and leaves both previous snapshots usable when replacement authoring
        /// is invalid.
        /// </summary>
        [Test]
        public void RegisterKind_ValidatesUniqueRootContractsAtomically()
        {
            // Arrange
            OriginalGhost original = Root<OriginalGhost>("original");
            GameObject originalView = Asset(new GameObject("original view"));
            ManifestationBlueprint blueprint = Blueprint(original, originalView);
            _realm.RegisterKind<OriginalGhost>(blueprint,
                (presence, root) => root.Trait<RegistrationValueTrait>().Bind(() => 3), typeof(IRegistrationValue));
            Detector detector = new Detector();
            _realm.GetOrCreateAnchor("sdk", detector);

            // Act. A disabled, inactive root provider counts, but a provider on a child cannot satisfy a root contract.
            original.Trait<RegistrationValueTrait>().enabled = false;

            // Act and assert
            Assert.DoesNotThrow(() => _realm.RegisterKind<OriginalGhost>(blueprint, null, typeof(IRegistrationValue)));

            // Arrange
            original.Trait<RegistrationValueTrait>().enabled = true;
            _realm.RegisterKind<OriginalGhost>(blueprint,
                (presence, root) => root.Trait<RegistrationValueTrait>().Bind(() => 3), typeof(IRegistrationValue));
            Ghost missing = Root<Ghost>("missing root trait");
            GameObject child = new GameObject("child provider");
            child.transform.SetParent(missing.transform, false);
            child.AddComponent<RegistrationValueTrait>();
            GameObject rejectedView = Asset(new GameObject("rejected view"));
            blueprint.Configure(TestKind, missing, null, rejectedView);

            // Act and assert
            ArgumentException missingError = Assert.Throws<ArgumentException>(
                () => _realm.RegisterKind<Ghost>(blueprint, null, typeof(IRegistrationValue)));

            // Assert
            Assert.That(missingError.Message, Does.Contain(typeof(IRegistrationValue).FullName).And.Contain("0 matching"));

            // Arrange
            OriginalGhost ambiguous = Root<OriginalGhost>("ambiguous root");
            ambiguous.gameObject.AddComponent<OtherValue>();
            blueprint.Configure(TestKind, ambiguous, null, rejectedView);

            // Act and assert
            Assert.That(
                Assert.Throws<ArgumentException>(
                    () => _realm.RegisterKind<OriginalGhost>(blueprint, null, typeof(IRegistrationValue))).Message,
                Does.Contain("2 matching"));
            Assert.That(Assert.Throws<ArgumentException>(() => _realm.RegisterKind<ReplacementGhost>(blueprint)).Message,
                Does.Contain(typeof(ReplacementGhost).FullName));
            Assert.Throws<ArgumentException>(() => _realm.RegisterKind<OriginalGhost>(blueprint, null, typeof(string)));

            // Act
            Presence current = detector.Arrive("one");
            _realm.Update();

            // Act and assert
            Assert.That(current.Root, Is.TypeOf<OriginalGhost>());
            Assert.That(current.Root.GetRequired<IRegistrationValue>().Value, Is.EqualTo(3));
            View shown = _realm.Manifest(current.Root);
            Assert.That(shown.gameObject.name, Is.EqualTo(originalView.name));
        }

        /// <summary>
        /// Re-registration changes future roots while prepared, retained and handed-over roots keep their original typed binding
        /// plan.
        /// </summary>
        [Test]
        public void ReRegistration_FreezesRootDefinitionsAndRefreshesAppearancesIndependently()
        {
            // Arrange
            OriginalGhost original = Root<OriginalGhost>("original");
            ReplacementGhost replacement = Root<ReplacementGhost>("replacement");
            GameObject firstView = Asset(new GameObject("first view"));
            GameObject secondView = Asset(new GameObject("second view"));
            GameObject thirdView = Asset(new GameObject("third view"));
            ManifestationBlueprint blueprint = Blueprint(original, firstView);
            int originalBindings = 0;
            int replacementBindings = 0;
            _realm.RegisterKind<OriginalGhost>(blueprint, (presence, root) =>
            {
                originalBindings++;
                root.Trait<RegistrationValueTrait>().Bind(() => 1);
            }, typeof(IRegistrationValue));
            Detector source = new Detector { DisappearanceGracePeriod = TimeSpan.FromMinutes(1) };
            Anchor anchor = _realm.GetOrCreateAnchor("sdk", source);
            OriginalGhost prepared = _realm.Prepare<OriginalGhost>("sdk", TestKind, "prepared");
            Presence retained = source.Arrive("retained");
            Ghost retainedRoot = retained.Root;
            _realm.Update();
            View first = _realm.Manifest(retained);

            // Act
            blueprint.Configure(TestKind, replacement, null, secondView);
            _realm.RegisterKind<ReplacementGhost>(blueprint, (presence, root) =>
            {
                replacementBindings++;
                root.Trait<RegistrationValueTrait>().Bind(() => 9);
            }, typeof(IRegistrationValue));
            _realm.Update();

            // Act and assert
            Assert.That(retained.Root, Is.SameAs(retainedRoot));
            Assert.That(originalBindings, Is.EqualTo(1));
            Assert.That(replacementBindings, Is.Zero);
            View second = _realm.Manifest(retained);
            Assert.That(second, Is.Not.SameAs(first));
            Assert.That(second.gameObject.name, Is.EqualTo(secondView.name));
            Assert.That(retained.Root.GetRequired<IRegistrationValue>().Value, Is.EqualTo(1));

            // Act
            Presence newer = source.Arrive("new");
            Presence claimedPreparation = source.Arrive("prepared");
            source.Lose("retained");
            source.Arrive("retained");
            _realm.Update();

            // Assert
            Assert.That(newer.Root, Is.TypeOf<ReplacementGhost>());
            Assert.That(newer.Root.GetRequired<IRegistrationValue>().Value, Is.EqualTo(9));
            Assert.That(claimedPreparation.Root, Is.SameAs(prepared));
            Assert.That(prepared.GetRequired<IRegistrationValue>().Value, Is.EqualTo(1));
            Assert.That(retained.Root, Is.SameAs(retainedRoot));
            Assert.That(retained.Root.GetRequired<IRegistrationValue>().Value, Is.EqualTo(1));

            // Arrange
            Detector handover = new Detector();
            handover.Starting = () =>
            {
                handover.Arrive("retained");
                handover.Arrive("prepared");
                handover.Arrive("new");
            };

            // Act
            anchor.ReplaceDetector(source, handover);

            // Assert
            Assert.That(retained.Root, Is.SameAs(retainedRoot));
            Assert.That(retained.Root.GetRequired<IRegistrationValue>().Value, Is.EqualTo(1));
            Assert.That(newer.Root.GetRequired<IRegistrationValue>().Value, Is.EqualTo(9));
            int beforeAppearanceEdit = originalBindings + replacementBindings;

            // Act. A view-only re-registration may replace appearances without rerunning either retained initializer.
            blueprint.Configure(TestKind, replacement, null, thirdView);
            _realm.RegisterManifestationBlueprint(blueprint);
            _realm.Update();

            // Act and assert
            Assert.That(originalBindings + replacementBindings, Is.EqualTo(beforeAppearanceEdit));
            Assert.That(_realm.Manifest(retained).gameObject.name, Is.EqualTo(thirdView.name));
            Assert.That(retained.Root, Is.SameAs(retainedRoot));
        }

        /// <summary>
        /// Prefab-free validation follows RequireComponent metadata without constructing roots and copies caller-owned
        /// requirements.
        /// </summary>
        [Test]
        public void PrefabFreeDefinition_UsesDeclaredComponentsWithoutConstructingAProbe()
        {
            // Arrange
            ManifestationBlueprint blueprint = Blueprint(null, null);
            Type[] requirements = { typeof(IRegistrationValue) };

            // Act
            _realm.RegisterKind<DeclaredGhost>(blueprint,
                (presence, root) => root.Trait<RegistrationValueTrait>().Bind(() => 6), requirements);

            // Assert
            Assert.That(DeclaredGhost.AwakeCount, Is.Zero);
            Assert.That(_realm.Ghosts.Count, Is.Zero);

            // Act
            requirements[0] = typeof(OtherValue);
            Detector detector = new Detector();
            _realm.GetOrCreateAnchor("sdk", detector);
            Presence current = detector.Arrive("one");
            _realm.Update();

            // Assert
            Assert.That(current.Root, Is.TypeOf<DeclaredGhost>());
            Assert.That(current.Root.GetRequired<IRegistrationValue>().Value, Is.EqualTo(6));
            Assert.That(_realm.Manifest(current), Is.Null);
        }

        /// <summary>
        /// The separate initializer API remains useful and replaces only the binding plan captured by future roots.
        /// </summary>
        [Test]
        public void RegisterPresenceInitializer_PreservesExistingAndPreparedRootDefinitions()
        {
            // Arrange
            _realm.RegisterPresenceInitializer<OriginalGhost>(TestKind,
                (presence, root) => root.Trait<RegistrationValueTrait>().Bind(() => 2));
            Detector detector = new Detector { DisappearanceGracePeriod = TimeSpan.FromMinutes(1) };
            _realm.GetOrCreateAnchor("sdk", detector);
            OriginalGhost prepared = _realm.Prepare<OriginalGhost>("sdk", TestKind, "prepared");
            Presence original = detector.Arrive("old");
            _realm.Update();

            // Act
            _realm.RegisterPresenceInitializer<ReplacementGhost>(TestKind,
                (presence, root) => root.Trait<RegistrationValueTrait>().Bind(() => 8));
            detector.Lose("old");
            detector.Arrive("old");
            detector.Arrive("prepared");
            Presence newer = detector.Arrive("new");
            _realm.Update();

            // Assert
            Assert.That(original.Root, Is.TypeOf<OriginalGhost>());
            Assert.That(original.Root.GetRequired<IRegistrationValue>().Value, Is.EqualTo(2));
            Assert.That(prepared.GetRequired<IRegistrationValue>().Value, Is.EqualTo(2));
            Assert.That(newer.Root, Is.TypeOf<ReplacementGhost>());
            Assert.That(newer.Root.GetRequired<IRegistrationValue>().Value, Is.EqualTo(8));
        }

        /// <summary>
        /// Scene requirements reject invalid known roots before source startup, then a valid Anchor override takes precedence
        /// over the Kind binder.
        /// </summary>
        [Test]
        public void SceneRequirements_ValidateBeforeSourceStartupAndRetainLocalPrecedence()
        {
            // Arrange
            Ghost incomplete = Root<Ghost>("missing scene contract");
            OriginalGhost valid = Root<OriginalGhost>("valid scene root");
            ManifestationBlueprint blueprint = Blueprint(incomplete, null);
            GameObject scene = Asset(new GameObject("authored realm"));
            scene.SetActive(false);
            RealmSetup setup = scene.AddComponent<RealmSetup>();
            SceneConfiguration configuration = scene.AddComponent<SceneConfiguration>();
            configuration.Blueprint = blueprint;
            GameObject owner = new GameObject("authored anchor");
            owner.transform.SetParent(scene.transform, false);
            owner.AddComponent<AnchorSetup>();
            SceneSource source = owner.AddComponent<SceneSource>();
            SceneMapping mapping = owner.AddComponent<SceneMapping>();
            scene.SetActive(true);

            // Act and assert
            Assert.That(Assert.Throws<ArgumentException>(setup.StartRealm).Message,
                Does.Contain(typeof(IRegistrationValue).FullName).And.Contain("0 matching"));

            // Assert
            Assert.That(source.Starts, Is.Zero);
            Assert.That(setup.Realm, Is.Null);
            Assert.That(mapping.Anchor, Is.Null);

            // Act
            blueprint.Configure(TestKind, valid, null, null);
            setup.StartRealm();

            // Assert
            Assert.That(source.Starts, Is.EqualTo(1));
            Assert.That(configuration.GlobalInitializations, Is.Zero);
            Assert.That(source.Current.Root.GetRequired<IRegistrationValue>().Value, Is.EqualTo(42));

            // Clean up
            setup.StopRealm();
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
