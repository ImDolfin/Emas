using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Tests
{
    /// <summary>Verifies scene adapters share the code-based detector and trait contracts.</summary>
    public sealed class ComponentSetupTests
    {
        private sealed class Reading
        {
            internal string Value = "first";
        }

        private sealed class SceneDetector : PresenceDetectorComponent
        {
            internal Reading Source = new Reading();
            internal Presence Current;
            internal Action BeforeRead;
            internal Action<Action> Captured;
            internal int Starts;
            internal int Stops;
            internal bool HadOwnershipOnStart;
            internal bool HadOwnershipOnStop;

            internal int OwnedCount
            {
                get
                {
                    return OwnedPresences.Count;
                }
            }

            internal void Publish()
            {
                Current = Detect("one", TestKind, source: Source);
            }

            internal void Remove()
            {
                Disappear(TestKind, "one");
            }

            internal void Queue(Action action)
            {
                Dispatch(action);
            }

            /// <summary>Records bound ownership, captures the dispatcher and publishes the initial reading.</summary>
            protected override void OnStart()
            {
                HadOwnershipOnStart = Anchor != null && ReferenceEquals(Realm, Anchor.Realm);
                Starts++;
                Captured = CaptureDispatcher();
                Publish();
            }

            /// <summary>Runs the configured action before bound traits read the source.</summary>
            protected override void OnUpdate()
            {
                BeforeRead?.Invoke();
            }

            /// <summary>Records ownership during shutdown and counts the callback.</summary>
            protected override void OnStop()
            {
                HadOwnershipOnStop = Anchor != null && ReferenceEquals(Realm, Anchor.Realm);
                Stops++;
            }
        }

        private sealed class SceneInitializer : GhostInitializer
        {
            internal int Calls;
            internal bool Fail;
            internal bool HadOwnershipDuringInitialization;

            /// <summary>
            /// Records initializer ownership and binds the source value, or raises the configured mapping failure.
            /// </summary>
            /// <param name="presence">The detected presence being initialized.</param>
            /// <param name="ghost">The root created for the detected presence.</param>
            protected override void Initialize(Presence presence, Ghost ghost)
            {
                HadOwnershipDuringInitialization = Anchor != null && ReferenceEquals(Realm, Anchor.Realm)
                    && Anchor.Id == presence.Key.AnchorId && Realm.Ghosts.Contains(ghost);
                Calls++;
                if (Fail)
                {
                    throw new InvalidOperationException("mapping failed");
                }
                ghost.GetComponent<TextTrait>().Bind(() => ((Reading)presence.Source).Value);
            }
        }

        private sealed class CodeDetector : PresenceDetector
        {
            /// <summary>Detects the entity used to exercise authored initialization.</summary>
            protected override void OnStart()
            {
                Detect("one", TestKind);
            }
        }

        private static readonly Kind TestKind = new Kind("components.entity");
        private readonly List<UnityEngine.Object> _objects = new List<UnityEngine.Object>();
        private RealmSetup _setup;
        private SceneDetector _source;
        private SceneInitializer _initializer;

        /// <summary>Creates an inactive authored source beneath a running, configured realm.</summary>
        [SetUp]
        public void SetUp()
        {
            // Set up the source while it is inactive, before it can publish any data.
            GameObject root = new GameObject("component realm");
            _objects.Add(root);
            root.SetActive(false);
            _setup = root.AddComponent<RealmSetup>();
            GameObject owner = new GameObject("component source");
            owner.SetActive(false);
            owner.transform.SetParent(root.transform, false);
            _source = owner.AddComponent<SceneDetector>();
            owner.AddComponent<AnchorSetup>();
            _initializer = owner.AddComponent<SceneInitializer>();
            root.SetActive(true);
            _setup.StartRealm();

            // The initializer connects the trait on each copy of this root to source data.
            GameObject prefab = new GameObject("authored root");
            _objects.Add(prefab);
            prefab.SetActive(false);
            Ghost ghost = prefab.AddComponent<TextGhost>();
            ManifestationBlueprint blueprint = ScriptableObject.CreateInstance<ManifestationBlueprint>();
            _objects.Add(blueprint);
            blueprint.Configure(TestKind, ghost, null, null);
            _setup.Realm.RegisterManifestationBlueprint(blueprint);
        }

        /// <summary>Releases realms, source components and authored roots.</summary>
        [TearDown]
        public void TearDown()
        {
            foreach (UnityEngine.Object value in _objects)
            {
                if (value != null)
                {
                    UnityEngine.Object.DestroyImmediate(value);
                }
            }
            _objects.Clear();
        }

        /// <summary>
        /// Local mapping sees bound context before availability and keeps the same root when the source changes.
        /// </summary>
        /// <param name="check">The observed result to verify.</param>
        [TestCase("InitializerHasContext")]
        [TestCase("AvailabilitySeesMappedValue")]
        [TestCase("TraitReadsAfterUpdate")]
        [TestCase("InitializerRunsOnce")]
        [TestCase("PresenceReused")]
        [TestCase("TraitReused")]
        [TestCase("ReplacementValue")]
        [TestCase("InitializerRunsAgain")]
        [TestCase("SourceReplaced")]
        public void Initializer_BindsAuthoredTraitsAndRebindsSource(string check)
        {
            // Arrange
            string observed = null;

            // Act. Publish, update the reading, and replace the bound source.
            using (_setup.Realm.Query().OnAvailable(ghost => observed = ((Ghost)ghost).GetComponent<TextTrait>().Value))
            {
                _source.gameObject.SetActive(true);
                _setup.Realm.Update();
            }

            bool hadInitializerContext = _initializer.HadOwnershipDuringInitialization;
            Presence presence = _source.Current;
            TextTrait trait = presence.Root.GetComponent<TextTrait>();

            switch (check)
            {
                case "InitializerHasContext":
                    Assert.That(hadInitializerContext, Is.True);
                    return;
                case "AvailabilitySeesMappedValue":
                    Assert.That(observed, Is.EqualTo("first"));
                    return;
            }

            _source.BeforeRead = () => _source.Source.Value = "updated";
            _setup.Realm.Update();
            string valueAfterUpdate = trait.Value;
            int callsBeforeReplacement = _initializer.Calls;

            switch (check)
            {
                case "TraitReadsAfterUpdate":
                    Assert.That(valueAfterUpdate, Is.EqualTo("updated"));
                    return;
                case "InitializerRunsOnce":
                    Assert.That(callsBeforeReplacement, Is.EqualTo(1));
                    return;
            }

            _source.BeforeRead = null;
            _source.Source = new Reading { Value = "replacement" };
            _source.Publish();
            _setup.Realm.Update();

            // Assert
            switch (check)
            {
                case "PresenceReused":
                    Assert.That(_source.Current, Is.SameAs(presence));
                    break;
                case "TraitReused":
                    Assert.That(_source.Current.Root.GetComponent<TextTrait>(), Is.SameAs(trait));
                    break;
                case "ReplacementValue":
                    Assert.That(trait.Value, Is.EqualTo("replacement"));
                    break;
                case "InitializerRunsAgain":
                    Assert.That(_initializer.Calls, Is.EqualTo(2));
                    break;
                case "SourceReplaced":
                    Assert.That(presence.Source, Is.SameAs(_source.Source));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
            }
        }

        /// <summary>A local initializer overrides only its Anchor; plain detectors retain the Realm fallback.</summary>
        /// <param name="check">The observed result to verify.</param>
        [TestCase("CodeUsesRealmMapping")]
        [TestCase("AuthoredAnchorUsesLocalMapping")]
        [TestCase("DisabledInitializerFallsBack")]
        [TestCase("DisabledInitializerNotCalled")]
        [TestCase("DisabledInitializerHasNoAnchor")]
        [TestCase("DisabledInitializerHasNoRealm")]
        public void LocalMapping_DoesNotReplaceRealmRegistration(string check)
        {
            // Arrange
            _setup.Realm.RegisterPresenceInitializer<TextGhost>(TestKind,
                (presence, root) => root.GetComponent<TextTrait>().Bind(() => "realm mapping"));

            // Act
            _source.gameObject.SetActive(true);
            _setup.Realm.GetOrCreateAnchor("code").AddDetector(new CodeDetector());
            Ghost code = (Ghost)_setup.Realm.Query().InAnchor("code").Single();
            string local = _source.Current.Root.GetComponent<TextTrait>().Value;

            switch (check)
            {
                case "CodeUsesRealmMapping":
                    Assert.That(code.GetComponent<TextTrait>().Value, Is.EqualTo("realm mapping"));
                    return;
                case "AuthoredAnchorUsesLocalMapping":
                    Assert.That(local, Is.EqualTo("first"));
                    return;
            }
            _source.gameObject.SetActive(false);
            _initializer.enabled = false;
            _source.gameObject.SetActive(true);

            // Assert
            switch (check)
            {
                case "DisabledInitializerFallsBack":
                    Assert.That(_source.Current.Root.GetComponent<TextTrait>().Value, Is.EqualTo("realm mapping"));
                    break;
                case "DisabledInitializerNotCalled":
                    Assert.That(_initializer.Calls, Is.EqualTo(1));
                    break;
                case "DisabledInitializerHasNoAnchor":
                    Assert.That(_initializer.Anchor, Is.Null);
                    break;
                case "DisabledInitializerHasNoRealm":
                    Assert.That(_initializer.Realm, Is.Null);
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
            }
        }

        /// <summary>
        /// Restart retains bound context and identities and invalidates prior dispatchers.
        /// </summary>
        /// <param name="check">The observed result to verify.</param>
        [TestCase("StaleDispatcherIgnored")]
        [TestCase("PresenceRetained")]
        [TestCase("StaleQueuedWorkIgnored")]
        [TestCase("StartsAgain")]
        [TestCase("StopsOnce")]
        [TestCase("KeepsOneOwnedPresence")]
        [TestCase("DetectorAnchorRetained")]
        [TestCase("InitializerAnchorRetained")]
        [TestCase("InitializerRealmRetained")]
        public void Restart_UsesTheExistingDetectorLifecycle(string check)
        {
            // Arrange
            _source.gameObject.SetActive(true);
            Presence original = _source.Current;
            Action<Action> stale = _source.Captured;

            // Act. Restart must ignore old queued work and old saved dispatchers.
            _source.Queue(() => _source.Source.Value = "stale queued work");
            _source.GetComponent<AnchorSetup>().Anchor.RestartDetector(_source.Detector);

            switch (check)
            {
                case "PresenceRetained":
                    Assert.That(_source.Current, Is.SameAs(original));
                    return;
                case "StartsAgain":
                    Assert.That(_source.Starts, Is.EqualTo(2));
                    return;
                case "StopsOnce":
                    Assert.That(_source.Stops, Is.EqualTo(1));
                    return;
                case "KeepsOneOwnedPresence":
                    Assert.That(_source.OwnedCount, Is.EqualTo(1));
                    return;
                case "DetectorAnchorRetained":
                    Assert.That(_source.Anchor, Is.SameAs(_source.GetComponent<AnchorSetup>().Anchor));
                    return;
                case "InitializerAnchorRetained":
                    Assert.That(_initializer.Anchor, Is.SameAs(_source.Anchor));
                    return;
                case "InitializerRealmRetained":
                    Assert.That(_initializer.Realm, Is.SameAs(_setup.Realm));
                    return;
            }
            int called = 0;
            stale(() => called++);
            _source.Captured(() => called++);
            _source.Queue(() => called++);
            _setup.Realm.Update();

            // Assert
            switch (check)
            {
                case "StaleDispatcherIgnored":
                    Assert.That(called, Is.EqualTo(2));
                    break;
                case "StaleQueuedWorkIgnored":
                    Assert.That(_source.Current.Root.GetComponent<TextTrait>().Value, Is.EqualTo("first"));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
            }
        }

        /// <summary>Disposing the runtime Anchor releases both authored components' bound context.</summary>
        /// <param name="check">The observed result to verify.</param>
        [TestCase("AnchorContextCleared")]
        [TestCase("RealmContextCleared")]
        public void DisposeAnchor_ReleasesDetectorAndInitializerContext(string check)
        {
            // Arrange
            _source.gameObject.SetActive(true);

            // Act
            _source.Anchor.Dispose();

            // Assert
            switch (check)
            {
                case "AnchorContextCleared":
                    Assert.That(new[] { _source.Anchor, _initializer.Anchor }, Is.All.Null);
                    break;
                case "RealmContextCleared":
                    Assert.That(new[] { _source.Realm, _initializer.Realm }, Is.All.Null);
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
            }
        }

        /// <summary>Enabling, disabling and destroying a detector component governs its Anchor attachment.</summary>
        /// <param name="check">The observed result to verify.</param>
        [TestCase("InitiallyDetached")]
        [TestCase("EnablePublishes")]
        [TestCase("StartHasOwnership")]
        [TestCase("DisableDetachesAnchor")]
        [TestCase("DisableStopsOnce")]
        [TestCase("StopHasOwnership")]
        [TestCase("DestroyDetachesDetector")]
        [TestCase("DestroyClearsPopulation")]
        public void ComponentActivation_StartsAndReleasesItsAnchor(string check)
        {
            // Arrange
            _setup.StopRealm();
            _initializer.enabled = false;
            _source.enabled = false;
            _source.gameObject.SetActive(true);

            _setup.StartRealm();

            // Act. Enable, disable and destroy the detector component.
            int initiallyAttached = _setup.Realm.Anchors.Count;

            if (check == "InitiallyDetached")
            {
                Assert.That(initiallyAttached, Is.Zero);
                return;
            }
            _source.enabled = true;
            int enabledPopulation = _setup.Realm.Query().Count;
            bool hadOwnershipOnStart = _source.HadOwnershipOnStart;

            switch (check)
            {
                case "EnablePublishes":
                    Assert.That(enabledPopulation, Is.EqualTo(1));
                    return;
                case "StartHasOwnership":
                    Assert.That(hadOwnershipOnStart, Is.True);
                    return;
            }
            _source.enabled = false;
            int disabledAnchors = _setup.Realm.Anchors.Count;
            int disabledStops = _source.Stops;
            bool hadOwnershipOnStop = _source.HadOwnershipOnStop;

            switch (check)
            {
                case "DisableDetachesAnchor":
                    Assert.That(disabledAnchors, Is.Zero);
                    return;
                case "DisableStopsOnce":
                    Assert.That(disabledStops, Is.EqualTo(1));
                    return;
                case "StopHasOwnership":
                    Assert.That(hadOwnershipOnStop, Is.True);
                    return;
            }
            _source.enabled = true;
            PresenceDetector detector = _source.Detector;
            UnityEngine.Object.DestroyImmediate(_source);

            // Assert
            switch (check)
            {
                case "DestroyDetachesDetector":
                    Assert.That(detector.IsAttached, Is.False);
                    break;
                case "DestroyClearsPopulation":
                    Assert.That(_setup.Realm.Query().Count, Is.Zero);
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
            }
        }

        /// <summary>Grace configuration on the underlying detector retains a disappearing entity until it returns.</summary>
        /// <param name="check">The observed result to verify.</param>
        [TestCase("RemovalClearsPopulation")]
        [TestCase("RemovalClearsSource")]
        [TestCase("ReturnReusesPresence")]
        [TestCase("ReturnRestoresAvailability")]
        [TestCase("ReturnRebindsInitializer")]
        public void Disappear_UsesConfiguredGraceAndRebindsOnReturn(string check)
        {
            // Arrange
            _source.Detector.DisappearanceGracePeriod = TimeSpan.FromMinutes(1);
            _source.gameObject.SetActive(true);
            Presence original = _source.Current;

            // Act
            _source.Remove();
            int absentPopulation = _setup.Realm.Query().Count;
            object absentSource = original.Source;

            switch (check)
            {
                case "RemovalClearsPopulation":
                    Assert.That(absentPopulation, Is.Zero);
                    return;
                case "RemovalClearsSource":
                    Assert.That(absentSource, Is.Null);
                    return;
            }
            _source.Publish();
            _setup.Realm.Update();

            // Assert
            switch (check)
            {
                case "ReturnReusesPresence":
                    Assert.That(_source.Current, Is.SameAs(original));
                    break;
                case "ReturnRestoresAvailability":
                    Assert.That(_source.Current.IsAvailable, Is.True);
                    break;
                case "ReturnRebindsInitializer":
                    Assert.That(_initializer.Calls, Is.EqualTo(2));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
            }
        }

        /// <summary>Component update failures stop their registration and release its population once.</summary>
        /// <param name="check">The observed result to verify.</param>
        [TestCase("StopsDetector")]
        [TestCase("ExposesFailure")]
        [TestCase("ClearsPopulation")]
        [TestCase("StopsOnce")]
        [TestCase("RestartClearsError")]
        [TestCase("RestartRestoresPopulation")]
        public void UpdateFailure_StopsAndCanRestart(string check)
        {
            // Arrange
            _source.gameObject.SetActive(true);
            _source.BeforeRead = () => throw new InvalidOperationException("component update failed");
            LogAssert.Expect(LogType.Exception, new Regex("component update failed"));

            // Act
            _setup.Realm.Update();
            bool activeAfterError = _source.Detector.IsActive;
            Exception error = _source.Detector.LastError;
            int populationAfterError = _setup.Realm.Query().Count;
            int stopsAfterError = _source.Stops;

            switch (check)
            {
                case "StopsDetector":
                    Assert.That(activeAfterError, Is.False);
                    return;
                case "ExposesFailure":
                    Assert.That(error, Is.TypeOf<InvalidOperationException>());
                    return;
                case "ClearsPopulation":
                    Assert.That(populationAfterError, Is.Zero);
                    return;
                case "StopsOnce":
                    Assert.That(stopsAfterError, Is.EqualTo(1));
                    return;
            }
            _source.BeforeRead = null;
            _source.GetComponent<AnchorSetup>().Anchor.RestartDetector(_source.Detector);

            // Assert
            switch (check)
            {
                case "RestartClearsError":
                    Assert.That(_source.Detector.LastError, Is.Null);
                    break;
                case "RestartRestoresPopulation":
                    Assert.That(_setup.Realm.Query().Count, Is.EqualTo(1));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
            }
        }

        /// <summary>
        /// An authored initializer failure retains its diagnostics and identity; a new attachment rebuilds bindings after the
        /// cause is corrected.
        /// </summary>
        /// <param name="check">The observed result to verify.</param>
        [TestCase("DetectorStaysActive")]
        [TestCase("DetectorHasNoError")]
        [TestCase("FailedPresenceRetained")]
        [TestCase("InitializerErrorContext")]
        [TestCase("UnavailableDuringFailure")]
        [TestCase("RecoveredPresenceRetained")]
        [TestCase("RecoveredAvailability")]
        [TestCase("RecoveredTraitReading")]
        [TestCase("RecoveredErrorCleared")]
        [TestCase("RecoveredErrorContextCleared")]
        public void InitializerFailure_RetainsDiagnosticsUntilNewAttachment(string check)
        {
            // Arrange
            _source.gameObject.SetActive(true);
            _initializer.Fail = true;
            Anchor anchor = _source.GetComponent<AnchorSetup>().Anchor;
            Presence original = _source.Current;
            LogAssert.Expect(LogType.Exception, new Regex("Initialize Ghost.*mapping failed"));

            // Act. Restart once with an initializer failure, then recover.
            anchor.RestartDetector(_source.Detector);
            bool stayedActive = _source.Detector.IsActive;
            Exception detectorError = _source.Detector.LastError;
            Presence failedPresence = _source.Current;
            string failedContext = original.LastErrorContext;
            int failedPopulation = _setup.Realm.Query().Count;

            switch (check)
            {
                case "DetectorStaysActive":
                    Assert.That(stayedActive, Is.True);
                    return;
                case "DetectorHasNoError":
                    Assert.That(detectorError, Is.Null);
                    return;
                case "FailedPresenceRetained":
                    Assert.That(failedPresence, Is.SameAs(original));
                    return;
                case "InitializerErrorContext":
                    Assert.That(failedContext, Does.Contain("Initialize Ghost"));
                    return;
                case "UnavailableDuringFailure":
                    Assert.That(failedPopulation, Is.Zero);
                    return;
            }
            _initializer.Fail = false;
            anchor.RestartDetector(_source.Detector);
            _setup.Realm.Update();

            // Assert
            switch (check)
            {
                case "RecoveredPresenceRetained":
                    Assert.That(_source.Current, Is.SameAs(original));
                    break;
                case "RecoveredAvailability":
                    Assert.That(original.IsAvailable, Is.True);
                    break;
                case "RecoveredTraitReading":
                    Assert.That(original.Root.GetComponent<TextTrait>().Value, Is.EqualTo("first"));
                    break;
                case "RecoveredErrorCleared":
                    Assert.That(original.LastError, Is.Null);
                    break;
                case "RecoveredErrorContextCleared":
                    Assert.That(original.LastErrorContext, Is.Null);
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
            }
        }
    }
}
