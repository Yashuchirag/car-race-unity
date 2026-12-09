using System;
using System.Numerics;

namespace CarRace.Vehicle
{
    /// <summary>
    /// The vehicle model. Given a body pose, driver inputs and a way to probe the
    /// ground, it returns the force and torque the car produces this step.
    ///
    /// It does not integrate and it does not apply gravity: the caller owns the
    /// rigid body. In Unity that caller is a Rigidbody with useGravity left on and
    /// AddForceAtPosition doing the work; in the test harness it is RigidBody.cs.
    /// That split is what lets the physics be verified without an engine.
    ///
    /// Axes follow Unity: X right, Y up, Z forward.
    /// </summary>
    public sealed class VehicleSim
    {
        public const int FL = 0, FR = 1, RL = 2, RR = 3;

        public readonly CarConfig Config;
        public readonly Wheel[] Wheels = new Wheel[4];
        public readonly Drivetrain Drivetrain;
        public bool AutomaticGearbox = true;

        /// <summary>
        /// Driver aids. On by default because published acceleration and braking
        /// figures are measured with them, so the validation targets assume them,
        /// and because a LAN guest on a gamepad wants them. Turn both off for the
        /// unassisted car.
        /// </summary>
        public bool AntiLockBrakes = true;
        public bool TractionControl = true;

        /// <summary>
        /// Engine drag torque control, the third aid: eases engine braking off a driven wheel
        /// whose slip under braking passes the aids' target, as ABS eases the brake. Engine
        /// braking acts on the driven wheels only and ABS never touches it, so on this rear
        /// driven car it was braking the rear tyres beyond what ABS allows exactly when they
        /// also had to hold the car in a corner. Headless, with the keyboard assist steering
        /// through a corner under 60% brake from 170 km/h, taking engine braking away
        /// altogether cut the peak sideslip from 48 to 34 degrees for 2 km/h less speed lost.
        /// Proportional, so a plain lift, where the rear barely slips, keeps its engine braking.
        /// </summary>
        public bool EngineDragControl = true;
        /// <summary>Share of a tyre's grip in use above which engine braking is eased off,
        /// fully gone at all of it.</summary>
        public float EngineDragUsageStart = 0.85f;
        /// <summary>Slip ratio the aids hold, just under the longitudinal peak.</summary>
        public float AssistSlipTarget = 0.13f;
        /// <summary>
        /// How fast an aid can change its authority. Real systems take tens of
        /// milliseconds; cutting instantly makes them chatter between full torque
        /// and none, which wastes most of the grip they are meant to protect.
        /// </summary>
        public float TractionResponseSeconds = 0.02f;
        public float BrakeResponseSeconds = 0.04f;

        /// <summary>
        /// How fast the tyres wear, as a multiple of real life: 0, the default, is off, and leaves
        /// the car exactly the one the harness validates. A tyre wears with the power dissipated
        /// in its contact patch, force times sliding speed in both directions, so wheelspin,
        /// locking and sliding all wear it faster than a clean line does.
        /// </summary>
        public float TyreWearRate;

        /// <summary>Four new tyres, as at a pit stop.</summary>
        public void FitNewTyres()
        {
            foreach (var w in Wheels)
            {
                w.Wear = 0f;
                w.WornDistanceM = 0f;
                w.Punctured = false;
            }
        }

        /// <summary>
        /// The tyres' grip as a share of new, for whoever plans the car's speed: the weaker axle's,
        /// each axle its two tyres' average. Not all four together: on this rear driven car the
        /// rears wear about twice as fast, and with all four averaged the AI asked worn out rears
        /// (80%) for 88% and spun fifteen times in seven laps.
        /// </summary>
        public float TyreGrip
            => MathF.Min(Wheels[FL].GripFactor + Wheels[FR].GripFactor, Wheels[RL].GripFactor + Wheels[RR].GripFactor) * 0.5f;

        float _steerPosition;   // rack position, -1..1, rate limited

        public float SteerPosition => _steerPosition;

        // ---- fan and thrusters: state ------------------------------------------------

        /// <summary>Air left in the tank, kg: full when built and after Reset.</summary>
        public float AirKg;
        public float AirShare => Config.TankAirKg > 0f ? AirKg / Config.TankAirKg : 0f;

        /// <summary>
        /// The car's mass now, with the air left in it. The caller owns the rigid body, so it sets
        /// this on the body every step; on a car without a tank it is Config.Mass.
        /// </summary>
        public float CurrentMass => Config.Mass + AirKg;

        /// <summary>
        /// In the air, levels the car (righting it when it is upside down) and lets the steering
        /// fly it: while lifting, steering banks the car, which is what makes lift curve its path,
        /// and the nose is kept pointing where the car is going, as a pilot's feet keep an
        /// aeroplane's; with no lift to turn with, steering just turns the car. Landing, it holds the
        /// car square to the road under its wheels, and lifts as late as it can to bring it down
        /// at SoftLandingMs (Cushion). With three wheels down it does nothing. Off,
        /// the attitude thrusters follow AirPitch, AirYaw and AirRoll directly. On by default.
        /// </summary>
        public bool FlightAssist = true;

