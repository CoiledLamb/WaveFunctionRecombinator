using System.Diagnostics;
using WfrQud.Core;

namespace WfrQud.Tests;

/// <summary>
/// Timing for the static dead-pattern check and the solver hooks (issue #6).
/// Run with <c>dotnet run -c Release -- deadcheck-bench [--quick]</c>, pinned to one core for stable numbers.
/// Single-threaded throughout.
/// </summary>
public static class DeadPatternBench
{
    private static string Root()
    {
        string[] probes = [
            Directory.GetCurrentDirectory(),
            AppContext.BaseDirectory,
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..")),
        ];
        foreach (var dir in probes)
            if (Directory.Exists(Path.Combine(dir, "inputs"))) return dir;
        return Directory.GetCurrentDirectory();
    }

    /// <summary>Median microseconds per call, repeating until ~budgetMs has passed (at least minReps).</summary>
    private static double MedianUs(Action body, double budgetMs, int minReps = 15)
    {
        for (int i = 0; i < 3; i++) body(); // warm up / tier up
        var samples = new List<double>();
        var total = Stopwatch.StartNew();
        while (samples.Count < minReps || total.Elapsed.TotalMilliseconds < budgetMs)
        {
            long t0 = Stopwatch.GetTimestamp();
            body();
            samples.Add(Stopwatch.GetElapsedTime(t0).TotalMicroseconds);
            if (samples.Count > 200_000) break;
        }
        samples.Sort();
        return samples[samples.Count / 2];
    }

    private static string Us(double us) => us >= 1000 ? $"{us / 1000:F2} ms" : $"{us:F1} µs";

