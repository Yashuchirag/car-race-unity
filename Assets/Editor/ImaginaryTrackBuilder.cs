using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using CarRace.Track;
using CarRace.Vehicle;

namespace CarRace.UnityGame.EditorTools
{
    /// <summary>
    /// Builds the scenes of the authored 3D layouts (PLAN_IMAGINARY_CIRCUIT.md) from their files in
    /// Assets/Tracks, made by Tools/trackgen/layout3d.py: the imaginary circuit, CarRace, Build
    /// Imaginary Circuit, and the proving ground with one of each of its elements, CarRace, Build
    /// Proving Ground. Each is a time trial in the Aether, offered under IMAGINARY in the lobby.
    ///
    /// Grey, as the plan has it until the settings are dressed: the road as a slab that follows the
    /// layout's up onto the walls, round the loop and over upside down, white edge lines and a start
    /// line, an open lattice round each tube so its road can be seen from outside and the sky from
    /// inside, a concrete shell over each tunnel between two settings, columns under raised road, a
    /// pit under a gap near the ground, grass to the horizon, and the Aether on the start. The wheels
    /// stand on the layout's road as the harness's do (ImaginaryTrack, CarController.UseRoad); the
    /// slab's collider is for the car's body, and for its wheels only where the road has none.
    ///
    /// Headless: Unity.exe -batchmode -quit -projectPath D:\Dev\CarRace -executeMethod
    /// CarRace.UnityGame.EditorTools.ImaginaryTrackBuilder.BuildFromCommandLine [-layout journey] [-grey]
    /// </summary>
    public static class ImaginaryTrackBuilder
    {
        /// <summary>The layouts, by their file in Assets/Tracks, and the badge their lobby card wears.</summary>
        public static readonly (string file, string badge)[] Layouts =
        {
            ("journey", "Eight settings"), ("proving", "Test layout"),
        };

        /// <summary>-grey: every layout on plain ground, its settings left undressed, to drive a
        /// moved road before the settings are fitted to it again (2026-12-08).</summary>
        static bool Grey;

        /// <summary>A layout's scene, named for it as the circuits' are.</summary>
        public static string ScenePath(string name) => $"Assets/Scenes/{name}.unity";

        /// <summary>The scenes built so far, for the player build.</summary>
        public static IEnumerable<string> BuiltScenes()
        {
            foreach (var (file, _) in Layouts)
            {
                var json = AssetDatabase.LoadAssetAtPath<TextAsset>($"Assets/Tracks/{file}.json");
                if (json == null) continue;
                string scene = ScenePath(JsonUtility.FromJson<File3D>(json.text).name);
                if (File.Exists(scene)) yield return scene;
            }
        }

        const string AetherPath = "Assets/Cars/Aether.asset";
        const string RoadMaterialPath = "Assets/Materials/Road.mat";
        internal const string ConcreteMaterialPath = "Assets/Materials/ProvingConcrete.mat";
        const string LineMaterialPath = "Assets/Materials/RoadLine.mat";
        const string TubeMaterialPath = "Assets/Materials/ProvingTube.mat";
        const string GroundMaterialPath = "Assets/Materials/Grass.mat";
        const string VapourMaterialPath = "Assets/Materials/ThrusterVapour.mat";
        const string ParticleTemplatePath = "Packages/com.unity.render-pipelines.universal/Runtime/Materials/ParticlesUnlit.mat";

        const float ThicknessM = 0.4f;          // the layout's tube clearance is 0.45
        const int AcrossStrips = 8;             // the road's top across its width
        const float LineWidthM = 0.2f, LineInsetM = 0.25f, PaintLiftM = 0.02f;
        const float CentreLineWidthM = 0.15f;
        const int DashSamples = 2, DashEverySamples = 5;    // 4 m of line in every 10 m
        const int StartBehindSamples = 6;       // the car starts 12 m behind the line
        const float GroundY = -0.06f, GroundCellM = 10f, GroundMarginM = 400f;
        const float PitDepthM = 25f, PitBesideM = 6f, PitBelowRoadM = 5f;
        const float CuttingBesideM = 12f;   // the cutting's floor reaches this far past the road's edge
        internal const float TunnelHeightM = 7f, TunnelWallGapM = 1.5f;
        const int SupportEverySamples = 15;      // 30 m
        const float WallHeightM = 1.1f, WallTopM = 0.4f;
        const int WallPieceSamples = 250;        // 500 m of road a piece
        const float SupportSideM = 3f, SupportFromM = 3f;
        const int RingEverySamples = 5, RingSegments = 32, Ribs = 8;
        const float RingWidthM = 0.6f, RingDepthM = 0.3f, RibWidthM = 0.35f, TubeClearM = 0.6f;

        [Serializable] class Line3D { public float[] x, y, z, width_left, width_right, up_x, up_y, up_z, section, tube_radius, tube_pivot, setting, speed_ms; }
        [Serializable] class Layout3D { public string[] settings; }
        [Serializable] class File3D { public string name; public float sample_spacing_m, length_m; public Line3D centerline, racing_line; public Layout3D layout3d; }

        /// <summary>Every layout, or the one -layout names.</summary>
        public static void BuildFromCommandLine()
        {
            string[] args = Environment.GetCommandLineArgs();
            Grey = Array.IndexOf(args, "-grey") >= 0;
            int i = Array.IndexOf(args, "-layout");
            if (i >= 0 && i + 1 < args.Length) Build(args[i + 1]);
            else foreach (var (file, _) in Layouts) Build(file);
            AssetDatabase.SaveAssets();
        }

        [MenuItem("CarRace/Build Imaginary Circuit")] static void Journey() => Build("journey");
        [MenuItem("CarRace/Build Proving Ground")] static void Proving() => Build("proving");