        /// <summary>What the fan and thrusters did on the last step, for telemetry and the HUD.</summary>
        public float FanForce { get; private set; }
        public float FanSeal { get; private set; }
        public float RearThrust { get; private set; }
        public float LiftThrust { get; private set; }
        /// <summary>Attitude thruster torque on the last step, body frame: pitch, yaw, roll.</summary>
        public Vector3 AttitudeTorque { get; private set; }
        /// <summary>Height of the car's floor over the surface straight below, m; infinity when
        /// there is none within reach of the ceiling's probe.</summary>
        public float HeightAboveSurface { get; private set; } = float.PositiveInfinity;
        float _lastHeight = float.PositiveInfinity;

        const float BumpStopSquashM = 0.06f;       // most a bump stop compresses

        // The ceiling: lift chases a climb rate that falls with the room left under it.
        const float CeilingClimbPerMetre = 1.0f;    // m/s of climb wanted per metre of room
        const float CeilingSpeedGain = 4.0f;        // 1/s
        const float CeilingProbeMarginM = 10f;
        // The flight assist.
        const float AirYawRate = 1.2f;              // rad/s at full steering, with no lift to turn with
        /// <summary>Bank at full steering while lifting, rad.</summary>
        public const float AirBankMax = 0.6f;
        const float AirNoseGain = 3f;               // rad/s of yaw per rad between the nose and the path
        const float AirSteerDeadband = 0.05f;       // steering under this in the air is none
        const float AssistRateGain = 25f;           // 1/s: thrusters act at once, so the rate loop is quick
        const float AssistLinearGain = 8f;          // 1/s, near level
        const float AssistBrakeMargin = 0.85f;      // share of the thrusters' torque planned for stopping
        public const float SoftLandingMs = 3f;      // the assist's touchdown speed, m/s down
        const float BoostFadeMs = 5f;               // boost fades to nothing over this much below its top speed
        const float CushionShare = 0.8f;            // share of the lift's deceleration it plans on
        const float ClosingMarginMs = 2f;           // closing faster than the fall by more is a jump in the gap

        public VehicleSim(CarConfig config)
        {
            Config = config;
            AirKg = config.TankAirKg;
            Drivetrain = new Drivetrain(config);

            float halfTrack = config.TrackWidth * 0.5f;
            for (int i = 0; i < 4; i++)
            {
                bool front = i < 2;
                bool left = (i % 2) == 0;
                float z = front ? config.FrontAxleToCg : -config.RearAxleToCg;
                Wheels[i] = new Wheel
                {
                    IsFront = front,
                    IsLeft = left,
                    LocalAttachment = new Vector3(left ? -halfTrack : halfTrack,
                                                  AttachmentHeight(front), z),
                };
            }
        }

        /// <summary>
        /// Strut top height relative to the centre of mass, derived so the car sits
        /// at exactly CgHeight under static load. Deriving it keeps ride height,
        /// spring rate and rest length consistent instead of three numbers that
        /// have to be hand matched every time a spring changes.
        /// </summary>
        float AttachmentHeight(bool front)
        {
            float radius = (front ? Config.TyreFront : Config.TyreRear).Radius;
            return Config.SuspensionRestLength + radius
                 - StaticCompression(front) - Config.CgHeight;
        }

        float StaticCompression(bool front)
        {
            float rate = front ? Config.SpringRateFront : Config.SpringRateRear;
            return Config.StaticLoadPerWheel(front) / rate;
        }

        /// <summary>Resting ride height of the centre of mass, for spawning the car.</summary>
        public float RestingCgHeight => Config.CgHeight;

        public void Reset()
        {
            foreach (var w in Wheels) w.Reset();
            Drivetrain.Reset();
            _steerPosition = 0f;
            AirKg = Config.TankAirKg;
            FanForce = FanSeal = RearThrust = LiftThrust = 0f;
            AttitudeTorque = Vector3.Zero;
            HeightAboveSurface = _lastHeight = float.PositiveInfinity;
        }

        /// <summary>
        /// After Reset, for a car put down already moving forward at <paramref name="speedMs"/>,
        /// as the imaginary circuit's reset before a jump does: every wheel turning at road speed
        /// and the gearbox in the gear for it, so the tyres do not lock and skid the first step.
        /// </summary>
        public void RollAt(float speedMs)
        {
            foreach (var w in Wheels)
                w.AngularVelocity = speedMs / (w.IsFront ? Config.TyreFront.Radius : Config.TyreRear.Radius);
            Drivetrain.RollAt(speedMs, Config.TyreRear.Radius);
        }

