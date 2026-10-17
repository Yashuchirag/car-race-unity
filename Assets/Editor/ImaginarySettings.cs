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

        const float TerrainMarginM = 1500f, TerrainBaseY = -60f, TerrainHeightM = 400f;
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
            Terrain terrain = Ground(root, v, groundPath, grass);
            var growth = new SceneryBuilder.Growth(terrain);
            var dark = new List<Vector2Int>();
            if (v.SettingIndex("Spaceport") >= 0) Spaceport(root, v, v.SettingIndex("Spaceport"));
            if (v.SettingIndex("Glass City") >= 0) GlassCity(root, v, v.SettingIndex("Glass City"), growth);
            if (v.SettingIndex("Neon Tube") >= 0) NeonTube(root, v, v.SettingIndex("Neon Tube"), dark);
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
        /// bay and the Neon Tube's ridge.</summary>
        static float Land(float x, float z)
        {
            float bay = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(BayWestM - 200f, BayWestM, x));
            float seaward = ShoreLine(x) - z;
            float sea = Mathf.Lerp(0.3f, SeabedY, Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-20f, 140f, seaward)));
            return Mathf.Lerp(0f, Mathf.Min(0f, sea), bay * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-60f, 0f, seaward)))
                   + Ridge(x, z);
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
                float bestWeight = 0f, roadHeight = 0f, floor = float.MaxValue, tunnelFloor = float.MaxValue;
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
                        if (weight > bestWeight)
                        {
                            bestWeight = weight;
                            roadHeight = v.Centre[k].y - UnderRoadM;
                        }
                    }
                }
                h = Mathf.Lerp(h, roadHeight, bestWeight);
                if (floor < float.MaxValue) h = Mathf.Min(h, floor);
                // Nothing between a buried tunnel's floor and a metre over its roof: near its mouth,
                // where the hill is lower than that, the tunnel stands in a cutting.
                if (tunnelFloor < float.MaxValue && h > tunnelFloor - UnderRoadM && h < tunnelFloor + ImaginaryTrackBuilder.TunnelHeightM + 1f)
                    h = tunnelFloor - UnderRoadM;
                heights[j, i] = Mathf.Clamp01((h - origin.y) / size.y);
            }

            var data = new TerrainData { heightmapResolution = TerrainResolution, size = size };
            data.SetHeights(0, 0, heights);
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

            Sea(root, origin, size);
            return terrain;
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
        /// has it, sand where the land meets the bay, grass over the Neon Tube's ridge and rock
        /// where grass would be steep. Which setting's road is nearest is worked out on a coarse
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
                float beach = land < 0.25f && x > BayWestM - 200f && ShoreLine(x) - z > -60f ? 1f : 0f;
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

            int rings = TubeGlass(parent, v, setting);
            // The concept looks down the tube from above, towers either side.
            AddView(root, "glass-city", new Vector3(800f, 30f, 300f), new Vector3(768f, 0f, 520f));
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
        /// and a ring of cyan light every 14 m. Returns the number of rings.
        /// </summary>
        static int TubeGlass(GameObject parent, View v, int setting)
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

                for (int k = first + 3; k <= last - 3; k += 7)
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
            GameObject glow = ImaginaryTrackBuilder.AddMesh("Tube Light", parent, light.vertices, light.triangles,
                                                            EnsureGlow(EdgeGlowPath, new Color(0.2f, 0.85f, 1f), 3f));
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

        /// <summary>The radius of a run of tube's glass: clear of its road's edges however it turns.</summary>
        static float LatticeRadius(View v, int first, int last)
        {
            float radius = 0f;
            for (int k = first; k <= last; k++)
                radius = Mathf.Max(radius, Mathf.Sqrt(v.TubePivot[k] * v.TubePivot[k] + Mathf.Pow(Mathf.Max(v.WidthLeft[k], v.WidthRight[k]), 2f)));
            return radius + 0.45f;
        }

        /// <summary>An emissive colour that the bloom picks up, black underneath.</summary>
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
            material.globalIlluminationFlags = MaterialGlobalIlluminationFlags.None;
            EditorUtility.SetDirty(material);
            return material;
        }
    }
}
