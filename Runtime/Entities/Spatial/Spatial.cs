using System;
using System.Collections.Generic;
using UnityEngine;
using Channel = Emas.SpatialInputUpdate.Channel;
using Representation = Emas.SpatialInputUpdate.Representation;

namespace Emas
{
    /// <summary>Stores source pose and motion observations for composed spatial presentation.</summary>
    /// <remarks>
    /// Place on the Ghost root. While enabled, realm projection owns its world pose; disable to release placement
    /// and range suppression. Setters retain raw double-precision input for the next projection. Timed channels
    /// share one SDK clock and reject older or duplicate samples independently. With Realm processing active, getters
    /// return the latest completed raw observation. Optional Smoothing and Extrapolation modify presentation only.
    /// Repeating identical untimed pose input retains its observation age. Supply SDK timestamps for fresh stationary data.
    /// </remarks>
    [DisallowMultipleComponent]
    [AddComponentMenu("Emas/Spatial")]
    public sealed class Spatial : MonoBehaviour
    {
        private const long PassiveReadVersion = 0;
        private const int MaximumPendingUpdates = 640;
        private const int ContextSlotCount = 8;
        private static readonly Comparison<SpatialInputUpdate> _compareUpdates = CompareUpdates;

        private readonly SpatialInputUpdate[] _retained = new SpatialInputUpdate[(int)Channel.Count];
        private readonly SpatialInputUpdate[] _retainedContexts = new SpatialInputUpdate[ContextSlotCount];
        private readonly SpatialInputUpdate[] _positionTransitions = new SpatialInputUpdate[2];
        private readonly SpatialInputBasisState _inputBasis = new SpatialInputBasisState();
        private readonly List<SpatialInputUpdate> _updates = new List<SpatialInputUpdate>();
        private readonly List<Filter> _componentFilters = new List<Filter>();
        private readonly List<SpatialFilterSettings> _lastFilters = new List<SpatialFilterSettings>();
        private readonly PresentationSuppression _suppression = new PresentationSuppression();
        private SpatialProcessingState _immediateState;
        private SpatialInputPacket _immediatePacket;
        private SpatialObservation _observation;
        private long _revision;
        private long _processingRevision;
        private bool _deferred;
        private bool _hasCompletedInput;
        private long _capturedVersion;
        private long _completedVersion;
        private bool _rangeResetPending;
        private IExtrapolationStrategy _lastStrategy;
        private SpatialStrategySettings _lastStrategySettings;
        private float _lastPredictionLimit;
        private int _strategyRevision;
        private double _receiptOffset;
        private Func<bool> _compositionIsCurrent;
        private Key? _attachedTo;
        private Vector3 _attachmentPosition;
        private Quaternion _attachmentRotation = Quaternion.identity;
        private Ghost _ghost;
        private Extrapolation _extrapolation;
        private ITimeSource _timeSource = UnityTimeSource.Default;
        private SpatialInputContext _inputContext = SpatialInputContext.Identity;
        private bool _contextInitialized;
        private bool _explicitContext;
        private Func<SpatialSource, Pose?> _observedPose;

        /// <summary>Gets the latest accepted position sample time, or null for arrival-timed input.</summary>
        /// <value>
        /// The original SDK timestamp for the stored position; null before timed input or after a spatial clock reset.
        /// </value>
        public Timestamp? PositionTime => _observation.PositionTime;

        /// <summary>Gets the latest accepted orientation sample time, or null for untimestamped input.</summary>
        /// <value>
        /// The original SDK timestamp for the stored rotation; null before timed input or after a spatial clock reset.
        /// </value>
        public Timestamp? RotationTime => _observation.RotationTime;

        /// <summary>
        /// Gets the last Cartesian source position or absolute ECEF metres after geographic/ECEF input; valid after HasPosition
        /// is true.
        /// </summary>
        /// <value>The raw accepted position, unaffected by extrapolation, smoothing or the projected Unity transform.</value>
        public Double3 Position
        {
            get
            {
                return _observation.Position.GetValueOrDefault();
            }
        }

        /// <summary>Gets the last normalized quaternion in RotationSpace; meaningful after HasRotation becomes true.</summary>
        /// <value>The raw accepted orientation, unaffected by smoothing or reference-frame alignment.</value>
        public Quaternion Rotation
        {
            get
            {
                return _observation.Rotation ?? Quaternion.identity;
            }
        }

        /// <summary>Gets the basis of Rotation: configured source axes, local east/up/north, or body-to-ECEF.</summary>
        /// <value>The representation selected by the last accepted rotation setter.</value>
        public RotationSpace RotationSpace => _observation.RotationSpace;

        /// <summary>Gets whether a Cartesian or geographic position has been supplied.</summary>
        /// <value>True after the first accepted position input; remains true while attached or temporarily unavailable.</value>
        public bool HasPosition
        {
            get
            {
                return _observation.Position.HasValue;
            }
        }

        /// <summary>Gets whether absolute source orientation has been supplied.</summary>
        /// <value>True after the first accepted rotation input, independently of position availability.</value>
        /// <remarks>Filters can supply presentation orientation separately, without changing this raw-input flag.</remarks>
        public bool HasRotation
        {
            get
            {
                return _observation.Rotation.HasValue;
            }
        }

        /// <summary>Gets whether the last projection permits presentation, independently of source availability.</summary>
        /// <value>
        /// True when spatial presentation is permitted; initially true until the first projection evaluates this root.
        /// </value>
        /// <remarks>
        /// Outside range or before the first position/reference, renderers and colliders are suppressed while
        /// the ghost remains active and queryable. Originally enabled components are restored on return.
        /// False also covers coordinates that cannot be projected to finite Unity floats and attachments awaiting a presentable
        /// parent.
        /// </remarks>
        public bool IsInRange
        {
            get
            {
                return _suppression.IsInRange;
            }
        }

        /// <summary>Gets the requested attachment parent, including while it is missing or cannot be presented.</summary>
        /// <value>The same-realm parent identity, or null when absolute pose projection is selected.</value>
        public Key? AttachedTo => _attachedTo;

        /// <summary>
        /// Gets the last supplied Cartesian velocity or ECEF metres per second, also available to Smoothing with extrapolation
        /// disabled.
        /// </summary>
        /// <value>
        /// The accepted SDK velocity, meaningful while <see cref="HasVelocity"/> is true; estimated velocity is not exposed
        /// here.
        /// </value>
        public Double3 Velocity => _observation.Velocity.GetValueOrDefault();

