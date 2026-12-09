using System;
using System.Numerics;
using CarRace.Vehicle;

namespace CarRace.Track
{
    /// <summary>
    /// A scripted driver for an authored 3D layout (Tools/trackgen/layout3d.py), in a car with a
    /// fan and thrusters: it steers to the centre line in the road's own plane, holds Pace of the
    /// layout's planned speed, and in the air, once the flight assist has the car upright, holds
    /// the path's height on lift and boosts to keep its speed. Not the AI, which comes with stage
    /// 6 of PLAN_IMAGINARY_CIRCUIT.md: the harness's 3D lap and the game's autopilot drive with it,
    /// so the two drive the same way.
    /// </summary>
    public sealed class PathDriver3D
    {
        readonly TrackData _track;
        float _speedIntegral;
        const float CorrectionShare = 0.6f;     // of the grip, for getting back to the line
        const float BoostUnderShare = 0.7f;     // of the planned speed, under which a gap is boosted across

        /// <summary>Share of the layout's planned speed to hold.</summary>
        public float Pace = 1f;

        /// <summary>False flies as a driver who never touches lift or boost in the air: the car
        /// goes where its speed throws it, and every jump must still land it on the road.</summary>
        public bool UseThrusters = true;

        public PathDriver3D(TrackData track) => _track = track;

