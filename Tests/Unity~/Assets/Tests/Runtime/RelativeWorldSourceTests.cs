using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Emas.Tests.Samples
{
    /// <summary>
    /// Verifies source failure recovery and optional SDK motion data.
    /// </summary>
    public sealed class RelativeWorldSourceTests : RelativeWorldTestFixture
    {
        private sealed class ConflictingDetector : PresenceDetector
        {
            /// <summary>Claims the next parking bay so the sample detector encounters an ownership error.</summary>
            protected override void OnStart()
            {
                GetOrCreate<Ghost>("parked-1", CarKind);
            }
        }

        private sealed class VelocityDetector : PresenceDetector
        {
            /// <summary>Publishes the Ghost that receives optional motion data.</summary>
            /// <returns>The published Ghost.</returns>
            internal Ghost Publish()
            {
                return Detect("optional", CarKind).Root;
            }
        }

        private static readonly string[] ApplyOptionalLinearAndAngularMotionThroughRealmTraitUpdatesChecks =
        {
            "NoExtrapolationRequired",
            "AbsentPacketHasNoMotion",
            "MotionChannelsPresent",
            "VelocityConverted",
            "AccelerationConverted",
            "BodyRateConverted",
            "PositionUnaffected",
            "WorldRateTakesPrecedence",
            "MissingReadingClearsMotion",
            "MissingReadingKeepsPose",
            "DisabledAccelerationReaderLeavesManualValue"
        };

        /// <summary>
        /// A failed attachment retains its Realm for diagnostics but accepts only configuration edits until restart.
        /// Stopped controls do not publish old SDK readings, and explicit restart applies the retained settings.
        /// </summary>
        /// <param name="check">The observed result to verify.</param>
        [TestCase("OwnershipErrorPropagates")]
        [TestCase("FailedSourceRemainsAttached")]
        [TestCase("FailedDetectorStops")]
        [TestCase("RealmRetained")]
        [TestCase("FailureKeepsOnlyCompetitor")]
        [TestCase("StoppedControlsKeepOnlyCompetitor")]
        [TestCase("RestartActivatesDetector")]
        [TestCase("RestartClearsError")]
        [TestCase("ManualModeRetained")]
        [TestCase("CleanModeRetained")]
        [TestCase("SpeedRetained")]
        [TestCase("RestartPublishesPopulation")]
        public void RelativeWorld_FailedSourceControlsRemainSafeUntilRestart(string check)
        {
            // Arrange
            GameObject owner = new GameObject("Geo source failure controls");
            owner.SetActive(false);
            try
            {
                Emas.RelativeWorld.GeoSource source = owner.AddComponent<Emas.RelativeWorld.GeoSource>();
                source.AutomaticAdvance = false;
                source.SimulateJitterAndDelay = false;
                using (Realm realm = new Realm())
                {
                    Anchor anchor = realm.GetOrCreateAnchor("control-failure", source.Detector);
                    // Claim the next parking bay to make the source encounter a membership error.
                    ConflictingDetector competitor = new ConflictingDetector();
                    anchor.AddDetector(competitor);
                    LogAssert.Expect(LogType.Exception, new System.Text.RegularExpressions.Regex(
                        "Emas: anchor 'control-failure', source 'GeoSource' \\(ComponentDetector\\), operation 'Detect', "
                        + "kind 'relative\\.car', entity 'parked-1'\\. InvalidOperationException: The ghost is owned by "
                        + "another source"));

                    // Act. Hit the ownership error, change controls while stopped and restart.
                    System.Exception failure = null;
                    try
                    {
                        source.Advance(1.0);
                    }
                    catch (System.InvalidOperationException error)
                    {
                        failure = error;
                    }
                    bool attachedAfterFailure = source.Detector.IsAttached;
                    bool activeAfterFailure = source.Detector.IsActive;
                    Realm realmAfterFailure = source.Realm;
                    int rootsAfterFailure = realm.Ghosts.Count;

                    switch (check)
                    {
                        case "OwnershipErrorPropagates":
                            Assert.That(failure, Is.TypeOf<System.InvalidOperationException>());
                            return;
                        case "FailedSourceRemainsAttached":
                            Assert.That(attachedAfterFailure, Is.True);
                            return;
                        case "FailedDetectorStops":
                            Assert.That(activeAfterFailure, Is.False);
                            return;
                        case "RealmRetained":
                            Assert.That(realmAfterFailure, Is.SameAs(realm));
                            return;
                        case "FailureKeepsOnlyCompetitor":
                            Assert.That(rootsAfterFailure, Is.EqualTo(1));
                            return;
                    }

                    source.Advance(0.5);
                    source.SetBirdFeetAttached(false);
                    source.SpeedKilometersPerHour = 72f;
                    source.SimulateJitterAndDelay = true;
                    source.AutomaticAdvance = true;
                    source.AutomaticAdvance = false;
                    source.SimulateJitterAndDelay = false;
                    int rootsBeforeRestart = realm.Ghosts.Count;

                    if (check == "StoppedControlsKeepOnlyCompetitor")
                    {
                        Assert.That(rootsBeforeRestart, Is.EqualTo(1));
                        return;
                    }

                    anchor.RemoveDetector(competitor);
                    anchor.RestartDetector(source.Detector);

                    // Assert
                    switch (check)
                    {
                        case "RestartActivatesDetector":
                            Assert.That(source.Detector.IsActive, Is.True);
                            break;
                        case "RestartClearsError":
                            Assert.That(source.Detector.LastError, Is.Null);
                            break;
                        case "ManualModeRetained":
                            Assert.That(source.AutomaticAdvance, Is.False);
                            break;
                        case "CleanModeRetained":
                            Assert.That(source.SimulateJitterAndDelay, Is.False);
                            break;
                        case "SpeedRetained":
                            Assert.That(source.SpeedKilometersPerHour, Is.EqualTo(72f));
                            break;
                        case "RestartPublishesPopulation":
                            Assert.That(realm.Query().OfKind(CarKind).Count, Is.EqualTo(2));
                            break;
                        default:
                            throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
                    }
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(owner);
            }
        }

        /// <summary>
        /// Separate optional motion traits convert ENU linear motion and aircraft body angular rates independently of
        /// pose-reader order and clear unavailable channels.
        /// </summary>
        /// <param name="check">The observed result to verify.</param>
        /// <returns>An iterator that waits for the worker result from direct spatial input.</returns>
        [UnityTest]
        public IEnumerator GeoMotionReaders_ApplyOptionalLinearAndAngularMotionThroughRealmTraitUpdates(
            [ValueSource(nameof(ApplyOptionalLinearAndAngularMotionThroughRealmTraitUpdatesChecks))] string check)
        {
            // Arrange
            GameObject prefab = new GameObject("optional velocity root");
            prefab.SetActive(false);
            Ghost root = prefab.AddComponent<Ghost>();
            prefab.AddComponent<Emas.RelativeWorld.GeoVelocityTrait>();
            prefab.AddComponent<Emas.RelativeWorld.GeoAccelerationTrait>();
            prefab.AddComponent<Emas.RelativeWorld.GeoAngularVelocityTrait>();
            ManifestationBlueprint blueprint = ScriptableObject.CreateInstance<ManifestationBlueprint>();
            try
            {
                using (Realm realm = new Realm())
                {
                    blueprint.Configure(CarKind, root, null, null);
                    realm.RegisterManifestationBlueprint(blueprint);
                    Emas.RelativeWorld.GeoPoseReading reading = new Emas.RelativeWorld.GeoPoseReading(
                        "optional", "Optional motion", CarKind, default, 0, 90, 40, 0, 0, 0);
                    realm.RegisterPresenceInitializer<Ghost>(CarKind, (presence, ghost) =>
                    {
                        ghost.GetRequired<Emas.RelativeWorld.GeoVelocityTrait>().Bind(() => reading);
                        ghost.GetRequired<Emas.RelativeWorld.GeoAccelerationTrait>().Bind(() => reading);
                        ghost.GetRequired<Emas.RelativeWorld.GeoAngularVelocityTrait>().Bind(() => reading);
                    });
                    VelocityDetector detector = new VelocityDetector();
                    realm.GetOrCreateAnchor("sdk", detector);
                    Ghost ghost = detector.Publish();
                    Spatial spatial = ghost.GetRequired<Spatial>();
                    GeoPosition position = new GeoPosition(52, 13, 40);
                    spatial.SetGeographicPosition(position);
                    ghost.gameObject.AddComponent<Smoothing>().PositionHalfLife = 0.1f;
                    realm.ReferenceFrame = new ReferenceFrame
                    {
                        Space = ReferenceSpace.Geographic,
                        Source = SpatialSetup.Source(realm, ghost.Key)
                    };

                    // Act. Supply motion, replace the rate format, then remove the reading and disable one input.
                    realm.Update();
                    SpatialSetup.For(realm).Timing.Playback = new SynchronousPlayback(null);
                    var initiallyPresent = (spatial.HasVelocity, spatial.HasAcceleration, spatial.HasAngularVelocity);

                    switch (check)
                    {
                        case "NoExtrapolationRequired":
                            Assert.That(ghost.GetComponent<Extrapolation>(), Is.Null);
                            yield break;
                        case "AbsentPacketHasNoMotion":
                            Assert.That(initiallyPresent, Is.EqualTo((false, false, false)));
                            yield break;
                    }

                    reading = new Emas.RelativeWorld.GeoPoseReading("optional", "Optional motion", CarKind,
                        default, 0, 90, 40, 0, 0, 0, eastNorthUpVelocity: new Double3(1, 2, 3),
                        eastNorthUpAcceleration: new Double3(4, 5, 6), bodyAngularVelocity: new Double3(1, 2, 3));
                    realm.Update();
                    var motionPresent = (spatial.HasVelocity, spatial.HasAcceleration, spatial.HasAngularVelocity);
                    Double3 velocity = spatial.Velocity;
                    Double3 acceleration = spatial.Acceleration;
                    Double3 bodyRate = spatial.AngularVelocity;
                    Double3 positionWithMotion = spatial.Position;

                    switch (check)
                    {
                        case "MotionChannelsPresent":
                            Assert.That(motionPresent, Is.EqualTo((true, true, true)));
                            yield break;
                        case "VelocityConverted":
                            Assert.That(Double3.Distance(velocity, new Double3(-1, 3, 2)), Is.LessThan(1e-12));
                            yield break;
                        case "AccelerationConverted":
                            Assert.That(Double3.Distance(acceleration, new Double3(-4, 6, 5)), Is.LessThan(1e-12));
                            yield break;
                        case "BodyRateConverted":
                            Assert.That(bodyRate, Is.EqualTo(new Double3(-2, 3, -1)));
                            yield break;
                        case "PositionUnaffected":
                            Assert.That(positionWithMotion, Is.EqualTo(position.ToEarthCentered()));
                            yield break;
                    }

                    // Supply both rate formats to check that world rates win and conversion uses the packet's origin.
                    reading = new Emas.RelativeWorld.GeoPoseReading("optional", "World angular motion", CarKind,
                        default, 0, 90, 40, 0, 0, 0, bodyAngularVelocity: new Double3(100, 0, 0),
                        eastNorthUpAngularVelocity: new Double3(1, 2, 3));
                    realm.Update();
                    Double3 worldRate = spatial.AngularVelocity;

                    if (check == "WorldRateTakesPrecedence")
                    {
                        Assert.That(Double3.Distance(worldRate, new Double3(-1, 3, 2)), Is.LessThan(1e-12),
                            "World ENU input uses the reading's origin and takes precedence over body input.");
                        yield break;
                    }

                    reading = null;
                    realm.Update();
                    var presentAfterRemoval = (spatial.HasVelocity, spatial.HasAcceleration, spatial.HasAngularVelocity);
                    bool inRangeAfterRemoval = spatial.IsInRange;

                    switch (check)
                    {
                        case "MissingReadingClearsMotion":
                            Assert.That(presentAfterRemoval, Is.EqualTo(initiallyPresent));
                            yield break;
                        case "MissingReadingKeepsPose":
                            Assert.That(inRangeAfterRemoval, Is.True);
                            yield break;
                    }

                    ghost.GetRequired<Emas.RelativeWorld.GeoAccelerationTrait>().enabled = false;
                    spatial.SetEarthCenteredAcceleration(new Double3(7, 8, 9));
                    realm.Update();
                    for (int frame = 0; frame < 120
                        && (!spatial.HasAcceleration || spatial.Acceleration != new Double3(7, 8, 9)); frame++)
                    {
                        yield return null;
                        realm.Update();
                    }

                    // Assert
                    if (check != "DisabledAccelerationReaderLeavesManualValue")
                    {
                        throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
                    }

                    Assert.That(spatial.Acceleration, Is.EqualTo(new Double3(7, 8, 9)));
                }
            }
            finally
            {
                Object.DestroyImmediate(blueprint);
                Object.DestroyImmediate(prefab);
            }
        }
    }
}