        /// <summary>Gets whether SDK velocity is available; otherwise timestamped positions may estimate it.</summary>
        /// <value>True after a velocity setter accepts a sample, until supplied velocity is cleared.</value>
        public bool HasVelocity => _observation.Velocity.HasValue;

        /// <summary>Gets the last supplied Cartesian acceleration or ECEF metres per second squared.</summary>
        /// <value>The accepted SDK linear acceleration, meaningful while <see cref="HasAcceleration"/> is true.</value>
        public Double3 Acceleration => _observation.Acceleration.GetValueOrDefault();

        /// <summary>Gets whether optional SDK linear acceleration is available.</summary>
        /// <value>True after an acceleration setter accepts a sample, until acceleration is cleared.</value>
        public bool HasAcceleration => _observation.Acceleration.HasValue;

        /// <summary>Gets the accepted angular velocity in radians per second.</summary>
        /// <value>
        /// Converted Unity-body quaternion rates or right-handed ECEF XYZ rates; meaningful while HasAngularVelocity is true.
        /// </value>
        /// <remarks>Body input uses X right, Y up and Z forward with Quaternion.AngleAxis signs; default aircraft input becomes
        /// (-pitch rate, yaw rate, -roll rate). Geographic ENU input is converted to ECEF. These are angular vectors, not
        /// Euler-angle derivatives.</remarks>
        public Double3 AngularVelocity => _observation.AngularVelocity.GetValueOrDefault();

        /// <summary>Gets whether optional SDK angular velocity is available for orientation extrapolation.</summary>
        /// <value>True after an angular velocity setter accepts a sample, until the channel is cleared.</value>
        public bool HasAngularVelocity => _observation.AngularVelocity.HasValue;

        /// <summary>Gets or explicitly declares the coordinate basis of future observations.</summary>
        /// <value>
        /// Input space, axes and an optional frame-local registration. Explicit assignment reinterprets retained data.
        /// </value>
        /// <remarks>Origin and axis-mapping edits retain history. A shared/local or incompatible position-space change
        /// excludes earlier observations from processing until compatible input arrives; raw getters retain those SDK
        /// values.</remarks>
        public SpatialInputContext InputContext
        {
            get => new SpatialInputContext(_inputContext.Basis,
                HasPosition || HasRotation ? _observation.Source.Context.Space : _inputContext.Space,
                _inputContext.Coordinates, _inputContext.FrameId, _observation.Source.Context.Version);
            set
            {
                _explicitContext = true;
                ConfigureInput(value, true);
            }
        }

        /// <summary>Gets the supplied local attachment translation.</summary>
        /// <value>Unity local distance units.</value>
        internal Double3 AttachmentPosition => new Double3(_attachmentPosition.x, _attachmentPosition.y, _attachmentPosition.z);

        /// <summary>Gets the supplied local attachment orientation.</summary>
        /// <value>The normalized local offset quaternion.</value>
        internal Quaternion AttachmentRotation => _attachmentRotation;

        /// <summary>Gets the latest captured input or control configuration revision.</summary>
        internal long ProcessingRevision => _processingRevision;

        /// <summary>Gets whether initial or recovered activation is waiting for its source's first completion.</summary>
        internal bool IsWaitingForProcessing => _deferred
            && (!_hasCompletedInput || _completedVersion != _capturedVersion);

        /// <summary>Gets whether completed presentation used direct observation data.</summary>
        internal bool IsPoseProcessingBypassed => _observation.IsDirect;

        /// <summary>Gets the optional prediction component on the main thread.</summary>
        internal Extrapolation Extrapolation
        {
            get
            {
                // Unity's null check also detects destruction. Do not cache absence,
                // since a processing component can be added after this root is active.
                if (_extrapolation == null)
                {
                    _extrapolation = GetComponent<Extrapolation>();
                }

                return _extrapolation;
            }
        }

        /// <summary>Gets the tracking root that owns this component.</summary>
        internal Ghost Ghost
        {
            get
            {
                // A root's Ghost is unique. Resolve lazily because data can arrive before activation.
                if (_ghost == null)
                {
                    _ghost = GetComponent<Ghost>();
                }

                return _ghost;
            }
        }

        private SpatialProcessingState ImmediateState => _immediateState ?? (_immediateState = new SpatialProcessingState());

        /// <summary>
        /// Projects the latest accepted absolute observation into Unity world space without prediction or smoothing.
        /// </summary>
        /// <param name="pose">
        /// The observed Unity pose on success; identity rotation when no attitude has been received. Undefined on failure.
        /// </param>
        /// <returns>
        /// True when this Spatial belongs to a tracked Ghost and its observation can be projected through the current reference
        /// and range limit.
        /// </returns>
        /// <remarks>
        /// Call on Unity's main thread after the Realm update to compare with the presented transform. Uses the cached,
        /// potentially predicted or smoothed reference, including for the followed Ghost itself. Position and rotation
        /// retain their independent observation times. Reads never advance playback, prediction or filters, and retain
        /// absolute input while attached or disabled. Returns false for missing position/reference or incompatible coordinates.
        /// </remarks>
        public bool TryGetObservedUnityPose(out Pose pose)
        {
            pose = default(Pose);
            if (_observedPose == null || !HasPosition)
            {
                return false;
            }
            Pose? observed = _observedPose(CaptureSource(PassiveReadVersion, false));
            if (!observed.HasValue)
            {
                return false;
            }
            pose = observed.Value;
            return true;
        }

        /// <summary>
        /// Resets smoothing, estimated extrapolation and live-tuning transitions after an intentional discontinuity.
        /// </summary>
        /// <remarks>Retains raw pose, supplied motion and component settings. Clears pose playback history and seeds
        /// it with the current observation. Supply the new pose before calling this.</remarks>
        public void ResetPresentation()
        {
            StageControl(Channel.ResetPresentation);
        }

        /// <summary>Attaches to a same-realm entity at a Unity-local position offset with no relative rotation.</summary>
        /// <param name="parent">The complete parent identity; the entity may be discovered later.</param>
        /// <param name="localPosition">Finite offset in Unity units: X right, Y up and Z forward.</param>
        /// <remarks>Equivalent to Attach(parent, localPosition, Quaternion.identity).</remarks>
        /// <exception cref="ArgumentException">The parent identity is incomplete or identifies this Ghost.</exception>
        /// <exception cref="ArgumentOutOfRangeException">An offset coordinate is not finite.</exception>
        public void Attach(Key parent, Vector3 localPosition)
        {
            Attach(parent, localPosition, Quaternion.identity);
        }

