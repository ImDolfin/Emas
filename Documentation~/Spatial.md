# Spatial input and presentation

Add `Spatial` to each participating Ghost. Its accepted source pose stays separate from its Unity transform. Realm and Anchor hold optional `ReferenceFrame` definitions; the composed spatial runtime resolves their sources and projects the population. A framed Anchor consumes anchor-local offsets. An unframed Anchor consumes shared coordinates.

`Spatial` is the single input API for position, orientation, velocity, acceleration and angular velocity. Data traits only write to Spatial in the SDK's coordinate space. Filters and Extrapolation read those cached observations; they do not own SDK inputs. Inputs can arrive before either processing component exists, and remain available when prediction is disabled or removed.

Examples assume `using Emas;` and `using UnityEngine;`. `realm`, `ghost` and SDK readings belong to the calling integration. All calls require Unity's main thread.

## Choose the input contract

| Setter                                         | Input                                                                                 | Reference space                                              |
| ---------------------------------------------- | ------------------------------------------------------------------------------------- | ------------------------------------------------------------ |
| `SetCartesianPosition(Double3)`                | Shared XYZ, or local offsets for a framed Anchor, in application units/axes.          | Cartesian input; may compose into an outer geographic frame. |
| `SetGeographicPosition(GeoPosition)`           | WGS84 latitude/longitude degrees and ellipsoidal height metres.                       | Geographic.                                                  |
| `SetEarthCenteredPosition(Double3)`            | ECEF XYZ metres.                                                                      | Geographic.                                                  |
| `SetSourceRotation(Quaternion)`                | Quaternion in configured source axes; local tangent attitude for Geographic.          | Either.                                                      |
| `SetGeographicRotation(yaw, pitch, roll)`      | Degrees: heading clockwise from true north, nose-up pitch, then right-wing-down roll. | Geographic.                                                  |
| `SetEarthCenteredRotation(rotation, bodyAxes)` | Active body-to-ECEF quaternion; default body axes are X forward, Y right, Z down.     | Geographic.                                                  |

Position and attitude arrive independently. On tracked roots, setters stage raw input for the next processing cycle.
The worker converts complete entity snapshots and publishes canonical raw observations separately from presented poses.
`Position` is Cartesian XYZ or ECEF metres, never latitude/longitude; getters expose the latest completed observation.
Channel values, flags and timestamps update together when its result is accepted. Unbound components process input
synchronously. `RotationSpace` identifies the stored quaternion basis. Check `HasPosition` / `HasRotation` before reading
channels. Convert mean-sea-level altitude to ellipsoidal height in the application.

`Realm.Update()` processes each entity's enabled traits, then its `Ghost.OnUpdate()`, before dispatching that entity's
input packet. The reference-frame entity runs first so dependent entities use its current observation. Hook writes join the
same packet. The worker starts with the first released packet and consumes later packets as they arrive.
Presentation uses the common reference time; an explicit `Timing.ClockReference` selects an independent clock.
After Unity's `PreLateUpdate.ScriptRunBehaviourLateUpdate` callbacks, Emas waits for the current cycle and applies its
completed results. This barrier covers default, setup-owned and manually updated Realms. A slow worker can delay the tail
of LateUpdate. Direct root transform edits from `OnUpdate` can be overwritten by the cycle's later result. The barrier
does not repeat detector, trait or Ghost updates. Initial availability, view activation and query notifications stay in
the regular `Realm.Update` cycle.
Spatial roots wait for their first completed source result before availability and initial activation.
An already applied result does not write the pose again. The worker aligns presentation with a usable reference;
without one, it uses available source timing without waiting for a reference packet. Geographic placement still needs
a valid origin. Queue overload drops the oldest waiting observation packet; retained channel/control state survives.
Custom filters, extrapolation/playback strategies and external sources keep their main-thread execution contract.
Configuration or ownership changes discard incompatible completed batches, including dependent attachment poses.
Continuously changing controls can delay output for the Realm; ordinary observations do not invalidate a batch.

For native ECEF attitude, decode SDK quaternion ordering and invert passive ECEF-to-body attitudes before supplying them. A custom right-handed body mapping can be passed explicitly:

```csharp
// SDK body axes: X forward, Y left, Z up.
CoordinateSystem bodyAxes = new CoordinateSystem(
    Axis.NegativeY, Axis.PositiveZ, Axis.PositiveX);
spatial.SetEarthCenteredRotation(bodyToEcef, bodyAxes);
```

Named geographic angles and ECEF attitudes retain their physical meaning independently of the source quaternion preset. ECEF attitude remains global when position changes without another attitude observation.

## Choose spatial behavior per Ghost

Author components on the same Ghost root:

| Components                        | Result                                                                    |
| --------------------------------- | ------------------------------------------------------------------------- |
| `Spatial`                         | Direct placement, attachments and range suppression.                      |
| `Spatial` + `Smoothing`           | Independently filter position and rotation correction error.              |
| `Spatial` + `Extrapolation`       | Predict motion during bounded gaps after observations.                    |
| Spatial + filters + Extrapolation | Filter observations, then predict the resulting state to the shared time. |

Smoothing, PacketCorrection and Extrapolation are behavior Traits with no reader binding. The Realm evaluates them after data traits and Ghost hooks. Attached parts inherit their parent's processed pose and bypass their own filters. Disabling Spatial releases transform control and restores presentation components it suppressed; the last world pose remains for application control.

Use one transform writer per root. Keep articulation on children; integrate dynamic physics explicitly. Root parenting stays under its Anchor, but projection compensates for that parent's placement rather than applying its offset twice.

## Configure a prefab realm

Assign Kind blueprints on `RealmSetup`, with Spatial and any motion traits already on each Ghost prefab. Add an `AnchorSetup`, detector and optional initializer per feed.

Add `ReferenceFrameSetup` beside Realm Setup or Anchor Setup. **Target host: Automatic** selects the Realm when both are colocated, otherwise the Anchor. Choose **Anchor** explicitly to frame that colocated Anchor. One enabled component may target each actual host. The Inspector owns source, coordinate convention, placement and visibility radius. Enable or disable this component to register or remove that host's frame. Authored frame edits apply while running; unchanged authoring values preserve direct edits to the live `Frame`, including across disable/enable and Realm restart.

For a tracked origin, enable **Follow a Ghost** and enter its complete Anchor/Kind/entity identity. Leave Entity ID empty to select `frame.Source` at runtime. The origin must be expressed in the outer coordinate context; an Anchor's own local child cannot define its independent world origin.

