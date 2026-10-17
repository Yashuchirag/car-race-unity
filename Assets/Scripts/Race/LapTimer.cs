using CarRace.Track;
using UnityEngine;

namespace CarRace.UnityGame
{
    /// <summary>
    /// Times laps on a built circuit: current, last and best lap, three sectors against your
    /// best sectors, a lap count, and the headless reference driver's time to aim at.
    ///
    /// A lap counts only when the car has passed the two sector gates, a third and two thirds
    /// of the way round, in order, and then crossed the line. Reversing over the line or
    /// cutting across can therefore never complete one. The clock starts when the car first
    /// moves off the grid, so lap one includes the standing start, as it does in a race. A
    /// respawn, which shows up as the car jumping more than 25 m in one physics step, abandons
    /// the lap in progress. The best lap is kept per circuit between sessions.
    ///
    /// Also shows WRONG WAY across the screen when the car has pointed back along the lap
    /// for WrongWaySeconds, so that after a spin it is clear which way to turn.
    /// </summary>
    public sealed class LapTimer : MonoBehaviour
    {
        [SerializeField] Rigidbody car;
        [SerializeField] TrackPath track;

        float _clock, _lapStart;
        bool _running;
        int _index, _nextGate, _laps;
        Vector3 _lastPosition;
        readonly float[] _splits = new float[3];
        readonly float[] _bestSectors = { float.MaxValue, float.MaxValue, float.MaxValue };
        float _lastLap = -1f, _bestLap = -1f;
        GUIStyle _warningStyle;
        float _wrongWayFor;

        // For the live delta: the lap time at each centreline sample on this lap, and on the
        // best lap of this session. Overwritten on every pass, so the grid, which lap one
        // drives through at its start and its end, holds the end.
        float[] _trace, _bestTrace;
        float _bestTraceLap = float.MaxValue;
        readonly float[] _sectorDoneAt = { -10f, -10f, -10f };

        // The lap just finished, by sector, with each one's colour and gap to the best as they
        // were at the line: shown in full for LastLapHoldSeconds, then dimmed until the new
        // lap's sector replaces it, as broadcast timing does. Without it the third sector was
        // never seen, the new lap clearing the blocks the moment it was set.
        readonly float[] _lastSplits = new float[3], _lastGaps = new float[3];
        readonly Color[] _lastColours = new Color[3];
        bool _haveLastSectors;
        float _lapEndedAt = -100f;
        const float LastLapHoldSeconds = 5f;
        float _bannerUntil = -1f;
        string _banner = "";

        // Track limits: a lap during which the car committed an offence is invalid, shown so and
        // never a best lap, a best sector or the trace the delta is measured against. An
        // excursion is judged when the car is back on the road, so a lap that ends with the car
        // off the track waits (_held) until it is: the offence belongs to that lap, not the next.
        TrackLimitsMonitor _limits;
        int _offencesAtLapStart;
        bool _lastLapInvalid;
        bool LapInvalid => Offences != _offencesAtLapStart;
        int Offences => (_limits != null ? _limits.Offences : 0) + _corridorOffences;

        // An authored 3D layout's corridor (PLAN_IMAGINARY_CIRCUIT.md): more than CorridorM from the
        // road's centre line seen from above, as flying across a bend takes a car, is an offence and
        // the lap does not count. Climbing to the flight ceiling over the road is not.
        const float CorridorM = 20f;
        int _corridorOffences;
        bool _outsideCorridor;
        bool OffTrack => _limits != null && _limits.Judge.Off;
        (float lap, float[] splits, float[] trace, int offencesAtStart)? _held;

        const float WrongWaySeconds = 0.75f;

        string BestKey => $"CarRace.BestLap.{track.trackName}";

        /// <summary>Whether a quicker lap is kept as the best between sessions. Off while an
        /// imaginary track's autopilot drives, whose laps are not the player's.</summary>
        public bool RecordsBest { get; set; } = true;

        void Start()
        {
            if (car == null || track == null || track.centre.Length < 3) { enabled = false; return; }
            _bestLap = PlayerPrefs.GetFloat(BestKey, -1f);
            _lastPosition = car.position;
            _trace = new float[track.centre.Length];
            System.Array.Fill(_trace, float.NaN);
        }

        // Profiler marker, for the development build's benchmark.
        static readonly Unity.Profiling.ProfilerMarker StepMarker = new Unity.Profiling.ProfilerMarker("CR.LapTimer");

