namespace Emas
{
    /// <summary>Copies prediction options and identifies a worker-owned built-in strategy.</summary>
    internal readonly struct SpatialStrategySettings
    {
        private enum StrategyKind
        {
            None,
            Custom,
            NoExtrapolation,
            ConstantVelocity,
            ConstantAcceleration,
            CoordinatedTurn,
            ConstantTurnAcceleration,
            ConstantTurnClimbAcceleration,
            Singer,
            Spline
        }

        private readonly StrategyKind _kind;
        private readonly bool _useBank;
        private readonly float _parameter;
        private readonly IExtrapolationStrategy _custom;

        /// <summary>Gets whether the component is present.</summary>
        internal bool IsConfigured => _kind != StrategyKind.None;

        /// <summary>Gets whether prediction can call an application strategy.</summary>
        internal bool RequiresMainThread => _kind == StrategyKind.Custom;

        /// <summary>Captures a strategy's live configuration on the main thread.</summary>
        /// <param name="strategy">The assigned strategy, or null when the component is absent.</param>
        internal SpatialStrategySettings(IExtrapolationStrategy strategy)
        {
            _useBank = false;
            _parameter = 0;
            _custom = null;
            switch (strategy)
            {
                case null:
                    _kind = StrategyKind.None;
                    break;
                case NoExtrapolation _:
                    _kind = StrategyKind.NoExtrapolation;
                    break;
                case ConstantVelocityExtrapolation _:
                    _kind = StrategyKind.ConstantVelocity;
                    break;
                case ConstantAccelerationExtrapolation _:
                    _kind = StrategyKind.ConstantAcceleration;
                    break;
                case CoordinatedTurnExtrapolation turn:
                    _kind = StrategyKind.CoordinatedTurn;
                    _parameter = turn.Gravity;
                    _useBank = turn.UseBankAngleWhenRatesUnavailable;
                    break;
                case ConstantTurnAccelerationExtrapolation acceleration:
                    _kind = StrategyKind.ConstantTurnAcceleration;
                    _parameter = acceleration.Gravity;
                    _useBank = acceleration.UseBankAngleWhenRatesUnavailable;
                    break;
                case ConstantTurnClimbAccelerationExtrapolation climb:
                    _kind = StrategyKind.ConstantTurnClimbAcceleration;
                    _parameter = climb.Gravity;
                    _useBank = climb.UseBankAngleWhenRatesUnavailable;
                    break;
                case SingerExtrapolation singer:
                    _kind = StrategyKind.Singer;
                    _parameter = singer.ManeuverTimeConstant;
                    break;
                case SplineExtrapolation _:
                    _kind = StrategyKind.Spline;
                    break;
                default:
                    _kind = StrategyKind.Custom;
                    _custom = strategy;
                    break;
            }
        }

        /// <summary>Compares captured built-in options.</summary>
        /// <param name="other">The previous prediction settings.</param>
        /// <returns>True when the implementation and options match.</returns>
        internal bool HasSameOptions(in SpatialStrategySettings other)
        {
            return _kind == other._kind && _parameter.Equals(other._parameter) && _useBank == other._useBank;
        }

        /// <summary>Creates a detached strategy or returns the main-thread application callback.</summary>
        /// <returns>The owned prediction strategy, or null when absent.</returns>
        internal IExtrapolationStrategy Create()
        {
            switch (_kind)
            {
                case StrategyKind.None:
                    return null;
                case StrategyKind.NoExtrapolation:
                    return new NoExtrapolation();
                case StrategyKind.ConstantVelocity:
                    return new ConstantVelocityExtrapolation();
                case StrategyKind.ConstantAcceleration:
                    return new ConstantAccelerationExtrapolation();
                case StrategyKind.CoordinatedTurn:
                    return new CoordinatedTurnExtrapolation();
                case StrategyKind.ConstantTurnAcceleration:
                    return new ConstantTurnAccelerationExtrapolation();
                case StrategyKind.ConstantTurnClimbAcceleration:
                    return new ConstantTurnClimbAccelerationExtrapolation();
                case StrategyKind.Singer:
                    return new SingerExtrapolation();
                case StrategyKind.Spline:
                    return new SplineExtrapolation();
                default:
                    return _custom;
            }
        }

        /// <summary>Applies live options to the persistent strategy without replacing it.</summary>
        /// <param name="strategy">The strategy owned by this spatial processing state.</param>
        internal void Configure(IExtrapolationStrategy strategy)
        {
            switch (strategy)
            {
                case CoordinatedTurnExtrapolation turn:
                    turn.Gravity = _parameter;
                    turn.UseBankAngleWhenRatesUnavailable = _useBank;
                    break;
                case ConstantTurnAccelerationExtrapolation acceleration:
                    acceleration.Gravity = _parameter;
                    acceleration.UseBankAngleWhenRatesUnavailable = _useBank;
                    break;
                case ConstantTurnClimbAccelerationExtrapolation climb:
                    climb.Gravity = _parameter;
                    climb.UseBankAngleWhenRatesUnavailable = _useBank;
                    break;
                case SingerExtrapolation singer:
                    singer.ManeuverTimeConstant = _parameter;
                    break;
            }
        }
    }
}
