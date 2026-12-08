# API reference

Runtime types use `Emas`; application assemblies reference `Emas.Runtime`. All calls require Unity's main thread. XML comments on each API provide parameter, unit and exception details. This guide explains how the APIs fit together.

Examples assume `using Emas;`, `using System;` and `using UnityEngine;`. Variables such as `realm` and prefab references come from the calling integration.

## Fast integration

| Setup              | Entry points                                                                                                                                                   |
| ------------------ | -------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Scene-owned        | `RealmSetup` owns an isolated Realm; child `AnchorSetup` components attach colocated detectors.                                                                |
| Code-owned         | Construct `Realm`, register bindings/blueprints, attach detectors, call `Update()` and `Dispose()`.                                                            |
| Default world      | `Realm.Default` updates automatically and is separate from scene-owned Realms.                                                                                 |
| SDK membership     | Derive `PresenceDetectorComponent` for scenes or `PresenceDetector` for code.                                                                                  |
| Data binding       | Derive `GhostInitializer` for an Anchor or use `Realm.RegisterKind<TGhost>` to register authored roots and bindings together.                                  |
| Optional factories | `IDetectorProvider.CreateDetector()` supplies a detached detector; `IRealmConfigurator.ConfigureRealm()` registers Realm-wide configuration before attachment. |

Author the Ghost's components before detection. Initializers bind readers; they do not add traits automatically. A colocated, enabled `GhostInitializer` overrides Realm registration for its Anchor. Restart that Anchor after changing initializer configuration. See [Getting started](GettingStarted.md).

## Tracking and lifecycle

| Realm member                                                        | Contract                                                                                                                                          |
| ------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------- |
| `Anchors` / `Ghosts`                                                | Read-only membership snapshots. Ghosts includes prepared and unavailable roots; component data remains live.                                      |
| `RegisterKind<TGhost>(blueprint, initialize, requiredContracts)`    | Validate and register one Kind's root, bindings and appearance mappings together. Requirements are unique root MonoBehaviour/interface contracts. |
| `RegisterPresenceInitializer<TGhost>(kind, initialize)`             | Register the root type and bindings for future roots of one Kind.                                                                                 |
| `RegisterManifestationBlueprint(blueprint)`                         | Capture root configuration for future roots and refresh appearance mappings for existing requested views. Re-register after asset edits.          |
| `GetOrCreateAnchor(id, sources)`                                    | Reuse/create an Anchor and attach detectors. An overload accepts its scene-parent Transform.                                                      |
| `Prepare<TGhost>(anchorId, kind, entityId, variant)`                | Create an unowned, unavailable root before detection; no Presence exists yet.                                                                     |
| `TryGetPresence(key, out presence)` / `TryGetGhost(key, out ghost)` | Exact identity lookup, including unavailable entities. Check `IsAvailable` before consuming current source data.                                  |
| `Query()` / `Query(description)`                                    | Select available roots or reuse another query's filters in this Realm.                                                                            |
| `RemoveAnchor(id)`                                                  | Stop its detectors and remove tracked/prepared objects.                                                                                           |
| `Update()`                                                          | Advance an application-owned Realm. Reentrant updates are rejected; disposed Realms do nothing.                                                   |
| `Dispose()`                                                         | Idempotent cleanup. Subsequent reads are empty; configuration and subscription mutations throw.                                                   |

`Anchor` exposes `Id`, `Transform`, `Realm` and a `Detectors` snapshot. `AddDetector`, `RemoveDetector`, `RestartDetector` and `ReplaceDetector` manage attachments. A detector can belong to only one attachment. `Dispose()` removes the Anchor and its objects. Blueprint registration and presentation policy belong to the Realm.

Each created root captures its prefab, Ghost type and effective initializer, including an Anchor override.
Re-registration affects future roots; prepared and retained roots keep that captured definition through
rediscovery, source replacement and detector handover. Their existing trait bindings can still be rebuilt.
Destroy/remove a root before replacing its root composition.