        void FixedUpdate()
        {
            using var marker = StepMarker.Auto();
            _clock += Time.fixedDeltaTime;
            if (_limits == null) _limits = car.GetComponent<TrackLimitsMonitor>();
            Vector3 position = car.position;
            int n = track.centre.Length;

            if ((position - _lastPosition).sqrMagnitude > 25f * 25f)
            {
                _index = track.Nearest(position, 0, back: 0, ahead: n - 1);
                _running = false;
                _nextGate = 0;
                System.Array.Fill(_trace, float.NaN);
            }
            _lastPosition = position;
            _index = track.Nearest(position, _index);
            if (track.Is3D)
            {
                Vector3 across = position - track.centre[_index];
                across.y = 0f;
                bool outside = across.sqrMagnitude > CorridorM * CorridorM;
                if (outside && !_outsideCorridor) _corridorOffences++;
                _outsideCorridor = outside;
            }

            // A lap that ended off the track, decided once the excursion has been judged; an
            // offence then is that lap's, so the lap now being driven starts clean of it.
            if (_held.HasValue && !OffTrack)
            {
                var held = _held.Value;
                _held = null;
                CompleteLap(held.lap, held.splits, held.trace, Offences != held.offencesAtStart);
                _offencesAtLapStart = Offences;
            }

            Vector3 along = track.centre[(_index + 1) % n] - track.centre[(_index - 1 + n) % n];
            Vector3 facing = car.transform.forward;
            // Seen from above on the ground; on an authored 3D layout in 3D, since up the Curl or
            // round a loop the road seen from above points nowhere useful.
            if (!track.Is3D)
            {
                along.y = 0f;
                facing.y = 0f;
            }
            bool backwards = Vector3.Dot(along.normalized, facing.normalized) < -0.2f;
            _wrongWayFor = backwards ? _wrongWayFor + Time.fixedDeltaTime : 0f;

            if (!_running)
            {
                if (car.linearVelocity.magnitude < 1f) return;
                _running = true;
                _lapStart = _clock;
                _nextGate = 0;
                _offencesAtLapStart = Offences;
            }

            float lap = _clock - _lapStart;
            if (_nextGate == 0 && _index >= n / 3 && _index < 2 * n / 3)
            {
                _splits[0] = lap;
                _nextGate = 1;
                _sectorDoneAt[0] = _clock;
            }
            else if (_nextGate == 1 && _index >= 2 * n / 3)
            {
                _splits[1] = lap - _splits[0];
                _nextGate = 2;
                _sectorDoneAt[1] = _clock;
            }
            else if (_nextGate == 2 && _index < n / 3)
            {
                _splits[2] = lap - _splits[0] - _splits[1];
                _sectorDoneAt[2] = _clock;
                for (int sct = 0; sct < 3; sct++)
                {
                    _lastSplits[sct] = _splits[sct];
                    _lastColours[sct] = SectorColour(sct);
                    _lastGaps[sct] = _bestSectors[sct] == float.MaxValue ? float.NaN : _splits[sct] - _bestSectors[sct];
                }
                _haveLastSectors = true;
                _lapEndedAt = _clock;
                if (OffTrack) _held = (lap, (float[])_splits.Clone(), (float[])_trace.Clone(), _offencesAtLapStart);
                else CompleteLap(lap, _splits, _trace, LapInvalid);
                System.Array.Fill(_trace, float.NaN);
                _lapStart = _clock;
                _nextGate = 0;
                _offencesAtLapStart = Offences;
            }

            // After the gates, so the step that ends a lap records the new lap's 0.
            _trace[_index] = _clock - _lapStart;
        }

