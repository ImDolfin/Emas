using UnityEngine;

namespace Emas.Minimal
{
    /// <summary>Detects one permanent marker from a simulated SDK.</summary>
    public sealed class MarkerSource : PresenceDetectorComponent
    {
        /// <summary>The entity category configured by this sample.</summary>
        public static readonly Kind Kind = new Kind("minimal.marker");

        private const float MotionAmplitudeMeters = 2f;

        /// <summary>Reads the simulated SDK position for this sample's single marker.</summary>
        /// <returns>A position in Anchor-local Unity units.</returns>
        internal Vector3 ReadPosition()
        {
            return new Vector3(Mathf.Sin(Time.time) * MotionAmplitudeMeters, 0f, 0f);
        }

        /// <summary>Publishes the permanent marker when this detector attaches to its Anchor.</summary>
        protected override void OnStart()
        {
            // Membership is permanent here; a real detector also calls Disappear when its SDK entity leaves.
            Detect("one", Kind, variant: new Variant("marker"), source: this);
        }
    }
}
