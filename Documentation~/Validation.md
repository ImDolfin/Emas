# Validation

## Open the included test project

1. In **Unity Hub**, use **Add project from disk** and select **`Tests/Unity~`** inside this repository.
2. Open it with **Unity 2022.3.62f3** and wait for package import and compilation.
3. Open **Window > General > Test Runner**; choose **Run All** in **EditMode**, then **PlayMode**.

Failure-path tests capture and verify their declared exception messages. Their Test Runner output and exported XML contain short `Verified expected failure` entries. Unexpected errors still reach the Console and fail the test.

The saved project already includes Test Framework, package test registration and imported samples. No manifest editing is needed. Sample scenes are under `Assets/Samples/`. The repository root contains the UPM package; opening that root as a Unity project does not load this configuration.

For standalone validation, select Windows in Build Settings and choose **Run all in player** in Test Runner (Windows Mono build support required). Close other Unity editors during player runs so they cannot intercept the test connection. The prepared project enables full scene and domain reload.

Required project files are Git-tracked; generated output is ignored. The `~` suffix excludes the nested project from package import. After changing `Samples~/`, update the corresponding folder in `Tests/Unity~/Assets/Samples/`; EditMode tests detect differences.

## Command-line validation

On Windows, install and activate Unity **2022.3.62f3**, close the included project in any other Unity editor, and run from the repository root:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\Tools~\Validate.ps1
```

The execution-policy override applies only to this PowerShell process; it does not change the machine's saved policy. The script runs EditMode and PlayMode sequentially against `Tests/Unity~`. It discovers the standard Windows Unity Hub installation; use `-UnityPath 'D:\Unity\2022.3.62f3\Editor\Unity.exe'` or the `UNITY_PATH` environment variable for a different location. Use `-TestPlatform EditMode` or `-TestPlatform PlayMode` to run one suite.

Each selected suite replaces its XML report and editor log in `TestResults/Validation~/`. EditMode runs with a graphics device for Inspector GUI interaction; PlayMode retains `-nographics`. Both run in batch mode. The command waits for Unity to exit, attempts both selected suites even if one fails, and returns a nonzero exit code for editor errors, missing or malformed XML, unsuccessful results, or zero discovered tests. Generated reports stay out of version control. The `~` suffix excludes validation output and `Tools~` from Unity package import, so growing logs cannot trigger repeated imports.

### Architecture and assembly contracts

The normal validation script checks package metadata before Unity import, then runs the architecture gates
after compilation. Install the .NET 9 SDK for this development tooling; it is not a package runtime dependency.
To repeat the gates against an already compiled test project:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\Tools~\Architecture\Check.ps1
```

The checker verifies its positive/negative controls before analyzing production. `modules.json` assigns actual
source ownership and declared exports; resolved C# symbols enforce permitted edges, internal access and cycles.
The assembly gate resolves names and metadata GUIDs in package/imported-project contexts and rejects missing
or ambiguous references, ownership redirects, forbidden references and compilation conditions.

Production analysis uses current Unity response files, their references and defines. It requires an Editor
profile and records each discovered profile, source hashes and outcome in
`TestResults/Architecture~/profiles.json`. Stale or missing Player inputs are reported as unchecked.
After a real Player build, pass `-RequirePlayer` to require Player coverage as well. A passing Editor run
does not validate absent Player branches. The wrapper also copies the profile receipt to
`TestResults/Validation~/ArchitectureProfiles.json` for CI upload. External assembly permission uses resolved
symbols and installed platform-reference paths; an SDK assembly name cannot grant access. Installation discovery
targets the Windows Unity layout used by this runner. Reflection, dynamic invocation, serialized type names and
unexecuted source generators remain outside this check.

## GitHub Actions

[The validation workflow](../.github/workflows/validation.yml) runs the same script on pushes, pull requests from branches in this repository, and manual dispatch. It uses a **self-hosted Windows x64 runner** with the custom label `unity-2022.3.62f3` and an installed, activated Unity **2022.3.62f3** editor. Register a current GitHub Actions runner under **Settings > Actions > Runners**, add that label, and ensure the account running the runner can use the activated editor. The pinned actions require runner version **2.327.1 or newer**. Install Unity in the standard Hub location or set `UNITY_PATH` in the runner's environment before starting it.

Both suites run sequentially, and XML reports and editor logs are uploaded even when a suite fails. No Unity account credentials or license files are passed to a third-party action. A matching runner must be online before jobs can execute. CI covers editor EditMode and PlayMode; standalone player validation remains the manual step described above.