        /// <summary>
        /// Uses a same-realm parent's projected pose and a Unity-local offset instead of the cached absolute pose.
        /// </summary>
        /// <param name="parent">The complete parent identity; the entity may be discovered later.</param>
        /// <param name="localPosition">
        /// Finite offset in Unity units: X right, Y up and Z forward. Parent scale is ignored.
        /// </param>
        /// <param name="localRotation">
        /// Finite nonzero relative quaternion in Unity local axes; normalized before storage.
        /// </param>
        /// <remarks>
        /// Applies on the next realm projection while Spatial is enabled. Attach again to change the parent or offsets.
        /// Processing resets only when entering attachment; repeated attached updates only store the local binding.
        /// Missing, unavailable, hidden or cyclic parents suppress presentation without removing this entity or its attachment.
        /// Parent arrival or recovery resolves the attachment automatically. Absolute setters continue caching data for Detach.
        /// </remarks>
        /// <exception cref="ArgumentException">The parent identity is incomplete or identifies this Ghost.</exception>
        /// <exception cref="ArgumentOutOfRangeException">
        /// An offset or quaternion component is nonfinite, or the relative quaternion has zero length.
        /// </exception>
        public void Attach(Key parent, Vector3 localPosition, Quaternion localRotation)
        {
            if (string.IsNullOrEmpty(parent.AnchorId) || !parent.Kind.IsValid || string.IsNullOrEmpty(parent.EntityId))
            {
                throw new ArgumentException("An attachment parent requires an Anchor, Kind and entity ID.", nameof(parent));
            }

            Ghost ghost = Ghost;
            if (ghost != null && ghost.Key == parent)
            {
                throw new ArgumentException("An entity cannot attach to itself.", nameof(parent));
            }

            if (!SpatialMath.IsFinite(localPosition))
            {
                throw new ArgumentOutOfRangeException(nameof(localPosition), "The attachment position must be finite.");
            }

            // Validate every input before storing it. A bound root never prepares its
            // own pose, so local binding updates need no repeated history/filter reset.
            Quaternion rotation = SpatialMath.NormalizeRotation(localRotation, nameof(localRotation));
            bool enteringAttachment = !_attachedTo.HasValue;
            bool bindingChanged = enteringAttachment || _attachedTo.Value != parent || !_attachmentPosition.Equals(localPosition)
                || !_attachmentRotation.Equals(rotation);
            _attachedTo = parent;
            _attachmentPosition = localPosition;
            _attachmentRotation = rotation;
            if (bindingChanged && !enteringAttachment)
            {
                _processingRevision++;
            }
            if (enteringAttachment)
            {
                ResetPresentation();
            }
        }

        /// <summary>
        /// Clears the attachment so the next realm projection uses the latest cached absolute position and rotation.
        /// </summary>
        /// <remarks>
        /// Safe while waiting for a parent or already detached. Does not synthesize an absolute pose from the attachment;
        /// publish a current SDK pose before detaching for a continuous handoff. Missing absolute position suppresses
        /// presentation.
        /// </remarks>
        public void Detach()
        {
            if (_attachedTo.HasValue)
            {
                _attachedTo = null;
                ResetPresentation();
            }
        }

        /// <summary>Supplies a shared Cartesian position in ReferenceFrame.Coordinates without changing rotation.</summary>
        /// <param name="position">Finite source XYZ coordinates in the Cartesian world's shared units.</param>
        /// <param name="sampleTime">Optional SDK observation time; duplicate or older timed positions are ignored.</param>
        /// <remarks>Use with Cartesian space, or without a reference. Stores input for the next realm projection.</remarks>
        /// <exception cref="System.ArgumentOutOfRangeException">An input coordinate is not finite.</exception>
        public void SetCartesianPosition(Double3 position, Timestamp? sampleTime = null)
        {
            StageVector(Channel.Position, position, sampleTime, Representation.Source, nameof(position));
        }

        /// <summary>Supplies absolute ECEF XYZ metres for a Geographic reference, independently of attitude.</summary>
        /// <param name="position">
        /// Finite Earth-centered, Earth-fixed coordinates in metres, not latitude/longitude/height.
        /// </param>
        /// <param name="sampleTime">Optional SDK observation time; duplicate or older timed positions are ignored.</param>
        /// <remarks>Stores input for the next projection. No conversion through ReferenceFrame.Coordinates is applied.</remarks>
        /// <exception cref="System.ArgumentOutOfRangeException">An input coordinate is not finite.</exception>
        public void SetEarthCenteredPosition(Double3 position, Timestamp? sampleTime = null)
        {
            StageVector(Channel.Position, position, sampleTime, Representation.EarthCentered, nameof(position));
        }

        /// <summary>Supplies a WGS84 position, storing ECEF metres for use with a Geographic reference.</summary>
        /// <param name="position">The WGS84 position with ellipsoidal height in metres.</param>
        /// <param name="sampleTime">Optional SDK observation time; duplicate or older timed positions are ignored.</param>
        /// <remarks>
        /// Requires Geographic projection. Retains attitude; local geographic attitude follows the new tangent plane.
        /// </remarks>
        /// <exception cref="ArgumentOutOfRangeException">
        /// The geographic input is invalid or conversion produces nonfinite ECEF coordinates.
        /// </exception>
        public void SetGeographicPosition(GeoPosition position, Timestamp? sampleTime = null)
        {
            position.Validate();
            Stage(Channel.Position, Representation.Geographic, sampleTime, geographic: position);
        }

        /// <summary>
        /// Supplies orientation without changing position. In Geographic space, use local tangent attitude
        /// in ReferenceFrame.Coordinates; otherwise use the shared Cartesian frame.
        /// </summary>
        /// <param name="rotation">The finite nonzero source quaternion; normalized before storage.</param>
        /// <param name="sampleTime">Optional SDK observation time; duplicate or older timed orientations are ignored.</param>
        /// <remarks>
        /// Sets RotationSpace to Source. Position remains unchanged; use SetGeographicRotation for named angles.
        /// </remarks>
        /// <exception cref="System.ArgumentOutOfRangeException">The quaternion is not finite or has zero length.</exception>
        public void SetSourceRotation(Quaternion rotation, Timestamp? sampleTime = null)
        {
            ValidateQuaternion(rotation);
            Stage(Channel.Rotation, Representation.Source, sampleTime, rotation: rotation);
        }

