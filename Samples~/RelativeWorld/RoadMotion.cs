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

        private const double MarkingSpacingMeters = 5.0;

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
            UpdateDistance();

            // Wrap at the marking spacing so offsets stay small during long runs.
            float offset = (float)(_distance % MarkingSpacingMeters);

            for (int index = 0; index < _markings.Length; index++)
            {
                _markings[index].localPosition = _positions[index] - Vector3.forward * offset;
            }
        }

        private void UpdateDistance()
        {
            Realm realm = _setup.Realm;
            ReferenceFrame frame = realm?.ReferenceFrame;

            if (frame == null || !SpatialSetup.For(realm).TryGetFrameContext(frame, out ProjectionContext context)
                || !context.Source.HasPosition)
            {
                return;
            }

            if (ReferenceEquals(frame, _previousFrame))
            {
                _distance += Double3.Distance(_previousPosition, context.Source.Position);
            }
            else
            {
                // A restarted Realm has a new frame and starts a fresh road scroll.
                _distance = 0;
                _previousFrame = frame;
            }

            _previousPosition = context.Source.Position;
        }
    }
}
