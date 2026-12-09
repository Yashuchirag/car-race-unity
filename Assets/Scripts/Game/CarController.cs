using System;
using UnityEngine;
using CarRace.Track;
using CarRace.Vehicle;
using Vec3 = System.Numerics.Vector3;

namespace CarRace.UnityGame
{
    /// <summary>
    /// Runs the vehicle model against a Unity rigidbody.
    ///
    /// The model only ever computes forces; this component owns the body. Every step
    /// it reads the rigidbody's pose, asks the model for a wrench, and hands that back
    /// to the rigidbody. Nothing here decides how the car behaves, which is the whole
    /// point: the same model is what the headless harness validates.
    /// </summary>
    [RequireComponent(typeof(Rigidbody))]
    public sealed class CarController : MonoBehaviour
    {
        [Header("Setup")]
        [SerializeField] CarDefinition definition;
        [SerializeField] DriverInput driver;
        [Tooltip("Surfaces the wheels stand on. Must exclude the car's own layer.")]
        [SerializeField] LayerMask groundLayers = 1;

        [Header("Wheel visuals, FL FR RL RR")]
        [SerializeField] Transform[] wheelVisuals = new Transform[4];

        [Header("Assists")]
        [SerializeField] bool automaticGearbox = true;
        [SerializeField] bool antiLockBrakes = true;
        [SerializeField] bool tractionControl = true;
        [Tooltip("Engine drag torque control: eases engine braking off a rear tyre that is near " +
                 "its grip limit, braking and cornering together, so braking into a corner does " +
                 "not push the rear out. A plain lift keeps its engine braking.")]
        [SerializeField] bool engineDragControl = true;
        [Tooltip("With the automatic gearbox: hold brake at a standstill to engage reverse, then " +
                 "brake drives backwards and throttle brakes; throttle at a standstill goes forward again.")]
        [SerializeField] bool brakeToReverse = true;
        [Tooltip("Throttle in reverse, as a share of full. Reverse is geared low and traction " +
                 "control only watches forward wheelspin, so a full key spins the rear wheels.")]
        [SerializeField, Range(0.1f, 1f)] float reverseThrottle = 0.25f;

        [Tooltip("The flying car's flight assist: it levels the car in the air, rolls it upright, " +
                 "turns it with the steering and lands it wheels down. Off, A and D roll it in the " +
                 "air and W and S pitch it, on the attitude thrusters directly. Does nothing on a car " +
                 "without thrusters.")]
        [SerializeField] bool flightAssist = true;

        [Tooltip("Built round its own body, the Aether's, which the lobby's designs do not fit: the " +
                 "player's chosen design is not put on it, only their colour.")]
        [SerializeField] bool ownBody;

        [Tooltip("Rate the vehicle model runs at. Below about 300 the tyre model goes unstable, " +
                 "which reads as a car that will not settle. Substepped inside each physics step.")]
        [SerializeField, Range(200, 1000)] int modelHz = 500;

        [Tooltip("Below this height the car has left the world, and is put back on the grid. " +
                 "Past the verges of a circuit there is no ground, and a car that went over the " +
                 "edge once fell for half a minute before anyone pressed respawn.")]
        [SerializeField] float fallLimitY = -30f;

        /// <summary>The height below which the car has left the world. A 3D layout lowers it under
        /// its own lowest road: the Red Canyon's floor is 159 m down, and a car put back on it
        /// at -108 m was below -30 every step, so R put it back for ever (your drive, 2026-12-09).</summary>
        public float FallLimitY { get => fallLimitY; set => fallLimitY = value; }

        public VehicleSim Sim { get; private set; }

        /// <summary>
        /// Where Recover puts the car, if the scene knows better than the start: a circuit
        /// supplies the nearest point on the track, pointing along the lap. Null means the
        /// start. A delegate rather than a reference so this script needs nothing from the
        /// race code.
        /// </summary>
        public Func<(Vector3 position, Quaternion rotation)> RecoveryPose;