        /// <summary>A lap's result: the last lap, and the best lap, sectors and delta trace if it
        /// is valid and quicker.</summary>
        void CompleteLap(float lap, float[] splits, float[] trace, bool invalid)
        {
            if (!invalid && lap < _bestTraceLap)
            {
                // Measured from the line. Lap one starts on the grid behind it, so its
                // trace reads the seconds to the line everywhere; without this, the lap
                // after it would show that much gained all the way round.
                float atLine = float.IsNaN(trace[0]) ? 0f : trace[0];
                _bestTrace = new float[trace.Length];
                for (int i = 0; i < trace.Length; i++) _bestTrace[i] = trace[i] - atLine;
                _bestTraceLap = lap;
            }
            if (!invalid)
                for (int s = 0; s < 3; s++) _bestSectors[s] = Mathf.Min(_bestSectors[s], splits[s]);
            _lastLap = lap;
            _lastLapInvalid = invalid;
            _laps++;
            Debug.Log($"LAP {_laps} t {Time.timeSinceLevelLoad:0.00} {Format(lap)} {(invalid ? "INVALID" : "valid")}, {Offences} offences so far");
            if (RecordsBest && !invalid && (_bestLap < 0f || lap < _bestLap))
            {
                _banner = $"NEW BEST LAP   {Format(lap)}";
                _bannerUntil = _clock + BannerSeconds;
                _bestLap = lap;
                PlayerPrefs.SetFloat(BestKey, lap);
                PlayerPrefs.Save();
            }
        }

        // The timing panel, in the manner of broadcast graphics: purple a new best sector or
        // lap, yellow slower than the best, green when there is no best to compare with yet.
        static readonly Color Panel = new Color(0.05f, 0.06f, 0.1f, 0.88f);
        static readonly Color Accent = new Color(0.9f, 0.12f, 0.1f);
        static readonly Color AccentLight = new Color(1f, 0.55f, 0.1f);
        static readonly Color Muted = new Color(0.62f, 0.64f, 0.72f);
        static readonly Color Block = new Color(0.12f, 0.13f, 0.18f, 0.95f);
        static readonly Color Pending = new Color(0.28f, 0.29f, 0.35f);
        static readonly Color Purple = new Color(0.66f, 0.32f, 1f);
        static readonly Color Green = new Color(0.2f, 0.8f, 0.35f);
        static readonly Color Yellow = new Color(1f, 0.78f, 0.1f);
        static readonly Color Ahead = new Color(0.25f, 0.9f, 0.4f);
        static readonly Color Behind = new Color(1f, 0.3f, 0.25f);
        const float BannerSeconds = 3f;
        const float PulseSeconds = 0.8f;

        GUIStyle _headerStyle, _badgeStyle, _bigStyle, _deltaStyle, _labelStyle, _valueStyle,
                 _sectorLabel, _sectorTime, _sectorDelta, _bannerStyle, _gapHead, _gapPos, _gapName, _gapTime;

