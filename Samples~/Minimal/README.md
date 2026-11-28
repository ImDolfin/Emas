# Quick start

These assets use Built-in Standard materials. Convert imported materials for [URP](https://docs.unity3d.com/Packages/com.unity.render-pipelines.universal@14.0/manual/features/rp-converter.html) or [HDRP](https://docs.unity3d.com/Packages/com.unity.render-pipelines.high-definition@14.0/manual/Render-Pipeline-Wizard.html#project-migration-quick-links) before running this sample.

Open `QuickStart.unity` and press Play. One teal cube moves along the position guide. Disable and re-enable **Tracking** to stop and recreate the realm and detector.

## Inspect the setup

The scene contains an instance of `Tracking.prefab` plus an authored camera, light and environment. Open the prefab to see its configuration:

- **Realm Setup** assigns `MarkerBlueprint.asset` as the realm blueprint for the marker Kind and enables automatic views under **Presentation**.
- **Anchor Setup** uses the `quick-start` anchor ID.
- **Marker Source** is the detector component; **Marker Initializer** binds the position trait.

The assets form a small, complete presentation setup:

| Asset | Purpose |
| --- | --- |
| `MarkerBlueprint.asset` | Maps `minimal.marker` to its Ghost root and the inline `marker` variant. |
| `MarkerRoot.prefab` | Contains a plain `Ghost` and its reusable `MarkerPositionTrait`. |
| `MarkerView.prefab` | Contains the cube mesh and its `Marker.mat` material. |
| `Tracking.prefab` | Reusable, fully configured realm, anchor, detector and initializer. |

Change the material or mesh in `MarkerView.prefab` to customize the cube. Edit the blueprint's Ghost Prefab or named variant rows in the Inspector to change the setup. These assets are saved with the sample; Play Mode only creates the tracked instances.

## Connect a source

The remaining scripts show only the data integration:

- `MarkerSource` derives from `PresenceDetectorComponent` and detects the permanent marker once in `OnStart`.
- `MarkerInitializer` derives from `GhostInitializer` and binds the Ghost's position trait.
- `MarkerPositionTrait` reads a mapped `Vector3` each realm update and applies it to the root.

Replace the simulated position reader in `MarkerSource` with a reader of your SDK proxy. This marker is always present; call `Disappear` with the kind and stable ID when a real entity departs. Call Emas on Unity's main thread.

The detector supplies its `MarkerSource` component as the weak `Presence.Source`. The initializer resolves that component inside the position reader, illustrating support for Unity source objects without retaining them through the Ghost.
