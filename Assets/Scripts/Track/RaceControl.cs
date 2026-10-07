using System;
using System.Collections.Generic;

namespace CarRace.Track
{
    /// <summary>
    /// Laps, positions and lap times for a field of cars. Pure bookkeeping: it is told
    /// where every car is and never asks, so the same class serves the headless harness
    /// and, later, a Unity scene where the bodies belong to the engine.
    /// </summary>
    public sealed class RaceControl
    {
        public sealed class Entry
        {
            public string Name;
            public int Grid;               // 1 is pole
            public int Position;           // 1 is leading, live
            public int LapsComplete;       // 0 until the line is crossed for the first time
            public float ProgressM;
            public float BestLapS = float.MaxValue;
            public float LastLapS;
            public float FinishedAtS = -1f;
            public int Contacts;
            public int PitStops;

            /// <summary>Seconds of penalty, added to the race time at the flag.</summary>
            public float PenaltyS;
            public int Warnings;
            public int Penalties;
            public bool Disqualified;

            /// <summary>No offence yet on the lap being driven; only a valid lap can be a best lap.</summary>
            public bool LapValid = true;

            /// <summary>The lap just completed was invalid: by the line, or by an excursion that
            /// began on it and was judged on the next.</summary>
            public bool LastLapValid = true;

            public bool Finished => FinishedAtS >= 0f;

            /// <summary>The time the result is ranked on: the race time plus any penalties.</summary>
            public float ResultS => FinishedAtS + PenaltyS;
            internal float LapStartedAtS;
            internal int LastSeenLaps = int.MinValue;
            // The best lap before the last one counted, to take back if the last turns out
            // invalid; and the lap count when the car last left the track.
            internal float BestBeforeLastS = float.MaxValue;
            internal int OffOnLaps = int.MinValue;
        }

        public readonly Entry[] Entries;
        public readonly int RaceLaps;

        /// <summary>The gaps in seconds between cars, recorded by Update.</summary>
        public readonly GapTimer Gaps;

        public RaceControl(string[] names, int raceLaps)
        {
            RaceLaps = raceLaps;
            Entries = new Entry[names.Length];
            Gaps = new GapTimer(names.Length);
            for (int i = 0; i < names.Length; i++)
                Entries[i] = new Entry { Name = names[i], Grid = i + 1, Position = i + 1 };
        }

        /// <summary>
        /// Records where one car is. <paramref name="laps"/> counts crossings of the start
        /// line and begins at -1 for a car gridded behind it, so the first crossing starts
        /// its first lap rather than completing one.
        /// </summary>
        public void Update(int car, float time, int laps, float progressM)
        {
            Entry entry = Entries[car];
            entry.ProgressM = progressM;
            if (!entry.Finished) Gaps.Record(car, time, progressM);   // a finished car's gaps stay as at the line

            if (entry.LastSeenLaps == int.MinValue) entry.LastSeenLaps = laps;
            if (laps <= entry.LastSeenLaps) return;

            // Crossed the line. From -1 to 0 is the start of lap one, not the end of it.
            if (entry.LastSeenLaps >= 0)
            {
                entry.LastLapS = time - entry.LapStartedAtS;
                entry.BestBeforeLastS = entry.BestLapS;
                entry.LastLapValid = entry.LapValid;
                if (entry.LapValid && entry.LastLapS < entry.BestLapS) entry.BestLapS = entry.LastLapS;
                entry.LapsComplete = laps;
                if (laps >= RaceLaps && !entry.Finished) entry.FinishedAtS = time;
            }

            entry.LapStartedAtS = time;
            entry.LastSeenLaps = laps;
            entry.LapValid = true;
        }

        // ---- penalties ------------------------------------------------------

        public const float PenaltySeconds = 5f;
        /// <summary>Track limits offences that are only warned; the next and every one after it
        /// is a penalty.</summary>
        public const int Warnings = 2;
        /// <summary>The penalty that brings the black flag.</summary>
        public const int PenaltiesToDisqualify = 5;

        public enum Ruling { None, Warning, Penalty, Disqualified, GiveBack }

        /// <summary>What a ruling is for.</summary>
        public enum Cause { TrackLimits, Cut, PlaceKept, YellowFlag, SafetyCar, Recovery, PitSpeeding, PassedSafetyCar }

        public sealed class Event
        {
            public float TimeS;
            public int Car;
            public Cause Cause;
            public Ruling Ruling;
            /// <summary>Seconds added by this ruling, if any.</summary>
            public float Seconds;
            /// <summary>For a place to give back, or one kept: the car passed. Otherwise -1.</summary>
            public int Other = -1;
        }

        /// <summary>Seconds to give back a place gained off the track, and the cost of keeping it.</summary>
        public const float GiveBackSeconds = 10f;
        public const float KeptPlaceSeconds = 10f;

        /// <summary>A place gained off the track, owed back to <see cref="Passed"/> by <see cref="DeadlineS"/>.</summary>
        public sealed class Owed
        {
            public int Car, Passed;
            public float DeadlineS;
        }

