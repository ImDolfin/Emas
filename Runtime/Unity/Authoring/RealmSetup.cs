using System;
using System.Collections.Generic;
using UnityEngine;

namespace Emas
{
    /// <summary>Owns one automatically updated realm and the configured anchors beneath this GameObject.</summary>
    /// <remarks>
    /// Add AnchorSetup components to this prefab or its children. Each anchor has one detector provider.
    /// Realm manifestation blueprints map each Kind for every anchor in this realm. This component owns its realm; it never
    /// changes Realm.Default.
    /// Disable it to stop sources and remove all owned ghosts and views. Direct Realm construction
    /// and manual Update calls remain available independently.
    /// </remarks>
    [DisallowMultipleComponent]
    [AddComponentMenu("Emas/Realm Setup")]
    [DefaultExecutionOrder(DefaultRuntime.TrackingExecutionOrder)]
    public sealed class RealmSetup : MonoBehaviour
    {
        [Tooltip("One blueprint per Kind, shared by all anchors in this realm.")]
        [SerializeField]
        private ManifestationBlueprint[] _blueprints = new ManifestationBlueprint[0];

        [Tooltip(
            "Automatically request configured views for available Ghosts in every Anchor. "
            + "Turning this off stops automatic requests; existing views remain until explicitly released.")]
        [SerializeField]
        private bool _automaticViews = true;
        [Tooltip(
            "Use buffering, extrapolation and smoothing only within this Realm's processing radius. "
            + "Farther Ghosts project their latest raw pose and remain subject to the separate view distance.")]
        [SerializeField]
        private bool _limitPoseProcessing;
        [Tooltip(
            "Positive processing radius in shared source units, or metres in Geographic space. Applies to every Anchor. "
            + "The followed reference retains its normal pose processing.")]
        [Min(0)]
        [SerializeField]
        private double _poseProcessingDistance = 1000;

        [Tooltip("Use a shared buffered playback strategy for timestamped poses.")]
        [SerializeField]
        private bool _bufferedPlayback;
        [Tooltip("Playback delay in seconds. Buffering absorbs packet jitter and adds latency.")]
        [Min(0)]
        [SerializeField]
        private float _playbackDelay = 0.1f;

        private readonly HashSet<AnchorSetup> _attachedAnchors = new HashSet<AnchorSetup>();
        private readonly HashSet<Kind> _realmViewKinds = new HashSet<Kind>();
        private readonly HashSet<MonoBehaviour> _configuredComponents = new HashSet<MonoBehaviour>();
        private Realm _realm;
        private IDisposable _automaticViewSubscription;
        private bool _appliedAutomaticViews;
        private double? _appliedPoseProcessingDistance;
        private bool _appliedBufferedPlayback;
        private float _appliedPlaybackDelay;
        private bool _starting;
        private bool _autoStartPending;
        private int _lifetime;

        /// <summary>Gets the owned realm, or null when this setup is stopped.</summary>
        /// <value>The isolated realm for this running setup; a later startup creates a new instance.</value>
        public Realm Realm
        {
            get
            {
                return _realm;
            }
        }

        private ManifestationBlueprint[] Blueprints
        {
            get
            {
                return _blueprints ?? new ManifestationBlueprint[0];
            }
        }

        private double? PoseProcessingDistance
        {
            get
            {
                return _limitPoseProcessing ? _poseProcessingDistance : (double?)null;
            }
        }