        public static void Build(string layout)
        {
            string jsonPath = $"Assets/Tracks/{layout}.json";
            var json = AssetDatabase.LoadAssetAtPath<TextAsset>(jsonPath);
            if (json == null)
                throw new FileNotFoundException($"{jsonPath} not found. Copy the repo's Tracks_Data/{layout}.json into Assets/Tracks; see Unity/README.md.");
            var file = JsonUtility.FromJson<File3D>(json.text);
            var c = file.centerline;
            if (c.up_x == null || c.up_x.Length != c.x.Length || file.racing_line.speed_ms == null)
                throw new InvalidDataException($"{jsonPath} is not an authored 3D layout: it has no up vectors or planned speeds.");
            string scenePath = ScenePath(file.name);

            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            int carLayer = SkidpadSceneBuilder.EnsureLayer(SkidpadSceneBuilder.CarLayerName);
            SkidpadSceneBuilder.EnsureTriggerAxes();

            // Scene first, assets after: see SkidpadSceneBuilder.Build for why the order matters.
            var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
            SkidpadSceneBuilder.EnsureAsphalt();
            TrackSceneBuilder.EnsureGrassPhysics();
            CarDefinition aether = EnsureAether();
            AssetDatabase.SaveAssets();
            var asphalt = AssetDatabase.LoadAssetAtPath<PhysicsMaterial>(SkidpadSceneBuilder.AsphaltPath);
            var grass = AssetDatabase.LoadAssetAtPath<PhysicsMaterial>(TrackSceneBuilder.GrassPhysicsPath);

            // ENU to Unity, (x, y, z) to (x, z, y), the swap the harness's TrackLoader makes.
            int n = c.x.Length;
            var centre = new Vector3[n];
            var up = new Vector3[n];
            var line = new Vector3[n];
            var section = new byte[n];
            var r = file.racing_line;
            for (int i = 0; i < n; i++)
            {
                centre[i] = new Vector3(c.x[i], c.z[i], c.y[i]);
                up[i] = new Vector3(c.up_x[i], c.up_z[i], c.up_y[i]).normalized;
                line[i] = new Vector3(r.x[i], r.z[i], r.y[i]);
                section[i] = (byte)Mathf.RoundToInt(c.section[i]);
            }

            var root = new GameObject(file.name);
            var path = root.AddComponent<TrackPath>();
            path.trackName = file.name;
            path.centre = centre;
            path.line = line;
            path.widthLeft = c.width_left;
            path.widthRight = c.width_right;
            path.sampleSpacing = file.sample_spacing_m;
            path.lengthM = file.length_m;
            path.up = up;
            path.section = section;
            path.tubeRadius = c.tube_radius;
            path.tubePivot = c.tube_pivot;
            path.plannedSpeed = r.speed_ms;
            if (c.setting != null && c.setting.Length == n && file.layout3d?.settings != null)
            {
                path.setting = Array.ConvertAll(c.setting, x => Mathf.RoundToInt(x));
                path.settings = file.layout3d.settings;
            }
            TrackData track = path.ToTrackData();

            var forward = new Vector3[n];
            var right = new Vector3[n];
            for (int i = 0; i < n; i++)
            {
                Vector3 f = (centre[(i + 1) % n] - centre[(i - 1 + n) % n]).normalized;
                forward[i] = f;
                right[i] = Vector3.Cross(up[i], f).normalized;
            }
            bool Road(int i) => !track.IsAir(i) && !track.IsAir((i + 1) % n);

            var roadMaterial = SkidpadSceneBuilder.EnsureMaterial(RoadMaterialPath, new Color(0.3f, 0.3f, 0.32f), null, Vector2.one);
            SurfaceTextures.ApplyAsphalt(roadMaterial);
            var concrete = SkidpadSceneBuilder.EnsureMaterial(ConcreteMaterialPath, new Color(0.62f, 0.62f, 0.6f), null, Vector2.one);
            SurfaceTextures.Apply(concrete, Surface.Concrete);
            var paint = SkidpadSceneBuilder.EnsureMaterial(LineMaterialPath, new Color(0.95f, 0.95f, 0.95f), null, Vector2.one);
            var tubeMaterial = SkidpadSceneBuilder.EnsureMaterial(TubeMaterialPath, new Color(0.82f, 0.83f, 0.85f), null, Vector2.one);
            var groundMaterial = SkidpadSceneBuilder.EnsureMaterial(GroundMaterialPath, new Color(0.22f, 0.42f, 0.16f), null, Vector2.one);
            SurfaceTextures.Apply(groundMaterial, Surface.Grass);

            GameObject road = RoadSlab(root, centre, up, right, c.width_left, c.width_right, Road, roadMaterial, concrete, asphalt);
            Paint(root, centre, up, right, forward, c.width_left, c.width_right, Road, paint);
            int rings = Tubes(root, centre, up, section, c.tube_pivot, c.width_left, c.width_right, tubeMaterial);
            int tunnels = Tunnels(root, centre, up, right, section, c.width_left, c.width_right, concrete);
            int supports = Supports(root, centre, up, forward, right, section, concrete);
            TrackSceneBuilder.EnsureBarrierPhysics();
            float walled = Walls(root, centre, up, right, c.width_left, c.width_right, section, Road, concrete,
                                 AssetDatabase.LoadAssetAtPath<PhysicsMaterial>(TrackSceneBuilder.BarrierPhysicsPath),
                                 SkidpadSceneBuilder.EnsureLayer(TrackSceneBuilder.BarrierLayerName));
            // A layout of several settings is dressed setting by setting on its own terrain; the
            // proving ground stays grey on a plain mesh.
            string[] settings = file.layout3d?.settings ?? new string[0];
            bool dressed = settings.Length > 1 && c.setting != null && c.setting.Length == n && !Grey;
            int pitCells = 0;
            if (dressed)
            {
                var view = new ImaginarySettings.View
                {
                    Centre = centre, Up = up, Right = right, Forward = forward, Section = section,
                    Setting = Array.ConvertAll(c.setting, x => Mathf.RoundToInt(x)), Settings = settings,
                    WidthLeft = c.width_left, WidthRight = c.width_right, TubeRadius = c.tube_radius, TubePivot = c.tube_pivot,
                };
                ImaginarySettings.Dress(root, view, $"Assets/Scenes/{file.name}/Ground.asset", grass);
            }
            else pitCells = Ground(root, centre, section, c.width_left, c.width_right, groundMaterial, grass);

            // The Aether behind the line, square to the road, its origin (the centre of mass)
            // CgHeight above it and a few centimetres more, so it settles rather than starts inside.
            int start = n - StartBehindSamples;
            Quaternion facing = Quaternion.LookRotation(forward[start], up[start]);
            Vector3 position = centre[start] + up[start] * (aether.cgHeight + 0.05f);
            GameObject car = SkidpadSceneBuilder.PlaceCar(carLayer, aether, position, facing, CarModel.Aether);
            car.name = "Aether";
            var controller = new SerializedObject(car.GetComponent<CarController>());
            controller.FindProperty("ownBody").boolValue = true;
            controller.ApplyModifiedPropertiesWithoutUndo();
            // The body's collider, higher off the road and shorter than the box the circuit cars
            // share: up the Curl, a 6.5 m radius, the road rises 27 cm under the shared box's ends,
            // 2.2 m out and 30 cm up, and the suspension squats 10 cm more, so the box met the road
            // and stopped the car dead. This one clears it by about 16 cm.
            var box = car.GetComponent<BoxCollider>();
            box.center = new Vector3(0f, 0.35f, 0.1f);
            box.size = new Vector3(1.9f, 0.7f, 3.8f);
            var plumes = new SerializedObject(car.AddComponent<ThrusterPlumes>());
            plumes.FindProperty("vapour").objectReferenceValue = EnsureVapour();
            plumes.ApplyModifiedPropertiesWithoutUndo();
            var driver = new SerializedObject(car.GetComponent<DriverInput>());
            // The steering assist asks for a turn rate from the grip the car holds; the fan
            // presses the Aether down at twice its weight, and it holds about 2 g on the flat.
            driver.FindProperty("lateralGripMs2").floatValue = 18f;
            driver.ApplyModifiedPropertiesWithoutUndo();

            var timer = new SerializedObject(car.AddComponent<LapTimer>());
            timer.FindProperty("car").objectReferenceValue = car.GetComponent<Rigidbody>();
            timer.FindProperty("track").objectReferenceValue = path;
            timer.ApplyModifiedPropertiesWithoutUndo();

            var recovery = new SerializedObject(car.AddComponent<TrackRecovery>());
            recovery.FindProperty("car").objectReferenceValue = car.GetComponent<CarController>();
            recovery.FindProperty("track").objectReferenceValue = path;
            recovery.FindProperty("cgHeight").floatValue = aether.cgHeight;
            recovery.ApplyModifiedPropertiesWithoutUndo();

            var run = new SerializedObject(root.AddComponent<ImaginaryTrack>());
            run.FindProperty("track").objectReferenceValue = path;
            run.FindProperty("car").objectReferenceValue = car.GetComponent<CarController>();
            run.FindProperty("views").objectReferenceValue = root.transform.Find(ImaginarySettings.ViewsName);
            run.ApplyModifiedPropertiesWithoutUndo();

            // The road map in the bottom left corner, as on the circuits; the player alone.
            var map = new SerializedObject(root.AddComponent<MiniMap>());
            map.FindProperty("track").objectReferenceValue = path;
            var mapCars = map.FindProperty("cars");
            mapCars.arraySize = 1;
            mapCars.GetArrayElementAtIndex(0).objectReferenceValue = car.transform;
            map.ApplyModifiedPropertiesWithoutUndo();

            var underground = root.GetComponent<Underground>();
            if (underground != null)
            {
                var dark = new SerializedObject(underground);
                dark.FindProperty("car").objectReferenceValue = car.GetComponent<CarController>();
                dark.ApplyModifiedPropertiesWithoutUndo();
            }

            // The road the wheels will stand on must be under the car where it starts.
            var ribbon = new RibbonGround(track) { Hint = start };
            GroundHit below = ribbon.Probe(Bridge.ToSim(position), Bridge.ToSim(-up[start]), 2f, 0.1f);
            if (!below.Hit || Mathf.Abs(below.Distance - aether.cgHeight - 0.05f) > 0.02f)
                throw new InvalidOperationException($"The layout's road is not under the start: probe {(below.Hit ? below.Distance.ToString("0.000") : "missed")}.");
            if (road.GetComponent<MeshCollider>().sharedMaterial != asphalt)
                throw new InvalidOperationException("Road has lost its Asphalt material.");

            var camera = Camera.main;
            if (camera != null) camera.farClipPlane = 5000f;
            GraphicsSetup.AddPostProcessing(root, camera);

            Directory.CreateDirectory(Path.GetDirectoryName(scenePath));
            EditorSceneManager.SaveScene(scene, scenePath);
            // The sky and sun last: the environment bake writes the scene's lighting data beside it.
            Light sun = Array.Find(UnityEngine.Object.FindObjectsByType<Light>(FindObjectsSortMode.None), l => l.type == LightType.Directional);
            // The imaginary circuit at golden hour, as the plan has it; the proving ground in daylight.
            GraphicsSetup.SetUpSkyAndSun(sun, false, goldenHour: dressed);
            EditorSceneManager.SaveScene(scene, scenePath);
            SkidpadSceneBuilder.AddToBuildSettings(scenePath);
            RecordInCatalog(file.name, centre, file.length_m, Array.Find(Layouts, l => l.file == layout).badge ?? "Imaginary");
            Selection.activeGameObject = car;

            int inverted = 0, walls = 0;
            for (int i = 0; i < n; i++)
            {
                if (track.IsAir(i)) continue;
                if (up[i].y < -0.5f) inverted++;
                else if (Mathf.Abs(up[i].y) < 0.5f) walls++;
            }
            Debug.Log($"{file.name} built at {scenePath}: {file.length_m:0} m, {walls * file.sample_spacing_m:0} m on a wall, " +
                      $"{inverted * file.sample_spacing_m:0} m upside down, {rings} tube rings, {tunnels} tunnels, {supports} columns, " +
                      $"{walled / 1000f:0.0} km of wall, " +
                      $"{pitCells} pit cells under the gaps. Press Play; -autopilot drives it.");
        }

