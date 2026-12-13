# Architecture

Emas separates SDK membership, root state and presentation. Public operations and application callbacks run on Unity's main thread. A Realm owns tracked Unity objects and one detached spatial processing worker. Applications own SDK clients, integrations and prefab assets.

## Ownership

```text
Realm
  ReferenceFrame                 optional shared frame definition
  Anchor                         detector attachments and scene parent
    ReferenceFrame               optional local frame definition
    Presence                     stable handle for one identity
      Ghost                      root components, traits and behavior
        View                     optional visual child
```

A `Key` is `(anchor ID, kind, entity ID)` within one Realm. The same Key in another Realm is a different entity. A Presence and its Ghost survive disappearance grace and compatible detector handover; final removal ends that lifetime. Prepared Ghosts have no Presence until first detection.

Each root has one Ghost marker and its authored components. Initializers bind existing traits to SDK readers. `Presence.Source` holds the application source weakly; resolve it inside readers and handle a missing or destroyed source. Source/capability changes, rediscovery and handover reinitialize bindings. Label and Variant changes do not.

A `ManifestationBlueprint` maps one Kind to a root prefab, named view variants and an optional fallback. A validated Kind definition captures root construction and bindings for each created root. A separate appearance snapshot refreshes requested views without replacing retained roots or their binding plans. Missing blueprints still permit viewless tracking.

`Tests/Support` owns the `Emas.Testing` assembly. Its public API is `TestDetector`, `TestInitializer<TGhost>` and
`TestRealmBuilder`. Unity test assemblies reference it explicitly. It depends on `Emas.Runtime` through public tracking
APIs. The assembly checks enforce these dependency directions and its test-only compilation settings.

## Runtime boundaries

| Area                | Owner                                                                                                                                                                                                                                                           | Responsibility                                                                                                                    |
| ------------------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | --------------------------------------------------------------------------------------------------------------------------------- |
| Coordination        | [Realm](../Runtime/Realm.cs)                                                                                                                                                                                                                                    | Public facade, update order, mutation/failure boundaries and dispatch.                                                            |
| Detection           | [Anchor](../Runtime/Tracking/Anchor.cs), [PresenceDetector](../Runtime/Tracking/PresenceDetector.cs)                                                                                                                                                            | Attach, start, update, stop and replace application detectors.                                                                    |
| Entity lifetime     | [Population](../Runtime/Tracking/Population/Population.cs)                                                                                                                                                                                                      | Root creation, initializers, trait reads, availability, expiry, handover and cleanup.                                             |
| Identity            | [IdentityMap](../Runtime/Tracking/Population/IdentityMap.cs), [Record](../Runtime/Tracking/Population/Record.cs)                                                                                                                                                | One current record per Key; reject stale object lifetimes.                                                                        |
| Queries             | [Query](../Runtime/Queries/Query.cs), [Subscriptions](../Runtime/Queries/Subscriptions.cs)                                                                                                                                                                      | Immutable selection descriptions and membership notifications.                                                                    |
| Views               | [ViewManager](../Runtime/Views/ViewManager.cs)                                                                                                                                                                                                                  | Persist requests, resolve appearances, bind views and contain presentation failures.                                              |
| Projection          | [SpatialRuntime](../Runtime/Unity/Spatial/SpatialRuntime.cs), [ReferenceFrame](../Runtime/Unity/Spatial/Frames/ReferenceFrame.cs)                                                                                                                               | One manager per active frame; local frame composition, one shared presentation target and parent-first final world writes.        |
| Pose input          | [Spatial](../Runtime/Entities/Spatial/Spatial.cs), [PoseData](../Runtime/Entities/Spatial/Input/PoseData.cs), [PoseHistory](../Runtime/Entities/Spatial/Input/PoseHistory.cs)                                                                                   | Validate and retain independent raw channels, ordering and playback history.                                                      |
| Pose presentation   | [PosePresenter](../Runtime/Entities/Spatial/Presentation/PosePresenter.cs)                                                                                                                                                                                      | Compose buffered playback, bounded prediction, packet correction, filtering and live-setting transitions before projection.       |
| Motion presentation | [Extrapolation](../Runtime/Entities/Spatial/Prediction/Extrapolation.cs), [Smoothing](../Runtime/Entities/Spatial/Filtering/Smoothing.cs)                                                                                                                       | Bound prediction and independently filter position/rotation error. Strategies provide gap algorithms; state belongs to each root. |
| Presentation state  | [PacketSmoother](../Runtime/Entities/Spatial/Filtering/PacketSmoother.cs), [PresentationTuning](../Runtime/Entities/Spatial/Presentation/PresentationTuning.cs), [PresentationSuppression](../Runtime/Entities/Spatial/Presentation/PresentationSuppression.cs) | Packet correction, live-setting transitions and owned renderer/collider suppression.                                              |
| Unity setup         | [RealmSetup](../Runtime/Unity/Authoring/RealmSetup.cs), [AnchorSetup](../Runtime/Unity/Authoring/AnchorSetup.cs)                                                                                                                                                | Own scene-configured Realms and attach their detectors/initializers.                                                              |

