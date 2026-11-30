using WfrQud.Core;

namespace WfrQud.Tests;

/// <summary>Tests for border pins on open maps: closed frame, sky row, ground row, gaps (issue #17).</summary>
public static class BorderPinTests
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

    private static IndexedBitmap Input(string file)
        => PngDecoder.LoadIndexedPng(Path.Combine(Root(), "inputs", file), autoCropBorder: false);

    private static IndexedBitmap Preset(string file)
        => PngDecoder.LoadIndexedPng(Path.Combine(Root(), "presets", "warren_snippets", file), autoCropBorder: false);

    private static OverlappingModel3x3 Model(IndexedBitmap b, bool periodic, int sym)
        => OverlappingModel3x3.Compile(b.Pixels, b.Width, b.Height, b.Palette.Length, b.BackgroundColorIndex, periodic, sym)
           ?? throw new CheckFailed($"{b.Name}: no model");

    /// <summary>Solves <paramref name="rolls"/> fixed-seed maps and hands each passing one to <paramref name="onPass"/>.</summary>
    private static int Rolls(OverlappingModel3x3 m, int w, int h, BorderPins pins, int rolls, Action<byte[]> onPass, ulong seed = 5100)
    {
        var ws = new OverlappingWorkspace();
        int pass = 0;
        for (int i = 0; i < rolls; i++)
        {
            var rng = new FastRng(seed + (ulong)i);
            if (OverlappingWfcSolver.SolveOpen(m, w, h, ref rng, ws, out var sym, copyOutput: true, border: pins))
            {
                pass++;
                onPass(sym);
            }
        }
        return pass;
    }

    public static IEnumerable<(string Name, Action Body)> All() =>
    [
        ("border_color_at_corners_and_gaps", () =>
        {
            var p = new BorderPins(top: 5, right: 2, bottom: 7, left: BorderPins.Background,
                gaps: [new BorderGap(BorderSide.Left, 3, 2), new BorderGap(BorderSide.Top, 1, 1, Color: 9)]);
            Check(p.ColorAt(0, 0, 10, 8, bg: 4) == 5, "top-left corner goes to the top row");
            Check(p.ColorAt(9, 7, 10, 8, bg: 4) == 7, "bottom-right corner goes to the bottom row");
            Check(p.ColorAt(0, 2, 10, 8, bg: 4) == 4, "left column resolves Background");
            Check(p.ColorAt(9, 2, 10, 8, bg: 4) == 2, "right column");
            Check(p.ColorAt(0, 3, 10, 8, bg: 4) == -1 && p.ColorAt(0, 4, 10, 8, bg: 4) == -1, "left gap is free");
            Check(p.ColorAt(0, 5, 10, 8, bg: 4) == 4, "gap ends");
            Check(p.ColorAt(1, 0, 10, 8, bg: 4) == 9, "top gap pins its own color");
            Check(p.ColorAt(4, 4, 10, 8, bg: 4) == -1, "inside is free");
            Check(default(BorderPins).IsEmpty && default(BorderPins).ColorAt(0, 0, 4, 4, 0) == -1, "default pins nothing");
            Check(BorderPins.Ground(-1).IsEmpty && BorderPins.Ground(3).Bottom == 3, "Ground");
            Check(BorderPins.FromSettings(-1).IsEmpty, "no settings, no pins");
            var s = BorderPins.FromSettings(groundColor: 2, skyColor: 1, closed: true);
            Check(s.Top == 1 && s.Bottom == 2 && s.Left == BorderPins.Background && s.Right == BorderPins.Background, $"sky+ground+closed: {s}");
            Check(BorderPins.FromSettings(-1, -1, closed: true).Equals(BorderPins.Frame()), "closed alone is a background frame");
            Check(new BorderPins(top: 3).WithGroundFallback(1).Bottom == 1 && new BorderPins(bottom: 2).WithGroundFallback(1).Bottom == 2, "ground fallback");
        }),
        ("border_ground_matches_old_ground_row", () =>
        {
            // Captured from main at 95ae24c (the old ground-row loop) with SolveOpen(..., groundColor: g).
            // Also pins LegacyEntropyScan: with it on, rollouts match main bit for bit.
            var cases = new (string File, bool Per, int Sym, int Ground, string Golden)[]
            {
                ("sideview_platformer.png", false, 2, -2, "g=1 pass=40 hash=04552AC313B8AB57"),
                ("archipelago_4color.png", true, 8, 1, "g=1 pass=38 hash=E221988586C5E856"),
                ("road_web_2color.png", true, 8, 0, "g=0 pass=40 hash=D71727809230C004"),
            };
            foreach (var c in cases)
            {
                var bmp = Input(c.File);
                int g = c.Ground == -2 ? bmp.Pixels[(bmp.Height - 1) * bmp.Width] : c.Ground;
                var ws = new OverlappingWorkspace { LegacyEntropyScan = true }; // the goldens predate the entropy heap
                foreach (bool viaPins in new[] { false, true })
                {
                    string got = HashRolls(bmp, c.Per, c.Sym, g, ws, viaPins);
                    Check(got == c.Golden, $"{c.File} viaPins={viaPins}: {got}, golden {c.Golden}");
                }
            }
        }),
        ("border_frame_closes_dungeon", () =>
        {
            var b = Preset("cluster_01_20x13.png");
            var m = Model(b, periodic: true, sym: 8);
            byte bg = m.BackgroundColor;
            int w = 32, h = 24, edgeOk = 0;
            int pass = Rolls(m, w, h, BorderPins.Frame(), 30, sym =>
            {
                for (int x = 0; x < w; x++) Check(sym[x] == bg && sym[(h - 1) * w + x] == bg, "top/bottom rows are background");
                for (int y = 0; y < h; y++) Check(sym[y * w] == bg && sym[y * w + w - 1] == bg, "left/right columns are background");
                edgeOk++;
            });
            Check(pass >= 15, $"closed dungeon still collapses: {pass}/30");
        }),
        ("border_sky_and_ground_rows", () =>
        {
            var b = Input("sideview_platformer.png");
            int ground = b.Pixels[(b.Height - 1) * b.Width];
            int sky = b.Pixels[0];
            Check(sky != ground, "fixture has different sky and ground");
            var m = Model(b, periodic: false, sym: 2);
            int w = 40, h = 24;
            int pass = Rolls(m, w, h, BorderPins.FromSettings(ground, sky), 30, sym =>
            {
                for (int x = 0; x < w; x++)
                {
                    Check(sym[x] == sky, $"top row is sky at x={x}");
                    Check(sym[(h - 1) * w + x] == ground, $"bottom row is ground at x={x}");
                }
            });
            Check(pass >= 10, $"sky+ground still collapses: {pass}/30");
        }),
        ("border_gap_pins_its_color", () =>
        {
            var b = Preset("cluster_01_20x13.png");
            var m = Model(b, periodic: true, sym: 8);
            int w = 32, h = 24;
            // Free gap: a 3-cell hole in the top of the frame. Over enough rolls, something other than rock shows up in it.
            var free = new BorderPins(BorderPins.Background, BorderPins.Background, BorderPins.Background, BorderPins.Background,
                [new BorderGap(BorderSide.Top, 10, 3)]);
            bool sawOpen = false;
            int pass = Rolls(m, w, h, free, 60, sym =>
            {
                for (int x = 0; x < w; x++)
                    if (x < 10 || x >= 13) Check(sym[x] == m.BackgroundColor, $"rest of the top row stays closed (x={x})");
                    else if (sym[x] != m.BackgroundColor) sawOpen = true;
            });
            Check(pass > 0, "frame with a gap collapses");
            Check(sawOpen, "the gap is actually free");
        }),
        ("border_conflict_fails_cleanly", () =>
        {
            // Color 1 only ever appears as a lone pixel, so a whole row of it is impossible.
            var px = new byte[25];
            px[12] = 1;
            var m = OverlappingModel3x3.Compile(px, 5, 5, colorCount: 2, bgColor: 0, periodicInput: true, symmetry: 8)!;
            var ws = new OverlappingWorkspace { Contradictions = new ContradictionLog() };
            var rng = new FastRng(1);
            bool ok = OverlappingWfcSolver.SolveOpen(m, 12, 10, ref rng, ws, out _, border: new BorderPins(top: 1));
            Check(!ok, "unsatisfiable pin fails");
            Check(ws.Contradictions!.Count == 1, $"and is logged once, got {ws.Contradictions.Count}");

            // A pin outside the palette is ignored, as the ground row always was.
            var b = Preset("cluster_01_20x13.png");
            var dm = Model(b, periodic: true, sym: 8);
            var ws2 = new OverlappingWorkspace();
            var rngA = new FastRng(3); var rngB = new FastRng(3);
            bool okA = OverlappingWfcSolver.SolveOpen(dm, 16, 12, ref rngA, ws2, out var a, copyOutput: true);
            bool okB = OverlappingWfcSolver.SolveOpen(dm, 16, 12, ref rngB, ws2, out var bb, copyOutput: true, border: BorderPins.Frame(15));
            Check(okA == okB && a.AsSpan().SequenceEqual(bb), "out-of-palette pin is a no-op");
        }),
        ("border_resample_and_trace_take_pins", () =>
        {
            var b = Preset("cluster_01_20x13.png");
            var m = Model(b, periodic: true, sym: 8);
            byte bg = m.BackgroundColor;
            int w = 24, h = 18;
            var ws = new OverlappingWorkspace();
            byte[]? map = null;
            for (ulong s = 0; s < 20 && map is null; s++)
            {
                var rng = new FastRng(700 + s);
                if (OverlappingWfcSolver.SolveOpenTrace(m, w, h, b.Palette, ref rng, ws, out var sym, out var frames, border: BorderPins.Frame()))
                {
                    map = sym;
                    Check(frames.Count >= 2, "trace recorded frames");
                }
            }
            Check(map is not null, "trace with a frame collapses");
            for (int x = 0; x < w; x++) Check(map![x] == bg, "trace output is framed");
            bool resampled = false;
            for (ulong s = 0; s < 20 && !resampled; s++)
            {
                var rng = new FastRng(900 + s);
                if (OverlappingWfcSolver.ResamplePatch(m, w, h, map!, 0, 0, 8, 6, ref rng, ws, out var next, border: BorderPins.Frame()))
                {
                    resampled = true;
                    for (int x = 0; x < 8; x++) Check(next[x] == bg, "resampled corner patch keeps the frame");
                }
            }
            Check(resampled, "resample with a frame succeeds");
        }),
    ];

    private static string HashRolls(IndexedBitmap bmp, bool per, int sym, int g, OverlappingWorkspace ws, bool viaPins)
    {
        var model = Model(bmp, per, sym);
        ulong h = 1469598103934665603UL;
        int pass = 0;
        for (int i = 0; i < 40; i++)
        {
            var rng = new FastRng(9100UL + (ulong)i);
            bool ok = viaPins
                ? OverlappingWfcSolver.SolveOpen(model, 40, 24, ref rng, ws, out var s, copyOutput: true, border: BorderPins.Ground(g))
                : OverlappingWfcSolver.SolveOpen(model, 40, 24, ref rng, ws, out s, copyOutput: true, groundColor: g);
            h = (h ^ (ok ? 1UL : 2UL)) * 1099511628211UL;
            if (ok) { pass++; foreach (var b in s) h = (h ^ b) * 1099511628211UL; }
        }
        return $"g={g} pass={pass} hash={h:X16}";
    }
}