        /// <summary>This layout's card under IMAGINARY in the lobby: name, length, badge and
        /// outline, fitted into a unit square as the circuits' are (TrackSceneBuilder).</summary>
        static void RecordInCatalog(string name, Vector3[] centre, float lengthM, string badge)
        {
            var catalog = AssetDatabase.LoadAssetAtPath<TrackCatalog>(TrackSceneBuilder.CatalogPath);
            if (catalog == null)
            {
                catalog = ScriptableObject.CreateInstance<TrackCatalog>();
                Directory.CreateDirectory(Path.GetDirectoryName(TrackSceneBuilder.CatalogPath));
                AssetDatabase.CreateAsset(catalog, TrackSceneBuilder.CatalogPath);
            }
            float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;
            foreach (Vector3 p in centre) { minX = Mathf.Min(minX, p.x); maxX = Mathf.Max(maxX, p.x); minZ = Mathf.Min(minZ, p.z); maxZ = Mathf.Max(maxZ, p.z); }
            float span = Mathf.Max(maxX - minX, maxZ - minZ);
            var offset = new Vector2((span - (maxX - minX)) * 0.5f, (span - (maxZ - minZ)) * 0.5f);
            int step = Mathf.Max(1, centre.Length / 240);
            var outline = new List<Vector2>();
            for (int i = 0; i < centre.Length; i += step)
                outline.Add((new Vector2(centre[i].x - minX, centre[i].z - minZ) + offset) / span);

            var entry = catalog.entries.Find(e => e.scene == name);
            if (entry == null) catalog.entries.Add(entry = new TrackCatalog.Entry { scene = name });
            entry.displayName = name;
            entry.theme = badge;
            entry.lengthKm = lengthM / 1000f;
            entry.outline = outline.ToArray();
            entry.corners = new Vector2[0];
            entry.imaginary = true;
            catalog.entries.Sort((a, b) => string.CompareOrdinal(a.displayName, b.displayName));
            EditorUtility.SetDirty(catalog);
            AssetDatabase.SaveAssets();
        }