Runtime has no Editor, sample or SDK assembly dependency. Editor tooling references Runtime. Samples are application assemblies. Public runtime types share the `Emas` namespace; editor APIs use `Emas.Editor`. Package code targets C# 8.

### Enforced modules

The Runtime assembly contains four declared modules. [modules.json](../Tools~/Architecture/modules.json)
assigns each source file to its actual owner and lists its offered types and internal member contracts.
`Entities`, `Tracking`, `Queries` and `Views` organize Core responsibilities; these folders do not create
additional module permissions.

| Module       | Source ownership                                             | Responsibility and offered API                                                                                                                                                                                      |
| ------------ | ------------------------------------------------------------ | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Core         | `Runtime/`, except the explicit owners below                 | Tracking, Ghost/trait processing, queries, views and Unity integration. Applications use `Realm`, `Anchor`, `Presence`, `Ghost`, traits and setup components.                                                       |
| Spatial      | `Runtime/Unity/Spatial/`                                     | Independent frame registration, conversion and shared playback selection. Offers `SpatialRuntime`, `ReferenceFrame`, `FrameRegistration`, `SpatialTiming`, source/playback ports and copied projection descriptors. |
| Time         | `Runtime/Unity/Time/`                                        | Monotonic/UTC time through `ITimeSource` and `UnityTimeSource`.                                                                                                                                                     |
| SharedValues | `Runtime/Entities/Coordinates/` and `Runtime/Entities/Time/` | Coordinate conventions, numeric/geographic values and timestamp values. Owns no tracking or spatial runtime handles.                                                                                                |

```mermaid
flowchart LR
    Core --> Spatial
    Core --> Time
    Core --> SharedValues
    Spatial --> Time
    Spatial --> SharedValues
    Time --> SharedValues
```

Only these directed edges are allowed. A shared namespace, parent folder or public modifier grants no
additional cross-module access. Core's tracking adapters implement Spatial's source/output ports; construction
and registration remain in composition code. Spatial never resolves a Realm, Anchor, Ghost or Record.
Per-root pose/filter processing stays in Core and consumes Spatial's copied evaluation values.

Cross-module calls use designated exports. The internal output bridge and pure math helpers have explicit
Roslyn documentation IDs in the manifest; exporting a type does not expose all its internal members.
SpatialManager, SpatialClock and FrameSnapshot remain private to Spatial. Copied projection, source and
evaluation descriptors are checked recursively for live reference storage and returned handles.

