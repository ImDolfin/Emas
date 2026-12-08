# Relative world

Open `RelativeWorld.unity` and press Play. The green reference car drives north at 360 km/h and stays fixed in Unity. Parked cars pass it, road markings scroll, and a bird circles overhead with two separately tracked feet.

The scene uses Built-in Standard materials. Convert them for [URP](https://docs.unity3d.com/Packages/com.unity.render-pipelines.universal@14.0/manual/features/rp-converter.html) or [HDRP](https://docs.unity3d.com/Packages/com.unity.render-pipelines.high-definition@14.0/manual/Render-Pipeline-Wizard.html#project-migration-quick-links) if needed.

## Follow one reading

1. **Tracking / Reference Frame** follows the driving car. It projects positions into a geographic tangent frame, follows the car's rotation and uses a 45 m range.
2. [GeoSource.cs](GeoSource.cs) starts the SDK clock, advances capture and delivery, and reports which entities are present in the latest delivered snapshot.
3. [GeoInitializer.cs](GeoInitializer.cs) binds the traits authored on each prefab. [GeoPositionTrait.cs](GeoPositionTrait.cs) and [GeoOrientationTrait.cs](GeoOrientationTrait.cs) pass WGS84 position and heading, pitch and roll to `Spatial`. Motion traits use each reading's own tangent origin and timestamp.
4. [GeoQueryExample.cs](GeoQueryExample.cs) filters and observes available SDK entities by Anchor, Kind and Variant. Its overlay measures straight-line separation from the car to the bird using raw Earth-centered positions. It disposes its subscription on disable and rebinds when Tracking restarts.

[SimulatedGeoSdk.cs](SimulatedGeoSdk.cs) contains the mock motion and transport. Each packet preserves its capture time through delivery. The SDK keeps the last delivered snapshot while waiting and discards older captures that arrive out of order.

`Prefabs/RelativeCar.prefab` composes pose and motion traits with `Extrapolation` and `Smoothing`. The tracking prefab configures automatic views and a shared 100 ms playback buffer. See the installed package's `Documentation~/Spatial.md` for coordinate conventions and timing contracts.

## Try it in Play mode

- On **Tracking / Geodetic Feed / Geo Source**, turn off **Simulate Jitter And Delay** for clean, immediate readings. The default simulation captures at 60 Hz with 80 ms delivery delay and up to 40 ms of delay variation. Change speed to zero to see how buffered playback and prediction respond to a stop.
- Use the **Geo Source** context menu to detach or attach the bird's feet. [GeoAttachmentTrait.cs](GeoAttachmentTrait.cs) converts forward/right/down offsets to Unity local axes and attaches by the parent's full Key. Released feet keep their absolute pose.
- Disable and re-enable **Tracking** to restart. For manual steps, set `geoSource.AutomaticAdvance = false`, call `geoSource.Advance(seconds)`, then call `realm.Update()`.
