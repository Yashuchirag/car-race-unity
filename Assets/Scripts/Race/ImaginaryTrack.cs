using System;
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
    /// the road is a wall and where it is upside down; with -autopilotLaps N it quits after N.
    /// </summary>
    public sealed class ImaginaryTrack : MonoBehaviour
    {
        [SerializeField] TrackPath track;
        [SerializeField] CarController car;
        [Tooltip("Share of the layout's planned speed the autopilot holds. The harness's lap is at 0.85.")]
        [SerializeField] float autopilotPace = 0.85f;

        TrackData _road;
        PathDriver3D _driver;
        VehicleInputs _last;
        float _logClock;
        float _lowestUp = 1f;
        readonly List<(int index, string name)> _shots = new List<(int, string)>();
        string _shotFolder;
        int _laps = -1, _lapsWanted, _lastIndex;   // -1 until the car first crosses the line
        float _lapStart;

        // Start, not Awake: the car's model and its ground exist once its own Awake has run.
        void Start()
        {
            if (track == null || car == null || !track.Is3D) { enabled = false; return; }
            _road = track.ToTrackData();
            car.UseRoad(_road);
            CarAudio.Attach(car, player: true);

            if (Array.IndexOf(Environment.GetCommandLineArgs(), "-autopilot") < 0) return;
            _driver = new PathDriver3D(_road) { Pace = autopilotPace };
            _last = new VehicleInputs { Fan = 1f };
            car.Autopilot = Drive;
            var timer = car.GetComponent<LapTimer>();
            if (timer != null) timer.RecordsBest = false;
            _lastIndex = car.RoadIndex;
            _lapsWanted = int.TryParse(Flag("-autopilotLaps"), out int laps) ? laps : 0;
            _shotFolder = Flag("-shots");
            if (_shotFolder != null) PlanShots();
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
        /// tunnel, and in a tube where the road first stands on its side and where it is most
        /// upside down.</summary>
        void PlanShots()
        {
            int n = _road.Count;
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

        void Update()
        {
            if (_driver == null) return;
            int index = car.RoadIndex;
            int n = _road.Count;
            if (_laps == 0 && _shots.Count > 0 && index >= _shots[0].index && index < _shots[0].index + 25)
            {
                string path = System.IO.Path.Combine(_shotFolder, $"{_shots[0].index * _road.SampleSpacingM:0000}m-{_shots[0].name}.png");
                ScreenCapture.CaptureScreenshot(path);
                Debug.Log($"AUTOPILOT screenshot {path}");
                _shots.RemoveAt(0);
            }
            if (_lastIndex > n * 3 / 4 && index < n / 4)
            {
                float now = Time.timeSinceLevelLoad;
                if (_laps >= 0) Debug.Log($"AUTOPILOT lap {_laps + 1} {now - _lapStart:0.00} s, lowest up.y {_lowestUp:0.00}");
                _laps++;
                _lapStart = now;
                if (_lapsWanted > 0 && _laps >= _lapsWanted) Application.Quit();
            }
            _lastIndex = index;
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