        void OnGUI()
        {
            // Display only: draw on the repaint and skip the layout and input events Unity
            // also sends, which cost as much and draw nothing.
            if (Event.current.type != EventType.Repaint) return;
            if (!enabled || Hud.Hidden) return;
            Styles();

            float width = Hud.Px(360f), pad = Hud.Px(16f);
            float x = Screen.width - width - Hud.Px(12f), y = Hud.Px(12f);
            bool reference = track.referenceLapSeconds > 0f;
            if (_director == null) _director = FindAnyObjectByType<RaceDirector>();
            RaceControl control = _director != null ? _director.Control : null;
            int field = control != null && control.Entries.Length > 1 ? control.Entries.Length : 0;
            float height = Hud.Px(reference ? 318f : 294f) + (field > 0 ? Hud.Px(GapsHeadM + 4f) + field * Hud.Px(GapRowM) - Hud.Px(12f) : 0f);
            int n = track.centre.Length;
            float current = _running ? _clock - _lapStart : 0f;

            Hud.Rounded(new Rect(x, y, width, height), Panel);

            // Header band: rounded on top, square below, a lighter stripe under it.
            float header = Hud.Px(34f);
            Hud.Rounded(new Rect(x, y, width, header), Accent);
            Hud.Fill(new Rect(x, y + header * 0.5f, width, header * 0.5f), Accent);
            Hud.Fill(new Rect(x, y + header, width, Hud.Px(3f)), AccentLight);
            GUI.Label(new Rect(x + pad, y, width - 2f * pad, header), track.trackName.ToUpperInvariant(), _headerStyle);
            string lapText = $"LAP {_laps + 1}";
            float badgeWidth = Hud.Px(64f);
            var badge = new Rect(x + width - pad - badgeWidth, y + Hud.Px(6f), badgeWidth, header - Hud.Px(12f));
            Hud.Rounded(badge, Color.white);
            GUI.Label(badge, lapText, _badgeStyle);

            // The lap being driven, large and shadowed, and the live gap to the best lap.
            float row = y + header + Hud.Px(10f);
            var timeRect = new Rect(x + pad, row, width - 2f * pad, Hud.Px(50f));
            _bigStyle.normal.textColor = new Color(0f, 0f, 0f, 0.6f);
            GUI.Label(new Rect(timeRect.x + Hud.Px(2f), timeRect.y + Hud.Px(2f), timeRect.width, timeRect.height), Format(current), _bigStyle);
            bool invalid = _running && LapInvalid;
            _bigStyle.normal.textColor = invalid ? Muted : Color.white;
            GUI.Label(timeRect, Format(current), _bigStyle);

            if (invalid)
            {
                _deltaStyle.normal.textColor = Behind;
                GUI.Label(timeRect, "INVALID", _deltaStyle);
            }
            else if (_running && _bestTrace != null && !float.IsNaN(_bestTrace[_index]))
            {
                float delta = current - _bestTrace[_index];
                _deltaStyle.normal.textColor = delta <= 0f ? Ahead : Behind;
                GUI.Label(timeRect, (delta <= 0f ? "\u25BC " : "\u25B2 ") + delta.ToString("+0.000;-0.000"), _deltaStyle);
            }
            row += Hud.Px(56f);

            // Lap progress, a segment per sector, each in its sector's colour once done.
            float barHeight = Hud.Px(6f), gap = Hud.Px(4f);
            float segment = (width - 2f * pad - 2f * gap) / 3f;
            float progress = !_running || (_nextGate == 0 && _index >= 2 * n / 3) ? 0f : (float)_index / n;
            for (int sct = 0; sct < 3; sct++)
            {
                var bar = new Rect(x + pad + sct * (segment + gap), row, segment, barHeight);
                Hud.Fill(bar, Pending);
                float filled = Mathf.Clamp01(progress * 3f - sct);
                if (filled > 0f) Hud.Fill(new Rect(bar.x, bar.y, bar.width * filled, bar.height), sct < _nextGate ? SectorColour(sct) : Color.white);
            }
            row += barHeight + Hud.Px(10f);

            Row(x, pad, width, ref row, "LAST", _lastLap < 0f ? "-" : _lastLapInvalid ? $"INVALID  {Format(_lastLap)}" : Format(_lastLap),
                _lastLapInvalid ? Behind : _lastLap > 0f && _lastLap <= _bestLap ? Purple : Color.white);
            Row(x, pad, width, ref row, "BEST", _bestLap < 0f ? "-" : Format(_bestLap), _bestLap < 0f ? Color.white : Purple);
            if (reference) Row(x, pad, width, ref row, "AI REF", Format(track.referenceLapSeconds), Muted);

            // Sector blocks: filled in their colour once done, with a short pulse as they finish.
            row += Hud.Px(10f);
            float blockWidth = (width - 2f * pad - 2f * gap) / 3f, blockHeight = Hud.Px(64f);
            for (int sct = 0; sct < 3; sct++)
            {
                var block = new Rect(x + pad + sct * (blockWidth + gap), row, blockWidth, blockHeight);
                bool done = sct < _nextGate;
                // Not yet driven on this lap: the last lap's, in full just after the line, then dimmed.
                bool last = !done && _haveLastSectors;
                bool fresh = last && _clock - _lapEndedAt < LastLapHoldSeconds;
                float split = done ? _splits[sct] : _lastSplits[sct];
                float gapToBest = done ? (_bestSectors[sct] != float.MaxValue ? _splits[sct] - _bestSectors[sct] : float.NaN) : _lastGaps[sct];
                Color colour = done ? SectorColour(sct) : last ? _lastColours[sct] : Block;
                bool lit = done || fresh;
                float pulse = done || fresh && sct == 2 ? Mathf.Clamp01(1f - (_clock - _sectorDoneAt[sct]) / PulseSeconds) : 0f;
                if (pulse > 0f)
                {
                    float grow = Hud.Px(4f) * pulse;
                    Hud.Rounded(new Rect(block.x - grow, block.y - grow, block.width + 2f * grow, block.height + 2f * grow),
                            new Color(1f, 1f, 1f, 0.7f * pulse));
                }
                Hud.Rounded(block, Block);
                if (lit) Hud.Rounded(block, new Color(colour.r, colour.g, colour.b, 0.9f));
                else if (last) Hud.Rounded(block, new Color(colour.r, colour.g, colour.b, 0.22f));
                Color text = lit && colour == Yellow ? new Color(0.1f, 0.08f, 0.02f) : lit ? Color.white : Muted;
                _sectorLabel.normal.textColor = lit ? text : Muted;
                _sectorTime.normal.textColor = text;
                _sectorDelta.normal.textColor = text;
                GUI.Label(new Rect(block.x, block.y + Hud.Px(4f), block.width, Hud.Px(16f)),
                          last && !fresh ? $"S{sct + 1}  LAST LAP" : $"SECTOR {sct + 1}", _sectorLabel);
                GUI.Label(new Rect(block.x, block.y + Hud.Px(20f), block.width, Hud.Px(24f)),
                          done || last ? split.ToString("0.000") : "-", _sectorTime);
                if ((done || last) && !float.IsNaN(gapToBest))
                    GUI.Label(new Rect(block.x, block.y + Hud.Px(43f), block.width, Hud.Px(16f)),
                              gapToBest.ToString("+0.000;-0.000"), _sectorDelta);
            }

            if (field > 0) Gaps(control, x, pad, width, row + blockHeight + Hud.Px(12f));

            // A new best lap: a purple banner under the position box, flashing for a few seconds.
            if (_clock < _bannerUntil)
            {
                float left = _bannerUntil - _clock;
                float alpha = Mathf.Clamp01(left / 0.5f) * (0.75f + 0.25f * Mathf.Sin(_clock * 12f));
                float bannerWidth = Hud.Px(420f), bannerHeight = Hud.Px(52f);
                var banner = new Rect((Screen.width - bannerWidth) * 0.5f, Hud.Px(84f), bannerWidth, bannerHeight);
                Hud.Rounded(banner, new Color(Purple.r, Purple.g, Purple.b, 0.92f * alpha));
                _bannerStyle.normal.textColor = new Color(1f, 1f, 1f, alpha);
                GUI.Label(banner, _banner, _bannerStyle);
            }

            if (_wrongWayFor >= WrongWaySeconds)
            {
                _warningStyle ??= new GUIStyle(GUI.skin.label)
                {
                    fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter,
                    normal = { textColor = new Color(1f, 0.15f, 0.1f) }
                };
                _warningStyle.fontSize = Hud.Font(56);
                GUI.Label(new Rect(0f, Screen.height * 0.25f, Screen.width, Hud.Px(80f)), "WRONG WAY", _warningStyle);
            }
        }