Equivalent geographic Realm setup:

```csharp
ReferenceFrame frame = new ReferenceFrame
{
    Space = ReferenceSpace.Geographic,
    Source = SpatialSetup.Source(realm, new Key("vehicles", new Kind("vehicle"), "ego")),
    UnityPosition = Vector3.zero,
    UnityRotation = Quaternion.identity,
    FollowRotation = true,
    MaxDistance = 5000.0
};
realm.ReferenceFrame = frame;
```

For a fixed origin, leave `Source` null and assign `Position` for Cartesian input or `GeographicPosition` for WGS84. Those properties always describe manual configuration. Sampled source pose and availability belong to the completed `ProjectionContext.Source`; resolving a source never writes its pose into the definition.

The origin remains editable during runtime:

```csharp
frame.Source = null;
frame.GeographicPosition = new GeoPosition(52.52, 13.405, 45);
// Or select another independent tracked source:
frame.Source = SpatialSetup.Source(realm, originKey);
```

A change is captured on the next projection pass. It does not replace the Ghosts or their bindings. Authored tracked sources reconnect when Realm Setup creates a replacement Realm. An application-assigned Source override is preserved; if it refers to the previous Realm, resolve a replacement source explicitly.

### Compose independent Anchor frames

| Realm frame | Anchor frame | Population input                     | Result                                                                                   |
| ----------- | ------------ | ------------------------------------ | ---------------------------------------------------------------------------------------- |
| None        | None         | Shared Cartesian coordinates         | Direct Unity placement.                                                                  |
| Present     | None         | Shared Cartesian or ECEF coordinates | Apply the Realm projection to each entity.                                               |
| None        | Present      | Anchor-local Cartesian offsets       | Place the local group at its independent origin.                                         |
| Present     | Present      | Anchor-local Cartesian offsets       | Resolve the local group, then project its origin and population through the Realm frame. |

Different Anchors can use different origins. An Anchor without a frame continues sharing the Realm's coordinates while another Anchor uses local offsets. Matching inner and outer origins/orientations cancel their corresponding transforms, preserving the local population offsets. There is no frame override rule.

```csharp
anchor.ReferenceFrame = new ReferenceFrame
{
    Source = SpatialSetup.Source(realm, anchorOriginKey)
};
// Ghosts in this Anchor now publish offsets such as (2, 0, 3).
```

An Anchor is a flat tracking group. Nesting its Unity Transform under another Anchor does not declare a parent frame. The standalone spatial API can connect explicit frame registrations and rejects cycles. Adding or removing an Anchor frame changes the population's input basis; publish compatible fresh input after the change. Retained local offsets are not silently reused as shared positions.

### Follow orientation

`FollowRotation = true` cancels a shared reference's full heading, pitch and roll. A local Anchor frame uses its origin to orient the local group before the outer conversion. With false, the origin supplies position without applying its attitude. Keep a cockpit camera fixed in the desired Unity reference pose; applying the SDK attitude to that camera adds another rotation.

In an aircraft-fixed view, a right-wing-down bank moves a world-stationary target on the right upward and a target on the left downward. At 30 degrees of bank, a level target 100 metres to the right has body-relative height +50 metres. A nose-up pitch moves a target straight ahead downward. A world-level view uses `FollowRotation = false`.

To compare immediate observations, disable the relevant Extrapolation, Smoothing and PacketCorrection traits, set `SpatialSetup.For(realm).Timing.Playback = null`, and allow 0.25 unscaled seconds for live-setting transitions. Accepted attitude changes retain their full angle. Unexpected direction calls for checking quaternion direction, body/world axes and the angle convention.

The Ghost Inspector shows **Observed bank** for named geographic attitudes. The pose debugger compares accepted input with presented poses and shows shared playback delay. Inspect sampled reference attitude through its projection context; these diagnostics measure processing, not the unknown age or accuracy of SDK observations.

## Choose source coordinates

`ReferenceFrame.Coordinates` maps signed source axes to Unity right/up/forward:

| Preset          | Source XYZ          | Unity right / up / forward |
| --------------- | ------------------- | -------------------------- |
| `Unity`         | Right, up, forward. | +X / +Y / +Z               |
| `EastNorthUp`   | East, north, up.    | +X / +Z / +Y               |
| `NorthEastDown` | North, east, down.  | +Y / -Z / +X               |

Custom mappings use each source axis exactly once. Quaternion conversion changes both world and local bases, including handedness. Decode SDK Euler order and quaternion conventions in the application. Prefab geometry and Unity placement always use Unity axes.

In Cartesian space the declared convention covers positions and source quaternions. In Geographic space it covers source quaternions; WGS84 and explicit ECEF setters retain their own meanings. A Cartesian setter always declares Cartesian input, even when a frame is geographic: use `SetEarthCenteredPosition` for ECEF values.

`Spatial.InputContext` exposes the input basis and axes. Coordinate mapping and scene-alignment edits reproject retained values without rewriting raw data or discarding history. Changing between shared and frame-local input, or between Cartesian and Geographic space, requires compatible fresh observations. Assign InputContext explicitly only when deliberately reinterpreting a known coordinate basis.

After a true basis change, raw channel getters, availability flags and timestamps still describe accepted SDK data. Filters, prediction and fitting history exclude incompatible channels. Each channel recovers independently: a fresh position does not revive old velocity or attitude. ResetTime does not make an excluded channel current.

## Supply SDK sample times

Pass original observation times, preferably as separate SDK seconds/nanoseconds:

```csharp
Timestamp time = new Timestamp(sdkSeconds, sdkNanoseconds);
Spatial spatial = ghost.GetRequired<Spatial>();
spatial.SetGeographicPosition(location, time);
spatial.SetGeographicRotation(heading, pitch, roll, time);
```

Use one shared SDK clock per Realm, advancing in real-time seconds. `Timestamp` assumes no epoch; `ElapsedSince` subtracts whole seconds before converting to doubles. `FromSeconds(double)` is available when the SDK already supplies floating-point time.

Channels independently reject older/duplicate timed samples. A newer stationary observation refreshes age. Untimed input clears that channel's ordering guard; repeated identical untimed positions and rotations do not refresh age. This lets prediction continue while readers reread an SDK cache between packets. Even small quaternion component changes refresh untimed rotation age; changing the attitude representation or ECEF body axes also counts as fresh input. `PositionTime` and `RotationTime` expose the accepted times.

Choose clock alignment independently of geometric frames:

```csharp
SpatialRuntime spatialRuntime = SpatialSetup.For(realm);
spatialRuntime.Timing.ClockReference = SpatialSetup.Source(realm, clockKey);
spatialRuntime.Timing.ClockMode = TimestampClock.Automatic;
spatialRuntime.Timing.ClockOffset = 0.080; // Simulation UTC is 80 ms ahead of host UTC.
```

The clock source may also supply a frame origin, but either role can change independently. No frame or Extrapolation trait implicitly selects the clock. Without an explicit clock source, relative alignment uses timed population observations. Unrelated SDK clocks need separate Realms or application-side conversion.

With Unix creation timestamps on the clock source, Emas compares creation time with UTC at receipt and takes rolling medians over its latest 31 distinct packets. Duplicate timestamps and cached rereads count once. This selects calibrated current UTC as the shared target and advances with the supplied monotonic clock between packets. Other entities cannot advance an aligned Unix clock. Replacing the clock source or resetting time clears its history.

`SpatialTiming.ClockMode` defaults to `Automatic`: timestamps within one day of calibrated host UTC are interpreted as Unix time. `Unix` forces that interpretation; `Simulation` uses an arbitrary shared epoch. Simulation-relative alignment cannot reveal absolute delivery delay.

`ClockOffset` is simulation UTC minus host UTC, in signed seconds. It applies once during Unix alignment. Calibrate independently of transport delay. Changing mode, source or calibration restarts alignment on the next pass without changing accepted SDK timestamps. Simulation mode ignores UTC correction.

`SpatialRuntime.Tick.SourceTime` records the pass's aligned source time before prediction lead and playback. `SpatialRuntime.ProjectedTime` exposes the completed shared target after those policies. Ordinary reads do not advance either value. ProjectedTime is null before timed input or after a reset. Each input retains its own sample times, strategy and prediction cap; attachments inherit their parent's result.

Call `spatialRuntime.ResetTime()` before publishing after an SDK clock restart. It resets alignment, ordering and processing histories while retaining accepted values and configuration. Construct `new Realm(timeSource)` with an `ITimeSource` when the integration supplies monotonic and UTC time; the same provider reaches spatial processing.

## Buffer packet timing before filtering noise

```csharp
SpatialRuntime spatialRuntime = SpatialSetup.For(realm);
spatialRuntime.Timing.Playback = new BufferedInterpolation(0.1f);
// spatialRuntime.Timing.Playback = null; // No deliberate buffering (the default).
```

BufferedInterpolation is an optional `IPlaybackStrategy`, selected independently of the frames. The strategy receives a derived SpatialTick whose SourceTime already includes shared lead, and selects one target before any source is sampled. BufferedInterpolation subtracts its delay from that requested target. The runtime's own Tick remains the raw aligned clock. Positions interpolate in doubles; rotations use the shortest quaternion arc. Choose a delay covering delivery variation; it adds latency and cannot reconstruct unseen motion.

Each channel retains at most 128 observations. Its buffer is allocated when the first timed observation arrives; untimed channels reserve no sample arrays. Clearing history retains any allocated capacity for reuse. Playback before retained history holds the oldest sample; playback beyond the newest uses enabled Extrapolation up to its horizon, then holds. Untimed channels do not interpolate timestamp history. Motion and all frame origins use the same selected target; a source serving multiple roles is sampled once per pass. Attachments inherit their parent's result.

Start with a short gap horizon such as 0.05 seconds and compare buffered/immediate playback using the samples. Buffers reduce packet stepping; smoothing separately reduces measurement noise. Neither guarantees exact alignment during missing data or unobserved maneuvers.

## Filter observations before prediction

The processing order is:

`Spatial input → enabled Filter traits → filtered history/playback → one prediction → reference projection`

`Smoothing` and `PacketCorrection` derive from `Filter`. They run independently of the prediction strategy, in their component order on the Ghost. Drag a trait card's grip in the Ghost Inspector to move it above or below another card; the insertion marker shows the destination. This changes the saved Unity component order and supports Undo/Redo. Place PacketCorrection before Smoothing to also smooth its correction error. No SDK reader binding is needed. Attached and distant direct-pose entities bypass the whole chain. Raw Spatial values, creation timestamps and Realm clock measurements remain unchanged.

`Smoothing.PositionHalfLife` and `RotationHalfLife` control how many unscaled seconds halve pose correction error. Zero applies that channel immediately. Supplied motion carries the estimate between observation times before the remaining error is smoothed. Linear motion uses trapezoidal velocity integration for coherent constant acceleration. Without supplied linear motion, the filter retains the effective timestamp represented by its blended position. Angular smoothing also estimates and filters motion from timed attitudes, retaining a coherent attitude/rate state instead of amplifying correction steps through a backdated angular fit. The predictor reads this filtered state and its own filtered history, so it can compensate that age instead of extrapolating from a lagging pose labeled as current.

The configured prediction limit bounds motion beyond the latest accepted SDK observation. Time needed to bring an older filtered estimate back to that observation is included automatically in the strategy interval. This does not change the shared Realm target or add a second strategy invocation. Filtering cannot reveal an unobserved maneuver: suppressing measurement noise and reacting instantly to a real discontinuity remain competing goals.

`PacketCorrection.Duration` defaults to 0.1 unscaled seconds. Position uses a cubic Hermite error curve; orientation uses a spherical cubic correction. A new pose rebases the old correction at the arrival time while retaining coherent movement. Supplied velocity and angular rates, including explicit zero rates, are authoritative. When motion is absent, the correction estimates it from incoming poses before applying its offsets. A median of the last three packet-to-packet rates prevents one position or attitude correction from becoming a speed spike. Estimates warm up from the available samples and use each channel's SDK timestamps, or arrival intervals for untimed input.

These motion estimates only continue the previous observation when a new packet arrives. They do not populate Spatial's SDK motion channels or replace the selected strategy's motion estimation. Sample timestamps stay unchanged: steady movement is preserved instead of adding the correction duration to automatic prediction time. Held or rejected packets do not restart the curve. Zero duration bypasses it. Correction state belongs to the trait, not the trajectory strategy; it also works with prediction disabled. Missing channels and clock/presentation resets clear their correction estimates.

```csharp
ghost.gameObject.AddComponent<PacketCorrection>().Duration = 0.1f;
Smoothing smoothing = ghost.gameObject.AddComponent<Smoothing>();
smoothing.PositionHalfLife = 0.08f;
smoothing.RotationHalfLife = 0.05f;
```

### Add a custom observation filter

