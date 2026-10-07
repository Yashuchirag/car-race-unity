using System;
using UnityEngine;

namespace CarRace.UnityGame
{
    /// <summary>
    /// How a solo race is run, set in the lobby's PLAYERS panel and kept between sessions: the
    /// laps, the AI cars, how fast the tyres wear, and whether the safety car comes out. A LAN
    /// race takes its laps from the host's lobby instead. -laps N, -aiCars N and -tyreWear N on the
    /// command line override the saved choice for one session, for testing, and -safetyCarAt S brings the safety car
    /// out S seconds after GO. Under -benchmark it only comes out when forced, so benchmarks
    /// stay comparable.
    /// </summary>
    public static class RaceSettings
    {
        const string LapsKey = "CarRace.Race.Laps";
        const string WearKey = "CarRace.Race.TyreWear";
        const string SafetyCarKey = "CarRace.Race.SafetyCar";
        const string AiCarsKey = "CarRace.Race.AiCars";
        public const int MaxLaps = 20;
        /// <summary>The AI cars on offer: four at least, and the default; at most seven, so the field
        /// fits the pit lane's eight boxes, as a LAN race's does.</summary>
        public const int MinAiCars = 4, MaxAiCars = 7;

        /// <summary>
        /// The tyre wear on offer, as how many laps a set of rear tyres lasts at AI pace on any
        /// circuit: off, long (15), medium (8), short (4), shown as ~15 LAPS and so on. A rate (multiple of real wear) would make a long
        /// circuit harsher than a short one: x10 wore a set out in two laps of Ardennes even for
        /// the AI. Harder driving, sliding and wheelspin, wears faster than this.
        /// </summary>
        public static readonly int[] WearLaps = { 0, 15, 8, 4 };

        /// <summary>
        /// Laps a set of rear tyres lasts at x1, from each circuit's first lap of `--wear` (AI pace
        /// 0.85; 2026-10-06): the wear rate for a choice is this over the laps chosen.
        /// </summary>
        static readonly System.Collections.Generic.Dictionary<string, float> LapsAtX1 = new System.Collections.Generic.Dictionary<string, float>
        {
            ["Track Royal Park Speedway"] = 28.6f,    // monza, 3.5% a lap
            ["Track Ardennes Circuit"] = 21.7f,       // spa, 4.6%
            ["Track Desert Park Circuit"] = 26.3f,    // bahrain, 3.8%
            ["Track Ise Bay Circuit"] = 23.3f,        // suzuka, 4.3%
            ["Track Northants Aerodrome"] = 23.3f,    // silverstone, 4.3%
            ["Track Airfield Test Circuit"] = 52.6f,  // testcircuit, 1.9%
        };

        /// <summary>The wear rate (VehicleSim.TyreWearRate) for a choice on a circuit; 0 is off.</summary>
        public static float RateFor(int choice, string scene)
        {
            int laps = WearLaps[Mathf.Clamp(choice, 0, WearLaps.Length - 1)];
            if (laps <= 0) return 0f;
            return (LapsAtX1.TryGetValue(scene ?? "", out float life) ? life : 25f) / laps;
        }

        public static int Laps
        {
            get => Override("-laps", out float laps) ? Mathf.Clamp((int)laps, 1, MaxLaps)
                 : Mathf.Clamp(PlayerPrefs.GetInt(LapsKey, 3), 1, MaxLaps);
            set { PlayerPrefs.SetInt(LapsKey, Mathf.Clamp(value, 1, MaxLaps)); PlayerPrefs.Save(); }
        }

        public static int AiCars
        {
            get => Override("-aiCars", out float cars) ? Mathf.Clamp((int)cars, MinAiCars, MaxAiCars)
                 : Mathf.Clamp(PlayerPrefs.GetInt(AiCarsKey, MinAiCars), MinAiCars, MaxAiCars);
            set { PlayerPrefs.SetInt(AiCarsKey, Mathf.Clamp(value, MinAiCars, MaxAiCars)); PlayerPrefs.Save(); }
        }

        /// <summary>The AI cars a solo race fills its grid to, or 0 to keep the scene's own three:
        /// under -benchmark, unless -aiCars N asks, so benchmarks stay comparable.</summary>
        public static int AiCarsForRace => Override("-aiCars", out _) || Array.IndexOf(Environment.GetCommandLineArgs(), "-benchmark") < 0
            ? AiCars : 0;

        /// <summary>The chosen place in WearLaps. A choice saved when there were five rates (x10 the
        /// last) reads as SHORT.</summary>
        public static int WearChoice
        {
            get => Mathf.Clamp(PlayerPrefs.GetInt(WearKey, 0), 0, WearLaps.Length - 1);
            set { PlayerPrefs.SetInt(WearKey, Mathf.Clamp(value, 0, WearLaps.Length - 1)); PlayerPrefs.Save(); }
        }

        /// <summary>The solo race's wear rate on a circuit; -tyreWear N sets the rate itself.</summary>
        public static float TyreWearRate(string scene) => Override("-tyreWear", out float rate) ? rate : RateFor(WearChoice, scene);

        public static bool SafetyCarChoice
        {
            get => PlayerPrefs.GetInt(SafetyCarKey, 1) != 0;
            set { PlayerPrefs.SetInt(SafetyCarKey, value ? 1 : 0); PlayerPrefs.Save(); }
        }

        /// <summary>When -safetyCarAt forces it out, seconds after GO, or -1.</summary>
        public static float SafetyCarAt => Override("-safetyCarAt", out float at) ? at : -1f;

        public static bool SafetyCar => SafetyCarAt >= 0f
            || SafetyCarChoice && Array.IndexOf(Environment.GetCommandLineArgs(), "-benchmark") < 0;

        public static string WearLabel(int choice)
        {
            choice = Mathf.Clamp(choice, 0, WearLaps.Length - 1);
            return WearLaps[choice] <= 0 ? "OFF" : $"~{WearLaps[choice]} LAPS";   // the tyres' life: a name (SHORT) wrapped in the row
        }

        static bool Override(string flag, out float value)
        {
            value = 0f;
            string[] args = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(args, flag);
            return i >= 0 && i + 1 < args.Length
                && float.TryParse(args[i + 1], System.Globalization.NumberStyles.Float,
                                  System.Globalization.CultureInfo.InvariantCulture, out value);
        }
    }
}
