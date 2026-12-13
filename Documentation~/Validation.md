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

The suite exercises public Emas APIs, supported detector and filter extension points, and Unity's serialized
authoring APIs. Test summaries identify the consumer contract. Shared setup belongs in private methods,
with the action and expected result visible in each test. Keep cases that protect distinct behavior,
failure recovery, or integration. The imported-sample consistency checks are required.

| Area | Representative contracts |
| --- | --- |
| Tracking and binding | Identity, lifecycle and recovery, stale dispatch and readers, isolated failures, typed packet timestamps and channel clearing. |
| Queries and views | Realm scope, membership notifications, blueprint variants and fallbacks, and requested view lifetime. |
| Spatial projection | Direct Unity poses without a reference, local frame composition, WGS84 and ECEF, attachments, and range recovery. |
| Motion | One or more representative cases per built-in strategy, a shared playback target, packet ordering and reset, and live strategy changes. |
| Unity setup | Prefab ownership, automatic updates, late Anchor configuration, reparenting, and startup recovery. |
| Editor authoring | Serialized validation, trait drag and Undo, prefab persistence, live tuning, and passive diagnostics. |
| Samples | Authored scenes, SDK replacement, scope across Realms, delayed geographic and aircraft motion, and imported assets. |

Prediction tests use an injected clock when the contract does not depend on Unity frames. A combined
smoothing and prediction test checks that a sample at time 5 is smoothed to time 3 and projected back
to time 5. Worker tests wait for public completion and check that late collection does not repeat
tracking work or apply obsolete results.

The Windows Player allocation cases use the `GC.Alloc` recorder over warmed fresh and held geographic
observations with bound traits, smoothing and prediction. Unity Editor allocation counts are outside
that contract.
