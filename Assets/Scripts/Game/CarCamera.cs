using System;
using UnityEngine;

namespace CarRace.UnityGame
{
    /// <summary>
    /// Chase, hood and cockpit views for one car.
    ///
    /// The chase camera follows where the car is going rather than where it points. A
    /// camera rigidly parented behind the car shows a beautifully stable view in which
    /// a slide is invisible, because the car and the camera slide together. Lagging the
    /// rig and aiming it down the velocity vector is what makes oversteer readable, and
    /// being able to catch a slide is the whole exercise.
    ///
    /// On an authored 3D layout (PLAN_IMAGINARY_CIRCUIT.md) the chase camera rolls with the
    /// road: while the car has wheels on it the camera's up eases to the car's, so a wall or a
    /// ceiling stays the floor of the picture, and in the air it eases back to the world's.
    /// On a circuit nothing rolls: the chase camera there is the one it always was.
    /// </summary>
    public sealed class CarCamera : MonoBehaviour
    {
        public enum View { Chase, Hood, Cockpit }

        /// <summary>The car's child marking the driver's eye, placed by the car's design, which
        /// the cockpit view follows.</summary>
        public const string CockpitName = "Cockpit";

        [SerializeField] Transform target;
        [SerializeField] Rigidbody targetBody;
        [SerializeField] View view = View.Chase;
        [SerializeField] KeyCode cycleKey = KeyCode.C;
        [SerializeField] KeyCode cycleButton = KeyCode.JoystickButton3;   // Y on an XInput pad

        [Header("Chase")]
        [SerializeField] Vector3 chaseOffset = new Vector3(0f, 1.55f, -5.4f);
        [Tooltip("Seconds for the rig to catch up. Higher lags more and reads slides more clearly.")]
        [SerializeField, Range(0.02f, 0.5f)] float followLag = 0.12f;
        [SerializeField, Range(0f, 1f)] float lookIntoCorner = 0.55f;

        [Header("Mounted views")]
        [SerializeField] Vector3 hoodOffset = new Vector3(0f, 1.15f, 0.45f);
        [SerializeField] Vector3 cockpitOffset = new Vector3(-0.36f, 1.05f, -0.25f);

        [Header("Field of view")]
        [SerializeField] float baseFov = 62f;
        [Tooltip("Degrees added at 300 km/h, scaled linearly with speed. Sells speed without " +
                 "the pumping a nonlinear curve gives on corner exit.")]
        [SerializeField] float fovGainAtTopSpeed = 8f;

        [Header("On walls and upside down")]
        [Tooltip("Seconds for the chase camera's up to follow the car's on the road, and the world's in the air.")]
        [SerializeField, Range(0.05f, 1f)] float rollLag = 0.25f;

        [Header("Speed feel")]
        [Tooltip("Road shake starts at this speed, m/s, and grows to shakeAtTopSpeed at 300 km/h.")]
        [SerializeField] float shakeFromSpeed = 100f / 3.6f;
        [Tooltip("Metres of shake at 300 km/h, up and down and side to side.")]
        [SerializeField] float shakeAtTopSpeed = 0.05f;
        [SerializeField] float shakeHz = 11f;

        Camera _camera;
        Transform _cockpit;   // the car's driver's eye, when its design has a cabin
        Vector3 _rigPosition;
        float _yaw;   // smoothed heading, radians about the vertical axis
        CarController _car;
        Vector3 _up = Vector3.up, _heading = Vector3.forward;   // the rolling chase's up and smoothed heading
        float _across;          // on the road, the car's heading off the road's, smoothed, radians
        bool _onRoadFrame;
        const float RoadFrameAgree = 0.9f;   // the car's up and the road's this close: following the road

        // Always on a 3D layout: Settings had a level horizon, and kept level the camera looked
        // straight ahead while the car went up the Curl, a loop or a tube, at the road's underside
        // or black (your drive, 2026-12-09), so it went. Nothing rolls on a circuit anyway.
        bool Rolls => _car != null && _car.RoadIndex >= 0;

