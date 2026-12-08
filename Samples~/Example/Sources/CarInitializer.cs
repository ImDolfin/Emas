using System;
using System.Collections.Generic;
using UnityEngine;

namespace Emas.Sample
{
    /// <summary>Maps the SDK source to the traits authored on this Anchor's Ghosts.</summary>
    public sealed class CarInitializer : GhostInitializer
    {
        /// <inheritdoc />
        protected override IEnumerable<Type> GetRequiredContracts(Kind kind)
        {
            return new[] { typeof(PositionTrait), typeof(ArticulationTrait) };
        }

        /// <summary>Binds the authored position and articulation traits to the currently selected SDK's proxy shape.</summary>
        /// <param name="presence">The stable entity identity and SDK feed selected by its detector.</param>
        /// <param name="root">The retained car Ghost whose readers are replaced during source handover.</param>
        protected override void Initialize(Presence presence, Ghost root)
        {
            PositionTrait position = root.GetRequired<PositionTrait>();
            ArticulationTrait articulation = root.GetRequired<ArticulationTrait>();

            // Capture one value packet per read pass without retaining either SDK's mutable proxy.
            Reader<(Vector3 Position, float Steering)> packet;

            if (presence.Source is SdkTwoVehicleFeed)
            {
                packet = presence.Read<SdkTwoVehicleFeed, (Vector3 Position, float Steering)>(ReadSdkTwo);
            }
            else
            {
                packet = presence.Read<SdkOneVehicleFeed, (Vector3 Position, float Steering)>(ReadSdkOne);
            }

            presence.Bind(position, packet.Select(value => value.Position), MissingData.Unavailable);
            presence.Bind(articulation, packet.Select(value => value.Steering));
        }

        private static ReadResult<(Vector3 Position, float Steering)> ReadSdkOne(SdkOneVehicleFeed source, Key key)
        {
            SdkOneVehicleProxy proxy;

            if (!source.Current.TryGetValue(key.EntityId, out proxy))
            {
                return ReadResult<(Vector3 Position, float Steering)>.Unavailable;
            }

            Vector3 position = new Vector3(proxy.PositionX, proxy.PositionY, proxy.PositionZ);

            return ReadResult<(Vector3 Position, float Steering)>.FromValue((position, proxy.Steering));
        }

        private static ReadResult<(Vector3 Position, float Steering)> ReadSdkTwo(SdkTwoVehicleFeed source, Key key)
        {
            SdkTwoVehicleProxy proxy;

            if (!source.Current.TryGetValue(key.EntityId, out proxy))
            {
                return ReadResult<(Vector3 Position, float Steering)>.Unavailable;
            }

            return ReadResult<(Vector3 Position, float Steering)>.FromValue((proxy.Coordinates, proxy.WheelAngle));
        }
    }
}