        /// <summary>How fast Recover sets the car moving along the road, m/s, asked right after
        /// RecoveryPose; null or 0 puts it down at rest. TrackRecovery's rolling reset before a
        /// jump on the imaginary circuit.</summary>
        public Func<float> RecoverySpeed;

        /// <summary>
        /// Drives the car in place of the keyboard when set: given the body this step and the
        /// step length, returns the inputs. An AI car has no DriverInput and sets this instead.
        /// A delegate for the same reason as RecoveryPose.
        /// </summary>
        public Func<BodyState, float, VehicleInputs> Autopilot;

        public float SpeedKph => _body != null ? _body.linearVelocity.magnitude * 3.6f : 0f;

        /// <summary>What the model was last driven with, after the reverse logic: the sound
        /// reads its throttle.</summary>
        public VehicleInputs LastInputs { get; private set; }

        public bool FlightAssist => flightAssist;
        public bool OwnBody => ownBody;

        /// <summary>The road sample the car is at on an authored 3D layout, -1 elsewhere.</summary>
        public int RoadIndex => _road != null ? _road.Index : -1;

        /// <summary>The road's up and forward where the car is, on an authored 3D layout; false
        /// elsewhere. For the chase camera, which follows the road rather than the body.</summary>
        public bool RoadFrame(out Vector3 up, out Vector3 forward)
        {
            up = Vector3.up; forward = Vector3.forward;
            if (_road == null) return false;
            _road.FrameAt(Bridge.ToSim(transform.position), out Vec3 u, out Vec3 f);
            up = Bridge.ToUnity(u); forward = Bridge.ToUnity(f);
            return true;
        }

        Rigidbody _body;
        UnityGround _ground;
        RoadGround _road;
        CarConfig _config;
        readonly float[] _spinDegrees = new float[4];
        Vector3 _spawnPosition;
        float _stoppedOnBrake;
        Quaternion _spawnRotation;

        void Awake()
        {
            Bridge.VerifyConventions();

            if (definition == null)
            {
                Debug.LogError($"{name}: no Car Definition assigned, the car cannot be built.");
                enabled = false;
                return;
            }

            if (driver == null) driver = GetComponent<DriverInput>();
            _config = definition.ToConfig();
            if (driver != null && !Benchmarking) ApplyPlayerSetup();
            Sim = new VehicleSim(_config);
            _body = GetComponent<Rigidbody>();
            if (driver != null)
                driver.ConfigureSteering(_config.MaxSteerAngleDegrees, _config.SteerFalloffSpeed, _config.Wheelbase);
            _ground = new UnityGround(groundLayers, _body);

            ConfigureBody();
            _spawnPosition = transform.position;
            _spawnRotation = transform.rotation;

            if (Time.fixedDeltaTime > 0.01f)
            {
                Debug.LogWarning(
                    $"{name}: Fixed Timestep is {Time.fixedDeltaTime:F4} s. The model substeps " +
                    "internally, but it reads the car's pose only once per physics step, so at " +
                    "this rate load transfer lags by 20 ms and the car feels vague. Set Project " +
                    "Settings, Time, Fixed Timestep to 0.005.");
            }
        }

        static readonly bool Benchmarking = Array.IndexOf(Environment.GetCommandLineArgs(), "-benchmark") >= 0;

