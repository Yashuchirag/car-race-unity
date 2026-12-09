using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace CarRace.UnityGame
{
    /// <summary>
    /// A reflection probe that rides with the player's car, so its clear coat reflects the road,
    /// the walls and the scenery it passes, not only the sky. With only the sky to reflect, the
    /// paint's sides had nothing in them and a dark car read as a flat block.
    ///
    /// The probe renders everything but the car's own layer, small (64 pixels, which is all a
    /// curved body needs) and only 400 m out. It is refreshed four times a second, one cube face
    /// a frame: refreshed every frame it cost 2.7 ms a frame on the imaginary circuit (autopilot
    /// lap 142 fps without, 103 with, 2026-12-09), and making it smaller barely helped, the cost
    /// being each face's pass over the scene. Its box is far bigger than the car, and with box
    /// projection off it is sampled as if at infinity, so it wins over any probe of the scene and
    /// does not swim as the car moves inside it. Off on the quality levels without realtime
    /// reflection probes.
    /// </summary>
    public sealed class CarReflections : MonoBehaviour
    {
        const int Resolution = 64;
        const float BoxM = 2000f, FarM = 400f;
        const float RefreshSeconds = 0.25f;
        static readonly Vector3 Eye = new Vector3(0f, 0.6f, 0f);   // about the top of the body, above the centre of mass

        void Awake()
        {
            // -noCarReflections: without it, to measure what it costs against the same build.
            if (!QualitySettings.realtimeReflectionProbes
                || Array.IndexOf(Environment.GetCommandLineArgs(), "-noCarReflections") >= 0) { enabled = false; return; }
            var go = new GameObject("Car Reflections");
            go.transform.SetParent(transform, false);
            go.transform.localPosition = Eye;
            var probe = _probe = go.AddComponent<ReflectionProbe>();
            probe.mode = ReflectionProbeMode.Realtime;
            probe.refreshMode = ReflectionProbeRefreshMode.ViaScripting;
            probe.timeSlicingMode = ReflectionProbeTimeSlicingMode.IndividualFaces;
            probe.resolution = Resolution;
            probe.hdr = true;
            probe.size = Vector3.one * BoxM;
            probe.boxProjection = false;
            probe.importance = 100;
            probe.nearClipPlane = 1f;
            probe.farClipPlane = FarM;
            probe.cullingMask = ~(1 << gameObject.layer);
            probe.clearFlags = ReflectionProbeClearFlags.Skybox;
        }

        ReflectionProbe _probe;
        int _render = -1;
        float _next;

        void Update()
        {
            if (_render >= 0 && !_probe.IsFinishedRendering(_render)) return;
            if (Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + RefreshSeconds;
            _render = _probe.RenderProbe();
        }
    }
}
