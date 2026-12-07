namespace Emas.Tests
{
    /// <summary>Applies an independently timed position for typed-binding consumer scenarios.</summary>
    public sealed class BindingPositionTrait : Trait<(Double3 Value, Timestamp Time)>
    {
        /// <summary>Counts values applied to the position channel.</summary>
        internal int Applies;

        /// <summary>Applies a position without retaining its SDK packet.</summary>
        /// <param name="data">The Cartesian position and SDK sample time.</param>
        public override void Apply((Double3 Value, Timestamp Time) data)
        {
            Applies++;
            Ghost.GetRequired<Spatial>().SetCartesianPosition(data.Value, data.Time);
        }
    }
}
