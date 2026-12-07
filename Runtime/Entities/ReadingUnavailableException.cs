using System;

namespace Emas
{
    /// <summary>Stops current root reads when a binding requests temporary unavailability.</summary>
    internal sealed class ReadingUnavailableException : Exception
    {
        /// <summary>Creates the non-error signal handled by tracking's availability boundary.</summary>
        internal ReadingUnavailableException()
            : base("A required source reading is unavailable.")
        {
        }
    }
}