        /// <summary>
        /// A concrete shell over each tunnel, the covered road that joins two settings and hides
        /// the change of world: walls TunnelWallGapM out from the road's edges and a roof
        /// TunnelHeightM over it, following the road up and round, seen from inside and out.
        /// Returns the number of tunnels.
        /// </summary>
        static int Tunnels(GameObject root, Vector3[] centre, Vector3[] up, Vector3[] right, byte[] section,
                           float[] widthLeft, float[] widthRight, Material material)
        {
            int n = centre.Length, count = 0;
            var vertices = new List<Vector3>();
            var triangles = new List<int>();
            for (int first = 0; first < n; first++)
            {
                if (section[first] != TrackData.SectionTunnel || section[(first - 1 + n) % n] == TrackData.SectionTunnel) continue;
                int last = first;
                while (section[(last + 1) % n] == TrackData.SectionTunnel && last - first < n) last++;
                var rings = new List<Vector3[]>();
                for (int i = first; i <= last + 1; i++)
                {
                    int k = i % n;
                    Vector3 l = centre[k] - right[k] * (widthLeft[k] + TunnelWallGapM), r = centre[k] + right[k] * (widthRight[k] + TunnelWallGapM);
                    Vector3 below = -up[k] * ThicknessM, over = up[k] * TunnelHeightM;
                    rings.Add(new[] { l + below, l + over, r + over, r + below });
                }
                Extrude(vertices, triangles, rings);
                count++;
                first = last;
            }
            AddMesh("Tunnels", root, vertices, triangles, material);
            return count;
        }

        /// <summary>
        /// Square concrete columns under raised road, every SupportEverySamples where the road's
        /// underside is more than SupportFromM over the ground and the road is near level: not
        /// under a loop or the Curl, whose road is overhead, nor in a tube, nor where it flies;
        /// nor where another stretch of road passes beneath, which the column stood in the middle
        /// of with nothing to hit (your drive, 2026-12-09: the Curl's columns through the start
        /// straight). Returns the number of columns.
        /// </summary>
        static int Supports(GameObject root, Vector3[] centre, Vector3[] up, Vector3[] forward, Vector3[] right,
                            byte[] section, Material material)
        {
            var vertices = new List<Vector3>();
            var triangles = new List<int>();
            int count = 0;
            for (int i = 0; i < centre.Length; i += SupportEverySamples)
            {
                byte kind = section[i];
                if (kind != TrackData.SectionRoad && kind != TrackData.SectionTunnel && kind != TrackData.SectionWall) continue;
                float top = centre[i].y - ThicknessM;
                if (up[i].y < 0.95f || top - GroundY < SupportFromM) continue;
                if (RoadBeneath(centre, i, top)) continue;
                Vector3 across = new Vector3(right[i].x, 0f, right[i].z).normalized * SupportSideM;
                Vector3 along = new Vector3(forward[i].x, 0f, forward[i].z).normalized * SupportSideM;
                Vector3 foot = new Vector3(centre[i].x, GroundY, centre[i].z) - along * 0.5f;
                Box(vertices, triangles, foot, foot + Vector3.up * (top - GroundY), across, along);
                count++;
            }
            AddMesh("Columns", root, vertices, triangles, material);
            return count;
        }

