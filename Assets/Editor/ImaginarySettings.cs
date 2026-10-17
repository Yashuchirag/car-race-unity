using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using CarRace.Track;

namespace CarRace.UnityGame.EditorTools
{
    /// <summary>
    /// The imaginary circuit's eight settings (PLAN_IMAGINARY_CIRCUIT.md, stage 5), dressed round the
    /// layout as built without moving it, each after its concept render, in lap order: Spaceport,
    /// Glass City, Neon Tube, Underwater Tube, Fjord, Dolomites, Karst Pillars, Red Canyon. Every
    /// sample of the layout carries the setting it belongs to (Tools/trackgen/layout3d.py).
    ///
    /// The ground is one terrain under the whole lap, flat under the road wherever the road runs on
    /// the ground, left alone under it where it is raised, and cut back under each tube so it is not
    /// buried. A setting not dressed yet keeps the grey stage's grass.
    /// </summary>
    public static class ImaginarySettings
    {
        /// <summary>What the settings need of the layout, in the scene's coordinates.</summary>
        internal sealed class View
        {
            public Vector3[] Centre, Up, Right, Forward;
            public byte[] Section;
            public int[] Setting;
            public string[] Settings;
            public float[] WidthLeft, WidthRight, TubeRadius, TubePivot;
            public int N => Centre.Length;
            public bool Air(int i) => Section[i] == TrackData.SectionFlight || Section[i] == TrackData.SectionGap;
            public int SettingIndex(string name) => Array.IndexOf(Settings, name);
        }

        const float TerrainMarginM = 1500f, TerrainBaseY = -60f, TerrainHeightM = 500f;
        const int TerrainResolution = 2049, AlphamapResolution = 1024;
        const float FlatBeyondM = 3f, BlendM = 25f, CellM = 40f;
        const float RoadOnGroundBelowM = 4f;          // road this close to the ground lies on it
        const float UnderRoadM = 0.25f, TubeFloorClearM = 0.5f;

        // The Spaceport's bay: land at 0 north of a wandering shore, the seabed SeabedY beyond it.
        const float SeaLevelY = -1f, SeabedY = -8f, BayWestM = -450f, ShoreZ = -360f;
        const float SandNearM = 380f, SandFarM = 620f;     // a setting's own ground, from its road out
        const int CoarseGround = 256, SettingSampleEvery = 8;

        const string EdgeGlowPath = "Assets/Materials/EdgeGlowCyan.mat";

        /// <summary>The scene's object whose children are ImaginaryTrack's views.</summary>
        internal const string ViewsName = "Views";

        internal static void Dress(GameObject root, View v, string groundPath, PhysicsMaterial grass)
        {
            // The Fjord's land follows its road, so its shape is read off the layout first.
            _fjord = v.SettingIndex("Fjord") >= 0 ? new FjordField(v, v.SettingIndex("Fjord")) : null;
            Terrain terrain = Ground(root, v, groundPath, grass);
            var growth = new SceneryBuilder.Growth(terrain);
            var dark = new List<Vector2Int>();
            if (v.SettingIndex("Spaceport") >= 0) Spaceport(root, v, v.SettingIndex("Spaceport"));
            if (v.SettingIndex("Glass City") >= 0) GlassCity(root, v, v.SettingIndex("Glass City"), growth);
            if (v.SettingIndex("Neon Tube") >= 0) NeonTube(root, v, v.SettingIndex("Neon Tube"), dark);
            if (v.SettingIndex("Underwater Tube") >= 0) UnderwaterTube(root, v, v.SettingIndex("Underwater Tube"));
            if (_fjord != null) Fjord(root, v, v.SettingIndex("Fjord"), growth);
            growth.Commit();
            SetUpUnderground(root, v, terrain, dark);
        }

        const int UnderLandMarginSamples = 10;      // the car let through the terrain 20 m either side

        /// <summary>Whether the land's surface is over the road: a buried tunnel, or a tube the land
        /// buries, bore and all (the Neon Tube's).</summary>
        static bool UnderLand(View v, int i)
        {
            if (v.Section[i] == TrackData.SectionTunnel) return Buried(v, i);
            if (v.Section[i] != TrackData.SectionTube) return false;
            Vector3 axis = v.Centre[i] + v.Up[i] * v.TubePivot[i];
            return Land(axis.x, axis.z) >= axis.y + v.TubeRadius[i] + BoreBeyondM + 1.5f;
        }

        /// <summary>The scene's Underground: the dark stretches, and every run of road under the
        /// land, where the car must be let through the terrain's collider, solid under its surface.</summary>
        static void SetUpUnderground(GameObject root, View v, Terrain terrain, List<Vector2Int> dark)
        {
            var buried = new List<Vector2Int>();
            for (int i = 0; i < v.N; i++)
            {
                if (!UnderLand(v, i)) continue;
                int first = i;
                while (i + 1 < v.N && UnderLand(v, i + 1)) i++;
                buried.Add(new Vector2Int(Mathf.Max(first - UnderLandMarginSamples, 0), Mathf.Min(i + UnderLandMarginSamples, v.N - 1)));
            }
            if (buried.Count == 0 && dark.Count == 0) return;
            var underground = new SerializedObject(root.AddComponent<Underground>());
            foreach (var (name, ranges) in new[] { ("stretches", dark), ("buried", buried) })
            {
                SerializedProperty list = underground.FindProperty(name);
                list.arraySize = ranges.Count;
                for (int k = 0; k < ranges.Count; k++) list.GetArrayElementAtIndex(k).vector2IntValue = ranges[k];
            }
            underground.FindProperty("ground").objectReferenceValue = terrain.GetComponent<TerrainCollider>();
            underground.ApplyModifiedPropertiesWithoutUndo();
            Debug.Log($"Underground: {buried.Count} runs of road under the land ({string.Join(", ", buried)}), {dark.Count} dark.");
        }

        /// <summary>The ground a setting stands on, a layer of the terrain: GroundLayers' index.</summary>
        static int GroundOf(string setting) => setting switch
        {
            "Spaceport" => SandLayer,
            "Glass City" => ConcreteLayer,
            _ => GrassLayer,
        };

        /// <summary>How far from its road a setting's own ground reaches, fading to grass between
        /// the two: Glass City's concrete out to its furthest towers.</summary>
        static (float from, float to) GroundReach(string setting) =>
            setting == "Glass City" ? (CityReachM - 150f, CityReachM + 50f) : (SandNearM, SandFarM);

        /// <summary>A camera for -shots to look from (ImaginaryTrack's views), framed as far as the
        /// layout allows as the setting's concept render is.</summary>
        static void AddView(GameObject root, string name, Vector3 from, Vector3 at)
        {
            Transform views = root.transform.Find(ViewsName);
            if (views == null)
            {
                views = new GameObject(ViewsName).transform;
                views.SetParent(root.transform, false);
            }
            var view = new GameObject(name).transform;
            view.SetParent(views, false);
            view.SetPositionAndRotation(from, Quaternion.LookRotation(at - from));
        }

        // Four layers at most: URP's terrain shader takes four to a pass, and a fifth draws the
        // whole terrain a second time. The bay's shore is sand, as the Spaceport's ground is.
        static readonly Surface[] GroundLayers = { Surface.Grass, Surface.Sand, Surface.Concrete, Surface.Rock };
        const int GrassLayer = 0, SandLayer = 1, ConcreteLayer = 2, RockLayer = 3;
        const float RockFromDeg = 32f, RockFullDeg = 45f;   // grass this steep turns to rock

        // ------------------------------------------------------------------ ground