        public Wrench Step(in BodyState body, in VehicleInputs input, IGround ground, float dt)
        {
            var wrench = new Wrench();
            float speed = body.Velocity.Length();

            UpdateSteering(input, speed, dt);

            for (int i = 0; i < 4; i++) UpdateSuspension(Wheels[i], body, ground, dt);
            ApplyAntiRollBars();

            Drivetrain.Update(Wheels, input, dt, AutomaticGearbox, Vector3.Dot(body.Velocity, body.Forward));
            AssignBrakeTorques(input);

            for (int i = 0; i < 4; i++) UpdateTyre(Wheels[i], body, ref wrench, dt);

            ApplyAerodynamics(body, ref wrench);
            if (Config.FanSuctionN > 0f) ApplyFan(body, input, ref wrench);
            if (Config.HasThrusters) ApplyThrusters(body, input, ground, ref wrench, dt);
            return wrench;
        }

        // ---- steering ---------------------------------------------------------

        void UpdateSteering(in VehicleInputs input, float speed, float dt)
        {
            // Less lock at speed, so a full stick deflection is not a spin at 200 km/h.
            float falloff = 1f / (1f + speed / MathF.Max(Config.SteerFalloffSpeed, 0.01f));
            float target = Clamp(input.Steer, -1f, 1f) * falloff;

            float maxDelta = Config.SteerRatePerSecond * dt;
            _steerPosition += Clamp(target - _steerPosition, -maxDelta, maxDelta);

            float angle = _steerPosition * Config.MaxSteerAngleDegrees * (MathF.PI / 180f);
            float magnitude = MathF.Abs(angle);

            if (magnitude < 1e-4f)
            {
                Wheels[FL].SteerAngle = Wheels[FR].SteerAngle = angle;
                return;
            }

            // Ackermann: the inner wheel follows a tighter radius, so it steers more.
            float radius = Config.Wheelbase / MathF.Tan(magnitude);
            float half = Config.TrackWidth * 0.5f;
            float inner = MathF.Atan(Config.Wheelbase / MathF.Max(radius - half, 0.1f));
            float outer = MathF.Atan(Config.Wheelbase / (radius + half));
            float sign = MathF.Sign(angle);

            for (int i = FL; i <= FR; i++)
            {
                var w = Wheels[i];
                bool isInner = angle > 0f ? !w.IsLeft : w.IsLeft;
                w.SteerAngle = sign * (isInner ? inner : outer);
            }
        }

        // ---- suspension -------------------------------------------------------

        void UpdateSuspension(Wheel w, in BodyState body, IGround ground, float dt)
        {
            ref TyreConfig tyre = ref w.IsFront ? ref Config.TyreFront : ref Config.TyreRear;
            Vector3 attach = body.Position + body.ToWorldDirection(w.LocalAttachment);
            Vector3 down = -body.Up;
            float reach = Config.SuspensionRestLength + tyre.Radius;

            // A fan car looks past full droop by its seal gap: a corner whose wheel has just left
            // the road still seals in part, as a skirt does, rather than all at once ceasing to.
            float probe = Config.FanSuctionN > 0f ? reach + Config.FanSealGapM : reach;
            var hit = ground.Probe(attach, down, probe, tyre.Radius);
            w.PreviousCompression = w.Compression;
            w.WasGrounded = w.Grounded;

            if (!hit.Hit)
            {
                w.Grounded = false;
                w.Compression = 0f;
                w.Load = 0f;
                w.Rise = float.PositiveInfinity;
                return;
            }

            w.Rise = StaticCompression(w.IsFront) - (reach - hit.Distance);
            float compression = Clamp(reach - hit.Distance, 0f, Config.SuspensionTravel);
            w.Compression = compression;
            w.Grounded = compression > 0f;
            w.ContactNormal = hit.Normal;
            w.ContactPoint = attach + down * hit.Distance;
            w.SurfaceFriction = hit.Friction;

            if (!w.Grounded) { w.Load = 0f; return; }

            float spring = (w.IsFront ? Config.SpringRateFront : Config.SpringRateRear) * compression;

            // A wheel that has just landed went from zero compression to real
            // compression in one step. Differentiating that gives a closing speed of
            // tens of metres per second and a damper force in the hundreds of
            // kilonewtons, which throws the car into the air and reads later as an
            // impossible cornering radius. Skip damping on the landing step and cap
            // what the damper can ever contribute.
            float rate = (dt > 0f && w.WasGrounded) ? (compression - w.PreviousCompression) / dt : 0f;
            float damping = rate > 0f
                ? (w.IsFront ? Config.DamperBumpFront : Config.DamperBumpRear)
                : (w.IsFront ? Config.DamperReboundFront : Config.DamperReboundRear);

            float damperForce = Clamp(damping * rate,
                                      -Config.MaxDamperForce, Config.MaxDamperForce);
            w.Load = MathF.Max(spring + damperForce, 0f);

            // Past full travel the bump stop takes over, so a corner loaded beyond what the
            // spring can hold does not let the body sink through the road. Its squash is capped:
            // a probe that starts under the surface reads as deep beyond travel, and a stop taken
            // at its word there throws the car off the road.
            float beyond = MathF.Min(reach - hit.Distance - Config.SuspensionTravel, BumpStopSquashM);
            if (beyond > 0f && Config.BumpStopRate > 0f) w.Load += Config.BumpStopRate * beyond;
        }

