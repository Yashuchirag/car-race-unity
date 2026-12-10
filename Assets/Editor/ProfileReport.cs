using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor.Profiling;
using UnityEditorInternal;
using UnityEngine;

namespace CarRace.UnityGame.EditorTools
{
    /// <summary>Reads the chunk-NNN.raw profiler captures ImaginaryTrack writes with
    /// -profileDir and lists, for every frame slower than SlowMs, where its time went: the
    /// heaviest markers down the main thread's and the render thread's trees.
    ///
    ///   Unity.exe -batchmode -quit -projectPath ... -executeMethod
    ///     CarRace.UnityGame.EditorTools.ProfileReport.Run -profileDir D:\path
    /// The report goes to report.txt in that folder.</summary>
    public static class ProfileReport
    {
        const float SlowMs = 25f, ShowMs = 2f;
        const int Depth = 7;

        public static void Run()
        {
            string[] args = System.Environment.GetCommandLineArgs();
            int at = System.Array.IndexOf(args, "-profileDir");
            string dir = at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
            if (dir == null || !Directory.Exists(dir)) { Debug.LogError($"ProfileReport: no folder {dir}"); return; }

            var report = new StringBuilder();
            var files = Directory.GetFiles(dir, "chunk-*.raw");
            System.Array.Sort(files);
            foreach (string file in files)
            {
                ProfilerDriver.ClearAllFrames();
                if (!ProfilerDriver.LoadProfile(file, false)) { report.AppendLine($"{Path.GetFileName(file)}: did not load"); continue; }
                int first = ProfilerDriver.firstFrameIndex, last = ProfilerDriver.lastFrameIndex;
                int slow = 0;
                for (int f = first; f <= last; f++)
                {
                    float ms;
                    using (var main = Open(f, 0))
                    {
                        if (main == null || !main.valid) continue;
                        ms = main.frameTimeMs;
                        if (ms < SlowMs) continue;
                        slow++;
                        report.AppendLine($"{Path.GetFileName(file)} frame {f - first} of {last - first + 1}: {ms:0.0} ms");
                        Tree(main, report);
                    }
                    for (int thread = 1; thread < 64; thread++)
                    {
                        using (var view = Open(f, thread))
                        {
                            if (view == null || !view.valid) break;
                            if (view.threadName != "Render Thread") continue;
                            Tree(view, report);
                        }
                    }
                    report.AppendLine();
                }
                report.AppendLine($"{Path.GetFileName(file)}: {last - first + 1} frames, {slow} slow").AppendLine();
            }
            string output = Path.Combine(dir, "report.txt");
            File.WriteAllText(output, report.ToString());
            Debug.Log($"ProfileReport: {files.Length} chunks, written to {output}");
        }

        static HierarchyFrameDataView Open(int frame, int thread) =>
            ProfilerDriver.GetHierarchyFrameDataView(frame, thread, HierarchyFrameDataView.ViewModes.MergeSamplesWithTheSameName,
                                                     HierarchyFrameDataView.columnTotalTime, false);

        static void Tree(HierarchyFrameDataView view, StringBuilder report)
        {
            report.AppendLine($"  [{view.threadName}]");
            Walk(view, view.GetRootItemID(), 0, report);
        }

        static void Walk(HierarchyFrameDataView view, int id, int depth, StringBuilder report)
        {
            if (depth >= Depth) return;
            var mine = new List<int>();
            view.GetItemChildren(id, mine);
            foreach (int child in mine)
            {
                float total = view.GetItemColumnDataAsFloat(child, HierarchyFrameDataView.columnTotalTime);
                if (total < ShowMs) continue;
                float self = view.GetItemColumnDataAsFloat(child, HierarchyFrameDataView.columnSelfTime);
                report.Append(' ', 4 + 2 * depth)
                      .AppendLine($"{view.GetItemName(child)}  {total:0.0} ms (self {self:0.0})");
                Walk(view, child, depth + 1, report);
            }
        }
    }
}
