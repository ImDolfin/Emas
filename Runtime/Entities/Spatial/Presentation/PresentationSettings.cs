namespace Emas
{
    /// <summary>Captures the settings that determine presentation history compatibility.</summary>
    internal readonly struct PresentationSettings
    {
        /// <summary>Stores the prediction horizon in seconds.</summary>
        internal readonly float MaximumExtrapolation;
        /// <summary>Stores the interpolation delay in seconds.</summary>
        internal readonly float InterpolationDelay;
        /// <summary>Stores the selected prediction strategy.</summary>
        internal readonly IExtrapolationStrategy Strategy;
        /// <summary>Stores the filter configuration fingerprint.</summary>
        internal readonly int Filters;

        /// <summary>Captures one processing configuration.</summary>
        /// <param name="strategy">The selected prediction strategy.</param>
        /// <param name="maximumExtrapolation">The prediction horizon in seconds.</param>
        /// <param name="filters">The filter configuration fingerprint.</param>
        /// <param name="interpolationDelay">The interpolation delay in seconds.</param>
        internal PresentationSettings(
            IExtrapolationStrategy strategy, float maximumExtrapolation, int filters, float interpolationDelay)
        {
            MaximumExtrapolation = maximumExtrapolation;
            InterpolationDelay = interpolationDelay;
            Strategy = strategy;
            Filters = filters;
        }

        /// <summary>Checks whether position processing can retain its current history.</summary>
        /// <param name="other">The previous configuration.</param>
        /// <returns>True when all presentation settings match.</returns>
        internal bool SamePosition(PresentationSettings other)
        {
            return MaximumExtrapolation.Equals(other.MaximumExtrapolation) && InterpolationDelay.Equals(other.InterpolationDelay)
                && ReferenceEquals(Strategy, other.Strategy) && Filters == other.Filters;
        }

        /// <summary>Checks whether attitude processing can retain its current history.</summary>
        /// <param name="other">The previous configuration.</param>
        /// <returns>True when all presentation settings match.</returns>
        internal bool SameRotation(PresentationSettings other)
        {
            return SamePosition(other);
        }
    }
}