        /// <summary>Supplies local geographic yaw, pitch and roll in degrees for a Geographic reference.</summary>
        /// <param name="yawDegrees">Heading clockwise from true north about local up.</param>
        /// <param name="pitchDegrees">Nose-up pitch about the heading's body-right axis.</param>
        /// <param name="rollDegrees">Right-wing-down bank about the pitched body's forward axis.</param>
        /// <param name="sampleTime">Optional SDK observation time; duplicate or older timed orientations are ignored.</param>
        /// <remarks>
        /// Intrinsic yaw, then pitch, then roll; zero faces north with model +Z forward and +Y up.
        /// Stores a normalized east/up/north quaternion with RotationSpace.Geographic, independently of Coordinates.
        /// Angles wrap modulo 360 before float conversion. Position can arrive later; moving it preserves this local attitude.
        /// </remarks>
        /// <exception cref="System.ArgumentOutOfRangeException">An angle is not finite.</exception>
        public void SetGeographicRotation(
            double yawDegrees, double pitchDegrees, double rollDegrees, Timestamp? sampleTime = null)
        {
            ValidateAngle(yawDegrees, nameof(yawDegrees));
            ValidateAngle(pitchDegrees, nameof(pitchDegrees));
            ValidateAngle(rollDegrees, nameof(rollDegrees));
            Stage(Channel.Rotation, Representation.Geographic, sampleTime,
                vector: new Double3(yawDegrees, pitchDegrees, rollDegrees));
        }

        /// <summary>Supplies a body-to-ECEF quaternion for a Geographic reference, independently of position.</summary>
        /// <param name="rotation">Active rotation mapping source body XYZ vectors into ECEF XYZ.</param>
        /// <param name="bodyAxes">
        /// Signed body axes mapped to Unity right/up/forward. Null uses X forward, Y right, Z down (NED mapping).
        /// </param>
        /// <param name="sampleTime">Optional SDK observation time; duplicate or older timed orientations are ignored.</param>
        /// <remarks>
        /// Sets RotationSpace to EarthCentered. Body axes must be right-handed; position updates retain this global attitude.
        /// </remarks>
        /// <exception cref="System.ArgumentException">The body axes are invalid or not right-handed.</exception>
        /// <exception cref="System.ArgumentOutOfRangeException">The quaternion is not finite or has zero length.</exception>
        public void SetEarthCenteredRotation(
            Quaternion rotation, CoordinateSystem? bodyAxes = null, Timestamp? sampleTime = null)
        {
            ValidateQuaternion(rotation);
            CoordinateSystem axes = CoordinateSystem.RequireRightHandedBodyAxes(bodyAxes);
            Stage(Channel.Rotation, Representation.EarthCentered, sampleTime, rotation: rotation, axes: axes);
        }

        /// <summary>
        /// Supplies velocity in shared Cartesian source units per second; older or duplicate timed observations are ignored.
        /// </summary>
        /// <param name="velocity">Finite velocity in the same source axes and distance units as the Cartesian position.</param>
        /// <param name="sampleTime">The original SDK observation time, or null for untimed input.</param>
        /// <exception cref="ArgumentOutOfRangeException">A velocity coordinate is not finite.</exception>
        public void SetCartesianVelocity(Double3 velocity, Timestamp? sampleTime = null)
        {
            StageVector(Channel.Velocity, velocity, sampleTime, Representation.Source, nameof(velocity));
        }

        /// <summary>
        /// Supplies ECEF XYZ velocity in metres per second; older or duplicate timed observations are ignored.
        /// </summary>
        /// <param name="velocity">Finite Earth-centered, Earth-fixed XYZ velocity in metres per second.</param>
        /// <param name="sampleTime">The original SDK observation time, or null for untimed input.</param>
        /// <exception cref="ArgumentOutOfRangeException">A velocity coordinate is not finite.</exception>
        public void SetEarthCenteredVelocity(Double3 velocity, Timestamp? sampleTime = null)
        {
            StageVector(Channel.Velocity, velocity, sampleTime, Representation.EarthCentered,
                nameof(velocity));
        }

        /// <summary>
        /// Converts ENU metres per second (X east, Y north, Z up) at the SDK tangent origin into ECEF velocity.
        /// </summary>
        /// <param name="velocity">The finite local east/north/up velocity in metres per second.</param>
        /// <param name="origin">
        /// The SDK tangent origin defining the velocity axes; its height does not affect the conversion.
        /// </param>
        /// <param name="sampleTime">
        /// The original SDK observation time; older or duplicate timed velocity samples are ignored.
        /// </param>
        /// <remarks>ENU axes are geographic tangent directions, independent of aircraft pitch or roll. Convert body-frame
        /// velocity into those directions using the raw SDK attitude at the motion observation's time before calling
        /// this.</remarks>
        /// <exception cref="ArgumentOutOfRangeException">
        /// The origin or velocity is invalid, or conversion produces a nonfinite coordinate.
        /// </exception>
        public void SetGeographicVelocity(Double3 velocity, GeoPosition origin, Timestamp? sampleTime = null)
        {
            SpatialMath.ValidatePosition(velocity, nameof(velocity));
            origin.Validate();
            Stage(Channel.Velocity, Representation.Geographic, sampleTime, velocity, origin);
        }

        /// <summary>Clears supplied velocity; timestamp-based estimation remains available.</summary>
        /// <remarks>Also clears the velocity timestamp so the next supplied sample starts a new timed channel.</remarks>
        public void ClearVelocity()
        {
            StageControl(Channel.ClearVelocity);
        }

        /// <summary>Supplies linear acceleration in Cartesian source units per second squared.</summary>
        /// <param name="acceleration">Finite linear acceleration in the position's source axes, with gravity removed.</param>
        /// <param name="sampleTime">
        /// The original SDK observation time; older or duplicate timed acceleration samples are ignored.
        /// </param>
        /// <exception cref="ArgumentOutOfRangeException">An acceleration coordinate is not finite.</exception>
        public void SetCartesianAcceleration(Double3 acceleration, Timestamp? sampleTime = null)
        {
            StageVector(Channel.Acceleration, acceleration, sampleTime, Representation.Source, nameof(acceleration));
        }

        /// <summary>Supplies ECEF linear acceleration in metres per second squared, with gravity removed.</summary>
        /// <param name="acceleration">
        /// Finite Earth-centered, Earth-fixed XYZ linear acceleration in metres per second squared.
        /// </param>
        /// <param name="sampleTime">
        /// The original SDK observation time; older or duplicate timed acceleration samples are ignored.
        /// </param>
        /// <exception cref="ArgumentOutOfRangeException">An acceleration coordinate is not finite.</exception>
        public void SetEarthCenteredAcceleration(Double3 acceleration, Timestamp? sampleTime = null)
        {
            StageVector(Channel.Acceleration, acceleration, sampleTime, Representation.EarthCentered,
                nameof(acceleration));
        }

