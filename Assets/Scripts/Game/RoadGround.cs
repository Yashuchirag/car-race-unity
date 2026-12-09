using System;
using CarRace.Track;
using CarRace.Vehicle;
using Vec3 = System.Numerics.Vector3;

namespace CarRace.UnityGame
{
    /// <summary>
    /// The ground under a car on an authored 3D layout: the layout's road as the harness's car
    /// stands on it (RibbonGround, a smooth surface that twists onto walls and ceilings), and the
    /// scene's colliders where the road has none, over a gap or past its edge. The road's mesh is
    /// faceted, and in the harness facets that size set the car chattering, so where the ribbon
    /// answers the mesh is not asked.
    /// </summary>
    public sealed class RoadGround : IGround, IRoadBelow
    {
        readonly TrackData _track;
        readonly RibbonGround _ribbon;
        readonly IGround _scene;

        public RoadGround(TrackData track, IGround scene)
        {
            _track = track;
            _ribbon = new RibbonGround(track);
            _scene = scene;
        }

        /// <summary>The road sample the car is at.</summary>
        public int Index => _ribbon.Hint;

        /// <summary>The road's own up and forward at <paramref name="position"/>, blended between
        /// the samples either side so that they turn smoothly as the car moves along.</summary>
        public void FrameAt(Vec3 position, out Vec3 up, out Vec3 forward)
        {
            int i = _ribbon.Hint;
            Vec3 c = _track.Centre[_track.Wrap(i)];
            Vec3 ahead = _track.Centre[_track.Wrap(i + 1)] - c, behind = c - _track.Centre[_track.Wrap(i - 1)];
            float along = Vec3.Dot(position - c, ahead) / Math.Max(ahead.LengthSquared(), 1e-6f);
            int a = along >= 0f ? i : i - 1;
            float t = along >= 0f ? Math.Min(along, 1f) : 1f + Math.Max(Vec3.Dot(position - c, behind) / Math.Max(behind.LengthSquared(), 1e-6f), -1f);
            up = Vec3.Normalize(Vec3.Lerp(_track.UpAt(a), _track.UpAt(a + 1), t));
            Vec3 d0 = _track.Centre[_track.Wrap(a)] - _track.Centre[_track.Wrap(a - 1)];
            Vec3 d1 = _track.Centre[_track.Wrap(a + 1)] - _track.Centre[_track.Wrap(a)];
            Vec3 d2 = _track.Centre[_track.Wrap(a + 2)] - _track.Centre[_track.Wrap(a + 1)];
            forward = Vec3.Lerp(Vec3.Normalize(d0 + d1), Vec3.Normalize(d1 + d2), t);
            forward = Vec3.Normalize(forward - up * Vec3.Dot(forward, up));
        }

        /// <summary>Keeps the road's search at the car, a step at a time.</summary>
        public void Follow(Vec3 position) => _ribbon.Hint = _track.NearestFrom(_ribbon.Hint, position, 25);

        /// <summary>After the car has been moved: searches the whole lap.</summary>
        public void Find(Vec3 position) => _ribbon.Hint = _track.NearestFrom(0, position, _track.Count / 2 + 1);

        public GroundHit Probe(Vec3 origin, Vec3 direction, float maxDistance, float radius)
        {
            GroundHit hit = _ribbon.Probe(origin, direction, maxDistance, radius);
            return hit.Hit ? hit : _scene.Probe(origin, direction, maxDistance, radius);
        }

        /// <summary>Over a gap, the flight ceiling from the road's line across, as in the harness.</summary>
        public bool HeightOverGap(Vec3 position, out float height) => _ribbon.HeightOverGap(position, out height);
    }
}