        /// <summary>Places gained off the track not yet given back, oldest first.</summary>
        public readonly List<Owed> Owing = new List<Owed>();

        float[] _progressWhenOff;

        /// <summary>Every ruling so far, oldest first.</summary>
        public readonly List<Event> Events = new List<Event>();

        /// <summary>
        /// Rules on a judged excursion. A cut, or a recovery (R) off the track, costs
        /// PenaltySeconds at once; off over the inside of a corner is a warning, under the black
        /// and white flag, Warnings times, and a penalty every time after that. Running wide, off
        /// over the outside, costs nothing and leaves the lap valid, but any place gained off the
        /// track must still be given back. Any of them makes the
        /// lap invalid: the lap the car left the track on, which is the one just completed if it
        /// came back after crossing the line. The PenaltiesToDisqualify-th penalty is the black
        /// flag. Incidents, excursions on a straight, and anything after the flag or a
        /// disqualification cost nothing.
        /// </summary>
        public Event Judge(int car, TrackLimits.Kind offence, float time)
        {
            Entry entry = Entries[car];
            if (offence == TrackLimits.Kind.Wide && !entry.Finished && !entry.Disqualified)
            {
                OwePlaces(car, time);
                entry.OffOnLaps = int.MinValue;
                return null;
            }
            if (offence != TrackLimits.Kind.Cut && offence != TrackLimits.Kind.TrackLimits
                && offence != TrackLimits.Kind.Recovery) return null;
            if (entry.Finished || entry.Disqualified) return null;
            OwePlaces(car, time);

            if (entry.OffOnLaps != int.MinValue && entry.OffOnLaps < entry.LastSeenLaps && entry.LastSeenLaps > 0)
            {
                // Left the track before the line and came back after it: the offence is the last lap's.
                if (entry.LastLapValid) entry.BestLapS = entry.BestBeforeLastS;
                entry.LastLapValid = false;
            }
            else entry.LapValid = false;
            entry.OffOnLaps = int.MinValue;
            Ruling ruling;
            if (offence == TrackLimits.Kind.TrackLimits && entry.Warnings < Warnings)
            {
                entry.Warnings++;
                ruling = Ruling.Warning;
            }
            else
            {
                if (offence == TrackLimits.Kind.TrackLimits) entry.Warnings++;
                entry.Penalties++;
                entry.PenaltyS += PenaltySeconds;
                ruling = Ruling.Penalty;
                if (entry.Penalties >= PenaltiesToDisqualify)
                {
                    entry.Disqualified = true;
                    ruling = Ruling.Disqualified;
                }
            }

            var ruled = new Event { TimeS = time, Car = car, Ruling = ruling,
                                    Cause = offence == TrackLimits.Kind.Cut ? Cause.Cut
                                          : offence == TrackLimits.Kind.Recovery ? Cause.Recovery : Cause.TrackLimits,
                                    Seconds = ruling == Ruling.Warning ? 0f : PenaltySeconds };
            Events.Add(ruled);
            return ruled;
        }

        // ---- places gained off the track ---------------------------------------

        /// <summary>
        /// The car has just left the track: remembers where everyone was, so that when the
        /// excursion is judged an offence, every car that was ahead then and is behind now is a
        /// place gained off the track. Call it from the step the judge first says Off.
        /// </summary>
        public void LeftTrack(int car)
        {
            Entries[car].OffOnLaps = Entries[car].LastSeenLaps;
            _progressWhenOff ??= new float[Entries.Length * Entries.Length];
            for (int other = 0; other < Entries.Length; other++)
                _progressWhenOff[car * Entries.Length + other] = Entries[other].ProgressM;
        }

        /// <summary>
        /// Each car passed off the track, ahead of <paramref name="car"/> when it left and behind
        /// it now, is owed its place back within GiveBackSeconds. A car that has stopped racing
        /// (finished, disqualified) is not owed anything: passing it gained nothing.
        /// </summary>
        void OwePlaces(int car, float time)
        {
            if (_progressWhenOff == null) return;
            int n = Entries.Length;
            float mineThen = _progressWhenOff[car * n + car], mineNow = Entries[car].ProgressM;
            for (int other = 0; other < n; other++)
            {
                if (other == car || Entries[other].Finished || Entries[other].Disqualified) continue;
                bool aheadThen = _progressWhenOff[car * n + other] > mineThen;
                bool behindNow = Entries[other].ProgressM < mineNow;
                if (!aheadThen || !behindNow || Owing.Exists(o => o.Car == car && o.Passed == other)) continue;
                Owing.Add(new Owed { Car = car, Passed = other, DeadlineS = time + GiveBackSeconds });
                Events.Add(new Event { TimeS = time, Car = car, Cause = Cause.PlaceKept,
                                       Ruling = Ruling.GiveBack, Other = other });
            }
        }