The Roslyn checker loads Unity's actual compiler response files, references and conditional symbols. It resolves
dependencies in expressions, signatures, generic constraints and inheritance, checks internal accessor use,
and rejects both declared and resolved cycles. Assembly checks separately resolve `.asmdef` names and GUIDs,
validate source ownership and reject undeclared references/redirects. Package sample definitions and imported
copies are checked in separate contexts, matching Unity's import layout. See [Validation](Validation.md).

The checks cover the compiled Editor and available Player profiles. Reflection, serialized type names and
application callbacks do not create statically resolved dependencies and require integration review.

## Update order

Each `Realm.Update()` performs these phases:

1. Execute at most 256 queued actions present at update entry.
2. Tick current detector attachments.
3. Complete handovers and expire silent/disappeared identities.
4. For each entity, read and apply its enabled traits, invoke its `Ghost.OnUpdate`, and dispatch its complete spatial packet.
5. Publish availability, invoke `Ghost.OnAvailable()` and activate initialized roots.
6. Refresh requested views and presentation suppression.
7. Notify query observers, delivering departures before arrivals for each paired subscription.
8. After late behavior callbacks, wait for the worker cycle and apply valid completed spatial output.

Each entity's traits run before its own hook; unrelated hooks do not wait for all other trait readers. The reference-frame
entity runs first. Hooks may run before initial activation. Other hook ordering is unspecified. Prepared and disappeared
roots do not tick. Successful startup can finalize directly reported entities and invoke `OnAvailable` before the next
update, without invoking `OnUpdate`.

Built-in conversion, history, interpolation, prediction, smoothing and frame composition run on a persistent worker.
Each entity reads its enabled traits and runs `Ghost.OnUpdate` before its complete input packet is dispatched. The
reference-frame entity runs first. The worker begins each packet immediately and aligns it to the common reference time.
It drains pending input before evaluating the newest pass. Its four-packet pending queue discards the oldest waiting
observation on overflow. Full membership and retained controls preserve removals, resets and basis changes across
discarded packets. Worker state never reads Unity objects or SDK readers. The main thread applies each computed result at
most once, checking entity lifetime, source/control revisions, frame configuration and attachment identity. A changed
dependency rejects the completed batch before any observation, frame or pose is committed. Cached visibility uses the
same dependency checks.

After `PreLateUpdate.ScriptRunBehaviourLateUpdate`, the Unity player loop waits for the current worker cycle and applies
its completed results. The barrier covers all registered Realms, including manually updated Realms. A slow worker can
delay the LateUpdate tail. It does not publish input or repeat tracking callbacks. First activation, view requests and
query notifications use the regular update boundaries.

The public spatial runtime retains its identity and imports completed timing and projection values. A private runtime
uses detached source/output ports for computation. Core owns the worker and entity processing state; the existing
Core → Spatial dependency direction stays unchanged. `Realm.Update` does not wait for worker results; the late player-loop
barrier waits before applying the current cycle.
Custom filters, extrapolation/playback strategies and external source callbacks select the same engine on the main
thread. Changing execution modes transfers exclusive engine ownership after outstanding work finishes.
Platforms without worker threads use the synchronous path.
Pending Spatial roots wait for their source's first completion before activation; their eligible frame hooks still run.

Tracking assigns `Ghost.Stage` and invokes separate optional protected stage hooks. `OnPrepared` runs once after
inactive registration and before source initialization. Availability loss releases readers before `OnUnavailable`
and deactivation. Final removal clears ownership, deactivates the root, and invokes `OnRemoved` before normal
destruction. Scene changes requested by a lifecycle callback wait until that callback completes. Recovery reuses
the retained root and invokes `OnAvailable` again; metadata/source-only rebinding does not synthesize transitions.

Dispatch defers main-thread work; it does not transfer SDK callbacks between threads. Actions queued during a batch wait for a later update. A captured dispatcher belongs to one detector attachment and rejects stale callbacks after restart. The count budget does not limit callback execution time.