        void Awake()
        {
            _camera = GetComponent<Camera>();
            if (target == null)
            {
                Debug.LogError($"{name}: no target assigned, the camera has nothing to follow.");
                enabled = false;
                return;
            }
            if (targetBody == null) targetBody = target.GetComponent<Rigidbody>();
            _car = target.GetComponent<CarController>();
            _cockpit = target.Find(CockpitName);

            // -cameraView Cockpit (or Hood, Chase) starts in that view, for screenshots.
            string[] args = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(args, "-cameraView");
            if (i >= 0 && i + 1 < args.Length && Enum.TryParse(args[i + 1], true, out View chosen)) view = chosen;

            _rigPosition = target.TransformPoint(chaseOffset);
            _yaw = YawOf(target.forward);
            _heading = target.forward;
        }

        /// <summary>Straight to its place behind the car, without easing there: after another
        /// camera shot (CircuitIntro), while it was off and the car may have moved.</summary>
        public void Snap()
        {
            if (target == null) return;
            _rigPosition = target.TransformPoint(chaseOffset);
            _yaw = YawOf(target.forward);
            _up = Rolls ? target.up : Vector3.up;
            _heading = target.forward;
            _onRoadFrame = false;
        }

        void Update()
        {
            if (Input.GetKeyDown(cycleKey) || Input.GetKeyDown(cycleButton))
                view = (View)(((int)view + 1) % 3);
        }

        // LateUpdate, after the rigidbody's interpolated transform has been written for
        // this frame. Following it in Update would trail one frame behind and judder.
        void LateUpdate()
        {
            Vector3 velocity = targetBody != null ? targetBody.linearVelocity : Vector3.zero;
            float speed = velocity.magnitude;

            if (view == View.Chase && Rolls) FollowRolling(velocity, speed);
            else if (view == View.Chase) FollowChase(velocity, speed);
            else MountRigidly();
            transform.position += Shake(speed);

            if (_camera != null)
                _camera.fieldOfView = baseFov + fovGainAtTopSpeed * Mathf.Clamp01(speed / 83.3f);
        }

        void FollowChase(Vector3 velocity, float speed)
        {
            // Heading, not the car's facing: below walking pace there is no meaningful
            // heading, so fall back to facing or the camera swims while parked. And facing
            // again once the car is travelling backwards, after a spin: following the
            // velocity there put the camera in front of the car, looking at its nose.
            Vector3 heading = speed > 1.5f && Vector3.Dot(velocity, target.forward) > 0f
                ? velocity : target.forward;

            // Smoothed as an angle about the vertical, the short way round. Slerping
            // directions instead broke in a spin: facing and heading point opposite ways,
            // a slerp between opposites has no defined path, and it swung the camera through
            // the sky.
            float follow = 1f - Mathf.Exp(-Time.deltaTime / followLag);
            _yaw += Wrap(YawOf(heading) - _yaw) * follow;
            Vector3 smoothedHeading = new Vector3(MathF.Sin(_yaw), 0f, MathF.Cos(_yaw));

            // The smoothing below leaves the rig speed x followLag behind the car at a steady
            // speed, 7 m more at 200 km/h than at rest, and a camera that falls back shrinks
            // the car and the road around it just as the speed rises. Leading the anchor by
            // that much along the heading holds the distance; accelerating or braking still
            // swings the camera back or in.
            float along = Vector3.Dot(velocity, smoothedHeading);
            Vector3 anchor = target.position
                           + smoothedHeading * (chaseOffset.z + along * followLag)
                           + Vector3.up * chaseOffset.y
                           + target.right * chaseOffset.x;

            // Exponential smoothing framed as a half life, so the lag is the same whatever
            // the frame rate. Lerping by a raw per-frame factor makes the camera tighter at
            // 200 fps than at 60, which is why it feels different in a build than in the editor.
            _rigPosition = Vector3.Lerp(_rigPosition, anchor,
                                        1f - Mathf.Exp(-Time.deltaTime / followLag));
            transform.position = _rigPosition;

            // Aim partway from the car's facing towards the heading, by angle, level.
            float facing = YawOf(target.forward);
            float aimYaw = facing + Wrap(_yaw - facing) * lookIntoCorner;
            transform.rotation = Quaternion.LookRotation(new Vector3(MathF.Sin(aimYaw), 0f, MathF.Cos(aimYaw)), Vector3.up);
        }

