using WfrQud.Core;

namespace WfrQud.Tests;

/// <summary>Tests for the static dead-pattern check and the runtime contradiction log (issue #6).</summary>
public static class StaticDeadPatternTests
{
    private sealed class CheckFailed(string message) : Exception(message);

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new CheckFailed(message);
    }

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

    private static IEnumerable<IndexedBitmap> Inputs()
        => Directory.GetFiles(Path.Combine(Root(), "inputs"), "*.png").OrderBy(p => p)
            .Select(p => PngDecoder.LoadIndexedPng(p, autoCropBorder: false));

    /// <summary>8x8 empty map with a 2x2 block cut by the top edge at x=4..5, y=0..1.</summary>
    private static byte[] CutBlock()
    {
        var b = new byte[64];
        b[0 * 8 + 4] = b[0 * 8 + 5] = b[1 * 8 + 4] = b[1 * 8 + 5] = 1;
        return b;
    }

    public static IEnumerable<(string Name, Action Body)> All() =>
    [
        ("dead_periodic_never_dead", () =>
        {
            foreach (var bmp in Inputs())
                foreach (int sym in new[] { 1, 2, 4, 8 })
                {
                    var s = StaticDeadPatterns.Summarize(bmp.Pixels, bmp.Width, bmp.Height, 0, 0, bmp.Width, bmp.Height, sym, true, new DeadPatternWorkspace());
                    Check(s.PatternCount > 0 && s.DeadPatterns == 0, $"{bmp.Name} sym={sym}: {s}");
                }
        }),
        ("dead_ids_match_compile", () =>
        {
            int compared = 0;
            foreach (var bmp in Inputs())
                foreach (int sym in new[] { 1, 8 })
                    foreach (bool per in new[] { true, false })
                    {
                        var model = OverlappingModelNxN.Compile(bmp.Pixels, bmp.Width, bmp.Height, bmp.Palette.Length, bmp.BackgroundColorIndex, per, sym);
                        if (model is null) continue; // over the pattern cap
                        var rep = StaticDeadPatterns.Analyze(bmp.Pixels, bmp.Width, bmp.Height, sym, per);
                        Check(rep.IsAlignedWith(model), $"{bmp.Name} sym={sym} per={per}: ids differ from Compile");

                        // round 1 is exactly the issue's compatTemplate[a*4+d] == 0 set
                        for (int a = 0; a < model.PatternCount; a++)
                        {
                            bool zero = false;
                            for (int d = 0; d < 4; d++) zero |= model.InitialCompatTemplate[a * 4 + d] == 0;
                            Check(zero == (rep.DeadRound[a] == 1), $"{bmp.Name} sym={sym} per={per}: pattern {a} round {rep.DeadRound[a]} vs template zero {zero}");
                        }
                        // the full fixpoint agrees with the model-side pruning
                        var fromModel = StaticDeadPatterns.AnalyzeModel(model);
                        Check(fromModel.AsSpan().SequenceEqual(rep.DeadRound), $"{bmp.Name} sym={sym} per={per}: AnalyzeModel disagrees");
                        compared++;
                    }
            Check(compared >= 8, $"only {compared} comparisons ran");
        }),
        ("dead_cut_block_found", () =>
        {
            var rep = StaticDeadPatterns.Analyze(CutBlock(), 8, 8, symmetry: 1, periodicInput: false);
            var dead = rep.DeadCells().ToList();
            Check(dead.Count > 0, "the cut block should be dead");
            // round 1: windows whose top rows hold the block's two rows, which nothing can continue north of
            // round 2: the windows below, whose only northern neighbors were those
            Check(dead.All(c => c.Dir == Dir.North && c.Round == c.Y && c.X >= 3 && c.X <= 6), "dead cells: " + string.Join(" ", dead));
            Check(dead.Count(c => c.Round == 1) == 4 && dead.Count(c => c.Round == 2) == 4, "dead cells: " + string.Join(" ", dead));
            Check(rep.CellDeadRound(2, 5) == 0 && rep.CellPattern[0] == -1, "far cell alive, frame cell has no window");
        }),
        ("dead_cut_block_seam_only_when_periodic", () =>
        {
            var s = StaticDeadPatterns.Summarize(CutBlock(), 8, 8, 0, 0, 8, 8, 1, true, new DeadPatternWorkspace());
            Check(s.DeadPatterns == 0, "periodic: nothing dead");
            Check(s.SeamOnlyPatterns > 0 && s.SeamOnlyCells > 0, $"block only meets itself across the wrap: {s}");
        }),
        ("dead_rect_equals_crop", () =>
        {
            var ws = new DeadPatternWorkspace();
            foreach (var bmp in Inputs())
            {
                var rng = new FastRng(11);
                for (int t = 0; t < 20; t++)
                {
                    int rw = 3 + rng.NextInt(Math.Max(1, bmp.Width - 3));
                    int rh = 3 + rng.NextInt(Math.Max(1, bmp.Height - 3));
                    int rx = rng.NextInt(bmp.Width - rw + 1), ry = rng.NextInt(bmp.Height - rh + 1);
                    var crop = new byte[rw * rh];
                    for (int y = 0; y < rh; y++)
                        Array.Copy(bmp.Pixels, (ry + y) * bmp.Width + rx, crop, y * rw, rw);
                    foreach (bool per in new[] { true, false })
                    {
                        var a = StaticDeadPatterns.Analyze(bmp.Pixels, bmp.Width, bmp.Height, rx, ry, rw, rh, 8, per, ws);
                        var b = StaticDeadPatterns.Analyze(crop, rw, rh, 8, per);
                        Check(a.Summary == b.Summary && a.DeadRound.AsSpan().SequenceEqual(b.DeadRound) && a.CellPattern.AsSpan().SequenceEqual(b.CellPattern),
                            $"{bmp.Name} rect ({rx},{ry},{rw}x{rh}) per={per}: {a.Summary} vs crop {b.Summary}");
                    }
                }
            }
        }),
        ("dead_workspace_reuse_is_clean", () =>
        {
            var ws = new DeadPatternWorkspace();
            var big = Inputs().OrderByDescending(b => b.Width * b.Height).First();
            var first = StaticDeadPatterns.Summarize(CutBlock(), 8, 8, 0, 0, 8, 8, 1, false, ws);
            StaticDeadPatterns.Summarize(big.Pixels, big.Width, big.Height, 0, 0, big.Width, big.Height, 8, false, ws);
            var again = StaticDeadPatterns.Summarize(CutBlock(), 8, 8, 0, 0, 8, 8, 1, false, ws);
            Check(first == again, $"{first} then {again}");
        }),
        ("dead_tiny_rects", () =>
        {
            var ws = new DeadPatternWorkspace();
            var b = CutBlock();
            Check(StaticDeadPatterns.Summarize(b, 8, 8, 2, 2, 2, 2, 8, false, ws).PatternCount == 0, "2x2 non-periodic has no windows");
            Check(StaticDeadPatterns.Summarize(b, 8, 8, 2, 2, 0, 0, 8, true, ws).PatternCount == 0, "empty rect");
            Check(StaticDeadPatterns.Summarize(b, 8, 8, 4, 0, 1, 1, 8, true, ws) is { PatternCount: 1, DeadPatterns: 0 }, "1x1 periodic is one solid pattern");
        }),
        ("prebans_noop_on_periodic_input", () =>
        {
            var bmp = Inputs().First(b => b.Name == "road_web_2color");
            var model = OverlappingModelNxN.Compile(bmp.Pixels, bmp.Width, bmp.Height, bmp.Palette.Length, 0, periodicInput: true, symmetry: 8)!;
            var wsA = new OverlappingWorkspace { PreBanDeadPatterns = false };
            var wsB = new OverlappingWorkspace { PreBanDeadPatterns = true };
            for (ulong seed = 1; seed <= 20; seed++)
            {
                var ra = new FastRng(seed); var rb = new FastRng(seed);
                bool oa = OverlappingWfcSolver.SolveOpen(model, 40, 30, ref ra, wsA, out var sa, copyOutput: true);
                bool ob = OverlappingWfcSolver.SolveOpen(model, 40, 30, ref rb, wsB, out var sb, copyOutput: true);
                Check(oa == ob && sa.AsSpan().SequenceEqual(sb), $"seed {seed} differs");
            }
        }),
        ("prebans_on_by_default", () =>
        {
            Check(new OverlappingWorkspace().PreBanDeadPatterns, "default workspace pre-bans");
            var bmp = Inputs().First(b => b.Name == "archipelago_4color");
            var model = OverlappingModelNxN.Compile(bmp.Pixels, bmp.Width, bmp.Height, bmp.Palette.Length, 0, periodicInput: false, symmetry: 8)!;
            var ws = new OverlappingWorkspace();
            int pass = 0;
            for (ulong seed = 1; seed <= 20; seed++)
            {
                var r = new FastRng(seed);
                if (OverlappingWfcSolver.SolveOpen(model, 48, 32, ref r, ws, out _)) pass++;
            }
            Check(pass >= 15, $"non-periodic archipelago sym 8 should mostly pass now, got {pass}/20");
        }),
        ("contradiction_log_one_per_failure", () =>
        {
            var bmp = Inputs().First(b => b.Name == "archipelago_4color");
            var model = OverlappingModelNxN.Compile(bmp.Pixels, bmp.Width, bmp.Height, bmp.Palette.Length, 0, periodicInput: false, symmetry: 1)!;
            var log = new ContradictionLog();
            var ws = new OverlappingWorkspace { Contradictions = log, PreBanDeadPatterns = false };
            int fails = 0;
            for (ulong seed = 1; seed <= 60; seed++)
            {
                var r = new FastRng(seed);
                int before = log.Count;
                bool ok = OverlappingWfcSolver.SolveOpen(model, 32, 32, ref r, ws, out _);
                Check(log.Count - before == (ok ? 0 : 1), $"seed {seed}: ok={ok} logged {log.Count - before}");
                if (!ok) fails++;
            }
            Check(fails > 0, "fixture should fail sometimes");
            foreach (var e in log.Events)
            {
                Check(e.X >= 0 && e.X < 32 && e.Y >= 0 && e.Y < 32 && e.Pattern >= 0 && e.Pattern < model.PatternCount, $"event out of range {e}");
                if (e.Cause == ContradictionCause.Propagation)
                    Check(Math.Abs(e.FromX - e.X) + Math.Abs(e.FromY - e.Y) == 1 && e.FromX - e.X == Dir.Dx[e.Dir] && e.FromY - e.Y == Dir.Dy[e.Dir], $"neighbor wrong {e}");
            }
            Check(log.CellHits.Sum() == log.Count && log.EmptiedHits.Sum() == log.Count, "histograms add up");

            var rep = StaticDeadPatterns.Analyze(bmp.Pixels, bmp.Width, bmp.Height, 1, false);
            Check(rep.IsAlignedWith(model), "aligned");
            var heat = rep.CellHeat(log.PatternHits());
            Check(heat.Length == bmp.Width * bmp.Height && heat.Sum() > 0, "heat lands on the sample");
        }),
        ("contradiction_log_same_outputs", () =>
        {
            var bmp = Inputs().First(b => b.Name == "archipelago_4color");
            var model = OverlappingModelNxN.Compile(bmp.Pixels, bmp.Width, bmp.Height, bmp.Palette.Length, 0, periodicInput: false, symmetry: 1)!;
            var wsA = new OverlappingWorkspace();
            var wsB = new OverlappingWorkspace { Contradictions = new ContradictionLog() };
            for (ulong seed = 1; seed <= 30; seed++)
            {
                var ra = new FastRng(seed); var rb = new FastRng(seed);
                bool oa = OverlappingWfcSolver.SolveOpen(model, 32, 32, ref ra, wsA, out var sa, copyOutput: true);
                bool ob = OverlappingWfcSolver.SolveOpen(model, 32, 32, ref rb, wsB, out var sb, copyOutput: true);
                Check(oa == ob && sa.AsSpan().SequenceEqual(sb), $"seed {seed}: logging changed the rollout");
            }
        }),
    ];
}
