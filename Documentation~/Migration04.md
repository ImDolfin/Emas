# Migrating to 0.4

Ghost remains the tracked root and the entry point for traits. Existing detector publication, direct trait readers,
queries and requested views remain available. Spatial configuration now belongs to the spatial runtime and optional
reference-frame components.

| Area               | Before                                                              | 0.4                                                                                                      |
| ------------------ | ------------------------------------------------------------------- | -------------------------------------------------------------------------------------------------------- |
| Lifecycle          | Tracking state without application stage hooks                      | `Ghost.Stage` and optional protected `OnPrepared`, `OnAvailable`, `OnUnavailable`, `OnRemoved` overrides |
| Source reads       | Each trait commonly resolves the SDK source separately              | `Presence.Read` captures a typed packet; `Reader.Select` projects independent channels                   |
| Projection         | One Realm-coupled manager and reference                             | `SpatialRuntime` owns a manager for each active frame; Realm and Anchor hold optional definitions        |
| Timing             | Frame clock settings and `Realm.InterpolationDelay`                 | `SpatialSetup.For(realm).Timing`; optional `BufferedInterpolation` playback                              |
| Prediction request | A followed Ghost's `Extrapolation.PredictionTime` could drive peers | Explicit shared `SpatialTiming.PredictionTime`, independent of geometric source selection                |
| Root configuration | Root construction and visual refresh shared a snapshot              | Validated Kind definitions are captured per root; appearance refresh keeps existing roots and bindings   |
| Typed queries      | Resolve each root component after matching                          | Optional `query.Resolve<T>()` returns borrowed `(Ghost, Part)` pairs                                     |
| Dependencies       | Assembly and folder conventions                                     | Four declared Runtime modules with resolved dependency, access and cycle checks in normal validation     |

## Frames and timing

Move authored reference settings from Realm Setup to a **Reference Frame** component. Put it beside the relevant
Realm Setup or Anchor Setup. Select its target when both hosts share a GameObject. Enable, disable and host restart
register or remove its frame automatically. Scene parenting does not create logical Anchor nesting.

For code configuration:

```csharp
ISpatialSource origin = SpatialSetup.Source(realm, originKey);
realm.ReferenceFrame = new ReferenceFrame { Source = origin };
anchor.ReferenceFrame = new ReferenceFrame { Source = localOrigin };

SpatialRuntime spatial = SpatialSetup.For(realm);
spatial.Timing.ClockReference = origin;
spatial.Timing.ClockMode = TimestampClock.Simulation;
spatial.Timing.Playback = new BufferedInterpolation(0.1f);
```

Choose the clock source explicitly. It can differ from every geometric origin. Set `Timing.Playback = null` to
remove deliberate buffering. All frame sources and entity inputs use one selected presentation timestamp;
frame composition does not add another delay or prediction pass. Each Extrapolation trait retains its strategy
and independent `MaximumExtrapolation` limit.

`spatial.Tick.SourceTime` records aligned source time before presentation policy. `spatial.ProjectedTime` records
the requested time after the shared prediction interval and optional playback strategy.

Inputs in a framed Anchor are local offsets. Their placement is `inverse(realm frame) * anchor frame * local pose`.
Unframed Anchors keep the direct Realm projection path. Two frames following the same independently located source
cancel their shared pose. Different sources compose. A frame cannot derive its origin from its own local population.

Frame settings remain editable during runtime. Read sampled state through
`spatial.TryGetFrameContext(frame, out ProjectionContext context)`; frame properties describe configuration.
`context.Local` is one conversion stage and `context.Source` is copied source data. Neither contains a Realm,
Anchor or parent graph. For a manual origin, clear `frame.Source` before assigning `Position` or `GeographicPosition`.

Removing a local frame does not reinterpret retained local offsets as shared coordinates. Publish fresh input
in the new basis, or explicitly configure the Spatial input context. A missing configured origin suppresses
presentation before its first valid sample and holds its last valid projection afterward.

See [Spatial](Spatial.md) for coordinate and processing details, [API](API.md) for typed bindings and Kind
registration, and [Architecture](Architecture.md) for enforced module boundaries.
