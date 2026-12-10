using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using CarRace.Track;
using CarRace.Vehicle;

namespace CarRace.UnityGame
{
    /// <summary>
    /// A scene on an authored 3D layout (PLAN_IMAGINARY_CIRCUIT.md): the imaginary circuit, or the
    /// proving ground with one of each of its elements, driven in the Aether, alone: a time trial.
    /// It stands the car's wheels on the layout's road as the harness's car stands on it, and gives
    /// the car its sound, which a circuit's RaceDirector would.
    ///
    /// With -autopilot the car drives itself with the harness's scripted driver (PathDriver3D),
    /// and every half second the log gets where it is and how, for a build nobody sits at:
    /// "AUTOPILOT t 12.0 s 310 m 98 km/h up.y -0.99 seal 1.00 air 72% ...". With -shots DIR it
    /// saves a screenshot on the first lap at the middle of each element, and in a tube where
    /// the road is a wall and where it is upside down; with -autopilotLaps N it quits after N,
    /// once it has saved one from each of the scene's views as well. After its first lap it logs
    /// the frame rate in each setting: "AUTOPILOT fps by setting: Spaceport 131, ...".
    ///
    /// Driven by hand, every tenth of a second the log gets a DRIVE line: where, how fast, which
    /// way up against the road, how far off the line and above the road, wheels down, and the
    /// inputs; and a DRIVE RESET line at each R. Your drive is then something to read back, line
    /// by line, against the harness (2026-12-09).
    /// </summary>
    public sealed class ImaginaryTrack : MonoBehaviour
    {
        [SerializeField] TrackPath track;
        [SerializeField] CarController car;
        [Tooltip("Share of the layout's planned speed the autopilot holds. The harness's lap is at 0.85.")]
        [SerializeField] float autopilotPace = 0.85f;
        [Tooltip("Cameras -shots also looks from once its laps are done, each setting framed as its concept render is.")]
        [SerializeField] Transform views;

        TrackData _road;
        PathDriver3D _driver;
        VehicleInputs _last;
        float _logClock;
        float _lowestUp = 1f;
        readonly List<(int index, string name)> _shots = new List<(int, string)>();
        string _shotFolder;
        int _laps = -1, _lapsWanted, _lastIndex;   // -1 until the car first crosses the line
        float _lapStart, _lapStartReal;
        int _frames;
        int[] _settingFrames;                      // the first lap's frames and seconds in each setting
        float[] _settingSeconds;

        // Start, not Awake: the car's model and its ground exist once its own Awake has run.
        void Start()
        {
            if (track == null || car == null || !track.Is3D) { enabled = false; return; }
            _road = track.ToTrackData();
            car.UseRoad(_road);
            float lowest = float.PositiveInfinity;
            foreach (var p in _road.Centre) lowest = Mathf.Min(lowest, p.Y);
            car.FallLimitY = Mathf.Min(car.FallLimitY, lowest - 30f);
            CarAudio.Attach(car, player: true);
            if (Debug.isDebugBuild && Flag("-profileDir") != null)
            {
                _profileDir = Flag("-profileDir");
                float.TryParse(Flag("-profileFrom"), out _profileFrom);
                _profileTo = float.TryParse(Flag("-profileTo"), out float to) ? to : float.MaxValue;
            }

            if (Array.IndexOf(Environment.GetCommandLineArgs(), "-autopilot") < 0)
            {
                _recording = true;
                car.Recovering += () => Debug.Log($"DRIVE RESET t {Time.timeSinceLevelLoad:0.00} s at {car.RoadIndex * _road.SampleSpacingM:0} m, {car.SpeedKph:0} km/h");
                return;
            }
            // Nobody sits at an autopilot run: without this the game pauses whenever its window
            // loses focus, the lap stalls and the frame rate counts the pause.
            Application.runInBackground = true;
            _driver = new PathDriver3D(_road) { Pace = autopilotPace };
            _last = new VehicleInputs { Fan = 1f };
            car.Autopilot = Drive;
            var timer = car.GetComponent<LapTimer>();
            if (timer != null) timer.RecordsBest = false;
            _lastIndex = car.RoadIndex;
            _lapsWanted = int.TryParse(Flag("-autopilotLaps"), out int laps) ? laps : 0;
            _shotFolder = Flag("-shots");
            if (_shotFolder != null) PlanShots();
            if (track.settings.Length > 1 && track.setting.Length == _road.Count)
            {
                _settingFrames = new int[track.settings.Length];
                _settingSeconds = new float[track.settings.Length];
            }
            Debug.Log($"AUTOPILOT on at {autopilotPace:0.00} of the layout's speeds, {_road.LengthM:0} m a lap, "
                    + $"{_shots.Count} screenshots, {(_lapsWanted > 0 ? _lapsWanted + " laps" : "until closed")}");
        }