        /// <summary>
        /// Transfers load across each axle in proportion to how differently the two
        /// sides are compressed. This is the main balance knob: stiffer front means
        /// more understeer, stiffer rear means more oversteer.
        /// </summary>
        void ApplyAntiRollBars()
        {
            ApplyBar(Wheels[FL], Wheels[FR], Config.AntiRollFront);
            ApplyBar(Wheels[RL], Wheels[RR], Config.AntiRollRear);

            static void ApplyBar(Wheel left, Wheel right, float stiffness)
            {
                if (!left.Grounded || !right.Grounded) return;

                // The bar resists roll, so it pushes up on the compressed side and
                // pulls down on the extended one: the outside wheel gains load.
                // Inverted, it becomes a pro-roll bar that feeds the roll it should
                // be fighting, and the car lets go long before the tyres are out.
                float transfer = (left.Compression - right.Compression) * stiffness;
                left.Load = MathF.Max(left.Load + transfer, 0f);
                right.Load = MathF.Max(right.Load - transfer, 0f);
            }
        }

        void AssignBrakeTorques(in VehicleInputs input)
        {
            float total = Clamp(input.Brake, 0f, 1f) * Config.MaxBrakeTorque;
            float front = total * Config.BrakeBias * 0.5f;
            float rear = total * (1f - Config.BrakeBias) * 0.5f;
            float hand = Clamp(input.Handbrake, 0f, 1f) * Config.HandbrakeTorque * 0.5f;

            Wheels[FL].BrakeTorque = front;
            Wheels[FR].BrakeTorque = front;
            Wheels[RL].BrakeTorque = rear + hand;
            Wheels[RR].BrakeTorque = rear + hand;
        }

        // ---- tyres ------------------------------------------------------------

