using System.Numerics;

namespace CarRace.Vehicle
{
    /// <summary>Driver inputs for one physics step. All normalised.</summary>
    public struct VehicleInputs
    {
        public float Throttle;   // 0..1
        public float Brake;      // 0..1
        public float Steer;      // -1 full left .. +1 full right
        public float Handbrake;  // 0..1
        public bool Clutch;      // true disengages drive

        // The flying car's systems (CarConfig.Aether). A car without them ignores these.
        public float Fan;        // 0..1, share of the underbody fan's full suction
        public float Boost;      // 0..1, rear thrusters
        public float Lift;       // 0..1, lift thrusters; the ceiling eases them off

        /// <summary>
        /// Attitude thrusters in the air, -1..1: nose up, nose right, roll right. Read only with
        /// the flight assist off; with it on, the assist levels the car and Steer turns it.
        /// </summary>
        public float AirPitch, AirYaw, AirRoll;

        public static VehicleInputs Coasting => new VehicleInputs();
    }

    /// <summary>What a suspension probe found under one wheel.</summary>
    public struct GroundHit
    {
        public bool Hit;
        public float Distance;   // along the probe direction, metres
        public Vector3 Normal;   // unit, pointing up out of the surface
        public float Friction;   // surface multiplier: asphalt 1.0, grass 0.45
    }

    /// <summary>
    /// Surface query. The harness answers with a flat plane; in Unity this wraps
    /// Physics.SphereCast and reads the friction multiplier off the physic material.
    /// </summary>
    public interface IGround
    {
        GroundHit Probe(Vector3 origin, Vector3 direction, float maxDistance, float radius);
    }

    /// <summary>
    /// A ground that knows where its road runs across a gap, where there is no road to probe. The
    /// flight ceiling is "25 m above the road", so over a gap it is measured from the road's line
    /// across: measured straight down instead, it found the floor of a deep chasm out of reach,
    /// or nothing, and a car could climb as high as its air allowed.
    /// </summary>
    public interface IRoadBelow
    {
        /// <summary>How far <paramref name="position"/> is above the road's line where the road
        /// crosses a gap; false anywhere else, where a probe straight down finds the road.</summary>
        bool HeightOverGap(Vector3 position, out float height);
    }

    /// <summary>Force and torque accumulated over one step, in world space.</summary>
    public struct Wrench
    {
        public Vector3 Force;    // newtons
        public Vector3 Torque;   // newton metres, about the centre of mass

        public void AddAt(Vector3 force, Vector3 offsetFromCom)
        {
            Force += force;
            Torque += Vector3.Cross(offsetFromCom, force);
        }
    }

    public enum DriveLayout { RearWheelDrive, FrontWheelDrive, AllWheelDrive }

    /// <summary>
    /// Rigid body pose and motion the vehicle model reads. The owner integrates it.
    /// Axes follow Unity: X right, Y up, Z forward.
    /// </summary>
    public struct BodyState
    {
        public Vector3 Position;
        public Quaternion Orientation;
        public Vector3 Velocity;         // world, m/s
        public Vector3 AngularVelocity;  // world, rad/s

        public Vector3 Right => Vector3.Transform(Vector3.UnitX, Orientation);
        public Vector3 Up => Vector3.Transform(Vector3.UnitY, Orientation);
        public Vector3 Forward => Vector3.Transform(Vector3.UnitZ, Orientation);

        /// <summary>World velocity of the point at <paramref name="worldOffset"/> from the centre of mass.</summary>
        public Vector3 PointVelocity(Vector3 worldOffset)
            => Velocity + Vector3.Cross(AngularVelocity, worldOffset);

        public Vector3 ToWorldDirection(Vector3 local) => Vector3.Transform(local, Orientation);

        public static BodyState AtRest(Vector3 position) => new BodyState
        {
            Position = position,
            Orientation = Quaternion.Identity,
            Velocity = Vector3.Zero,
            AngularVelocity = Vector3.Zero,
        };
    }
}
