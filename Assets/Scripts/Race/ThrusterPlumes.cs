using UnityEngine;
using UnityEngine.Rendering;

namespace CarRace.UnityGame
{
    /// <summary>
    /// Vapour from the Aether's thrusters (PLAN_IMAGINARY_CIRCUIT.md): air let down from 700 bar
    /// leaves the nozzles cold enough to fog, so each jet trails a short white plume, as dense
    /// as its thrust. Two rear jets for boost and four corner jets, pointing down, for lift. The
    /// particles live in world space and start with the car's own velocity, so a plume streams
    /// out behind a moving car rather than being carried along with it. Added by the scene
    /// builder, with the vapour material.
    /// </summary>
    [RequireComponent(typeof(CarController))]
    public sealed class ThrusterPlumes : MonoBehaviour
    {
        [SerializeField] Material vapour;
        [Tooltip("The nozzles in the car's space, its origin at the centre of mass, where " +
                 "Tools/blender/aether.py puts them: the rear jets, then the corner jets.")]
        [SerializeField] Vector3[] rearNozzles = { new Vector3(-0.42f, 0.02f, -2.13f), new Vector3(0.42f, 0.02f, -2.13f) };
        [SerializeField] Vector3[] liftNozzles =
        {
            new Vector3(-0.9f, -0.31f, 2.07f), new Vector3(0.9f, -0.31f, 2.07f),
            new Vector3(-0.95f, -0.31f, -1.83f), new Vector3(0.95f, -0.31f, -1.83f),
        };
        [Tooltip("Particles a second from one jet at full thrust.")]
        [SerializeField] float particlesPerSecond = 240f;

        CarController _car;
        ParticleSystem[] _rear, _lift;

        void Start()
        {
            _car = GetComponent<CarController>();
            _rear = System.Array.ConvertAll(rearNozzles, at => Jet(at, Vector3.back));
            _lift = System.Array.ConvertAll(liftNozzles, at => Jet(at, Vector3.down));
        }

        ParticleSystem Jet(Vector3 at, Vector3 direction)
        {
            var go = new GameObject("Plume");
            go.transform.SetParent(transform, false);
            go.transform.SetLocalPositionAndRotation(at, Quaternion.LookRotation(direction));
            var jet = go.AddComponent<ParticleSystem>();
            jet.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            var main = jet.main;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.startLifetime = 0.35f;
            main.startSpeed = 14f;
            main.startSize = 0.4f;
            main.startColor = new Color(0.92f, 0.95f, 1f, 0.75f);
            main.maxParticles = 300;
            main.playOnAwake = false;
            var emission = jet.emission;
            emission.rateOverTime = 0f;
            var shape = jet.shape;
            shape.shapeType = ParticleSystemShapeType.Cone;
            shape.angle = 7f;
            shape.radius = 0.04f;
            var inherit = jet.inheritVelocity;
            inherit.enabled = true;
            inherit.mode = ParticleSystemInheritVelocityMode.Initial;
            inherit.curveMultiplier = 1f;
            var size = jet.sizeOverLifetime;
            size.enabled = true;
            size.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 1f, 1f, 4f));
            var colour = jet.colorOverLifetime;
            colour.enabled = true;
            var fade = new Gradient();
            fade.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                         new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0f, 1f) });
            colour.color = fade;

            var renderer = go.GetComponent<ParticleSystemRenderer>();
            renderer.sharedMaterial = vapour;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            jet.Play();
            return jet;
        }

        void Update()
        {
            var sim = _car != null ? _car.Sim : null;
            if (sim == null || _rear == null) return;
            var config = sim.Config;
            float boost = config.ThrustRearN > 0f ? sim.RearThrust / config.ThrustRearN : 0f;
            float lift = config.ThrustLiftN > 0f ? sim.LiftThrust / config.ThrustLiftN : 0f;
            foreach (ParticleSystem jet in _rear) Rate(jet, boost);
            foreach (ParticleSystem jet in _lift) Rate(jet, lift);
        }

        void Rate(ParticleSystem jet, float share)
        {
            var emission = jet.emission;
            emission.rateOverTime = particlesPerSecond * Mathf.Clamp01(share);
        }
    }
}