        /// <summary>Starts an isolated realm from the active child anchor and reference-frame settings.</summary>
        /// <remarks>
        /// Called automatically on the first Update after enabling in Play Mode, after providers have enabled. It may also be
        /// called explicitly while enabled.
        /// Each anchor's provider supplies a detached detector per start; component providers can reuse their detector.
        /// StopRealm or disabling releases the realm. A startup failure disposes the partially configured realm.
        /// </remarks>
        /// <exception cref="InvalidOperationException">
        /// The setup is disabled, already running, invalid, or stopped during source startup.
        /// </exception>
        public void StartRealm()
        {
            // Check the scene setup before callbacks can see a Realm that is not fully configured.
            _autoStartPending = false;
            if (!isActiveAndEnabled || _starting || _realm != null)
            {
                throw new InvalidOperationException("RealmSetup must be enabled and not already running.");
            }

            string error = GetConfigurationError();
            if (error != null)
            {
                throw new InvalidOperationException(error);
            }

            // Make the new Realm available before configuration so callbacks can find their owner.
            _starting = true;
            int lifetime = ++_lifetime;
            Realm realm = new Realm();
            _realm = realm;
            try
            {
                ReferenceFrameSetup.RefreshHost(this);
                SpatialRuntime spatial = SpatialSetup.For(realm);
                spatial.Timing.Playback = _bufferedPlayback ? new BufferedInterpolation(_playbackDelay) : null;
                spatial.ProcessingDistance = PoseProcessingDistance;
                _appliedPoseProcessingDistance = PoseProcessingDistance;
                _appliedBufferedPlayback = _bufferedPlayback;
                _appliedPlaybackDelay = _playbackDelay;
                _realmViewKinds.Clear();
                foreach (ManifestationBlueprint blueprint in Blueprints)
                {
                    realm.RegisterManifestationBlueprint(blueprint);
                    if (blueprint.HasManifestationPrefab)
                    {
                        _realmViewKinds.Add(blueprint.Kind);
                    }
                }

                // One Realm-wide subscription covers every Anchor and starts before sources
                // can publish. Reusing one policy avoids a query subscription per Anchor.
                ApplyAutomaticViews();
                // Prepare initializers before detectors publish their first roots.
                AttachActiveAnchors(realm, lifetime, false);

                if (_lifetime != lifetime || !isActiveAndEnabled || !ReferenceEquals(_realm, realm))
                {
                    throw new InvalidOperationException("RealmSetup stopped during source startup.");
                }
            }
            catch
            {
                // Undo only this startup attempt. A callback may already have replaced it with a new one.
                if (ReferenceEquals(_realm, realm))
                {
                    StopRealm();
                }
                else
                {
                    realm.Dispose();
                }

                throw;
            }
            finally
            {
                _starting = false;
            }
        }

        /// <summary>Stops this setup and disposes its realm, anchors, sources, ghosts, views and subscriptions.</summary>
        /// <remarks>
        /// Safe to call repeatedly. The prefab configuration stays in place for the next StartRealm call.
        /// Source providers and application-owned SDK clients remain application-owned.
        /// </remarks>
        public void StopRealm()
        {
            _autoStartPending = false;
            _lifetime++;
            // Clear the current Realm link before cleanup callbacks can stop or restart this setup.
            Realm realm = _realm;
            _realm = null;
            AnchorSetup[] attachments = new AnchorSetup[_attachedAnchors.Count];
            _attachedAnchors.CopyTo(attachments);
            _attachedAnchors.Clear();
            IDisposable automaticViews = _automaticViewSubscription;
            _automaticViewSubscription = null;
            _appliedAutomaticViews = false;
            _appliedPoseProcessingDistance = null;
            _appliedBufferedPlayback = false;
            _appliedPlaybackDelay = 0;
            _realmViewKinds.Clear();
            _configuredComponents.Clear();
            foreach (AnchorSetup setup in attachments)
            {
                if (setup != null)
                {
                    setup.Bind(null, null);
                }
            }

            // Clear all setup links before cleanup callbacks can inspect or reattach other scene objects.
            automaticViews?.Dispose();
            realm?.Dispose();
        }