        // The field in race order with each car's gap to you in seconds: minus for a car ahead,
        // plus for one behind, in laps for a car a lap or more away.
        RaceDirector _director;
        RaceControl.Entry[] _order;
        const float GapsHeadM = 20f, GapRowM = 20f;
        static readonly Color YouRow = new Color(0.9f, 0.12f, 0.1f, 0.35f);

        void Gaps(RaceControl control, float x, float pad, float width, float y)
        {
            Hud.Fill(new Rect(x + pad, y - Hud.Px(4f), width - 2f * pad, Hud.Px(1f)), Pending);
            _gapHead.normal.textColor = Muted;
            _gapHead.alignment = TextAnchor.MiddleLeft;
            GUI.Label(new Rect(x + pad, y, width - 2f * pad, Hud.Px(GapsHeadM)), "RUNNING ORDER", _gapHead);
            _gapHead.alignment = TextAnchor.MiddleRight;
            GUI.Label(new Rect(x + pad, y, width - 2f * pad, Hud.Px(GapsHeadM)), "GAP TO YOU", _gapHead);
            y += Hud.Px(GapsHeadM + 4f);

            if (_order == null || _order.Length != control.Entries.Length) _order = new RaceControl.Entry[control.Entries.Length];
            System.Array.Copy(control.Entries, _order, _order.Length);
            System.Array.Sort(_order, (a, b) => a.Position.CompareTo(b.Position));
            int me = _director.PlayerEntryIndex;
            RaceControl.Entry mine = control.Entries[me];
            float lap = _director.LapLengthM;
            float rowHeight = Hud.Px(GapRowM);

            foreach (RaceControl.Entry e in _order)
            {
                int index = System.Array.IndexOf(control.Entries, e);
                bool you = index == me;
                if (you) Hud.Rounded(new Rect(x + pad - Hud.Px(4f), y, width - 2f * pad + Hud.Px(8f), rowHeight), YouRow);

                string gap;
                Color colour = Color.white;
                if (e.Disqualified) { gap = "DSQ"; colour = Behind; }
                else if (_director.HasLeft(index)) { gap = "OUT"; colour = Muted; }
                else if (you) gap = mine.Finished ? "FINISHED" : "";
                else
                {
                    float apart = e.ProgressM - mine.ProgressM;
                    int laps = lap > 0f ? (int)(Mathf.Abs(apart) / lap) : 0;
                    float seconds = control.Gaps.GapS(index, me);
                    if (laps > 0 && !(e.Finished && mine.Finished)) gap = (apart > 0f ? "-" : "+") + (laps == 1 ? "1 LAP" : $"{laps} LAPS");
                    else if (e.Finished && mine.Finished) gap = (e.ResultS - mine.ResultS).ToString("+0.000;-0.000");
                    else if (float.IsNaN(seconds)) gap = "-";
                    else gap = seconds.ToString("+0.000;-0.000");
                    colour = apart > 0f ? Color.white : Muted;   // ahead of you bright, behind dimmed
                }

                _gapPos.normal.textColor = you ? Color.white : Muted;
                GUI.Label(new Rect(x + pad, y, Hud.Px(22f), rowHeight), e.Position.ToString(), _gapPos);
                string name = e.Name.Length > 14 ? e.Name.Substring(0, 14) : e.Name;
                _gapName.normal.textColor = Color.white;
                GUI.Label(new Rect(x + pad + Hud.Px(34f), y, width * 0.55f, rowHeight), name + (e.PitStops > 0 ? $"  <color=#9aa0b4>{e.PitStops}P</color>" : ""), _gapName);
                _gapTime.normal.textColor = colour;
                GUI.Label(new Rect(x + pad, y, width - 2f * pad, rowHeight), gap, _gapTime);
                y += rowHeight;
            }
        }

