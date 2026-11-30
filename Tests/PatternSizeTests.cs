using WfrQud.Core;

namespace WfrQud.Tests;

/// <summary>Tests for N=2 and N=4 overlapping patterns (issue #16).</summary>
public static class PatternSizeTests
{
    private sealed class CheckFailed(string message) : Exception(message);

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new CheckFailed(message);
    }

    private static string Root()
    {
        string root = Directory.GetCurrentDirectory();
        foreach (var dir in new[] { root, AppContext.BaseDirectory, Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..")) })
            if (Directory.Exists(Path.Combine(dir, "inputs"))) return dir;
        return root;
    }

    private static IndexedBitmap Load(string rel) => PngDecoder.LoadIndexedPng(Path.Combine(Root(), rel), autoCropBorder: false);

    // Naive reference geometry, written straight from the definitions.
    private static ulong NaiveHalf(ulong code, int n, int side)
    {
        ulong k = 0;
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                bool keep = side switch { 0 => y < n - 1, 1 => x > 0, 2 => y > 0, _ => x < n - 1 };
                if (keep) k = (k << 4) | (ulong)PatternWindow.Pixel(code, n, y * n + x);
            }
        return k;
    }

    private static byte[] Rot(byte[] p, int n)
    {
        var r = new byte[n * n];
        for (int y = 0; y < n; y++) for (int x = 0; x < n; x++) r[y * n + x] = p[(n - 1 - x) * n + y];
        return r;
    }

    private static byte[] Mir(byte[] p, int n)
    {
        var r = new byte[n * n];
        for (int y = 0; y < n; y++) for (int x = 0; x < n; x++) r[y * n + x] = p[y * n + (n - 1 - x)];
        return r;
    }

    /// <summary>Every N x N window of a solved map (wrapping when periodic) must be one of the sample's patterns.</summary>
    private static void CheckWindows(byte[] map, int w, int h, int n, bool periodic, HashSet<ulong> codes, string what)
    {
        Span<byte> buf = stackalloc byte[16];
        int a = PatternWindow.Anchor(n);
        int y0 = periodic ? 0 : a, x0 = periodic ? 0 : a;
        int cy = PatternWindow.Positions(h, n, periodic), cx = PatternWindow.Positions(w, n, periodic);
        for (int y = y0; y < y0 + cy; y++)
            for (int x = x0; x < x0 + cx; x++)
            {
                PatternWindow.Read(map, w, 0, 0, w, h, x, y, n, buf);
                Check(codes.Contains(PatternWindow.Encode(buf, n)), $"{what}: window at ({x},{y}) is not a sample pattern");
            }
    }

    public static IEnumerable<(string Name, Action Body)> All() =>
    [
        ("nxn_geometry_matches_naive", () =>
        {
            var r = new FastRng(11);
            foreach (int n in new[] { 2, 3, 4 })
                for (int t = 0; t < 500; t++)
                {
                    var p = new byte[n * n];
                    for (int i = 0; i < p.Length; i++) p[i] = (byte)(r.NextU64() & 0xF);
                    ulong code = PatternWindow.Encode(p, n);
                    for (int i = 0; i < p.Length; i++) Check(PatternWindow.Pixel(code, n, i) == p[i], $"n={n} pixel {i}");
                    for (int side = 0; side < 4; side++)
                        Check(PatternWindow.Half(code, n, side) == NaiveHalf(code, n, side), $"n={n} side {side}");
                    Check(PatternWindow.Symbol(code, n) == p[PatternWindow.Anchor(n) * (n + 1)], $"n={n} symbol");

                    var expect = new List<ulong>();
                    var rot = p;
                    for (int k = 0; k < 4; k++) { expect.Add(PatternWindow.Encode(rot, n)); expect.Add(PatternWindow.Encode(Mir(rot, n), n)); rot = Rot(rot, n); }
                    Span<ulong> got = stackalloc ulong[8];
                    Check(PatternWindow.Variants(p, n, 8, got) == 8 && got.SequenceEqual(expect.ToArray()), $"n={n} sym 8");
                    Check(PatternWindow.Variants(p, n, 4, got) == 4 && got[..4].SequenceEqual(new[] { expect[0], expect[2], expect[4], expect[6] }), $"n={n} sym 4");
                    Check(PatternWindow.Variants(p, n, 2, got) == 2 && got[..2].SequenceEqual(new[] { expect[0], expect[1] }), $"n={n} sym 2");
                    Check(PatternWindow.Variants(p, n, 1, got) == 1 && got[0] == expect[0], $"n={n} sym 1");
                }
            Check(PatternWindow.Solid(15, 4) == ulong.MaxValue, "a 4x4 window of color 15 fills all 64 bits");
            Check(PatternWindow.Anchor(2) == 0 && PatternWindow.Anchor(3) == 1 && PatternWindow.Anchor(4) == 1, "anchors");
        }),
        ("nxn_rejects_other_sizes", () =>
        {
            foreach (int n in new[] { 0, 1, 5 })
            {
                bool threw = false;
                try { OverlappingModel3x3.Compile(new byte[16], 4, 4, 2, 0, true, 1, false, n); }
                catch (ArgumentOutOfRangeException) { threw = true; }
                Check(threw, $"n={n} rejected");
            }
        }),
        ("nxn_rollouts_only_use_sample_patterns", () =>
        {
            foreach (var (file, sym) in new[] { ("inputs/road_web_2color.png", 8), ("inputs/archipelago_4color.png", 8), ("inputs/sideview_platformer.png", 2) })
                foreach (int n in new[] { 2, 3, 4 })
                    foreach (bool per in new[] { true, false })
                    {
                        var b = Load(file);
                        var m = OverlappingModel3x3.Compile(b.Pixels, b.Width, b.Height, b.Palette.Length, b.BackgroundColorIndex, true, sym, false, n);
                        if (m is null) continue; // over the pattern cap
                        Check(m.PatternSize == n, "model keeps N");
                        var rep = StaticDeadPatterns.Analyze(b.Pixels, b.Width, b.Height, sym, true, patternSize: n);
                        Check(rep.IsAlignedWith(m), $"{file} n={n}: static ids match Compile");
                        var codes = rep.Codes.ToHashSet();
                        var ws = new OverlappingWorkspace();
                        int pass = 0;
                        // 28x28: a multiple of the 14x14 archipelago, whose N=4 patterns only tile at that period.
                        for (int i = 0; i < 8; i++)
                        {
                            var rng = new FastRng(40UL + (ulong)i);
                            if (!OverlappingWfcSolver.SolveOpen(m, 28, 28, ref rng, ws, out var map, periodic: per, copyOutput: true)) continue;
                            pass++;
                            CheckWindows(map, 28, 28, n, per, codes, $"{file} n={n} per={per}");
                        }
                        Check(pass > 0, $"{file} n={n} per={per}: something collapses");
                    }
        }),
        ("nxn_dead_check_and_preban", () =>
        {
            // Non-periodic samples are where dead patterns live; the static check and the model's own support
            // table must agree for every N, and pre-banned rollouts must still only use sample patterns.
            int checkedModels = 0, anyDead = 0;
            foreach (var file in new[] { "inputs/archipelago_4color.png", "inputs/sideview_platformer.png", "inputs/road_web_2color.png" })
                foreach (int n in new[] { 2, 4 })
                    foreach (int sym in new[] { 1, 8 })
                    {
                        var b = Load(file);
                        var m = OverlappingModel3x3.Compile(b.Pixels, b.Width, b.Height, b.Palette.Length, b.BackgroundColorIndex, false, sym, false, n);
                        if (m is null) continue;
                        var rep = StaticDeadPatterns.Analyze(b.Pixels, b.Width, b.Height, sym, false, patternSize: n);
                        Check(rep.IsAlignedWith(m), $"{file} n={n} sym={sym}: aligned");
                        var fromModel = StaticDeadPatterns.AnalyzeModel(m);
                        Check(fromModel.AsSpan().SequenceEqual(rep.DeadRound), $"{file} n={n} sym={sym}: model and sample agree on dead rounds");
                        checkedModels++;
                        if (rep.Summary.DeadPatterns > 0) anyDead++;

                        var codes = rep.Codes.ToHashSet();
                        var ws = new OverlappingWorkspace();
                        for (int i = 0; i < 4; i++)
                        {
                            var rng = new FastRng(90UL + (ulong)i);
                            if (OverlappingWfcSolver.SolveOpen(m, 28, 20, ref rng, ws, out var map, copyOutput: true))
                                CheckWindows(map, 28, 20, n, false, codes, $"{file} n={n} sym={sym}");
                        }
                    }
            Check(checkedModels >= 8, $"models checked: {checkedModels}");
            Check(anyDead > 0, "some fixture has dead patterns, so the check is exercised");
        }),
        ("nxn_border_pins_and_canyon", () =>
        {
            var b = Load("presets/warren_snippets/cluster_01_20x13.png");
            foreach (int n in new[] { 2, 4 })
            {
                var m = OverlappingModel3x3.Compile(b.Pixels, b.Width, b.Height, b.Palette.Length, b.BackgroundColorIndex, true, 8, true, n);
                Check(m is not null && m.SolidBgPatternId >= 0, $"n={n}: has a solid background pattern");
                var ws = new OverlappingWorkspace();
                int pass = 0;
                for (int i = 0; i < 10; i++)
                {
                    var rng = new FastRng(300UL + (ulong)i);
                    if (!OverlappingWfcSolver.SolveOpen(m!, 30, 20, ref rng, ws, out var map, copyOutput: true, border: BorderPins.Frame())) continue;
                    pass++;
                    for (int x = 0; x < 30; x++) Check(map[x] == m!.BackgroundColor && map[19 * 30 + x] == m.BackgroundColor, $"n={n}: framed");
                }
                Check(pass > 0, $"n={n}: framed map collapses");

                var mask = new CanyonMask("t", 20, 14, new MaskCell[20 * 14], Enumerable.Repeat('.', 20 * 14).ToArray(), new int[20 * 14], 0, 20 * 14);
                bool ok = false;
                for (int i = 0; i < 10 && !ok; i++)
                {
                    var rng = new FastRng(500UL + (ulong)i);
                    ok = OverlappingWfcSolver.SolveInCanyon(m!, mask, ref rng, ws, out _);
                }
                Check(ok, $"n={n}: canyon solve works");
            }
        }),
    ];
}