        /// <summary>
        /// The player's setup for this circuit and their assists, from the lobby's setup screen.
        /// Only the car with a DriverInput takes them: the AI's cars, and the copies a LAN race
        /// makes of them, have none and stay as built. Not under -benchmark, whose runs are
        /// compared with one another and must all drive the same car.
        /// </summary>
        void ApplyPlayerSetup()
        {
            string scene = gameObject.scene.name;
            CarSetup setup = SetupStore.Load(scene, SetupStore.Baseline(_config));
            _config = setup.Apply();
            antiLockBrakes = SetupStore.Get(SetupStore.Assist.Abs);
            tractionControl = SetupStore.Get(SetupStore.Assist.TractionControl);
            engineDragControl = SetupStore.Get(SetupStore.Assist.EngineBrakingControl);
            automaticGearbox = SetupStore.Get(SetupStore.Assist.AutomaticGearbox);
            Debug.Log($"{name}: setup for {scene} on the {(SetupStore.Body.Length > 0 ? SetupStore.Body : "car as built")}: " +
                      $"{(setup.AllDefault ? "as built" : setup.ToText().Replace('\n', ' ').Trim())}; " +
                      $"ABS {(antiLockBrakes ? "on" : "off")}, traction control {(tractionControl ? "on" : "off")}, " +
                      $"engine braking control {(engineDragControl ? "on" : "off")}, " +
                      $"{(automaticGearbox ? "automatic" : "manual")} gearbox");
        }

        /// <summary>
        /// The model measures every wheel and aerodynamic offset from the centre of mass,
        /// so the transform origin has to BE the centre of mass. The inertia tensor is set
        /// from the config for the same reason the config carries one: the tensor Unity
        /// derives from a box collider is far too large in yaw and the car turns like a bus.
        /// </summary>
        void ConfigureBody()
        {
            // With a full tank: a flying car's mass falls as it uses air, and FixedUpdate follows it.
            _body.mass = Sim.CurrentMass;
            _body.centerOfMass = Vector3.zero;
            _body.inertiaTensor = Bridge.ToUnity(_config.Inertia);
            _body.inertiaTensorRotation = Quaternion.identity;
            _body.useGravity = true;
            _body.interpolation = RigidbodyInterpolation.Interpolate;
            _body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            _body.maxAngularVelocity = 20f;
        }

        /// <summary>
        /// Puts the wheels on an authored 3D layout's road (PLAN_IMAGINARY_CIRCUIT.md), as the
        /// harness's car stands on it: a smooth surface that can be a wall or a ceiling, and the
        /// scene's colliders only where it has no road. The scene calls it with its track.
        /// </summary>
        public void UseRoad(TrackData road)
        {
            _road = new RoadGround(road, _ground);
            _road.Find(Bridge.ToSim(transform.position));
        }

        // Profiler markers, for the development build's benchmark: what each physics step costs.
        static readonly Unity.Profiling.ProfilerMarker StepMarker = new Unity.Profiling.ProfilerMarker("CR.Car");

        void FixedUpdate()
        {
            using var marker = StepMarker.Auto();
            Sim.AutomaticGearbox = automaticGearbox;
            Sim.AntiLockBrakes = antiLockBrakes;
            Sim.TractionControl = tractionControl;
            Sim.EngineDragControl = engineDragControl;
            Sim.FlightAssist = flightAssist;

            if (transform.position.y < fallLimitY) Recover();

            if (driver != null)
            {
                driver.Pressed = 1f + Sim.FanForce / (Sim.CurrentMass * CarRace.Vehicle.Physics.Gravity);
                driver.Tick(Time.fixedDeltaTime, Bridge.ReadBody(_body));
            }
            VehicleInputs inputs = Autopilot != null ? Autopilot(Bridge.ReadBody(_body), Time.fixedDeltaTime)
                                 : driver != null ? driver.Read() : VehicleInputs.Coasting;

            if (driver != null)
            {
                if (driver.RespawnRequested) Recover();
                if (driver.RestartRequested) Respawn();
                if (driver.AssistToggleRequested) flightAssist = !flightAssist;
                if (!automaticGearbox)
                {
                    if (driver.ShiftUpRequested) Sim.Drivetrain.Shift(1);
                    if (driver.ShiftDownRequested) Sim.Drivetrain.Shift(-1);
                }
                driver.ConsumeRequests();
            }

            float dt = Time.fixedDeltaTime;
            if (brakeToReverse && automaticGearbox && Autopilot == null && driver != null)
                inputs = BrakeToReverse(inputs, dt);
            if (DriverInput.Scripted && driver != null) LogScripted(inputs, dt);

            LastInputs = inputs;
            int substeps = Mathf.Max(1, Mathf.RoundToInt(modelHz * dt));
            float subDt = dt / substeps;

            // The pose is read once and held across the substeps. Unity integrates the body
            // itself, so there is no correct pose to read in between, and asking the model
            // to predict one would mean a second integrator disagreeing with PhysX. What
            // the substeps are for is wheel spin and tyre relaxation, which are stiff and
            // do need the rate. Holding the chassis pose for one physics step is why the
            // Fixed Timestep warning above matters.
            BodyState body = Bridge.ReadBody(_body);
            _road?.Follow(body.Position);
            IGround ground = _road != null ? _road : _ground;

            Vec3 force = Vec3.Zero;
            Vec3 torque = Vec3.Zero;
            for (int i = 0; i < substeps; i++)
            {
                Wrench w = Sim.Step(body, inputs, ground, subDt);
                force += w.Force;
                torque += w.Torque;
            }

            // Averaged, not summed: each substep reports the forces acting at that instant,
            // and they are applied over the whole physics step.
            _body.AddForce(Bridge.ToUnity(force / substeps), ForceMode.Force);

            // A wrench is already reduced to a force through the centre of mass plus a
            // torque about it, so AddForce and AddTorque are exactly equivalent to applying
            // each wheel force at its contact patch, and cheaper.
            _body.AddTorque(Bridge.ToUnity(torque / substeps), ForceMode.Force);
            if (_config.HasThrusters) _body.mass = Sim.CurrentMass;

            TrackWheelSpin(dt);
        }