        void UpdateTyre(Wheel w, in BodyState body, ref Wrench wrench, float dt)
        {
            ref TyreConfig tyre = ref w.IsFront ? ref Config.TyreFront : ref Config.TyreRear;
            float inertia = Drivetrain.EffectiveWheelInertia(w);

            if (!w.Grounded)
            {
                w.SlipRatio = w.SlipAngle = 0f;
                w.ForceLong = w.ForceLat = 0f;
                w.LaggedLong = w.LaggedLat = 0f;
                IntegrateWheel(w, 0f, inertia, tyre.Radius, dt);
                return;
            }

            Vector3 offset = w.ContactPoint - body.Position;

            // Sample velocity, and later apply lateral force, at the roll centre
            // rather than at the contact patch. See RollCentreHeight* for why.
            float rollCentre = w.IsFront ? Config.RollCentreHeightFront
                                         : Config.RollCentreHeightRear;
            Vector3 lateralOffset = offset + body.Up * rollCentre;
            Vector3 contactVelocity = body.PointVelocity(lateralOffset);

            // Wheel frame, flattened onto the contact plane.
            Vector3 steered = body.ToWorldDirection(new Vector3(
                MathF.Sin(w.SteerAngle), 0f, MathF.Cos(w.SteerAngle)));
            Vector3 normal = w.ContactNormal;
            Vector3 forward = steered - normal * Vector3.Dot(steered, normal);
            if (forward.LengthSquared() < 1e-8f) { w.ForceLong = w.ForceLat = 0f; return; }
            forward = Vector3.Normalize(forward);
            Vector3 right = Vector3.Cross(normal, forward);

            float vLong = Vector3.Dot(contactVelocity, forward);
            float vLat = Vector3.Dot(contactVelocity, right);

            // Slip is undefined at rest, so divide by a floored reference speed.
            const float SpeedFloor = 2.0f;
            float reference = MathF.Max(MathF.Abs(vLong), SpeedFloor);

            w.SlipRatio = (w.AngularVelocity * tyre.Radius - vLong) / reference;
            w.SlipAngle = MathF.Atan2(vLat, reference);

            float peak = Pacejka.PeakForce(tyre, w.Load, w.SurfaceFriction) * w.GripFactor;
            float fx = peak * Pacejka.Normalised(w.SlipRatio, tyre.LongB, tyre.LongC, tyre.LongE);
            float fy = -peak * Pacejka.Normalised(w.SlipAngle, tyre.LatB, tyre.LatC, tyre.LatE);

            // Friction ellipse: the two demands share one contact patch, which is
            // what gives trail braking and power-on oversteer for free.
            if (peak > 1e-3f)
            {
                float nx = fx / peak, ny = fy / peak;
                float combined = MathF.Sqrt(nx * nx + ny * ny);
                w.GripUsage = combined;
                if (combined > 1f) { fx /= combined; fy /= combined; }
            }

            // Relaxation length: force builds over distance travelled, not instantly.
            // Relaxation length is a distance, so the rate at which force builds
            // depends on how fast the contact patch is working, not on how fast the
            // car is moving. Use whichever of road speed and wheel surface speed is
            // greater: a wheel spinning up at a standstill is laying down rubber
            // quickly, and keying off road speed alone lets it run away to a slip
            // ratio of seven before the tyre pushes back.
            float patchSpeed = MathF.Max(MathF.Abs(vLong),
                                         MathF.Abs(w.AngularVelocity) * tyre.Radius);
            float lag = Clamp(dt * MathF.Max(patchSpeed, 1f)
                              / MathF.Max(tyre.RelaxationLength, 1e-3f), 0f, 1f);
            w.LaggedLong += (fx - w.LaggedLong) * lag;
            w.LaggedLat += (fy - w.LaggedLat) * lag;
            w.ForceLong = w.LaggedLong;
            w.ForceLat = w.LaggedLat;

            ApplyDriverAids(w, dt);

            if (TyreWearRate > 0f && tyre.WearEnergy > 0f)
            {
                float sliding = MathF.Abs(w.ForceLong * (w.AngularVelocity * tyre.Radius - vLong))
                              + MathF.Abs(w.ForceLat * vLat);
                w.Wear = MathF.Min(1f, w.Wear + sliding * dt * TyreWearRate / tyre.WearEnergy);
                if (w.Wear >= 1f && !w.Punctured)
                {
                    w.WornDistanceM += MathF.Abs(vLong) * dt;
                    w.Punctured = w.WornDistanceM >= TyreWear.PunctureAfterM;
                }
            }

            IntegrateWheel(w, w.ForceLong, inertia, tyre.Radius, dt);

            // Vertical and longitudinal forces act at the patch, which is what
            // gives load transfer, squat and dive. Lateral acts at the roll centre.
            wrench.AddAt(forward * w.ForceLong + normal * w.Load, offset);
            if (w.Punctured && w.Grounded) wrench.AddAt(-forward * (vLong * TyreWear.PunctureDragPerMs), offset);
            wrench.AddAt(right * w.ForceLat, lateralOffset);
        }

        /// <summary>
        /// Traction control, ABS and engine drag control, as proportional cuts once slip passes the
        /// target. Both write back to the wheel so telemetry shows what was really
        /// applied rather than what was asked for.
        /// </summary>
        void ApplyDriverAids(Wheel w, float dt)
        {
            float target = MathF.Max(AssistSlipTarget, 1e-3f);

            float tractionDemand = 1f;
            if (TractionControl && w.SlipRatio > target)
                tractionDemand = Clamp(1f - (w.SlipRatio - target) / target, 0f, 1f);
            w.TractionScale += (tractionDemand - w.TractionScale)
                             * Clamp(dt / MathF.Max(TractionResponseSeconds, 1e-4f), 0f, 1f);

            float brakeDemand = 1f;
            if (AntiLockBrakes && w.SlipRatio < -target)
                brakeDemand = Clamp(1f - (-w.SlipRatio - target) / target, 0f, 1f);
            w.BrakeScale += (brakeDemand - w.BrakeScale)
                          * Clamp(dt / MathF.Max(BrakeResponseSeconds, 1e-4f), 0f, 1f);

            // Keyed to the tyre's combined grip in use, braking and cornering together, not to
            // slip alone: braking through a corner the rear sits at a slip of 0.05 to 0.12,
            // under the target, while the friction ellipse has almost nothing left sideways.
            float dragDemand = 1f;
            if (EngineDragControl)
                dragDemand = Clamp(1f - (w.GripUsage - EngineDragUsageStart) / (1f - EngineDragUsageStart), 0f, 1f);
            w.EngineDragScale += (dragDemand - w.EngineDragScale)
                               * Clamp(dt / MathF.Max(TractionResponseSeconds, 1e-4f), 0f, 1f);

            if (TractionControl) w.DriveTorque *= w.TractionScale;
            if (EngineDragControl && w.DriveTorque < 0f) w.DriveTorque *= w.EngineDragScale;
            if (AntiLockBrakes) w.BrakeTorque *= w.BrakeScale;
        }