The workflow skips fork pull requests, but contributors can modify workflow files. Restrict this self-hosted runner to trusted code through repository access and workflow-approval settings; the YAML condition alone is not a security boundary. Review external changes before running them on the machine. See [GitHub's self-hosted runner guidance](https://docs.github.com/en/actions/how-tos/manage-runners/self-hosted-runners/add-runners).

## Test in an existing Unity project

Importing a UPM sample copies sample assets into that project. It does not import the included test project's settings. To run the package tests there, install Test Framework and add `com.emas.core` to the top-level `testables` array in that project's `Packages/manifest.json`, preserving existing entries:

```json
"testables": ["com.emas.core"]
```

Reopen Unity if the tests remain hidden. [Unity requires this opt-in for installed package tests](https://docs.unity3d.com/2022.3/Documentation/Manual/cus-tests.html). Use the included test project above to avoid this manual setup.

### Build a test Realm

Add `Emas.Testing` and `Emas.Runtime` to your test assembly's references. Enable the package's `testables` entry as above.
Import the `Emas.Testing` namespace in your test code. The helpers use the same Realm, detector, and trait APIs as the
application.

```csharp
using Emas;
using Emas.Testing;

// In a Unity PlayMode test, using your own Kind and initializer.
var source = new TestDetector();
using var realm = new TestRealmBuilder()
    .ConfigureRealm(value => value.ReferenceFrame = new ReferenceFrame
    {
        Space = ReferenceSpace.Geographic,
        GeographicPosition = new GeoPosition(52.52, 13.405, 45)
    })
    .AddInitializer(markerKind, new MarkerInitializer())
    .AddAnchor("test", source)
    .Build();
Presence marker = source.Publish("marker-1", markerKind, source: markerReading);
```

- Derive from `TestInitializer<TGhost>` and override `Initialize(Presence, TGhost)` to seed data or bind the same traits
  your application uses. For a geographic pose, call `Spatial.SetGeographicPosition` and `Spatial.SetGeographicRotation`
  on the Ghost. Keep the published source object alive while the Ghost needs it.
- Derive from `TestDetector` to publish in `OnStart` or to simulate source updates in `OnUpdate`. Use `Publish` and `Remove`
  on an attached detector. Use the same Kind and blueprint as your application to exercise its root and view contracts.
- Call `realm.Update()` as the test advances. In PlayMode, yield frames until `marker.IsAvailable` before asserting a pose
  produced by the worker. Use `WithTimeSource` to control timestamps. Dispose the Realm to release its Anchors and Ghosts.

The [consumer PlayMode test](../Tests/Unity~/Assets/Tests/Runtime/TestingLibraryTests.cs) contains a complete geographic
example, including both subclasses and position and heading assertions.

## What the tests cover

Tests exercise public Emas APIs, supported detector extension points and Unity serialized authoring. They do not use friend assemblies or reflection into private package state. Each test's XML summary states its consumer contract.

Ghost lifecycle coverage checks preparation, data/projection readiness before availability, activation/query ordering,
retained-root recovery, initialization and hook failures, reentrant removal, reader cleanup, and external component
destruction. Typed-query coverage checks unique root contracts, disabled and replaced components, enumeration
snapshots with live data, and equal Keys across different Realms.

Typed-binding coverage checks shared packet capture, independent timestamps, unchanged versus explicit zero data,
channel clearing, temporary unavailability and explicit recovery, weak and destroyed sources, source replacement,
and stale results or failures from reentrant readers.

Ghost Inspector authoring coverage uses GUI drag events to verify trait/filter component order, deferred moves in both directions, visibility and setting preservation, Undo/Redo, rejection of cross-root drops and prefab persistence.

Prediction-limit coverage checks the 7 ms minimum through API assignments, runtime deserialization and live Inspector edits, plus disabling and re-enabling prediction while retaining supplied motion.

Spatial input coverage checks independent coordinate origins and timestamps, data supplied before prediction is added, retention after removing prediction, motion-assisted smoothing without Extrapolation, and attachment processing/clock bypass with clean recovery on Detach.

Worker coverage checks per-entity trait and Ghost packet ordering, deferred result visibility, retained channels during input bursts,
reference placement, reset/lower-timestamp recovery, replacement lifetimes and main-thread custom-strategy handoff.
Deterministic spatial math scenarios use a custom pass-through playback strategy to exercise the same engine through
its synchronous extension path. Worker scenarios yield Unity frames until their public completion condition holds.
Late collection coverage checks current-cycle application after all script LateUpdate callbacks without additional input callbacks,
and rejects results when prediction settings change between the normal update and late collection.

Custom strategy coverage checks one full-pose Predict call per eligible Ghost per Realm projection, independent channel sampling times, filtered pose/motion input and one full-pose result, coherent context capture and live edits without old-strategy reevaluation. Attached, distant and disabled roots retain their prediction bypass contracts.

Shared-clock coverage checks calibrated packet ages, independent clock sources, one aligned tick before lead/playback,
cached reads, reset/disposal boundaries and extreme epochs. Explicit timing coverage switches shared intervals,
restores automatic timing at zero, samples newer peers from history and retains independent prediction caps.

Frame composition coverage checks mixed local/shared populations, independent origins, same-origin cancellation,
double-precision composition, scene-parent compensation, attachments, held origins and automatic component registration.
Processing coverage separates reader release from estimator reset, excludes incompatible pose/motion history after a
basis change, preserves history across origin/axis edits, releases unused source ports and bounds cached live-tuning
trajectories when playback precedes the oldest retained sample.

| Area             | Contracts                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                           |
| ---------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Entities         | Identity, variants, root-only contract lookup, duplicate/missing diagnostics, inactive trait access, membership snapshots and double-precision/time values.                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                         |
| Tracking         | Detection, initialization, availability, inactivity/grace, dispatch generations, bounded queues, rollback, entity failure isolation with healthy siblings, retained diagnostics, partial-binding cleanup, recursive initializer rejection, initialization on a fresh attachment, compatible handover and population replacement during update callbacks.                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                            |
| Queries          | Available-root filtering, immutable descriptions, global Realm scope, paired membership notifications, live component membership and subscription cleanup.                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                          |
| Views            | Blueprint snapshots, named/fallback appearance selection, requested-view lifetime, isolated presentation failures and shared projection during manifestation.                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                       |
| Spatial          | Coordinate handedness, WGS84/ECEF conversion, independent pose channels, followed references, passive observed-pose projection, attachments, range suppression and recovery.                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                        |
| Motion           | Shared timestamped playback, packet ordering and clock restart; automatic Unix creation-age compensation, projected-time diagnostics, reference clock modes and shared peer targets; bounded strategy predictions and actual forward intervals across all moving models; spline continuation with cubic position/rate histories, sparse fallback and quaternion frame handling; strategy-owned linear/angular acceleration fits, irregular/noisy and independently timed histories, read-only history eligibility, live history resets during strategy composition, independent geographic input origins and height changes, SDK overrides, mixed-axis rotation, shared-instance isolation and reset recovery; constant-rate flight under uniform transport latency without a fresh clock witness; supplied/estimated rate provenance and input changes made inside a custom strategy; cached untimed attitude age and recovery after small or representation changes; Realm-wide processing distance across Anchors, direct distant poses, reference exclusion and fresh boundary recovery; supplied/estimated angular motion assistance, correction filtering with cubic correction enabled and large timestamp jumps; live tuning; Singer integration; rotating-body trajectories, CTA acceleration fits from poses/SDK velocity with source/ECEF axes and SDK overrides; CTCA independent climb, course-only estimates, roll/pitch isolation and vertical-acceleration exclusion, endpoint velocity recovery from position chords, cold packet batches and reset windows; high-rate followed-reference bearings and reversed-rate controls; per-root isolation. |
| Unity setup      | Realm/Anchor ownership, provider/initializer context, startup, restart, disable/reparent behavior and automatic updates.                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                            |
| Editor authoring | Configuration validation, visible root fields, exclusive trait controls with deferred component-card changes during Inspector creation, multi-object strategy layout, Undo/Redo, prefab persistence, live tuning, Realm-wide presentation policy and live view/processing radii and passive Scene-tool activation/pinning.                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                          |
| Samples          | Runnable authored scenes, SDK replacement, scoped query consumers, geographic and aircraft motion under delay/jitter/noise, and byte-for-byte imported-sample consistency.                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                          |

Keep coverage focused on distinct contracts and meaningful failure/recovery boundaries. Strengthen existing scenarios when possible. Avoid private helpers, trivial constants, redundant permutations and removed implementation behavior. Imported-sample consistency checks are required.

Observation-filter coverage checks component ordering, custom protected Process extensions, separate filtered fitting history, pose-only filter age compensation, angular frame changes with independent timestamps, invalid-estimate recovery and attached/distant bypasses. Packet-correction coverage checks inferred motion with timed batches and untimed streams at the automatic target, supplied zero-rate priority, isolated pose corrections and estimator reset. Prefab serialization covers the independent PacketCorrection duration.

Player allocation coverage checks warmed fresh and held geographic observations with bound traits, smoothing and active prediction. It calibrates the `GC.Alloc` recorder with an empty operation and a known allocation before requiring zero events. Editor allocation counts are outside this contract. The estimated-turn correction test uses an injected 90 Hz clock and retains its angular error limits.

Packet-filter coverage retains channel order and values across complete packets, queued batches and SDK writes from filter callbacks.