        Color SectorColour(int sector)
        {
            float best = _bestSectors[sector];
            return best == float.MaxValue ? Green : _splits[sector] <= best ? Purple : Yellow;
        }

        void Row(float x, float pad, float width, ref float y, string label, string value, Color colour)
        {
            float height = Hud.Px(25f);
            GUI.Label(new Rect(x + pad, y, width - 2f * pad, height), label, _labelStyle);
            _valueStyle.normal.textColor = colour;
            GUI.Label(new Rect(x + pad, y, width - 2f * pad, height), value, _valueStyle);
            y += height;
        }

        void Styles()
        {
            _headerStyle ??= new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.BoldAndItalic, alignment = TextAnchor.MiddleLeft, normal = { textColor = Color.white } };
            _badgeStyle ??= new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, normal = { textColor = new Color(0.1f, 0.1f, 0.14f) } };
            _bigStyle ??= new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleLeft };
            _deltaStyle ??= new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleRight };
            _labelStyle ??= new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleLeft, normal = { textColor = Muted } };
            _valueStyle ??= new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleRight };
            _sectorLabel ??= new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
            _sectorTime ??= new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
            _sectorDelta ??= new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter };
            _bannerStyle ??= new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.BoldAndItalic, alignment = TextAnchor.MiddleCenter };
            _gapHead ??= new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold };
            _gapPos ??= new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleRight };
            _gapName ??= new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleLeft, richText = true };
            _gapTime ??= new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleRight };
            _gapHead.fontSize = Hud.Font(11);
            _gapPos.fontSize = Hud.Font(13);
            _gapName.fontSize = Hud.Font(13);
            _gapTime.fontSize = Hud.Font(14);
            _headerStyle.fontSize = Hud.Font(15);
            _badgeStyle.fontSize = Hud.Font(13);
            _bigStyle.fontSize = Hud.Font(44);
            _deltaStyle.fontSize = Hud.Font(20);
            _labelStyle.fontSize = Hud.Font(13);
            _valueStyle.fontSize = Hud.Font(18);
            _sectorLabel.fontSize = Hud.Font(10);
            _sectorTime.fontSize = Hud.Font(18);
            _sectorDelta.fontSize = Hud.Font(12);
            _bannerStyle.fontSize = Hud.Font(26);
        }


        static string Format(float seconds)
        {
            int minutes = (int)(seconds / 60f);
            return $"{minutes}:{seconds - minutes * 60f:00.000}";
        }
    }
}