        /// <summary>
        /// Settles the places owed, once a step after Update: one given back (the passed car is
        /// ahead again) is cleared; one still kept at its deadline, or when the car that owes it
        /// takes the flag, costs KeptPlaceSeconds and counts as a penalty; one owed to a car that
        /// has stopped racing is dropped.
        /// </summary>
        public void Tick(float time)
        {
            for (int k = Owing.Count - 1; k >= 0; k--)
            {
                Owed owed = Owing[k];
                Entry offender = Entries[owed.Car], passed = Entries[owed.Passed];
                if (offender.Disqualified || passed.Finished && !offender.Finished || passed.Disqualified
                    || passed.ProgressM > offender.ProgressM && !offender.Finished)
                {
                    Owing.RemoveAt(k);
                    continue;
                }
                if (time < owed.DeadlineS && !offender.Finished) continue;

                Owing.RemoveAt(k);
                Penalise(owed.Car, Cause.PlaceKept, KeptPlaceSeconds, owed.Passed, time);
            }
        }

        /// <summary>
        /// A pass under a yellow flag: <paramref name="car"/> left a yellow zone ahead of
        /// <paramref name="passed"/>, which was ahead of it when it went in. PenaltySeconds.
        /// </summary>
        public Event YellowPass(int car, int passed, float time)
        {
            Entry entry = Entries[car];
            if (entry.Finished || entry.Disqualified) return null;
            return Penalise(car, Cause.YellowFlag, PenaltySeconds, passed, time);
        }

        /// <summary>Over the pit lane limit, by more than a margin for the autopilot's own overshoot:
        /// PitSpeedingKph against the 60 km/h limit.</summary>
        public const float PitSpeedingKph = 65f;

        /// <summary>Over PitSpeedingKph between the pit entry and exit lines: PenaltySeconds, once a stop
        /// (the caller sees to that).</summary>
        public Event PitSpeeding(int car, float time)
        {
            Entry entry = Entries[car];
            if (entry.Finished || entry.Disqualified) return null;
            return Penalise(car, Cause.PitSpeeding, PenaltySeconds, -1, time);
        }

        /// <summary>A pass under the safety car, judged at the green: PenaltySeconds.</summary>
        public Event SafetyCarPass(int car, int passed, float time)
        {
            Entry entry = Entries[car];
            if (entry.Disqualified) return null;
            return Penalise(car, Cause.SafetyCar, PenaltySeconds, passed, time);
        }

        /// <summary>Passing the safety car itself, and not dropping back behind it: worse than
        /// passing another car, as it is in real racing.</summary>
        public const float PassedSafetyCarSeconds = 10f;

        /// <summary>Ahead of the safety car and not dropped back in time: PassedSafetyCarSeconds.</summary>
        public Event PassedSafetyCar(int car, float time)
        {
            Entry entry = Entries[car];
            if (entry.Finished || entry.Disqualified) return null;
            return Penalise(car, Cause.PassedSafetyCar, PassedSafetyCarSeconds, -1, time);
        }

        /// <summary>A penalty of <paramref name="seconds"/>, the black flag if it is the
        /// PenaltiesToDisqualify-th.</summary>
        Event Penalise(int car, Cause cause, float seconds, int other, float time)
        {
            Entry entry = Entries[car];
            entry.Penalties++;
            entry.PenaltyS += seconds;
            Ruling ruling = Ruling.Penalty;
            if (entry.Penalties >= PenaltiesToDisqualify)
            {
                entry.Disqualified = true;
                ruling = Ruling.Disqualified;
            }
            var ruled = new Event { TimeS = time, Car = car, Cause = cause, Ruling = ruling, Seconds = seconds, Other = other };
            Events.Add(ruled);
            return ruled;
        }

        /// <summary>
        /// Orders the field: everyone who has finished, by race time plus penalties, then
        /// everyone still running, by how far they have gone, then anyone disqualified. On the
        /// road penalties change nothing; they count at the flag, as FIA time penalties do.
        /// </summary>
        public void Rank()
        {
            var order = (Entry[])Entries.Clone();
            Array.Sort(order, (a, b) =>
            {
                if (a.Disqualified != b.Disqualified) return a.Disqualified ? 1 : -1;
                if (a.Finished != b.Finished) return a.Finished ? -1 : 1;
                if (a.Finished && b.Finished)
                {
                    int byResult = a.ResultS.CompareTo(b.ResultS);
                    return byResult != 0 ? byResult : a.FinishedAtS.CompareTo(b.FinishedAtS);
                }
                return b.ProgressM.CompareTo(a.ProgressM);
            });

            for (int i = 0; i < order.Length; i++) order[i].Position = i + 1;
        }

        public bool Everyone(Func<Entry, bool> test)
        {
            foreach (Entry entry in Entries)
                if (!test(entry)) return false;
            return true;
        }

        public Entry[] Classification()
        {
            Rank();
            var order = (Entry[])Entries.Clone();
            Array.Sort(order, (a, b) => a.Position.CompareTo(b.Position));
            return order;
        }
    }
}
