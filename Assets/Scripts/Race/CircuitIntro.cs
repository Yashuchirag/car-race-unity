using UnityEngine;

namespace CarRace.UnityGame
{
    /// <summary>
    /// The circuit from the air before a solo race, as a broadcast opens one: a slow turn round
    /// the whole circuit with its name, length and laps, for Seconds, then a fade to your car
    /// and the countdown. Enter or Space (or the pad's A) skips it. RaceDirector holds the
    /// countdown while it plays. Not shown on a restart, in a LAN race (every machine counts
    /// down together), or under -benchmark or -trailer, so those stay as they were; -intro
    /// shows it even then, for testing.
    ///
    /// The shot is the trailer's aerial (Debug/Trailer.cs): out at 0.7 of the circuit's reach
    /// from its middle and up a third of it, looking at the middle, the land drawn at full
    /// detail and the fog thinned, both put back after.
    /// </summary>
    public sealed class CircuitIntro : MonoBehaviour
    {
        /// <summary>A track intro in racing games and broadcasts runs about 6 to 10 s.</summary>
        public const float Seconds = 8f;
        const float FadeSeconds = 0.5f;
        const float StartYawDeg = 30f, TurnDeg = 40f;

        /// <summary>Set by a restart, so the same race again goes straight to the countdown.</summary>
        public static bool SkipOnce;

        public bool Playing { get; private set; }

        Camera _camera;
        CarCamera[] _followers;
        Vector3 _middle;
        float _reach, _t;
        bool _hudWas;
        string _title, _details;
        float[] _pixelError;
        Terrain[] _terrains;
        float _fogDensity, _fogStart, _fogEnd;
        GUIStyle _titleStyle, _detailStyle, _hintStyle;

        public static bool Wanted()
        {
            if (SkipOnce) { SkipOnce = false; return false; }
            string[] args = System.Environment.GetCommandLineArgs();
            if (System.Array.IndexOf(args, "-intro") >= 0) return true;
            return System.Array.IndexOf(args, "-benchmark") < 0 && System.Array.IndexOf(args, "-trailer") < 0;
        }

        public void Play(TrackPath path, int laps)
        {
            _camera = Camera.main;
            if (_camera == null || path == null || path.centre.Length < 3) return;
            foreach (Vector3 p in path.centre) _middle += p;
            _middle /= path.centre.Length;
            float length = 0f;
            for (int i = 0; i < path.centre.Length; i++)
            {
                Vector3 p = path.centre[i];
                _reach = Mathf.Max(_reach, Vector3.Distance(new Vector3(p.x, _middle.y, p.z), _middle));
                length += Vector3.Distance(p, path.centre[(i + 1) % path.centre.Length]);
            }
            _title = path.trackName.ToUpperInvariant();
            _details = $"{length / 1000f:0.0} KM  ·  {laps} {(laps == 1 ? "LAP" : "LAPS")}";

            _followers = FindObjectsByType<CarCamera>(FindObjectsSortMode.None);
            foreach (CarCamera follow in _followers) follow.enabled = false;
            _hudWas = Hud.Hidden;
            Hud.Hidden = true;
            // From the air the terrain's distant patches are simplified and rise over the road
            // on alternate frames; and the fog is set for a driver's eye, so a kilometre of it
            // turns the land grey.
            _terrains = FindObjectsByType<Terrain>(FindObjectsSortMode.None);
            _pixelError = new float[_terrains.Length];
            for (int i = 0; i < _terrains.Length; i++) { _pixelError[i] = _terrains[i].heightmapPixelError; _terrains[i].heightmapPixelError = 1f; }
            _fogDensity = RenderSettings.fogDensity;
            _fogStart = RenderSettings.fogStartDistance;
            _fogEnd = RenderSettings.fogEndDistance;
            RenderSettings.fogDensity *= 0.4f;
            RenderSettings.fogStartDistance *= 2.5f;
            RenderSettings.fogEndDistance *= 2.5f;
            _camera.fieldOfView = 50f;
            Playing = true;
            _firstFrame = Time.frameCount;
            Place();
        }

