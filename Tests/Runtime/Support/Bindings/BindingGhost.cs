using System;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Authors the independent channels used by typed-binding consumer scenarios.</summary>
    [RequireComponent(typeof(Spatial))]
    [RequireComponent(typeof(BindingPositionTrait), typeof(BindingNumberTrait))]
    public sealed class BindingGhost : Ghost
    {
        /// <summary>Runs assertions after tracking has released unavailable readers.</summary>
        internal Action Unavailable;

        /// <summary>Checks public reader invalidation at the unavailability boundary.</summary>
        protected override void OnUnavailable()
        {
            Unavailable?.Invoke();
        }
    }
}
