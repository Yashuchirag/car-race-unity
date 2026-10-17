using System;
using System.Numerics;
using CarRace.Vehicle;

namespace CarRace.Track
{
    /// <summary>
    /// The road of an authored 3D layout as a surface, so it can stand on a wall or hang upside
    /// down. Between two samples the road's centre and up are interpolated, and a probe meets the
    /// plane they give, found again where the probe lands: a smooth twisting strip. Flat triangles
    /// across the full width of a road that twists 4.5 degrees between samples fold along their
    /// diagonals by up to 14 cm, a bump every 2 m that set the car chattering at 25 Hz in the tube.
    /// Probes look only at the road within Window samples of Hint, which whoever drives the car
    /// keeps at the car's sample: a loop and the Curl pass over road that is far along the lap but
    /// near in space. The air sections have no road; over them the flight ceiling is measured
    /// from the path's line across (IRoadBelow). A probe starting just under the surface counts as
    /// touching it, as on flat ground.
    /// </summary>
    public sealed class RibbonGround : IGround, IRoadBelow
    {
        readonly TrackData _track;
        public int Hint;
        public int Window = 12;

        public RibbonGround(TrackData track) => _track = track;

        public GroundHit Probe(Vector3 origin, Vector3 direction, float maxDistance, float radius)
        {
            var t = _track;
            int a = t.NearestFrom(Hint, origin, Window);
            // The segment the origin is over: towards the next sample or from the one before.
            if (Vector3.Dot(origin - t.Centre[a], t.Centre[t.Wrap(a + 1)] - t.Centre[a]) < 0f) a = t.Wrap(a - 1);

            Vector3 point = origin;
            float distance = 0f;
            for (int pass = 0; pass < 3; pass++)
            {
                int b = t.Wrap(a + 1);
                if (t.IsAir(a) || t.IsAir(b)) return default;
                Vector3 span = t.Centre[b] - t.Centre[a];
                float u = Vector3.Dot(point - t.Centre[a], span) / MathF.Max(span.LengthSquared(), 1e-9f);
                if (u > 1f && pass < 2) { a = b; continue; }
                if (u < 0f && pass < 2) { a = t.Wrap(a - 1); continue; }
                u = Math.Clamp(u, 0f, 1f);
                Vector3 centre = Vector3.Lerp(t.Centre[a], t.Centre[b], u);
                Vector3 up = Vector3.Normalize(Vector3.Lerp(t.UpAt(a), t.UpAt(b), u));
                float facing = Vector3.Dot(direction, up);
                if (facing > -1e-3f) return default;                 // along the road, or from under it
                distance = Vector3.Dot(centre - origin, up) / facing;
                point = origin + direction * distance;
                if (pass == 2 || MathF.Abs(u - Math.Clamp(Vector3.Dot(point - t.Centre[a], span) / MathF.Max(span.LengthSquared(), 1e-9f), 0f, 1f)) < 1e-3f)
                {
                    Vector3 right = Vector3.Normalize(Vector3.Cross(up, span));
                    float lateral = Vector3.Dot(point - centre, right);
                    float edge = lateral >= 0f ? Lerp(t.WidthRight[a], t.WidthRight[b], u) : Lerp(t.WidthLeft[a], t.WidthLeft[b], u);
                    if (MathF.Abs(lateral) > edge || distance < -0.3f || distance > maxDistance) return default;
                    return new GroundHit { Hit = true, Distance = MathF.Max(distance, 0f), Normal = up, Friction = 1f };
                }
            }
            return default;
        }

        public bool HeightOverGap(Vector3 position, out float height)
        {
            int a = _track.NearestFrom(Hint, position, Window);
            height = position.Y - _track.Centre[a].Y;
            return _track.IsAir(a);
        }

        static float Lerp(float a, float b, float u) => a + (b - a) * u;
    }
}