        const float BeneathClearM = 14f;   // the widest road's half width and a little more

        /// <summary>True if road other than the stretch round <paramref name="i"/> passes under the
        /// column there, within BeneathClearM of it across and anywhere between the ground and
        /// <paramref name="top"/>.</summary>
        static bool RoadBeneath(Vector3[] centre, int i, float top)
        {
            int n = centre.Length, near = 100;   // 200 m either way is the column's own road
            for (int j = 0; j < n; j++)
            {
                int apart = Mathf.Abs(j - i);
                if (Mathf.Min(apart, n - apart) < near) continue;
                Vector3 p = centre[j];
                if (p.y >= top || p.y < GroundY) continue;
                float dx = p.x - centre[i].x, dz = p.z - centre[i].z;
                if (dx * dx + dz * dz < BeneathClearM * BeneathClearM) return true;
            }
            return false;
        }

        /// <summary>
        /// A low concrete wall along both edges of the road, the Curl, loops and tubes included, so a
        /// car run wide at speed is held on it rather than thrown off: your drive, 2026-10-17, with
        /// no edge to the road, a little too fast went off it. Its inner face stands on the road's
        /// edge, square to the road, WallHeightM up and WallTopM thick, down to the slab's underside.
        /// In the tubes too, turning with the road: their lattice is only to be seen, with no collider,
        /// so a car run wide on a twist went out through it (your drive, 2026-12-09). Not in a tunnel,
        /// whose shell is its wall, and broken where the road flies.
        /// In pieces of WallPieceSamples, so each is culled on its own. Returns metres of wall.
        /// </summary>
        static float Walls(GameObject root, Vector3[] centre, Vector3[] up, Vector3[] right, float[] widthLeft, float[] widthRight,
                           byte[] section, Func<int, bool> road, Material material, PhysicsMaterial surface, int layer)
        {
            int n = centre.Length;
            bool Walled(int i) => road(i) && section[i] != TrackData.SectionTunnel;
            var parent = new GameObject("Walls");
            parent.transform.SetParent(root.transform, false);
            float metres = 0f;
            int piece = 0;
            for (int start = 0; start < n; start += WallPieceSamples)
            {
                var vertices = new List<Vector3>();
                var triangles = new List<int>();
                foreach (int side in new[] { -1, 1 })
                {
                    var rings = new List<Vector3[]>();
                    for (int i = start; i <= Mathf.Min(start + WallPieceSamples, n); i++)
                    {
                        int k = i % n;
                        bool on = Walled(k) || i > start && Walled(i - 1);
                        if (on)
                        {
                            Vector3 edge = centre[k] + right[k] * side * (side < 0 ? widthLeft[k] : widthRight[k]);
                            Vector3 outward = right[k] * side * WallTopM;
                            rings.Add(new[] { edge, edge + up[k] * WallHeightM, edge + up[k] * WallHeightM + outward,
                                              edge + outward - up[k] * ThicknessM, edge });
                            if (rings.Count > 1) metres += Vector3.Distance(centre[k], centre[(k - 1 + n) % n]);
                        }
                        if ((!on || i == Mathf.Min(start + WallPieceSamples, n)) && rings.Count > 1)
                        {
                            Extrude(vertices, triangles, rings);
                            rings.Clear();
                        }
                        else if (!on) rings.Clear();
                    }
                }
                if (vertices.Count == 0) continue;
                GameObject wall = AddMesh($"Wall {piece++}", parent, vertices, triangles, material);
                wall.layer = layer;
                var collider = wall.AddComponent<MeshCollider>();
                collider.sharedMaterial = surface;
                GameObjectUtility.SetStaticEditorFlags(wall, StaticEditorFlags.BatchingStatic);
            }
            return metres / 2f;
        }

        /// <summary>Quads between each ring and the next, both windings with their own vertices,
        /// so the shell lights right from inside and out.</summary>
        internal static void Extrude(List<Vector3> vertices, List<int> triangles, List<Vector3[]> rings)
        {
            for (int r = 0; r + 1 < rings.Count; r++)
            {
                Vector3[] a = rings[r], b = rings[r + 1];
                for (int k = 0; k + 1 < a.Length; k++)
                {
                    foreach (bool flip in new[] { false, true })
                    {
                        int v = vertices.Count;
                        vertices.AddRange(new[] { a[k], a[k + 1], b[k + 1], b[k] });
                        triangles.AddRange(flip ? new[] { v, v + 2, v + 1, v, v + 3, v + 2 } : new[] { v, v + 1, v + 2, v, v + 2, v + 3 });
                    }
                }
            }
        }