        /// <summary>Checks authored settings and active anchor configurations before startup.</summary>
        /// <returns>A configuration error, or null when startup is valid.</returns>
        internal string GetConfigurationError()
        {
            string presentationError = GetPresentationError();
            if (presentationError != null)
            {
                return presentationError;
            }

            if (!SpatialMath.IsFinite(_playbackDelay) || _playbackDelay < 0)
            {
                return "RealmSetup playback delay must be finite and nonnegative.";
            }

            // Check all configured parts before attaching any source.
            HashSet<Kind> blueprintKinds = new HashSet<Kind>();
            ManifestationBlueprint[] blueprints = Blueprints;
            for (int index = 0; index < blueprints.Length; index++)
            {
                ManifestationBlueprint blueprint = blueprints[index];
                string entry = "RealmSetup manifestation blueprint at index " + index;
                if (blueprint == null)
                {
                    return entry + " is null. Assign a manifestation blueprint or remove the entry.";
                }

                string error = blueprint.GetConfigurationError();
                if (error != null)
                {
                    return entry + " ('" + blueprint.name + "'): " + error;
                }

                if (!blueprintKinds.Add(blueprint.Kind))
                {
                    return entry + " ('" + blueprint.name + "') duplicates kind '"
                        + blueprint.Kind.Id + "'. Assign one manifestation blueprint per kind.";
                }
            }

            foreach (ReferenceFrameSetup frameSetup in GetComponents<ReferenceFrameSetup>())
            {
                if (frameSetup.isActiveAndEnabled)
                {
                    string error = frameSetup.GetConfigurationError();
                    if (error != null)
                    {
                        return "RealmSetup reference frame: " + error;
                    }
                }
            }

            HashSet<string> ids = new HashSet<string>(StringComparer.Ordinal);
            AnchorSetup[] anchors = ActiveAnchors();
            foreach (AnchorSetup setup in anchors)
            {
                string error = setup.GetConfigurationError();
                if (error != null)
                {
                    return "RealmSetup anchor '" + setup.name + "': " + error;
                }

                if (!ids.Add(setup.Id))
                {
                    return "RealmSetup has duplicate anchor ID '" + setup.Id + "'.";
                }

                foreach (ReferenceFrameSetup anchorFrame in setup.GetComponents<ReferenceFrameSetup>())
                {
                    if (anchorFrame.isActiveAndEnabled)
                    {
                        string frameError = anchorFrame.GetConfigurationError();
                        if (frameError != null)
                        {
                            return "RealmSetup anchor reference frame '" + setup.name + "': " + frameError;
                        }
                    }
                }
            }

            return null;
        }

        /// <summary>Checks the live presentation settings owned by this setup.</summary>
        /// <returns>A configuration error, or null when the settings are valid.</returns>
        internal string GetPresentationError()
        {
            if ((PoseProcessingDistance.HasValue
                && (!SpatialMath.IsFinite(PoseProcessingDistance.Value) || PoseProcessingDistance.Value <= 0)))
            {
                return "The Realm pose processing distance must be positive and finite.";
            }

            return null;
        }

        /// <summary>Attaches a newly enabled anchor to the running realm.</summary>
        /// <param name="setup">The owned anchor setup.</param>
        internal void StartAnchor(AnchorSetup setup)
        {
            // Ignore old enable callbacks while starting, changing owners or attaching another source.
            Realm realm = _realm;
            if (realm == null || _starting || !isActiveAndEnabled || !setup.isActiveAndEnabled
                || !setup.WantsAttachment
                || setup.Owner() != this || setup.AttachmentOwner != null || _attachedAnchors.Contains(setup))
            {
                return;
            }

            string error = setup.GetConfigurationError();
            if (error != null)
            {
                throw new InvalidOperationException(error);
            }

            if (realm.ContainsAnchor(setup.Id))
            {
                throw new InvalidOperationException("RealmSetup has duplicate anchor ID '" + setup.Id + "'.");
            }

            int lifetime = _lifetime;
            _starting = true;
            try
            {
                AttachActiveAnchors(realm, lifetime, true);
            }
            finally
            {
                _starting = false;
            }
        }