        /// <summary>
        /// Wheel rotation closes the loop: drive torque spins it up, tyre force
        /// spins it down. Wheelspin and lockup then emerge rather than being faked.
        /// </summary>
        static void IntegrateWheel(Wheel w, float tyreForce, float inertia, float radius, float dt)
        {
            if (inertia <= 1e-6f) return;
            float omega = w.AngularVelocity + (w.DriveTorque - tyreForce * radius) / inertia * dt;

            // Brakes may stop a wheel but must never drive it backwards.
            float brakeStep = w.BrakeTorque / inertia * dt;
            if (MathF.Abs(omega) <= brakeStep) omega = 0f;
            else omega -= MathF.Sign(omega) * brakeStep;

            w.AngularVelocity = omega;
        }

        // ---- aerodynamics -----------------------------------------------------

        void ApplyAerodynamics(in BodyState body, ref Wrench wrench)
        {
            float speed = body.Velocity.Length();
            if (speed < 0.1f) return;

            float q = 0.5f * Physics.AirDensity * speed * speed;
            wrench.Force += (-body.Velocity / speed) * (q * Config.DragCdA);

            // Front and rear downforce are separate so aero balance shifts with speed,
            // the way a real car's does.
            Vector3 down = -body.Up;
            wrench.AddAt(down * (q * Config.LiftFrontClA),
                         body.ToWorldDirection(new Vector3(0f, 0f, Config.FrontAxleToCg)));
            wrench.AddAt(down * (q * Config.LiftRearClA),
                         body.ToWorldDirection(new Vector3(0f, 0f, -Config.RearAxleToCg)));
        }

        // ---- fan and thrusters --------------------------------------------------

        /// <summary>
        /// The underbody fan: suction along the car's down axis, through the centre of mass, at
        /// any speed, so the tyres press on a wall or a ceiling as they do on the flat. A corner's
        /// skirt seals while the body there is at or below its static ride height and lets go as
        /// it rises FanSealGapM above it, whether or not that corner's wheel still touches: on a
        /// twisting road one diagonal pair goes light and can lift a little, and a skirt that
        /// stopped sealing the moment it did dropped the car off a ceiling. Suction is the fan
        /// setting times the share of corners sealed.
        /// </summary>
        void ApplyFan(in BodyState body, in VehicleInputs input, ref Wrench wrench)
        {
            float gap = MathF.Max(Config.FanSealGapM, 1e-3f);
            float seal = 0f;
            foreach (var w in Wheels) seal += Clamp(1f - w.Rise / gap, 0f, 1f);
            FanSeal = seal * 0.25f;
            FanForce = Clamp(input.Fan, 0f, 1f) * Config.FanSuctionN * FanSeal;
            wrench.Force -= body.Up * FanForce;
        }