        const float StoppedMs = 0.5f;
        const float ReverseAfterSeconds = 0.3f;

        /// <summary>
        /// Reverse on the brake key, as in most driving games. Without it a keyboard car that
        /// stopped nose first against a wall could not get away: turning needs the car to move,
        /// forward was the wall, and reverse was only on the manual gearbox's shift key.
        ///
        /// Braked to a standstill, or rolling backwards, for ReverseAfterSeconds, the car selects
        /// reverse; from then brake drives backwards at reverseThrottle and throttle brakes, and
        /// throttle once stopped selects first again. The gear is set directly rather than
        /// through Shift, which would go through neutral one shift time at a time: at a
        /// standstill no shift time is being skipped.
        /// </summary>
        VehicleInputs BrakeToReverse(VehicleInputs inputs, float dt)
        {
            float forward = Vector3.Dot(_body.linearVelocity, transform.forward);
            var gearbox = Sim.Drivetrain;

            if (gearbox.Gear > 0)
            {
                // Rolling backwards counts as stopped: braked to a standstill the model's tyres
                // rock the car back at up to 4.5 km/h for half a second (PROGRESS.md, section 6),
                // and waiting for that to settle made reverse feel late.
                bool holding = inputs.Brake > 0.5f && inputs.Throttle < 0.05f && forward < StoppedMs;
                _stoppedOnBrake = holding ? _stoppedOnBrake + dt : 0f;
                if (_stoppedOnBrake >= ReverseAfterSeconds)
                {
                    gearbox.Gear = -1;
                    _stoppedOnBrake = 0f;
                }
            }
            else if (gearbox.Gear < 0 && inputs.Throttle > 0.5f && forward > -StoppedMs)
            {
                gearbox.Gear = 1;
            }

            if (gearbox.Gear < 0)
            {
                float back = inputs.Brake;
                inputs.Brake = inputs.Throttle;
                inputs.Throttle = back * reverseThrottle;
            }
            return inputs;
        }

        float _logClock;

        /// <summary>Under -driveScript, what the car did with the inputs, four times a second.</summary>
        void LogScripted(VehicleInputs inputs, float dt)
        {
            _logClock += dt;
            if (_logClock < 0.25f) return;
            _logClock = 0f;
            float forward = Vector3.Dot(_body.linearVelocity, transform.forward) * 3.6f;
            Debug.Log($"DRIVE t {Time.timeSinceLevelLoad:0.00} kph {forward:0.0} gear {Sim.Drivetrain.Gear} " +
                      $"throttle {inputs.Throttle:0.00} brake {inputs.Brake:0.00} steer {inputs.Steer:+0.00;-0.00}");
        }

