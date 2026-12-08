namespace Emas
{
    /// <summary>Supplies the monotonic and UTC clocks used by tracking and spatial presentation.</summary>
    public interface ITimeSource
    {
        /// <summary>Gets monotonic elapsed time.</summary>
        /// <value>Finite seconds in one clock domain for the source's lifetime.</value>
        double ElapsedTime
        {
            get;
        }

        /// <summary>Gets the current UTC timestamp.</summary>
        /// <value>UTC creation time used to align Unix observations.</value>
        Timestamp UtcTime
        {
            get;
        }
    }
}