        /// <summary>
        /// Rear boost, lift and the attitude thrusters, all on one tank of air, used at thrust over
        /// exhaust speed (an attitude thruster's thrust being its torque over its lever arm). The
        /// car gets lighter as it goes: see CurrentMass. With two or more wheels down the tank
        /// refills. When the step needs more air than is left, every thruster gets its share of
        /// what there is.
        /// </summary>
        void ApplyThrusters(in BodyState body, in VehicleInputs input, IGround ground, ref Wrench wrench, float dt)
        {
            int grounded = 0;
            foreach (var w in Wheels) if (w.Grounded) grounded++;
            if (grounded >= 2) AirKg = MathF.Min(Config.TankAirKg, AirKg + Config.RefillKgPerS * dt);

            HeightAboveSurface = float.PositiveInfinity;
            if (Config.CeilingM > 0f)
            {
                if (ground is IRoadBelow road && road.HeightOverGap(body.Position, out float over))
                {
                    HeightAboveSurface = over - Config.CgHeight;
                }
                else
                {
                    var below = ground.Probe(body.Position, -Vector3.UnitY, Config.CeilingM + CeilingProbeMarginM, 0.05f);
                    if (below.Hit) HeightAboveSurface = below.Distance - Config.CgHeight;
                }
            }

            float lift = Clamp(input.Lift, 0f, 1f) * Config.ThrustLiftN;
            if (FlightAssist && grounded == 0)
            {
                // The ground itself below, not the road's line across a gap, which the ceiling is
                // measured from: landing on that line, the assist flew a car that came too slowly
                // to a gap across it. How fast the car closes on it: over a road falling away, as a
                // jump's landing does, much slower than it falls.
                var below = ground.Probe(body.Position, -Vector3.UnitY, Config.CeilingM + CeilingProbeMarginM, 0.05f);
                float height = below.Hit ? below.Distance - Config.CgHeight : float.PositiveInfinity;
                float closing = float.IsPositiveInfinity(height) || float.IsPositiveInfinity(_lastHeight) || dt <= 0f
                    ? -body.Velocity.Y : (_lastHeight - height) / dt;
                _lastHeight = height;
                lift = MathF.Max(lift, Cushion(body, CurrentMass, height, closing));
            }
            else _lastHeight = float.PositiveInfinity;
            if (lift > 0f && !float.IsPositiveInfinity(HeightAboveSurface))
                lift = MathF.Min(lift, CeilingLift(body, CurrentMass));
            // Boost fades out over the last BoostFadeMs below the top speed, so it eases off
            // rather than cutting out with a jolt. On the car's whole speed, not its speed along
            // its nose: rolling back upright off the Curl the nose swings off the way the car is
            // going, that read slow, and full boost pushed it 10 m/s sideways off the road.
            float rear = Clamp(input.Boost, 0f, 1f) * Config.ThrustRearN
                       * Clamp((Config.BoostTopSpeedMs - body.Velocity.Length()) / BoostFadeMs, 0f, 1f);
            // The attitude thrusters work until the car is down on three wheels: on one or two it
            // is landing, and nothing else holds it square to the road while it settles.
            Vector3 torque = grounded < 3 ? Attitude(body, input, lift) : Vector3.Zero;

            // With the assist on, holding the car square costs no air: at 450 km/h the downforce
            // pitches the car nose up by about 1,500 N m, and a tank emptied on boost and lift over
            // the Red Canyon gap left nothing against it; the car flipped end over end, and upside
            // down its downforce carried it 118 m up (your drive, 2026-12-09). The tank still
            // limits boost and lift, and flying by hand with the assist off.
            bool freeAttitude = FlightAssist;
            float thrust = lift + rear
                         + (freeAttitude ? 0f : (MathF.Abs(torque.X) + MathF.Abs(torque.Y) + MathF.Abs(torque.Z)) / MathF.Max(Config.AttitudeLeverM, 0.1f));
            float needed = thrust / MathF.Max(Config.ExhaustSpeedMs, 1f) * dt;
            if (needed > 0f)
            {
                float share = needed > AirKg ? AirKg / needed : 1f;
                AirKg = MathF.Max(0f, AirKg - needed * share);
                lift *= share;
                rear *= share;
                if (!freeAttitude) torque *= share;
            }

            LiftThrust = lift;
            RearThrust = rear;
            AttitudeTorque = torque;
            // In the air the assist aims boost along the way the car is going, not along its nose:
            // rolling back upright off the Curl at 450 km/h the nose swings off the path, and boost
            // along it pushed the car 6 m/s sideways, off the landing (boost held, 2026-12-09).
            Vector3 boostDir = body.Forward;
            if (FlightAssist && grounded == 0 && body.Velocity.LengthSquared() > 1f)
                boostDir = Vector3.Normalize(body.Velocity);
            wrench.Force += body.Up * lift + boostDir * rear;
            wrench.Torque += body.ToWorldDirection(torque);
        }

        /// <summary>
        /// The assist's landing: the lift that brings the car down onto the ground <paramref name="above"/> metres below at
        /// SoftLandingMs, fired only once braking at CushionShare of what lift can do is needed, so
        /// it spends as little air as it can. A car dropping onto the road at speed bounced off its
        /// bump stops and left the road (2026-10-17); a driver can still lift for themselves.
        /// <paramref name="closing"/> is how fast the gap below shrinks, never more than the fall
        /// and a little: a wall or a lip coming in under the car reads as a jump in the gap.
        /// </summary>
        float Cushion(in BodyState body, float mass, float above, float closing)
        {
            float upY = body.Up.Y, fall = MathF.Min(closing, -body.Velocity.Y + ClosingMarginMs);
            if (upY < 0.5f || fall <= SoftLandingMs || float.IsPositiveInfinity(above)) return 0f;
            float height = MathF.Max(above - Config.SuspensionRestLength, 0.05f);
            float need = (fall * fall - SoftLandingMs * SoftLandingMs) / (2f * height);
            float most = Config.ThrustLiftN * upY / mass - Physics.Gravity;
            if (most <= 0f || need < CushionShare * most) return 0f;
            return Clamp(mass * (Physics.Gravity + need) / upY, 0f, Config.ThrustLiftN);
        }

        /// <summary>
        /// The most lift that still brings the car to rest just under the ceiling. Lift chases a
        /// climb rate that falls with the room left, so the car eases up to the ceiling instead of
        /// coasting through it, as a plain fade with height lets it do. Lift tilted far over is not
        /// lifting the car, so it is left alone.
        /// </summary>
        float CeilingLift(in BodyState body, float mass)
        {
            float upY = body.Up.Y;
            if (upY < 0.2f) return Config.ThrustLiftN;
            float room = Config.CeilingM - HeightAboveSurface;
            float wantedClimb = CeilingClimbPerMetre * room;
            float vertical = mass * (Physics.Gravity + CeilingSpeedGain * (wantedClimb - body.Velocity.Y));
            return Clamp(vertical / upY, 0f, Config.ThrustLiftN);
        }