        /// <summary>
        /// Converts ENU linear acceleration (X east, Y north, Z up) at the SDK origin; gravity must already be removed.
        /// </summary>
        /// <param name="acceleration">Finite east/north/up linear acceleration in metres per second squared.</param>
        /// <param name="origin">
        /// The SDK tangent origin defining the acceleration axes; its height does not affect the conversion.
        /// </param>
        /// <param name="sampleTime">
        /// The original SDK observation time; older or duplicate timed acceleration samples are ignored.
        /// </param>
        /// <remarks>ENU axes are geographic tangent directions, independent of aircraft pitch or roll. Convert body-frame
        /// linear acceleration using the raw SDK attitude at the motion observation's time; remove gravity before supplying
        /// it.</remarks>
        /// <exception cref="ArgumentOutOfRangeException">
        /// The origin or acceleration is invalid, or conversion produces a nonfinite coordinate.
        /// </exception>
        public void SetGeographicAcceleration(Double3 acceleration, GeoPosition origin, Timestamp? sampleTime = null)
        {
            SpatialMath.ValidatePosition(acceleration, nameof(acceleration));
            origin.Validate();
            Stage(Channel.Acceleration, Representation.Geographic, sampleTime, acceleration, origin);
        }

        /// <summary>Clears acceleration while retaining supplied or estimated velocity.</summary>
        /// <remarks>Also clears the acceleration timestamp; acceleration alone never starts position extrapolation.</remarks>
        public void ClearAcceleration()
        {
            StageControl(Channel.ClearAcceleration);
        }

        /// <summary>
        /// Supplies optional body angular velocity in radians per second for bounded orientation extrapolation.
        /// </summary>
        /// <param name="angularVelocity">
        /// Finite true body angular rates in the specified SDK axes; these are not yaw/pitch/roll Euler-angle derivatives.
        /// </param>
        /// <param name="bodyAxes">
        /// Signed SDK body axes mapped to model right/up/forward. Null uses X forward, Y right, Z down: roll, pitch and yaw
        /// rates.
        /// </param>
        /// <param name="sampleTime">
        /// Original SDK observation time, or null for untimed input; older or duplicate timed angular samples are ignored.
        /// </param>
        /// <remarks>
        /// Samples body rates at the attitude timestamp, independently of reader order. Supplied zero overrides
        /// estimation; ClearAngularVelocity restores it. World ENU rates use SetGeographicAngularVelocity.
        /// Stored rates leave the raw pose unchanged and remain available to prediction and smoothing,
        /// including when no Extrapolation component is present.
        /// </remarks>
        /// <exception cref="ArgumentException">The body-axis mapping is invalid.</exception>
        /// <exception cref="ArgumentOutOfRangeException">
        /// An angular velocity coordinate or its converted value is not finite.
        /// </exception>
        public void SetBodyAngularVelocity(
            Double3 angularVelocity, CoordinateSystem? bodyAxes = null, Timestamp? sampleTime = null)
        {
            SpatialMath.ValidatePosition(angularVelocity, nameof(angularVelocity));
            CoordinateSystem axes = bodyAxes ?? CoordinateSystem.NorthEastDown;
            string error = axes.GetConfigurationError();
            if (error != null)
            {
                throw new ArgumentException(error, nameof(bodyAxes));
            }

            Stage(Channel.AngularVelocity, Representation.Body, sampleTime, angularVelocity, axes: axes);
        }

        /// <summary>Supplies world angular velocity in right-handed ECEF XYZ axes, in radians per second.</summary>
        /// <param name="angularVelocity">
        /// Finite Earth-centered, Earth-fixed angular vector; positive rotation follows the right-hand rule.
        /// </param>
        /// <param name="sampleTime">
        /// Original SDK observation time, or null for untimed input; older or duplicate timed angular samples are ignored.
        /// </param>
        /// <remarks>Use a Geographic reference with geographic/ECEF positions. World rates act before the raw attitude;
        /// they are not body rates or Euler-angle derivatives. Shares ordering, availability and clearing with
        /// SetBodyAngularVelocity.
        /// Accepted frame changes discard angular history so world and body samples are never interpolated together.
        /// Samples at the attitude's observation time and uses the existing extrapolation horizon without changing linear
        /// motion.</remarks>
        /// <exception cref="ArgumentOutOfRangeException">An angular velocity coordinate is not finite.</exception>
        public void SetEarthCenteredAngularVelocity(Double3 angularVelocity, Timestamp? sampleTime = null)
        {
            StageVector(Channel.AngularVelocity, angularVelocity, sampleTime, Representation.EarthCentered,
                nameof(angularVelocity));
        }

        /// <summary>Supplies world ENU angular velocity in radians per second at an explicit SDK tangent origin.</summary>
        /// <param name="angularVelocity">
        /// Finite angular vector with X east, Y north and Z up; positive rotation follows the right-hand rule.
        /// </param>
        /// <param name="origin">The SDK tangent origin defining the ENU axes; height does not affect the conversion.</param>
        /// <param name="sampleTime">
        /// Original SDK observation time, or null for untimed input; older or duplicate timed angular samples are ignored.
        /// </param>
        /// <remarks>Converts to ECEF without using aircraft attitude, independently of trait-reader order. Use a Geographic
        /// reference
        /// with geographic/ECEF positions. These are world angular rates, not aircraft body rates or Euler-angle derivatives.
        /// Shares ordering and clearing with the other angular setters. AngularVelocity exposes the converted ECEF
        /// vector.</remarks>
        /// <exception cref="ArgumentOutOfRangeException">
        /// The origin or angular vector is invalid, or conversion produces a nonfinite coordinate.
        /// </exception>
        /// <example><code>spatial.SetGeographicAngularVelocity(enuAngularVelocity, sdkTangentOrigin,
        /// sampleTime);</code></example>
        public void SetGeographicAngularVelocity(Double3 angularVelocity, GeoPosition origin, Timestamp? sampleTime = null)
        {
            SpatialMath.ValidatePosition(angularVelocity, nameof(angularVelocity));
            origin.Validate();
            Stage(Channel.AngularVelocity, Representation.Geographic, sampleTime, angularVelocity, origin);
        }