        void Update()
        {
            if (!Playing) return;
            // Game time, so the pause menu (time scale 0) pauses it too.
            _t += Time.deltaTime;
            bool skip = Time.timeScale > 0f && (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.Space)
                                                || Input.GetKeyDown(KeyCode.JoystickButton0));
            if (skip || _t >= Seconds) End();
        }

        void LateUpdate()
        {
            if (Playing) Place();
        }

        void Place()
        {
            float s = Mathf.Clamp01(_t / Seconds);
            float yaw = (StartYawDeg + TurnDeg * s) * Mathf.Deg2Rad;
            var offset = new Vector3(Mathf.Sin(yaw), 0f, Mathf.Cos(yaw)) * _reach * 0.7f;
            _camera.transform.position = _middle + offset + Vector3.up * _reach * Mathf.Lerp(0.36f, 0.3f, s);
            _camera.transform.LookAt(_middle);
        }

        void End()
        {
            Playing = false;
            Debug.Log($"INTRO ended after {_t:0.0} s, {Time.frameCount - _firstFrame} frames");
            for (int i = 0; i < _terrains.Length; i++)
                if (_terrains[i] != null) _terrains[i].heightmapPixelError = _pixelError[i];
            RenderSettings.fogDensity = _fogDensity;
            RenderSettings.fogStartDistance = _fogStart;
            RenderSettings.fogEndDistance = _fogEnd;
            foreach (CarCamera follow in _followers)
                if (follow != null) { follow.Snap(); follow.enabled = true; }
            Hud.Hidden = _hudWas;
            Destroy(this, 1f);
            _fadeInFrom = Time.unscaledTime;
        }

        float _fadeInFrom = -1f;
        int _firstFrame;

        void OnGUI()
        {
            if (Event.current.type != EventType.Repaint) return;
            // Black in at the start and out at the end, and up again from black on the car.
            float black = 0f;
            if (Playing) black = Mathf.Max(1f - _t / FadeSeconds, 1f - (Seconds - _t) / FadeSeconds);
            else if (_fadeInFrom >= 0f) black = 1f - (Time.unscaledTime - _fadeInFrom) / FadeSeconds;
            if (Playing)
            {
                _titleStyle ??= new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.BoldAndItalic, normal = { textColor = Color.white } };
                _detailStyle ??= new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold, normal = { textColor = new Color(1f, 1f, 1f, 0.8f) } };
                _hintStyle ??= new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleRight, normal = { textColor = new Color(1f, 1f, 1f, 0.7f) } };
                _titleStyle.fontSize = Hud.Font(44);
                _detailStyle.fontSize = Hud.Font(20);
                _hintStyle.fontSize = Hud.Font(16);
                float x = Hud.Px(60f), y = Screen.height - Hud.Px(170f);
                Hud.Fill(new Rect(x, y, Hud.Px(6f), Hud.Px(92f)), new Color(0.9f, 0.12f, 0.1f));
                GUI.Label(new Rect(x + Hud.Px(22f), y - Hud.Px(4f), Screen.width, Hud.Px(60f)), _title, _titleStyle);
                GUI.Label(new Rect(x + Hud.Px(24f), y + Hud.Px(56f), Screen.width, Hud.Px(30f)), _details, _detailStyle);
                GUI.Label(new Rect(0f, Screen.height - Hud.Px(60f), Screen.width - Hud.Px(40f), Hud.Px(30f)), "ENTER  SKIP", _hintStyle);
            }
            if (black > 0f) Hud.Fill(new Rect(0f, 0f, Screen.width, Screen.height), new Color(0f, 0f, 0f, Mathf.Clamp01(black)));
        }

        void OnDestroy()
        {
            if (Playing) End();
        }
    }
}