        /// <summary>Detaches one anchor and releases its detector lifetime.</summary>
        /// <param name="setup">The previously attached setup.</param>
        internal void StopAnchor(AnchorSetup setup)
        {
            if (!_attachedAnchors.Remove(setup))
            {
                return;
            }

            Anchor anchor = setup.Anchor;
            setup.Bind(null, null);
            anchor?.Dispose();
        }

        private void ApplyPresentationSettings()
        {
            Realm realm = _realm;
            if (realm == null || realm.IsDisposed)
            {
                return;
            }

            // Apply only authored changes. Repaints and unrelated edits must preserve
            // direct changes made through the live Realm and ReferenceFrame APIs.
            double? processing = PoseProcessingDistance;
            if (_appliedPoseProcessingDistance != processing
                && (!processing.HasValue || (SpatialMath.IsFinite(processing.Value) && processing.Value > 0)))
            {
                SpatialSetup.For(realm).ProcessingDistance = processing;
                _appliedPoseProcessingDistance = processing;
            }

            if ((_appliedBufferedPlayback != _bufferedPlayback || _appliedPlaybackDelay != _playbackDelay)
                && SpatialMath.IsFinite(_playbackDelay) && _playbackDelay >= 0)
            {
                SpatialSetup.For(realm).Timing.Playback = _bufferedPlayback ? new BufferedInterpolation(_playbackDelay) : null;
                _appliedBufferedPlayback = _bufferedPlayback;
                _appliedPlaybackDelay = _playbackDelay;
            }

            ApplyAutomaticViews();
        }

        private void ApplyAutomaticViews()
        {
            if (_appliedAutomaticViews == _automaticViews)
            {
                return;
            }

            _appliedAutomaticViews = _automaticViews;
            IDisposable previous = _automaticViewSubscription;
            _automaticViewSubscription = null;
            previous?.Dispose();
            if (!_automaticViews)
            {
                return;
            }

            Realm realm = _realm;
            int lifetime = _lifetime;
            // Replay available roots when enabled, then observe future arrivals once
            // for the whole Realm. Turning off does not cancel existing view requests.
            IDisposable subscription = realm.Query().OnAvailable(ghost =>
            {
                if (_automaticViews && _lifetime == lifetime && ReferenceEquals(_realm, realm)
                    && _realmViewKinds.Contains(ghost.Key.Kind))
                {
                    realm.Manifest(ghost);
                }
            });

            // A view's application callback can stop or replace this setup during replay.
            if (_lifetime == lifetime && ReferenceEquals(_realm, realm) && _automaticViews)
            {
                _automaticViewSubscription = subscription;
            }
            else
            {
                subscription.Dispose();
            }
        }

        private void AttachActiveAnchors(Realm realm, int lifetime, bool validate)
        {
            bool attached;
            do
            {
                // A detector callback can enable another anchor or configurator before its next attachment.
                ConfigurePresenceInitializers(realm, lifetime);
                attached = false;
                foreach (AnchorSetup candidate in ActiveAnchors())
                {
                    if (candidate != null && candidate.isActiveAndEnabled
                        && candidate.WantsAttachment && candidate.Owner() == this
                        && candidate.AttachmentOwner == null && !_attachedAnchors.Contains(candidate))
                    {
                        AttachAnchor(candidate, realm, lifetime, validate);
                        attached = true;
                        break;
                    }
                }
            }
            while (attached);
        }

        private void ConfigurePresenceInitializers(Realm realm, int lifetime)
        {
            // Mark each configurator before calling it, so another scan from a callback cannot run it twice.
            bool configured;
            do
            {
                configured = false;
                MonoBehaviour[] components = GetComponentsInChildren<MonoBehaviour>(true);
                foreach (MonoBehaviour component in components)
                {
                    if (component == null || !component.enabled || !component.gameObject.activeInHierarchy
                        || component.GetComponentInParent<RealmSetup>() != this)
                    {
                        continue;
                    }

                    IRealmConfigurator configurator = component as IRealmConfigurator;
                    if (configurator == null || !_configuredComponents.Add(component))
                    {
                        continue;
                    }

                    try
                    {
                        configurator.ConfigureRealm(realm);
                    }
                    catch
                    {
                        _configuredComponents.Remove(component);
                        throw;
                    }

                    if (_lifetime != lifetime || !isActiveAndEnabled || !ReferenceEquals(_realm, realm))
                    {
                        throw new InvalidOperationException("RealmSetup stopped during configuration.");
                    }

                    configured = true;
                }
            }
            // A configurator can enable another component; rescan until all active configurators have run.
            while (configured);
        }

