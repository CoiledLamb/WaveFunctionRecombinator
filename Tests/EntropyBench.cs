using System.Diagnostics;
using WfrQud.Core;

namespace WfrQud.Tests;

/// <summary>
/// Entropy heap vs the legacy linear scan (#17): same models, same seeds, interleaved rounds so drift hits both.
/// Run with <c>dotnet run -c Release -- entropy-bench [rounds]</c>, pinned to one core.
/// </summary>
public static class EntropyBench
{
    public static void Run(int rounds)
    {
        string root = Directory.GetCurrentDirectory();
        foreach (var dir in new[] { root, AppContext.BaseDirectory, Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..")) })
            if (Directory.Exists(Path.Combine(dir, "inputs"))) { root = dir; break; }

        var cases = new (string File, int Sym, int W, int H, int Rolls)[]
        {
            ("inputs/road_web_2color.png", 8, 48, 32, 60),
            ("inputs/archipelago_4color.png", 8, 64, 64, 20),
            ("presets/warren_snippets/cluster_01_20x13.png", 8, 44, 30, 40),
            ("presets/warren_snippets/cluster_01_20x13.png", 8, 88, 60, 10),
            ("inputs/road_web_2color.png", 8, 128, 128, 6),
            ("inputs/archipelago_4color.png", 8, 128, 128, 4),
            ("inputs/road_web_2color.png", 8, 256, 256, 2),
        };

        Console.WriteLine($"entropy-bench, {rounds} interleaved rounds, best round per side (ms for the whole fixed-seed batch)");
        foreach (var c in cases)
        {
            var bmp = PngDecoder.LoadIndexedPng(Path.Combine(root, c.File), autoCropBorder: false);
            var model = OverlappingModel3x3.Compile(bmp.Pixels, bmp.Width, bmp.Height, bmp.Palette.Length, bmp.BackgroundColorIndex, true, c.Sym)!;
            var best = new double[2];
            var passes = new int[2];
            best[0] = best[1] = double.MaxValue;
            for (int round = 0; round <= rounds; round++)
            {
                for (int side = 0; side < 2; side++)
                {
                    int s = (round & 1) == 0 ? side : 1 - side; // alternate who goes first
                    var ws = new OverlappingWorkspace { LegacyEntropyScan = s == 0 };
                    int pass = 0;
                    var sw = Stopwatch.StartNew();
                    for (int i = 0; i < c.Rolls; i++)
                    {
                        var rng = new FastRng(7000UL + (ulong)i);
                        if (OverlappingWfcSolver.SolveOpen(model, c.W, c.H, ref rng, ws, out _)) pass++;
                    }
                    double ms = sw.Elapsed.TotalMilliseconds;
                    passes[s] = pass;
                    if (round > 0) best[s] = Math.Min(best[s], ms);
                }
            }
            string name = Path.GetFileNameWithoutExtension(c.File);
            Console.WriteLine($"  {name,-26} {c.W,3}x{c.H,-3} x{c.Rolls,3}: scan {best[0],9:F1} ms ({passes[0],3} pass)  heap {best[1],9:F1} ms ({passes[1],3} pass)  heap/scan {best[1] / best[0]:F3}");
        }
    }
}