        internal static GameObject AddMesh(string name, GameObject root, List<Vector3> vertices, List<int> triangles, Material material)
        {
            var mesh = new Mesh { name = name, indexFormat = IndexFormat.UInt32 };
            mesh.SetVertices(vertices);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            var go = new GameObject(name);
            go.transform.SetParent(root.transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = material;
            return go;
        }

        /// <summary>The thrusters' vapour: URP's particle material, soft and see-through, a
        /// little blue.</summary>
        static Material EnsureVapour()
        {
            var material = AssetDatabase.LoadAssetAtPath<Material>(VapourMaterialPath);
            if (material != null) return material;
            var template = AssetDatabase.LoadAssetAtPath<Material>(ParticleTemplatePath);
            if (template == null) throw new FileNotFoundException($"{ParticleTemplatePath} is missing: is URP installed?");
            material = new Material(template) { name = "ThrusterVapour" };
            material.SetColor("_BaseColor", new Color(0.95f, 0.97f, 1f, 0.6f));
            AssetDatabase.CreateAsset(material, VapourMaterialPath);
            return material;
        }

        /// <summary>The harness's Aether, number for number, written over the asset at every
        /// build: it is tuned there, against its checks, not here.</summary>
        static CarDefinition EnsureAether()
        {
            var definition = AssetDatabase.LoadAssetAtPath<CarDefinition>(AetherPath);
            if (definition == null)
            {
                definition = ScriptableObject.CreateInstance<CarDefinition>();
                Directory.CreateDirectory(Path.GetDirectoryName(AetherPath));
                AssetDatabase.CreateAsset(definition, AetherPath);
            }
            definition.CopyFrom(CarConfig.Aether());
            EditorUtility.SetDirty(definition);
            return definition;
        }

        /// <summary>
        /// The road as a slab ThicknessM deep: its top across the width in AcrossStrips strips,
        /// which follows the road's twist closely, its underside, and its two sides, in two
        /// submeshes (asphalt on top, concrete for the rest). Nothing where the layout flies.
        /// </summary>
        static GameObject RoadSlab(GameObject root, Vector3[] centre, Vector3[] up, Vector3[] right,
                                   float[] widthLeft, float[] widthRight, Func<int, bool> road,
                                   Material top, Material rest, PhysicsMaterial surface)
        {
            int n = centre.Length;
            var vertices = new List<Vector3>();
            var uv = new List<Vector2>();
            var topTriangles = new List<int>();
            var restTriangles = new List<int>();
            int row = AcrossStrips + 1;
            float s = 0f;

            // Top and underside, row by row; the underside's rows follow the top's.
            int topStart = vertices.Count;
            for (int i = 0; i < n; i++)
            {
                if (i > 0) s += Vector3.Distance(centre[i], centre[i - 1]);
                for (int k = 0; k < row; k++)
                {
                    float lateral = Mathf.Lerp(-widthLeft[i], widthRight[i], k / (float)AcrossStrips);
                    vertices.Add(centre[i] + right[i] * lateral);
                    uv.Add(new Vector2(lateral, s));
                }
            }
            int bottomStart = vertices.Count;
            for (int i = 0; i < n; i++)
                for (int k = 0; k < row; k++)
                {
                    vertices.Add(vertices[topStart + i * row + k] - up[i] * ThicknessM);
                    uv.Add(uv[topStart + i * row + k]);
                }

            // The sides: top edge and bottom edge at each sample, left then right.
            int sideStart = vertices.Count;
            s = 0f;
            for (int i = 0; i < n; i++)
            {
                if (i > 0) s += Vector3.Distance(centre[i], centre[i - 1]);
                foreach (int k in new[] { 0, AcrossStrips })
                {
                    vertices.Add(vertices[topStart + i * row + k]);
                    vertices.Add(vertices[bottomStart + i * row + k]);
                    uv.Add(new Vector2(0f, s));
                    uv.Add(new Vector2(ThicknessM, s));
                }
            }

            for (int i = 0; i < n; i++)
            {
                if (!road(i)) continue;
                int j = (i + 1) % n;
                for (int k = 0; k < AcrossStrips; k++)
                {
                    // Clockwise seen from the road's up: front faces face up.
                    int a = topStart + i * row + k, b = a + 1, cc = topStart + j * row + k, d = cc + 1;
                    topTriangles.AddRange(new[] { a, cc, d, a, d, b });
                    int ba = bottomStart + i * row + k, bb = ba + 1, bc = bottomStart + j * row + k, bd = bc + 1;
                    restTriangles.AddRange(new[] { ba, bd, bc, ba, bb, bd });
                }
                // Left side faces left, right side faces right.
                int lt = sideStart + i * 4, lb = lt + 1, rt = lt + 2, rb = lt + 3;
                int nlt = sideStart + j * 4, nlb = nlt + 1, nrt = nlt + 2, nrb = nlt + 3;
                restTriangles.AddRange(new[] { lt, lb, nlb, lt, nlb, nlt });
                restTriangles.AddRange(new[] { rt, nrt, nrb, rt, nrb, rb });
            }

            var mesh = new Mesh { name = "Road Slab", indexFormat = IndexFormat.UInt32 };
            mesh.SetVertices(vertices);
            mesh.SetUVs(0, uv);
            mesh.subMeshCount = 2;
            mesh.SetTriangles(topTriangles, 0);
            mesh.SetTriangles(restTriangles, 1);
            mesh.RecalculateNormals();
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();

            var go = new GameObject("Road");
            go.transform.SetParent(root.transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterials = new[] { top, rest };
            var collider = go.AddComponent<MeshCollider>();
            collider.sharedMesh = mesh;
            collider.sharedMaterial = surface;
            return go;
        }

        /// <summary>White lines just inside both edges, a dashed line down the middle as every
        /// concept render has, and a start line across the road.</summary>
        static void Paint(GameObject root, Vector3[] centre, Vector3[] up, Vector3[] right, Vector3[] forward,
                          float[] widthLeft, float[] widthRight, Func<int, bool> road, Material paint)
        {
            int n = centre.Length;
            var vertices = new List<Vector3>();
            var triangles = new List<int>();
            for (int i = 0; i < n; i++)
            {
                Vector3 lift = up[i] * PaintLiftM;
                float leftOuter = -widthLeft[i] + LineInsetM, rightOuter = widthRight[i] - LineInsetM;
                float middle = (widthRight[i] - widthLeft[i]) * 0.5f;
                vertices.Add(centre[i] + lift + right[i] * leftOuter);
                vertices.Add(centre[i] + lift + right[i] * (leftOuter + LineWidthM));
                vertices.Add(centre[i] + lift + right[i] * (rightOuter - LineWidthM));
                vertices.Add(centre[i] + lift + right[i] * rightOuter);
                vertices.Add(centre[i] + lift + right[i] * (middle - CentreLineWidthM * 0.5f));
                vertices.Add(centre[i] + lift + right[i] * (middle + CentreLineWidthM * 0.5f));
            }
            for (int i = 0; i < n; i++)
            {
                if (!road(i)) continue;
                int a = i * 6, b = ((i + 1) % n) * 6;
                for (int side = 0; side < 4; side += 2)
                    triangles.AddRange(new[] { a + side, b + side, b + side + 1, a + side, b + side + 1, a + side + 1 });
                if (i % DashEverySamples < DashSamples)
                    triangles.AddRange(new[] { a + 4, b + 4, b + 5, a + 4, b + 5, a + 5 });
            }
            // The start line, at sample 0, 0.8 m along the road.
            int s0 = vertices.Count;
            Vector3 l = centre[0] + up[0] * (PaintLiftM + 0.005f) - right[0] * (widthLeft[0] - LineInsetM);
            Vector3 rr = centre[0] + up[0] * (PaintLiftM + 0.005f) + right[0] * (widthRight[0] - LineInsetM);
            Vector3 along = forward[0] * 0.8f;
            vertices.AddRange(new[] { l, rr, l + along, rr + along });
            triangles.AddRange(new[] { s0, s0 + 2, s0 + 3, s0, s0 + 3, s0 + 1 });

            var mesh = new Mesh { name = "Road Paint", indexFormat = IndexFormat.UInt32 };
            mesh.SetVertices(vertices);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            var go = new GameObject("Road Paint");
            go.transform.SetParent(root.transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = paint;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
        }

        /// <summary>
        /// An open lattice round each run of tube: a ring every RingEverySamples and Ribs along it,
        /// centred on the axis the road turns about and wide enough to clear the road's edges
        /// (the layout's 14 m road is wider than its 8 m tube; PROGRESS.md, section 6). No collider:
        /// it is there to be seen. Returns the number of rings.
        /// </summary>
        static int Tubes(GameObject root, Vector3[] centre, Vector3[] up, byte[] section, float[] pivot,
                         float[] widthLeft, float[] widthRight, Material material)
        {
            int n = centre.Length;
            var vertices = new List<Vector3>();
            var triangles = new List<int>();
            int rings = 0;
            Vector3 Axis(int i) => centre[i] + up[i] * pivot[i];

            for (int first = 0; first < n; first++)
            {
                if (section[first] != TrackData.SectionTube || section[(first - 1 + n) % n] == TrackData.SectionTube) continue;
                int last = first;
                while (section[(last + 1) % n] == TrackData.SectionTube && last - first < n) last++;

                float radius = 0f;
                for (int i = first; i <= last; i++)
                    radius = Mathf.Max(radius, Mathf.Sqrt(pivot[i % n] * pivot[i % n] + Mathf.Pow(Mathf.Max(widthLeft[i % n], widthRight[i % n]), 2f)));
                radius += TubeClearM;

                Vector3 direction = (Axis(last % n) - Axis(first)).normalized;
                Vector3 e1 = (Vector3.up - direction * Vector3.Dot(Vector3.up, direction)).normalized;
                Vector3 e2 = Vector3.Cross(direction, e1);
                Vector3 Around(float angle) => e1 * Mathf.Cos(angle) + e2 * Mathf.Sin(angle);

                for (int i = first; i <= last; i++)
                {
                    if ((i - first) % RingEverySamples != 0 && i != last) continue;
                    Vector3 axis = Axis(i % n);
                    for (int k = 0; k < RingSegments; k++)
                    {
                        float a0 = 2f * Mathf.PI * k / RingSegments, a1 = 2f * Mathf.PI * (k + 1) / RingSegments;
                        Box(vertices, triangles,
                            axis + Around(a0) * radius, axis + Around(a1) * radius,
                            direction * RingWidthM, Around((a0 + a1) * 0.5f) * RingDepthM);
                    }
                    rings++;
                }
                for (int rib = 0; rib < Ribs; rib++)
                {
                    float angle = 2f * Mathf.PI * (rib + 0.5f) / Ribs;
                    Vector3 from = Axis(first) + Around(angle) * (radius + RingDepthM * 0.5f);
                    Vector3 to = Axis(last % n) + Around(angle) * (radius + RingDepthM * 0.5f);
                    Vector3 tangential = Vector3.Cross(direction, Around(angle)) * RibWidthM;
                    Box(vertices, triangles, from - tangential * 0.5f, to - tangential * 0.5f, tangential, Around(angle) * RingDepthM * 0.5f);
                }
                first = last;
            }

            var mesh = new Mesh { name = "Tube Lattice", indexFormat = IndexFormat.UInt32 };
            mesh.SetVertices(vertices);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            var go = new GameObject("Tube Lattice");
            go.transform.SetParent(root.transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = material;
            return rings;
        }

        /// <summary>A box from the edge a to b, <paramref name="width"/> across it and
        /// <paramref name="depth"/> out from it, with its own vertices for flat faces.</summary>
        internal static void Box(List<Vector3> vertices, List<int> triangles, Vector3 a, Vector3 b, Vector3 width, Vector3 depth)
        {
            Vector3 w = width * 0.5f;
            Vector3[] corners =
            {
                a - w, b - w, b + w, a + w,                     // the face on the edge
                a - w + depth, b - w + depth, b + w + depth, a + w + depth,
            };
            Vector3 middle = (a + b) * 0.5f + depth * 0.5f;
            int[][] faces =
            {
                new[] { 0, 1, 2, 3 }, new[] { 7, 6, 5, 4 }, new[] { 0, 4, 5, 1 },
                new[] { 1, 5, 6, 2 }, new[] { 2, 6, 7, 3 }, new[] { 3, 7, 4, 0 },
            };
            foreach (int[] face in faces)
            {
                int v = vertices.Count;
                foreach (int corner in face) vertices.Add(corners[corner]);
                // Which way the corners run depends on which way round the tube the box lies, so
                // each face is wound to face out of the box: Unity's front faces are clockwise,
                // which is the side Cross(v1 - v0, v2 - v0) points to.
                Vector3 outward = (corners[face[0]] + corners[face[2]]) * 0.5f - middle;
                bool flip = Vector3.Dot(Vector3.Cross(corners[face[1]] - corners[face[0]], corners[face[2]] - corners[face[0]]), outward) < 0f;
                triangles.AddRange(flip ? new[] { v, v + 2, v + 1, v, v + 3, v + 2 } : new[] { v, v + 1, v + 2, v, v + 2, v + 3 });
            }
        }

        /// <summary>
        /// Grass out to GroundMarginM past the layout, just under the road where it lies on the
        /// ground, with a pit PitDepthM deep under the gap, so the gap is a gap; and cut down to
        /// just under the road, CuttingBesideM either side, where road or tunnel runs below it: the
        /// 30 km layout goes 159 m down into the Red Canyon, and on flat grass that road was
        /// under the grass, where it seemed to vanish (your drive, 2026-12-09). Returns the
        /// number of ground points in the pit.
        /// </summary>
        static int Ground(GameObject root, Vector3[] centre, byte[] section, float[] widthLeft, float[] widthRight,
                          Material material, PhysicsMaterial surface)
        {
            float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;
            var gap = new List<(Vector2 at, float reach)>();
            for (int i = 0; i < centre.Length; i++)
            {
                minX = Mathf.Min(minX, centre[i].x); maxX = Mathf.Max(maxX, centre[i].x);
                minZ = Mathf.Min(minZ, centre[i].z); maxZ = Mathf.Max(maxZ, centre[i].z);
                // A gap high over the ground is deep enough already.
                if (section[i] == TrackData.SectionGap && centre[i].y - GroundY < PitBelowRoadM)
                    gap.Add((new Vector2(centre[i].x, centre[i].z), Mathf.Max(widthLeft[i], widthRight[i]) + PitBesideM));
            }
            minX -= GroundMarginM; maxX += GroundMarginM; minZ -= GroundMarginM; maxZ += GroundMarginM;
            int nx = Mathf.CeilToInt((maxX - minX) / GroundCellM) + 1, nz = Mathf.CeilToInt((maxZ - minZ) / GroundCellM) + 1;

            // The cutting: each point's height is the lowest road near it, under the slab.
            var cut = new Dictionary<int, float>();
            int reach = Mathf.CeilToInt(CuttingBesideM / GroundCellM) + 1;
            for (int i = 0; i < centre.Length; i++)
            {
                byte kind = section[i];
                // Tunnels too: stopped at a sunken tunnel's mouth, the cutting rose from the road to
                // the grass in one cell, a wall across it that stopped the autopilot at 383 km/h.
                if (kind == TrackData.SectionGap || kind == TrackData.SectionFlight) continue;
                float floor = centre[i].y - ThicknessM - 0.3f;
                if (floor >= GroundY) continue;
                int cx = Mathf.RoundToInt((centre[i].x - minX) / GroundCellM), cz = Mathf.RoundToInt((centre[i].z - minZ) / GroundCellM);
                float side = Mathf.Max(widthLeft[i], widthRight[i]) + CuttingBesideM;
                for (int dz = -reach - 2; dz <= reach + 2; dz++)
                    for (int dx = -reach - 2; dx <= reach + 2; dx++)
                    {
                        int ix = cx + dx, iz = cz + dz;
                        if (ix < 0 || iz < 0 || ix >= nx || iz >= nz) continue;
                        float x = minX + ix * GroundCellM - centre[i].x, z = minZ + iz * GroundCellM - centre[i].z;
                        if (x * x + z * z > side * side) continue;
                        int key = iz * nx + ix;
                        if (!cut.TryGetValue(key, out float y) || floor < y) cut[key] = floor;
                    }
            }

            var vertices = new Vector3[nx * nz];
            var uv = new Vector2[nx * nz];
            int pit = 0;
            for (int iz = 0; iz < nz; iz++)
                for (int ix = 0; ix < nx; ix++)
                {
                    float x = minX + ix * GroundCellM, z = minZ + iz * GroundCellM;
                    bool inPit = gap.Exists(g => (g.at - new Vector2(x, z)).sqrMagnitude < g.reach * g.reach);
                    if (inPit) pit++;
                    float y = inPit ? GroundY - PitDepthM : GroundY;
                    if (cut.TryGetValue(iz * nx + ix, out float floor)) y = Mathf.Min(y, floor);
                    vertices[iz * nx + ix] = new Vector3(x, y, z);
                    uv[iz * nx + ix] = new Vector2(x, z);
                }
            var triangles = new int[(nx - 1) * (nz - 1) * 6];
            int t = 0;
            for (int iz = 0; iz < nz - 1; iz++)
                for (int ix = 0; ix < nx - 1; ix++)
                {
                    int a = iz * nx + ix, b = a + 1, cc = a + nx, d = cc + 1;
                    triangles[t++] = a; triangles[t++] = cc; triangles[t++] = d;
                    triangles[t++] = a; triangles[t++] = d; triangles[t++] = b;
                }

            var mesh = new Mesh { name = "Ground", indexFormat = IndexFormat.UInt32 };
            mesh.vertices = vertices;
            mesh.uv = uv;
            mesh.triangles = triangles;
            mesh.RecalculateNormals();
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            var go = new GameObject("Ground");
            go.transform.SetParent(root.transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = material;
            var collider = go.AddComponent<MeshCollider>();
            collider.sharedMesh = mesh;
            collider.sharedMaterial = surface;
            return pit;
        }
    }
}