        static string Flag(string name)
        {
            string[] args = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        /// <summary>A screenshot at the middle of each run of road that is not plain road or a
        /// tunnel, in a tube where the road first stands on its side and where it is most upside
        /// down, and a third of the way into each setting of the imaginary circuit.</summary>
        void PlanShots()
        {
            int n = _road.Count;
            if (track.settings.Length > 1 && track.setting.Length == n)
                for (int i = 1; i < n; i++)
                    if (track.setting[i] != track.setting[i - 1] || i == 1)
                    {
                        int k = track.setting[i], end = i;
                        while (end + 1 < n && track.setting[end + 1] == k) end++;
                        _shots.Add((i + (end - i) / 3, track.settings[k].ToLowerInvariant().Replace(' ', '-')));
                    }
            for (int first = 0; first < n; first++)
            {
                byte kind = _road.Section[first];
                if (kind == TrackData.SectionRoad || kind == TrackData.SectionTunnel) continue;
                int last = first;
                while (last + 1 < n && _road.Section[last + 1] == kind) last++;
                _shots.Add(((first + last) / 2, SectionName(kind)));
                if (kind == TrackData.SectionTube)
                {
                    int wall = first, lowest = first;
                    while (wall < last && _road.Up[wall].Y > 0.1f) wall++;
                    for (int i = first; i <= last; i++) if (_road.Up[i].Y < _road.Up[lowest].Y) lowest = i;
                    if (wall < last) _shots.Add((wall, "tube-wall"));
                    _shots.Add((lowest, "tube-upside-down"));
                }
                first = last;
            }
            _shots.Sort((a, b) => a.index.CompareTo(b.index));
            System.IO.Directory.CreateDirectory(_shotFolder);
        }

        static string SectionName(byte kind) => kind switch
        {
            TrackData.SectionTube => "tube", TrackData.SectionWall => "wall", TrackData.SectionLoop => "loop",
            TrackData.SectionCurl => "curl", TrackData.SectionFlight => "flight", TrackData.SectionGap => "gap",
            _ => "road",
        };

        // Hitches, for your report of stutter all through the lap (2026-12-09): every frame that
        // takes 2.5 times the usual and at least 25 ms, with where it was and whether a garbage
        // collection ran in it. The usual is a slow average of the frames that were not hitches.
        float _usualFrame = 1f / 60f;
        int _gcSeen = -1, _hitches;
        const float HitchShare = 2.5f, HitchMinS = 0.025f, HitchSkipS = 3f;

        void LogHitch()
        {
            float dt = Time.unscaledDeltaTime;
            int gc = System.GC.CollectionCount(0);
            int collected = _gcSeen < 0 ? 0 : gc - _gcSeen;
            _gcSeen = gc;
            if (Time.timeSinceLevelLoad < HitchSkipS) return;
            if (dt > HitchMinS && dt > HitchShare * _usualFrame)
            {
                _hitches++;
                int index = car != null ? car.RoadIndex : -1;
                Debug.Log($"HITCH {_hitches} at {DateTime.Now:HH:mm:ss.fff} t {Time.timeSinceLevelLoad:0.00} s {index * _road.SampleSpacingM:0} m "
                        + $"{(index >= 0 ? _road.Section != null ? SectionName(_road.Section[index]) : "" : "")} "
                        + $"{dt * 1000f:0} ms against {_usualFrame * 1000f:0.0} usual, gc {collected}, "
                        + $"{(car != null ? car.SpeedKph : 0f):0} km/h{(_chunkPath != null ? ", profile " + _chunk : "")}");
                return;
            }
            _usualFrame += (dt - _usualFrame) * 0.02f;
        }

        // A profiler capture of a stretch of road, in a development build only:
        //   -profileDir D:\path -profileFrom 16500 -profileTo 21000   (metres into the lap)
        // written as chunk-NNN.raw files of ProfileChunkFrames each, so each opens whole in the
        // editor's profiler (it holds a few hundred frames); HITCH lines name their chunk.
        // Read with ProfileReport.Run in the editor.
        string _profileDir, _chunkPath;
        float _profileFrom, _profileTo;
        int _chunk = -1, _chunkFrames;
        const int ProfileChunkFrames = 240;

        void ProfileStretch()
        {
            if (_profileDir == null || car == null) return;
            float metres = car.RoadIndex * _road.SampleSpacingM;
            bool inside = metres >= _profileFrom && metres < _profileTo;
            if (inside && (_chunkPath == null || _chunkFrames >= ProfileChunkFrames))
            {
                UnityEngine.Profiling.Profiler.enabled = false;
                _chunk++;
                _chunkFrames = 0;
                _chunkPath = System.IO.Path.Combine(_profileDir, $"chunk-{_chunk:000}");
                UnityEngine.Profiling.Profiler.logFile = _chunkPath;
                UnityEngine.Profiling.Profiler.enableBinaryLog = true;
                UnityEngine.Profiling.Profiler.enabled = true;
                Debug.Log($"PROFILE chunk {_chunk} from {metres:0} m");
            }
            else if (!inside && _chunkPath != null)
            {
                UnityEngine.Profiling.Profiler.enabled = false;
                UnityEngine.Profiling.Profiler.enableBinaryLog = false;
                UnityEngine.Profiling.Profiler.logFile = "";
                _chunkPath = null;
                Debug.Log($"PROFILE stopped at {metres:0} m after {_chunk + 1} chunks");
            }
            if (_chunkPath != null) _chunkFrames++;
        }

        void Update()
        {
            LogHitch();
            ProfileStretch();
            if (_driver == null) return;
            int index = car.RoadIndex;
            int n = _road.Count;
            if (_laps == 0 && _shots.Count > 0 && index >= _shots[0].index && index < _shots[0].index + 25)
            {
                string path = System.IO.Path.Combine(_shotFolder, $"{_shots[0].index * _road.SampleSpacingM:0000}m-{_shots[0].name}.png");
                ScreenCapture.CaptureScreenshot(path);
                Debug.Log($"AUTOPILOT screenshot {path}");
                // Where the camera is against the car, for a shot the car is not in.
                Camera camera = Camera.main;
                if (camera != null)
                {
                    Vector3 at = car.transform.InverseTransformPoint(camera.transform.position);
                    Vector3 looks = car.transform.InverseTransformDirection(camera.transform.forward);
                    Vector3 seen = camera.WorldToViewportPoint(car.transform.position);
                    Debug.Log($"AUTOPILOT camera at {at.x:0.0} {at.y:0.0} {at.z:0.0} in the car's frame, looking {looks.x:0.00} {looks.y:0.00} {looks.z:0.00}, "
                            + $"the car at viewport {seen.x:0.00} {seen.y:0.00} depth {seen.z:0.0}");
                }
                _shots.RemoveAt(0);
            }
            _frames++;
            if (_laps == 0 && _settingFrames != null && index >= 0)
            {
                _settingFrames[track.setting[index]]++;
                _settingSeconds[track.setting[index]] += Time.unscaledDeltaTime;
            }
            if (_lastIndex > n * 3 / 4 && index < n / 4)
            {
                float now = Time.timeSinceLevelLoad, real = Time.realtimeSinceStartup;
                if (_laps >= 0)
                    Debug.Log($"AUTOPILOT lap {_laps + 1} {now - _lapStart:0.00} s, lowest up.y {_lowestUp:0.00}, "
                            + $"{_frames / Mathf.Max(real - _lapStartReal, 1e-3f):0} fps on average");
                if (_laps == 0 && _settingFrames != null)
                {
                    var each = new List<string>();
                    for (int k = 0; k < _settingFrames.Length; k++)
                        each.Add($"{track.settings[k]} {_settingFrames[k] / Mathf.Max(_settingSeconds[k], 1e-3f):0}");
                    Debug.Log($"AUTOPILOT fps by setting: {string.Join(", ", each)}");
                }
                _laps++;
                _lapStart = now;
                _lapStartReal = real;
                _frames = 0;
                if (_lapsWanted > 0 && _laps >= _lapsWanted)
                {
                    ShaderWarmup.SaveRecording();
                    if (_shotFolder != null && views != null && views.childCount > 0) StartCoroutine(ShootViews());
                    else Application.Quit();
                }
            }
            _lastIndex = index;
        }

        /// <summary>A screenshot from each of the views, the readouts hidden, then quit.</summary>
        IEnumerator ShootViews()
        {
            Hud.Hidden = true;
            Camera camera = Camera.main;
            var follow = camera.GetComponent<CarCamera>();
            if (follow != null) follow.enabled = false;
            camera.fieldOfView = 60f;
            foreach (Transform view in views)
            {
                camera.transform.SetPositionAndRotation(view.position, view.rotation);
                // A few frames at the new place first, for anything that settles over frames.
                for (int frame = 0; frame < 4; frame++) yield return null;
                string path = System.IO.Path.Combine(_shotFolder, $"view-{view.name}.png");
                ScreenCapture.CaptureScreenshot(path);
                Debug.Log($"AUTOPILOT screenshot {path}");
                yield return null;
            }
            yield return null;
            Application.Quit();
        }

        bool _recording;
        float _driveClock;

        void FixedUpdate()
        {
            if (!_recording) return;
            _driveClock += Time.fixedDeltaTime;
            if (_driveClock < 0.1f) return;
            _driveClock = 0f;
            int index = car.RoadIndex;
            if (index < 0) return;
            var body = Bridge.ReadBody(car.GetComponent<Rigidbody>());
            var roadUp = _road.UpAt(index);
            var offset = body.Position - _road.Centre[index];
            var right = _road.RightAt(index, _road.Tangent(_road.Centre, index));
            int down = 0;
            foreach (var w in car.Sim.Wheels) if (w.Grounded) down++;
            var input = car.LastInputs;
            byte section = _road.Section[index];
            Debug.Log($"DRIVE t {Time.timeSinceLevelLoad:0.00} s {index * _road.SampleSpacingM:0} m {SectionName(section)} {car.SpeedKph:0} km/h "
                    + $"up.y {body.Up.Y:0.00} vs road {System.Numerics.Vector3.Dot(body.Up, roadUp):0.00} "
                    + $"off line {System.Numerics.Vector3.Dot(offset, right):0.0} m of {(System.Numerics.Vector3.Dot(offset, right) >= 0f ? _road.WidthRight[index] : _road.WidthLeft[index]):0.0} "
                    + $"above road {System.Numerics.Vector3.Dot(offset, roadUp) - car.Sim.Config.CgHeight:0.0} m wheels {down} "
                    + $"thr {input.Throttle:0.00} brk {input.Brake:0.00} steer {input.Steer:0.00} boost {input.Boost:0} lift {input.Lift:0} "
                    + $"air {car.Sim.AirShare * 100f:0}% seal {car.Sim.FanSeal:0.00}");
        }

        VehicleInputs Drive(BodyState body, float dt)
        {
            int index = car.RoadIndex;
            _last = _driver.Drive(body, car.Sim, index, _last, dt);
            _last.Fan = 1f;

            _lowestUp = Mathf.Min(_lowestUp, body.Up.Y);
            _logClock += dt;
            if (_logClock >= 0.5f)
            {
                _logClock = 0f;
                var sim = car.Sim;
                Debug.Log($"AUTOPILOT t {Time.timeSinceLevelLoad:0.0} s {index * _road.SampleSpacingM:0} m {car.SpeedKph:0} km/h "
                        + $"up.y {body.Up.Y:0.00} seal {sim.FanSeal:0.00} air {sim.AirShare * 100f:0}% "
                        + $"lift {_last.Lift:0.00} boost {_last.Boost:0} lowest up.y {_lowestUp:0.00}");
            }
            return _last;
        }
    }
}