        /// <summary>
        /// Clears supplied angular velocity, restoring extrapolation from consecutive timed rotations when available.
        /// </summary>
        /// <remarks>
        /// Also clears angular timestamp ordering and playback history; linear velocity, acceleration and pose remain unchanged.
        /// </remarks>
        public void ClearAngularVelocity()
        {
            StageControl(Channel.ClearAngularVelocity);
        }

        /// <summary>Connects source-basis and passive diagnostic adapters.</summary>
        /// <param name="context">The route's default coordinate basis.</param>
        /// <param name="timeSource">The shared monotonic and UTC provider.</param>
        /// <param name="observedPose">A passive conversion callback using completed contexts.</param>
        internal void BindComposition(
            SpatialInputContext context, ITimeSource timeSource, Func<SpatialSource, Pose?> observedPose)
        {
            BindTimeSource(timeSource);
            if (!_explicitContext)
            {
                ConfigureInput(context, false);
            }
            _observedPose = observedPose;
        }

        /// <summary>Adopts a receipt provider without invoking application processing-reset hooks.</summary>
        /// <param name="timeSource">The owning composition's monotonic and UTC provider.</param>
        internal void BindTimeSource(ITimeSource timeSource)
        {
            if (ReferenceEquals(_timeSource, timeSource))
            {
                return;
            }

            _receiptOffset += timeSource.ElapsedTime - _timeSource.ElapsedTime;
            _timeSource = timeSource;
            _processingRevision++;
            if (!_deferred && _immediateState != null)
            {
                _immediateState.RebaseTime(_receiptOffset);
                _observation = _immediateState.Observation;
            }
        }

        /// <summary>Checks whether assigning automatic defaults may reset application processing state.</summary>
        /// <param name="context">The proposed source-scope defaults.</param>
        /// <returns>True for an initialized, automatic shared/local or position-space transition.</returns>
        internal bool ChangesInputBasis(SpatialInputContext context)
        {
            return !_explicitContext && _contextInitialized
                && (_inputContext.Basis != context.Basis || _inputContext.Space != context.Space);
        }

        /// <summary>Removes passive composition access when the input registration ends.</summary>
        internal void UnbindComposition()
        {
            _observedPose = null;
            _compositionIsCurrent = null;
            SetDeferredProcessing(false);
        }

        /// <summary>Installs the composition owner's check for unchanged input-basis defaults.</summary>
        /// <param name="isCurrent">The locally owned check, cleared when this input is unbound.</param>
        internal void SetCompositionGuard(Func<bool> isCurrent)
        {
            _compositionIsCurrent = isCurrent;
        }

        /// <summary>Copies accepted or prepared pose values without exporting this component.</summary>
        /// <param name="version">The guarded tracking ownership revision.</param>
        /// <param name="presentation">True selects the already prepared presentation pose.</param>
        /// <returns>A host-independent source snapshot.</returns>
        internal SpatialSource CaptureSource(long version, bool presentation)
        {
            if (!_deferred && _immediateState != null)
            {
                return _immediateState.CaptureSource(version, presentation);
            }

            SpatialSource source = _observation.Source;
            SpatialInputContext context = HasPosition || HasRotation ? source.Context : _inputContext;
            return new SpatialSource(source.HasPosition ? source.Position : (Double3?)null,
                source.HasRotation ? source.Rotation : (Quaternion?)null, context, source.PositionTime, source.RotationTime,
                source.PositionReceivedTime, source.RotationReceivedTime, version, source.RotationSpace,
                source.EarthCenteredBodyAxes, source.IsAvailable, source.ObservationPosition);
        }

        /// <summary>Writes one completed pose after all parent outputs have been committed.</summary>
        /// <param name="result">The composed precise output.</param>
        internal void ApplyComposed(SpatialResult result)
        {
            if (!enabled)
            {
                SetInRange(true);
                return;
            }
            Vector3 position = default(Vector3);
            bool visible = result.Visible && result.HasPosition && SpatialMath.TryToVector3(result.Position, out position);
            if (!_rangeResetPending && _observation.HasPreparedPosition && !result.ObservationVisible && !AttachedTo.HasValue)
            {
                ResetPresentation();
                _rangeResetPending = true;
            }
            else if (result.ObservationVisible)
            {
                _rangeResetPending = false;
            }
            if (visible)
            {
                if (result.HasRotation)
                {
                    transform.SetPositionAndRotation(position, result.Rotation);
                }
                else
                {
                    transform.position = position;
                }
            }
            SetInRange(visible);
        }

        /// <summary>Stages a reset of prediction and estimation history.</summary>
        internal void ResetPrediction()
        {
            StageControl(Channel.ResetPrediction);
        }

        /// <summary>Stages a reset of live setting transitions.</summary>
        internal void ResetTuning()
        {
            StageControl(Channel.ResetTuning);
        }

        /// <summary>Stages a clock reset while retaining the last raw channel values.</summary>
        /// <param name="timestamp">Monotonic receipt time in seconds.</param>
        internal void ResetTime(double timestamp)
        {
            StageControl(Channel.ResetClock, timestamp);
        }

        /// <summary>Uses the shared processor while this component is registered with a Realm.</summary>
        /// <param name="value">Whether conversion and processing must wait for a completed batch.</param>
        internal void SetDeferredProcessing(bool value)
        {
            if (_deferred == value)
            {
                return;
            }

            _deferred = value;
            if (value)
            {
                _hasCompletedInput = false;
                _immediateState = null;
                _immediatePacket = null;
                return;
            }

            // Keep canonical getters valid after detaching from the processor.
            SpatialInputPacket packet = _immediatePacket ?? (_immediatePacket = new SpatialInputPacket());
            packet.ReceiptOffset = _receiptOffset;
            CopyUpdates(packet, false);
            if (ImmediateState.RestoreDetachedInput(packet))
            {
                _observation = ImmediateState.Observation;
            }
        }

        /// <summary>Captures retained raw channels and live processing configuration on the main thread.</summary>
        /// <param name="target">The reusable packet reserved for the next processing pass.</param>
        /// <param name="version">The guarded tracking ownership revision.</param>
        internal void CopyInput(SpatialInputPacket target, long version)
        {
            _capturedVersion = version;
            target.Version = version;
            target.Enabled = enabled;
            target.Attached = _attachedTo.HasValue;
            target.InputContext = _inputContext;
            target.ReceiptOffset = _receiptOffset;
            CaptureSettings(target);
            target.ControlRevision = _processingRevision;
            CopyUpdates(target, true);
        }