        /// <summary>
        /// The chase camera on a 3D layout: held in the car's own frame while two wheels are on
        /// the road, and in the air FollowChase about the camera's own up, which eases to the
        /// world's; turned all the way over, as leaving the Curl upside down, it rolls about
        /// the line of sight, the way the car's own half roll goes.
        /// </summary>
        void FollowRolling(Vector3 velocity, float speed)
        {
            int grounded = 0;
            foreach (var wheel in _car.Sim.Wheels) if (wheel.Grounded) grounded++;
            if (grounded >= 2 && _car.RoadFrame(out Vector3 roadUp, out Vector3 roadForward)
                && Vector3.Dot(target.up, roadUp) > RoadFrameAgree)
            {
                // On the road, in the road's own frame, with only the car's heading across it
                // smoothed. Held in the car's frame the picture wobbled at speed (your drive,
                // 2026-12-09): every steering tap's yaw and the body's roll and pitch on its
                // springs swung the whole view. The road's frame turns exactly with the Curl and
                // the tubes, so it needs no lag to keep up there.
                Vector3 carForward = Vector3.ProjectOnPlane(target.forward, roadUp);
                float across = Vector3.SignedAngle(roadForward, carForward, roadUp) * Mathf.Deg2Rad;
                if (!_onRoadFrame)
                    _across = Vector3.SignedAngle(roadForward, Vector3.ProjectOnPlane(_heading, roadUp), roadUp) * Mathf.Deg2Rad;
                _onRoadFrame = true;
                _across += Wrap(across - _across) * (1f - Mathf.Exp(-Time.deltaTime / followLag));
                _up = roadUp;
                _heading = Quaternion.AngleAxis(_across * Mathf.Rad2Deg, roadUp) * roadForward;
                Vector3 side = Vector3.Cross(roadUp, _heading);
                _rigPosition = target.position + _heading * chaseOffset.z + roadUp * chaseOffset.y + side * chaseOffset.x;
                transform.position = KeptOnCarSide(_rigPosition);
                transform.rotation = Quaternion.LookRotation(_heading, roadUp);
                return;
            }
            _onRoadFrame = false;
            if (grounded >= 2)
            {
                // On the road but not lined up with it (across a wall, say): held in the car's
                // own frame. Smoothed, the camera's heading and up
                // fell far behind where the road turns fast: up the Curl the car pitches through
                // 90 degrees in under a second, and the camera looked 80 degrees off it, at the
                // road's underside or nothing (the autopilot's camera at 1172 m, 2026-12-09).
                _up = target.up;
                _heading = target.forward;
                _rigPosition = target.position + target.forward * chaseOffset.z + target.up * chaseOffset.y
                             + target.right * chaseOffset.x;
                transform.position = KeptOnCarSide(_rigPosition);
                transform.rotation = Quaternion.LookRotation(target.forward, target.up);
                return;
            }
            Vector3 wantUp = Vector3.up;
            _up = Turn(_up, wantUp, 1f - Mathf.Exp(-Time.deltaTime / rollLag), transform.forward);

            Vector3 heading = speed > 1.5f && Vector3.Dot(velocity, target.forward) > 0f ? velocity : target.forward;
            heading = Flatten(heading, _up, _heading);
            _heading = Flatten(_heading, _up, heading);
            float follow = 1f - Mathf.Exp(-Time.deltaTime / followLag);
            _heading = Turn(_heading, heading, follow, _up);

            float along = Vector3.Dot(velocity, _heading);
            Vector3 anchor = target.position
                           + _heading * (chaseOffset.z + along * followLag)
                           + _up * chaseOffset.y
                           + target.right * chaseOffset.x;
            _rigPosition = Vector3.Lerp(_rigPosition, anchor, follow);
            transform.position = KeptOnCarSide(_rigPosition);

            // In the air, at the car and a little past it along its path: aimed along the
            // smoothed heading, leaving the Curl upside down the camera looked at the sky with
            // the car out of the picture (the autopilot's camera at 1358 m, 2026-12-09).
            Vector3 aim = target.position + (speed > 1.5f ? velocity / speed : target.forward) * AirAimAheadM - transform.position;
            if (aim.sqrMagnitude > 1e-4f) transform.rotation = Quaternion.LookRotation(aim, _up);
        }

