using UnityEngine;
using UnityEngine.Rendering;

namespace CarRace.UnityGame
{
    /// <summary>
    /// The camera under water (the imaginary circuit's Underwater Tube, in its lake): the fog
    /// closes in round it in the water's colour, and the sun's and the sky's light turn blue green
    /// and dimmer, so the tube's rings fade into the water ahead as the concept's do. Faded in and
    /// out as the camera passes the water's edge, and at once when the camera jumps there, as it
    /// does for -shots' views. The water is a box from the lake's bed to its surface, set by the
    /// builder; the lake fills it from one cliff to the other. Linear fog, as the scenes already
    /// have, so no fog the build has stripped is asked for.
    /// </summary>
    public sealed class Underwater : MonoBehaviour
    {
        [SerializeField] Bounds water;
        [Tooltip("The fog's colour under water, authored in sRGB as the scenes' fog is.")]
        [SerializeField] Color fogColour = new Color(0.33f, 0.6f, 0.64f);
        [Tooltip("Under water the fog is whole this far from the camera, and starts at it.")]
        [SerializeField] float fogEndM = 170f;
        [Tooltip("What the sun's and the sky's light are multiplied by under water, colour by colour.")]
        [SerializeField] Color lightTint = new Color(0.55f, 0.85f, 0.9f);
        [SerializeField] float sunShare = 0.75f, reflectionShare = 0.4f;
        [SerializeField] float fadeSeconds = 0.4f;

        const float JumpM = 30f;            // a camera this far from where it was a frame ago has jumped

        Light _sun;
        Color _fog, _sunColour;
        float _fogStart, _fogEnd, _sunIntensity, _reflections, _wet;
        SphericalHarmonicsL2 _ambient;
        Vector3 _lastCamera;
        bool _seen;

        void LateUpdate()
        {
            Camera camera = Camera.main;
            if (camera == null) return;
            Vector3 at = camera.transform.position;
            float target = water.Contains(at) ? 1f : 0f;
            bool jumped = !_seen || (at - _lastCamera).sqrMagnitude > JumpM * JumpM;
            _seen = true;
            _lastCamera = at;
            float wet = jumped ? target : Mathf.MoveTowards(_wet, target, Time.unscaledDeltaTime / fadeSeconds);
            if (wet == _wet) return;
            if (_wet == 0f)
            {
                // The dry look to put back, as it is now: other scripts may have set it since Start.
                _sun = RenderSettings.sun;
                _fog = RenderSettings.fogColor;
                _fogStart = RenderSettings.fogStartDistance;
                _fogEnd = RenderSettings.fogEndDistance;
                _ambient = RenderSettings.ambientProbe;
                _reflections = RenderSettings.reflectionIntensity;
                if (_sun != null) { _sunColour = _sun.color; _sunIntensity = _sun.intensity; }
            }
            _wet = wet;
            Apply();
        }

        void Apply()
        {
            RenderSettings.fogColor = Color.Lerp(_fog, fogColour, _wet);
            RenderSettings.fogStartDistance = Mathf.Lerp(_fogStart, 0f, _wet);
            RenderSettings.fogEndDistance = Mathf.Lerp(_fogEnd, fogEndM, _wet);
            RenderSettings.reflectionIntensity = _reflections * Mathf.Lerp(1f, reflectionShare, _wet);
            SphericalHarmonicsL2 ambient = _ambient;
            for (int c = 0; c < 3; c++)
                for (int k = 0; k < 9; k++)
                    ambient[c, k] = _ambient[c, k] * Mathf.Lerp(1f, lightTint[c], _wet);
            RenderSettings.ambientProbe = ambient;
            if (_sun == null) return;
            _sun.color = Color.Lerp(_sunColour, _sunColour * lightTint, _wet);
            _sun.intensity = _sunIntensity * Mathf.Lerp(1f, sunShare, _wet);
        }

        void OnDestroy()
        {
            if (_wet == 0f) return;
            _wet = 0f;
            Apply();
        }
    }
}
