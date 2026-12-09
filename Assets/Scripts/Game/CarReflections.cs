using UnityEngine;
using UnityEngine.Rendering;

namespace CarRace.UnityGame
{
    /// <summary>
    /// A reflection probe that rides with the player's car, so its clear coat reflects the road,
    /// the walls and the scenery it passes, not only the sky. With only the sky to reflect, the
    /// paint's sides had nothing in them and a dark car read as a flat block.
    ///
    /// The probe renders everything but the car's own layer, one cube face a frame, small (128
    /// pixels), which is all a curved body needs. Its box is far bigger than the car, and with box
    /// projection off it is sampled as if at infinity, so it wins over any probe of the scene and
    /// does not swim as the car moves inside it. Off on the quality levels without realtime
    /// reflection probes.
    /// </summary>
    public sealed class CarReflections : MonoBehaviour
    {
        const int Resolution = 128;
        const float BoxM = 2000f, FarM = 1500f;
        static readonly Vector3 Eye = new Vector3(0f, 0.6f, 0f);   // about the top of the body, above the centre of mass

        void Awake()
        {
            if (!QualitySettings.realtimeReflectionProbes) { enabled = false; return; }
            var go = new GameObject("Car Reflections");
            go.transform.SetParent(transform, false);
            go.transform.localPosition = Eye;
            var probe = go.AddComponent<ReflectionProbe>();
            probe.mode = ReflectionProbeMode.Realtime;
            probe.refreshMode = ReflectionProbeRefreshMode.EveryFrame;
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
    }
}