Derive from `Filter` and override `Process(FilterState, FilterContext)`. Keep per-Ghost estimator state in that component and clear it in `OnReset`. A future Kalman filter can return its posterior pose, velocity and acceleration here, retaining the SDK time represented by each estimate. Prediction then advances that state to the Realm target.

FilterState carries nullable pose/motion channels with independent SDK timestamps. Body angular rates use model right/up/forward axes with Quaternion.AngleAxis signs; world rates use right-handed ECEF axes. FilterContext supplies coordinate metadata, local unscaled time and a helper for conversion to quaternion world angular velocity. Missing motion permits strategy estimation; explicit zero motion remains an override.

An estimator may supply a missing pose channel, such as heading derived from positions or a position estimated from other observations. Presentation uses those channel-validity results. Raw Spatial values and `HasPosition`/`HasRotation` continue to describe SDK input, and the observed-pose debugger continues to show that input. Disabling the estimator removes channels that have no raw input.

Filters receive coherent timestamp groups from retained SDK batches before prediction, and held-input updates let correction error decay between packets. Never mutate Spatial or its history from Process. Return finite observations and coherent times. An unrepresentable result falls back to the preceding valid filter output. Other application exceptions leave only that entity unavailable, with `Ghost.LastError` retained until a new detector attachment reports it. Strategies read only filtered fitting history when filters are active. Disabled filters preserve the ordinary raw-history path.

## Extrapolate motion independently

Choose **Ghost > Traits > Extrapolation > Strategy**, or assign a model in code:

```csharp
Extrapolation extrapolation = ghost.Trait<Extrapolation>();
extrapolation.MaximumExtrapolation = 0.1f;
// Choose one assignment:
extrapolation.Strategy = new ConstantAccelerationExtrapolation();
extrapolation.Strategy = new ConstantVelocityExtrapolation();
extrapolation.Strategy = new SingerExtrapolation { ManeuverTimeConstant = 0.5f };
extrapolation.Strategy = new CoordinatedTurnExtrapolation();
extrapolation.Strategy = new NoExtrapolation();
```

| Model                                        | Gap behavior                                                                                            |
| -------------------------------------------- | ------------------------------------------------------------------------------------------------------- |
| Constant acceleration (default)              | Uses supplied linear acceleration or fits missing linear/angular acceleration from timestamped history. |
| Constant velocity                            | Continue linear/angular rates, ignoring linear acceleration.                                            |
| Singer                                       | Integrate velocity with exponentially decaying acceleration; constant angular velocity.                 |
| Coordinated turn                             | Rotating-body second-order motion.                                                                      |
| Constant Turn and Acceleration (CTA)         | Coordinated turns with missing body acceleration estimated from velocity or position history.           |
| Constant Turn, Climb and Acceleration (CTCA) | Horizontal turning and tangential acceleration with constant vertical climb rate.                       |
| Spline                                       | Cubic Bézier continuation fitted to timestamped poses or SDK velocities; quaternion-log rotation.       |
| No extrapolation                             | Hold observations after recorded playback; retain interpolation and SDK motion assistance.              |

`MaximumExtrapolation` caps prediction beyond the latest accepted SDK observation; it defaults to 0.15 seconds. Larger horizons bridge longer gaps but risk overshooting stops and turns. A disabled Extrapolation trait bypasses prediction; observation filters remain independent.

### History-based constant acceleration

Constant Acceleration owns its motion estimation. SDK linear velocity and acceleration remain authoritative, including supplied zero acceleration. If acceleration is missing, the strategy fits a line through retained SDK velocities. Without enough velocity observations, it fits a quadratic through positions and obtains both acceleration and velocity at the latest observation. This avoids treating the last interval's average velocity as the current velocity while accelerating.

Angular acceleration comes from SDK angular-rate history or from consecutive quaternion arcs. Arc rates are fitted at their interval midpoints, recovering the rate at the attitude timestamp without Euler-angle wrapping. Supplied zero angular velocity holds orientation. A fixed-axis accelerating bank has an exact quaternion exponential; changing axes use bounded midpoint integration with the proper body/world multiplication order.

Fits use actual SDK timestamp differences and at most eight vector observations or nine orientations. The preferred window is 0.25 seconds; slower feeds retain the minimum two rates or three poses needed for estimation. Least-squares fitting reduces sensitivity to individual noisy samples. Degenerate or unrepresentable fits fall back to available motion. A single pose cannot provide velocity, and fewer than three poses cannot determine position-derived acceleration. Untimed observations do not invent an acceleration estimate.

The strategy reads only history eligible at its observation time, including packets received between render updates. It does not accumulate estimates from rendered transforms or keep shared mutable estimator state. Clock/presentation resets and incompatible channel or input-basis changes restart the relevant fitting windows; origin and axis-mapping edits retain history. Older compatible samples needed for playback remain available but do not re-enter a reset derivative fit. Other strategies retain their own estimation rules.

### Request actual forward prediction

Configure shared timing through `SpatialSetup.For(realm).Timing`. The Inspector's **Prediction limit (s)** remains a per-entity cap; Extrapolation has no timing override.

```csharp
SpatialTiming timing = SpatialSetup.For(realm).Timing;
timing.ClockReference = SpatialSetup.Source(realm, clockKey);
timing.PredictionTime = 0.2f;
extrapolation.Strategy = new ConstantAccelerationExtrapolation();
extrapolation.MaximumExtrapolation = 0.5f;
```

With a timed clock reference, a positive interval selects reference creation time plus that interval plus elapsed time since receipt. It replaces automatic packet-age compensation. A sample at SDK time 0.2 targets 0.4 at receipt, regardless of its measured delivery age. Zero restores automatic alignment. Changing a geometric frame or disabling an entity's Extrapolation does not change this shared selection.

Without an explicit clock source, a positive interval advances the relative aligned target. Untimed observations use receipt age plus the explicit interval. All eligible entities use the same requested lead while retaining independent channel sample times and prediction caps.

BufferedInterpolation subtracts its delay from the selected timed target. With 50 ms buffering, a 150 ms manual interval retains 100 ms at receipt. Untimed observations ignore timestamp buffering. A capped entity can stop short of `SpatialRuntime.ProjectedTime`; disabling its Extrapolation stops prediction for that entity.

The Ghost Inspector shows cached **Projected time**, **Packet age (ms)** and each channel's signed sample-to-target interval. Packet age is `SpatialRuntime.EstimatedPacketAge` in signed seconds: the calibrated median creation-to-receipt age of the Unix clock source. It excludes playback delay, explicit lead, caps and smoothing, and remains visible during manual timing. It is unavailable without Unix alignment.