        private void AttachAnchor(AnchorSetup setup, Realm realm, int lifetime, bool validate)
        {
            // If any attachment step fails, undo provider creation and detector startup together.
            Anchor anchor = null;
            try
            {
                if (validate)
                {
                    string error = setup.GetConfigurationError();
                    if (error != null)
                    {
                        throw new InvalidOperationException(error);
                    }
                }

                if (realm.ContainsAnchor(setup.Id))
                {
                    throw new InvalidOperationException("RealmSetup has duplicate anchor ID '" + setup.Id + "'.");
                }

                // Set the scene owner and initializers before a detector can report its first entity.
                anchor = realm.GetOrCreateAnchor(setup.Id, setup.transform);
                setup.Bind(anchor, this);
                ReferenceFrameSetup.RefreshHost(setup);
                SpatialSetup.Synchronize(realm);
                GhostInitializer initializer = setup.GetComponent<GhostInitializer>();
                if (initializer != null && initializer.enabled)
                {
                    anchor.SetGhostInitializer(initializer);
                }
                // Save the owner before OnStart can disable or move the setup and trigger cleanup.
                _attachedAnchors.Add(setup);
                PresenceDetector source = setup.CreateDetectorProvider().CreateDetector();
                if (source == null)
                {
                    throw new InvalidOperationException("AnchorSetup detector provider returned null.");
                }

                anchor.AddDetector(source);
                if (_lifetime != lifetime || !setup.isActiveAndEnabled || !isActiveAndEnabled
                    || !ReferenceEquals(_realm, realm) || !ReferenceEquals(setup.Anchor, anchor))
                {
                    throw new InvalidOperationException("RealmSetup stopped during source startup.");
                }
            }
            catch
            {
                if (ReferenceEquals(setup.Anchor, anchor) && _attachedAnchors.Contains(setup))
                {
                    StopAnchor(setup);
                }
                else
                {
                    if (ReferenceEquals(setup.Anchor, anchor))
                    {
                        setup.Bind(null, null);
                    }

                    anchor?.Dispose();
                }

                throw;
            }
        }

        private AnchorSetup[] ActiveAnchors()
        {
            // Collect active anchors owned by this setup. Leave anchors under nested Realms with their own owners.
            AnchorSetup[] candidates = GetComponentsInChildren<AnchorSetup>(true);
            List<AnchorSetup> anchors = new List<AnchorSetup>(candidates.Length);
            foreach (AnchorSetup candidate in candidates)
            {
                if (candidate != null && candidate.isActiveAndEnabled && candidate.WantsAttachment && candidate.Owner() == this
                    && (candidate.AttachmentOwner == null || candidate.AttachmentOwner == this))
                {
                    anchors.Add(candidate);
                }
            }

            return anchors.ToArray();
        }

        private void OnEnable()
        {
            _autoStartPending = Application.isPlaying;
        }

        private void Update()
        {
            // Wait until providers are enabled before starting automatically. Update only this setup's Realm.
            if (_autoStartPending)
            {
                StartRealm();
            }

            Realm realm = _realm;
            if (realm != null)
            {
                ApplyPresentationSettings();
                if (ReferenceEquals(_realm, realm) && !realm.IsDisposed)
                {
                    realm.Update();
                }
            }
        }

        private void OnDisable()
        {
            _autoStartPending = false;
            StopRealm();
        }

        private void OnDestroy()
        {
            StopRealm();
        }
    }
}
