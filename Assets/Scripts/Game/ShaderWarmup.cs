using System;
using System.Diagnostics;
using System.IO;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using Debug = UnityEngine.Debug;

namespace CarRace.UnityGame
{
    /// <summary>Builds every graphics pipeline the game draws with before the first frame, so
    /// none is built mid-drive. On Direct3D 12 each new pairing of shader and render state is
    /// built on the main thread the first time it is drawn: on 2026-12-09 that was 31 hitches on
    /// the imaginary circuit's first lap (25 to 570 ms, 19 of them in the first 2 km) against 3 on
    /// its second. Direct3D 11 hid them in the driver but froze for up to 0.9 s every 10 to 40 s.
    ///
    /// The list comes from a recorded lap: <c>-recordShaders path</c> traces every state drawn
    /// and saves them when the autopilot finishes its <c>-autopilotLaps</c>. Copy the file to
    /// Assets/StreamingAssets/Shaders.graphicsstate. <c>-noWarmup</c> skips the warm-up.</summary>
    public static class ShaderWarmup
    {
        const string FileName = "Shaders.graphicsstate";
        static GraphicsStateCollection _trace;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Record()
        {
            string path = Flag("-recordShaders");
            if (path == null) return;
            _path = path;
            _trace = new GraphicsStateCollection();
            bool started = _trace.BeginTrace();
            Application.quitting += SaveRecording;
            Debug.Log($"SHADERS recording to {path}{(started ? "" : ", but the trace did not start")}");
        }

        static string _path;

        /// <summary>Ends a recording and saves it, once. Called before quitting: by the time
        /// Application.quitting runs the trace has been found empty.</summary>
        public static void SaveRecording()
        {
            if (_trace == null || !_trace.isTracing) return;
            int seen = _trace.variantCount;
            _trace.EndTrace();
            bool saved = _trace.SaveToFile(_path);
            Debug.Log($"SHADERS recorded {_trace.variantCount} variants ({seen} while tracing), "
                    + $"{_trace.totalGraphicsStateCount} states, {(saved ? "saved to " + _path : "not saved")}");
        }

        // After the scene's Awake, before its first frame: its shaders are loaded by then.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void WarmUp()
        {
            string[] args = Environment.GetCommandLineArgs();
            if (_trace != null || Array.IndexOf(args, "-noWarmup") >= 0) return;
            string path = Path.Combine(Application.streamingAssetsPath, FileName);
            if (!File.Exists(path)) return;
            var clock = Stopwatch.StartNew();
            var states = new GraphicsStateCollection();
            if (!states.LoadFromFile(path))
            {
                Debug.LogWarning($"SHADERS could not load {path}");
                return;
            }
            states.WarmUp().Complete();
            Debug.Log($"SHADERS warmed {states.completedWarmupCount} of {states.totalGraphicsStateCount} states "
                    + $"({states.variantCount} variants, recorded on {states.graphicsDeviceType}) in {clock.ElapsedMilliseconds} ms");
        }

        static string Flag(string name)
        {
            string[] args = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }
    }
}