        /// <summary>Refreshes configuration revisions without consuming staged observations.</summary>
        /// <param name="target">An exclusively owned packet used as temporary settings storage.</param>
        internal void RefreshProcessingRevision(SpatialInputPacket target)
        {
            CaptureSettings(target);
        }

        /// <summary>Publishes converted observations for passive getters and diagnostics.</summary>
        /// <param name="observation">The validated result from a completed processing pass.</param>
        internal void ApplyObservation(in SpatialObservation observation)
        {
            _observation = observation;
        }

        /// <summary>Allows pending activation after a validated source result has been committed.</summary>
        /// <param name="version">The source ownership that produced the completion.</param>
        internal void CompleteInput(long version)
        {
            _completedVersion = version;
            _hasCompletedInput = true;
        }

        /// <summary>Evaluates an unbound component through the same processing implementation.</summary>
        /// <param name="clock">The requested playback time.</param>
        /// <param name="timestamp">Monotonic evaluation seconds.</param>
        /// <param name="interpolationDelay">The playback delay in seconds.</param>
        /// <param name="sourceAxes">The current source axes.</param>
        /// <param name="directPose">Whether to bypass prediction and filters.</param>
        internal void PreparePresentation(in SpatialEvaluation clock, double timestamp, float interpolationDelay,
            CoordinateSystem sourceAxes, bool directPose = false)
        {
            SpatialInputPacket packet = _immediatePacket ?? (_immediatePacket = new SpatialInputPacket());
            CopyInput(packet, PassiveReadVersion);
            ImmediateState.Accept(packet);
            ImmediateState.PreparePresentation(clock, timestamp, interpolationDelay, sourceAxes, directPose);
            _observation = ImmediateState.Observation;
        }

        /// <summary>Updates presentation suppression while retaining tracking and authored component states.</summary>
        /// <param name="value">Whether the completed presentation pose is usable.</param>
        internal void SetInRange(bool value)
        {
            _suppression.SetInRange(this, value);
        }


        private static int CompareUpdates(SpatialInputUpdate left, SpatialInputUpdate right)
        {
            return left.Revision.CompareTo(right.Revision);
        }

        private static void ValidateAngle(double value, string parameter)
        {
            if (!SpatialMath.IsFinite(value))
            {
                throw new ArgumentOutOfRangeException(parameter, "A rotation angle must be finite.");
            }
        }

        private static void ValidateQuaternion(Quaternion rotation)
        {
            if (!SpatialMath.IsFinite(rotation.x) || !SpatialMath.IsFinite(rotation.y)
                || !SpatialMath.IsFinite(rotation.z) || !SpatialMath.IsFinite(rotation.w))
            {
                throw new ArgumentOutOfRangeException(nameof(rotation), "A rotation must have finite components.");
            }
            if (rotation.x == 0 && rotation.y == 0 && rotation.z == 0 && rotation.w == 0)
            {
                throw new ArgumentOutOfRangeException(nameof(rotation), "A rotation must have nonzero length.");
            }
        }

        private void CaptureSettings(SpatialInputPacket packet)
        {
            Extrapolation extrapolation = Extrapolation;
            IExtrapolationStrategy strategy = extrapolation != null ? extrapolation.Strategy : null;
            bool strategyChanged = !ReferenceEquals(strategy, _lastStrategy);
            if (strategyChanged)
            {
                _lastStrategy = strategy;
                _strategyRevision++;
            }

            packet.StrategyRevision = _strategyRevision;
            packet.Strategy = new SpatialStrategySettings(strategy);
            packet.MaximumExtrapolation = extrapolation != null && extrapolation.enabled
                ? extrapolation.MaximumExtrapolation : 0f;
            packet.RequiresMainThread = packet.Strategy.RequiresMainThread;

            bool changed = strategyChanged || !packet.Strategy.HasSameOptions(_lastStrategySettings)
                || !packet.MaximumExtrapolation.Equals(_lastPredictionLimit);
            _lastStrategySettings = packet.Strategy;
            _lastPredictionLimit = packet.MaximumExtrapolation;
            changed |= CaptureFilters(packet);
            if (changed)
            {
                _processingRevision++;
            }
        }

        private bool CaptureFilters(SpatialInputPacket packet)
        {
            GetComponents(_componentFilters);
            packet.Filters.Clear();
            foreach (Filter filter in _componentFilters)
            {
                if (filter == null)
                {
                    continue;
                }

                var settings = new SpatialFilterSettings(filter);
                packet.Filters.Add(settings);
                packet.RequiresMainThread |= settings.Kind == SpatialFilterSettings.FilterKind.Custom;
            }
            _componentFilters.Clear();
            bool changed = _lastFilters.Count != packet.Filters.Count;
            for (int index = 0; !changed && index < packet.Filters.Count; index++)
            {
                changed = !packet.Filters[index].Matches(_lastFilters[index]);
            }
            if (changed)
            {
                _lastFilters.Clear();
                _lastFilters.AddRange(packet.Filters);
            }
            return changed;
        }

        private void CopyUpdates(SpatialInputPacket packet, bool consume)
        {
            packet.Updates.Clear();
            long first = _updates.Count > 0 ? _updates[0].Revision : long.MaxValue;
            foreach (SpatialInputUpdate retained in _retained)
            {
                if (retained.Kind != Channel.Context && retained.Kind != Channel.ExplicitContext
                    && retained.Revision != 0 && retained.Revision < first)
                {
                    packet.Updates.Add(retained);
                }
            }
            // A skipped basis round trip can invalidate older channels even when the final context matches.
            foreach (SpatialInputUpdate retained in _retainedContexts)
            {
                if (retained.Revision != 0 && retained.Revision < first)
                {
                    packet.Updates.Add(retained);
                }
            }
            // A position-space round trip can invalidate attitude and motion history even if the latest space matches.
            foreach (SpatialInputUpdate transition in _positionTransitions)
            {
                if (transition.Revision != 0 && transition.Revision < first
                    && transition.Revision != _retained[(int)Channel.Position].Revision)
                {
                    packet.Updates.Add(transition);
                }
            }
            packet.Updates.Sort(_compareUpdates);
            packet.Updates.AddRange(_updates);
            if (consume)
            {
                _updates.Clear();
            }
        }

