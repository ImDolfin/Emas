using System;
using UnityEngine;

namespace Emas
{
    /// <summary>Registers a reference frame on one colocated Realm or Anchor setup.</summary>
    /// <remarks>Disable removes only the frame registration; tracked identities and source bindings remain.</remarks>
    [AddComponentMenu("Emas/Reference Frame")]
    public sealed class ReferenceFrameSetup : MonoBehaviour
    {
        [Tooltip(
            "Automatic selects Realm Setup when present, otherwise Anchor Setup. "
            + "Choose Anchor to frame a colocated Anchor separately.")]
        [SerializeField] private ReferenceFrameTarget _target;
        [SerializeField] private ReferenceSpace _referenceSpace;
        [SerializeField] private CoordinateSystem _coordinates = CoordinateSystem.Unity;
        [SerializeField] private GeoPosition _geographicPosition;
        [SerializeField] private Double3 _position;
        [SerializeField] private Quaternion _rotation = Quaternion.identity;
        [SerializeField] private Vector3 _unityPosition;
        [SerializeField] private Quaternion _unityRotation = Quaternion.identity;
        [SerializeField] private bool _followRotation = true;
        [SerializeField] private bool _limitDistance;
        [SerializeField] private double _maxDistance = 5000;
        [SerializeField] private bool _followGhost;
        [SerializeField] private string _referenceAnchorId;
        [SerializeField] private Kind _referenceKind;
        [SerializeField] private string _referenceEntityId;
        private ReferenceFrame _frame;
        private Realm _boundRealm;
        private Anchor _boundAnchor;
        private ISpatialSource _appliedSource;
        private bool _applied;
        private ReferenceSpace _appliedSpace;
        private CoordinateSystem _appliedCoordinates;
        private GeoPosition _appliedGeography;
        private Double3 _appliedPosition;
        private Quaternion _appliedRotation;
        private Vector3 _appliedUnityPosition;
        private Quaternion _appliedUnityRotation;
        private bool _appliedFollowRotation;
        private bool _appliedLimit;
        private double _appliedDistance;
        private bool _appliedFollow;
        private string _appliedAnchor;
        private Kind _appliedKind;
        private string _appliedEntity;

        /// <summary>Gets the live editable frame definition.</summary>
        /// <value>The component's definition, created lazily and preserved while disabled.</value>
        public ReferenceFrame Frame
        {
            get
            {
                if (_frame == null)
                {
                    _frame = new ReferenceFrame();
                    ApplySettings(true);
                }
                return _frame;
            }
        }

        /// <summary>Checks the colocated host and authored frame values.</summary>
        /// <returns>A configuration error, or null when the component can register.</returns>
        public string GetConfigurationError()
        {
            Component host = Host();
            if (host == null)
            {
                return "ReferenceFrameSetup requires its selected RealmSetup or AnchorSetup on the same GameObject.";
            }
            foreach (ReferenceFrameSetup other in GetComponents<ReferenceFrameSetup>())
            {
                if (other != this && enabled && other.enabled && ReferenceEquals(other.Host(), host))
                {
                    return "Each host supports one enabled ReferenceFrameSetup. Select distinct Realm and Anchor targets.";
                }
            }
            string axes = _coordinates.GetConfigurationError();
            if (axes != null)
            {
                return axes;
            }
            if (_limitDistance && (!SpatialMath.IsFinite(_maxDistance) || _maxDistance <= 0))
            {
                return "Reference-frame distance must be positive and finite.";
            }
            if (_followGhost && !string.IsNullOrEmpty(_referenceEntityId)
                && (string.IsNullOrEmpty(_referenceAnchorId) || !_referenceKind.IsValid))
            {
                return "A followed source requires Anchor, Kind and entity identity.";
            }
            try
            {
                ReferenceFrame validation = new ReferenceFrame
                {
                    Space = _referenceSpace,
                    Coordinates = _coordinates,
                    Rotation = _rotation,
                    UnityPosition = _unityPosition,
                    UnityRotation = _unityRotation
                };
                if (!_followGhost)
                {
                    if (_referenceSpace == ReferenceSpace.Geographic)
                    {
                        validation.GeographicPosition = _geographicPosition;
                    }
                    else
                    {
                        validation.Position = _position;
                    }
                }
            }
            catch (ArgumentException exception)
            {
                return exception.Message;
            }
            return null;
        }

        /// <summary>Rebinds a newly created host before its detectors start.</summary>
        /// <param name="host">The setup component whose runtime host changed.</param>
        internal static void RefreshHost(Component host)
        {
            foreach (ReferenceFrameSetup setup in host.GetComponents<ReferenceFrameSetup>())
            {
                if (setup.isActiveAndEnabled && ReferenceEquals(setup.Host(), host))
                {
                    setup.BindHost();
                }
            }
        }

        private void OnEnable()
        {
            BindHost();
        }

        private void OnDisable()
        {
            UnbindHost();
        }

        private void OnDestroy()
        {
            UnbindHost();
        }

        private void Update()
        {
            BindHost();
            if (_frame != null)
            {
                ApplySettings(false);
            }
        }