Negative sample-to-target intervals are labelled **buffered**; intervals beyond the cap are labelled **over limit**. They describe the requested target, not final filtered pose or measured display latency. Inspection never updates the Realm or samples a reader.

`MaximumExtrapolation` has a minimum of 0.007 seconds. Smaller nonnegative assignments clamp to that minimum; negative or nonfinite assignments fail. The minimum does not force motion. Built-in position models require supplied or estimated velocity; acceleration alone does not invent velocity. Supplied zero motion remains authoritative. Smoothing does not require extra lead to follow known steady motion.

### Singer acceleration

`ManeuverTimeConstant` is a positive duration in seconds, default 1. Acceleration follows `a(t) = a(0)*exp(-t/tau)`; after tau, about 37% remains. Smaller tau approaches constant velocity; larger tau approaches constant acceleration. Velocity is integrated, not damped toward zero. Missing acceleration gives constant velocity.

This is a deterministic mean trajectory, with no estimator or process noise. It does not enable packet correction. Assign a new instance to blend a setting change; editing an existing instance takes effect directly. [Implementation](../Runtime/Entities/Spatial/Prediction/Strategies/SingerExtrapolation.cs).

### Spline prediction

```csharp
extrapolation.Strategy = new SplineExtrapolation();
```

Spline uses cubic Bézier continuation. It fits recent samples using their creation timestamps, anchors the curve at the newest observation, and evaluates beyond that observation. It uses up to eight samples within 0.25 seconds, retaining the minimum needed at low source rates. Two pose samples give a line, three give a quadratic, and four or more allow a cubic least-squares fit. Samples closer than 0.1 ms are skipped to avoid unstable derivatives. Resets discard the previous fitting window, and future-only samples cannot contribute.

