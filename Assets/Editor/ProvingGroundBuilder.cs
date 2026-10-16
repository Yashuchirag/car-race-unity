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
    /// Builds the proving ground (PLAN_IMAGINARY_CIRCUIT.md, stage 3) from Assets/Tracks/proving.json,
    /// an authored 3D layout from Tools/trackgen/layout3d.py: CarRace, Build Proving Ground.
    ///
    /// Grey, as the plan has it until the settings are dressed: the road as a slab that follows the
    /// layout's up onto the walls, round the loop and over upside down, white edge lines and a start
    /// line, an open lattice round each tube so its road can be seen from outside and the sky from
    /// inside, a pit under the gap, grass to the horizon, and the Aether on the start. The wheels
    /// stand on the layout's road as the harness's do (ProvingGround, CarController.UseRoad); the
    /// slab's collider is for the car's body, and for its wheels only where the road has none.
    ///
    /// Headless: Unity.exe -batchmode -quit -projectPath D:\Dev\CarRace -executeMethod
    /// CarRace.UnityGame.EditorTools.ProvingGroundBuilder.BuildFromCommandLine
    /// </summary>
    public static class ProvingGroundBuilder
    {
        const string JsonPath = "Assets/Tracks/proving.json";
        public const string ScenePath = "Assets/Scenes/Proving Ground.unity";
        const string AetherPath = "Assets/Cars/Aether.asset";
        const string RoadMaterialPath = "Assets/Materials/Road.mat";
        const string ConcreteMaterialPath = "Assets/Materials/ProvingConcrete.mat";
        const string LineMaterialPath = "Assets/Materials/RoadLine.mat";
        const string TubeMaterialPath = "Assets/Materials/ProvingTube.mat";
        const string GroundMaterialPath = "Assets/Materials/Grass.mat";
        const string VapourMaterialPath = "Assets/Materials/ThrusterVapour.mat";
        const string ParticleTemplatePath = "Packages/com.unity.render-pipelines.universal/Runtime/Materials/ParticlesUnlit.mat";

        const float ThicknessM = 0.4f;          // the layout's tube clearance is 0.45
        const int AcrossStrips = 8;             // the road's top across its width
        const float LineWidthM = 0.2f, LineInsetM = 0.25f, PaintLiftM = 0.02f;
        const int StartBehindSamples = 6;       // the car starts 12 m behind the line
        const float GroundY = -0.06f, GroundCellM = 10f, GroundMarginM = 400f;
        const float PitDepthM = 25f, PitBesideM = 6f;
        const int RingEverySamples = 5, RingSegments = 32, Ribs = 8;
        const float RingWidthM = 0.6f, RingDepthM = 0.3f, RibWidthM = 0.35f, TubeClearM = 0.6f;

        [Serializable] class Line3D { public float[] x, y, z, width_left, width_right, up_x, up_y, up_z, section, tube_radius, tube_pivot, speed_ms; }
        [Serializable] class File3D { public string name; public float sample_spacing_m, length_m; public Line3D centerline, racing_line; }

        public static void BuildFromCommandLine()
        {
            Build();
            AssetDatabase.SaveAssets();
        }

        [MenuItem("CarRace/Build Proving Ground")]
        public static void Build()
        {
            var json = AssetDatabase.LoadAssetAtPath<TextAsset>(JsonPath);
            if (json == null)
                throw new FileNotFoundException($"{JsonPath} not found. Copy the repo's Tracks_Data/proving.json into Assets/Tracks; see Unity/README.md.");
            var file = JsonUtility.FromJson<File3D>(json.text);
            var c = file.centerline;
            if (c.up_x == null || c.up_x.Length != c.x.Length || file.racing_line.speed_ms == null)
                throw new InvalidDataException($"{JsonPath} is not an authored 3D layout: it has no up vectors or planned speeds.");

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
            int pitCells = Ground(root, centre, section, c.width_left, c.width_right, groundMaterial, grass);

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

            var proving = new SerializedObject(root.AddComponent<ProvingGround>());
            proving.FindProperty("track").objectReferenceValue = path;
            proving.FindProperty("car").objectReferenceValue = car.GetComponent<CarController>();
            proving.ApplyModifiedPropertiesWithoutUndo();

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

            Directory.CreateDirectory(Path.GetDirectoryName(ScenePath));
            EditorSceneManager.SaveScene(scene, ScenePath);
            // The sky and sun last: the environment bake writes the scene's lighting data beside it.
            Light sun = Array.Find(UnityEngine.Object.FindObjectsByType<Light>(FindObjectsSortMode.None), l => l.type == LightType.Directional);
            GraphicsSetup.SetUpSkyAndSun(sun, false);
            EditorSceneManager.SaveScene(scene, ScenePath);
            SkidpadSceneBuilder.AddToBuildSettings(ScenePath);
            Selection.activeGameObject = car;

            int inverted = 0, walls = 0;
            for (int i = 0; i < n; i++)
            {
                if (track.IsAir(i)) continue;
                if (up[i].y < -0.5f) inverted++;
                else if (Mathf.Abs(up[i].y) < 0.5f) walls++;
            }
            Debug.Log($"{file.name} built at {ScenePath}: {file.length_m:0} m, {walls * file.sample_spacing_m:0} m on a wall, " +
                      $"{inverted * file.sample_spacing_m:0} m upside down, {rings} tube rings, {pitCells} pit cells under the gap. " +
                      "Press Play; -autopilot drives it.");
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

        /// <summary>White lines just inside both edges, and a start line across the road.</summary>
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
                vertices.Add(centre[i] + lift + right[i] * leftOuter);
                vertices.Add(centre[i] + lift + right[i] * (leftOuter + LineWidthM));
                vertices.Add(centre[i] + lift + right[i] * (rightOuter - LineWidthM));
                vertices.Add(centre[i] + lift + right[i] * rightOuter);
            }
            for (int i = 0; i < n; i++)
            {
                if (!road(i)) continue;
                int a = i * 4, b = ((i + 1) % n) * 4;
                for (int side = 0; side < 4; side += 2)
                    triangles.AddRange(new[] { a + side, b + side, b + side + 1, a + side, b + side + 1, a + side + 1 });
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
        static void Box(List<Vector3> vertices, List<int> triangles, Vector3 a, Vector3 b, Vector3 width, Vector3 depth)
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
        /// ground, with a pit PitDepthM deep under the gap, so the gap is a gap. Returns the number
        /// of ground points in the pit.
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
                if (section[i] == TrackData.SectionGap)
                    gap.Add((new Vector2(centre[i].x, centre[i].z), Mathf.Max(widthLeft[i], widthRight[i]) + PitBesideM));
            }
            minX -= GroundMarginM; maxX += GroundMarginM; minZ -= GroundMarginM; maxZ += GroundMarginM;
            int nx = Mathf.CeilToInt((maxX - minX) / GroundCellM) + 1, nz = Mathf.CeilToInt((maxZ - minZ) / GroundCellM) + 1;

            var vertices = new Vector3[nx * nz];
            var uv = new Vector2[nx * nz];
            int pit = 0;
            for (int iz = 0; iz < nz; iz++)
                for (int ix = 0; ix < nx; ix++)
                {
                    float x = minX + ix * GroundCellM, z = minZ + iz * GroundCellM;
                    bool inPit = gap.Exists(g => (g.at - new Vector2(x, z)).sqrMagnitude < g.reach * g.reach);
                    if (inPit) pit++;
                    vertices[iz * nx + ix] = new Vector3(x, inPit ? GroundY - PitDepthM : GroundY, z);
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