`Realm.Default` updates automatically. A directly constructed Realm requires explicit updates and disposal. Each `RealmSetup` owns a separate automatically updated Realm, starts after providers enable, and disposes on disable. Nested setups own their nearest Anchors. A colocated `GhostInitializer` overrides Realm-wide bindings for its Anchor.

## Spatial presentation

Raw observations, processed presentation and Unity transforms are separate state. `Double3` preserves position precision through frame composition. The spatial runtime aligns one SDK timeline using the shared `ITimeSource` and an independent clock source. Optional `BufferedInterpolation` selects a delayed presentation target; frame managers add no delay. Source filters, history and bounded prediction run before projection and are reused when an input also supplies frame origins.

A framed Anchor supplies local offsets; its manager composes the Anchor origin before the Realm projection. Unframed Anchors use the direct Realm path. Logical Anchors stay flat even when their scene transforms are nested. Managers own graph connections; `ProjectionContext` contains only its local conversion and copied source descriptor. Runtime origin edits invalidate projection settings without clearing accepted input or clock alignment.

Cartesian inputs share application units and axes. Geographic inputs use WGS84/ECEF metres and a local tangent basis at the reference. Rotation setters state their own basis and units. Attachments keep independent root lifetimes and Anchor parents while inheriting a same-Realm parent's processed pose. Missing parents and cycles suppress dependent presentation. See [Spatial](Spatial.md) for input contracts, strategies and tuning.

Range suppression affects views, renderers and colliders; tracking and queries continue. Disabling Spatial releases transform control. Views requested during update notifications use that update's shared projection. Explicit requests outside those notifications can project current input immediately.

## Failure and cleanup

| Event                                                                              | Result                                                                                                                                                                                                                                                                                                                                   |
| ---------------------------------------------------------------------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Detector lifecycle or dispatch exception                                           | Stop that attachment and remove its population; other detectors continue. Read detector `LastError` and `LastErrorContext`, then explicitly restart or replace.                                                                                                                                                                          |
| Ghost initializer, trait reader/Apply, Ghost hook or custom presentation exception | Leave only that entity unavailable and inactive. Release partial bindings and retain its original error on Ghost and Presence. Healthy siblings continue in the same detector. Reports do not rerun failed callbacks. Correct the implementation and start a new attachment. A failed followed reference freezes at its last known pose. |
| Successful restart/replacement                                                     | Reuse compatible roots and handles reported during startup handover; remove unreported identities after queued startup work and the next update complete.                                                                                                                                                                                |
| Failed restart/replacement                                                         | Remove the population; leave the failed detector attached for retry or removal.                                                                                                                                                                                                                                                          |
| Failed initial attachment                                                          | Roll back newly created records and restore prepared identities to unowned/unavailable. Multi-detector attachment rolls back newly attached detectors in reverse order.                                                                                                                                                                  |
| Disappearance or inactivity timeout                                                | Make the entity unavailable immediately. Positive grace retains an inactive root for recovery; zero removes it immediately. Trait reads do not refresh activity.                                                                                                                                                                         |
| View creation/refresh failure                                                      | Remove that view, log context and retain tracking. Retry with `Manifest` or a changed blueprint/Variant.                                                                                                                                                                                                                                 |
| Demanifest                                                                         | Cancel the view request and remove only the visual child.                                                                                                                                                                                                                                                                                |
| Anchor/Realm removal or scene unload                                               | Stop owned detectors and remove owned objects. Realm disposal also clears subscriptions, mappings and queued work.                                                                                                                                                                                                                       |

Disposal is idempotent. Disposed-Realm reads are empty and `Update()` does nothing; further configuration/subscription mutations throw. Scoped subscriptions end without synthetic departures, while global observers receive departures for matches from a disposed Realm. Consumers dispose handles and clear their retained state.

## Callback safety and internal boundaries

