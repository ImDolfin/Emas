# Getting started

Emas tracks SDK entities as stable Presences, initializes invisible Ghost roots and adds visual manifestations when requested. Use Unity 2022.3 or newer; see [test project setup](Validation.md#open-the-included-test-project).

## Run the sample

Add `package.json` through **Package Manager > Add package from disk**, import **Quick start**, open its `QuickStart.unity` scene and press Play. One cube moves along its anchor's X axis. The scene is already configured with a reusable `Tracking.prefab`, Ghost and view prefabs, a blueprint with an inline named variant, and its camera and environment. Inspect and edit those assets before changing code. Disable and re-enable the Tracking object to exercise cleanup and restart.

## Build the same integration

The [Quick start](../Samples~/Minimal/) uses three small classes and a plain `Ghost` prefab. Put each class in its own file in an application assembly referencing `Emas.Runtime`. Imported sample files are already configured.

The saved `MarkerRoot.prefab` contains `Ghost` and `MarkerPositionTrait`; no entity subclass is required.

1. `MarkerPositionTrait : Trait<Vector3>` applies a local position. It knows nothing about the SDK or its proxy type.
2. `MarkerInitializer.Initialize` binds the configured trait to a value reader.
3. `MarkerSource` calls `Detect("one", MarkerSource.Kind, variant: new Variant("marker"))` once in `OnStart`. Later position changes do not go through the detector.

For a real SDK, pass the discovered proxy with `Detect(id, MarkerSource.Kind, variant: new Variant("marker"), source: proxy)`. The initializer resolves it directly; `SdkProxy` below stands for your SDK's concrete proxy type:

```csharp
public sealed class MarkerInitializer : GhostInitializer
{
    protected override void Initialize(Presence presence, Ghost marker)
    {
        marker.GetRequired<MarkerPositionTrait>().Bind(() =>
            (presence.Source as SdkProxy)?.Position ?? marker.transform.localPosition);
    }
}
```

The trait only consumes the mapped value:

```csharp
public sealed class MarkerPositionTrait : Trait<Vector3>
{
    public override void Apply(Vector3 position)
    {
        transform.localPosition = position;
    }
}
```

The realm reads and applies enabled, bound traits before spatial projection and query notifications. Source is weak: resolve it inside the reader and handle null if it is collected or destroyed. For immutable SDK snapshots, supply the SDK client or a stable application cache as the source. Disappearance and source handover release old readers; the initializer reconnects the same trait components when a retained Ghost returns. The sample positions are **anchor-local** Unity coordinates. For shared double-precision positions, use `Spatial` and a `Double3` trait as shown in [Spatial](Spatial.md).

Every `Trait` exposes `Ghost` for its same-GameObject root. Inside a trait, use `Ghost.Key` for identity, `Ghost.Traits` for its trait list, and `Ghost.GetRequired<T>()` or `Ghost.TryGet<T>()` for another root component. This works while the trait or root is disabled and before the first activation; a GameObject without a Ghost returns null.

### Configure the scene and view

The imported sample already contains this setup. To create it in another scene:

1. Create an empty GameObject with **Emas > Ghost** and `MarkerPositionTrait` components and save it as `MarkerRoot.prefab`. Keep its transform at the identity; this is the invisible Ghost root that receives position data.
2. Create a cube and save it as `MarkerView.prefab`. Keep its local position and rotation at zero and scale at one. Assign a material to its renderer, then remove both temporary objects from the scene.
3. Create **Assets > Create > Emas > Manifestation Blueprint**, named `MarkerBlueprint`. Set **Kind Id** to `minimal.marker` and assign `MarkerRoot.prefab` as **Ghost Prefab**. In the **Variants** table, press **+**, set **Name** to `marker`, and assign `MarkerView.prefab` in **View Prefab**. Leave **Fallback View Prefab** empty.
4. Create a scene object named Tracking. Add **Emas > Realm Setup**, **Emas > Anchor Setup** and the `MarkerSource` and `MarkerInitializer` components. On Realm Setup, assign `MarkerBlueprint` as the realm mapping for `minimal.marker` and leave **Presentation > Automatic views** enabled. On Anchor Setup, set **Anchor Id** to `quick-start`. Save the object as `Tracking.prefab` and keep its instance in the scene. Add a camera and light if the scene has none.
5. Press Play. Realm Setup creates its realm and attaches the detector, invoking `MarkerInitializer` for each detected Ghost. Emas creates a `Presence` and instantiates the authored plain `Ghost` root beneath the anchor, reads the mapped position through `MarkerPositionTrait` and attaches the cube view selected by the `marker` variant. Move Tracking to move its anchor frame.

For several appearances of one Kind, add named rows to the blueprint's **Variants** table. Each row selects one view prefab. Use names such as `small_car` and `small_car_low` for alternative LODs, and report the desired name as a `Variant` from the detector. A Kind with no blueprint still gets its Ghost root and remains visually silent until a view is configured.

Each Realm Setup owns one isolated realm and can have several Anchor Setup objects beneath it. Add one `PresenceDetectorComponent` subclass and optionally one `GhostInitializer` subclass beside each Anchor Setup. Disabling the detector stops that Anchor; enabling it starts a fresh attachment. An enabled initializer overrides Realm bindings for new roots in this Anchor. Author the Ghost type and traits in the blueprint, and override `GetRequiredContracts(Kind)` to declare the root components the initializer requires. Emas validates known Kinds before detector startup. Without a local initializer, `RegisterKind<TGhost>` can register a blueprint, bindings and required contracts together. Each root retains its chosen definition through rediscovery and handover; re-registration affects future roots. Restart the Anchor after changing its initializer configuration.

Assign blueprints on Realm Setup, at most one per Kind; all Anchors use those mappings. A blueprint without view prefabs is silent. Realm Setup starts on the first update after enable in Play Mode, updates its realm each frame and disposes it on disable or `StopRealm()`. `StartRealm()` creates a fresh realm; `realmSetup.Realm` is null while stopped. Nested Realm Setups own their own Anchors.

For integrations that already construct detectors, `IDetectorProvider.CreateDetector()` can supply a new or detached plain C# detector. `IRealmConfigurator.ConfigureRealm(Realm)` remains available for Realm-wide registration before detectors start; each active configurator runs once per Realm lifetime. Neither interface is required for component-based samples.

`Realm.Default` is still updated automatically. With `new Realm()`, register initializers and blueprints, attach detectors to anchors, and call `Update()` yourself.

### Read the Inspectors

Section descriptions live in tooltips. Configuration errors remain visible.

- **Realm Setup** groups Kind mappings, playback, reference, placement and visibility. Labels show units; rotations display Euler degrees. Startup settings become read-only while running. Stop the Realm to edit them.
- **Anchor Setup** shows identity and the connected Realm, detector and optional initializer. Disable an attached Anchor Setup to edit its identity. **Realm Setup > Presentation** controls automatic views and the shared visibility/processing distances, including during Play Mode. Ghost construction and appearance belong in the Realm's blueprint list.
- **Ghost** shows read-only identity, raw and projected pose, and editable traits. Trait settings support Undo and prefab overrides; the row menu removes a trait. Motion settings show seconds, and the strategy selector exposes each model's settings inline. Disabling the Ghost skips its `OnUpdate` hook; traits and Spatial have their own switches.
- **Window > Emas** opens the pose debugger: activate its Scene tool to compare raw observations with presented poses, pin a selected target. Its **Tracking** tab groups live data by Realm, Anchor and detector. The optional Scene view **Emas** overlay shares pose controls and a health summary. Inspection never creates a Realm or starts a detector.

### Find and manifest a presence

Ghost root GameObjects are named by their entity ID, including prefab instances. You can find an active root through Unity, for example `GameObject.Find("one")`, or use `anchor.Transform.Find("one")` to scope lookup to one Anchor and include inactive roots. Display names remain separate metadata. IDs can repeat across Kinds, Anchors and Realms; use the full Emas `Key` for an unambiguous identity lookup.

For a partial entity ID, use `realm.Ghosts` with LINQ. It contains all live tracked roots, including prepared and pending entities during initialization. Inside `GhostInitializer.Initialize`, the bound `Realm` and `Anchor` are directly accessible:

```csharp
using System.Linq;

IGhost parent = Realm.Ghosts.SingleOrDefault(ghost =>
    ghost.Key.AnchorId == Anchor.Id
    && ghost.Key.EntityId.Contains("parent-"));
```

`SingleOrDefault` returns null when no root matches and throws when the search is ambiguous. `Where(...).ToList()` returns all matches. Each `Ghosts` access creates a read-only membership snapshot; later discoveries require a fresh read. Check `IsAvailable` before consuming a root's source data. Existing queries also support LINQ but include only available Ghosts.

A query can find available Ghost roots across all live realms, including realms created later:

```csharp
Query markers = Query.All().OfKind(MarkerSource.Kind);
System.IDisposable subscription = markers.OnAvailable(ghost => Debug.Log(ghost.Name));
```

Dispose the subscription when its consumer stops. Use `realmSetup.Realm.Query(markers)` to apply the same filters to one setup.

When you know the identity, use the stable `Presence` handle. This example requests a view explicitly; turn off **Automatic views** on Realm Setup when you want to control manifestation yourself.

```csharp
Realm realm = GetComponent<RealmSetup>().Realm;
Key key = new Key("quick-start", MarkerSource.Kind, "one");
Presence presence;
if (realm != null && realm.TryGetPresence(key, out presence) && presence.IsAvailable)
{
    realm.Manifest(presence);
}
```

`realm.Demanifest(presence)` removes its view while retaining the detected Presence and Ghost root. Report another named variant from the detector to switch a requested view. `TryGetPresence` can also find an unavailable Presence during startup handover or disappearance grace; check `IsAvailable` before consuming its data. `TryGetGhost` remains available when you only need the root.

For components, use the `Detector` property as the handle. Use `anchorSetup.Anchor.RestartDetector(detector)` to restart an attached detector and `ReplaceDetector` to change its instance. A successful handover reuses compatible roots and Presence handles when IDs are reported again. Detector failure removes its population immediately, so recovery creates new handles and roots.

For root interfaces, paired query arrivals and departures, and detector replacement, import **Emas sample** and follow its [file guide](../Samples~/Example/README.md). Its Tracking prefab owns an isolated Realm Setup and a `cars` anchor; `CarSource` demonstrates replacement while the authored blueprints and variants select each view. Consumers use `IGhost.TryGet<T>` for optional root interfaces or `ghost.GetRequired<T>()` when a missing provider is an error.

## Implement your SDK detector

For scenes, subclass `PresenceDetectorComponent` and attach it beside Anchor Setup. For code and tests, subclass the plain C# `PresenceDetector` and inject the SDK through its constructor. Both use the same lifecycle hooks:

Both detector types expose public `Anchor` and `Realm` properties, bound before `OnStart` and available through `OnStop`. A `GhostInitializer` has the same direct access before `Initialize` runs and keeps it throughout the Anchor's lifetime, including detector replacement. These properties return null while detached or unbound. Reparenting an attached scene object preserves its bound context until reattachment.

| Override     | Responsibility                                                                      |
| ------------ | ----------------------------------------------------------------------------------- |
| `OnStart()`  | Read initial data or subscribe to SDK events for this attachment                    |
| `OnUpdate()` | Poll the SDK when needed; choose any polling interval in your detector              |
| `OnStop()`   | Unsubscribe and release attachment-owned resources, including after startup failure |

Call `Detect(id, kind, name, variant, capabilities, source)` when an entity arrives, and `Disappear(kind, id)` when it leaves. The optional name labels the entity; the variant chooses its appearance. The minimal sample has one permanent entity, so its detector only handles startup. The SDK proxy changes independently; Ghost traits read its mapped fields on each realm update.

For a complete-snapshot SDK, compare each successful read's IDs with `OwnedPresences` and call `Disappear` for missing IDs. Only compare omissions after a complete, successful read; a missing item in a change-only feed is not a removal. Your detector owns SDK validation and polling; Emas owns the resulting entity lifecycle.

For SDK membership events, call `CaptureDispatcher()` in `OnStart` and close each event handler over the returned dispatcher. Queue `Detect` or `Disappear` through it, retain the exact delegates, and unsubscribe in `OnStop`. Each captured dispatcher belongs to one attachment, so callbacks retained after a restart cannot change the new attachment. `OnStop` also follows failed startup; make cleanup safe when only some subscriptions were acquired. SDK clients remain application-owned.

Pass SDK capability interface types through the optional `capabilities` argument of Detect. This metadata does not add components. A realm initializer can inspect `presence.HasCapability<T>()` to bind or enable traits already configured on the Ghost. It runs again when capabilities change. Initializer, reader or trait exceptions leave only that entity unavailable; healthy siblings continue in the same detector. Inspect `presence.LastError` or select its Ghost in the Inspector. Correct the implementation and start a new attachment. Repeated reports do not rerun failed callbacks. Unbound and disabled traits do not read data.

To detect silence in a feed that should publish regularly, set `detector.InactivityTimeout = System.TimeSpan.FromSeconds(10)` before attachment. Null, the default, disables inactivity expiry. Each detection or data report resets that entity's deadline. Set `detector.DisappearanceGracePeriod` to retain a disappeared Presence and Ghost root for a while; zero, the default, removes them immediately. Disappearance makes it unavailable to queries at once. A new detection or report during grace restores the same handle and root; after grace expires, either creates a new one. Detector failure and anchor removal always remove immediately.

Call all Emas APIs, including SDK publish and disappear callbacks, on Unity's main thread. The application handles any thread transfer; a captured dispatcher defers work on the main thread and does not transfer it between threads. Copy mutable callback payloads before publishing or keep them unchanged until their queued report runs. See the exact lifecycle and trait contracts in [API](API.md).

## Keep a network vehicle fixed in Unity

For large shared positions, add **Reference Frame Setup** beside Realm Setup. Choose Cartesian or Geographic, then configure a manual origin or a complete tracked identity. Geographic traits publish `Spatial.SetGeographicPosition(new GeoPosition(latitude, longitude, ellipsoidalHeight))`; the frame projects ECEF metres into local east/up/north.

For runtime selection, enable **Follow a Ghost**, leave **Entity ID** empty, then set the live source:

```csharp
Realm realm = realmSetup.Realm;
realm.ReferenceFrame.Source = SpatialSetup.Source(realm, ghost.Key);
```

Reference Frame Setup can instead target an Anchor Setup. If both setups share one GameObject, select **Target host: Anchor** explicitly; Automatic selects the Realm. That Anchor's entities then publish local Cartesian offsets; other Anchors can keep shared coordinates or use their own frames. The spatial runtime resolves each local group first, then applies the optional Realm projection. Origins must come from the group's outer context.

Select timing independently through `SpatialSetup.For(realm).Timing`. Assign `ClockReference` explicitly when aligning to a particular SDK stream, and install `new BufferedInterpolation(0.1f)` as `Playback` when buffering is useful. Geometric sources and Extrapolation traits do not own shared clock policy.

See [Spatial](Spatial.md) for composition, source loss, runtime origin edits and conversion helpers. The **Relative world** sample uses a separate ReferenceFrameSetup for its moving origin and GeoSource for SDK input. Import it, open `RelativeWorld.unity`, and press Play.

## Troubleshooting

| Symptom                                                                | Check                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                            |
| ---------------------------------------------------------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Nothing appears                                                        | Check the Realm Setup, Anchor Setup, Manifestation Blueprint Inspector for errors. Verify the kind ID and view prefab; an available ghost may intentionally have no view.                                                                                                                                                                                                                                                                                                                                                                                        |
| A detector stops                                                       | Its Presences and Ghosts are removed. While the prefab realm runs, find the detector in `anchorSetup.Anchor.Detectors` and inspect `LastErrorContext` and `LastError`. Fix the cause, then call `anchorSetup.Anchor.RestartDetector(detector)`. If startup stopped the realm, use the Console or an application-held detector reference. **Window > Emas > Tracking** lets you select any live Realm and inspect its Anchors and detectors. The optional **Emas** overlay in the Scene view shows a compact health summary.                                      |
| `Ghost.GetRequired<T>()` reports a missing or duplicate root component | Read the entity Key, requested type, matching count and root components in the exception. In the owning Realm Setup, check the Manifestation Blueprint for that Kind and assign its **Ghost Prefab** field to a prefab with the trait on its Ghost root. A missing blueprint or unassigned Ghost Prefab supplies no prefab traits; a Ghost subclass can require components through `RequireComponent`. Anchor, child and view components are excluded. An Anchor initializer runs for every detected Kind, so check each Kind's blueprint and trait composition. |
| One view fails                                                         | Read its ghost/prefab error in the Console. Tracking stays active. Fix the cause and call `Manifest`, or change its manifestation blueprint, variant to retry.                                                                                                                                                                                                                                                                                                                                                                                                   |
| Polled entities disappear unexpectedly                                 | Check your detector's snapshot comparison and timeout. Compare omissions only for complete reads; use explicit SDK removals for change-only feeds. Exceptions escaping lifecycle methods or dispatched actions stop the detector.                                                                                                                                                                                                                                                                                                                                |
| Restart creates duplicates                                             | Unsubscribe in `OnStop`, capture a new dispatcher in each `OnStart`, and dispose consumer query subscriptions when their owner stops.                                                                                                                                                                                                                                                                                                                                                                                                                            |
| No tests appear                                                        | Open the prepared **`Tests/Unity~`** project through Unity Hub. Package import alone does not opt a consumer into tests. See [Validation](Validation.md).                                                                                                                                                                                                                                                                                                                                                                                                        |