/// <summary>Tests for the entropy heap that picks the next cell to observe (issue #17).</summary>
public static class EntropyHeapTests
{
    private sealed class CheckFailed(string message) : Exception(message);

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new CheckFailed(message);
    }

    private static OverlappingModel3x3 Model(string rel, bool periodic = true, int sym = 8)
    {
        string root = Directory.GetCurrentDirectory();
        foreach (var dir in new[] { root, AppContext.BaseDirectory, Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..")) })
            if (Directory.Exists(Path.Combine(dir, "inputs"))) { root = dir; break; }
        var b = PngDecoder.LoadIndexedPng(Path.Combine(root, rel), autoCropBorder: false);
        return OverlappingModel3x3.Compile(b.Pixels, b.Width, b.Height, b.Palette.Length, b.BackgroundColorIndex, periodic, sym)!;
    }

    private static (int Pass, ulong Hash) Rolls(OverlappingModel3x3 m, int w, int h, int n, bool legacy, ulong seed = 31000)
    {
        var ws = new OverlappingWorkspace { LegacyEntropyScan = legacy };
        ulong hash = 1469598103934665603UL;
        int pass = 0;
        for (int i = 0; i < n; i++)
        {
            var rng = new FastRng(seed + (ulong)i);
            bool ok = OverlappingWfcSolver.SolveOpen(m, w, h, ref rng, ws, out var sym, copyOutput: true);
            hash = (hash ^ (ok ? 1UL : 2UL)) * 1099511628211UL;
            if (ok) { pass++; foreach (var b in sym) hash = (hash ^ b) * 1099511628211UL; }
        }
        return (pass, hash);
    }

    public static IEnumerable<(string Name, Action Body)> All() =>
    [
        ("heap_deterministic_and_workspace_clean", () =>
        {
            var m = Model("inputs/archipelago_4color.png");
            var a = Rolls(m, 40, 40, 12, legacy: false);
            var b = Rolls(m, 40, 40, 12, legacy: false);
            Check(a == b, "same seeds, same maps");
            // A workspace that first ran a bigger map must give the same answers.
            var ws = new OverlappingWorkspace();
            var big = new FastRng(1);
            OverlappingWfcSolver.SolveOpen(m, 90, 70, ref big, ws, out _);
            ulong hash = 1469598103934665603UL;
            int pass = 0;
            for (int i = 0; i < 12; i++)
            {
                var rng = new FastRng(31000UL + (ulong)i);
                bool ok = OverlappingWfcSolver.SolveOpen(m, 40, 40, ref rng, ws, out var sym, copyOutput: true);
                hash = (hash ^ (ok ? 1UL : 2UL)) * 1099511628211UL;
                if (ok) { pass++; foreach (var x in sym) hash = (hash ^ x) * 1099511628211UL; }
            }
            Check((pass, hash) == a, "reused workspace gives the same maps");
        }),
        ("heap_pass_rate_matches_scan", () =>
        {
            // Same algorithm, different tie-break stream: pass rates should agree within noise.
            foreach (var (file, w, h, n) in new[] { ("inputs/archipelago_4color.png", 48, 48, 120), ("presets/warren_snippets/cluster_02_25x17.png", 40, 30, 120) })
            {
                var m = Model(file);
                var heap = Rolls(m, w, h, n, legacy: false);
                var scan = Rolls(m, w, h, n, legacy: true);
                var rh = PassStats.Wilson(heap.Pass, n);
                var rs = PassStats.Wilson(scan.Pass, n);
                Check(rh.Low <= rs.High && rs.Low <= rh.High, $"{file}: heap {heap.Pass}/{n}, scan {scan.Pass}/{n}");
            }
        }),
        ("heap_picks_lowest_entropy", () =>
        {
            // Drive the heap directly against a brute-force minimum while random cells change entropy, collapse or empty.
            const int n = 300;
            var ws = new OverlappingWorkspace();
            ws.EnsureCapacity(n, n, 4, 1);
            var pops = new int[n];
            var sumW = new double[n];
            var sumWLW = new double[n];
            var dirty = new bool[n];
            var r = new FastRng(5);
            void Randomize(int i)
            {
                pops[i] = 2 + (int)(r.NextU64() % 6);
                double w1 = 1 + r.NextDouble() * 9, w2 = 1 + r.NextDouble() * 9;
                sumW[i] = w1 + w2;
                sumWLW[i] = w1 * Math.Log(w1) + w2 * Math.Log(w2);
            }
            for (int i = 0; i < n; i++) { Randomize(i); if (i % 17 == 0) pops[i] = 1; }
            var rng = new FastRng(9);
            Check(EntropyHeap.Build(ws, pops, sumW, sumWLW, dirty, n, ref rng), "build");
            var open = new HashSet<int>(Enumerable.Range(0, n).Where(i => pops[i] > 1));
            double Key(int i) => (sumW[i] > 1e-12 ? Math.Log(sumW[i]) - sumWLW[i] / sumW[i] : 0) + ws.Jitter[i];
            int picks = 0;
            while (true)
            {
                // Touch a few cells: new entropy (up or down), or collapse to one pattern.
                for (int t = 0; t < 5 && open.Count > 0; t++)
                {
                    int i = open.ElementAt((int)(r.NextU64() % (ulong)open.Count));
                    if (r.NextDouble() < 0.2) { pops[i] = 1; open.Remove(i); }
                    else Randomize(i);
                    dirty[i] = true;
                }
                int expect = open.Count == 0 ? -1 : open.MinBy(Key);
                int got = EntropyHeap.Next(ws, pops, sumW, sumWLW, dirty, n);
                Check(got == expect, $"pick {picks}: heap {got}, brute force {expect}");
                Check(!dirty.Any(x => x), "dirty flags cleared");
                if (got < 0) break;
                open.Remove(got);
                pops[got] = 1;
                picks++;
            }
            Check(picks > 100, $"picks: {picks}");

            // An emptied cell is reported, not picked.
            Randomize(3); pops[3] = 0; dirty[3] = true;
            Check(EntropyHeap.Next(ws, pops, sumW, sumWLW, dirty, n) == EntropyHeap.Emptied, "emptied cell reported");
        }),
    ];
}