Successful restart/replacement preserves compatible roots, Presence handles and view requests reported during startup handover. Unreported identities are removed after startup dispatch and the next update complete. Failure/removal bypasses grace and removes the population; failed restarts remain attached for explicit retry. See [failure and cleanup](Architecture.md#failure-and-cleanup).

Once Unity destroys a Ghost root or its Ghost component, the next Realm update or report of the same identity removes its old Presence and owned objects. A later detection creates a new Ghost and Presence with the same Key; a later `Prepare` creates a new unavailable root. Old handles cannot control the replacement. Destruction does not carry view requests into the new lifetime.

## PresenceDetector, Presence and traits

| Detector member                                         | Use                                                                                               |
| ------------------------------------------------------- | ------------------------------------------------------------------------------------------------- |
| `Anchor` / `Realm`                                      | Attachment context, bound before `OnStart`, available through `OnStop`, null after detachment.    |
| `IsAttached` / `IsActive`                               | Distinguish ownership from an attachment currently accepting work.                                |
| `Name`                                                  | Diagnostic feed label, independent of entity names.                                               |
| `LastError` / `LastErrorContext`                        | First failure and captured attachment/operation context; cleanup errors do not replace it.        |
| `InactivityTimeout`                                     | Optional positive TimeSpan since each entity's last report; null disables expiry.                 |
| `DisappearanceGracePeriod`                              | Nonnegative retention TimeSpan after disappearance; zero removes immediately.                     |
| `OnStart()` / `OnUpdate()` / `OnStop()`                 | Protected SDK lifecycle hooks. Stop also follows failed startup; clean up partial subscriptions.  |
| `Detect(id, kind, name, variant, capabilities, source)` | Protected identity/metadata report returning the stable Presence. Records activity.               |
| `Disappear(kind, id)`                                   | Make an owned identity unavailable; apply configured grace.                                       |
| `OwnedPresences` / `OwnedGhosts`                        | Protected snapshots, including unavailable entities.                                              |
| `GetOrCreate<TGhost>()` / `MarkPublished(ghost)`        | Direct-root integration when the detector deliberately writes state itself. Both record activity. |
| `Dispatch(action)` / `CaptureDispatcher()`              | Defer main-thread work. Captured dispatchers reject callbacks from old attachments.               |

Move SDK events to Unity's thread before calling Emas. Capture a dispatcher in each `OnStart` and unsubscribe exact delegates in `OnStop`. The update drains at most 256 actions present at entry; newly queued work waits. Shared SDK clients remain application-owned.

Repeated detection refreshes activity. Trait reads do not. Use inactivity expiry for regularly reported feeds, and explicit disappearances for change-only feeds. During grace the root is inactive and absent from queries; rediscovery reuses its handle. After removal, detection creates a new lifetime.

| Presence member                       | Contract                                                                                                                                                                                       |
| ------------------------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `Key` / `Name` / `Variant`            | Full identity, display metadata and selected appearance.                                                                                                                                       |
| `Root` / `IsAvailable` / `IsRemoved`  | Root reference, current availability and final lifetime state.                                                                                                                                 |
| `LastError` / `LastErrorContext`      | Original entity callback failure and captured source/operation/identity. Retained after removal; cleared when a new detector attachment reports the tracked entity. Also available on `Ghost`. |
| `Source`                              | Weak application object; null when absent, collected or destroyed. Resolve inside readers.                                                                                                     |
| `Capabilities` / `HasCapability<T>()` | Validated, deduplicated interface metadata. Does not create components or guarantee root contracts.                                                                                            |
| `Read<TSource,TReading>(read)`        | Resolve the weak source and cache one mapped observation per root read pass. Create readers in the initializer.                                                                                |
| `Bind(trait, reader, missing, clear)` | Bind an authored root trait to a current reader, with an explicit missing-data policy.                                                                                                         |

Initializers rerun on source/capability changes, rediscovery and handover. Label/Variant changes alone do not. Existing readers are released on disappearance, handover and removal.

Typed readers share a source-independent packet through `reader.Select(...)` or `SelectResult(...)`. The latter
can select a different outcome for each channel while retaining timestamps in the mapped values. Return
`ReadResult<T>.FromValue(value)`, `NoNewObservation`, or `Unavailable`; a default result is Unavailable.
Explicit zero and null values remain supplied values. NoNewObservation skips Apply and keeps the preceding value.

`MissingData.Retain` is the default. `Clear` requires a callback that clears the actual channel; it never assumes
default(T) means missing. `Unavailable` releases this root's readers and retains it unavailable without a callback
error; a new detector publication reruns initialization to recover. A wrong source type or current mapper exception
remains an entity failure. Superseded readers and results cannot overwrite replacement bindings.

Readers resolve `Presence.Source` at read time. Keep SDK ownership in the application, avoid capturing the SDK
target in mapper closures, and return source-independent packet values. Removing or replacing a binding generation
releases cached packets and mapper delegates. `Trait<TData>.Bind(Func<TData>)` remains available for direct readers.

An exception in a Ghost initializer, bound reader, trait `Apply`, `Ghost.OnUpdate`, filter or prediction strategy leaves only that entity unavailable. Its root stays inactive and out of queries. Healthy entities in the same detector continue. Emas clears partial bindings and saves the exception and context on `Presence` and `Ghost`; cleanup errors do not replace the original error. The Console entry selects the failed root. Realm Setup lists retained failures, and the Ghost Inspector shows the full error.

Repeated detections update activity, metadata and the weak source without rerunning failed callbacks. Correct the implementation and start a new attachment. Normal initialization rebuilds bindings and clears the retained error when the new attachment reports the entity. Do not report the same entity from its initializer or binding cleanup; Emas rejects that recursion. Direct calls to application methods remain the application's responsibility. Emas cannot undo arbitrary external side effects performed by a callback.

| Ghost/trait member                     | Contract                                                                                                                                 |
| -------------------------------------- | ---------------------------------------------------------------------------------------------------------------------------------------- |
| `Ghost.Anchor` / `IGhost.Anchor`       | Actual owner, independent of scene reparenting; cleared before final cleanup callbacks.                                                  |
| `Ghost.Stage` / `IGhost.Stage`         | Read-only tracked stage: Untracked, Prepared, Available, Unavailable or Removed. `IsAvailable` is true only at Available.                |
| `Traits`                               | Snapshot of root traits, including disabled/unbound ones; excludes children.                                                             |
| `Trait<TTrait>()` / `GetRequired<T>()` | Resolve exactly one root component, including while inactive; throw for missing/ambiguous matches.                                       |
| `TryGet<T>(out value)`                 | Resolve an optional root contract; returns false for missing/ambiguous matches and logs ambiguity.                                       |
| `Trait.Ghost`                          | Same-GameObject root, resolved lazily; null when absent.                                                                                 |
| `Trait<TData>.Bind(read)`              | Replace the reader used during enabled trait updates. Bind before first activation.                                                      |
| `Trait<TData>.Apply(data)`             | Application implementation that updates root state from an SDK-independent value.                                                        |
| `Ghost.OnUpdate()`                     | Optional protected behavior hook after all trait reads and before projection; may precede first activation.                              |
| `Ghost.OnPrepared()`                   | Optional protected hook after inactive root registration and before source initialization. Identity and authored traits are ready.       |
| `Ghost.OnAvailable()`                  | Optional protected hook after data and projection, before activation and query notification. Runs again on recovery.                     |
| `Ghost.OnUnavailable()`                | Optional protected hook after availability invalidation and reader release, before deactivation. Can follow failed first initialization. |
| `Ghost.OnRemoved()`                    | Optional protected hook after ownership removal and deactivation, before normal root destruction. Runs once.                             |

Override only the hooks needed by a Ghost subclass; their default implementations do nothing. Repeated detection,
metadata edits and source-only rebinding do not repeat lifecycle stages. Final removal of an available root runs
`OnUnavailable` before `OnRemoved`. A prepared root can be removed before its first availability. Removal is
terminal for that root; a later detection creates a new lifetime. Use Unity `OnDestroy` for cleanup that must
also handle external component destruction, which cannot guarantee a live Emas removal hook.

For example, a `Trait<GeoPosition?>` can preserve its previous pose when the mapped SDK reading is unavailable:

```csharp
public override void Apply(GeoPosition? position)
{
    if (position.HasValue)
    {
        Ghost.GetRequired<Spatial>().SetGeographicPosition(position.Value);
    }
}
```

Root GameObjects are named by `Key.EntityId`; `Ghost.Name` is separate display metadata. Use full-Key lookup for identity: Unity names can repeat across Kinds, Anchors and Realms. Root contract lookup never searches views or children.

## Spatial coordinates and reference frames

| API                                                                                                                           | Purpose                                                                                                                                                                                                                                                                                                                                                 |
| ----------------------------------------------------------------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `Spatial.SetCartesianPosition(Double3, sampleTime)`                                                                           | Shared source XYZ in application units/axes.                                                                                                                                                                                                                                                                                                            |
| `SetGeographicPosition(GeoPosition, sampleTime)` / `SetEarthCenteredPosition(Double3, sampleTime)`                            | WGS84 or ECEF metres; stored Position is ECEF.                                                                                                                                                                                                                                                                                                          |
| `SetSourceRotation()` / `SetGeographicRotation()` / `SetEarthCenteredRotation()`                                              | Explicit quaternion/angle input conventions. Geographic angles are degrees; ECEF body axes default to forward/right/down.                                                                                                                                                                                                                               |
| `Position` / `Rotation` / `RotationSpace` / `PositionTime` / `RotationTime`                                                   | Last accepted raw channels and original SDK timestamps.                                                                                                                                                                                                                                                                                                 |
| `HasPosition` / `HasRotation` / `IsInRange`                                                                                   | Independent channel validity and presentation permission.                                                                                                                                                                                                                                                                                               |
| `Attach(parentKey, localPosition, localRotation)` / `Detach()`                                                                | Same-Realm parent presentation with Unity-local offsets; absolute channels remain cached.                                                                                                                                                                                                                                                               |
| `ResetPresentation()`                                                                                                         | Discard presentation histories after a deliberate discontinuity; supply the new pose first.                                                                                                                                                                                                                                                             |
| `Spatial.TryGetObservedUnityPose(out Pose)`                                                                                   | Project the latest raw observation through the cached reference without advancing presentation.                                                                                                                                                                                                                                                         |
| `Realm.ReferenceFrame` / `Anchor.ReferenceFrame`                                                                              | Optional frame definitions. Framed Anchors consume local Cartesian offsets; unframed Anchors consume shared coordinates. The spatial runtime composes local groups through the Realm frame.                                                                                                                                                             |
| `ReferenceFrame.Source` / `FollowRotation`                                                                                    | Independent source port and optional source-attitude application. Use `SpatialSetup.Source(realm, key)` for a tracked origin.                                                                                                                                                                                                                           |
| `ReferenceFrame.UnityPosition` / `UnityRotation` / `MaxDistance`                                                              | Local placement/alignment and optional positive visibility radius for the frame's population.                                                                                                                                                                                                                                                           |
| `SpatialSetup.For(realm)`                                                                                                     | Get the composed spatial runtime. A disposed Realm rejects lookup.                                                                                                                                                                                                                                                                                      |
| `SpatialRuntime.TryGetFrameContext` / `FrameRegistration.Context`                                                             | Read copied LocalProjection and sampled SpatialSource values after a pass. Neither descriptor contains tracking-host handles.                                                                                                                                                                                                                           |
| `ReferenceFrameSetup`                                                                                                         | Scene component registering one frame on a selected colocated host. Automatic targets RealmSetup when present, otherwise AnchorSetup; explicit Anchor selects a combined host's Anchor. Disable removes only that registration and retains live configuration.                                                                                          |
| `SpatialSetup.For(realm).Timing.Playback`                                                                                     | Optional `IPlaybackStrategy`. Null has no deliberate buffering; `new BufferedInterpolation(delay)` selects a nonnegative shared delay in seconds.                                                                                                                                                                                                       |
| `SpatialRuntime.ProcessingDistance`                                                                                           | Positive optional processing radius. Distant inputs bypass filtering, buffering, prediction and smoothing. Local groups measure local offsets. Frame origins remain processed; visibility is separate.                                                                                                                                                  |
| `SpatialRuntime.ProjectedTime`                                                                                                | Cached shared target from the completed pass. Null before timed input, after reset or after runtime disposal. Each input retains its own strategy and cap.                                                                                                                                                                                              |
| `SpatialRuntime.EstimatedPacketAge`                                                                                           | Cached calibrated median creation-to-receipt age of the explicit Unix clock source, in signed seconds. Null without Unix alignment; excludes playback delay, explicit lead and smoothing.                                                                                                                                                               |
| `SpatialTiming.ClockReference` / `ClockMode`                                                                                  | Independent clock source and Automatic/Unix/Simulation interpretation. Geometric frames and trait enablement do not select the clock.                                                                                                                                                                                                                   |
| `SpatialTiming.ClockOffset`                                                                                                   | Signed seconds added to host UTC to obtain simulation UTC. Applies once during Unix alignment; edits restart alignment without changing accepted timestamps.                                                                                                                                                                                            |
| `SpatialTiming.PredictionTime`                                                                                                | Shared nonnegative forward interval. With a timed clock source, positive values replace automatic compensation with receipt-based timing; zero restores automatic alignment. Untimed inputs use receipt age plus this lead.                                                                                                                             |
| `SpatialRuntime.ResetTime()`                                                                                                  | Reset alignment, sample ordering and processing histories before a restarted SDK clock publishes.                                                                                                                                                                                                                                                       |
| `Smoothing.PositionHalfLife` / `RotationHalfLife`                                                                             | Independent nonnegative seconds to halve correction error; zero applies immediately.                                                                                                                                                                                                                                                                    |
| `Extrapolation.Strategy` / `MaximumExtrapolation`                                                                             | Per-entity motion algorithm and prediction cap. The cap clamps to at least 0.007 s; disable the trait to stop its prediction. Shared timing belongs to SpatialTiming.                                                                                                                                                                                   |
| Spatial motion setters / `ClearVelocity`, `ClearAcceleration`, `ClearAngularVelocity`                                         | Optional independently timed Cartesian/ECEF/ENU velocity and acceleration, plus body/ECEF/ENU angular rates. Spatial owns values and history without requiring Extrapolation. Clear a channel when unavailable; supplied zero overrides estimation. Smoothing can consume supplied motion with prediction disabled or absent.                           |
| `Spatial.Velocity` / `Acceleration` / `AngularVelocity` and `HasVelocity` / `HasAcceleration` / `HasAngularVelocity`          | Latest accepted SDK motion and channel availability. These expose supplied data, separately from strategy estimates and the presented transform.                                                                                                                                                                                                        |
| `ConstantAccelerationExtrapolation`                                                                                           | Estimates missing linear/angular acceleration from bounded timestamped histories. Supplied linear motion takes priority; zero angular rates hold orientation. Fits and integration are stateless across entities.                                                                                                                                       |
| `SplineExtrapolation`                                                                                                         | Fits cubic Bézier continuation from timestamped pose or velocity history. Sparse observations reduce curve order; supplied acceleration constrains curvature and zero SDK angular rates hold orientation. Uses the shared timing, caps and optional Filter traits without additional strategy settings.                                                 |
| `ConstantTurnAccelerationExtrapolation`                                                                                       | Constant angular rate with constant body-frame acceleration. Estimates missing acceleration from velocity or pose history, preserves supplied inertial acceleration, and retains the coordinated-turn bank fallback. PacketCorrection is an independent optional filter. Gravity is code-only in normal Inspectors.                                     |
| `ConstantTurnClimbAccelerationExtrapolation`                                                                                  | Constant horizontal turn rate and tangential acceleration with independent constant vertical velocity. SDK vertical velocity or a linear height fit supplies climb rate; vertical acceleration is excluded. Full attitude prediction and bank fallback use existing conventions. PacketCorrection is an independent optional filter.                    |
| `ExtrapolationContext.TryGetPositionSample` / `TryGetVelocitySample` / `TryGetRotationSample` / `TryGetAngularVelocitySample` | Read the current estimation history newest-first: filtered observations when filters are active, raw observations otherwise. Exclude timestamps after ObservationTime and before the last estimator reset. Use only during the strategy call on Unity's main thread. No allocations, interpolation or mutation; world angular samples retain ECEF axes. |

Enabled Spatial owns the root's world pose. Optional Smoothing/Extrapolation modify presentation only. Original timestamps share one SDK clock; older/duplicate timed samples are ignored per channel. Supplied zero motion overrides estimates. Missing references/attachment parents and range suppression affect presentation, not tracking membership.

Filters may supply a missing position or orientation for presentation. Raw `Spatial.HasPosition`, `HasRotation` and input values still describe accepted SDK channels. PacketCorrection, Smoothing and custom Filter traits run independently of the chosen extrapolation strategy; disable each relevant filter when isolating unfiltered motion.

See [Spatial](Spatial.md) for input units/axes, strategy examples, conversion helpers, buffering, live-setting transitions and recovery. `GeoPosition`, `Double3`, `CoordinateSystem` and `Timestamp` retain the precision and conventions described there.

## Queries and subscriptions

See [Queries](Queries.md) for examples and the full filter/result/subscription reference. Filters return immutable descriptions and combine with AND; results contain available roots regardless of view/range.

```csharp
Query vehicles = realm.Query().OfKind(new Kind("vehicle")).With<Spatial>();
Query compact = vehicles.WithVariant(new Variant("compact"));
IDisposable subscription = compact.Observe(
    ghost => Debug.Log("Arrived: " + ghost.Key),
    key => Debug.Log("Left: " + key));
// Dispose subscription when this consumer stops, and clear retained state.
```

`Count`, `FirstOrDefault`, `Single` and enumeration evaluate current membership; ordering is unspecified. Known identities use exact lookup instead. `Query.All()` spans live Realms; `ObserveWithRealm` distinguishes identical Keys across them. Entries may be synchronous, so initialize callback state before subscribing. Departures precede arrivals at notification. Disposal cancels pending callbacks without clearing application collections.

`query.Resolve<T>()` returns borrowed `(Ghost, Part)` pairs for roots with exactly one matching root contract.
Each enumeration captures membership and component references; component data remains live. Existing filters
and `With<T>()` keep their behavior. Child views do not provide root contracts.

## Typed values

Declare application constants for discoverability:

```csharp
public static readonly Kind Vehicle = new Kind("vehicle");
public static readonly Variant Compact = new Variant("compact");
```

Kinds and Variants are distinct case-sensitive value types. A Variant does not guarantee a blueprint mapping. Omitting a nullable variant in Detect/Prepare/GetOrCreate preserves the current value; explicitly passing `Variant.None` clears it. `WithVariant(Variant.None)` selects unspecified appearances; it does not clear the filter.

## Views and manifestation blueprints

`Manifest(presence)` or `Manifest(ghost)` requests/refreshes an optional visual child and returns it, or null while unavailable or unconfigured. Requests persist through temporary unavailability/range suppression. `Demanifest` cancels the request and removes only the view. `View.Ghost` exposes the owning root while bound.

A blueprint configures one Kind. Its root prefab contains the Ghost and traits; inline variant rows map names to view prefabs. Unspecified/unknown Variants use the optional fallback. Missing view mappings remain visually silent. Names must be non-empty, unique and case-sensitive; row order does not affect selection. Appearance LODs are application-selected Variants.

Create **Assets > Create > Emas > Manifestation Blueprint** and edit rows with **+** / **-**, or configure an asset in code:

```csharp
blueprint.Configure(Vehicle, ghostPrefab, new[]
{
    new ManifestationVariant("compact", compactViewPrefab),
    new ManifestationVariant("compact-low", compactLowViewPrefab)
}, fallbackViewPrefab);
realm.RegisterKind<VehicleGhost>(blueprint,
    (presence, ghost) => presence.Bind(ghost.GetRequired<PositionTrait>(),
        presence.Read<VehicleSource, Vector3>((source, key) =>
            ReadResult<Vector3>.FromValue(source.Position))),
    typeof(PositionTrait));
```

`VehicleGhost`, `PositionTrait` and `VehicleSource` above are integration types. `RegisterKind` validates
the expected Ghost type and one root provider for every declared contract before replacing the registration.
Inactive/disabled providers count; children and views do not. Prefab-free roots use their declared
`RequireComponent` dependencies without creating a temporary root. Validation checks authored composition;
SDK capabilities and initializer behavior remain runtime concerns. The callback is optional for viewless or
directly updated roots. Separate `RegisterManifestationBlueprint` and `RegisterPresenceInitializer` calls
remain available when configuration is owned by different integration code.

An Anchor's `GhostInitializer` can override `GetRequiredContracts(Kind)` to declare the components its
`Initialize` method requires. Known Kinds are validated before detector startup. Dynamic unregistered Kinds
are checked before creating their root. Restart the Anchor after changing these declarations.

Root configuration and appearances are captured separately. Re-register after asset edits to refresh
requested views across that Realm's Anchors without reconstructing roots or rebinding their data; other
Realms retain their mappings. Missing views remain valid. A view failure logs context and leaves tracking
active; fix the cause and call `Manifest` or change the mapping/Variant to retry.