The curve is stored as `c1*u + c2*u² + c3*u³`, with time scaled by the history span. Its equivalent Bézier controls are `B0 = 0`, `B1 = c1/3`, `B2 = (2*c1 + c2)/3`, and `B3 = c1 + c2 + c3`. Power-form evaluation avoids cancellation near the observation and preserves double-precision source offsets. See [PBRT's cubic Bézier definition](https://www.pbr-book.org/4ed/Utilities/Mathematical_Infrastructure) for the curve basis.

Supplied SDK velocities take priority over pose-derived motion. Their own timestamped histories fit quadratic velocity curves, which integrate to cubic displacement. One supplied velocity gives constant-rate motion until more samples arrive. When a fitted SDK velocity predates the pose, its curve advances that velocity to the pose timestamp. Supplied linear acceleration, including zero, sets the current curvature; linear velocity already aligned by supplied acceleration is not advanced twice. Its absence allows curvature from history. Without enough history or a supplied velocity, position holds; acceleration alone does not invent velocity. Untimed input uses supplied velocity and acceleration.

Pose-derived rotation fits quaternion-log offsets around the newest orientation, then maps the predicted offset back to a unit quaternion. Source, geographic and ECEF orientations retain their body-axis conventions. The fit stops at a shortest-arc branch jump instead of treating angle wrapping as acceleration. Supplied angular rates use their own histories and the selected body/world composition. Changing axes use bounded quaternion integration; collinear rates integrate directly. Supplied zero angular velocity holds orientation.

Select **Spline** in the strategy selector, or assign it through code. There are no extra settings or built-in packet corrections. The existing projected time, prediction cap and optional Smoothing trait still apply. Cubic continuation suits short gaps with smoothly changing motion; noisy samples or abrupt stops can produce overshoot over longer gaps. [Implementation](../Runtime/Entities/Spatial/Prediction/Strategies/SplineExtrapolation.cs).

### Aircraft body-frame dead reckoning and coordinated turns

CoordinatedTurnExtrapolation integrates quaternion body rotation and `R(t)*(vBody + aBody*t)` with closed-form rotating-vector integrals. It uses attitude sampled at the position time; future-only attitude cannot turn older motion. Missing attitude falls back to world second-order motion.

The usual [planar constant-turn model](https://www.mathworks.com/help/fusion/ug/motion-model-state-and-process-noise.html) holds horizontal turn rate and speed, with constant vertical velocity. This strategy extends turning motion into three dimensions through body rotation, as used in [rotating-body dead reckoning](https://github.com/open-dis/dis-tutorial/blob/master/DeadReckoningStateUpdate.md). Constant body velocity gives an exact circular or helical trajectory. Constant angular rate predicts attitude directly; changing angular rate requires new observations, unlike Constant Acceleration's angular-acceleration model.

When SDK velocity is missing, the strategy reconstructs the current velocity from up to eight timed positions within 0.25 seconds. It always allows the closest older sample for slower feeds. Each position chord is inverted through the same rotating-body integral before averaging, weighted by the squared time span. This recovers the endpoint tangent instead of treating the interval's average velocity as current. Supplied inertial acceleration participates in that inversion; supplied SDK velocity, including zero, overrides it. All samples must be at or before the channel's observation time and within its current estimation window. A batch received before the first update works too. Insufficient history retains the prepared velocity estimate; singular full-revolution chords are skipped. No strategy state is shared between entities.

Acceleration must be **gravity-free inertial acceleration**. The model derives `aBody = inverse(R)*aWorld - cross(omegaBody,vBody)`, avoiding duplicate centripetal acceleration. Missing acceleration means constant body velocity; supplied inertial zero is different.

Supplied/estimated rates, including zero, override the optional bank fallback. Otherwise it estimates steady coordinated turn rate `Gravity*tan(bank)/horizontalSpeed`. This assumes negligible sideslip/wind and uses ground speed. It declines near-zero speed, nearly vertical heading and bank magnitudes of 85 degrees or more. Gravity must match the distance unit; the default 9.80665 assumes metres. [Implementation](../Runtime/Entities/Spatial/Prediction/Strategies/CoordinatedTurnExtrapolation.cs).

Packet correction is authored separately through the PacketCorrection filter. It is available to all strategies.

### Constant Turn and Acceleration (CTA)

```csharp
extrapolation.Strategy = new ConstantTurnAccelerationExtrapolation();
```

Select **Constant Turn and Acceleration (CTA)** in the strategy selector. CTA extends the same three-dimensional rotating-body model as Coordinated Turn. It holds angular rate and body-frame acceleration constant over each prediction gap, integrating `R(t)*(vBody + aBody*t)` with the shared exact turn integrals. For forward motion in a horizontal plane, this reduces to the usual [constant acceleration and turn-rate model](https://autowarefoundation.gitlab.io/autoware.auto/AutowareAuto/motion-model-design.html). Acceleration changes speed along the turning path; the general 3D form also supports body-sideways and vertical acceleration. Angular rate itself remains constant during prediction.

Coordinated Turn already uses supplied inertial acceleration. CTA adds estimation when it is missing. It first fits the change in timestamped SDK velocity after removing the body's rotation at each sample time. With a current SDK velocity but insufficient velocity history, positions can determine the missing acceleration. Without supplied velocity, at least three positions jointly determine endpoint velocity and body acceleration. The position fit uses integrated rotating motion, preserving turn curvature instead of adding a world-space acceleration fit on top of it. A steady turn therefore estimates zero body acceleration without counting centripetal motion twice.

Fits use up to eight samples in 0.25 seconds, retaining the minimum needed for slower streams. All observations must belong to the current estimation window and be at or before the channel's observation time. Current/interpolated SDK velocity stays authoritative. Older held SDK velocity advances to the pose timestamp through the fit. Supplied gravity-free inertial acceleration, including zero, overrides inferred acceleration and keeps the existing `aBody = inverse(R)*aWorld - cross(omegaBody,vBody)` convention. No new SDK setters are needed.

Sparse or ill-conditioned history falls back to Coordinated Turn. Missing attitude uses Constant Acceleration's world-space prediction. Acceleration alone cannot invent velocity. Presentation and clock resets discard old fits, while immutable strategy instances may be shared. The existing projected time, prediction cap and optional Smoothing trait apply.

CTA retains the optional bank-derived turn fallback. PacketCorrection is a separate filter. Gravity remains available through code and serialization, hidden in the Inspector. [Implementation](../Runtime/Entities/Spatial/Prediction/Strategies/ConstantTurnAccelerationExtrapolation.cs).

### Constant Turn, Climb and Acceleration (CTCA)

```csharp
extrapolation.Strategy = new ConstantTurnClimbAccelerationExtrapolation();
```

Select **Constant Turn, Climb and Acceleration (CTCA)** in the strategy selector. The model holds horizontal turn rate, tangential acceleration and vertical climb rate constant over each prediction gap. Horizontal speed follows `speed(t) = speed(0) + acceleration*t`; course follows `course(t) = course(0) + turnRate*t`; height follows `height(t) = height(0) + climbRate*t`. Cartesian motion uses the configured up axis. Geographic motion uses local east/up/north at the observation and returns ECEF displacement.

Climb rate comes from supplied vertical velocity, or a linear height fit over retained positions. Vertical acceleration is excluded from forward motion and from aligning an older SDK climb rate to the pose timestamp. Horizontal velocity still aligns through the turning model. Supplied inertial acceleration contributes its along-course component to horizontal acceleration; normal acceleration is already represented by turning. Without supplied acceleration, the shared rotating-motion fit estimates horizontal velocity and acceleration. No new SDK setters are needed.

Horizontal turn rate uses the heading change implied by available angular motion and attitude. It differentiates the projected forward direction instead of taking the world-up component of angular velocity alone. This prevents pure roll at a pitched attitude from becoming a false horizontal turn. Missing attitude can use world angular rates or supplied normal acceleration. Missing angular motion can use course changes from SDK velocity or position history, then the optional coordinated bank fallback. Course-only fits refine the turn rate to remove residual lateral acceleration. Supplied zero angular rate overrides turn inference.

Attitude retains full body/world angular prediction. When angular motion is unavailable, inferred course motion can advance yaw while retaining the observed bank and pitch. Roll and pitch do not rotate the separate climb velocity into lateral motion. Fits use at most eight eligible observations from a short window, with bounded course refinement. Sparse input lowers the estimate order; acceleration alone cannot invent velocity. Current SDK motion, estimator resets, shared projected time and prediction caps retain their existing contracts.

PacketCorrection and Smoothing run before this strategy when authored on the Ghost. Gravity stays available through code and serialization, hidden in the Inspector. [Implementation](../Runtime/Entities/Spatial/Prediction/Strategies/ConstantTurnClimbAccelerationExtrapolation.cs).

## Supply SDK motion

Linear vectors use source units/second and units/second squared. Cartesian setters use configured shared axes; ECEF setters use XYZ metres; geographic setters accept ENU (X east, Y north, Z up) at an explicit SDK tangent origin:

```csharp
spatial.SetGeographicVelocity(enuVelocity, sdkTangentOrigin, velocityTime);
spatial.SetGeographicAcceleration(enuAcceleration, sdkTangentOrigin, accelerationTime);
```

The origin is the entity location for local ENU or the SDK's fixed origin for shared ENU; it is independent of the presentation reference. Acceleration must have gravity removed. Convert body-frame linear vectors using raw SDK attitude at the motion timestamp, never the projected Ghost transform.

Angular vectors always use **radians/second**:

| SDK vector         | Setter                                             |
| ------------------ | -------------------------------------------------- |
| World ENU          | `SetGeographicAngularVelocity(rate, origin, time)` |
| World ECEF XYZ     | `SetEarthCenteredAngularVelocity(rate, time)`      |
| Aircraft body axes | `SetBodyAngularVelocity(rate, bodyAxes, time)`     |

```csharp
// Default body axes: X forward, Y right, Z down.
spatial.SetBodyAngularVelocity(new Double3(rollRate, pitchRate, yawRate),
    CoordinateSystem.NorthEastDown, angularTime);
```

Body rates are true angular-vector components, not Euler-angle derivatives. A body-axis mapping does not turn world ENU into body rates. World ENU uses the right-hand rule: positive up turns north toward west, opposite to positive geographic heading. World rates compose before attitude; body rates compose after it. Handedness conversion preserves rotation sense. `AngularVelocity` exposes model right/up/forward rates for body input (`-pitch, yaw, -roll` for the default) or ECEF for world input.

Motion is sampled at each pose channel's own observation time; future-only samples are excluded. Accepted angular body/world frame changes clear incompatible history. Call `ClearVelocity`, `ClearAcceleration` or `ClearAngularVelocity` when a supplied channel disappears; clearing angular velocity restores history estimation. Resetting estimates retains supplied channels.

## Input and prediction work

Separate physical-value traits all use Spatial setters. Each root shares geographic tangent calculations across position, velocity, acceleration and angular input. Unchanged geographic input reuses its conversion. Height-only changes preserve vector axes. Explicit SDK tangent origins stay independent for each motion channel, and stale packets still validate their input. Motion setter names, units, timestamp ordering and zero overrides retain their meaning; replace the former Extrapolation receiver with Spatial. Prediction strategy, interval and limit remain Extrapolation settings.

Bound trait readers continue running each update. Unbound and presentation-only traits skip the reader pass. Ownership and source-generation checks remain immediately before each application reader and Ghost callback, including removal, restart and replacement during callbacks.

Built-in strategies reuse prepared motion on their owning Spatial component. Preparation depends on observations, eligible history, source axes and model settings. Position and orientation keep independent sampling times. New observations, history resets and live model-setting changes invalidate the relevant preparation. Shared strategy instances retain no mutable entity state.

## Implement a custom strategy

Implement `IExtrapolationStrategy.Predict(PredictionRequest)` with a deterministic, non-mutating method. Emas invokes it once per eligible Ghost per Realm projection. The result supplies both pose channels and their velocities to presentation after all observation filters have finished. Live settings edits reuse the previous presentation and its motion instead of evaluating the old strategy again. Separate explicit Realm projections can run within the same Unity frame and each receives its own prediction.

The request supplies an interpolated base `Position` and `Rotation`, independent `PositionSeconds` and `RotationSeconds`, and a time-aligned `ExtrapolationContext` for each channel. Intervals are nonnegative and already capped. Return an absolute `Prediction` in the same position coordinates and rotation representation. Its velocity uses source units per second; its angular velocity uses the world axes of the returned quaternion, in radians per second with Quaternion.AngleAxis signs. At zero duration, retain that channel's base pose. Retain missing channels as well.

`request.CreatePrediction(displacement, rotationOffset, velocity, angularVelocity)` converts model angular axes and composes offsets for you. Its angular inputs use the rotation context's model body/world convention. For example:

```csharp
[Serializable]
public sealed class CustomVelocity : IExtrapolationStrategy
{
    public Prediction Predict(PredictionRequest request)
    {
        Double3 velocity = request.PositionContext.Velocity.GetValueOrDefault();
        return request.CreatePrediction(velocity * request.PositionSeconds,
            Quaternion.identity, velocity);
    }
}
```

Each context contains filtered poses with their own timestamps, time-aligned observation pose/motion, supplied/estimated provenance, world/body angular convention and coordinate metadata. Both contexts are captured before the call. TryGetPositionSample, TryGetVelocitySample, TryGetRotationSample and TryGetAngularVelocitySample expose the current estimation history at or before ObservationTime: filtered observations when filters are active, raw observations otherwise. Read these bounded live views only during the strategy call; they allocate no memory and do not mutate or interpolate observations. World angular samples remain ECEF even when the prepared AngularVelocity was converted to tangent axes. Newest motion timestamps may be later than effective sampled motion. Emas owns interpolation, timing limits and per-root histories.

A `[Serializable]` concrete class with a public parameterless constructor appears in the selector with its serialized settings. Runtime-only implementations need no serialization attribute. Null assignment is rejected; missing serialized references use the default strategy. Replace instances for a blended live transition; in-place setting edits are immediate. Finite-result overflows reported as `ArgumentOutOfRangeException` fall back to observed pose. Other application exceptions leave only that entity unavailable, with retained diagnostics. Correct the implementation and start a new attachment.

## Attach and detach entities

```csharp
Spatial part = partGhost.GetRequired<Spatial>();
part.Attach(new Key("vehicles", vehicleKind, vehicleId),
    new Vector3(1, 0, 2), Quaternion.identity);
// Publish coherent absolute release pose/motion before detaching.
part.Detach();
```

Parents use complete same-Realm Keys and may arrive later or belong to another Anchor. Offsets use Unity local axes/units, independently of source presets and parent scale. An SDK forward/right/down offset becomes `(Y, -Z, X)`. Keep Spatial enabled. Parent-first projection resolves chains without reparenting roots or sharing their lifetimes.

While attached, a Ghost does not evaluate prediction, packet-correction previews or smoothing. It inherits its parent's presented pose directly. Attach and Detach reset processing once; attached updates do not repeatedly reset filters or histories. Spatial still accepts absolute pose and motion inputs for later Detach. Those unused absolute timestamps do not drive the Realm clock, and an attached root is not used as a followed reference.

Missing/unavailable/out-of-range parents and cycles suppress dependent presentation while keeping entities tracked/queryable. Breaking the condition resumes projection. Application-positioned parents without enabled Spatial also work. Attached parts still cache absolute input; Detach resumes it on the next projection. Missing absolute position stays hidden; stale input can jump. Follow the vehicle's absolute input rather than an attached part as the reference.

## Preserve precision before Unity

Subtract reference positions in doubles before casting to Unity floats. Converting an already-rounded global Vector3 cannot recover precision. Cartesian projection applies source-axis mapping, optional inverse reference orientation, then desired Unity alignment. Geographic projection derives local east/up/north at the moving reference and retains Earth curvature.

Geographic distance/range is straight-line ECEF distance in metres, not surface distance. At exact poles, longitude zero defines the tangent axes. Keep the desired Unity reference near the scene origin. Network scenery should share projection; a local cockpit may remain fixed.

## Realm presentation policy

**Realm Setup > Presentation** owns automatic view requests and a shared processing radius. Automatic views requests configured views for available entities, including existing entities when enabled. Turning it off stops future automatic requests and retains existing views. Manual requests remain available.

**Realm Setup > Playback** optionally installs BufferedInterpolation. Frame placement and visibility radius belong to each ReferenceFrameSetup. Unchanged authored settings preserve direct runtime edits.

```csharp
SpatialRuntime spatialRuntime = SpatialSetup.For(realm);
spatialRuntime.ProcessingDistance = 2000.0;
// spatialRuntime.ProcessingDistance = null; // Process every distance.
```

Inside and on the positive finite radius, inputs use configured filtering, buffering, prediction and smoothing. Outside it, the spatial runtime projects accepted raw poses directly. Tracking, readers and view requests continue; raw values and trait settings remain intact.

Shared inputs measure distance from the shared reference, or source zero without one. Framed Anchor populations measure their local offsets. Geographic shared inputs measure ECEF chord metres. Unity Transform nesting and scene alignment do not change these double-precision distances.

Frame origin sources retain processing so distant direct inputs remain coherent with their frame. Attachments inherit their parent's processed or direct result. Crossing the processing boundary clears old processing state; returning starts with current input. `ReferenceFrame.MaxDistance` independently controls visibility for that frame's population.

## Limit distant presentation

`MaxDistance` is a positive optional radius in source units (metres for Geographic); null disables the limit. Both the buffered observation and processed pose must fit the reference/range and finite Unity floats. Missing raw input invalidates presentation history; an otherwise valid filtered pose outside range keeps settling rather than repeatedly resetting.

Suppression hides views, root renderers and colliders while tracking/query membership and scripts continue. `Spatial.IsInRange` describes the latest projection. Requested views return automatically when presentable; `Demanifest` cancels the request. Disappearance and detector failure have separate tracking lifecycles.

## Reference loss and conversion helpers

A missing source makes the completed `ProjectionContext.Source.IsAvailable` false while its last valid pose and tangent axes remain available. Before any valid origin, the runtime has no context and suppresses dependent presentation. Tracking and query membership continue.

`ReferenceFrame.HasPosition`, `Position` and `Rotation` describe manual configuration. Use the runtime to inspect the sampled frame:

```csharp
ProjectionContext context;
if (SpatialSetup.For(realm).TryGetFrameContext(frame, out context))
{
    SpatialSource source = context.Source;
    LocalProjection local = context.Local;
    // source contains copied pose, basis, timestamps and current availability.
}
```

The context contains no Realm or Anchor handle. `Local` converts one stage; it does not apply parent frames. Shared Cartesian runtime contexts accept canonical Unity-axis source coordinates; normalize raw input using its `SpatialInputContext.Coordinates` first. Geographic contexts accept ECEF metres. Frame-local contexts accept declared local offsets. For a complete composed observation-to-scene pose, use `spatial.TryGetObservedUnityPose(out Pose pose)`.

| LocalProjection helper                                     | Use                                                                                    |
| ---------------------------------------------------------- | -------------------------------------------------------------------------------------- |
| `TryToUnityPosition(position, out result)`                 | Convert one stage; false without an origin, beyond range or unrepresentable as floats. |
| `ToSimulationPosition(unityPosition)`                      | Inverse local stage; shared Geographic returns ECEF.                                   |
| `ToGeographicPosition(unityPosition)`                      | Inverse shared WGS84 stage.                                                            |
| `ToUnityRotation` / `ToSimulationRotation`                 | Attitude conversion; geographic overloads accept an entity location.                   |
| `ToUnityEarthCenteredRotation` / `ToEarthCenteredRotation` | ECEF attitude conversion with explicit body axes.                                      |
| `DistanceTo` / `IsWithinDistance`                          | Distance in the captured input basis.                                                  |

For standalone conversion, construct a validated `LocalProjection` from explicit origin, axes and alignment, or register a frame with `SpatialRuntime.RegisterFrame` and read `FrameRegistration.Context` after `Update()`. Dispose registrations and standalone runtimes when finished.

Removing a Realm frame restores direct shared Cartesian placement. Removing an Anchor frame changes local input into shared input; publish compatible fresh data before expecting presentation to resume. `GeoPosition` conversion helpers remain usable independently of tracking.

## Compare observed and presented poses

Open **Window > Emas > Pose debugger** and click **Activate pose tool**, or choose **Emas pose comparison** from the Scene tools menu. The Emas Scene overlay shares the same target and drawing controls. In Play Mode, the Ghost Inspector's **Inspect poses in Emas** shortcut opens the debugger, activates the tool and pins that Ghost. The Inspector hides **Identity**, **Spatial pose**, the **Pose debugger** shortcut and live prediction readouts outside Play Mode. Trait authoring stays visible on prefabs. Adding or removing traits updates component-card visibility after Unity's current Inspector pass, retaining Undo and prefab settings.

Cyan marks the latest accepted absolute observation; magenta marks the presented root after extrapolation, packet correction and smoothing. Both use the same cached presentation reference, so the followed Ghost's raw marker can differ from its origin. A yellow line connects their positions. Enable each marker, labels and the connection independently and adjust the marker size; axes use red X, green Y and blue Z. Gizmos draw while the pose tool is active.

With no pinned target, selecting a Ghost or one of its view objects compares that root; multiple selected view objects on one Ghost produce one comparison. **Pin** retains the first target while you select other objects. **Selection** resumes following selection. **Frame comparison** fits both markers in the Scene view. The window shows the active strategy, maximum prediction horizon, shared playback delay, source timestamps, position/angular differences and observed/presented Unity poses. Tracking health remains under its **Tracking** tab.

Observed position and attitude retain their independent sample times. The gizmo represents accepted input at those times, while the presented root includes the configured processing. Missing attitude draws only a position marker. Attached roots compare their cached absolute observation with their attached presentation.

Target differences exclude prediction and filtering of the followed reference, because both markers use that same reference. A stationary target can show zero difference even while reference prediction rotates it across the scene. Select and pin the source Ghost to inspect its own position and angular differences. These differences measure processing, not error against the true aircraft pose. Position smoothing can also offset prediction, so a small net difference does not prove prediction is inactive.

For a cockpit with a fixed camera, a small reference-angle error grows with target range and offset. A one-degree pitch error moves a target about 17.5 metres vertically per kilometre forward; a one-degree bank error moves it about 17.5 metres vertically per kilometre sideways. This can make distant targets jitter while their own observed/presented markers overlap.

To isolate maneuver drift, disable Extrapolation on the reference only and wait at least 0.25 unscaled seconds for the live-edit transition. If the wrong-direction movement remains, inspect the raw reference attitude, source-axis mapping and sample times.

If it disappears, check supplied angular-rate signs, units and body/world axes. `ClearAngularVelocity()` selects estimation from timed attitudes instead of supplied rates; noisy attitudes can make this estimate noisy too.

To isolate Constant Acceleration from observation filtering, disable Smoothing, PacketCorrection and any custom Filter traits on the tested Ghost. These filters run independently of the prediction strategy; disabling Smoothing alone leaves other enabled filters active. Prediction still uses estimated relative packet age, which can be close to zero for the freshest stream. The maximum horizon is a cap, not a fixed lead or a correction for unknown absolute latency.

The Editor controls only read existing state. For application diagnostics, call `spatial.TryGetObservedUnityPose(out Pose pose)` on the main thread after `Realm.Update()`. It projects Cartesian, geographic and ECEF observations, including custom body axes, through the cached reference and its range limit. False means the observation cannot currently be projected. Reads preserve observations, filters and transforms.

## Run the examples

[Relative world](../Samples~/RelativeWorld/README.md) demonstrates WGS84 input, noisy/delayed observations, a moving reference and attachable bird feet. [Aircraft formation](../Samples~/AircraftFormation/README.md) demonstrates independently timed aircraft and angular presentation. Their guides describe controls and defaults; initializers show SDK-to-trait mappings.
