namespace Emas
{
    /// <summary>Caches a pure tangent basis independently of observation timing and processing state.</summary>
    internal sealed class GeographicPoint
    {
        private bool _hasValue;
        private Double3 _position;
        private GeographicBasis _basis;

        /// <summary>Gets the tangent basis for an ECEF point, reusing an accepted geographic input when possible.</summary>
        /// <param name="position">The Earth-centered position in metres.</param>
        /// <param name="input">The optional accepted geographic conversion cache.</param>
        /// <returns>The tangent basis at the supplied position.</returns>
        internal GeographicBasis Get(Double3 position, GeographicInput input = null)
        {
            if (!_hasValue || _position != position)
            {
                GeographicBasis basis;
                if (input == null || !input.TryGetBasis(position, out basis))
                {
                    basis = new GeographicBasis(GeoPosition.FromEarthCentered(position));
                }

                Set(position, basis);
            }

            return _basis;
        }

        /// <summary>Retains the pure tangent conversion for one ECEF point.</summary>
        /// <param name="position">The Earth-centered position in metres.</param>
        /// <param name="basis">The tangent basis calculated for that point.</param>
        internal void Set(Double3 position, GeographicBasis basis)
        {
            _position = position;
            _basis = basis;
            _hasValue = true;
        }
    }
}
