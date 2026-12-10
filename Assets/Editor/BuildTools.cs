using System;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace CarRace.UnityGame.EditorTools
{
    /// <summary>
    /// A standalone Windows build of the lobby and every built circuit, for measuring performance outside
    /// the editor, which adds its own overhead. From the command line, with the editor closed:
    ///
    ///   Unity.exe -batchmode -quit -projectPath D:\Dev\CarRace
    ///     -executeMethod CarRace.UnityGame.EditorTools.BuildTools.BuildWindows
    ///
    /// Writes Builds/Windows/CarRace.exe, which the project's .gitignore keeps out of Git.
    /// </summary>
    public static class BuildTools
    {
        // The lobby first, since a built game opens on the first scene; then every circuit
        // that has been built, which the lobby offers.
        static string[] Scenes
        {
            get
            {
                var scenes = new System.Collections.Generic.List<string> { "Assets/Scenes/Lobby.unity" };
                foreach (string file in System.IO.Directory.GetFiles("Assets/Scenes", "Track *.unity"))
                    scenes.Add(file.Replace('\\', '/'));
                // The imaginary circuit and its proving ground, offered under IMAGINARY.
                scenes.AddRange(ImaginaryTrackBuilder.BuiltScenes());
                return scenes.ToArray();
            }
        }
        const string Output = "Builds/Windows/CarRace.exe";
        const string DevelopmentOutput = "Builds/WindowsDevelopment/CarRace.exe";

        [MenuItem("CarRace/Build Windows Player")]
        public static void BuildWindows() => Build(Output, BuildOptions.None);

        /// <summary>A development build, whose profiler markers the benchmark can read to split a
        /// frame into physics, scripts and rendering. Slower than the release build, so use it
        /// for where the time goes, not for how much there is.</summary>
        [MenuItem("CarRace/Build Windows Development Player")]
        public static void BuildWindowsDevelopment() => Build(DevelopmentOutput, BuildOptions.Development);

        /// <summary>The proving ground alone, opening straight onto it: quick to build, for
        /// testing the Aether without the lobby.</summary>
        [MenuItem("CarRace/Build Proving Ground Player")]
        public static void BuildProvingGround() => Build("Builds/ProvingGround/CarRace.exe", BuildOptions.None,
                                                         new[] { ImaginaryTrackBuilder.ScenePath("Proving Ground") });

        /// <summary>The imaginary circuit alone, opening straight onto it, as the proving ground's.</summary>
        [MenuItem("CarRace/Build Imaginary Circuit Player")]
        public static void BuildImaginaryCircuit() => Build("Builds/ImaginaryCircuit/CarRace.exe", BuildOptions.None,
                                                            new[] { ImaginaryTrackBuilder.ScenePath("Imaginary Circuit") });

        /// <summary>The imaginary circuit as a development build, for recording its shaders
        /// with -recordShaders: a release build traced none.</summary>
        public static void BuildImaginaryCircuitDevelopment() => Build("Builds/ImaginaryCircuitDev/CarRace.exe", BuildOptions.Development,
                                                                       new[] { ImaginaryTrackBuilder.ScenePath("Imaginary Circuit") });

        static void Build(string output, BuildOptions buildOptions, string[] scenes = null)
        {
            var options = new BuildPlayerOptions
            {
                scenes = scenes ?? Scenes,
                locationPathName = output,
                target = BuildTarget.StandaloneWindows64,
                options = buildOptions,
            };
            BuildReport report = BuildPipeline.BuildPlayer(options);
            BuildSummary summary = report.summary;
            Debug.Log($"Build {summary.result}: {summary.outputPath}, {summary.totalSize / (1024 * 1024)} MB, " +
                      $"{summary.totalTime.TotalSeconds:0} s, {summary.totalErrors} errors, {summary.totalWarnings} warnings");
            if (Application.isBatchMode && summary.result != BuildResult.Succeeded)
                EditorApplication.Exit(1);
        }
    }
}
