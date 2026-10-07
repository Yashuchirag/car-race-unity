using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace CarRace.UnityGame
{
    /// <summary>
    /// One shot of the trailer, started by -trailer DIR -trailerShot KIND and doing nothing
    /// otherwise. The game runs at a fixed 60 frames a second of game time
    /// (Time.captureFramerate) however slowly it renders, so the laptop's stutter never reaches
    /// the footage; each frame of the shot is saved as DIR/00001.jpg on, and the cars' engines
    /// and tyres are taken from their synthesisers in step with the frames (SynthVoice.Offline)
    /// into DIR/audio.wav, heard from the camera. Then the game quits. Tools/trailer renders
    /// every shot and cuts them together.
    ///
    /// In the lobby: garage (a slow move round the car, menu hidden), bodies (the four bodies
    /// in four colours), garagemenu (the GARAGE tab, paint changing), setup (the setup screen's
    /// tabs) and circuits (the RACE tab, every circuit). On the circuit given by -track, with
    /// the player's car driven by an AI: aerial (over the circuit), pass (the field through
    /// the first real corner on lap one, from its outside), drone (above and behind the leader),
    /// start (the launch, from beside the front of the grid), side (alongside your car), and
    /// chase and cockpit (the game's own views, with the HUD; -cameraView Cockpit for the latter).
    ///
    ///   CarRace.exe -trailer D:\trailer\isebay-pass -trailerShot pass -track "Track Ise Bay Circuit" -aiCars 7
    /// </summary>
    public sealed class Trailer : MonoBehaviour
    {
        const int Fps = 60;
        static readonly string[] KeptInts = { "CarRace.CarColour", "CarRace.CarDesign" };
        static readonly string[] KeptStrings = { "CarRace.CarCustomColour", "CarRace.Track" };

        string _dir, _kind;
        readonly Dictionary<string, int> _savedInts = new Dictionary<string, int>();
        readonly Dictionary<string, string> _savedStrings = new Dictionary<string, string>();
        readonly List<Task> _writes = new List<Task>();
        int _frame;
        Action<float> _move;
        float _moveAt;

        // Sound: samples owed per frame, kept exact over the shot, and the mix while recording.
        bool _recording;
        double _sampleClock;
        readonly List<short> _samples = new List<short>(48000 * 2 * 10);
        SynthVoice[] _voices = new SynthVoice[0];
        int _voicesFoundAt = -1000;
        bool _flatPlayer;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void StartIfAsked()
        {
            string dir = Flag("-trailer"), kind = Flag("-trailerShot");
            if (dir == null || kind == null) return;
            var go = new GameObject("Trailer");
            DontDestroyOnLoad(go);
            var trailer = go.AddComponent<Trailer>();
            trailer._dir = dir;
            trailer._kind = kind;
        }

        static string Flag(string name)
        {
            string[] args = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        // Start, not Awake: Awake runs inside AddComponent, before StartIfAsked has set the fields.
        void Start()
        {
            Directory.CreateDirectory(_dir);
            foreach (string f in Directory.GetFiles(_dir)) File.Delete(f);
            Time.captureFramerate = Fps;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            SynthVoice.Offline = true;
            // The lobby shots pick bodies, colours and circuits as a person would, which the
            // game saves: put back what was there when the shot ends.
            foreach (string key in KeptInts)
                if (PlayerPrefs.HasKey(key)) _savedInts[key] = PlayerPrefs.GetInt(key);
            foreach (string key in KeptStrings)
                if (PlayerPrefs.HasKey(key)) _savedStrings[key] = PlayerPrefs.GetString(key);
            _flatPlayer = _kind == "chase" || _kind == "cockpit";
            Hud.Hidden = !_flatPlayer;
            SceneManager.sceneLoaded += (_, __) => RaceLoaded();
            StartCoroutine(Run());
        }

        void OnApplicationQuit()
        {
            foreach (string key in KeptInts)
                if (_savedInts.TryGetValue(key, out int value)) PlayerPrefs.SetInt(key, value);
                else PlayerPrefs.DeleteKey(key);
            foreach (string key in KeptStrings)
                if (_savedStrings.TryGetValue(key, out string value)) PlayerPrefs.SetString(key, value);
                else PlayerPrefs.DeleteKey(key);
            PlayerPrefs.Save();
        }

        /// <summary>The shot's move for this frame, after everything else has moved, so the
        /// camera is where this frame's cars are.</summary>
        void LateUpdate() => _move?.Invoke(_moveAt);

        /// <summary>As the race scene loads, before its Start: the AI drives your car too.</summary>
        void RaceLoaded()
        {
            var director = FindAnyObjectByType<RaceDirector>();
            if (director == null) return;
            director.AiDrivesPlayer = true;
            foreach (var recorder in FindObjectsByType<TelemetryRecorder>(FindObjectsSortMode.None)) recorder.enabled = false;
            // The braking guide on the road is the driver's, so only in the game's own views.
            if (!_flatPlayer)
                foreach (var guide in FindObjectsByType<RacingLineGuide>(FindObjectsSortMode.None))
                    if (guide.TryGetComponent(out MeshRenderer renderer)) renderer.enabled = false;
        }

        IEnumerator Run()
        {
            yield return null;
            var menu = FindAnyObjectByType<LobbyMenu>();
            if (menu != null && _kind is "garage" or "bodies" or "garagemenu" or "setup" or "circuits")
            {
                yield return Lobby(menu);
            }
            else
            {
                SceneManager.LoadScene(Flag("-track") ?? "Track Ise Bay Circuit");
                for (int f = 0; f < 3; f++) yield return null;
                yield return Race();
            }
            yield return Finish();
        }

        // ---- The lobby ----

        IEnumerator Lobby(LobbyMenu menu)
        {
            LobbyCamera orbit = menu.Orbit;
            const float carYaw = 345f;
            switch (_kind)
            {
                case "garage":
                    menu.TrailerHideMenu(true);
                    menu.TrailerBody(0);
                    menu.TrailerColour(0);
                    orbit.ShiftRight = 0f;
                    yield return Settle();
                    yield return Record(5f, t => orbit.Hold(carYaw + 20f + 50f * Smooth(t / 5f), 4f + 6f * t / 5f, 6.6f - 0.8f * Smooth(t / 5f)));
                    break;

                case "bodies":
                    menu.TrailerHideMenu(true);
                    orbit.ShiftRight = 0f;
                    int[] paint = { 0, 2, 4, 6 };
                    menu.TrailerBody(0);
                    menu.TrailerColour(paint[0]);
                    yield return Settle();
                    int shown = 0;
                    yield return Record(4.8f, t =>
                    {
                        int k = Mathf.Min(3, (int)(t / 1.2f));
                        if (k != shown)
                        {
                            shown = k;
                            menu.TrailerBody(k);
                            menu.TrailerColour(paint[k]);
                        }
                        orbit.Hold(carYaw + 30f + 8f * t, 6f, 6.5f);
                    });
                    break;

                case "garagemenu":
                    menu.TrailerTab(1);
                    menu.TrailerBody(0);
                    menu.TrailerColour(0);
                    yield return Settle();
                    int last = 0;
                    yield return Record(4.5f, t =>
                    {
                        int k = Mathf.Min(6, (int)(t / 0.6f));
                        if (k != last)
                        {
                            last = k;
                            menu.TrailerColour(k);
                        }
                        orbit.Hold(carYaw + 35f + 6f * t, 9f, 8.5f);
                    });
                    break;

                case "setup":
                    menu.TrailerTab(1);
                    menu.TrailerBody(0);
                    menu.TrailerColour(0);
                    menu.TrailerSetup(0);
                    yield return Settle();
                    yield return Record(4.8f, t => menu.TrailerSetup(Mathf.Min(5, (int)(t / 0.8f))));
                    break;

                case "circuits":
                    menu.TrailerTab(0);
                    menu.TrailerBody(0);
                    menu.TrailerColour(0);
                    menu.TrailerCircuit(0);
                    yield return Settle();
                    int count = menu.CircuitCount;
                    yield return Record(0.6f * count + 0.6f, t => menu.TrailerCircuit(Mathf.Min(count - 1, (int)(t / 0.6f))));
                    break;
            }
        }

        // ---- The race ----

        IEnumerator Race()
        {
            var director = FindAnyObjectByType<RaceDirector>();
            var path = FindAnyObjectByType<TrackPath>();
            if (director == null || path == null)
            {
                Debug.LogError("Trailer: no race in this scene.");
                yield break;
            }
            // After the director's Start, which puts the extra AI cars on the grid.
            var cars = new List<CarController> { director.Player };
            cars.AddRange(director.AiCars);
            cars.RemoveAll(c => c == null || !c.gameObject.activeInHierarchy);
            Camera camera = Camera.main;
            if (!_flatPlayer)
                foreach (var follow in FindObjectsByType<CarCamera>(FindObjectsSortMode.None)) follow.enabled = false;
            var track = new Track(path);
            float time = 0f;   // since the scene loaded, in frames of game time
            IEnumerator Until(float seconds)
            {
                while (time < seconds)
                {
                    time += 1f / Fps;
                    yield return EndOfFrame();
                }
            }

            switch (_kind)
            {
                case "aerial":
                {
                    camera.fieldOfView = 50f;
                    // From the air the terrain's distant patches are simplified (heightmapPixelError
                    // 5), and rise over the road on alternate frames: the far road flickers. Full
                    // detail costs nothing here, the shot being rendered offline.
                    foreach (var terrain in FindObjectsByType<Terrain>(FindObjectsSortMode.None)) terrain.heightmapPixelError = 1f;
                    // The distance fog is set for a driver's eye; a kilometre of it turns the land grey.
                    RenderSettings.fogDensity *= 0.4f;
                    RenderSettings.fogStartDistance *= 2.5f;
                    RenderSettings.fogEndDistance *= 2.5f;
                    yield return Until(2f);
                    yield return Record(5f, t =>
                    {
                        float yaw = (35f + 6f * t) * Mathf.Deg2Rad;
                        var offset = new Vector3(Mathf.Sin(yaw), 0f, Mathf.Cos(yaw)) * track.Reach * 0.7f;
                        camera.transform.position = track.Middle + offset + Vector3.up * track.Reach * 0.32f;
                        camera.transform.LookAt(track.Middle);
                    });
                    break;
                }

                case "pass":
                {
                    int corner = track.FirstCorner(150f, 35f, out float bend);
                    Vector3 apex = track.At(corner);
                    Vector3 outside = track.Right(corner) * (bend > 0f ? -1f : 1f);
                    Vector3 eye = apex + outside * (track.Width(corner, outside) + 7f) + Vector3.up * 1.6f;
                    Vector3 aim = track.At(corner - track.Ahead(40f));
                    camera.transform.position = eye;
                    camera.fieldOfView = 30f;
                    camera.transform.rotation = Quaternion.LookRotation(aim - eye);
                    // Wait for the leader to come within 75 m of the apex, then follow the
                    // field through: aim at the middle of the cars near the corner.
                    while (Nearest(cars, apex) > 75f && time < 60f)
                    {
                        time += 1f / Fps;
                        yield return EndOfFrame();
                    }
                    yield return Record(5f, t =>
                    {
                        Vector3 sum = Vector3.zero;
                        int n = 0;
                        foreach (var car in cars)
                            if (Vector3.Distance(car.transform.position, apex) < 60f) { sum += car.transform.position; n++; }
                        if (n > 0) aim = Vector3.Lerp(aim, sum / n, 1f - Mathf.Exp(-3f / Fps));
                        camera.transform.rotation = Quaternion.LookRotation(aim + Vector3.up * 0.5f - eye);
                    });
                    break;
                }

                case "drone":
                {
                    camera.fieldOfView = 55f;
                    yield return Until(12f);
                    CarController leader = Leader(cars, track);
                    Vector3 Rig() => leader.transform.position - Flat(leader.transform.forward) * 10f + Vector3.up * 4.5f;
                    Vector3 rig = Rig();
                    yield return Record(5f, t =>
                    {
                        rig = Vector3.Lerp(rig, Rig(), 1f - Mathf.Exp(-4f / Fps));
                        camera.transform.position = rig;
                        camera.transform.LookAt(leader.transform.position + Flat(leader.transform.forward) * 8f);
                    });
                    break;
                }

                case "start":
                {
                    // From the left edge of the road ahead of the front row, low, looking back
                    // down the grid; the cars launch past it.
                    int at = track.Ahead(25f);
                    Vector3 eye = track.At(at) - track.Right(at) * (track.Width(at, -track.Right(at)) - 0.8f) + Vector3.up * 0.7f;
                    camera.fieldOfView = 45f;
                    Vector3 aim = track.At(-track.Ahead(20f));
                    yield return Until(0.5f);
                    yield return Record(6.5f, t =>
                    {
                        CarController leader = Leader(cars, track);
                        if (t > 3f) aim = Vector3.Lerp(aim, leader.transform.position, 1f - Mathf.Exp(-5f / Fps));
                        camera.transform.position = eye;
                        camera.transform.rotation = Quaternion.LookRotation(aim + Vector3.up * 0.4f - eye);
                    });
                    break;
                }

                case "side":
                {
                    camera.fieldOfView = 50f;
                    // Alongside the car only the wheels move fast on screen: blurring them smears
                    // the spokes into a swirl, and blurring the camera's motion softens the car.
                    foreach (var volume in FindObjectsByType<Volume>(FindObjectsSortMode.None))
                        if (volume.profile != null && volume.profile.TryGet(out MotionBlur blur))
                            blur.active = false;
                    yield return Until(15f);
                    Transform car = director.Player.transform;
                    Vector3 Rig() => car.position + Flat(car.right) * 4.6f + Flat(car.forward) * 3.4f + Vector3.up * 0.8f;
                    Vector3 rig = Rig();
                    yield return Record(4.5f, t =>
                    {
                        rig = Vector3.Lerp(rig, Rig(), 1f - Mathf.Exp(-12f / Fps));
                        camera.transform.position = rig;
                        camera.transform.LookAt(car.position + Vector3.up * 0.5f);
                    });
                    break;
                }

                case "chase":
                    yield return Until(36f);
                    yield return Record(5f, null);
                    break;

                case "cockpit":
                    yield return Until(46f);
                    yield return Record(4f, null);
                    break;

                default:
                    Debug.LogError($"Trailer: no shot called {_kind}.");
                    break;
            }
        }

        static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z).normalized;

        static float Nearest(List<CarController> cars, Vector3 point)
        {
            float best = float.MaxValue;
            foreach (var car in cars) best = Mathf.Min(best, Vector3.Distance(car.transform.position, point));
            return best;
        }

        /// <summary>The car furthest round the lap, on lap one: the one nearest the start line
        /// ahead of it, by centreline index.</summary>
        static CarController Leader(List<CarController> cars, Track track)
        {
            CarController best = cars[0];
            int most = -1;
            foreach (var car in cars)
            {
                int i = track.Index(car.transform.position);
                if (i > track.Count * 3 / 4) i -= track.Count;   // still behind the line on the grid
                if (i > most) { most = i; best = car; }
            }
            return best;
        }

        // ---- Recording ----

        static float Smooth(float t) => t * t * (3f - 2f * t);

        /// <summary>A second of frames not saved: the scene's first frames, the menu's slides.</summary>
        IEnumerator Settle()
        {
            for (int f = 0; f < Fps; f++) yield return EndOfFrame();
        }

        IEnumerator Record(float seconds, Action<float> move)
        {
            // A few frames at the first pose before saving any, so the jump there does not
            // show as one frame of motion blur.
            for (int f = 0; f < 8; f++)
            {
                _move = move;
                _moveAt = 0f;
                yield return EndOfFrame();
            }
            _recording = true;
            int frames = Mathf.RoundToInt(seconds * Fps);
            for (int f = 0; f < frames; f++)
            {
                // Moved in the next frame's LateUpdate, saved at its end.
                _move = move;
                _moveAt = f / (float)Fps;
                yield return EndOfFrame();
                Save();
            }
            _move = null;
            _recording = false;
        }

        /// <summary>The end of this frame, once it has rendered: its sound mixed, then on.</summary>
        IEnumerator EndOfFrame()
        {
            yield return new WaitForEndOfFrame();
            Mix();
        }

        void Save()
        {
            Texture2D shot = ScreenCapture.CaptureScreenshotAsTexture();
            byte[] jpg = shot.EncodeToJPG(93);
            Destroy(shot);
            string file = Path.Combine(_dir, $"{++_frame:00000}.jpg");
            _writes.Add(Task.Run(() => File.WriteAllBytes(file, jpg)));
        }

        /// <summary>
        /// One frame's worth of every car's sound, as Unity would place it: your car flat in
        /// the game's own views, every car otherwise from where it is, at Unity's logarithmic
        /// roll-off (CarAudio: 10 m to 600 m) and panned by its side of the camera.
        /// </summary>
        void Mix()
        {
            if (Time.frameCount - _voicesFoundAt > 30)
            {
                _voices = FindObjectsByType<SynthVoice>(FindObjectsSortMode.None);
                _voicesFoundAt = Time.frameCount;
            }
            int rate = AudioSettings.outputSampleRate;
            _sampleClock += rate / (double)Fps;
            int count = (int)_sampleClock;
            _sampleClock -= count;
            if (_voices.Length == 0)
            {
                if (_recording) for (int i = 0; i < count * 2; i++) _samples.Add(0);
                return;
            }

            Transform ear = Camera.main != null ? Camera.main.transform : transform;
            var left = new float[_voices.Length];
            var right = new float[_voices.Length];
            for (int v = 0; v < _voices.Length; v++)
            {
                SynthVoice voice = _voices[v];
                if (voice == null) continue;
                bool player = voice.GetComponentInParent<DriverInput>() != null;
                if (voice.Tyres != null && player) voice.Tyres.Wind = _flatPlayer ? 1f : 0f;
                if (player && _flatPlayer)
                {
                    left[v] = right[v] = 0.85f;
                    continue;
                }
                Vector3 to = voice.transform.position - ear.position;
                float distance = to.magnitude;
                float gain = Mathf.Min(1f, 10f / Mathf.Max(distance, 0.01f)) * (distance > 600f ? 0f : 1f);
                float pan = distance > 0.01f ? Vector3.Dot(to / distance, ear.right) : 0f;
                left[v] = gain * (1f - 0.5f * Mathf.Max(0f, pan));
                right[v] = gain * (1f - 0.5f * Mathf.Max(0f, -pan));
            }

            for (int i = 0; i < count; i++)
            {
                float l = 0f, r = 0f;
                for (int v = 0; v < _voices.Length; v++)
                {
                    if (_voices[v] == null) continue;
                    float s = _voices[v].Next();
                    l += s * left[v];
                    r += s * right[v];
                }
                if (!_recording) continue;
                _samples.Add((short)(Mathf.Clamp(l * 0.7f, -1f, 1f) * 32767f));
                _samples.Add((short)(Mathf.Clamp(r * 0.7f, -1f, 1f) * 32767f));
            }
        }

        IEnumerator Finish()
        {
            Task.WaitAll(_writes.ToArray());
            int rate = AudioSettings.outputSampleRate, bytes = _samples.Count * 2;
            using (var w = new BinaryWriter(File.Create(Path.Combine(_dir, "audio.wav"))))
            {
                w.Write(System.Text.Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + bytes);
                w.Write(System.Text.Encoding.ASCII.GetBytes("WAVEfmt ")); w.Write(16);
                w.Write((short)1); w.Write((short)2); w.Write(rate); w.Write(rate * 4);
                w.Write((short)4); w.Write((short)16);
                w.Write(System.Text.Encoding.ASCII.GetBytes("data")); w.Write(bytes);
                foreach (short s in _samples) w.Write(s);
            }
            Debug.Log($"Trailer: {_kind}, {_frame} frames and {_samples.Count / 2 / (float)rate:0.00} s of sound in {_dir}; " +
                      $"unscaled time {Time.unscaledTime:0.00} s at frame {Time.frameCount}.");
            yield return null;
            Application.Quit();
        }

        /// <summary>The circuit's centreline, for placing cameras.</summary>
        sealed class Track
        {
            readonly Vector3[] _c;
            readonly float[] _left, _right;
            readonly float _spacing;
            public readonly Vector3 Middle;
            public readonly float Reach;

            public Track(TrackPath path)
            {
                _c = path.centre;
                _left = path.widthLeft;
                _right = path.widthRight;
                _spacing = Mathf.Max(path.sampleSpacing, 0.1f);
                foreach (Vector3 p in _c) Middle += p;
                Middle /= _c.Length;
                foreach (Vector3 p in _c) Reach = Mathf.Max(Reach, Vector3.Distance(new Vector3(p.x, Middle.y, p.z), Middle));
            }

            public int Count => _c.Length;
            public Vector3 At(int i) => _c[((i % _c.Length) + _c.Length) % _c.Length];
            public int Ahead(float metres) => Mathf.RoundToInt(metres / _spacing);

            public Vector3 Right(int i)
            {
                Vector3 d = At(i + 1) - At(i - 1);
                return new Vector3(d.z, 0f, -d.x).normalized;
            }

            /// <summary>From the centreline to the road's edge at i, on the side <paramref name="side"/> points to.</summary>
            public float Width(int i, Vector3 side)
            {
                i = ((i % _c.Length) + _c.Length) % _c.Length;
                float[] widths = Vector3.Dot(side, Right(i)) > 0f ? _right : _left;
                return widths.Length == _c.Length ? widths[i] : 6f;
            }

            public int Index(Vector3 p)
            {
                int best = 0;
                for (int i = 0; i < _c.Length; i++)
                    if ((_c[i] - p).sqrMagnitude < (_c[best] - p).sqrMagnitude) best = i;
                return best;
            }

            /// <summary>The first point past <paramref name="fromMetres"/> where the road turns
            /// more than <paramref name="degrees"/> over 40 m, at the tightest point of that turn.</summary>
            public int FirstCorner(float fromMetres, float degrees, out float bend)
            {
                int span = Ahead(20f);
                float Bend(int i) => Vector3.SignedAngle(Flat(At(i) - At(i - span)), Flat(At(i + span) - At(i)), Vector3.up);
                for (int i = Ahead(fromMetres); i < _c.Length; i++)
                {
                    if (Mathf.Abs(Bend(i)) < degrees) continue;
                    int best = i;
                    for (int j = i; j < i + Ahead(60f); j++)
                        if (Mathf.Abs(Bend(j)) > Mathf.Abs(Bend(best))) best = j;
                    bend = Bend(best);
                    return best;
                }
                bend = 0f;
                return Ahead(fromMetres);
            }
        }
    }
}