        /// <summary>Height of the land before the road is laid on it: flat, but for the Spaceport's
        /// bay, the Neon Tube's ridge, the Underwater Tube's lake in its ring of hills and the
        /// Fjord's water between its walls.</summary>
        static float Land(float x, float z)
        {
            if (InLake(x, z)) return LakeBed(x, z);
            float fjord = FjordLand(x, z, out bool water);
            if (water) return fjord;
            float bay = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(BayWestM - 200f, BayWestM, x));
            float seaward = ShoreLine(x) - z;
            float sea = Mathf.Lerp(0.3f, SeabedY, Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-20f, 140f, seaward)));
            return Mathf.Lerp(0f, Mathf.Min(0f, sea), bay * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-60f, 0f, seaward)))
                   + Mathf.Max(Mathf.Max(Ridge(x, z), LakeHills(x, z)), fjord);
        }

        static float ShoreLine(float x) => ShoreZ + 30f * Mathf.Sin(x / 240f);

        static Terrain Ground(GameObject root, View v, string dataPath, PhysicsMaterial grass)
        {
            float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;
            foreach (Vector3 p in v.Centre)
            {
                minX = Mathf.Min(minX, p.x); maxX = Mathf.Max(maxX, p.x);
                minZ = Mathf.Min(minZ, p.z); maxZ = Mathf.Max(maxZ, p.z);
            }
            var origin = new Vector3(minX - TerrainMarginM, TerrainBaseY, minZ - TerrainMarginM);
            var size = new Vector3(maxX - minX + 2f * TerrainMarginM, TerrainHeightM, maxZ - minZ + 2f * TerrainMarginM);

            // The road on the ground, the tunnels the land buries and the tubes, indexed by cell.
            var cells = new Dictionary<(int, int), List<int>>();
            (int, int) Cell(float x, float z) => (Mathf.FloorToInt(x / CellM), Mathf.FloorToInt(z / CellM));
            var buried = new bool[v.N];
            for (int i = 0; i < v.N; i++)
            {
                if (v.Air(i)) continue;
                bool tube = v.Section[i] == TrackData.SectionTube;
                buried[i] = Buried(v, i);
                if (!tube && !buried[i] && !OnGround(v, i)) continue;
                Vector3 at = tube ? v.Centre[i] + v.Up[i] * v.TubePivot[i] : v.Centre[i];
                var key = Cell(at.x, at.z);
                if (!cells.TryGetValue(key, out var list)) cells[key] = list = new List<int>();
                list.Add(i);
            }

            var heights = new float[TerrainResolution, TerrainResolution];
            for (int j = 0; j < TerrainResolution; j++)
            for (int i = 0; i < TerrainResolution; i++)
            {
                float x = origin.x + size.x * i / (TerrainResolution - 1);
                float z = origin.z + size.z * j / (TerrainResolution - 1);
                float h = Land(x, z);
                var (cx, cz) = Cell(x, z);
                float bestWeight = 0f, nearest = float.MaxValue, roadHeight = 0f, floor = float.MaxValue, tunnelFloor = float.MaxValue;
                for (int dz = -1; dz <= 1; dz++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (!cells.TryGetValue((cx + dx, cz + dz), out var list)) continue;
                    foreach (int k in list)
                    {
                        if (v.Section[k] == TrackData.SectionTube)
                        {
                            // Under a tube: down to just below its lowest point, so it is not buried,
                            // unless the land is high enough to bury its bore (the Neon Tube's ridge).
                            Vector3 axis = v.Centre[k] + v.Up[k] * v.TubePivot[k];
                            float da = Mathf.Sqrt((axis.x - x) * (axis.x - x) + (axis.z - z) * (axis.z - z));
                            if (da < v.TubeRadius[k] + 2f && h < axis.y + v.TubeRadius[k] + BoreBeyondM + 1.5f)
                                floor = Mathf.Min(floor, axis.y - v.TubeRadius[k] - TubeFloorClearM);
                            continue;
                        }
                        float d = Mathf.Sqrt((v.Centre[k].x - x) * (v.Centre[k].x - x) + (v.Centre[k].z - z) * (v.Centre[k].z - z));
                        if (buried[k])
                        {
                            if (d < Mathf.Max(v.WidthLeft[k], v.WidthRight[k]) + ImaginaryTrackBuilder.TunnelWallGapM + 1f)
                                tunnelFloor = Mathf.Min(tunnelFloor, v.Centre[k].y);
                            continue;
                        }
                        float half = Mathf.Max(v.WidthLeft[k], v.WidthRight[k]) + FlatBeyondM;
                        float weight = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(half, half + BlendM, d));
                        // The nearest of the samples it lies flat under: on a climb, a sample 10 m along
                        // is a metre higher, and the land stood through the road.
                        if (weight > bestWeight || weight == bestWeight && weight > 0f && d < nearest)
                        {
                            bestWeight = weight;
                            nearest = d;
                            roadHeight = v.Centre[k].y - UnderRoadM;
                        }
                    }
                }
                h = Mathf.Lerp(h, roadHeight, bestWeight) - FjordWallSink(x, z);
                if (floor < float.MaxValue) h = Mathf.Min(h, floor);
                // Nothing between a buried tunnel's floor and a metre over its roof: near its mouth,
                // where the hill is lower than that, the tunnel stands in a cutting.
                if (tunnelFloor < float.MaxValue && h > tunnelFloor - UnderRoadM && h < tunnelFloor + ImaginaryTrackBuilder.TunnelHeightM + 1f)
                    h = tunnelFloor - UnderRoadM;
                heights[j, i] = Mathf.Clamp01((h - origin.y) / size.y);
            }

            var data = new TerrainData { heightmapResolution = TerrainResolution, size = size };
            data.SetHeights(0, 0, heights);
            data.enableHolesTextureCompression = false;     // a hole is a whole cell, edges and all
            data.SetHoles(0, 0, Holes(v, origin, size, heights, out bool[] opening));
            data.terrainLayers = Array.ConvertAll(GroundLayers, GroundBuilder.EnsureLayer);
            AssetDatabase.DeleteAsset(dataPath);
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(dataPath));
            AssetDatabase.CreateAsset(data, dataPath);
            Paint(data, origin, v);
            EditorUtility.SetDirty(data);
            AssetDatabase.SaveAssets();

            GameObject go = Terrain.CreateTerrainGameObject(data);
            go.name = "Ground";
            go.transform.SetParent(root.transform, false);
            go.transform.position = origin;
            go.GetComponent<TerrainCollider>().sharedMaterial = grass;
            var terrain = go.GetComponent<Terrain>();
            terrain.materialTemplate = GroundBuilder.EnsureMaterial();
            terrain.heightmapPixelError = 5f;
            terrain.basemapDistance = 1000f;
            terrain.drawInstanced = true;
            terrain.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

            Portals(root, v, origin, size, heights, opening);
            Sea(root, origin, size);
            return terrain;
        }

        // ------------------------------------------------------------------ portals

        const int PortalReachSamples = 3;       // a tunnel's inside goes on this far past its ends
        const int PortalBeyondSamples = 2;      // a portal runs this far past its holes, along the road
        const int PortalSubCells = 6;
        const float PortalBesideM = 3.5f, PortalOverTubeM = 3f;

        /// <summary>
        /// Holes in the terrain wherever its surface runs through a tunnel's inside, the hillside at
        /// the mouth of a buried tunnel. A heightfield can only go from the cutting's floor up over
        /// the roof in one step, and that step stands across the opening; at the lake's cliffs it
        /// stands across the tube's end. The inside is the tunnel's walls, floor and roof, tested
        /// PortalReachSamples past its ends, where a tube's road runs on into it. Each cell is
        /// tested in PortalSubCells by PortalSubCells parts, as the step can be steeper than the
        /// tunnel is tall. Returns the holes as SetHoles takes them, true for land, and the samples
        /// whose inside a hole was cut through.
        /// </summary>
        static bool[,] Holes(View v, Vector3 origin, Vector3 size, float[,] heights, out bool[] opening)
        {
            int cells = TerrainResolution - 1;
            float dx = size.x / cells, dz = size.z / cells;
            float Height(int i, int j) => origin.y + heights[j, i] * size.y;
            var solid = new bool[cells, cells];
            for (int j = 0; j < cells; j++) for (int i = 0; i < cells; i++) solid[j, i] = true;
            opening = new bool[v.N];
            float slab = Vector3.Distance(v.Centre[0], v.Centre[1]) * 0.5f + 0.05f;
            for (int k = 0; k < v.N; k++)
            {
                int t = NearestTunnel(v, k);
                if (t < 0 || v.Air(k)) continue;
                Vector3 c = v.Centre[k], across = Level(v.Right[k]), along = Level(v.Forward[k]);
                float half = Mathf.Max(v.WidthLeft[t], v.WidthRight[t]) + ImaginaryTrackBuilder.TunnelWallGapM;
                float floor = c.y + 0.1f, roof = c.y + ImaginaryTrackBuilder.TunnelHeightM - 0.1f;
                float reach = half + slab + 4f;
                int i0 = Mathf.Max(Mathf.FloorToInt((c.x - reach - origin.x) / dx), 0), i1 = Mathf.Min(Mathf.CeilToInt((c.x + reach - origin.x) / dx), cells - 1);
                int j0 = Mathf.Max(Mathf.FloorToInt((c.z - reach - origin.z) / dz), 0), j1 = Mathf.Min(Mathf.CeilToInt((c.z + reach - origin.z) / dz), cells - 1);
                for (int j = j0; j <= j1; j++)
                for (int i = i0; i <= i1; i++)
                {
                    float h00 = Height(i, j), h10 = Height(i + 1, j), h01 = Height(i, j + 1), h11 = Height(i + 1, j + 1);
                    if (Mathf.Max(Mathf.Max(h00, h10), Mathf.Max(h01, h11)) <= floor || Mathf.Min(Mathf.Min(h00, h10), Mathf.Min(h01, h11)) >= roof) continue;
                    float At(float fx, float fz) => Mathf.Lerp(Mathf.Lerp(h00, h10, fx), Mathf.Lerp(h01, h11, fx), fz);
                    bool crosses = false;
                    for (int b = 0; b < PortalSubCells && !crosses; b++)
                    for (int a = 0; a < PortalSubCells && !crosses; a++)
                    {
                        float px = origin.x + (i + (a + 0.5f) / PortalSubCells) * dx - c.x;
                        float pz = origin.z + (j + (b + 0.5f) / PortalSubCells) * dz - c.z;
                        if (Mathf.Abs(px * across.x + pz * across.z) >= half || Mathf.Abs(px * along.x + pz * along.z) >= slab) continue;
                        float fx0 = a / (float)PortalSubCells, fx1 = (a + 1f) / PortalSubCells, fz0 = b / (float)PortalSubCells, fz1 = (b + 1f) / PortalSubCells;
                        float s00 = At(fx0, fz0), s10 = At(fx1, fz0), s01 = At(fx0, fz1), s11 = At(fx1, fz1);
                        crosses = Mathf.Max(Mathf.Max(s00, s10), Mathf.Max(s01, s11)) > floor && Mathf.Min(Mathf.Min(s00, s10), Mathf.Min(s01, s11)) < roof;
                    }
                    if (!crosses) continue;
                    solid[j, i] = false;
                    opening[k] = true;
                }
            }
            return solid;
        }

        /// <summary>The tunnel sample whose inside sample k's is: its own, or the nearest tunnel's
        /// within PortalReachSamples; -1 if none.</summary>
        static int NearestTunnel(View v, int k)
        {
            for (int d = 0; d <= PortalReachSamples; d++)
            {
                if (k - d >= 0 && v.Section[k - d] == TrackData.SectionTunnel) return k - d;
                if (k + d < v.N && v.Section[k + d] == TrackData.SectionTunnel) return k + d;
            }
            return -1;
        }

        static Vector3 Level(Vector3 a) => new Vector3(a.x, 0f, a.z).normalized;

        /// <summary>
        /// A concrete portal over each run of holes: a block round the tunnel from PortalBeyondSamples
        /// before the run to as many after it, PortalBesideM wider than the tunnel each side, or past
        /// the tube's bore where a tube meets it, and from under the lowest land it covers to over
        /// the highest, open where the tunnel runs through. It hides the hole's edges and, at the
        /// lake, closes the tube's end round the tunnel.
        /// </summary>
        static void Portals(GameObject root, View v, Vector3 origin, Vector3 size, float[,] heights, bool[] opening)
        {
            int cells = TerrainResolution - 1;
            float dx = size.x / cells, dz = size.z / cells;
            var vertices = new List<Vector3>();
            var triangles = new List<int>();
            var runs = new List<string>();
            for (int k = 0; k < v.N; k++)
            {
                if (!opening[k]) continue;
                int last = k;
                for (int next = k + 1; next < v.N && next <= last + PortalReachSamples + 1; next++) if (opening[next]) last = next;
                int from = Mathf.Max(k - PortalBeyondSamples, 0), to = Mathf.Min(last + PortalBeyondSamples, v.N - 1);
                int t = NearestTunnel(v, (k + last) / 2);
                if (t < 0) t = NearestTunnel(v, k);
                float half = Mathf.Max(v.WidthLeft[t], v.WidthRight[t]) + ImaginaryTrackBuilder.TunnelWallGapM;
                float width = half + PortalBesideM;
                for (int i = Mathf.Max(from - 3, 0); i <= Mathf.Min(to + 3, v.N - 1); i++)
                    if (v.Section[i] == TrackData.SectionTube) width = Mathf.Max(width, v.TubeRadius[i] + BoreBeyondM + PortalOverTubeM);

                // The land the block stands in, from its lowest to its highest over its footprint.
                int middle = (from + to) / 2;
                Vector3 c = v.Centre[middle], across = Level(v.Right[middle]), along = Level(v.Forward[middle]);
                float start = Vector3.Dot(v.Centre[from] - c, along) - 1f, end = Vector3.Dot(v.Centre[to] - c, along) + 1f;
                float reach = width + Mathf.Max(-start, end);
                float bottom = float.MaxValue, top = float.MinValue;
                for (int j = Mathf.Max(Mathf.FloorToInt((c.z - reach - origin.z) / dz), 0); j <= Mathf.Min(Mathf.CeilToInt((c.z + reach - origin.z) / dz), cells); j++)
                for (int i = Mathf.Max(Mathf.FloorToInt((c.x - reach - origin.x) / dx), 0); i <= Mathf.Min(Mathf.CeilToInt((c.x + reach - origin.x) / dx), cells); i++)
                {
                    float px = origin.x + i * dx - c.x, pz = origin.z + j * dz - c.z;
                    float u = px * across.x + pz * across.z, w = px * along.x + pz * along.z;
                    if (Mathf.Abs(u) > width || w < start || w > end) continue;
                    float h = origin.y + heights[j, i] * size.y;
                    bottom = Mathf.Min(bottom, h);
                    top = Mathf.Max(top, h);
                }
                Portal(vertices, triangles, v, from, to, half, width, bottom - 0.5f, top + 0.3f);
                runs.Add($"{from}-{to} ({top - bottom:0} m of land)");
                k = last;
            }
            if (runs.Count == 0) return;
            var material = AssetDatabase.LoadAssetAtPath<Material>(ImaginaryTrackBuilder.ConcreteMaterialPath);
            ImaginaryTrackBuilder.AddMesh("Portals", root, vertices, triangles, material);
            Debug.Log($"Portals: {runs.Count}, over the holes in the land at samples {string.Join(", ", runs)}.");
        }

        /// <summary>A block from sample first to last, width each side of the road and from bottom
        /// to top, open through the middle as the tunnel is, a little wider than its walls so they
        /// stand in front of it, and from under the road slab to over the roof.</summary>
        static void Portal(List<Vector3> vertices, List<int> triangles, View v, int first, int last,
                           float half, float width, float bottom, float top)
        {
            Vector3[] Outline(int k, float w, float low, float high)
            {
                Vector3 c = v.Centre[k], r = Level(v.Right[k]);
                Vector3 P(float u, float y) => new Vector3(c.x + r.x * u, y, c.z + r.z * u);
                return new[] { P(-w, low), P(-w, high), P(w, high), P(w, low), P(-w, low) };
            }
            Vector3[] Inner(int k) => Outline(k, half + 0.03f, v.Centre[k].y - 0.45f, v.Centre[k].y + ImaginaryTrackBuilder.TunnelHeightM + 0.03f);
            Vector3[] Outer(int k) => Outline(k, width, bottom, top);
            ImaginaryTrackBuilder.Extrude(vertices, triangles, new List<Vector3[]> { Outer(first), Outer(last) });
            ImaginaryTrackBuilder.Extrude(vertices, triangles, new List<Vector3[]> { Inner(first), Inner(last) });
            ImaginaryTrackBuilder.Extrude(vertices, triangles, new List<Vector3[]> { Inner(first), Outer(first) });
            ImaginaryTrackBuilder.Extrude(vertices, triangles, new List<Vector3[]> { Inner(last), Outer(last) });
        }

        static bool OnGround(View v, int i)
        {
            byte s = v.Section[i];
            return (s == TrackData.SectionRoad || s == TrackData.SectionTunnel || s == TrackData.SectionWall)
                   && v.Centre[i].y - Land(v.Centre[i].x, v.Centre[i].z) < RoadOnGroundBelowM && !Buried(v, i);
        }

        /// <summary>A tunnel the land is high enough to go over, roof and all.</summary>
        static bool Buried(View v, int i) => v.Section[i] == TrackData.SectionTunnel
            && Land(v.Centre[i].x, v.Centre[i].z) > v.Centre[i].y + ImaginaryTrackBuilder.TunnelHeightM + 1f;

        /// <summary>
        /// Each setting's own ground round its stretch of the lap (GroundOf: the Spaceport's sand,
        /// Glass City's concrete with lawns in it, grass elsewhere), fading to grass as GroundReach
        /// has it, sand where the land meets the bay and under the lake, grass over the Neon Tube's
        /// ridge and rock where grass would be steep. Which setting's road is nearest is worked out on a coarse
        /// grid and blended up.
        /// </summary>
        static void Paint(TerrainData data, Vector3 origin, View v)
        {
            Vector3 size = data.size;
            int layers = GroundLayers.Length;
            var coarse = new float[CoarseGround + 1, CoarseGround + 1, layers];
            for (int j = 0; j <= CoarseGround; j++)
            for (int i = 0; i <= CoarseGround; i++)
            {
                float x = origin.x + size.x * i / CoarseGround, z = origin.z + size.z * j / CoarseGround;
                float nearest = float.MaxValue;
                int near = -1;
                for (int k = 0; k < v.N; k += SettingSampleEvery)
                {
                    float d = (v.Centre[k].x - x) * (v.Centre[k].x - x) + (v.Centre[k].z - z) * (v.Centre[k].z - z);
                    if (d < nearest) { nearest = d; near = k; }
                }
                string setting = v.Settings[v.Setting[near]];
                int layer = GroundOf(setting);
                var (from, to) = GroundReach(setting);
                float own = layer == GrassLayer ? 0f : 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(from, to, Mathf.Sqrt(nearest)));
                coarse[j, i, GrassLayer] = 1f - own;
                if (layer != GrassLayer) coarse[j, i, layer] = own;
            }

            data.alphamapResolution = AlphamapResolution;
            int res = AlphamapResolution;
            var maps = new float[res, res, layers];
            for (int j = 0; j < res; j++)
            for (int i = 0; i < res; i++)
            {
                float u = (i + 0.5f) / res * CoarseGround, w = (j + 0.5f) / res * CoarseGround;
                int i0 = Mathf.Min((int)u, CoarseGround - 1), j0 = Mathf.Min((int)w, CoarseGround - 1);
                float fu = u - i0, fw = w - j0;
                float x = origin.x + size.x * (i + 0.5f) / res, z = origin.z + size.z * (j + 0.5f) / res;
                float land = Land(x, z);
                // Sand where the land meets the bay, and on the lake's bed up to its shore.
                float beach = land < 0.25f && x > BayWestM - 200f && ShoreLine(x) - z > -60f
                              || InLake(x, z) && land < LakeLevelY ? 1f : 0f;
                for (int l = 0; l < layers; l++)
                {
                    float value = Mathf.Lerp(Mathf.Lerp(coarse[j0, i0, l], coarse[j0, i0 + 1, l], fu),
                                             Mathf.Lerp(coarse[j0 + 1, i0, l], coarse[j0 + 1, i0 + 1, l], fu), fw);
                    maps[j, i, l] = value * (1f - beach);
                }
                maps[j, i, SandLayer] += beach;
                // Grass over the ridge, whose tunnel is Glass City's road: not the city's concrete.
                float hill = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(1f, 6f, Ridge(x, z)));
                for (int l = 0; l < layers; l++)
                {
                    if (l == GrassLayer || hill <= 0f) continue;
                    maps[j, i, GrassLayer] += maps[j, i, l] * hill;
                    maps[j, i, l] *= 1f - hill;
                }
                // Glass City's lawns, grass where its concrete would be.
                if (maps[j, i, ConcreteLayer] > 0f && Lawn(x, z))
                {
                    maps[j, i, GrassLayer] += maps[j, i, ConcreteLayer];
                    maps[j, i, ConcreteLayer] = 0f;
                }
                // Rock for grass where the land is steep: the ridge's steepest flanks and cuttings.
                float steep = data.GetSteepness((i + 0.5f) / res, (j + 0.5f) / res);
                float rock = maps[j, i, GrassLayer] * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(RockFromDeg, RockFullDeg, steep));
                maps[j, i, GrassLayer] -= rock;
                maps[j, i, RockLayer] += rock;
                // The Fjord's walls, rock from a gentler slope up high: on a wall the steepness
                // read off the coarser alphamap flickers, and grass and rock striped it.
                if (_fjord != null && FjordLand(x, z, out bool underWater) > 40f && !underWater)
                {
                    float wall = maps[j, i, GrassLayer] * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(16f, 26f, steep));
                    maps[j, i, GrassLayer] -= wall;
                    maps[j, i, RockLayer] += wall;
                }
            }
            data.SetAlphamaps(0, 0, maps);
        }

        const float LawnBlockM = 80f, LawnInsetM = 8f, LawnShare = 0.3f;

        /// <summary>Whether (x, z) is on a lawn: LawnShare of the LawnBlockM blocks the ground is
        /// cut into, each lawn LawnInsetM in from its block's edges.</summary>
        static bool Lawn(float x, float z)
        {
            int bx = Mathf.FloorToInt(x / LawnBlockM), bz = Mathf.FloorToInt(z / LawnBlockM);
            float u = x - bx * LawnBlockM, w = z - bz * LawnBlockM;
            if (u < LawnInsetM || u > LawnBlockM - LawnInsetM || w < LawnInsetM || w > LawnBlockM - LawnInsetM) return false;
            return Hash(bx, bz) < LawnShare;
        }

        /// <summary>A number in [0, 1) that is the same for the same two integers.</summary>
        static float Hash(int a, int b)
        {
            unchecked
            {
                uint h = (uint)(a * 73856093) ^ (uint)(b * 19349663);
                h ^= h >> 13;
                h *= 0x5bd1e995;
                h ^= h >> 15;
                return (h & 0xffffff) / (float)0x1000000;
            }
        }

        /// <summary>The bay: a flat sea from the Spaceport's shore out to the terrain's edges.</summary>
        static void Sea(GameObject root, Vector3 origin, Vector3 size)
        {
            float x0 = BayWestM - 200f, x1 = origin.x + size.x, z0 = origin.z, z1 = ShoreZ + 40f;
            var sea = GameObject.CreatePrimitive(PrimitiveType.Quad);
            sea.name = "Sea";
            UnityEngine.Object.DestroyImmediate(sea.GetComponent<Collider>());
            sea.transform.SetParent(root.transform, false);
            sea.transform.SetPositionAndRotation(new Vector3((x0 + x1) * 0.5f, SeaLevelY, (z0 + z1) * 0.5f), Quaternion.Euler(90f, 0f, 0f));
            sea.transform.localScale = new Vector3(x1 - x0, z1 - z0, 1f);
            var material = AssetDatabase.LoadAssetAtPath<Material>(GroundBuilder.SeaMaterialPath);
            if (material == null)
            {
                material = new Material(Shader.Find("Universal Render Pipeline/Lit"));
                material.SetColor("_BaseColor", new Color(0.07f, 0.24f, 0.32f));
                material.SetFloat("_Smoothness", 0.92f);
                AssetDatabase.CreateAsset(material, GroundBuilder.SeaMaterialPath);
            }
            var renderer = sea.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        }

        // ------------------------------------------------------------------ Spaceport

        /// <summary>
        /// The Spaceport, after its concept: a launch site on a sandy coast at golden hour. North
        /// of the start straight two launch complexes, each a lattice tower with a stainless rocket
        /// at its service arm, a farm of white spherical tanks and two white hangars facing the
        /// road, all on concrete pads; the bay to the south. The Curl in a white shell on white
        /// columns, every edge of the Spaceport's road lit cyan, and a gantry over the start.
        /// </summary>
        static void Spaceport(GameObject root, View v, int setting)
        {
            var parent = new GameObject("Spaceport");
            parent.transform.SetParent(root.transform, false);

            // Concrete pads under each group, then the groups.
            var pads = new List<Vector3>();
            var padTriangles = new List<int>();
            // Box centres its width on the edge it is given: an edge through the pad's middle.
            void Pad(float cx, float cz, float sx, float sz) =>
                ImaginaryTrackBuilder.Box(pads, padTriangles, new Vector3(cx - sx * 0.5f, 0f, cz), new Vector3(cx + sx * 0.5f, 0f, cz),
                                          Vector3.forward * sz, Vector3.up * 0.3f);
            Pad(430f, 330f, 70f, 90f);
            Pad(130f, 700f, 60f, 80f);
            Pad(676f, 263f, 110f, 100f);
            Pad(150f, 175f, 130f, 90f);
            Pad(300f, 185f, 130f, 90f);
            ImaginaryTrackBuilder.AddMesh("Pads", parent, pads, padTriangles, StructureModels.Named("Concrete"));

            Place(parent, "launch_tower", new Vector3(430f, 0.3f, 330f), 0f, 1f);
            Place(parent, "rocket", new Vector3(430f, 0.3f, 303.5f), 0f, 1f);
            Place(parent, "launch_tower", new Vector3(130f, 0.3f, 700f), 0f, 0.85f);
            Place(parent, "rocket", new Vector3(130f, 0.3f, 677.5f), 0f, 0.85f);
            foreach (var (x, z) in new[] { (650f, 240f), (676f, 262f), (702f, 240f), (650f, 286f) })
                Place(parent, "fuel_tank", new Vector3(x, 0.3f, z), 0f, 1f);
            Place(parent, "spaceport_hangar", new Vector3(150f, 0.3f, 175f), 0f, 1f);
            Place(parent, "spaceport_hangar", new Vector3(300f, 0.3f, 185f), 0f, 0.8f);

            CurlShell(parent, v);
            EdgeGlow(parent, v, setting);
            StartGantry(parent, v);

            // The concept has a hangar and a launch tower on one side and the Curl on the other;
            // here they are 600 m apart, so two views: the launch site from the start straight,
            // and the Curl from its open side, into its road, the sun low on the left.
            AddView(root, "spaceport", new Vector3(330f, 1.8f, 30f), new Vector3(356f, 20f, 329f));
            AddView(root, "spaceport-curl", new Vector3(750f, 1.7f, -142f), new Vector3(768f, 6.5f, -188f));
        }

        static void Place(GameObject parent, string model, Vector3 at, float yawDegrees, float scale)
        {
            var go = (GameObject)PrefabUtility.InstantiatePrefab(StructureModels.BlenderModel(model));
            go.transform.SetParent(parent.transform, false);
            go.transform.SetPositionAndRotation(at, Quaternion.Euler(0f, yawDegrees, 0f));
            go.transform.localScale = Vector3.one * scale;
            GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.BatchingStatic);
        }

        /// <summary>The Curl as the concept has it: a white shell 1.2 m deep under its road, and
        /// white columns from the ground to it where its road still faces up.</summary>
        static void CurlShell(GameObject parent, View v)
        {
            var vertices = new List<Vector3>();
            var triangles = new List<int>();
            var rings = new List<Vector3[]>();
            int first = -1, last = -1;
            for (int i = 0; i < v.N; i++)
                if (v.Section[i] == TrackData.SectionCurl) { if (first < 0) first = i; last = i; }
            if (first < 0) return;
            for (int i = Mathf.Max(first - 3, 0); i <= last; i++)
            {
                Vector3 l = v.Centre[i] - v.Right[i] * (v.WidthLeft[i] + 0.2f), r = v.Centre[i] + v.Right[i] * (v.WidthRight[i] + 0.2f);
                Vector3 top = -v.Up[i] * 0.35f, bottom = -v.Up[i] * 1.6f;
                rings.Add(new[] { l + top, l + bottom, r + bottom, r + top, l + top });
            }
            ImaginaryTrackBuilder.Extrude(vertices, triangles, rings);
            for (int i = first; i <= last; i += 2)
            {
                if (v.Up[i].y < 0.3f) continue;
                float top = v.Centre[i].y - 1.6f;
                if (top < 2f) continue;
                Vector3 foot = new Vector3(v.Centre[i].x, 0f, v.Centre[i].z);
                Vector3 across = new Vector3(v.Right[i].x, 0f, v.Right[i].z).normalized * 1.6f;
                Vector3 along = new Vector3(v.Forward[i].x, 0f, v.Forward[i].z).normalized * 1.6f;
                ImaginaryTrackBuilder.Box(vertices, triangles, foot - along * 0.5f, foot - along * 0.5f + Vector3.up * top, across, along);
            }
            ImaginaryTrackBuilder.AddMesh("Curl Shell", parent, vertices, triangles, StructureModels.Named("White"));
        }

        /// <summary>A cyan light along both edges of the Spaceport's road, just outside its white
        /// lines, as the concept's road has.</summary>
        static void EdgeGlow(GameObject parent, View v, int setting)
        {
            var vertices = new List<Vector3>();
            var triangles = new List<int>();
            for (int i = 0; i < v.N; i++)
            {
                int j = (i + 1) % v.N;
                if (v.Setting[i] != setting || v.Air(i) || v.Air(j)) continue;
                foreach (int side in new[] { -1, 1 })
                {
                    float wi = side < 0 ? v.WidthLeft[i] : v.WidthRight[i], wj = side < 0 ? v.WidthLeft[j] : v.WidthRight[j];
                    Vector3 Edge(int k, float w, float inset) => v.Centre[k] + v.Right[k] * side * (w - inset) + v.Up[k] * 0.03f;
                    // Both windings, each on its own vertices: the strip is seen from above on the road
                    // and from below on a ceiling. Sharing them, the two faces' normals cancelled to
                    // zero, lighting them gave NaN, and bloom spread it over the screen as white.
                    var quad = new[] { Edge(i, wi, 0.2f), Edge(i, wi, 0.05f), Edge(j, wj, 0.05f), Edge(j, wj, 0.2f) };
                    int b = vertices.Count;
                    vertices.AddRange(quad);
                    triangles.AddRange(new[] { b, b + 1, b + 2, b, b + 2, b + 3 });
                    b = vertices.Count;
                    vertices.AddRange(quad);
                    triangles.AddRange(new[] { b, b + 2, b + 1, b, b + 3, b + 2 });
                }
            }
            GameObject strip = ImaginaryTrackBuilder.AddMesh("Edge Glow", parent, vertices, triangles, EnsureGlow(EdgeGlowPath, new Color(0.2f, 0.85f, 1f), 3f));
            strip.GetComponent<MeshRenderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        }

        /// <summary>A white gantry over the start line, a cyan light along its beam.</summary>
        static void StartGantry(GameObject parent, View v)
        {
            var vertices = new List<Vector3>();
            var triangles = new List<int>();
            Vector3 c = v.Centre[0], r = v.Right[0], f = v.Forward[0], up = v.Up[0];
            float half = Mathf.Max(v.WidthLeft[0], v.WidthRight[0]) + 1.6f;
            foreach (int side in new[] { -1, 1 })
            {
                Vector3 foot = c + r * side * half - r * 0.6f - f * 0.6f - up * 0.4f;
                ImaginaryTrackBuilder.Box(vertices, triangles, foot, foot + up * 9.4f, r * 1.2f, f * 1.2f);
            }
            Vector3 beam = c - r * (half + 0.6f) + up * 8f - f * 0.6f;
            ImaginaryTrackBuilder.Box(vertices, triangles, beam, beam + r * 2f * (half + 0.6f), up * 1.6f, f * 1.2f);
            ImaginaryTrackBuilder.AddMesh("Start Gantry", parent, vertices, triangles, StructureModels.Named("White"));

            var glowVertices = new List<Vector3>();
            var glowTriangles = new List<int>();
            Vector3 under = c - r * half + up * 7.15f - f * 0.4f;
            ImaginaryTrackBuilder.Box(glowVertices, glowTriangles, under, under + r * 2f * half, up * 0.2f, f * 0.8f);
            GameObject light = ImaginaryTrackBuilder.AddMesh("Start Light", parent, glowVertices, glowTriangles, EnsureGlow(EdgeGlowPath, new Color(0.2f, 0.85f, 1f), 3f));
            light.GetComponent<MeshRenderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        }

        // ------------------------------------------------------------------ Glass City

        const string ArtFolder = "Assets/Art/Imaginary";
        const string TubeGlassPath = "Assets/Materials/TubeGlass.mat";
        const float CityReachM = 850f, TowerClearM = 50f, OtherSettingClearM = 260f, TowerGridM = 95f;
        const float OwnGroundM = 40f;       // a tower this much nearer its own road than any other's
        const int TowerSides = 24;
        const float TowerLevelM = 8f;
        const float TreeReachM = 450f, TreeClearM = 18f, TreeGridM = 14f;

        /// <summary>
        /// Glass City, after its concept: towers of glass between white floor slabs round the tube,
        /// round, rounded-square and squarish in plan, some twisting or tapering as they rise and
        /// taller the further from the road, on concrete with lawns and trees in it; the tube
        /// itself glass over its white ribs, a ring of cyan light every 14 m. The tube runs at
        /// street level here, where the concept raised it on columns: no setting moves the road
        /// (stage 5).
        /// </summary>
        static void GlassCity(GameObject root, View v, int setting, SceneryBuilder.Growth growth)
        {
            var parent = new GameObject("Glass City");
            parent.transform.SetParent(root.transform, false);

            // Where the city is: within CityReachM of its road, clear of every road by TowerClearM
            // and of the other settings' roads by OtherSettingClearM.
            var own = new List<Vector2>();
            var others = new List<Vector2>();
            var road = new List<Vector2>();
            for (int i = 0; i < v.N; i += 3)
            {
                var p = new Vector2(v.Centre[i].x, v.Centre[i].z);
                road.Add(p);
                (v.Setting[i] == setting ? own : others).Add(p);
            }
            for (int i = 0; i < v.N; i += 3)
                if (v.Section[i] == TrackData.SectionTube)
                {
                    Vector3 axis = v.Centre[i] + v.Up[i] * v.TubePivot[i];
                    road.Add(new Vector2(axis.x, axis.z));
                }
            Vector2 middle = Vector2.zero;
            foreach (Vector2 p in own) middle += p;
            middle /= Mathf.Max(own.Count, 1);
            float Nearest(List<Vector2> points, Vector2 q)
            {
                float best = float.MaxValue;
                foreach (Vector2 p in points) best = Mathf.Min(best, (p - q).sqrMagnitude);
                return Mathf.Sqrt(best);
            }

            var rng = new System.Random(3);
            float R(float a, float b) => a + (float)rng.NextDouble() * (b - a);
            var cool = (vertices: new List<Vector3>(), uvs: new List<Vector2>(), triangles: new List<int>());
            var warm = (vertices: new List<Vector3>(), uvs: new List<Vector2>(), triangles: new List<int>());
            var footprints = new List<(Vector2 at, float reach)>();
            for (float gx = middle.x - CityReachM; gx <= middle.x + CityReachM; gx += TowerGridM)
            for (float gz = middle.y - CityReachM; gz <= middle.y + CityReachM; gz += TowerGridM)
            {
                var at = new Vector2(gx + R(-25f, 25f), gz + R(-25f, 25f));
                float a = R(16f, 32f), b = R(16f, 32f);
                float fromCity = Nearest(own, at), fromOthers = Nearest(others, at);
                // Only on the city's own concrete: where the Spaceport's road is nearer, its sand.
                if (fromCity > CityReachM || Nearest(road, at) < TowerClearM + Mathf.Max(a, b)
                    || fromOthers < OtherSettingClearM || fromOthers < fromCity + OwnGroundM) continue;
                float height = R(50f, 160f) + (rng.NextDouble() < 0.35 ? R(0f, 260f) : 0f) + 0.08f * fromCity;
                float[] shapes = { 2f, 3f, 4f, 6f };
                float[] twists = { 0f, 0f, 0.6f, -0.8f };
                var target = rng.NextDouble() < 0.3 ? warm : cool;
                Tower(target.vertices, target.uvs, target.triangles, new Vector3(at.x, -0.5f, at.y), a, b, height + 0.5f,
                      twists[rng.Next(twists.Length)], R(0f, 0.3f), shapes[rng.Next(shapes.Length)], R(0f, 3f));
                footprints.Add((at, Mathf.Max(a, b)));
            }
            AddTextured("Towers", parent, cool, Facade("FacadeCool", new Color(0.12f, 0.2f, 0.26f), new Color(0.85f, 0.86f, 0.86f), 0.2f));
            AddTextured("Towers Warm", parent, warm, Facade("FacadeWarm", new Color(0.14f, 0.14f, 0.13f), new Color(0.92f, 0.9f, 0.85f), 0.16f));

            // Trees on the lawns that can be seen from the road, clear of it, the tube and the towers.
            string[] kinds = TreeModels.Names("broadleaf", 0, 1, 2, 3);
            int trees = 0;
            for (int bx = Mathf.FloorToInt((middle.x - CityReachM) / LawnBlockM); bx * LawnBlockM <= middle.x + CityReachM; bx++)
            for (int bz = Mathf.FloorToInt((middle.y - CityReachM) / LawnBlockM); bz * LawnBlockM <= middle.y + CityReachM; bz++)
            {
                if (Hash(bx, bz) >= LawnShare) continue;
                for (float u = LawnInsetM + 4f; u <= LawnBlockM - LawnInsetM - 4f; u += TreeGridM)
                for (float w = LawnInsetM + 4f; w <= LawnBlockM - LawnInsetM - 4f; w += TreeGridM)
                {
                    var at = new Vector2(bx * LawnBlockM + u + R(-3f, 3f), bz * LawnBlockM + w + R(-3f, 3f));
                    if (rng.NextDouble() < 0.4) continue;
                    float fromCity = Nearest(own, at);
                    if (fromCity > TreeReachM || Nearest(others, at) < fromCity + OwnGroundM || Nearest(road, at) < TreeClearM
                        || footprints.Exists(f => (f.at - at).magnitude < f.reach + 4f)) continue;
                    GameObject model = SceneryBuilder.Model(kinds[rng.Next(kinds.Length)]);
                    float scale = R(9f, 15f) / model.GetComponent<MeshFilter>().sharedMesh.bounds.size.y;
                    growth.Add(model, new Vector3(at.x, 0f, at.y), scale, R(0.85f, 1.15f), R(0f, Mathf.PI * 2f));
                    trees++;
                }
            }

            int rings = TubeGlass(parent, v, setting, EnsureGlow(EdgeGlowPath, new Color(0.2f, 0.85f, 1f), 3f), 7);
            // The concept looks down the tube from above, towers either side. And the way into the
            // ridge, to see its portal.
            AddView(root, "glass-city", new Vector3(800f, 30f, 300f), new Vector3(768f, 0f, 520f));
            int mouth = -1;
            for (int i = v.N - 1; i >= 0 && mouth < 0; i--)
                if (v.Setting[i] == setting && v.Section[i] == TrackData.SectionTunnel) mouth = i;
            while (mouth > 0 && v.Section[mouth - 1] == TrackData.SectionTunnel) mouth--;
            if (mouth >= 20 && mouth + 12 < v.N)
                AddView(root, "glass-city-tunnel", v.Centre[mouth - 18] + v.Up[mouth - 18] * 2.5f, v.Centre[mouth + 12] + v.Up[mouth + 12] * 3f);
            Debug.Log($"Glass City: {footprints.Count} towers, {trees} trees, {rings} rings of light on its tube.");
        }

        /// <summary>A tower after the concept's: a superellipse in plan (p 2 round, higher squarer),
        /// a by b, height tall, turning by twist radians and narrowing by taper as it rises, its
        /// texture's rows a storey each up its sides; a flat roof.</summary>
        static void Tower(List<Vector3> vertices, List<Vector2> uvs, List<int> triangles, Vector3 foot,
                          float a, float b, float height, float twist, float taper, float p, float turn)
        {
            int levels = Mathf.Max(Mathf.CeilToInt(height / TowerLevelM), 2);
            int start = vertices.Count;
            for (int k = 0; k <= levels; k++)
            {
                float u = k / (float)levels, y = height * u, angle = turn + twist * u, scale = 1f - taper * u;
                float run = 0f;
                Vector3 previous = default;
                for (int s = 0; s <= TowerSides; s++)
                {
                    float t = (s % TowerSides) / (float)TowerSides * Mathf.PI * 2f;
                    float c = Mathf.Cos(t), sn = Mathf.Sin(t);
                    float px = a * scale * Mathf.Sign(c) * Mathf.Pow(Mathf.Abs(c), 2f / p);
                    float pz = b * scale * Mathf.Sign(sn) * Mathf.Pow(Mathf.Abs(sn), 2f / p);
                    var point = foot + new Vector3(px * Mathf.Cos(angle) - pz * Mathf.Sin(angle), y, px * Mathf.Sin(angle) + pz * Mathf.Cos(angle));
                    if (s > 0) run += Vector3.Distance(point, previous);
                    previous = point;
                    vertices.Add(point);
                    uvs.Add(new Vector2(run / FacadeFloorM, y / FacadeFloorM));
                }
            }
            int row = TowerSides + 1;
            for (int k = 0; k < levels; k++)
                for (int s = 0; s < TowerSides; s++)
                {
                    int i0 = start + k * row + s, i1 = i0 + 1, j0 = i0 + row, j1 = j0 + 1;
                    triangles.AddRange(new[] { i0, j0, j1, i0, j1, i1 });
                }
            int top = start + levels * row, centre = vertices.Count;
            Vector3 sum = Vector3.zero;
            for (int s = 0; s < TowerSides; s++) sum += vertices[top + s];
            vertices.Add(sum / TowerSides);
            uvs.Add(Vector2.zero);
            for (int s = 0; s < TowerSides; s++) triangles.AddRange(new[] { top + s, centre, top + s + 1 });
        }

        const float FacadeFloorM = 4.2f;

        static GameObject AddTextured(string name, GameObject parent, (List<Vector3> vertices, List<Vector2> uvs, List<int> triangles) part, Material material)
        {
            var mesh = new Mesh { name = name, indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
            mesh.SetVertices(part.vertices);
            mesh.SetUVs(0, part.uvs);
            mesh.SetTriangles(part.triangles, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            var go = new GameObject(name);
            go.transform.SetParent(parent.transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = material;
            GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.BatchingStatic);
            return go;
        }

        /// <summary>
        /// A curtain wall as the concept's: reflective glass between white slab edges, one storey
        /// (FacadeFloorM) to a repeat of the texture, the band bandShare of it. The glass is metallic
        /// and smooth, the band matte, in the metallic map's red and alpha as URP reads them.
        /// </summary>
        static Material Facade(string name, Color glass, Color band, float bandShare)
        {
            System.IO.Directory.CreateDirectory(ArtFolder);
            string colourPath = $"{ArtFolder}/{name}.png", surfacePath = $"{ArtFolder}/{name}Surface.png";
            const int Rows = 64;
            var colour = new Texture2D(4, Rows, TextureFormat.RGBA32, false);
            var surface = new Texture2D(4, Rows, TextureFormat.RGBA32, false);
            for (int y = 0; y < Rows; y++)
            {
                bool isBand = y < bandShare * Rows;
                for (int x = 0; x < 4; x++)
                {
                    colour.SetPixel(x, y, isBand ? band : glass);
                    surface.SetPixel(x, y, isBand ? new Color(0f, 0f, 0f, 0.45f) : new Color(0.7f, 0f, 0f, 0.93f));
                }
            }
            System.IO.File.WriteAllBytes(colourPath, colour.EncodeToPNG());
            System.IO.File.WriteAllBytes(surfacePath, surface.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(colour);
            UnityEngine.Object.DestroyImmediate(surface);
            AssetDatabase.ImportAsset(colourPath);
            AssetDatabase.ImportAsset(surfacePath);
            foreach (string path in new[] { colourPath, surfacePath })
            {
                var importer = (TextureImporter)AssetImporter.GetAtPath(path);
                importer.sRGBTexture = path == colourPath;
                importer.filterMode = FilterMode.Bilinear;
                importer.wrapMode = TextureWrapMode.Repeat;
                importer.SaveAndReimport();
            }

            string materialPath = $"Assets/Materials/{name}.mat";
            var material = AssetDatabase.LoadAssetAtPath<Material>(materialPath);
            if (material == null)
            {
                material = new Material(Shader.Find("Universal Render Pipeline/Lit"));
                AssetDatabase.CreateAsset(material, materialPath);
            }
            material.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>(colourPath));
            material.SetColor("_BaseColor", Color.white);
            material.SetTexture("_MetallicGlossMap", AssetDatabase.LoadAssetAtPath<Texture2D>(surfacePath));
            material.EnableKeyword("_METALLICSPECGLOSSMAP");
            material.SetFloat("_Smoothness", 1f);
            EditorUtility.SetDirty(material);
            return material;
        }

        /// <summary>
        /// Glass over each of the setting's tubes, just inside its lattice, drawn from inside and out,
        /// and a ring of light every ringEvery samples (Glass City's cyan every 14 m). Returns the
        /// number of rings.
        /// </summary>
        static int TubeGlass(GameObject parent, View v, int setting, Material ringLight, int ringEvery)
        {
            const int Sides = 40;
            var glass = (vertices: new List<Vector3>(), triangles: new List<int>());
            var light = (vertices: new List<Vector3>(), triangles: new List<int>());
            int rings = 0;
            for (int first = 0; first < v.N; first++)
            {
                bool Tube(int k) => v.Section[k % v.N] == TrackData.SectionTube && v.Setting[k % v.N] == setting;
                if (!Tube(first) || (first > 0 && Tube(first - 1))) continue;
                int last = first;
                while (last + 1 < v.N && Tube(last + 1)) last++;

                Vector3 Axis(int k) => v.Centre[k] + v.Up[k] * v.TubePivot[k];
                float radius = LatticeRadius(v, first, last);
                Vector3 along = (Axis(last) - Axis(first)).normalized;
                Vector3 e1 = (Vector3.up - along * Vector3.Dot(Vector3.up, along)).normalized, e2 = Vector3.Cross(along, e1);
                Vector3 Around(float angle) => e1 * Mathf.Cos(angle) + e2 * Mathf.Sin(angle);

                var ringsOfGlass = new List<Vector3[]>();
                for (int k = first; k <= last; k += 2)
                {
                    var ring = new Vector3[Sides + 1];
                    for (int s = 0; s <= Sides; s++) ring[s] = Axis(k) + Around(2f * Mathf.PI * s / Sides) * radius;
                    ringsOfGlass.Add(ring);
                }
                ImaginaryTrackBuilder.Extrude(glass.vertices, glass.triangles, ringsOfGlass);

                for (int k = first + 3; k <= last - 3; k += ringEvery)
                {
                    for (int s = 0; s < Sides; s++)
                    {
                        float a0 = 2f * Mathf.PI * s / Sides, a1 = 2f * Mathf.PI * (s + 1) / Sides;
                        ImaginaryTrackBuilder.Box(light.vertices, light.triangles, Axis(k) + Around(a0) * (radius - 0.25f),
                                                  Axis(k) + Around(a1) * (radius - 0.25f), along * 0.12f, -Around((a0 + a1) * 0.5f) * 0.08f);
                    }
                    rings++;
                }
                first = last;
            }
            GameObject skin = ImaginaryTrackBuilder.AddMesh("Tube Glass", parent, glass.vertices, glass.triangles, EnsureTubeGlass());
            skin.GetComponent<MeshRenderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            GameObject glow = ImaginaryTrackBuilder.AddMesh("Tube Light", parent, light.vertices, light.triangles, ringLight);
            glow.GetComponent<MeshRenderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            return rings;
        }

        /// <summary>Clear glass, faintly blue, smooth, seen from both sides.</summary>
        static Material EnsureTubeGlass()
        {
            var material = AssetDatabase.LoadAssetAtPath<Material>(TubeGlassPath);
            if (material == null)
            {
                material = new Material(Shader.Find("Universal Render Pipeline/Lit"));
                AssetDatabase.CreateAsset(material, TubeGlassPath);
            }
            material.SetColor("_BaseColor", new Color(0.82f, 0.93f, 1f, 0.16f));
            material.SetFloat("_Smoothness", 0.95f);
            material.SetFloat("_Metallic", 0f);
            material.SetFloat("_Surface", 1f);
            material.SetFloat("_Blend", 0f);
            material.SetFloat("_Cull", 2f);     // the mesh has both windings already: no face twice
            material.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
            material.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            material.SetFloat("_ZWrite", 0f);
            material.SetOverrideTag("RenderType", "Transparent");
            material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            material.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
            EditorUtility.SetDirty(material);
            return material;
        }

        // ------------------------------------------------------------------ Neon Tube

        // The ridge over the Neon Tube, along the line its tube runs on: high enough to bury the
        // tube and its bore, and down to the ground short of the tunnels' far ends, which open from
        // cuttings.
        const float RidgeZ = 1321f, RidgeEastM = 620f, RidgeWestM = -205f, RidgeRampM = 110f;
        const float RidgeHeightM = 48f, RidgeCrestM = 40f, RidgeFootM = 170f;
        const float BoreBeyondM = 2.5f;                 // the bore's rock, this far out past the tube's glass
        const int NeonRingEverySamples = 2, NeonLightEverySamples = 6;
        const float NeonLightRangeM = 24f, NeonLightIntensity = 150f;  // the bore's rock 14.5 m out, lit
        const int UndergroundInSamples = 5, UndergroundOutSamples = 50;
        const string NeonPinkPath = "Assets/Materials/NeonPink.mat", BoreMaterialPath = "Assets/Materials/NeonBore.mat";
        static readonly Color NeonCyan = new Color(0.2f, 0.85f, 1f), NeonPink = new Color(1f, 0.2f, 0.7f);

        static float Ridge(float x, float z)
        {
            float across = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(RidgeCrestM, RidgeFootM, Mathf.Abs(z - RidgeZ)));
            float along = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(RidgeEastM, RidgeEastM - RidgeRampM, x))
                        * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(RidgeWestM, RidgeWestM + RidgeRampM, x));
            if (across <= 0f || along <= 0f) return 0f;
            float lumps = 0.75f + 0.5f * Mathf.PerlinNoise(x / 160f + 7.3f, z / 160f + 2.1f);
            return RidgeHeightM * lumps * across * along;
        }

        /// <summary>
        /// The Neon Tube, after its concept: the tube bored through the rock of a ridge, rings of
        /// cyan and pink light round it every 4 m and lights of the same colours down it, all the
        /// light there is in there: the sun and the sky's light are put out while the car is in the
        /// bore (Underground). The bore runs on into the tunnels at either end as far as the ridge
        /// buries it, and is closed round the tunnel at each end.
        /// </summary>
        static void NeonTube(GameObject root, View v, int setting, List<Vector2Int> dark)
        {
            int first = -1, last = -1;
            for (int i = 0; i < v.N; i++)
                if (v.Setting[i] == setting && v.Section[i] == TrackData.SectionTube) { if (first < 0) first = i; last = i; }
            if (first < 0) return;
            var parent = new GameObject("Neon Tube");
            parent.transform.SetParent(root.transform, false);

            float pivot = v.TubePivot[first], radius = LatticeRadius(v, first, last), bore = radius + BoreBeyondM;
            Vector3 Axis(int k) => v.Section[k] == TrackData.SectionTube ? v.Centre[k] + v.Up[k] * v.TubePivot[k] : v.Centre[k] + Vector3.up * pivot;
            bool Covered(int k) { Vector3 a = Axis(k); return Land(a.x, a.z) > a.y + bore + 1f; }
            int start = first, end = last;
            while (start > 0 && v.Section[start - 1] == TrackData.SectionTunnel && Covered(start - 1)) start--;
            while (end + 1 < v.N && v.Section[end + 1] == TrackData.SectionTunnel && Covered(end + 1)) end++;

            Vector3 along = (Axis(end) - Axis(start)).normalized;
            Vector3 e1 = (Vector3.up - along * Vector3.Dot(Vector3.up, along)).normalized, e2 = Vector3.Cross(along, e1);
            Vector3 Around(float angle) => e1 * Mathf.Cos(angle) + e2 * Mathf.Sin(angle);
            const int Sides = 40;

            // The bore: rock seen from inside, its texture in metres.
            var rock = (vertices: new List<Vector3>(), uvs: new List<Vector2>(), triangles: new List<int>());
            var stations = new List<int>();
            for (int k = start; k < end; k += 2) stations.Add(k);
            stations.Add(end);
            float distance = 0f;
            for (int r = 0; r < stations.Count; r++)
            {
                int k = stations[r];
                if (r > 0) distance += Vector3.Distance(Axis(k), Axis(stations[r - 1]));
                for (int s = 0; s <= Sides; s++)
                {
                    float angle = 2f * Mathf.PI * s / Sides;
                    rock.vertices.Add(Axis(k) + Around(angle) * bore);
                    rock.uvs.Add(new Vector2(angle * bore, distance));
                }
                if (r == 0) continue;
                int a = (r - 1) * (Sides + 1), b = r * (Sides + 1);
                for (int s = 0; s < Sides; s++)
                    rock.triangles.AddRange(new[] { a + s, b + s + 1, a + s + 1, a + s, b + s, b + s + 1 });   // facing in
            }
            // Its ends: rock from the bore in to the tunnel's walls and roof, seen from both sides.
            foreach (int k in new[] { start, end })
            {
                if (v.Section[k] != TrackData.SectionTunnel) continue;
                float left = v.WidthLeft[k] + ImaginaryTrackBuilder.TunnelWallGapM, right = v.WidthRight[k] + ImaginaryTrackBuilder.TunnelWallGapM;
                float roof = ImaginaryTrackBuilder.TunnelHeightM, floor = -1f;
                Vector3 middle = v.Centre[k] + Vector3.up * (roof * 0.5f), across = v.Right[k], axis = Axis(k);
                var inner = new Vector3[Sides + 1];
                var outer = new Vector3[Sides + 1];
                for (int s = 0; s <= Sides; s++)
                {
                    float angle = 2f * Mathf.PI * s / Sides, cx = Mathf.Cos(angle), cy = Mathf.Sin(angle);
                    Vector3 ray = across * cx + Vector3.up * cy;
                    // Where a ray from the tunnel's middle leaves its opening, and where it meets the bore.
                    float tx = cx > 1e-4f ? right / cx : cx < -1e-4f ? -left / cx : float.MaxValue;
                    float ty = cy > 1e-4f ? roof * 0.5f / cy : cy < -1e-4f ? (floor - roof * 0.5f) / cy : float.MaxValue;
                    Vector3 d = middle - axis;
                    float bb = Vector3.Dot(ray, d), cc = d.sqrMagnitude - bore * bore;
                    inner[s] = middle + ray * Mathf.Min(tx, ty);
                    outer[s] = middle + ray * (-bb + Mathf.Sqrt(bb * bb - cc));
                }
                for (int s = 0; s < Sides; s++)
                    foreach (bool flip in new[] { false, true })
                    {
                        int i0 = rock.vertices.Count;
                        foreach (Vector3 p in new[] { inner[s], outer[s], outer[s + 1], inner[s + 1] })
                        {
                            rock.vertices.Add(p);
                            rock.uvs.Add(new Vector2(Vector3.Dot(p - axis, across), p.y));
                        }
                        rock.triangles.AddRange(flip ? new[] { i0, i0 + 2, i0 + 1, i0, i0 + 3, i0 + 2 } : new[] { i0, i0 + 1, i0 + 2, i0, i0 + 2, i0 + 3 });
                    }
            }
            GameObject boreObject = AddTextured("Bore", parent, rock, EnsureBore());
            boreObject.GetComponent<MeshRenderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.TwoSided;

            // Rings of light, cyan and pink in turn, and lights down the axis.
            var cyan = (vertices: new List<Vector3>(), triangles: new List<int>());
            var pink = (vertices: new List<Vector3>(), triangles: new List<int>());
            int ringCount = 0;
            for (int k = first + 1; k < last; k += NeonRingEverySamples, ringCount++)
            {
                var ring = ringCount % 2 == 0 ? cyan : pink;
                for (int s = 0; s < Sides; s++)
                {
                    float a0 = 2f * Mathf.PI * s / Sides, a1 = 2f * Mathf.PI * (s + 1) / Sides;
                    ImaginaryTrackBuilder.Box(ring.vertices, ring.triangles, Axis(k) + Around(a0) * (radius - 0.25f),
                                              Axis(k) + Around(a1) * (radius - 0.25f), along * 0.18f, -Around((a0 + a1) * 0.5f) * 0.1f);
                }
            }
            foreach (var (mesh, name, path, colour) in new[] { (cyan, "Neon Cyan", EdgeGlowPath, NeonCyan), (pink, "Neon Pink", NeonPinkPath, NeonPink) })
            {
                GameObject glow = ImaginaryTrackBuilder.AddMesh(name, parent, mesh.vertices, mesh.triangles, EnsureGlow(path, colour, 3f));
                glow.GetComponent<MeshRenderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }
            var lights = new GameObject("Neon Lights");
            lights.transform.SetParent(parent.transform, false);
            int lightCount = 0;
            for (int k = first + 3; k < last - 2; k += NeonLightEverySamples, lightCount++)
            {
                var go = new GameObject($"Neon Light {lightCount}");
                go.transform.SetParent(lights.transform, false);
                go.transform.position = Axis(k);
                var light = go.AddComponent<Light>();
                light.type = LightType.Point;
                light.color = lightCount % 2 == 0 ? NeonCyan : NeonPink;
                light.range = NeonLightRangeM;
                light.intensity = NeonLightIntensity;
                light.shadows = LightShadows.None;
            }

            dark.Add(new Vector2Int(start + UndergroundInSamples, end - UndergroundOutSamples));

            // The concept looks down the tube from behind the car; and the ridge from Glass City.
            AddView(root, "neon-tube", v.Centre[first + 15] + Vector3.up * 3.5f, Axis(first + 45));
            AddView(root, "neon-tube-ridge", new Vector3(690f, 6f, 1250f), new Vector3(560f, 18f, 1321f));
            Debug.Log($"Neon Tube: bore {(end - start) * 2} m from sample {start} to {end}, {ringCount} rings of light, {lightCount} lights.");
        }

        /// <summary>Dark rock, lit only by the tube's lights.</summary>
        static Material EnsureBore()
        {
            var material = AssetDatabase.LoadAssetAtPath<Material>(BoreMaterialPath);
            if (material == null)
            {
                material = new Material(Shader.Find("Universal Render Pipeline/Lit"));
                AssetDatabase.CreateAsset(material, BoreMaterialPath);
            }
            SurfaceTextures.Apply(material, Surface.Rock);
            material.SetTextureScale("_BaseMap", Vector2.one / 6f);
            material.SetColor("_BaseColor", new Color(0.45f, 0.4f, 0.36f));
            EditorUtility.SetDirty(material);
            return material;
        }

        // ------------------------------------------------------------------ Underwater Tube

        // The lake over the Underwater Tube, from a sheer cliff at the tube's east end to one at its
        // west end, where the tunnels go on into the hills: its water LakeLevelY, 7 m over the
        // tube's top, held in a ring of hills; its bed LakeBedY, 9 m under the tube, shelving up to
        // the shore along its sides. About LakeHalfWidthM each side of the tube, its shore wavering,
        // narrowing to LakeEndShare of that at the cliffs, which bow back LakeEndBow per square
        // metre from the tube. The road does not move (stage 5): the lake is laid round it.
        const float LakeZ = 1321f, LakeEastX = -192f, LakeWestX = -932f, LakeHalfWidthM = 230f;
        const float LakeEndShare = 0.6f, LakeTaperM = 220f, LakeEndBow = 0.002f;
        const float LakeLevelY = 28f, LakeBedY = -12f, LakeShelfM = 110f, LakeShelfShare = 0.55f, LakeCliffTopY = LakeLevelY + 2f;
        const float LakeRimY = 46f, LakeRimCrestM = 45f, LakeRimFootM = 260f;
        const float LakeCellM = 10f;
        const int WhiteRingEverySamples = 5;            // 10 m, between the lattice's grey rings
        const int CoralClusters = 150, LooseRocks = 240, ShaftCount = 36;
        const float ShaftClearM = 16f;                  // a shaft's edge this far from the tube's axis
        const float CliffWallM = 5f, CliffLidM = 4f, CliffStepM = 3f;     // the cliffs' rock faces
        const int CliffRows = 14;
        const string WhiteGlowPath = "Assets/Materials/WhiteGlow.mat", LakeUndersidePath = "Assets/Materials/LakeUnderside.mat";
        const string ShaftMaterialPath = "Assets/Materials/LightShaft.mat", LakeCliffPath = "Assets/Materials/LakeCliff.mat";
        static readonly Vector3 ShaftDown = new Vector3(-0.35f, -1f, 0.25f).normalized;   // the low sun's light, bent by the surface
        static readonly (string name, Color colour, float smoothness)[] SeabedMaterials =
        {
            ("Seabed Rock", new Color(0.38f, 0.37f, 0.35f), 0.1f),
            ("Coral Purple", new Color(0.45f, 0.22f, 0.65f), 0.25f),
            ("Coral Pink", new Color(0.95f, 0.42f, 0.58f), 0.25f),
            ("Coral Orange", new Color(0.98f, 0.5f, 0.18f), 0.25f),
            ("Coral Yellow", new Color(0.95f, 0.82f, 0.32f), 0.25f),
        };
        const int SeabedRock = 0, CoralPurple = 1, CoralPink = 2, CoralOrange = 3, CoralYellow = 4;

        /// <summary>The lake's half width at x, its shore wavering 15% either way and narrowing to
        /// LakeEndShare of it over LakeTaperM to each cliff.</summary>
        static float LakeHalfWidth(float x)
        {
            float fromEnd = Mathf.Clamp(Mathf.Min(x - LakeWestX, LakeEastX - x), 0f, LakeTaperM);
            float wobble = 0.85f + 0.3f * Mathf.PerlinNoise(x / 170f + 4.4f, 0.5f);
            return LakeHalfWidthM * wobble * Mathf.Lerp(LakeEndShare, 1f, Mathf.SmoothStep(0f, 1f, fromEnd / LakeTaperM));
        }

        /// <summary>How far (x, z) is outside the lake past its cliffs, along the tube, and past
        /// its sides; negative inside.</summary>
        static float LakeEnds(float x, float z)
        {
            float bow = LakeEndBow * (z - LakeZ) * (z - LakeZ);
            return Mathf.Max(LakeWestX + bow - x, x - (LakeEastX - bow));
        }
        static float LakeSides(float x, float z) => Mathf.Abs(z - LakeZ) - LakeHalfWidth(x);
        static bool InLake(float x, float z) => LakeEnds(x, z) < 0f && LakeSides(x, z) < 0f;

        /// <summary>The lake's bed: rippled, LakeBedY down, shelving up along its sides to the
        /// cliffs' top at the shore's edge, a little over the water; sheer at its ends.</summary>
        static float LakeBed(float x, float z)
        {
            float shelfM = Mathf.Min(LakeShelfM, LakeShelfShare * LakeHalfWidth(x));
            float shelf = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-shelfM, 0f, LakeSides(x, z)));
            float ripples = 2f * (Mathf.PerlinNoise(x / 40f + 3.1f, z / 40f + 8.7f) - 0.5f);
            return Mathf.Lerp(LakeBedY + ripples, LakeCliffTopY, shelf);
        }

        /// <summary>The ring of hills round the lake: from its edge, at the cliffs' top, up to a
        /// lumpy crest LakeRimCrestM out, then down to the plain over LakeRimFootM, rounded at the
        /// corners. Never under the water at the edge, so the lake holds.</summary>
        static float LakeHills(float x, float z)
        {
            float outX = Mathf.Max(LakeEnds(x, z), 0f), outZ = Mathf.Max(LakeSides(x, z), 0f);
            float d = Mathf.Sqrt(outX * outX + outZ * outZ);
            if (d >= LakeRimCrestM + LakeRimFootM) return 0f;
            float crest = LakeRimY * (0.8f + 0.4f * Mathf.PerlinNoise(x / 140f + 5.3f, z / 140f + 1.7f));
            if (d < LakeRimCrestM) return Mathf.Lerp(LakeCliffTopY, crest, Mathf.SmoothStep(0f, 1f, d / LakeRimCrestM));
            return crest * (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(LakeRimCrestM, LakeRimCrestM + LakeRimFootM, d)));
        }

        /// <summary>
        /// The Underwater Tube, after its concept: the tube in glass under a lake, a white ring of
        /// light round it every 10 m between the lattice's grey ones, a sandy bed 9 m under it with
        /// rocks and coral, and light coming down through the water in shafts. While the camera is
        /// in the water the fog closes in and the light turns blue green (Underwater). The tube runs
        /// from a cliff at one end of the lake to one at the other, where the tunnels go on into
        /// the hills through concrete portals (Portals).
        /// </summary>
        static void UnderwaterTube(GameObject root, View v, int setting)
        {
            int first = -1, last = -1;
            for (int i = 0; i < v.N; i++)
                if (v.Setting[i] == setting && v.Section[i] == TrackData.SectionTube) { if (first < 0) first = i; last = i; }
            if (first < 0) return;
            if (Mathf.Abs(v.Centre[first].x - LakeEastX) > 2f || Mathf.Abs(v.Centre[last].x - LakeWestX) > 2f
                || Mathf.Abs(v.Centre[first].z - LakeZ) > 1f || Mathf.Abs(v.Centre[last].z - LakeZ) > 1f)
                throw new InvalidOperationException($"The Underwater Tube runs from {v.Centre[first]} to {v.Centre[last]}, but its lake is laid "
                                                    + $"from x {LakeEastX} to {LakeWestX} along z {LakeZ}: shape the lake to the layout again.");
            var parent = new GameObject("Underwater Tube");
            parent.transform.SetParent(root.transform, false);

            int rings = TubeGlass(parent, v, setting, EnsureGlow(WhiteGlowPath, new Color(1f, 0.98f, 0.94f), 2.5f), WhiteRingEverySamples);
            int cells = Lake(parent);
            float cliffs = CliffWalls(parent, v.TubeRadius[first] + BoreBeyondM + PortalOverTubeM);
            var rng = new System.Random(11);
            int pieces = Seabed(parent, rng);
            int shafts = Shafts(parent, rng);

            var underwater = new SerializedObject(root.AddComponent<Underwater>());
            var water = new Bounds();
            water.SetMinMax(new Vector3(LakeWestX, LakeBedY - 5f, LakeZ - LakeHalfWidthM * 1.15f), new Vector3(LakeEastX, LakeLevelY, LakeZ + LakeHalfWidthM * 1.15f));
            underwater.FindProperty("water").boundsValue = water;
            underwater.ApplyModifiedPropertiesWithoutUndo();

            // The concept looks along the tube from the water beside it and below; then from inside,
            // where the road is on the ceiling; the west portal from inside the tube and from the
            // water; and the lake from its rim.
            Vector3 Axis(int k) => v.Centre[k] + v.Up[k] * v.TubePivot[k];
            int along = first + (last - first) / 4, lowest = first;
            for (int k = first; k <= last; k++) if (v.Up[k].y < v.Up[lowest].y) lowest = k;
            AddView(root, "underwater-tube", new Vector3(Axis(along).x, Axis(along).y - 12f, LakeZ - 27f), Axis(along + 55) + Vector3.up * 5f);
            AddView(root, "underwater-tube-inside", Axis(lowest) - Vector3.up * 5f, Axis(Mathf.Min(lowest + 40, last)) - Vector3.up * 2f);
            AddView(root, "underwater-portal", v.Centre[last - 25] + v.Up[last - 25] * 3f, v.Centre[last] + v.Up[last] * 3.5f);
            AddView(root, "underwater-portal-outside", new Vector3(LakeWestX + 50f, 6f, LakeZ - 34f), new Vector3(LakeWestX, 9f, LakeZ));
            AddView(root, "lake", new Vector3(LakeEastX + 60f, 70f, LakeZ - LakeHalfWidthM - 60f),
                    new Vector3((LakeEastX + LakeWestX) * 0.5f, LakeLevelY, LakeZ));
            Debug.Log($"Underwater Tube: a lake {LakeEastX - LakeWestX:0} m long in {cells} cells, {cliffs:0} m of cliff faced in rock, "
                    + $"{rings} rings of light, {pieces} rocks and corals, {shafts} shafts of light.");
        }

        /// <summary>The lake's water over every cell the land is under, out a little into the cliffs
        /// so it meets them: seen from above as the bay's sea is, from below as the bright underside
        /// the light comes through. Returns the number of cells.</summary>
        static int Lake(GameObject parent)
        {
            float x0 = LakeWestX - 4f, x1 = LakeEastX + 4f, z0 = LakeZ - LakeHalfWidthM - 4f, z1 = LakeZ + LakeHalfWidthM + 4f;
            int nx = Mathf.CeilToInt((x1 - x0) / LakeCellM), nz = Mathf.CeilToInt((z1 - z0) / LakeCellM);
            var top = (vertices: new List<Vector3>(), triangles: new List<int>());
            var under = (vertices: new List<Vector3>(), triangles: new List<int>());
            for (int j = 0; j < nz; j++)
            for (int i = 0; i < nx; i++)
            {
                float ax = x0 + (x1 - x0) * i / nx, bx = x0 + (x1 - x0) * (i + 1) / nx;
                float az = z0 + (z1 - z0) * j / nz, bz = z0 + (z1 - z0) * (j + 1) / nz;
                if (Mathf.Min(Mathf.Min(Land(ax, az), Land(bx, az)), Mathf.Min(Land(ax, bz), Land(bx, bz))) >= LakeLevelY) continue;
                var quad = new[] { new Vector3(ax, LakeLevelY, az), new Vector3(ax, LakeLevelY, bz), new Vector3(bx, LakeLevelY, bz), new Vector3(bx, LakeLevelY, az) };
                int b = top.vertices.Count;
                top.vertices.AddRange(quad);
                top.triangles.AddRange(new[] { b, b + 1, b + 2, b, b + 2, b + 3 });
                b = under.vertices.Count;
                under.vertices.AddRange(quad);
                under.triangles.AddRange(new[] { b, b + 2, b + 1, b, b + 3, b + 2 });
            }
            var sea = AssetDatabase.LoadAssetAtPath<Material>(GroundBuilder.SeaMaterialPath);
            foreach (var (name, part, material) in new[] { ("Lake", top, sea), ("Lake Underside", under, EnsureLakeUnderside()) })
            {
                GameObject go = ImaginaryTrackBuilder.AddMesh(name, parent, part.vertices, part.triangles, material);
                go.GetComponent<MeshRenderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }
            return top.triangles.Count / 6;
        }

        /// <summary>The water's surface from below: bright, the sky's light through it, unlit so the
        /// fog alone dims it with distance.</summary>
        static Material EnsureLakeUnderside()
        {
            var material = AssetDatabase.LoadAssetAtPath<Material>(LakeUndersidePath);
            if (material == null)
            {
                material = new Material(Shader.Find("Universal Render Pipeline/Unlit"));
                AssetDatabase.CreateAsset(material, LakeUndersidePath);
            }
            material.SetColor("_BaseColor", new Color(0.5f, 0.76f, 0.79f));
            EditorUtility.SetDirty(material);
            return material;
        }

        /// <summary>
        /// A face of rock over each of the lake's end cliffs, where the land's own face is one
        /// stretched step of the heightfield: CliffWallM out into the water from it, from under the
        /// bed to the cliffs' top, its stone bulging in and out, and a lid back over the step. From
        /// the tube's portal, which covers the step there, out along the cliff until the shelf has
        /// come up to its top. Returns how many metres of cliff it faces.
        /// </summary>
        static float CliffWalls(GameObject parent, float portalHalfWidth)
        {
            var part = (vertices: new List<Vector3>(), uvs: new List<Vector2>(), triangles: new List<int>());
            float top = LakeCliffTopY + 0.5f, faced = 0f;
            const int Stride = CliffRows + 2;
            foreach (int end in new[] { -1, 1 })            // the west cliff, the east
            foreach (int side in new[] { -1, 1 })
            {
                float Line(float z) => end > 0 ? LakeEastX - LakeEndBow * (z - LakeZ) * (z - LakeZ) : LakeWestX + LakeEndBow * (z - LakeZ) * (z - LakeZ);
                int start = part.vertices.Count, columns = 0;
                for (float reach = portalHalfWidth; reach < LakeHalfWidthM * 1.2f; reach += CliffStepM, columns++)
                {
                    float z = LakeZ + side * reach, x = Line(z) - end * CliffWallM;
                    float foot = LakeBed(x, z) - 1.5f;
                    if (foot > LakeCliffTopY - 2.5f || LakeSides(x, z) > 0f) break;
                    for (int r = 0; r <= CliffRows; r++)
                    {
                        float y = Mathf.Lerp(foot, top, r / (float)CliffRows);
                        float bulge = r == CliffRows ? 0f : 1.5f * (2f * Mathf.PerlinNoise(z / 7f + 2.3f, y / 7f + end * 5.1f) - 1f);
                        part.vertices.Add(new Vector3(x - end * bulge, y, z));
                        part.uvs.Add(new Vector2(z, y));
                    }
                    part.vertices.Add(new Vector3(Line(z) + end * CliffLidM, top, z));     // the lid's back edge
                    part.uvs.Add(new Vector2(z, top + CliffWallM + CliffLidM));
                }
                // Facing the water, which is towards -end in x; the columns run towards side in z.
                bool facing = side == -end;
                for (int c = 0; c + 1 < columns; c++)
                    for (int r = 0; r <= CliffRows; r++)
                    {
                        int a = start + c * Stride + r, up = a + 1, next = a + Stride, nextUp = next + 1;
                        part.triangles.AddRange(facing ? new[] { a, up, nextUp, a, nextUp, next } : new[] { a, nextUp, up, a, next, nextUp });
                    }
                faced += Mathf.Max(columns - 1, 0) * CliffStepM;
            }
            AddTextured("Lake Cliffs", parent, part, EnsureLakeCliff());
            return faced;
        }

        /// <summary>Pale rock, its texture in metres, as the cliffs' faces are.</summary>
        static Material EnsureLakeCliff()
        {
            var material = AssetDatabase.LoadAssetAtPath<Material>(LakeCliffPath);
            if (material == null)
            {
                material = new Material(Shader.Find("Universal Render Pipeline/Lit"));
                AssetDatabase.CreateAsset(material, LakeCliffPath);
            }
            SurfaceTextures.Apply(material, Surface.Rock);
            material.SetTextureScale("_BaseMap", Vector2.one / 8f);
            material.SetColor("_BaseColor", new Color(0.8f, 0.76f, 0.7f));
            EditorUtility.SetDirty(material);
            return material;
        }

        /// <summary>Rocks and coral on the lake's bed, in clumps, thickest near the tube where they
        /// can be seen from it: rocks grey, brain coral yellow and orange, branching coral pink and
        /// purple, fans purple and orange, low in polygons as the concept's are; and loose rocks.
        /// Returns how many.</summary>
        static int Seabed(GameObject parent, System.Random rng)
        {
            float R(float a, float b) => a + (float)rng.NextDouble() * (b - a);
            var vertices = new List<Vector3>[SeabedMaterials.Length];
            var triangles = new List<int>[SeabedMaterials.Length];
            for (int m = 0; m < vertices.Length; m++) { vertices[m] = new List<Vector3>(); triangles[m] = new List<int>(); }
            // Only on the bed, under the water: not in the cliffs or out of the shallows.
            bool Wet(float x, float z) => InLake(x, z) && Land(x, z) < LakeLevelY - 3f;
            void Rock(float x, float z, float scale)
            {
                var size = new Vector3(R(0.6f, 1.8f), R(0.35f, 0.9f), R(0.6f, 1.8f)) * scale;
                Lump(vertices[SeabedRock], triangles[SeabedRock], new Vector3(x, Land(x, z) - size.y * 0.3f, z), size, 0.35f, R(0f, 100f));
            }
            int count = 0;
            for (int c = 0; c < CoralClusters; c++)
            {
                float cx = R(LakeWestX + 15f, LakeEastX - 15f);
                float cz = LakeZ + (rng.NextDouble() < 0.5 ? -1f : 1f) * 100f * Mathf.Pow((float)rng.NextDouble(), 1.6f);
                for (int n = rng.Next(4, 13); n > 0; n--)
                {
                    float x = cx + R(-7f, 7f), z = cz + R(-7f, 7f), y = Land(x, z);
                    if (!Wet(x, z)) continue;
                    count++;
                    int m;
                    switch (rng.Next(4))
                    {
                        case 0:     // brain coral
                            m = rng.NextDouble() < 0.5 ? CoralYellow : CoralOrange;
                            float s = R(0.5f, 1.3f);
                            Lump(vertices[m], triangles[m], new Vector3(x, y - s * 0.15f, z), new Vector3(s, s * 0.7f, s), 0.25f, R(0f, 100f));
                            break;
                        case 1:     // branching coral
                            m = rng.NextDouble() < 0.5 ? CoralPink : CoralPurple;
                            Branches(vertices[m], triangles[m], new Vector3(x, y - 0.1f, z), R(0.9f, 2.6f), rng);
                            break;
                        case 2:     // a fan
                            m = rng.NextDouble() < 0.6 ? CoralPurple : CoralOrange;
                            Fan(vertices[m], triangles[m], new Vector3(x, y - 0.1f, z), R(0.7f, 1.6f), R(0f, Mathf.PI), rng);
                            break;
                        default:
                            Rock(x, z, R(0.6f, 1.4f));
                            break;
                    }
                }
            }
            for (int r = 0; r < LooseRocks; r++)
            {
                float x = R(LakeWestX + 8f, LakeEastX - 8f), z = LakeZ + R(-120f, 120f);
                if (!Wet(x, z)) continue;
                Rock(x, z, R(1f, 2.4f));
                count++;
            }
            for (int m = 0; m < vertices.Length; m++)
            {
                var (name, colour, smoothness) = SeabedMaterials[m];
                GameObject go = ImaginaryTrackBuilder.AddMesh(name, parent, vertices[m], triangles[m], EnsureFlat($"Assets/Materials/{name}.mat", colour, smoothness));
                go.GetComponent<MeshRenderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.BatchingStatic);
            }
            return count;
        }

        static Vector3[] _ball;     // a unit icosphere, once divided: its 80 faces' corners, three by three

        static Vector3[] Ball()
        {
            if (_ball != null) return _ball;
            float t = (1f + Mathf.Sqrt(5f)) * 0.5f;
            Vector3[] p =
            {
                new Vector3(-1f, t, 0f), new Vector3(1f, t, 0f), new Vector3(-1f, -t, 0f), new Vector3(1f, -t, 0f),
                new Vector3(0f, -1f, t), new Vector3(0f, 1f, t), new Vector3(0f, -1f, -t), new Vector3(0f, 1f, -t),
                new Vector3(t, 0f, -1f), new Vector3(t, 0f, 1f), new Vector3(-t, 0f, -1f), new Vector3(-t, 0f, 1f),
            };
            int[] faces =
            {
                0, 11, 5, 0, 5, 1, 0, 1, 7, 0, 7, 10, 0, 10, 11, 1, 5, 9, 5, 11, 4, 11, 10, 2, 10, 7, 6, 7, 1, 8,
                3, 9, 4, 3, 4, 2, 3, 2, 6, 3, 6, 8, 3, 8, 9, 4, 9, 5, 2, 4, 11, 6, 2, 10, 8, 6, 7, 9, 8, 1,
            };
            var corners = new List<Vector3>();
            for (int f = 0; f < faces.Length; f += 3)
            {
                Vector3 a = p[faces[f]].normalized, b = p[faces[f + 1]].normalized, c = p[faces[f + 2]].normalized;
                Vector3 ab = ((a + b) * 0.5f).normalized, bc = ((b + c) * 0.5f).normalized, ca = ((c + a) * 0.5f).normalized;
                corners.AddRange(new[] { a, ab, ca, b, bc, ab, c, ca, bc, ab, bc, ca });
            }
            return _ball = corners.ToArray();
        }

        /// <summary>A lump: the icosphere scaled to size, its surface pushed in and out by up to rough
        /// by noise over its directions (so faces that share a corner still meet), each face flat.</summary>
        static void Lump(List<Vector3> vertices, List<int> triangles, Vector3 at, Vector3 size, float rough, float seed)
        {
            foreach (Vector3 d in Ball())
            {
                float bump = 1f + rough * (2f * Mathf.PerlinNoise(d.x * 1.3f + seed, d.y * 1.3f + d.z * 0.9f + seed * 0.7f) - 1f);
                triangles.Add(vertices.Count);
                vertices.Add(at + Vector3.Scale(d * bump, size));
            }
        }

        /// <summary>Branching coral: three to six limbs leaning out from one foot, half of them forked.</summary>
        static void Branches(List<Vector3> vertices, List<int> triangles, Vector3 at, float height, System.Random rng)
        {
            float R(float a, float b) => a + (float)rng.NextDouble() * (b - a);
            for (int n = rng.Next(3, 7); n > 0; n--)
            {
                Vector3 axis = (Vector3.up + new Vector3(R(-0.6f, 0.6f), 0f, R(-0.6f, 0.6f))).normalized;
                Vector3 foot = at + new Vector3(R(-0.25f, 0.25f), 0f, R(-0.25f, 0.25f)) * height;
                float length = height * R(0.6f, 1f), radius = height * R(0.05f, 0.09f);
                Vector3 top = Limb(vertices, triangles, foot, axis, length, radius);
                if (rng.NextDouble() < 0.5)
                    Limb(vertices, triangles, Vector3.Lerp(foot, top, 0.6f), (axis + new Vector3(R(-0.8f, 0.8f), 0.3f, R(-0.8f, 0.8f))).normalized,
                         length * 0.5f, radius * 0.7f);
            }
        }

        /// <summary>A five-sided limb from foot along axis, tapering to a point; returns where its
        /// sides end.</summary>
        static Vector3 Limb(List<Vector3> vertices, List<int> triangles, Vector3 foot, Vector3 axis, float length, float radius)
        {
            const int Sides = 5;
            Vector3 a = Vector3.Cross(axis, Mathf.Abs(axis.z) < 0.9f ? Vector3.forward : Vector3.right).normalized, b = Vector3.Cross(a, axis);
            Vector3 top = foot + axis * length, tip = top + axis * radius * 1.5f;
            for (int s = 0; s < Sides; s++)
            {
                float t0 = 2f * Mathf.PI * s / Sides, t1 = 2f * Mathf.PI * (s + 1) / Sides;
                Vector3 o0 = a * Mathf.Cos(t0) + b * Mathf.Sin(t0), o1 = a * Mathf.Cos(t1) + b * Mathf.Sin(t1);
                int i = vertices.Count;
                vertices.AddRange(new[] { foot + o0 * radius, top + o0 * radius * 0.4f, top + o1 * radius * 0.4f, foot + o1 * radius,
                                          top + o0 * radius * 0.4f, tip, top + o1 * radius * 0.4f });
                triangles.AddRange(new[] { i, i + 1, i + 2, i, i + 2, i + 3, i + 4, i + 5, i + 6 });
            }
            return top;
        }

        /// <summary>A sea fan: a half disc standing on its edge, its rim ragged and waved, seen from
        /// both sides.</summary>
        static void Fan(List<Vector3> vertices, List<int> triangles, Vector3 at, float radius, float yaw, System.Random rng)
        {
            const int Spokes = 9;
            var side = new Vector3(Mathf.Cos(yaw), 0f, Mathf.Sin(yaw));
            Vector3 wave = Vector3.Cross(side, Vector3.up) * 0.12f * radius;
            var rim = new Vector3[Spokes + 1];
            for (int s = 0; s <= Spokes; s++)
            {
                float angle = Mathf.Lerp(-1.25f, 1.25f, s / (float)Spokes);
                rim[s] = at + (Vector3.up * Mathf.Cos(angle) + side * Mathf.Sin(angle)) * radius * (0.85f + 0.15f * (float)rng.NextDouble())
                         + wave * Mathf.Sin(s * 1.7f);
            }
            for (int s = 0; s < Spokes; s++)
            {
                int i = vertices.Count;
                vertices.AddRange(new[] { at, rim[s], rim[s + 1], at, rim[s + 1], rim[s] });
                triangles.AddRange(new[] { i, i + 1, i + 2, i + 3, i + 4, i + 5 });
            }
        }

        static Material EnsureFlat(string path, Color colour, float smoothness)
        {
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material == null)
            {
                material = new Material(Shader.Find("Universal Render Pipeline/Lit"));
                AssetDatabase.CreateAsset(material, path);
            }
            material.SetColor("_BaseColor", colour);
            material.SetFloat("_Smoothness", smoothness);
            EditorUtility.SetDirty(material);
            return material;
        }

        /// <summary>Light coming down through the water, slanting as the low sun's does once the
        /// surface has bent it: pale shafts from just under the surface fading out above the bed,
        /// each two crossed planes, clear of the tube. Returns how many.</summary>
        static int Shafts(GameObject parent, System.Random rng)
        {
            float R(float a, float b) => a + (float)rng.NextDouble() * (b - a);
            float top = LakeLevelY - 0.3f;
            Vector3 run = ShaftDown * ((top - (LakeBedY + 4f)) / -ShaftDown.y);
            Vector3 p1 = Vector3.Cross(ShaftDown, Vector3.forward).normalized, p2 = Vector3.Cross(ShaftDown, p1).normalized;
            var mesh = (vertices: new List<Vector3>(), uvs: new List<Vector2>(), triangles: new List<int>());
            int count = 0;
            for (int attempt = 0; attempt < ShaftCount * 10 && count < ShaftCount; attempt++)
            {
                float width = R(3f, 7f);
                var head = new Vector3(R(LakeWestX + 10f - run.x, LakeEastX - 10f), top, LakeZ + R(-110f, 110f));
                Vector3 foot = head + run;
                float clear = ShaftClearM + width;
                if (Mathf.Abs(head.z - LakeZ) < clear || Mathf.Abs(foot.z - LakeZ) < clear || (head.z - LakeZ) * (foot.z - LakeZ) < 0f
                    || !InLake(head.x, head.z) || !InLake(foot.x, foot.z)) continue;
                foreach (Vector3 across in new[] { p1, p2 })
                {
                    int b = mesh.vertices.Count;
                    Vector3 half = across * width * 0.5f;
                    mesh.vertices.AddRange(new[] { head - half, head + half, foot + half, foot - half });
                    mesh.uvs.AddRange(new[] { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(0f, 1f) });
                    mesh.triangles.AddRange(new[] { b, b + 1, b + 2, b, b + 2, b + 3 });
                }
                count++;
            }
            GameObject go = AddTextured("Light Shafts", parent, mesh, EnsureShaft());
            var renderer = go.GetComponent<MeshRenderer>();
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            return count;
        }

        /// <summary>A shaft of light: white, see-through, soft at its sides, strongest at its head
        /// and gone by its foot, drawn from both sides.</summary>
        static Material EnsureShaft() => SeeThrough(ShaftMaterialPath, "LightShaft", 32, 128, new Color(0.85f, 0.97f, 1f, 0.5f),
            (u, w) => Mathf.Pow(Mathf.Sin(Mathf.PI * u), 1.5f) * Mathf.Pow(1f - w, 1.5f) * Mathf.SmoothStep(0f, 1f, w * 12f));

        /// <summary>An unlit see-through material drawn from both sides, its texture white with
        /// alpha(u, v) from the given function, saved as a PNG under ArtFolder.</summary>
        static Material SeeThrough(string materialPath, string textureName, int width, int height, Color colour, Func<float, float, float> alpha)
        {
            System.IO.Directory.CreateDirectory(ArtFolder);
            string texturePath = $"{ArtFolder}/{textureName}.png";
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false);
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                texture.SetPixel(x, y, new Color(1f, 1f, 1f, Mathf.Clamp01(alpha((x + 0.5f) / width, (y + 0.5f) / height))));
            System.IO.File.WriteAllBytes(texturePath, texture.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(texture);
            AssetDatabase.ImportAsset(texturePath);
            var importer = (TextureImporter)AssetImporter.GetAtPath(texturePath);
            importer.alphaIsTransparency = true;
            importer.wrapMode = TextureWrapMode.Clamp;
            importer.SaveAndReimport();

            var material = AssetDatabase.LoadAssetAtPath<Material>(materialPath);
            if (material == null)
            {
                material = new Material(Shader.Find("Universal Render Pipeline/Unlit"));
                AssetDatabase.CreateAsset(material, materialPath);
            }
            material.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>(texturePath));
            material.SetColor("_BaseColor", colour);
            material.SetFloat("_Surface", 1f);
            material.SetFloat("_Blend", 0f);
            material.SetFloat("_Cull", 0f);
            material.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
            material.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            material.SetFloat("_ZWrite", 0f);
            material.SetOverrideTag("RenderType", "Transparent");
            material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            material.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
            EditorUtility.SetDirty(material);
            return material;
        }

        // ------------------------------------------------------------------ Fjord

        // The Fjord's water down the left of its road, which runs west along the right-hand shore
        // on its viaduct, the water FjordLevelY, 35 m under the road: from FjordNorthShoreM right
        // of the road's line to about FjordSouthShoreM left of it, narrowing to FjordHeadM at its
        // head round the last bend. Every height on land goes by how far it is from the water, a
        // forested bank and then a wall to the crest on the right, a steeper wall everywhere else,
        // the ends included: measured across or along the road instead, the ground jumped where
        // the nearest stretch of road changed. Gone near any other setting's road.
        const float FjordLevelY = 0f, FjordBedY = -25f, FjordNorthShoreM = 22f, FjordSouthShoreM = -380f;
        const float FjordCrestY = 300f, FjordHeadM = -60f, FjordNarrowsM = 450f;
        const float FjordOtherClearM = 80f, FjordOtherFadeM = 200f, FjordFieldM = 10f, FjordReachM = 1100f;
        const float FallsAlongM = 420f;
        const string FallsMaterialPath = "Assets/Materials/Waterfall.mat";

        static FjordField _fjord;

        /// <summary>
        /// Where a point is from the Fjord's road, on a grid FjordFieldM square out to FjordReachM
        /// round it: how far right of the road (negative left), how far along it from its first
        /// sample, and how far from the nearest road of another setting (tunnels aside, which the
        /// Fjord's walls may bury). Land reads it millions of times, so it is worked out once.
        /// </summary>
        sealed class FjordField
        {
            readonly float _x0, _z0;
            readonly int _nx, _nz;
            readonly float[] _across, _along, _others, _shore;   // _shore: metres from the water's edge, negative in it
            public readonly float RoadEnd;      // along, where its road ends and the tunnel south begins
            public readonly int First, Last;

            public FjordField(View v, int setting)
            {
                First = Array.IndexOf(v.Setting, setting);
                Last = Array.LastIndexOf(v.Setting, setting);
                var arc = new float[v.N];
                float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;
                for (int k = First; k <= Last; k++)
                {
                    if (k > First) arc[k] = arc[k - 1] + Vector3.Distance(v.Centre[k], v.Centre[k - 1]);
                    minX = Mathf.Min(minX, v.Centre[k].x); maxX = Mathf.Max(maxX, v.Centre[k].x);
                    minZ = Mathf.Min(minZ, v.Centre[k].z); maxZ = Mathf.Max(maxZ, v.Centre[k].z);
                }
                int lastRoad = Last;
                while (lastRoad > First && v.Section[lastRoad] == TrackData.SectionTunnel) lastRoad--;
                RoadEnd = arc[lastRoad];
                var others = new List<Vector2>();
                for (int k = 0; k < v.N; k += 2)
                    if (v.Setting[k] != setting && v.Section[k] != TrackData.SectionTunnel && !v.Air(k))
                        others.Add(new Vector2(v.Centre[k].x, v.Centre[k].z));

                _x0 = minX - FjordReachM; _z0 = minZ - FjordReachM;
                _nx = Mathf.CeilToInt((maxX - minX + 2f * FjordReachM) / FjordFieldM) + 1;
                _nz = Mathf.CeilToInt((maxZ - minZ + 2f * FjordReachM) / FjordFieldM) + 1;
                _across = new float[_nx * _nz]; _along = new float[_nx * _nz]; _others = new float[_nx * _nz];
                for (int j = 0; j < _nz; j++)
                for (int i = 0; i < _nx; i++)
                {
                    var p = new Vector2(_x0 + i * FjordFieldM, _z0 + j * FjordFieldM);
                    int near = First;
                    float best = float.MaxValue;
                    for (int k = First; k <= Last; k++)
                    {
                        float d = (v.Centre[k].x - p.x) * (v.Centre[k].x - p.x) + (v.Centre[k].z - p.y) * (v.Centre[k].z - p.y);
                        if (d < best) { best = d; near = k; }
                    }
                    Vector3 c = v.Centre[near], r = Level(v.Right[near]), f = Level(v.Forward[near]);
                    float dx = p.x - c.x, dz = p.y - c.z;
                    _across[j * _nx + i] = dx * r.x + dz * r.z;
                    _along[j * _nx + i] = arc[near] + dx * f.x + dz * f.z;
                    float o = float.MaxValue;
                    foreach (Vector2 q in others) o = Mathf.Min(o, (q - p).sqrMagnitude);
                    _others[j * _nx + i] = Mathf.Sqrt(o);
                }

                // Where the water is, then how far each cell is from its edge, either way: two
                // passes of an eight-neighbour chamfer for each side.
                var water = new bool[_nx * _nz];
                for (int n = 0; n < water.Length; n++)
                    water[n] = _along[n] >= 0f && _along[n] <= RoadEnd && _across[n] < FjordNorthShoreM && _across[n] > FjordSouth(_along[n], RoadEnd);
                float[] toWater = Chamfer(water, true), toLand = Chamfer(water, false);
                _shore = new float[_nx * _nz];
                for (int n = 0; n < water.Length; n++) _shore[n] = water[n] ? -toLand[n] + FjordFieldM * 0.5f : toWater[n] - FjordFieldM * 0.5f;
            }

            /// <summary>Each cell's distance to the nearest cell whose water flag is the given one.</summary>
            float[] Chamfer(bool[] water, bool to)
            {
                float straight = FjordFieldM, diagonal = FjordFieldM * 1.41421356f;
                var d = new float[water.Length];
                for (int n = 0; n < d.Length; n++) d[n] = water[n] == to ? 0f : 1e9f;
                for (int pass = 0; pass < 2; pass++)
                {
                    int step = pass == 0 ? 1 : -1;
                    for (int j = pass == 0 ? 0 : _nz - 1; j >= 0 && j < _nz; j += step)
                    for (int i = pass == 0 ? 0 : _nx - 1; i >= 0 && i < _nx; i += step)
                    {
                        int n = j * _nx + i;
                        void Try(int ii, int jj, float cost)
                        {
                            if (ii < 0 || jj < 0 || ii >= _nx || jj >= _nz) return;
                            d[n] = Mathf.Min(d[n], d[jj * _nx + ii] + cost);
                        }
                        Try(i - step, j, straight);
                        Try(i, j - step, straight);
                        Try(i - step, j - step, diagonal);
                        Try(i + step, j - step, diagonal);
                    }
                }
                return d;
            }

            /// <summary>Across, along and from other roads at (x, z), and how far inside the grid
            /// the point is (0 at its edge, 1 from 100 m in); false outside it.</summary>
            public bool At(float x, float z, out float across, out float along, out float others, out float inside) =>
                At(x, z, out across, out along, out others, out inside, out _);

            public bool At(float x, float z, out float across, out float along, out float others, out float inside, out float shore)
            {
                float u = (x - _x0) / FjordFieldM, w = (z - _z0) / FjordFieldM;
                across = along = others = inside = shore = 0f;
                if (u < 0f || w < 0f || u >= _nx - 1 || w >= _nz - 1) return false;
                int i = (int)u, j = (int)w;
                float fu = u - i, fw = w - j;
                float Lerp2(float[] a) => Mathf.Lerp(Mathf.Lerp(a[j * _nx + i], a[j * _nx + i + 1], fu),
                                                    Mathf.Lerp(a[(j + 1) * _nx + i], a[(j + 1) * _nx + i + 1], fu), fw);
                across = Lerp2(_across); along = Lerp2(_along); others = Lerp2(_others); shore = Lerp2(_shore);
                float edge = Mathf.Min(Mathf.Min(u, _nx - 1 - u), Mathf.Min(w, _nz - 1 - w)) * FjordFieldM;
                inside = Mathf.SmoothStep(0f, 1f, edge / 200f);
                return true;
            }
        }

        static float FjordSouth(float along) => FjordSouth(along, _fjord.RoadEnd);

        /// <summary>How far left of the road the far shore is: about FjordSouthShoreM, wandering,
        /// closing in to FjordHeadM over the last FjordNarrowsM to the head.</summary>
        static float FjordSouth(float along, float roadEnd) =>
            Mathf.Lerp(FjordSouthShoreM + 60f * (2f * Mathf.PerlinNoise(along / 280f + 1.7f, 3.3f) - 1f), FjordHeadM,
                       Mathf.SmoothStep(0f, 1f, (along - (roadEnd - FjordNarrowsM)) / (FjordNarrowsM - 50f)));

        /// <summary>The Fjord's land at (x, z): under its water (water true) the bed, shelving up to
        /// the shore; on land, by its distance from the water, the right bank's forest and wall
        /// where the road runs beside it, a steeper wall elsewhere, faded out near other settings'
        /// roads and at the grid's edge. 0 where it has no say.</summary>
        static float FjordLand(float x, float z, out bool water)
        {
            water = false;
            if (_fjord == null || !_fjord.At(x, z, out float across, out float along, out float others, out float inside, out float shore)) return 0f;
            if (shore < 0f)
            {
                water = true;
                return Mathf.Lerp(-0.5f, FjordBedY, Mathf.SmoothStep(0f, 1f, -shore / 50f));
            }
            float crest = FjordCrestY * (0.85f + 0.3f * Mathf.PerlinNoise(x / 250f + 9.1f, z / 250f + 2.2f));
            float d = shore;
            float north = d < 40f ? 12f * Mathf.SmoothStep(0f, 1f, d / 40f)
                        : d < 180f ? 12f + 78f * Mathf.SmoothStep(0f, 1f, (d - 40f) / 140f)
                        : d < 400f ? 90f + (crest - 90f) * Mathf.SmoothStep(0f, 1f, (d - 180f) / 220f)
                        : d < 480f ? crest
                        : crest * (1f - Mathf.SmoothStep(0f, 1f, (d - 480f) / 400f));
            float south = d < 40f ? 40f * Mathf.SmoothStep(0f, 1f, d / 40f)
                        : d < 220f ? 40f + (crest - 40f) * Mathf.SmoothStep(0f, 1f, (d - 40f) / 180f)
                        : d < 480f ? crest
                        : crest * (1f - Mathf.SmoothStep(0f, 1f, (d - 480f) / 400f));
            // The right bank is the road's side of the water, from its first 150 m to its last.
            float right = Mathf.SmoothStep(0f, 1f, (across - FjordNorthShoreM) / 60f)
                        * Mathf.SmoothStep(0f, 1f, along / 150f) * Mathf.SmoothStep(0f, 1f, (_fjord.RoadEnd - along) / 150f);
            return Mathf.Lerp(south, north, right) * inside * Mathf.SmoothStep(0f, 1f, (others - FjordOtherClearM) / FjordOtherFadeM);
        }

        const float WallSinkM = 6f, WallSinkEdgeM = 20f;

        /// <summary>How far the ground is let down under the rock over the Fjord's walls
        /// (FjordWalls), WallSinkM inside it and nothing at its edges and ends: far off, the terrain draws
        /// a coarser mesh that stands metres proud of its heights on a wall, through the rock.</summary>
        static float FjordWallSink(float x, float z)
        {
            if (_fjord == null || !_fjord.At(x, z, out float across, out float along, out float others, out float inside)) return 0f;
            if (along < 0f || along > _fjord.RoadEnd) return 0f;
            float Band(float d, float from, float to) =>
                Mathf.SmoothStep(0f, 1f, (d - from) / WallSinkEdgeM) * Mathf.SmoothStep(0f, 1f, (to - d) / WallSinkEdgeM);
            float north = Band(across - FjordNorthShoreM, WallNorthFromM, WallNorthToM);
            float south = Band(FjordSouth(along) - across, WallSouthFromM, WallSouthToM);
            float ends = Mathf.SmoothStep(0f, 1f, along / WallSinkEdgeM) * Mathf.SmoothStep(0f, 1f, (_fjord.RoadEnd - along) / WallSinkEdgeM);
            return WallSinkM * Mathf.Max(north, south) * ends * inside * Mathf.SmoothStep(0f, 1f, (others - FjordOtherClearM) / FjordOtherFadeM);
        }

        const float WallStepM = 6f, WallLiftM = 0.8f;
        const float WallNorthFromM = 180f, WallNorthToM = 420f, WallSouthFromM = 20f, WallSouthToM = 260f;     // from each shore

        /// <summary>
        /// Rock over the Fjord's walls, either side of the water from the top of its bank to the
        /// crest: a mesh laid WallLiftM over the land, its texture in metres up the wall. The
        /// ground's own texture is laid from above, so on a wall it ran down in stripes. Each
        /// face turned up the slope, towards the water. Returns its area in square metres.
        /// </summary>
        static float FjordWalls(GameObject parent, Func<float, float, Vector3> beside)
        {
            var part = (vertices: new List<Vector3>(), uvs: new List<Vector2>(), triangles: new List<int>());
            float area = 0f;
            foreach (var (from, to, water) in new[] { (FjordNorthShoreM + WallNorthFromM, FjordNorthShoreM + WallNorthToM, -1f), (-WallSouthFromM, -WallSouthToM, 1f) })
            {
                // The south wall is measured from its own shore, which wanders: offsets from it.
                int rows = Mathf.CeilToInt(Mathf.Abs(to - from) / WallStepM), columns = Mathf.CeilToInt(_fjord.RoadEnd / WallStepM);
                int start = part.vertices.Count;
                for (int c = 0; c <= columns; c++)
                {
                    float along = c * WallStepM;
                    float south = FjordSouth(along);
                    for (int r = 0; r <= rows; r++)
                    {
                        float across = Mathf.Lerp(from, to, r / (float)rows);
                        if (water > 0f) across += south;
                        Vector3 p = beside(along, across) + Vector3.up * WallLiftM;
                        part.vertices.Add(p);
                        part.uvs.Add(new Vector2(along, p.y));
                    }
                }
                for (int c = 0; c < columns; c++)
                    for (int r = 0; r < rows; r++)
                    {
                        int a = start + c * (rows + 1) + r, b = a + 1, d = a + rows + 1, e = d + 1;
                        Vector3 n = Vector3.Cross(part.vertices[b] - part.vertices[a], part.vertices[e] - part.vertices[a]);
                        // A wall never overhangs, so its outside faces up.
                        bool flip = n.y < 0f;
                        part.triangles.AddRange(flip ? new[] { a, e, b, a, d, e } : new[] { a, b, e, a, e, d });
                        area += n.magnitude;
                    }
            }
            GameObject walls = AddTextured("Fjord Walls", parent, part, EnsureLakeCliff());
            walls.GetComponent<MeshRenderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            return area;
        }

        /// <summary>
        /// The Fjord, after its concept: the water between its walls, the viaduct's columns
        /// standing in it, conifers on the bank to the right, and a waterfall down the wall across
        /// the water. The tunnels at either end go into the cliffs through portals (Portals).
        /// </summary>
        static void Fjord(GameObject root, View v, int setting, SceneryBuilder.Growth growth)
        {
            var parent = new GameObject("Fjord");
            parent.transform.SetParent(root.transform, false);
            int first = _fjord.First, last = _fjord.Last;
            var arc = new float[v.N];
            for (int k = first + 1; k <= last; k++) arc[k] = arc[k - 1] + Vector3.Distance(v.Centre[k], v.Centre[k - 1]);
            int AtAlong(float along) { int k = first; while (k < last && arc[k] < along) k++; return k; }
            Vector3 Beside(float along, float across)
            {
                int k = AtAlong(along);
                Vector3 c = v.Centre[k] + Level(v.Right[k]) * across;
                return new Vector3(c.x, Land(c.x, c.z), c.z);
            }

            // The water, over every cell of the grid round the road the land is under.
            var water = (vertices: new List<Vector3>(), triangles: new List<int>());
            const float Cell = 16f;
            float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;
            for (int k = first; k <= last; k++)
            {
                minX = Mathf.Min(minX, v.Centre[k].x); maxX = Mathf.Max(maxX, v.Centre[k].x);
                minZ = Mathf.Min(minZ, v.Centre[k].z); maxZ = Mathf.Max(maxZ, v.Centre[k].z);
            }
            for (float az = minZ + FjordSouthShoreM - 120f; az < maxZ + FjordNorthShoreM + 40f; az += Cell)
            for (float ax = minX - 120f; ax < maxX + 120f; ax += Cell)
            {
                float bx = ax + Cell, bz = az + Cell;
                if (Mathf.Min(Mathf.Min(Land(ax, az), Land(bx, az)), Mathf.Min(Land(ax, bz), Land(bx, bz))) >= FjordLevelY) continue;
                int b = water.vertices.Count;
                water.vertices.AddRange(new[] { new Vector3(ax, FjordLevelY, az), new Vector3(ax, FjordLevelY, bz), new Vector3(bx, FjordLevelY, bz), new Vector3(bx, FjordLevelY, az) });
                water.triangles.AddRange(new[] { b, b + 1, b + 2, b, b + 2, b + 3 });
            }
            GameObject sea = ImaginaryTrackBuilder.AddMesh("Fjord Water", parent, water.vertices, water.triangles,
                                                           AssetDatabase.LoadAssetAtPath<Material>(GroundBuilder.SeaMaterialPath));
            sea.GetComponent<MeshRenderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

            // Conifers on the right bank, clear of the road, where it is not too steep to stand.
            var rng = new System.Random(17);
            float R(float a, float b) => a + (float)rng.NextDouble() * (b - a);
            string[] kinds = TreeModels.Names("conifer", 0, 1, 2);
            int trees = 0;
            for (float along = 20f; along < _fjord.RoadEnd - 40f; along += 8f)
            for (float across = FjordNorthShoreM + 30f; across < FjordNorthShoreM + 175f; across += 8f)
            {
                if (rng.NextDouble() < 0.35) continue;
                Vector3 p = Beside(along + R(-3f, 3f), across + R(-3f, 3f));
                float slope = Mathf.Max(Mathf.Abs(Land(p.x + 2f, p.z) - Land(p.x - 2f, p.z)), Mathf.Abs(Land(p.x, p.z + 2f) - Land(p.x, p.z - 2f))) / 4f;
                if (slope > 0.75f || p.y < FjordLevelY + 2f) continue;
                GameObject model = SceneryBuilder.Model(kinds[rng.Next(kinds.Length)]);
                float scale = R(10f, 20f) / model.GetComponent<MeshFilter>().sharedMesh.bounds.size.y;
                growth.Add(model, p, scale, R(0.85f, 1.15f), R(0f, Mathf.PI * 2f));
                trees++;
            }

            float faced = FjordWalls(parent, Beside);

            // The waterfall: a ribbon down the wall across the water, from its crest to the water,
            // a little off the rock, widening as it falls.
            var falls = (vertices: new List<Vector3>(), uvs: new List<Vector2>(), triangles: new List<int>());
            float south = FjordSouth(FallsAlongM);
            int fk = AtAlong(FallsAlongM);
            Vector3 along3 = Level(v.Forward[fk]), outward = Level(v.Right[fk]);
            const int Steps = 40;
            for (int i = 0; i <= Steps; i++)
            {
                float t = i / (float)Steps;
                Vector3 p = Beside(FallsAlongM, Mathf.Lerp(south - 230f, south + 4f, t));
                p.y = Mathf.Max(p.y, FjordLevelY) + 1.5f;
                p += outward * 1.5f;
                float half = Mathf.Lerp(4f, 8f, t);
                falls.vertices.Add(p - along3 * half);
                falls.vertices.Add(p + along3 * half);
                falls.uvs.Add(new Vector2(0f, t));
                falls.uvs.Add(new Vector2(1f, t));
                if (i == 0) continue;
                int b = falls.vertices.Count - 4;
                falls.triangles.AddRange(new[] { b, b + 1, b + 3, b, b + 3, b + 2 });
            }
            GameObject fall = AddTextured("Waterfall", parent, falls, SeeThrough(FallsMaterialPath, "Waterfall", 64, 64, new Color(0.95f, 0.97f, 1f, 0.9f),
                (u, w) => Mathf.Pow(Mathf.Sin(Mathf.PI * u), 0.6f) * (0.55f + 0.45f * Mathf.PerlinNoise(u * 14f, 0.3f)) * Mathf.SmoothStep(0f, 1f, w * 10f)));
            fall.GetComponent<MeshRenderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

            // The concept looks along the fjord from low over the water, the viaduct on the right;
            // then the gap from the road, and the waterfall.
            int start = AtAlong(110f);
            Vector3 eye = v.Centre[start] + Level(v.Right[start]) * -70f;
            AddView(root, "fjord", new Vector3(eye.x, 10f, eye.z), Beside(1000f, -110f) + Vector3.up * 30f);
            int gap = Array.FindIndex(v.Section, first, last - first, s => s == TrackData.SectionGap);
            if (gap > first + 40)
                AddView(root, "fjord-gap", v.Centre[gap - 40] + v.Up[gap - 40] * 3f, v.Centre[gap + 20] + v.Up[gap + 20] * 2f);
            AddView(root, "fjord-waterfall", Beside(FallsAlongM - 250f, -40f) + Vector3.up * 45f, Beside(FallsAlongM, south - 60f) + Vector3.up * 40f);
            Debug.Log($"Fjord: water in {water.triangles.Count / 6} cells, {trees} conifers, {faced / 1e6f:0.0} km² of wall faced in rock, a waterfall at {FallsAlongM:0} m along, "
                    + $"the road {_fjord.RoadEnd:0} m from tunnel to tunnel.");
        }

        /// <summary>The radius of a run of tube's glass: clear of its road's edges however it turns.</summary>
        static float LatticeRadius(View v, int first, int last)
        {
            float radius = 0f;
            for (int k = first; k <= last; k++)
                radius = Mathf.Max(radius, Mathf.Sqrt(v.TubePivot[k] * v.TubePivot[k] + Mathf.Pow(Mathf.Max(v.WidthLeft[k], v.WidthRight[k]), 2f)));
            return radius + 0.45f;
        }

        /// <summary>An emissive colour that the bloom picks up, black underneath. Flagged emissive
        /// for URP's sake (StructureModels.Lamp).</summary>
        static Material EnsureGlow(string path, Color colour, float intensity)
        {
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material == null)
            {
                material = new Material(Shader.Find("Universal Render Pipeline/Lit"));
                AssetDatabase.CreateAsset(material, path);
            }
            material.SetColor("_BaseColor", Color.black);
            material.SetColor("_EmissionColor", colour * intensity);
            material.EnableKeyword("_EMISSION");
            material.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
            EditorUtility.SetDirty(material);
            return material;
        }
    }
}
