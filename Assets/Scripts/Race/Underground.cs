using UnityEngine;
using UnityEngine.Rendering;

namespace CarRace.UnityGame
{
    /// <summary>
    /// The car under a hill (the imaginary circuit's Neon Tube). A terrain's collider is solid all
    /// the way down from its surface, so where the road runs under the terrain the car's body is
    /// let through it. And in the dark stretches the sun is put out and the sky's ambient light and
    /// reflections turned down, so that only the stretch's own lights reach the car: the hill's
    /// rock casts the shadow that should do this, but only out to the shadows' reach (150 m at
    /// High), so a buried tube's far end would be sunlit. Both are ranges of the layout's samples,
    /// set by the builder: the buried ones a little longer than the road under the land, the dark
    /// ones a little shorter than the bore, so the sun is back before the car is out.
    /// </summary>
    public sealed class Underground : MonoBehaviour
    {
        [SerializeField] CarController car;
        [Tooltip("Ranges of the layout's samples, first to last, where only the stretch's own lights reach the car.")]
        [SerializeField] Vector2Int[] stretches = new Vector2Int[0];
        [Tooltip("Ranges of the layout's samples where the road runs under the terrain's surface.")]
        [SerializeField] Vector2Int[] buried = new Vector2Int[0];
        [SerializeField] TerrainCollider ground;
        [Tooltip("Share of the sky's ambient light left underground.")]
        [SerializeField] float ambientUnderground = 0.15f;
        [SerializeField] float fadeSeconds = 0.5f;

        Light _sun;
        float _sunIntensity, _reflections, _daylight = 1f;
        SphericalHarmonicsL2 _ambient;
        Collider[] _body;
        bool _through;

        void Start()
        {
            if (car == null) { enabled = false; return; }
            _body = car.GetComponentsInChildren<Collider>();
            _sun = stretches.Length > 0 ? RenderSettings.sun : null;
            if (_sun == null && (ground == null || buried.Length == 0)) enabled = false;
        }

        static bool Within(Vector2Int[] ranges, int index)
        {
            foreach (Vector2Int r in ranges) if (index >= r.x && index <= r.y) return true;
            return false;
        }

        void Update()
        {
            int index = car.RoadIndex;
            bool through = ground != null && Within(buried, index);
            if (through != _through)
            {
                _through = through;
                foreach (Collider c in _body) Physics.IgnoreCollision(c, ground, through);
            }

            if (_sun == null) return;
            float daylight = Mathf.MoveTowards(_daylight, Within(stretches, index) ? 0f : 1f, Time.deltaTime / fadeSeconds);
            if (daylight == _daylight) return;
            if (_daylight == 1f)
            {
                // The daylight to put back, as it is now: other scripts may have set it since Start.
                _sunIntensity = _sun.intensity;
                _ambient = RenderSettings.ambientProbe;
                _reflections = RenderSettings.reflectionIntensity;
            }
            _daylight = daylight;
            _sun.intensity = _sunIntensity * daylight;
            RenderSettings.ambientProbe = _ambient * Mathf.Lerp(ambientUnderground, 1f, daylight);
            RenderSettings.reflectionIntensity = _reflections * Mathf.Lerp(ambientUnderground, 1f, daylight);
        }

        void OnDestroy()
        {
            if (_sun == null || _daylight == 1f) return;
            _sun.intensity = _sunIntensity;
            RenderSettings.ambientProbe = _ambient;
            RenderSettings.reflectionIntensity = _reflections;
        }
    }
}
