# Samples

Import through Package Manager before opening a scene.

| Sample                                        | Open                      | Demonstrates                                                                                                                                              |
| --------------------------------------------- | ------------------------- | --------------------------------------------------------------------------------------------------------------------------------------------------------- |
| **Quick start** (`Minimal/`)                  | `QuickStart.unity`        | One arrival detector with a mapped position trait, authored Ghost and view prefabs, blueprint with a named variant                                        |
| **Emas sample** (`Example/`)                  | `Scenes/Example.unity`    | Isolated Realm Setup, three cars, typed views, filtered car queries with membership subscriptions and source replacement                                  |
| **Relative world** (`RelativeWorld/`)         | `RelativeWorld.unity`     | Authored `Spatial` roots and blueprint variant rows, `Double3` positions, parked-car query membership and bird-distance lookup around a driving reference |
| **Aircraft formation** (`AircraftFormation/`) | `AircraftFormation.unity` | A Mach 1 cockpit reference, two equal-speed wingmen, combined angular maneuvers, independent capture/delivery timing, noise and live angular instruments  |

Start with [Quick start](Minimal/README.md) for the detector → initializer → trait flow. Then read
[Emas sample](Example/README.md) for SDK replacement and queries. The [Relative world](RelativeWorld/README.md)
and [Aircraft formation](AircraftFormation/README.md) guides separate their Emas integration from the simulated SDK
and display helpers; those supporting scripts are not required application boilerplate.

Imported samples appear beneath `Assets/Samples/Emas/<version>/`, in a folder matching their displayed sample name.

## Render pipeline setup

The sample assets use the Built-in Render Pipeline and Standard materials. The included `Tests/Unity~` project uses that pipeline. In a URP or HDRP project, convert the imported sample materials before Play; unsupported shaders can appear magenta.

- For URP, open **Window > Rendering > Render Pipeline Converter**, choose **Built-in Render Pipeline to URP**, and use **Material Upgrade** for the imported sample materials. See Unity's [converter guide](https://docs.unity3d.com/Packages/com.unity.render-pipelines.universal@14.0/manual/features/rp-converter.html).
- For HDRP, select the imported materials and use **Convert Selected Built-in Materials to HDRP** in the **HDRP Wizard**. Adjust sample lighting for that pipeline. See Unity's [HDRP conversion guide](https://docs.unity3d.com/Packages/com.unity.render-pipelines.high-definition@14.0/manual/Render-Pipeline-Wizard.html#project-migration-quick-links).

Review the selected assets before conversion and keep project changes in version control. These steps prepare sample rendering; Emas tracking and SDK mapping use the same APIs.

Package-wide guides live in the installed package's `Documentation~` folder; sample-relative source links work after import too.

Every scene uses a reusable tracking prefab with Realm Setup and Anchor Setup components. Ghost roots, views, blueprints with inline variants, materials, cameras and environments are saved as inspectable assets or scene objects. Customize those assets in the Inspector; the small source components connect SDK data to traits already configured on the Ghost roots. Play Mode creates only the tracked instances.

Each sample is a standalone application assembly referencing Emas. Their feeds generate deterministic example data without network dependencies.