        const float AirAimAheadM = 6f;

        readonly RaycastHit[] _hits = new RaycastHit[8];
        const float RoadClearM = 0.4f;

        /// <summary>
        /// <paramref name="wanted"/>, or nearer the car if the road or a wall stands between them:
        /// where the road bends up as sharply as the Curl's, a rig lagging behind the car is
        /// past the bend's outside, under the road, and the view was its underside or black
        /// (your drive and the autopilot's shot at 1172 m, 2026-12-09). The car's own colliders,
        /// and triggers, are not in the way.
        /// </summary>
        Vector3 KeptOnCarSide(Vector3 wanted)
        {
            Vector3 from = target.position + target.up * 0.6f;
            Vector3 toward = wanted - from;
            float length = toward.magnitude;
            if (length < 1e-3f) return wanted;
            int count = Physics.RaycastNonAlloc(from, toward / length, _hits, length + RoadClearM,
                                                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            float nearest = length;
            for (int i = 0; i < count; i++)
            {
                if (_hits[i].transform.IsChildOf(target)) continue;
                nearest = Mathf.Min(nearest, _hits[i].distance - RoadClearM);
            }
            return from + toward / length * Mathf.Max(nearest, 0.5f);
        }

        /// <summary><paramref name="v"/> in the plane square to <paramref name="up"/>, or the
        /// fallback there when v lies along up.</summary>
        static Vector3 Flatten(Vector3 v, Vector3 up, Vector3 fallback)
        {
            Vector3 flat = v - up * Vector3.Dot(v, up);
            if (flat.sqrMagnitude > 1e-6f) return flat.normalized;
            return (fallback - up * Vector3.Dot(fallback, up)).normalized;
        }

        /// <summary><paramref name="from"/> turned by <paramref name="share"/> of the angle to
        /// <paramref name="to"/>; when the two point opposite ways, about <paramref name="axis"/>.</summary>
        static Vector3 Turn(Vector3 from, Vector3 to, float share, Vector3 axis)
        {
            float angle = Vector3.Angle(from, to);
            if (angle < 1e-3f) return to;
            Vector3 about = Vector3.Cross(from, to);
            if (about.sqrMagnitude < 1e-8f) about = axis;
            return Quaternion.AngleAxis(angle * share, about.normalized) * from;
        }

        /// <summary>A fine shake from the road above shakeFromSpeed, growing with the square
        /// of the speed beyond it: nothing at 100 km/h, a quarter at 200, all of it at 300.</summary>
        Vector3 Shake(float speed)
        {
            float amount = Mathf.Clamp01((speed - shakeFromSpeed) / (83.3f - shakeFromSpeed));
            if (amount <= 0f) return Vector3.zero;
            float t = Time.time * shakeHz;
            float up = Mathf.PerlinNoise(t, 0.3f) - 0.5f, side = Mathf.PerlinNoise(0.7f, t) - 0.5f;
            return (transform.up * up + transform.right * side) * (2f * shakeAtTopSpeed * amount * amount);
        }

        static float YawOf(Vector3 direction) => MathF.Atan2(direction.x, direction.z);

        /// <summary>An angle difference brought into -pi to pi, so a turn goes the short way.</summary>
        static float Wrap(float radians)
        {
            while (radians > MathF.PI) radians -= 2f * MathF.PI;
            while (radians < -MathF.PI) radians += 2f * MathF.PI;
            return radians;
        }

        /// <summary>The hood view at its offset; the cockpit view at the driver's eye of the
        /// car's design, inside its cabin, or at cockpitOffset on a car without one.</summary>
        void MountRigidly()
        {
            Vector3 position = view == View.Cockpit && _cockpit != null ? _cockpit.position
                             : target.TransformPoint(view == View.Hood ? hoodOffset : cockpitOffset);
            transform.SetPositionAndRotation(position, target.rotation);
        }
    }
}
