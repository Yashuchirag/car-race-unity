using System;
using System.Collections.Generic;

namespace CarRace.Track
{
    /// <summary>
    /// Live gaps in seconds between cars, as broadcast timing measures them: the time since the
    /// car ahead was where the car behind is now. Each car's race distance is recorded with the
    /// time it first reached every mark, MarkM apart, so the gap is exact wherever on the lap
    /// the two cars are, and a car that stops sees its gap grow as it should.
    ///
    /// Fed from whatever clock its caller keeps, the same one for every car: race time in a
    /// solo race or on a LAN host, real time on a LAN client as the host's standings arrive.
    /// </summary>
    public sealed class GapTimer
    {
        public const float MarkM = 10f;
        const float StartM = -2000f;   // the grid is behind the line, at negative distances

        readonly List<float>[] _at;    // per car, the time each mark was first reached; NaN unknown
        readonly float[] _lastM, _lastTime;
        readonly bool[] _seen;

        public GapTimer(int cars)
        {
            _at = new List<float>[cars];
            for (int i = 0; i < cars; i++) _at[i] = new List<float>();
            _lastM = new float[cars];
            _lastTime = new float[cars];
            _seen = new bool[cars];
        }

        public void Record(int car, float time, float progressM)
        {
            List<float> at = _at[car];
            int mark = (int)MathF.Floor((progressM - StartM) / MarkM);
            while (at.Count <= mark)
            {
                float m = StartM + at.Count * MarkM;
                // Marks passed since the last record, at the time between the two; marks behind
                // where the car was first seen are unknown.
                float t = !_seen[car] || m < _lastM[car] ? float.NaN
                        : progressM <= _lastM[car] ? time
                        : _lastTime[car] + (time - _lastTime[car]) * (m - _lastM[car]) / (progressM - _lastM[car]);
                at.Add(t);
            }
            _lastM[car] = progressM;
            _lastTime[car] = time;
            _seen[car] = true;
        }

        /// <summary>When a car first reached a race distance; NaN if it has not, or it is not known.</summary>
        public float TimeAt(int car, float progressM)
        {
            List<float> at = _at[car];
            float f = (progressM - StartM) / MarkM;
            int k = (int)MathF.Floor(f);
            if (k < 0 || k >= at.Count) return float.NaN;
            if (k + 1 < at.Count) return at[k] + (at[k + 1] - at[k]) * (f - k);
            // Past the last mark: between it and the latest record.
            float markM = StartM + k * MarkM;
            if (progressM > _lastM[car]) return float.NaN;
            return _lastM[car] <= markM ? _lastTime[car]
                 : at[k] + (_lastTime[car] - at[k]) * (progressM - markM) / (_lastM[car] - markM);
        }

        /// <summary>
        /// Seconds <paramref name="car"/> is behind <paramref name="other"/>, negative when it
        /// is ahead; NaN until both have been seen and their paths overlap.
        /// </summary>
        public float GapS(int car, int other)
        {
            if (!_seen[car] || !_seen[other]) return float.NaN;
            if (_lastM[car] <= _lastM[other]) return _lastTime[car] - TimeAt(other, _lastM[car]);
            return TimeAt(car, _lastM[other]) - _lastTime[other];
        }
    }
}
