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

        /// <summary>
        /// A failed attachment retains its Realm for diagnostics but accepts only configuration edits until restart.
        /// Stopped controls do not publish old SDK readings, and explicit restart applies the retained settings.
        /// </summary>
        [Test]
        public void RelativeWorld_FailedSourceControlsRemainSafeUntilRestart()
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
                    System.Exception failure = Assert.Catch(() => source.Advance(1.0));
                    bool attachedAfterFailure = source.Detector.IsAttached;
                    bool activeAfterFailure = source.Detector.IsActive;
                    Realm realmAfterFailure = source.Realm;
                    int rootsAfterFailure = realm.Ghosts.Count;

                    source.Advance(0.5);
                    source.SetBirdFeetAttached(false);
                    source.SpeedKilometersPerHour = 72f;
                    source.SimulateJitterAndDelay = true;
                    source.AutomaticAdvance = true;
                    source.AutomaticAdvance = false;
                    source.SimulateJitterAndDelay = false;
                    int rootsBeforeRestart = realm.Ghosts.Count;

                    anchor.RemoveDetector(competitor);
                    anchor.RestartDetector(source.Detector);

                    // Assert
                    Assert.That(failure, Is.TypeOf<System.InvalidOperationException>());
                    Assert.That(attachedAfterFailure, Is.True);
                    Assert.That(activeAfterFailure, Is.False);
                    Assert.That(realmAfterFailure, Is.SameAs(realm));
                    Assert.That(new[] { rootsAfterFailure, rootsBeforeRestart }, Is.All.EqualTo(1));
                    Assert.That(source.Detector.IsActive, Is.True);
                    Assert.That(source.Detector.LastError, Is.Null);
                    Assert.That(source.AutomaticAdvance, Is.False);
                    Assert.That(source.SimulateJitterAndDelay, Is.False);
                    Assert.That(source.SpeedKilometersPerHour, Is.EqualTo(72f));
                    Assert.That(realm.Query().OfKind(CarKind).Count, Is.EqualTo(2));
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
        /// <returns>An iterator that waits for the worker result from direct spatial input.</returns>
        [UnityTest]
        public IEnumerator GeoMotionReaders_ApplyOptionalLinearAndAngularMotionThroughRealmTraitUpdates()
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

                    reading = new Emas.RelativeWorld.GeoPoseReading("optional", "Optional motion", CarKind,
                        default, 0, 90, 40, 0, 0, 0, eastNorthUpVelocity: new Double3(1, 2, 3),
                        eastNorthUpAcceleration: new Double3(4, 5, 6), bodyAngularVelocity: new Double3(1, 2, 3));
                    realm.Update();
                    var motionPresent = (spatial.HasVelocity, spatial.HasAcceleration, spatial.HasAngularVelocity);
                    Double3 velocity = spatial.Velocity;
                    Double3 acceleration = spatial.Acceleration;
                    Double3 bodyRate = spatial.AngularVelocity;
                    Double3 positionWithMotion = spatial.Position;

                    // Supply both rate formats to check that world rates win and conversion uses the packet's origin.
                    reading = new Emas.RelativeWorld.GeoPoseReading("optional", "World angular motion", CarKind,
                        default, 0, 90, 40, 0, 0, 0, bodyAngularVelocity: new Double3(100, 0, 0),
                        eastNorthUpAngularVelocity: new Double3(1, 2, 3));
                    realm.Update();
                    Double3 worldRate = spatial.AngularVelocity;

                    reading = null;
                    realm.Update();
                    var presentAfterRemoval = (spatial.HasVelocity, spatial.HasAcceleration, spatial.HasAngularVelocity);
                    bool inRangeAfterRemoval = spatial.IsInRange;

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
                    Assert.That(ghost.GetComponent<Extrapolation>(), Is.Null);
                    Assert.That(initiallyPresent, Is.EqualTo((false, false, false)));
                    Assert.That(motionPresent, Is.EqualTo((true, true, true)));
                    Assert.That(Double3.Distance(velocity, new Double3(-1, 3, 2)), Is.LessThan(1e-12));
                    Assert.That(Double3.Distance(acceleration, new Double3(-4, 6, 5)), Is.LessThan(1e-12));
                    Assert.That(bodyRate, Is.EqualTo(new Double3(-2, 3, -1)));
                    Assert.That(positionWithMotion, Is.EqualTo(position.ToEarthCentered()));
                    Assert.That(Double3.Distance(worldRate, new Double3(-1, 3, 2)), Is.LessThan(1e-12),
                        "World ENU input uses the reading's origin and takes precedence over body input.");
                    Assert.That(presentAfterRemoval, Is.EqualTo(initiallyPresent));
                    Assert.That(inRangeAfterRemoval, Is.True);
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
