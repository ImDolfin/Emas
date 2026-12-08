# Emas example

Open `Scenes/Example.unity` and press Play. Three cars appear and move. After four seconds, the sample
replaces SDK One with SDK Two while retaining the same car Ghosts and views. Disable and re-enable Tracking
to restart with SDK One.

The materials use Unity's Built-in Render Pipeline. Convert them for
[URP](https://docs.unity3d.com/Packages/com.unity.render-pipelines.universal@14.0/manual/features/rp-converter.html) or
[HDRP](https://docs.unity3d.com/Packages/com.unity.render-pipelines.high-definition@14.0/manual/Render-Pipeline-Wizard.html#project-migration-quick-links)
before running in those pipelines.

## Read the integration

1. Read `Sources/CarSource.cs` to see SDK One detection and the explicit SDK Two replacement.
2. Read `Sources/CarInitializer.cs` to see each SDK's proxy mapped to shared position and articulation traits.
3. Read `Entities/PositionTrait.cs` and `ArticulationTrait.cs`, then `Contracts/I3DPosition.cs` and
   `IArticulate.cs` for the data contracts.
4. Read `Behaviors/ApplyPosition.cs` and `Behaviors/VehicleLogic.cs` to see root and view consumers.
5. Read `Behaviors/SampleStatus.cs` for a scoped query, paired membership observation and
   optional data access.

`Prefabs/Tracking.prefab` wires the Realm, `cars` Anchor, detector, initializer and automatic views.
`Blueprints/Cars.asset` maps the car kind and named variants to root and view prefabs. Add an appearance by
adding a blueprint row and reporting its Variant from the detector.

Positions use the Anchor's local Unity axes. Convert SDK units and axes in `CarInitializer` when integrating a real source.

## Try a query

The Tracking prefab includes SampleStatus. Its overlay counts observed cars and small-car variants and reads
I3DPosition. Choose **Log queried car positions** in the component context menu for an explicit enumeration.

```csharp
Query cars = realm.Query().InAnchor("cars").OfKind(SampleKinds.Car)
    .With<I3DPosition>().With<IArticulate>();
Query smallCars = cars.WithVariant(CarVariants.SmallCar);

IGhost smallCar = smallCars.FirstOrDefault();
I3DPosition position;
if (smallCar != null && smallCar.TryGet<I3DPosition>(out position))
{
    Debug.Log(position.Position);
}
```

`SampleStatus` uses paired observation callbacks to track membership. Query filters return derived queries,
and result order is unspecified. See the package's `Documentation~/Queries.md` for filters, lookup and callback
timing. **Window > Emas** shows feed names and health.