Application callbacks can remove, restart or create objects. Traversal snapshots membership and rechecks the current record/attachment after callbacks. Identity removal happens before Unity destruction callbacks, so cleanup from an old lifetime cannot remove a replacement with the same Key.

Initializer recursion for the same entity is rejected before metadata or bindings change. Availability and ownership versions are invalidated before binding cleanup. Readers are released before processing resets; a failed reset is logged without aborting cleanup of the remaining traits or roots. Retained errors also appear in the Ghost and Realm Setup Inspectors after the Console is cleared.

Record owns one internal binding scope per initializer generation. Typed readers cache one source-independent
packet per root read pass and share it with channel projections. Beginning a pass clears all prior packet caches,
including unused readers. Source replacement and cleanup invalidate the scope before processing resets. Presence
provides typed reader access; the scope owns no entity identity, availability or SDK source object.

`CommandQueue<T>` provides FIFO sequence tracking and a reentrancy guard. Detector dispatch drains a bounded entry batch. `SceneChangeQueue` uses a separate queue that drains nested activation/destruction changes after the current scene operation returns. This keeps scene cleanup independent of pending detector work.

Inspector edits use Unity serialization for Undo and prefab overrides. Delayed menu callbacks retain target objects and property paths, then open their own serialized state; they cannot retain per-draw state that has already been disposed. Diagnostics observe existing Realms without advancing or creating them.

## Repository layout

Keep related public types and their implementation together. The main entry points remain `Runtime/Realm.cs`,
`Runtime/Entities/Spatial/Spatial.cs` and `Runtime/Unity/Spatial/SpatialRuntime.cs`.

| Directory                                                 | Responsibility                                                                                                                                   |
| --------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------ |
| `Entities/Ghosts`, `Identity`, `Traits`, `Bindings`       | Root lifecycle/access, entity identity, trait extension and source readers.                                                                      |
| `Entities/Coordinates`, `Time`                            | The SharedValues module's coordinate/math and timestamp contracts.                                                                               |
| `Entities/Spatial/Input`                                  | Accepted pose/motion observations, geographic input caches and history.                                                                          |
| `Entities/Spatial/Filtering`                              | Observation filters and their smoothing/correction state.                                                                                        |
| `Entities/Spatial/Prediction`, `Prediction/Strategies`    | Per-root processing, prediction requests and motion algorithms.                                                                                  |
| `Entities/Spatial/Presentation`                           | Presented poses, live-setting transitions and renderer/collider suppression.                                                                     |
| `Tracking/Population`                                     | Tracked records, identity lookup and validated Kind definitions.                                                                                 |
| `Views/Blueprints`                                        | Blueprint authoring, appearance snapshots and mapping storage.                                                                                   |
| `Unity/Authoring`, `Lifecycle`                            | Scene setup components, automatic default updates and deferred scene changes.                                                                    |
| `Unity/Composition`, `Composition/Spatial`                | Core-owned phase wiring and tracking adapters implementing Spatial ports.                                                                        |
| `Unity/Spatial/Frames`, `Projection`, `Sources`, `Timing` | Independent frame registration/graph, copied conversions, source contracts and aligned timing. Playback strategies live under `Timing/Playback`. |
| `Unity/Time`                                              | The Time module's clock provider API and Unity adapter.                                                                                          |

`Entities/Spatial` belongs to Core and processes one root's input. `Unity/Spatial` belongs to Spatial and composes
frames through its designated contracts. Moving a file into either directory does not grant additional dependency
permission; [modules.json](../Tools~/Architecture/modules.json) declares ownership and permitted access.

Editor inspectors are grouped under `Inspectors/Authoring`, `Ghosts` and `Spatial`; diagnostics retain their own
feature directory. Package tests mirror the Runtime responsibilities. Shared test helpers use descriptive groups
under `Tests/Runtime/Support`. `Tests/Unity~` remains the runnable validation project and `Samples~/` contains the
four examples. See [Validation](Validation.md) for test setup and contract coverage.