        /// <summary>
        /// Inputs for this step: <paramref name="index"/> is the car's sample, kept by the caller,
        /// and <paramref name="input"/> the last step's, whose fan and gear settings carry through.
        /// </summary>
        public VehicleInputs Drive(in BodyState b, VehicleSim sim, int index, VehicleInputs input, float dt)
        {
            var track = _track;
            var cfg = sim.Config;
            float speed = Vector3.Dot(b.Velocity, b.Forward);
            int ahead = track.Wrap(index + (int)MathF.Round(MathF.Max(MathF.Abs(speed), 5f) * 0.3f / track.SampleSpacingM));

            Vector3 up = track.UpAt(index);
            Vector3 forward = track.Tangent(track.Centre, index);
            Vector3 right = track.RightAt(index, forward);
            float lateral = Vector3.Dot(b.Position - track.Centre[index], right);
            Vector3 facing = b.Forward - up * Vector3.Dot(b.Forward, up);
            float heading = MathF.Atan2(Vector3.Dot(Vector3.Cross(forward, facing), up), Vector3.Dot(forward, facing));
            float lockRad = cfg.MaxSteerAngleDegrees * MathF.PI / 180f / (1f + MathF.Abs(speed) / cfg.SteerFalloffSpeed);
            // On a wall or banked road gravity pulls the car across it, so the tyres must hold that
            // as well as the bend: steer for the bend's curvature plus gravity's pull across, over v^2.
            float across = Physics.Gravity * right.Y / MathF.Max(speed * speed, 25f);
            // How fast the car is turning against the road: the damping that catches a slide early.
            float yawAgainstRoad = Vector3.Dot(b.AngularVelocity, up) - MathF.Abs(speed) * track.LineCurvature[index];
            // The bend to steer for, from road only: past a lip the path rolls the half turn back
            // upright in a few metres, which reads as a 50 m bend, and from the top of the Curl
            // the car steered for it and left the lip sliding sideways (2026-10-17).
            float curve = track.IsAir(ahead) ? track.LineCurvature[index] : track.LineCurvature[ahead];
            float feed = MathF.Atan(cfg.Wheelbase * (curve + across));
            float correct = -0.7f * heading - MathF.Atan2(2f * lateral, MathF.Max(MathF.Abs(speed), 6f)) - 0.15f * yawAgainstRoad;
            // A correction asks for no more turn than part of the grip gives at this speed: at 270 km/h
            // full lock is still 12 degrees, a landing a few metres off line asked for all of it,
            // and the car spun (2026-10-17).
            float most = CorrectionShare * (Physics.Gravity + sim.FanForce / sim.CurrentMass);
            float allowed = MathF.Atan(cfg.Wheelbase * most / MathF.Max(speed * speed, 25f));
            float wanted = feed + Math.Clamp(correct, -allowed, allowed);
            input.Steer = Math.Clamp(wanted / lockRad, -1f, 1f);

            float target = track.PlannedSpeed[ahead] * Pace;
            int grounded = 0;
            foreach (var w in sim.Wheels) if (w.Grounded) grounded++;
            bool overRoad = !track.IsAir(index);
            if (overRoad && grounded >= 3)
            {
                HoldSpeed(ref input, target, speed, dt);
                // On a wall or upside down, brake gently: braking hard while the road twists under
                // the car spins it, as trail braking does on the flat.
                if (up.Y < 0.9f) input.Brake = MathF.Min(input.Brake, 0.3f);
                input.Lift = 0f;
                input.Boost = 0f;
                return input;
            }

            // In the air the road's frame says nothing useful (after the Curl it rolls through the
            // half turn), so steer by the path seen from above. Upside down a turn of the steering
            // yaws the car the other way, so leave it alone until the assist has the car upright.
            input.Throttle = 0f;
            input.Brake = 0f;
            Vector3 path = Flat(track.Centre[track.Wrap(index + 2)] - track.Centre[track.Wrap(index - 2)]);
            Vector3 nose = Flat(b.Forward);
            float upY = b.Up.Y;
            if (upY > 0.5f)
            {
                // Pure pursuit on the way the car is going: aim at the path 20 m on, work out the
                // sideways acceleration that arcs there, and bank for it; the assist banks the car
                // on the steering and keeps its nose on its path, so lift does the turning.
                Vector3 velocity = Flat(b.Velocity);
                int aim = track.Wrap(index + (int)MathF.Round(20f / track.SampleSpacingM));
                Vector3 toAim = Flat(track.Centre[aim] - b.Position);
                float alpha = MathF.Atan2(Vector3.Dot(Vector3.Cross(velocity, toAim), Vector3.UnitY), Vector3.Dot(velocity, toAim));
                float flatSpeed = MathF.Sqrt(b.Velocity.X * b.Velocity.X + b.Velocity.Z * b.Velocity.Z);
                float sideways = 2f * flatSpeed * flatSpeed * MathF.Sin(alpha) / 20f;
                // Without the thrusters a bank turns nothing, and the lock would still be on at the landing.
                input.Steer = UseThrusters ? Math.Clamp(MathF.Atan(sideways / Physics.Gravity) / VehicleSim.AirBankMax, -1f, 1f) : 0f;
                float force;
                if (overRoad)
                {
                    // Over road and not yet down on three wheels: leave the landing to the flight
                    // assist, which lifts only as late as it can, unless the car has come in under
                    // the road's surface and must climb back to it. Settling at walking pace, it
                    // flew the length of a jump's landing on lift and boost and emptied the tank
                    // (2026-10-17).
                    float above = Vector3.Dot(b.Position - track.Centre[index], track.UpAt(index)) - cfg.CgHeight;
                    force = above < 0f ? sim.CurrentMass * (Physics.Gravity + 4f * (2f - b.Velocity.Y)) : 0f;
                    if (force <= 0f) input.Steer = 0f;
                }
                else
                {
                    // Height of the path, a little over it so the car settles onto the road ahead
                    // from above rather than meeting its edge, how fast it falls at the car's speed,
                    // and how fast that changes: a long jump's path levels off before the far rim,
                    // and without that the car came in a metre low and met the rim's edge.
                    float wantY = track.Centre[index].Y + cfg.CgHeight + 0.6f;
                    float ds = track.SampleSpacingM;
                    float before = track.Centre[track.Wrap(index - 1)].Y, after = track.Centre[track.Wrap(index + 1)].Y;
                    float slope = (after - before) / (2f * ds);
                    float bend = (after - 2f * track.Centre[index].Y + before) / (ds * ds);
                    float onward = MathF.Max(Vector3.Dot(b.Velocity, path), 0f);
                    float wantClimb = slope * onward;
                    force = sim.CurrentMass * (Physics.Gravity + bend * onward * onward
                                               + 2.5f * (wantY - b.Position.Y) + 3f * (wantClimb - b.Velocity.Y));
                }
                input.Lift = UseThrusters ? Math.Clamp(force / upY / cfg.ThrustLiftN, 0f, 1f) : 0f;
            }
            else
            {
                input.Steer = 0f;
                input.Lift = 0f;
            }
            float along = Vector3.Dot(b.Velocity, path);
            // Boost only to cross a gap the car has come to too slowly for: every jump lands a car
            // from a little under flat out without it.
            input.Boost = UseThrusters && !overRoad && along < BoostUnderShare * target && Vector3.Dot(nose, path) > 0.9f ? 1f : 0f;
            return input;
        }

        /// <summary>Throttle and brake for a target speed: proportional with a little integral,
        /// as the harness's rig holds speed.</summary>
        void HoldSpeed(ref VehicleInputs input, float targetMs, float speed, float dt)
        {
            float error = targetMs - speed;
            _speedIntegral = MathF.Max(-1f, MathF.Min(1f, _speedIntegral + error * dt * 0.6f));
            float demand = error * 0.35f + _speedIntegral;

            if (demand >= 0f)
            {
                input.Throttle = MathF.Min(demand, 1f);
                input.Brake = 0f;
            }
            else
            {
                input.Throttle = 0f;
                input.Brake = MathF.Min(-demand, 1f);
            }
        }

        static Vector3 Flat(Vector3 v)
        {
            v.Y = 0f;
            float length = v.Length();
            return length > 1e-6f ? v / length : Vector3.UnitZ;
        }
    }
}
