using UnityEngine;

namespace Emas.RelativeWorld
{
    /// <summary>Scrolls authored road markings by the followed car's actual travel distance.</summary>
    public sealed class RoadMotion : MonoBehaviour
    {
        [Tooltip("Tracking setup whose moving reference determines the travelled road distance.")]
        [SerializeField]
        private RealmSetup _setup;
        [Tooltip("Authored road markings, spaced five metres apart along Z.")]
        [SerializeField]
        private Transform[] _markings;
        private Vector3[] _positions;
        private ReferenceFrame _previousFrame;
        private Double3 _previousPosition;
        private double _distance;

        private void Awake()
        {
            // Keep the original pattern so each scroll starts from the saved positions.
            _positions = new Vector3[_markings.Length];
            for (int index = 0; index < _markings.Length; index++)
            {
                _positions[index] = _markings[index].localPosition;
            }
        }

        private void LateUpdate()
        {
            ReferenceFrame frame = _setup.Realm == null ? null : _setup.Realm.ReferenceFrame;
            ProjectionContext context;
            if (frame != null && SpatialSetup.For(_setup.Realm).TryGetFrameContext(frame, out context)
                && context.Source.HasPosition)
            {
                if (ReferenceEquals(frame, _previousFrame))
                {
                    _distance += Double3.Distance(_previousPosition, context.Source.Position);
                }
                else
                {
                    // Reset the distance baseline when the Realm restarts so its new origin does not look like travel.
                    _distance = 0;
                    _previousFrame = frame;
                }
                _previousPosition = context.Source.Position;
            }
            // Wrap at the marking spacing so offsets stay small during long runs.
            float offset = (float)(_distance % 5.0);
            for (int index = 0; index < _markings.Length; index++)
            {
                _markings[index].localPosition = _positions[index] - Vector3.forward * offset;
            }
        }
    }
}
