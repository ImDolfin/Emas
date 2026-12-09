namespace Emas
{
    /// <summary>Tracks the source basis of staged pose channels without converting observations.</summary>
    internal sealed class SpatialInputBasisState
    {
        private SpatialInputContext _context = SpatialInputContext.Identity;
        private bool _initialized;
        private bool _hasPosition;
        private bool _hasRotation;
        private bool _positionCurrent;
        private bool _rotationCurrent;
        private bool _sourceRotation;
        private ReferenceSpace _positionSpace;
        private ReferenceSpace _rotationSpace;

        /// <summary>Gets the basis for newly supplied source-axis attitude.</summary>
        internal ReferenceSpace AttitudeSpace => _positionCurrent ? _positionSpace : _context.Space;

        /// <summary>Gets the effective basis for newly supplied source-axis motion.</summary>
        internal ReferenceSpace MotionSpace => _positionCurrent ? _positionSpace
            : _rotationCurrent ? _rotationSpace : _context.Space;

        /// <summary>Applies declared input conventions to the retained channel metadata.</summary>
        /// <param name="context">The new input conventions.</param>
        /// <param name="reinterpret">Whether to reinterpret retained observations.</param>
        internal void Configure(SpatialInputContext context, bool reinterpret)
        {
            if (!_initialized || reinterpret)
            {
                _positionCurrent = _hasPosition;
                _rotationCurrent = _hasRotation;
            }
            else if (_context.Basis != context.Basis)
            {
                _positionCurrent = false;
                _rotationCurrent = false;
            }
            else if (_context.Space != context.Space)
            {
                _positionCurrent &= _positionSpace == context.Space;
                _rotationCurrent &= _rotationSpace == context.Space;
            }

            if (reinterpret)
            {
                _positionSpace = context.Space;
                if (_sourceRotation)
                {
                    _rotationSpace = context.Space;
                }
            }
            _context = context;
            _initialized = true;
        }

        /// <summary>Checks whether a new position would leave the current compatible position basis.</summary>
        /// <param name="space">The supplied position representation.</param>
        /// <returns>True when the change invalidates incompatible attitude and processing history.</returns>
        internal bool ChangesPositionSpace(ReferenceSpace space)
        {
            return _positionCurrent && _positionSpace != space;
        }

        /// <summary>Records the basis of an accepted position.</summary>
        /// <param name="space">The supplied position representation.</param>
        internal void AcceptPosition(ReferenceSpace space)
        {
            if (ChangesPositionSpace(space) && _rotationSpace != space)
            {
                _rotationCurrent = false;
            }
            _positionSpace = space;
            _hasPosition = true;
            _positionCurrent = true;
        }

        /// <summary>Records the basis of an accepted attitude.</summary>
        /// <param name="space">The received attitude's reference space.</param>
        /// <param name="source">Whether an explicit context can reinterpret its source axes.</param>
        internal void AcceptRotation(ReferenceSpace space, bool source)
        {
            _rotationSpace = space;
            _hasRotation = true;
            _rotationCurrent = true;
            _sourceRotation = source;
        }
    }
}
