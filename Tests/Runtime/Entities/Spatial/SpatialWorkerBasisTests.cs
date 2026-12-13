using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Checks retained observation bases after a burst exceeds the pending update history.</summary>
    public sealed class SpatialWorkerBasisTests
    {
        private sealed class Detector : PresenceDetector
        {
            /// <summary>Publishes the test entity.</summary>
            /// <returns>The tracked Ghost.</returns>
            internal Ghost Publish()
            {
                return GetOrCreate<Ghost>("vehicle", VehicleKind);
            }
        }

        private static readonly Kind VehicleKind = new Kind("tests.spatial.worker.basis");

        /// <summary>Retains the raw Cartesian attitude but excludes it from projection after geographic input resumes.</summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("GeographicSourceAvailable")]
        [TestCase("LatestGeographicPositionTime")]
        [TestCase("IncompatibleRotationExcluded")]
        [TestCase("RawRotationAvailable")]
        [TestCase("RawRotationRetained")]
        [TestCase("FreshRotationRecovers")]
        [TestCase("RecoveryRotationTime")]
        public void BurstPositionBasisRoundTrip_KeepsCartesianAttitudeOutOfGeographicProjection(string observation)
        {
            // Arrange. Start in geographic space with an accepted geographic attitude.
            var origin = new GeoPosition(52, 13, 1000);
            var frame = new ReferenceFrame
            {
                Space = ReferenceSpace.Geographic,
                GeographicPosition = origin
            };
            using (var realm = new Realm { ReferenceFrame = frame })
            {
                SpatialSetup.For(realm).Timing.Playback = new SynchronousPlayback();
                var detector = new Detector();
                realm.GetOrCreateAnchor("test", detector);
                Spatial spatial = detector.Publish().gameObject.AddComponent<Spatial>();
                ISpatialSource source = SpatialSetup.Source(realm, new Key("test", VehicleKind, "vehicle"));
                Double3 position = origin.ToEarthCentered();
                spatial.SetEarthCenteredPosition(position, Timestamp.FromSeconds(1));
                spatial.SetGeographicRotation(0, 0, 0, Timestamp.FromSeconds(1));

                realm.Update();

                // Act. Switch through Cartesian input and overfill the pending capture after returning to geographic input.
                Quaternion cartesianAttitude = Quaternion.AngleAxis(30, Vector3.up);
                spatial.SetCartesianPosition(default(Double3), Timestamp.FromSeconds(2));
                spatial.SetSourceRotation(cartesianAttitude, Timestamp.FromSeconds(2));
                spatial.SetEarthCenteredPosition(position, Timestamp.FromSeconds(3));
                spatial.SetCartesianPosition(default(Double3), Timestamp.FromSeconds(4));
                spatial.SetEarthCenteredPosition(position, Timestamp.FromSeconds(5));

                // Force the earlier transitions out of the pending capture before the processor sees them.
                for (int timestamp = 6; timestamp < 806; timestamp++)
                {
                    spatial.SetEarthCenteredPosition(position, Timestamp.FromSeconds(timestamp));
                }
                realm.Update();
                SpatialSource snapshot = source.Observe();
                bool hasRawRotation = spatial.HasRotation;
                Quaternion rawRotation = spatial.Rotation;
                Timestamp recoveryTime = Timestamp.FromSeconds(806);
                spatial.SetGeographicRotation(10, 0, 0, recoveryTime);
                realm.Update();
                SpatialSource recovered = source.Observe();

                // Assert. Projection ignores the raw Cartesian attitude until compatible input arrives.
                switch (observation)
                {
                    case "GeographicSourceAvailable":
                        Assert.That(snapshot.IsAvailable, Is.True);
                        break;
                    case "LatestGeographicPositionTime":
                        Assert.That(snapshot.PositionTime, Is.EqualTo(Timestamp.FromSeconds(805)));
                        break;
                    case "IncompatibleRotationExcluded":
                        Assert.That(snapshot.HasRotation, Is.False);
                        break;
                    case "RawRotationAvailable":
                        Assert.That(hasRawRotation, Is.True);
                        break;
                    case "RawRotationRetained":
                        Assert.That(Quaternion.Angle(rawRotation, cartesianAttitude), Is.LessThan(0.01f));
                        break;
                    case "FreshRotationRecovers":
                        Assert.That(recovered.HasRotation, Is.True);
                        break;
                    case "RecoveryRotationTime":
                        Assert.That(recovered.RotationTime, Is.EqualTo(recoveryTime));
                        break;
                    default:
                        throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
                }
            }
        }
    }
}
