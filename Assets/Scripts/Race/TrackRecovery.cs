using UnityEngine;

namespace CarRace.UnityGame
{
    /// <summary>
    /// Tells the car where Recover should put it on this circuit: the centreline at the car's
    /// current place on the lap, pointing along it, a little above the road so the car
    /// settles onto its wheels rather than starting inside the surface. On an authored 3D
    /// layout, the last place before it where the road is nearly level: a car stopped on a
    /// wall or a ceiling falls off it, and over a gap there is no road at all.
    ///
    /// Follows the car along the centreline every physics step with the same short forward
    /// search LapTimer uses, so a car spun into the grass beside a hairpin comes back on its
    /// own side of it, not the other.
    /// </summary>
    public sealed class TrackRecovery : MonoBehaviour
    {
        [SerializeField] CarController car;
        [SerializeField] TrackPath track;
        [SerializeField] float cgHeight = 0.45f;

        int _index;
        Vector3 _lastPosition;

        void Awake()
        {
            if (car == null || track == null || track.centre.Length < 3) { enabled = false; return; }
            car.RecoveryPose = Pose;
        }

        void FixedUpdate()
        {
            Vector3 position = car.transform.position;
            // A jump of this size is a restart to the grid; search the whole lap once.
            if ((position - _lastPosition).sqrMagnitude > 25f * 25f)
                _index = track.Nearest(position, 0, back: 0, ahead: track.centre.Length - 1);
            _lastPosition = position;
            _index = track.Nearest(position, _index);
        }

        (Vector3 position, Quaternion rotation) Pose()
        {
            int n = track.centre.Length;
            int i = _index;
            if (track.Is3D)
                for (int back = 0; back < n && (track.up[i].y < LevelUpY || Air(track.section[i])); back++)
                    i = (i - 1 + n) % n;
            Vector3 up = track.Is3D ? track.up[i] : Vector3.up;
            Vector3 here = track.centre[i];
            Vector3 along = track.centre[(i + 1) % n] - track.centre[(i - 1 + n) % n];
            along -= up * Vector3.Dot(along, up);
            _lastPosition = here;
            return (here + up * (cgHeight + 0.3f), Quaternion.LookRotation(along.normalized, up));
        }

        // About 25 degrees of bank or climb, which a car stopped on settles onto its wheels.
        const float LevelUpY = 0.9f;

        static bool Air(byte section) => section == CarRace.Track.TrackData.SectionFlight || section == CarRace.Track.TrackData.SectionGap;
    }
}