        /// <summary>
        /// Attitude thruster torque in the body frame (x pitch, y yaw, z roll), each axis limited
        /// to AttitudeTorqueNm. With the assist, the car's up is turned onto the target up the
        /// shortest way, rolling when exactly upside down, which is the reveal's half roll to land
        /// on its wheels; yaw follows the steering, and while lifting the target up leans into the
        /// turn. Landing, with a wheel or two down, the target is the road those wheels touch, so
        /// the car comes down square to a banked road or a wall. Without the assist, the three air
        /// inputs are torque directly.
        /// </summary>
        Vector3 Attitude(in BodyState body, in VehicleInputs input, float lift)
        {
            float limit = Config.AttitudeTorqueNm;
            if (limit <= 0f) return Vector3.Zero;
            if (!FlightAssist)
            {
                // A positive turn about +X dips the nose and one about +Z lifts the right side,
                // so nose up and roll right are the negative turns.
                return new Vector3(-Clamp(input.AirPitch, -1f, 1f), Clamp(input.AirYaw, -1f, 1f),
                                   -Clamp(input.AirRoll, -1f, 1f)) * limit;
            }

            Vector3 inertia = Config.Inertia;
            Quaternion toBody = Quaternion.Conjugate(body.Orientation);
            Vector3 omega = Vector3.Transform(body.AngularVelocity, toBody);
            float steer = Clamp(input.Steer, -1f, 1f);

            Vector3 targetUp = Vector3.UnitY;
            Vector3 touching = Vector3.Zero;
            foreach (var w in Wheels) if (w.Grounded) touching += w.ContactNormal;
            Vector3 flatRight = body.Right;
            flatRight.Y = 0f;
            if (touching.LengthSquared() > 1e-6f)
            {
                targetUp = Vector3.Normalize(touching);
            }
            else if (lift > 0f && flatRight.LengthSquared() > 1e-4f)
            {
                float bank = steer * AirBankMax;
                targetUp = Vector3.UnitY * MathF.Cos(bank) + Vector3.Normalize(flatRight) * MathF.Sin(bank);
            }

            // Yaw: while lifting at speed, keep the nose on the way the car is going, so the banked
            // lift turns the path rather than the car crabbing; otherwise the steering turns it.
            float wantYaw = steer * AirYawRate;
            var flatVelocity = new Vector3(body.Velocity.X, 0f, body.Velocity.Z);
            Vector3 nose = body.Forward;
            nose.Y = 0f;
            // With the steering left alone, the same: a car that lands crabbing at speed slides off
            // the road (2026-10-17).
            bool aligning = lift > 0f || MathF.Abs(steer) < AirSteerDeadband;
            if (aligning && flatVelocity.Length() > 3f && nose.LengthSquared() > 1e-4f && touching.LengthSquared() < 1e-6f)
            {
                Vector3 going = Vector3.Normalize(flatVelocity);
                nose = Vector3.Normalize(nose);
                float slip = MathF.Atan2(Vector3.Dot(Vector3.Cross(nose, going), Vector3.UnitY), Vector3.Dot(nose, going));
                // The slip is about the world's up and the turn about the car's: upside down, as
                // off the Curl, they are opposite, and unscaled this swung the nose further off
                // the way the car was going, 6 to 10 m/s sideways at 450 km/h (2026-12-09).
                wantYaw = AirNoseGain * slip * body.Up.Y;
            }

            Vector3 up = body.Up;
            Vector3 axis = Vector3.Cross(up, targetUp);
            float sin = axis.Length();
            float angle = MathF.Atan2(sin, Vector3.Dot(up, targetUp));
            axis = sin > 1e-5f ? axis / sin : body.Forward;
            Vector3 error = Vector3.Transform(axis * angle, toBody);

            var alpha = new Vector3(Chase(error.X, omega.X, limit / inertia.X),
                                    AssistRateGain * (wantYaw - omega.Y),
                                    Chase(error.Z, omega.Z, limit / inertia.Z));
            return new Vector3(Clamp(alpha.X * inertia.X, -limit, limit),
                               Clamp(alpha.Y * inertia.Y, -limit, limit),
                               Clamp(alpha.Z * inertia.Z, -limit, limit));
        }

        /// <summary>
        /// Angular acceleration chasing the turn rate that can still stop at zero error under the
        /// thrusters' own acceleration: the square root curve of a time optimal stop, linear near
        /// zero so that it settles without chattering. Continuous where the two meet.
        /// </summary>
        static float Chase(float error, float rate, float alphaMax)
        {
            float a = alphaMax * AssistBrakeMargin;
            float k = AssistLinearGain;
            float e = MathF.Abs(error);
            float linear = a / (k * k);
            float wanted = e < linear ? k * e : MathF.Sqrt(2f * a * (e - linear * 0.5f));
            return AssistRateGain * (MathF.Sign(error) * wanted - rate);
        }

        static float Clamp(float v, float lo, float hi) => v < lo ? lo : (v > hi ? hi : v);
    }
}