    public static void Run(bool quick)
    {
        double budget = quick ? 60 : 400;
        int passRolls = quick ? 100 : 500;
        var ws = new DeadPatternWorkspace();
        var inputs = Directory.GetFiles(Path.Combine(Root(), "inputs"), "*.png").OrderBy(p => p)
            .Select(p => PngDecoder.LoadIndexedPng(p, autoCropBorder: false)).ToList();

        // Bigger, realistic maps: WFC outputs of the archipelago sample (what an uploaded image might look like).
        var arch = inputs.First(b => b.Name == "archipelago_4color");
        var archModel = OverlappingModelNxN.Compile(arch.Pixels, arch.Width, arch.Height, arch.Palette.Length, 0, true, 8)!;
        IndexedBitmap Generated(int size)
        {
            var sws = new OverlappingWorkspace();
            for (ulong seed = 1; ; seed++)
            {
                var r = new FastRng(seed);
                if (OverlappingWfcSolver.SolveOpen(archModel, size, size, ref r, sws, out var sym, copyOutput: true))
                    return new IndexedBitmap($"generated_{size}", size, size, sym, arch.Palette);
            }
        }
        var noise = new byte[64 * 64];
        { var r = new FastRng(5); for (int i = 0; i < noise.Length; i++) noise[i] = (byte)r.NextInt(4); }
        var all = inputs.Concat([Generated(64), Generated(128), Generated(256), new IndexedBitmap("noise_64_4color", 64, 64, noise, arch.Palette)]).ToList();

        Console.WriteLine($"cpu: {Environment.ProcessorCount} logical, {System.Runtime.InteropServices.RuntimeInformation.OSDescription}, .NET {Environment.Version}");
        Console.WriteLine();
        Console.WriteLine("1) whole-image static check (Summarize, workspace reused) vs Compile");
        Console.WriteLine($"{"input",-22} {"size",7} {"sym",3} {"per",5} {"patterns",8} {"dead",5} {"seam",5} {"check",10} {"compile",10}");
        foreach (var b in all)
            foreach (int sym in new[] { 8, 1 })
                foreach (bool per in new[] { true, false })
                {
                    var s = StaticDeadPatterns.Summarize(b.Pixels, b.Width, b.Height, 0, 0, b.Width, b.Height, sym, per, ws);
                    double check = MedianUs(() => StaticDeadPatterns.Summarize(b.Pixels, b.Width, b.Height, 0, 0, b.Width, b.Height, sym, per, ws), budget);
                    string compile = OverlappingModelNxN.Compile(b.Pixels, b.Width, b.Height, 16, 0, per, sym) is null
                        ? "over cap"
                        : Us(MedianUs(() => OverlappingModelNxN.Compile(b.Pixels, b.Width, b.Height, 16, 0, per, sym), budget));
                    Console.WriteLine($"{b.Name,-22} {b.Width + "x" + b.Height,7} {sym,3} {per,5} {s.PatternCount,8} {s.DeadPatterns,5} {s.SeamOnlyPatterns,5} {Us(check),10} {compile,10}");
                }

        Console.WriteLine();
        Console.WriteLine("2) room slicing sweep: every rect of each size at every offset of generated_128, sym 8");
        var g128 = all.First(b => b.Name == "generated_128");
        foreach (bool per in new[] { false, true })
            foreach (int size in new[] { 8, 16, 24, 32 })
            {
                int rects = 0, clean = 0;
                var sw = Stopwatch.StartNew();
                for (int y = 0; y + size <= g128.Height; y++)
                    for (int x = 0; x + size <= g128.Width; x++)
                    {
                        var s = StaticDeadPatterns.Summarize(g128.Pixels, g128.Width, g128.Height, x, y, size, size, 8, per, ws);
                        rects++;
                        if (per ? s.SeamOnlyPatterns == 0 : s.Clean) clean++;
                    }
                double ms = sw.Elapsed.TotalMilliseconds;
                string what = per ? "no seam-only" : "clean";
                Console.WriteLine($"  {(per ? "periodic" : "non-periodic"),-12} {size,2}x{size,-2}: {rects,6} rects in {ms,8:F1} ms = {Us(ms * 1000 / rects),10}/rect, {clean} {what}");
                if (quick) break;
            }

        Console.WriteLine();
        Console.WriteLine("3) brush: flip one pixel, re-check the whole map (sym 8)");
        foreach (var b in new[] { all.First(x => x.Name == "mouse_24x24"), all.First(x => x.Name == "generated_64"), all.First(x => x.Name == "generated_128") })
            foreach (bool per in new[] { true, false })
            {
                var map = (byte[])b.Pixels.Clone();
                var r = new FastRng(3);
                double us = MedianUs(() =>
                {
                    int i = r.NextInt(map.Length);
                    map[i] = (byte)((map[i] + 1) % 4);
                    StaticDeadPatterns.Summarize(map, b.Width, b.Height, 0, 0, b.Width, b.Height, 8, per, ws);
                }, budget);
                double full = MedianUs(() => StaticDeadPatterns.Analyze(map, b.Width, b.Height, 8, per, ws), budget);
                Console.WriteLine($"  {b.Name,-16} per={per,-5}: {Us(us),10}/edit (Summarize), {Us(full),10} (Analyze, full per-cell report)");
            }

        Console.WriteLine();
        Console.WriteLine("4) solver hook overhead: SolveOpen 48x32, road_web_2color periodic sym 8 (all rolls succeed or fail the same way)");
        var road = inputs.First(b => b.Name == "road_web_2color");
        var roadModel = OverlappingModelNxN.Compile(road.Pixels, road.Width, road.Height, road.Palette.Length, 0, true, 8)!;
        foreach (var (label, make) in new (string, Func<OverlappingWorkspace>)[]
        {
            ("no log, no pre-ban", () => new OverlappingWorkspace { PreBanDeadPatterns = false }),
            ("log attached", () => new OverlappingWorkspace { Contradictions = new ContradictionLog(), PreBanDeadPatterns = false }),
            ("pre-ban on (no-op here)", () => new OverlappingWorkspace { PreBanDeadPatterns = true }),
        })
        {
            var ows = make();
            ulong seed = 1;
            double us = MedianUs(() => { var r = new FastRng(seed++); OverlappingWfcSolver.SolveOpen(roadModel, 48, 32, ref r, ows, out _); }, quick ? 300 : 3000, 50);
            Console.WriteLine($"  {label,-26}: {Us(us),10}/rollout (median)");
        }

        Console.WriteLine();
        Console.WriteLine($"5) pre-ban effect on pass rate, NON-periodic input (the only case it can change), 48x32 open output, {passRolls} rolls each");
        Console.WriteLine($"{"input",-22} {"sym",3} {"dead",4} {"off",-22} {"pre-ban on",-22} {"ms/roll off",11} {"on",7}");
        foreach (var b in inputs)
            foreach (int sym in new[] { 8, 1 })
            {
                var m = OverlappingModelNxN.Compile(b.Pixels, b.Width, b.Height, b.Palette.Length, b.BackgroundColorIndex, false, sym);
                if (m is null) continue;
                int dead = StaticDeadPatterns.AnalyzeModel(m).Count(x => x != 0);
                var res = new string[2];
                var ms = new double[2];
                for (int k = 0; k < 2; k++)
                {
                    var ows = new OverlappingWorkspace { PreBanDeadPatterns = k == 1 };
                    int pass = 0;
                    var sw = Stopwatch.StartNew();
                    for (int i = 0; i < passRolls; i++)
                    {
                        var r = new FastRng(1000UL + (ulong)i);
                        if (OverlappingWfcSolver.SolveOpen(m, 48, 32, ref r, ows, out _)) pass++;
                    }
                    ms[k] = sw.Elapsed.TotalMilliseconds / passRolls;
                    res[k] = PassStats.Format(PassStats.Wilson(pass, passRolls));
                }
                Console.WriteLine($"{b.Name,-22} {sym,3} {dead,4} {res[0],-22} {res[1],-22} {ms[0],11:F3} {ms[1],7:F3}");
            }
    }
}
