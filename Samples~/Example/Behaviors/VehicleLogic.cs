using UnityEngine;

namespace Emas.Sample
{
    /// <summary>Applies a small view-only motion effect to a manifested vehicle.</summary>
    public sealed class VehicleLogic : MonoBehaviour
    {
        private const float BobFrequencyRadiansPerSecond = 5.0f;
        private const float BobAmplitudeMeters = 0.035f;

        private View _view;
        private I3DPosition _position;

        private void Update()
        {
            if (!TryGetPosition())
            {
                return;
            }

            // Bob the view locally so its motion does not change the root's position data.
            float offset = Mathf.Sin(Time.time * BobFrequencyRadiansPerSecond + _position.Position.x)
                * BobAmplitudeMeters;
            transform.localPosition = new Vector3(0.0f, offset, 0.0f);
        }

        private bool TryGetPosition()
        {
            if (_view == null)
            {
                _view = GetComponent<View>();
            }

            if (_view == null || _view.Ghost == null)
            {
                return false;
            }

            return _view.Ghost.TryGet<I3DPosition>(out _position);
        }
    }
}
