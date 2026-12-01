using System.Diagnostics;
using WfrQud.Core;

namespace WfrQud.Tests;

/// <summary>
/// Fixed-seed rollout timing that only uses the long-standing solver API, so the same file can be dropped
/// onto an older commit to compare solver speed before and after a change.
/// Run with <c>dotnet run -c Release -- rollout-bench [rounds]</c>, pinned to one core.
/// </summary>
public static class RolloutBench
{
    public static void Run(int rounds)
    {
        string root = Directory.GetCurrentDirectory();
        foreach (var dir in new[] { root, AppContext.BaseDirectory, Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..")) })
            if (Directory.Exists(Path.Combine(dir, "inputs"))) { root = dir; break; }

        var cases = new (string File, int Sym, int W, int H, int Rolls)[]
        {
            ("road_web_2color.png", 8, 48, 32, 60),
            ("archipelago_4color.png", 8, 64, 64, 30),
            ("mouse_24x24.png", 8, 48, 32, 20),
            ("warren_v3_raw.png", 8, 48, 32, 30),
        };

        Console.WriteLine($"rollout-bench, {rounds} rounds, best round reported (ms for the whole fixed-seed batch)");
        foreach (var c in cases)
        {
            var bmp = PngDecoder.LoadIndexedPng(Path.Combine(root, "inputs", c.File), autoCropBorder: false);
            var model = OverlappingModelNxN.Compile(bmp.Pixels, bmp.Width, bmp.Height, bmp.Palette.Length, bmp.BackgroundColorIndex, true, c.Sym)!;
            var ws = new OverlappingWorkspace();
            int passes = 0;
            double best = double.MaxValue;
            for (int round = 0; round <= rounds; round++)
            {
                passes = 0;
                var sw = Stopwatch.StartNew();
                for (int i = 0; i < c.Rolls; i++)
                {
                    var rng = new FastRng(7000UL + (ulong)i);
                    if (OverlappingWfcSolver.SolveOpen(model, c.W, c.H, ref rng, ws, out _)) passes++;
                }
                double ms = sw.Elapsed.TotalMilliseconds;
                if (round > 0) best = Math.Min(best, ms); // round 0 warms up
            }
            Console.WriteLine($"  {c.File,-24} {c.W}x{c.H} x{c.Rolls,3}: best {best,9:F1} ms  ({passes}/{c.Rolls} pass)");
        }
    }
}