        private void ConfigureInput(SpatialInputContext context, bool reinterpret)
        {
            if (!reinterpret && _contextInitialized && _inputContext.Equals(context))
            {
                return;
            }

            _inputContext = context;
            _contextInitialized = true;
            _inputBasis.Configure(context, reinterpret);
            StageControl(reinterpret ? Channel.ExplicitContext : Channel.Context, context: context);
        }

        private void StageVector(Channel kind, Double3 value, Timestamp? time, Representation form, string parameter)
        {
            SpatialMath.ValidatePosition(value, parameter);
            Stage(kind, form, time, value);
        }

        private void Stage(Channel kind, Representation form, Timestamp? time, Double3 vector = default(Double3),
            GeoPosition geographic = default(GeoPosition), Quaternion rotation = default(Quaternion),
            CoordinateSystem axes = default(CoordinateSystem))
        {
            EnsureComposition();
            if (!AcceptsTime(kind, time))
            {
                return;
            }

            SpatialInputUpdate context = _retained[(int)(_explicitContext ? Channel.ExplicitContext : Channel.Context)];
            SpatialInputUpdate clock = _retained[(int)Channel.ResetClock];
            ReferenceSpace space = CaptureInputSpace(kind, form);
            bool positionSpaceChanged = kind == Channel.Position && _inputBasis.ChangesPositionSpace(space);
            var update = new SpatialInputUpdate(kind, ++_revision, _timeSource.ElapsedTime - _receiptOffset,
                form, time, vector, geographic, rotation, axes, context.Context, context.Revision, _explicitContext,
                clock.Revision, clock.ReceivedTime, space, positionSpaceChanged);
            if (IsUnchangedPosition(update))
            {
                return;
            }
            if (ChangesRepresentation(update))
            {
                _processingRevision++;
            }
            StoreUpdate(update);
            if (kind == Channel.Position)
            {
                _inputBasis.AcceptPosition(space);
                if (positionSpaceChanged)
                {
                    _positionTransitions[space == ReferenceSpace.Cartesian ? 0 : 1] = update;
                }
            }
            else if (kind == Channel.Rotation)
            {
                _inputBasis.AcceptRotation(space, form == Representation.Source);
            }
        }

        private ReferenceSpace CaptureInputSpace(Channel kind, Representation form)
        {
            if (form == Representation.EarthCentered || form == Representation.Geographic)
            {
                return ReferenceSpace.Geographic;
            }
            switch (kind)
            {
                case Channel.Position:
                    return ReferenceSpace.Cartesian;
                case Channel.Rotation:
                    return _inputBasis.AttitudeSpace;
                default:
                    return _inputBasis.MotionSpace;
            }
        }

        private bool ChangesRepresentation(in SpatialInputUpdate update)
        {
            SpatialInputUpdate previous = _retained[(int)update.Kind];
            if (previous.Revision == 0)
            {
                return false;
            }
            if (update.Kind == Channel.Rotation)
            {
                return previous.Form != update.Form
                    || previous.InputSpace != update.InputSpace
                    || (update.Form == Representation.EarthCentered && !previous.Axes.Equals(update.Axes));
            }
            if (update.Kind == Channel.Position)
            {
                return update.PositionSpaceChanged;
            }
            return false;
        }

        private bool IsUnchangedPosition(in SpatialInputUpdate update)
        {
            if (update.Kind != Channel.Position || update.Time.HasValue)
            {
                return false;
            }

            SpatialInputUpdate previous = _retained[(int)Channel.Position];
            long lastContext = Math.Max(_retained[(int)Channel.Context].Revision,
                _retained[(int)Channel.ExplicitContext].Revision);
            return previous.Revision > lastContext && !previous.Time.HasValue && previous.Form == update.Form
                && previous.Vector == update.Vector && previous.Geographic.Equals(update.Geographic);
        }

        private bool AcceptsTime(Channel kind, Timestamp? time)
        {
            SpatialInputUpdate previous = _retained[(int)kind];
            long clockReset = _retained[(int)Channel.ResetClock].Revision;
            if (kind >= Channel.Velocity)
            {
                Channel clear = (Channel)((int)Channel.ClearVelocity + (int)kind - (int)Channel.Velocity);
                clockReset = Math.Max(clockReset, _retained[(int)clear].Revision);
            }
            return previous.Revision <= clockReset || PoseData.Accepts(previous.Time, time);
        }

        private void StageControl(Channel kind, double? timestamp = null,
            SpatialInputContext context = default(SpatialInputContext))
        {
            _processingRevision++;
            var update = new SpatialInputUpdate(kind, ++_revision, (timestamp ?? _timeSource.ElapsedTime) - _receiptOffset,
                context: context);
            StoreUpdate(update);
        }

        private void StoreUpdate(in SpatialInputUpdate update)
        {
            SpatialInputUpdate previous = _retained[(int)update.Kind];
            _retained[(int)update.Kind] = update;
            if (update.Kind == Channel.Context || update.Kind == Channel.ExplicitContext)
            {
                // Preserve both sides of any basis or reference-space transition without retaining every context edit.
                int slot = update.Kind == Channel.Context ? 0 : 4;
                slot += update.Context.Basis == SpatialInputBasis.Shared ? 0 : 2;
                slot += update.Context.Space == ReferenceSpace.Cartesian ? 0 : 1;
                _retainedContexts[slot] = update;
            }
            _updates.Add(update);
            if (_updates.Count > MaximumPendingUpdates)
            {
                _updates.RemoveAt(0);
            }

            if (!_deferred)
            {
                try
                {
                    ImmediateState.AcceptUpdate(update);
                    _observation = ImmediateState.Observation;
                }
                catch (ArgumentOutOfRangeException) when
                    (update.Kind >= Channel.Position && update.Kind <= Channel.AngularVelocity)
                {
                    if (_retained[(int)update.Kind].Revision == update.Revision)
                    {
                        _retained[(int)update.Kind] = previous;
                    }
                    _updates.Remove(update);
                    throw;
                }
            }
        }

        private void OnDestroy()
        {
            _suppression.Restore();
        }

        private void Awake()
        {
            EnsureComposition();
        }

        private void EnsureComposition()
        {
            if (_compositionIsCurrent != null && _compositionIsCurrent())
            {
                return;
            }
            SpatialSetup.Initialize(this);
        }

        private void OnEnable()
        {
            _processingRevision++;
            if (!IsInRange)
            {
                SetInRange(false);
            }
        }

        private void OnDisable()
        {
            ResetPresentation();
            // Turning the GameObject off and on must not restore components hidden by the range limit.
            if (!enabled)
            {
                SetInRange(true);
            }
        }
    }
}