        private void BindHost()
        {
            Component host = Host();
            RealmSetup realmSetup = host as RealmSetup;
            AnchorSetup anchorSetup = host as AnchorSetup;
            Anchor anchor = anchorSetup != null ? anchorSetup.Anchor : null;
            Realm realm = realmSetup != null ? realmSetup.Realm : anchor != null ? anchor.Realm : null;
            if (realm == null || realm.IsDisposed || (anchorSetup != null && anchor == null))
            {
                UnbindHost();
                return;
            }
            string error = GetConfigurationError();
            if (error != null)
            {
                throw new InvalidOperationException(error);
            }
            if (ReferenceEquals(_boundRealm, realm) && ReferenceEquals(_boundAnchor, anchor))
            {
                return;
            }
            UnbindHost();
            _boundRealm = realm;
            _boundAnchor = anchor;
            ReferenceFrame frame = Frame;
            ApplySettings(false);
            // Replace only the authored resolver; application source overrides keep their own lifetime.
            if (_followGhost && !string.IsNullOrEmpty(_referenceEntityId)
                && ReferenceEquals(frame.Source, _appliedSource))
            {
                _appliedSource = SpatialSetup.Source(realm, new Key(_referenceAnchorId, _referenceKind, _referenceEntityId));
                frame.Source = _appliedSource;
            }
            if (anchor != null)
            {
                anchor.ReferenceFrame = frame;
            }
            else
            {
                realm.ReferenceFrame = frame;
            }
            SpatialSetup.Synchronize(realm);
        }

        private Component Host()
        {
            switch (_target)
            {
                case ReferenceFrameTarget.Automatic:
                    RealmSetup realm = GetComponent<RealmSetup>();
                    return realm != null ? (Component)realm : GetComponent<AnchorSetup>();
                case ReferenceFrameTarget.Realm:
                    return GetComponent<RealmSetup>();
                case ReferenceFrameTarget.Anchor:
                    return GetComponent<AnchorSetup>();
                default:
                    return null;
            }
        }

        private void UnbindHost()
        {
            Realm realm = _boundRealm;
            Anchor anchor = _boundAnchor;
            _boundRealm = null;
            _boundAnchor = null;
            if (realm == null || realm.IsDisposed)
            {
                return;
            }
            if (anchor != null)
            {
                if (!anchor.IsDisposed && ReferenceEquals(anchor.ReferenceFrame, _frame))
                {
                    anchor.ReferenceFrame = null;
                }
            }
            else if (ReferenceEquals(realm.ReferenceFrame, _frame))
            {
                realm.ReferenceFrame = null;
            }
            SpatialSetup.Synchronize(realm);
        }

        private void ApplySettings(bool force)
        {
            ReferenceFrame frame = _frame;
            if (frame == null)
            {
                return;
            }
            bool initial = force || !_applied;
            if (initial || _appliedSpace != _referenceSpace)
            {
                if (_referenceSpace == ReferenceSpace.Geographic && frame.HasPosition)
                {
                    frame.Position = _geographicPosition.ToEarthCentered();
                }
                frame.Space = _referenceSpace;
            }
            if (initial || _appliedCoordinates.Right != _coordinates.Right || _appliedCoordinates.Up != _coordinates.Up
                || _appliedCoordinates.Forward != _coordinates.Forward)
            {
                frame.Coordinates = _coordinates;
            }
            if (!_followGhost && (initial || _appliedSpace != _referenceSpace || _appliedPosition != _position
                || !_appliedGeography.Equals(_geographicPosition)))
            {
                if (_referenceSpace == ReferenceSpace.Geographic)
                {
                    frame.GeographicPosition = _geographicPosition;
                }
                else
                {
                    frame.Position = _position;
                }
            }
            if (initial || !_appliedRotation.Equals(_rotation))
            {
                frame.Rotation = _rotation;
            }
            if (initial || !_appliedUnityPosition.Equals(_unityPosition))
            {
                frame.UnityPosition = _unityPosition;
            }
            if (initial || !_appliedUnityRotation.Equals(_unityRotation))
            {
                frame.UnityRotation = _unityRotation;
            }
            if (initial || _appliedFollowRotation != _followRotation)
            {
                frame.FollowRotation = _followRotation;
            }
            if (initial || _appliedLimit != _limitDistance || _appliedDistance != _maxDistance)
            {
                frame.MaxDistance = _limitDistance ? _maxDistance : (double?)null;
            }
            if (_boundRealm != null && (initial || _appliedFollow != _followGhost || _appliedAnchor != _referenceAnchorId
                || _appliedKind != _referenceKind || _appliedEntity != _referenceEntityId))
            {
                _appliedSource = _followGhost && !string.IsNullOrEmpty(_referenceEntityId)
                    ? SpatialSetup.Source(_boundRealm, new Key(_referenceAnchorId, _referenceKind, _referenceEntityId)) : null;
                frame.Source = _appliedSource;
            }
            _applied = true;
            _appliedSpace = _referenceSpace;
            _appliedCoordinates = _coordinates;
            _appliedGeography = _geographicPosition;
            _appliedPosition = _position;
            _appliedRotation = _rotation;
            _appliedUnityPosition = _unityPosition;
            _appliedUnityRotation = _unityRotation;
            _appliedFollowRotation = _followRotation;
            _appliedLimit = _limitDistance;
            _appliedDistance = _maxDistance;
            _appliedFollow = _followGhost;
            _appliedAnchor = _referenceAnchorId;
            _appliedKind = _referenceKind;
            _appliedEntity = _referenceEntityId;
        }
    }
}