        void TrackWheelSpin(float dt)
        {
            for (int i = 0; i < 4; i++)
                _spinDegrees[i] += Sim.Wheels[i].AngularVelocity * dt * Mathf.Rad2Deg;
        }

        void Update()
        {
            if (Sim == null || wheelVisuals == null) return;

            for (int i = 0; i < wheelVisuals.Length && i < 4; i++)
            {
                Transform visual = wheelVisuals[i];
                if (visual == null) continue;

                Wheel wheel = Sim.Wheels[i];
                Vec3 attach = wheel.LocalAttachment;

                // The hub hangs one rest length below the strut top at full droop and rises
                // with compression. The tyre radius is not part of this: it is where the hub
                // is, not where the contact patch is.
                float drop = _config.SuspensionRestLength - wheel.Compression;
                visual.localPosition = new Vector3(attach.X, attach.Y - drop, attach.Z);

                TurnWheel(visual, _spinDegrees[i], wheel.SteerAngle * Mathf.Rad2Deg);
            }
        }

        /// <summary>
        /// Steers a wheel pivot and spins its first child, the wheel itself, which is the same
        /// turn as the spin inside the steer on one transform, but leaves the brake caliper on
        /// the pivot steering without spinning. A pivot with no child spins whole, as before.
        /// </summary>
        public static void TurnWheel(Transform pivot, float spinDegrees, float steerDegrees)
        {
            if (pivot.childCount == 0)
            {
                pivot.localRotation = Quaternion.Euler(spinDegrees, steerDegrees, 0f);
                return;
            }
            pivot.localRotation = Quaternion.Euler(0f, steerDegrees, 0f);
            pivot.GetChild(0).localRotation = Quaternion.Euler(spinDegrees, 0f, 0f);
        }

        /// <summary>Puts the car back where it started, at rest.</summary>
        public void Respawn() => PlaceAt(_spawnPosition, _spawnRotation);

        /// <summary>Moves the car to a new start, which Respawn then returns to: a LAN race
        /// puts each car on the slot the host gave it.</summary>
        public void PlaceOnGrid(Vector3 position, Quaternion rotation)
        {
            _spawnPosition = position;
            _spawnRotation = rotation;
            PlaceAt(position, rotation);
        }

        /// <summary>The wheel meshes, for a RemoteCar to turn when this model is off.</summary>
        public Transform[] WheelVisuals => wheelVisuals;

        /// <summary>
        /// Puts the car back on the track where it is, at rest and pointing the right way, or
        /// at the start when the scene has no track. After a spin the car used to be sent back
        /// to the start, which threw the lap away, so a spin felt unrecoverable when it was not.
        /// </summary>
        /// <summary>Called just before Recover moves the car, so a track limits judge can rule on
        /// a car carried back from off the track.</summary>
        public event Action Recovering;

        public void Recover()
        {
            Recovering?.Invoke();
            if (RecoveryPose == null) { Respawn(); return; }
            var pose = RecoveryPose();
            PlaceAt(pose.position, pose.rotation);
            float speed = RecoverySpeed?.Invoke() ?? 0f;
            if (speed > 0f)
            {
                _body.linearVelocity = pose.rotation * Vector3.forward * speed;
                Sim.RollAt(speed);
            }
        }

        void PlaceAt(Vector3 position, Quaternion rotation)
        {
            _body.linearVelocity = Vector3.zero;
            _body.angularVelocity = Vector3.zero;
            _body.position = position;
            _body.rotation = rotation;
            transform.SetPositionAndRotation(position, rotation);
            Sim.Reset();
            _road?.Find(Bridge.ToSim(position));
            if (_config.HasThrusters) _body.mass = Sim.CurrentMass;
            for (int i = 0; i < 4; i++) _spinDegrees[i] = 0f;
        }
    }
}
