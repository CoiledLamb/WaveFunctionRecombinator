using WfrQud.Core;
using WfrQud.Export;
using WfrQud.Profiles;

namespace WfrQud.Tests;

/// <summary>
/// Built-in tests (the project takes no NuGet packages, so no test framework).
/// Run with <c>dotnet run -c Release -- selftest [filter]</c>.
/// </summary>
public static class SelfTest
{
    private sealed class CheckFailed(string message) : Exception(message);

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new CheckFailed(message);
    }

    private static void Near(double actual, double expected, double tol = 0.001, string what = "")
        => Check(Math.Abs(actual - expected) <= tol, $"{what} expected {expected} ± {tol}, got {actual}");

    // ---- shared fixtures -------------------------------------------------------------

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

    /// <summary>The road-web example on the network profile, 192 candidates at 10 rolls.</summary>
    private static readonly Dictionary<(int, int), WfrCompileResult> Cache = new();

    private static WfrCompileResult RunNetwork192(int confirm = 0, int audit = 0)
    {
        if (Cache.TryGetValue((confirm, audit), out var hit)) return hit;
        return Cache[(confirm, audit)] = RunNetwork192Fresh(confirm, audit);
    }

    private static WfrCompileResult RunNetwork192Fresh(int confirm = 0, int audit = 0)
    {
        var bmp = PngDecoder.LoadIndexedPng(Path.Combine(Root(), "inputs", "road_web_2color.png"), autoCropBorder: false);
        var profile = WfrQud.Profiles.ProfileLibrary.Resolve("network", 9, 45, null, null, null);
        return WfrCompiler.Run(bmp, profile, iterations: 192, rolloutsPerCandidate: 10, quiet: true, confirmRollouts: confirm, auditRollouts: audit);
    }

    // Captured from the untouched code at 3cd1caa (Task 2, step 1). Any change to these means
    // the search itself changed. Measured with the .NET 10 runtime on Linux x64.
    // Re-captured for #15: motif fidelity now compares 2x2 motifs under the profile's symmetry
    // (was 97.7315 before; the same run with symmetry-blind motifs still gives that).
    // Re-captured for #17: the entropy heap draws tie-break jitter once per cell at tick 0 instead of every
    // step, so rollouts take a different random stream (was 97.6415 with the linear scan).
    private const double GoldenFitness = 97.8838;
    private const int GoldenFilled = 24;

    private static List<WfrElite> Elites(WfrCompileResult r)
    {
        var list = new List<WfrElite>();
        for (int y = 0; y < r.Profile.BinsY; y++)
            for (int x = 0; x < r.Profile.BinsX; x++)
                if (r.Archive[x, y] is { } el) list.Add(el);
        return list;
    }

    private static double? SearchFitness(WfrCompileResult before, WfrElite el)
        => before.Archive[el.BinX, el.BinY]?.Eval.Fitness;

    private static bool IsNonIncreasing(IEnumerable<double?> xs)
    {
        double prev = double.PositiveInfinity;
        foreach (var x in xs)
        {
            if (x is null || x > prev) return false;
            prev = x.Value;
        }
        return true;
    }

    private static bool SameSlotsAndPixels(WfrCompileResult a, WfrCompileResult b)
    {
        for (int y = 0; y < a.Profile.BinsY; y++)
            for (int x = 0; x < a.Profile.BinsX; x++)
            {
                var ea = a.Archive[x, y]; var eb = b.Archive[x, y];
                if ((ea is null) != (eb is null)) return false;
                if (ea is null) continue;
                if (ea.BinX != eb!.BinX || ea.BinY != eb.BinY || !ea.Pixels.AsSpan().SequenceEqual(eb.Pixels)) return false;
            }
        return true;
    }

    private static bool Throws<T>(Action body) where T : Exception
    {
        try { body(); return false; }
        catch (T) { return true; }
    }

    private static WfrEval ZeroPassEval(int rolls)
        => new WfrEval(false, -1, 0, 0, 0, 0, 0, new(), [], 0, 0, []) { Rolls = rolls, Passes = 0 };

    private static WfrCompileResult WithEmptyArchive(WfrCompileResult r)
        => r with { Archive = new WfrElite?[r.Profile.BinsX, r.Profile.BinsY], FilledCells = 0 };

    private static double BestFitness(WfrCompileResult r)
        => Elites(r).Select(e => e.Eval.Fitness).DefaultIfEmpty(0).Max();

    // ---- palette, roles and motif fixtures (#12-#15) ------------------------------------

    private static readonly PngRenderer.Rgba Rock = new(20, 20, 24);
    private static readonly PngRenderer.Rgba DarkWall = new(90, 60, 40);
    private static readonly PngRenderer.Rgba Sandstone = new(230, 200, 150);

    /// <summary>
    /// Two walled rooms joined by a walled corridor on a rock background, drawn from chars:
    /// '#' rock, 'W' wall, '.' floor. Returned as an RGBA PNG on disk so it goes through the real decoder.
    /// </summary>
    private static readonly string[] DungeonArt =
    [
        "##################",
        "#WWWWWW####WWWWWW#",
        "#W....W####W....W#",
        "#W....WWWWWW....W#",
        "#W..............W#",
        "#W....WWWWWW....W#",
        "#W....W####W....W#",
        "#WWWWWW####WWWWWW#",
        "##################",
    ];

    private static string WritePng(string[] art, Func<char, PngRenderer.Rgba> color)
    {
        int w = art[0].Length, h = art.Length;
        var canvas = new PngRenderer.PixelCanvas(w, h, color(art[0][0]));
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                canvas.SetPixel(x, y, color(art[y][x]));
        string path = Path.Combine(Path.GetTempPath(), $"wfr-selftest-{Guid.NewGuid():N}.png");
        canvas.SavePng(path);
        return path;
    }

    private static IndexedBitmap LoadArt(string[] art, Func<char, PngRenderer.Rgba> color)
    {
        string path = WritePng(art, color);
        try { return PngDecoder.LoadIndexedPng(path, autoCropBorder: false); }
        finally { File.Delete(path); }
    }

    private static int IndexOf(IndexedBitmap b, PngRenderer.Rgba c) => Array.IndexOf(b.Palette, c);

    private static CanyonMask AllCarvable(int w, int h)
        => new("t", w, h, new MaskCell[w * h], Enumerable.Repeat('.', w * h).ToArray(), new int[w * h], 0, w * h);

    private static IEnumerable<IndexedBitmap> BundledInputs()
    {
        var files = Directory.GetFiles(Path.Combine(Root(), "inputs"))
            .Concat(Directory.Exists(Path.Combine(Root(), "presets")) ? Directory.GetFiles(Path.Combine(Root(), "presets"), "*.png", SearchOption.AllDirectories) : []);
        foreach (var f in files.OrderBy(f => f))
        {
            if (f.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                yield return PngDecoder.LoadIndexedPng(f, autoCropBorder: false);
            else if (f.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                yield return PngDecoder.LoadIndexedFromSymbolGrid(QudMapLoader.LoadSymbolGrid(f));
        }
    }

    private static IEnumerable<(string Name, Action Body)> All() =>
    [
        ("wilson_10_of_10",   () => { var r = PassStats.Wilson(10, 10);   Near(r.Low, 0.722, what: "low"); Near(r.High, 1.0, what: "high"); }),
        ("wilson_98_of_100",  () => { var r = PassStats.Wilson(98, 100);  Near(r.Low, 0.930, what: "low"); Near(r.High, 0.994, what: "high"); Near(r.Rate, 0.98, what: "rate"); }),
        ("wilson_100_of_100", () => { var r = PassStats.Wilson(100, 100); Near(r.Low, 0.963, what: "low"); Near(r.High, 1.0, what: "high"); }),
        ("wilson_0_of_100",   () => { var r = PassStats.Wilson(0, 100);   Near(r.Low, 0.0, what: "low");   Near(r.High, 0.037, what: "high"); }),
        ("wilson_0_of_0",     () => { var r = PassStats.Wilson(0, 0);     Near(r.Rate, 0.0, what: "rate"); Near(r.Low, 0.0, what: "low"); Near(r.High, 1.0, what: "high"); }),
        ("format_range",      () =>
        {
            Check(PassStats.Format(PassStats.Wilson(98, 100)) == "98% (93–99%, n=100)", "98/100 -> " + PassStats.Format(PassStats.Wilson(98, 100)));
            Check(PassStats.Format(PassStats.Wilson(0, 100))  == "0% (0–4%, n=100)",   "0/100 -> " + PassStats.Format(PassStats.Wilson(0, 100)));
        }),
        ("crossover_takes_only_parent_edits", () =>
        {
            int w = 12, h = 10;
            var orig = new byte[w * h];
            var a = (byte[])orig.Clone(); var b = (byte[])orig.Clone();
            a[2 * w + 2] = 1; a[2 * w + 3] = 1;        // clump in the top left
            b[7 * w + 9] = 2; b[8 * w + 9] = 2;        // clump in the bottom right
            b[2 * w + 2] = 3;                          // overlaps a's clump
            var rng = new FastRng(5);
            bool sawBoth = false;
            for (int t = 0; t < 200; t++)
            {
                var c = WfrCompiler.Crossover(a, b, orig, null, w, h, null, ref rng);
                int edits = 0;
                for (int i = 0; i < c.Length; i++)
                {
                    if (c[i] == orig[i]) continue;
                    edits++;
                    Check(c[i] == a[i] || c[i] == b[i], $"pixel {i} came from neither parent");
                }
                Check(edits > 0, "a crossover child always keeps at least one clump");
                if (c[7 * w + 9] == 2 && c[2 * w + 3] == 1) sawBoth = true;
            }
            Check(sawBoth, "clumps from both parents can meet in one child");
        }),
        ("crossover_respects_lock_and_cap", () =>
        {
            int w = 10, h = 10;
            var orig = new byte[w * h];
            var a = new byte[w * h]; var b = new byte[w * h];
            for (int i = 0; i < a.Length; i++) { a[i] = 1; b[i] = 2; }
            var lockMask = new bool[w * h];
            for (int i = 0; i < w; i++) lockMask[i] = true;
            var rng = new FastRng(9);
            for (int t = 0; t < 50; t++)
            {
                var c = WfrCompiler.Crossover(a, b, orig, lockMask, w, h, 7, ref rng);
                for (int i = 0; i < w; i++) Check(c[i] == 0, "locked row stays original");
                Check(c.Count(v => v != 0) <= 7, "max diffs holds");
            }
        }),
        ("extra_parent_joins_crossover", () =>
        {
            var bmp = PngDecoder.LoadIndexedPng(Path.Combine(Root(), "inputs", "road_web_2color.png"), autoCropBorder: false);
            var profile = WfrQud.Profiles.ProfileLibrary.Resolve("network", 9, 45, null, null, null);
            var hand = (byte[])bmp.Pixels.Clone();
            for (int x = 3; x < 7; x++) hand[5 * bmp.Width + x] = (byte)(1 - hand[5 * bmp.Width + x]);
            var r = WfrCompiler.Run(bmp, profile, iterations: 320, rolloutsPerCandidate: 2, quiet: true, confirmRollouts: 0, auditRollouts: 0,
                crossoverRate: 1.0, extraParents: [hand]);
            Check(r.Crossed > 0, $"crossover ran with a hand-edited parent ({r.Crossed})");
            Check(r.Original.Width == bmp.Width && r.Original.Height == bmp.Height, "an extra parent turns auto-crop off");
            Check(Throws<ArgumentException>(() => WfrCompiler.Run(bmp, profile, iterations: 8, quiet: true, confirmRollouts: 0, auditRollouts: 0, extraParents: [new byte[3]])),
                "a parent of the wrong size is refused");
        }),
        ("zero_pass_abort_stops_early", () =>
        {
            // The noisy archipelago fails most rolls; with abort after 2, no all-fail eval spends more than 2.
            var bmp = PngDecoder.LoadIndexedPng(Path.Combine(Root(), "Tests", "fixtures", "archipelago_noisy.png"), autoCropBorder: false);
            var profile = WfrQud.Profiles.ProfileLibrary.Resolve("clusters", 9, 45, null, null, null);
            var full = WfrCompiler.Run(bmp, profile, iterations: 48, rolloutsPerCandidate: 10, quiet: true, confirmRollouts: 0, auditRollouts: 0, zeroPassAbort: 0);
            var cut = WfrCompiler.Run(bmp, profile, iterations: 48, rolloutsPerCandidate: 10, quiet: true, confirmRollouts: 0, auditRollouts: 0, zeroPassAbort: 2);
            Check(cut.TotalCollapses < full.TotalCollapses, $"abort saves rolls ({cut.TotalCollapses} vs {full.TotalCollapses})");
        }),
        ("golden_network_192", () =>
        {
            var r = RunNetwork192();
            Check(Math.Round(BestFitness(r), 4) == GoldenFitness && r.FilledCells == GoldenFilled,
                $"expected best={GoldenFitness:F4} filled={GoldenFilled}, got best={BestFitness(r):F4} filled={r.FilledCells}");
        }),
        ("measure_counts_rolls", () =>
        {
            var res = RunNetwork192();
            var a = WfrCompiler.Measure(res.Context, res.Original.Pixels, 40, 7UL);
            var b = WfrCompiler.Measure(res.Context, res.Original.Pixels, 40, 7UL);
            Check(a.Rolls == 40, $"rolls {a.Rolls}");
            Check(a.Passes >= 0 && a.Passes <= 40, "passes in range");
            Check(a.Passes == b.Passes && a.Fitness == b.Fitness, "same seed, same answer");
        }),
        ("measure_size_override", () =>
        {
            var res = RunNetwork192();
            var e = WfrCompiler.Measure(res.Context, res.Original.Pixels, 8, 7UL, genW: 60, genH: 40);
            Check(e.SampleWidth == 60 && e.SampleHeight == 40, $"size override reaches the eval ({e.SampleWidth}x{e.SampleHeight})");
        }),
        ("collapses_counted", () =>
        {
            var res = RunNetwork192();
            Check(res.TotalCollapses == 192L * 10, $"search collapses {res.TotalCollapses}");
        }),
        ("truthcheck_shape", () =>
        {
            var res = RunNetwork192();
            var t = TruthCheck.Run(res, truthRollouts: 60);
            Check(t.Rows.Length == res.FilledCells + 1, "one row per elite plus the original");
            Check(t.Rows.All(r => r.TrueRate >= 0 && r.TrueRate <= 1), "rates are rates");
            Check(t.Rows.All(r => r.InRange is null), "nothing is audited yet");
        }),
        ("confirm_zero_is_today", () =>
        {
            var r = RunNetwork192(confirm: 0);
            Check(Math.Round(BestFitness(r), 4) == GoldenFitness && r.FilledCells == GoldenFilled, "golden");
        }),
        ("confirm_scores_are_fresh", () =>
        {
            var r = RunNetwork192(confirm: 20);
            Check(Elites(r).All(e => e.Eval.Rolls == 20), "every stored score comes from the 20 confirm rolls");
        }),
        ("confirm_is_deterministic", () =>
        {
            var a = RunNetwork192Fresh(confirm: 20);
            var b = RunNetwork192Fresh(confirm: 20);
            Check(BestFitness(a) == BestFitness(b) && a.FilledCells == b.FilledCells, "same seed, same grid");
        }),
        ("confirm_collapses_counted", () =>
        {
            var r = RunNetwork192(confirm: 20);
            Check(r.TotalCollapses > 192L * 10 && (r.TotalCollapses - 1920) % 20 == 0, $"confirm rolls are counted ({r.TotalCollapses})");
        }),
        ("audit_marks_everything", () =>
        {
            var r = RunNetwork192(confirm: 20, audit: 100);
            Check(r.OriginalEval.Audited && r.OriginalEval.Rolls == 100, "original audited");
            Check(Elites(r).All(e => e.Eval.Audited && e.Eval.Rolls == 100), "every elite audited");
        }),
        ("audit_never_moves_elites", () =>
        {
            var before = RunNetwork192(confirm: 20, audit: 0);
            var after = WfrCompiler.Audit(before, 100);
            Check(SameSlotsAndPixels(before, after), "same owners, same bitmaps");
        }),
        ("audit_order_best_first", () =>
        {
            var before = RunNetwork192(confirm: 20, audit: 0);
            var seen = new List<double?>();
            WfrCompiler.Audit(before, 20, el => seen.Add(el is null ? null : SearchFitness(before, el)));
            Check(seen.Count == before.FilledCells + 1, "every elite plus the original");
            Check(seen[^1] is null, "original last");
            Check(IsNonIncreasing(seen.Take(seen.Count - 1)), "best fitness first");
        }),
        ("audit_keeps_zero_pass_elite", () =>
        {
            var before = RunNetwork192(confirm: 20, audit: 0);
            var after = WfrCompiler.Audit(before, 100, measure: (_, _) => ZeroPassEval(rolls: 100));
            Check(Elites(after).Count == Elites(before).Count, "nothing dropped");
            var e0 = Elites(after)[0].Eval;
            Check(PassStats.Format(PassStats.Wilson(e0.Passes, e0.Rolls)) == "0% (0–4%, n=100)", "reported honestly");
        }),
        ("audit_empty_archive", () =>
        {
            var after = WfrCompiler.Audit(WithEmptyArchive(RunNetwork192(confirm: 20, audit: 0)), 20);
            Check(after.OriginalEval.Audited, "original still audited");
        }),
        ("size_curve_three_points", () =>
        {
            var r = RunNetwork192();
            var c = WfrCompiler.SizeCurve(r.Original.Pixels, r.Original.Width, r.Original.Height, r.Original.Palette.Length, r.Original.BackgroundColorIndex, r.Profile);
            Check(c.Length == 3, "three sizes");
            Check((c[0].Width, c[0].Height) == (48, 32) && (c[1].Width, c[1].Height) == (68, 45) && (c[2].Width, c[2].Height) == (96, 64),
                "1x, 2x, 4x area: " + string.Join(", ", c.Select(p => $"{p.Width}x{p.Height}")));
            Check(c.All(p => p.Pass.Rolls == 50), "50 rolls each");
            Check(c.All(p => !p.Clamped), "nothing near the ceiling at this size");
        }),
        ("size_curve_skips_canyon", () =>
        {
            var r = RunNetwork192();
            Check(WfrCompiler.SizeCurve(r.Original.Pixels, r.Original.Width, r.Original.Height, r.Original.Palette.Length, r.Original.BackgroundColorIndex, r.Profile with { Mode = "canyon" }).Length == 0, "no curve for mask profiles");
        }),
        ("cancel_before_start", () =>
        {
            var bmp = PngDecoder.LoadIndexedPng(Path.Combine(Root(), "inputs", "road_web_2color.png"), autoCropBorder: false);
            var profile = WfrQud.Profiles.ProfileLibrary.Resolve("network", 9, 45, null, null, null);
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            Check(Throws<OperationCanceledException>(() => WfrCompiler.Run(bmp, profile, iterations: 192, rolloutsPerCandidate: 10, quiet: true, confirmRollouts: 0, auditRollouts: 0, cancellationToken: cts.Token)),
                "a cancelled token stops the run before it starts");
        }),
        ("cancel_mid_search", () =>
        {
            var bmp = PngDecoder.LoadIndexedPng(Path.Combine(Root(), "inputs", "road_web_2color.png"), autoCropBorder: false);
            var profile = WfrQud.Profiles.ProfileLibrary.Resolve("network", 9, 45, null, null, null);
            using var cts = new CancellationTokenSource();
            int lastEvaluated = -1;
            bool threw = Throws<OperationCanceledException>(() => WfrCompiler.Run(bmp, profile, iterations: 5000, rolloutsPerCandidate: 10, quiet: true, confirmRollouts: 0, auditRollouts: 0,
                onProgress: snap => { lastEvaluated = snap.Evaluated; if (snap.Phase == "evolving") cts.Cancel(); },
                cancellationToken: cts.Token));
            Check(threw, "cancelling from a progress callback stops the run");
            Check(lastEvaluated > 0 && lastEvaluated < 5000, $"stopped after the first batch, not at the end ({lastEvaluated} of 5000)");
        }),
        ("cancel_audit", () =>
        {
            var before = RunNetwork192(confirm: 20, audit: 0);
            using var cts = new CancellationTokenSource();
            int seen = 0;
            Check(Throws<OperationCanceledException>(() => WfrCompiler.Audit(before, 20, _ => { if (++seen == 1) cts.Cancel(); }, cancellationToken: cts.Token)),
                "audit stops when cancelled");
            Check(seen < before.FilledCells + 1, $"audit stopped early ({seen} of {before.FilledCells + 1})");
        }),
        ("cancel_size_curve", () =>
        {
            var r = RunNetwork192();
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            Check(Throws<OperationCanceledException>(() => WfrCompiler.SizeCurve(r.Original.Pixels, r.Original.Width, r.Original.Height, r.Original.Palette.Length, r.Original.BackgroundColorIndex, r.Profile, cancellationToken: cts.Token)),
                "size check stops when cancelled");
        }),
        ("job_slot_single_flight", () =>
        {
            var slot = new WfrQud.Export.WfrWebServer.JobSlot();
            var first = slot.Begin();
            var second = Task.Run(() => slot.Begin());
            Check(SpinWait.SpinUntil(() => first.Token.IsCancellationRequested, 2000), "a new job cancels the running one");
            Check(!second.Wait(100), "the new job waits for the old one to let go");
            first.Dispose();
            Check(second.Wait(2000), "then it takes the slot");
            using var lease = second.Result;
            Check(!lease.Token.IsCancellationRequested, "the new job is not cancelled");
            Check(slot.Stop() && lease.Token.IsCancellationRequested, "stop cancels the running job");
        }),
        ("job_slot_waiter_superseded", () =>
        {
            var slot = new WfrQud.Export.WfrWebServer.JobSlot();
            var first = slot.Begin();
            var second = Task.Run(() => slot.Begin());
            Check(SpinWait.SpinUntil(() => first.Token.IsCancellationRequested, 2000), "first cancelled");
            var third = Task.Run(() => slot.Begin());
            Check(Throws<OperationCanceledException>(() => { try { second.Wait(2000); } catch (AggregateException ae) { throw ae.InnerException!; } }), "a job still waiting is dropped by a newer one");
            first.Dispose();
            Check(third.Wait(2000), "the newest job runs");
            third.Result.Dispose();
            Check(!slot.Stop(), "nothing left to stop");
        }),
        ("host_check", () =>
        {
            foreach (var ok in new[] { "localhost:5050", "127.0.0.1:5050", "[::1]:5050", "LOCALHOST:5050" })
                Check(WfrQud.Export.WfrWebServer.IsLocalHost(ok, 5050), "should allow " + ok);
            foreach (var bad in new[] { null, "", "evil.example:5050", "localhost.evil.example:5050", "localhost:5051", "localhost", "127.0.0.2:5050", "user@localhost:5050", "localhost:5050/x", "0.0.0.0:5050" })
                Check(!WfrQud.Export.WfrWebServer.IsLocalHost(bad, 5050), "should block " + (bad ?? "null"));
        }),
        ("token_check", () =>
        {
            Check(WfrQud.Export.WfrWebServer.IsSessionToken("abc123", "abc123"), "match");
            Check(!WfrQud.Export.WfrWebServer.IsSessionToken(null, "abc123"), "missing");
            Check(!WfrQud.Export.WfrWebServer.IsSessionToken("", "abc123"), "empty");
            Check(!WfrQud.Export.WfrWebServer.IsSessionToken("abc124", "abc123"), "wrong");
            Check(!WfrQud.Export.WfrWebServer.IsSessionToken("abc1234", "abc123"), "longer");
        }),

        ("studio_junction_check", () =>
        {
            // 8x8 empty map with a 2x2 block cut by the top edge: non-periodic, nothing can sit above it.
            var px = new int[64];
            px[4] = px[5] = px[8 + 4] = px[8 + 5] = 1;
            var open = WfrQud.Export.WfrWebServer.CheckJunctions(px, 8, 8, 2, 1, periodicInput: false);
            Check(open.Dead.Length > 0 && open.Seam.Length == 0, $"open: {open.Dead.Length} dead, {open.Seam.Length} seam");
            Check(open.Dead.Length == open.Round.Length && open.Round.All(r => r >= 1), "one round per dead cell");
            Check(open.Dead.Contains(1 * 8 + 4), "the window over the cut block (4,1) is dead");
            Check(open.Dead.All(i => i % 8 is >= 1 and <= 6 && i / 8 is >= 1 and <= 6), "only cells with a full window");

            // the same picture read as a tile: never dead, and the block only meets itself across the wrap
            var wrap = WfrQud.Export.WfrWebServer.CheckJunctions(px, 8, 8, 2, 1, periodicInput: true);
            Check(wrap.Dead.Length == 0, "periodic input is never dead");
            Check(wrap.Seam.Length > 0 && wrap.Seam.All(i => i / 8 is 0 or 7 || i % 8 is 0 or 7), "seam-only cells sit on the frame");

            // a clean tile has nothing to show
            var empty = WfrQud.Export.WfrWebServer.CheckJunctions(new int[64], 8, 8, 2, 8, periodicInput: false);
            Check(empty.Dead.Length == 0 && empty.Seam.Length == 0, "empty map is clean");

            Check(Throws<InvalidDataException>(() => WfrQud.Export.WfrWebServer.CheckJunctions(px, 8, 8, 2, 3, false)), "bad symmetry");
            Check(Throws<InvalidDataException>(() => WfrQud.Export.WfrWebServer.CheckJunctions(px, 8, 8, 2, 1, false, patternSize: 5)), "bad pattern size");
            Check(WfrQud.Export.WfrWebServer.CheckJunctions(px, 8, 8, 2, 1, false, patternSize: 2).Patterns > 0, "N=2 check runs");
            Check(Throws<InvalidDataException>(() => WfrQud.Export.WfrWebServer.CheckJunctions(new int[63], 8, 8, 2, 1, false)), "wrong pixel count");
            Check(Throws<InvalidDataException>(() => WfrQud.Export.WfrWebServer.CheckJunctions(new int[300 * 300], 300, 300, 2, 1, false)), "too big");
        }),

        // ---- #13 alpha -------------------------------------------------------------------
        ("alpha_kept_apart_from_black", () =>
        {
            // transparent background, black outline, white fill
            var b = LoadArt(["......", ".####.", ".#oo#.", ".####.", "......"],
                c => c == '.' ? PngDecoder.Transparent : c == '#' ? new PngRenderer.Rgba(0, 0, 0) : new PngRenderer.Rgba(255, 255, 255));
            Check(b.Palette.Length == 3, $"3 colors, got {b.Palette.Length}");
            int clear = IndexOf(b, PngDecoder.Transparent), black = IndexOf(b, new PngRenderer.Rgba(0, 0, 0));
            Check(clear >= 0 && black >= 0 && clear != black, "transparent and black are separate entries");
            Check(b.BackgroundColorIndex == clear, $"background is the transparent entry ({clear}), got {b.BackgroundColorIndex}");
            Check(b.Pixels[0] == clear && b.Pixels[1 * 6 + 1] == black, "pixels map to their own entries");
        }),
        ("alpha_survives_export", () =>
        {
            var pal = new[] { PngDecoder.Transparent, new PngRenderer.Rgba(0, 0, 0), new PngRenderer.Rgba(255, 255, 255) };
            byte[] px = [0, 1, 2, 0];
            string path = Path.Combine(Path.GetTempPath(), $"wfr-selftest-{Guid.NewGuid():N}.png");
            try
            {
                PngDecoder.SaveIndexedPng(px, 2, 2, pal, path, bgColor: 0);
                var (_, _, rgba) = PngDecoder.LoadPng(path);
                Check(rgba[3] == 0 && rgba[7] == 255 && rgba[11] == 255 && rgba[15] == 0, "alpha 0 where transparent, 255 elsewhere");
                var back = PngDecoder.LoadIndexedPng(path, autoCropBorder: false);
                Check(back.Palette.Contains(PngDecoder.Transparent) && back.Palette.Contains(new PngRenderer.Rgba(0, 0, 0)), "round trip keeps both");
            }
            finally { File.Delete(path); }
            var json = PngRenderer.PaletteToJson(pal);
            Check(json[0].Length == 4 && json[0][3] == 0 && json[1][3] == 255, "pages get the alpha too");
        }),

        // ---- #14 roles -------------------------------------------------------------------
        ("roles_light_floor_dark_wall", () =>
        {
            // Light floor, darker wall: luminance order puts the wall at 1 and the floor at 2.
            var b = LoadArt(DungeonArt, c => c == '#' ? Rock : c == 'W' ? DarkWall : Sandstone);
            int floor = IndexOf(b, Sandstone), wall = IndexOf(b, DarkWall);
            Check(wall == 1 && floor == 2, $"fixture is luminance-swapped (wall {wall}, floor {floor})");
            var r = ColorRoles.Infer(b.Pixels, b.Width, b.Height, b.Palette.Length, b.BackgroundColorIndex);
            Check(r.Floor == floor && r.Wall == wall, $"floor {floor} wall {wall}, got floor {r.Floor} wall {r.Wall}");
            Check(!ColorRoles.Resolve(false, -1, -1, b.Pixels, b.Width, b.Height, b.Palette.Length, b.BackgroundColorIndex).WallRim,
                "open profiles get no floor or wall");
        }),
        ("roles_dark_floor_light_wall", () =>
        {
            var b = LoadArt(DungeonArt, c => c == '#' ? Rock : c == 'W' ? Sandstone : DarkWall);
            var r = ColorRoles.Infer(b.Pixels, b.Width, b.Height, b.Palette.Length, b.BackgroundColorIndex);
            Check(r.Floor == 1 && r.Wall == 2, $"classic order still works, got floor {r.Floor} wall {r.Wall}");
        }),
        ("roles_bright_background", () =>
        {
            // White background: background is the brightest color, not index 0.
            var b = LoadArt(DungeonArt, c => c == '#' ? new PngRenderer.Rgba(250, 250, 250) : c == 'W' ? DarkWall : Sandstone);
            Check(b.BackgroundColorIndex == 2, $"background from the border, got {b.BackgroundColorIndex}");
            var r = ColorRoles.Infer(b.Pixels, b.Width, b.Height, b.Palette.Length, b.BackgroundColorIndex);
            Check(r.Floor == IndexOf(b, Sandstone) && r.Wall == IndexOf(b, DarkWall), $"got floor {r.Floor} wall {r.Wall}");
        }),
        ("roles_overrides", () =>
        {
            var b = LoadArt(DungeonArt, c => c == '#' ? Rock : c == 'W' ? DarkWall : Sandstone);
            var r = ColorRoles.Resolve(false, floorOverride: 1, wallOverride: 2, b.Pixels, b.Width, b.Height, 3, 0);
            Check(r.Floor == 1 && r.Wall == 2, "explicit floor and wall win over the picture");
            bool threw = false;
            try { ColorRoles.Resolve(false, floorOverride: 5, wallOverride: -1, b.Pixels, b.Width, b.Height, 3, 0); }
            catch (ArgumentException) { threw = true; }
            Check(threw, "out-of-range floor is refused");
            var p = WfrQud.Profiles.ProfileLibrary.Resolve("repair", 9, 45, null, null, null, bgColor: 1, floorColor: 2, wallColor: 0);
            Check(p.BgColor == 1 && p.FloorColor == 2 && p.WallColor == 0, "cli overrides land on the profile");
            var json = System.Text.Json.JsonSerializer.Deserialize<WfrQud.Profiles.ProfileTargetConfig>("""{"WallRim":true,"FloorColor":2,"WallColor":1,"BgColor":0}""")!;
            Check(json.WallRim && json.FloorColor == 2 && json.WallColor == 1 && json.BgColor == 0, "json profiles carry them");
        }),
        ("roles_dungeon_run_uses_shape", () =>
        {
            var b = LoadArt(DungeonArt, c => c == '#' ? Rock : c == 'W' ? DarkWall : Sandstone);
            var profile = WfrQud.Profiles.ProfileLibrary.Resolve("dungeon", 4, 30, null, 24, 16) with { AutoCropBorder = false };
            var r = WfrCompiler.Run(b, profile, iterations: 64, rolloutsPerCandidate: 4, quiet: true, confirmRollouts: 0, auditRollouts: 0);
            Check(r.Profile.FloorColor == IndexOf(b, Sandstone), $"dungeon scores the sandstone as floor, got {r.Profile.FloorColor}");
            Check(r.Profile.WallColor == IndexOf(b, DarkWall), $"and the dark color as wall, got {r.Profile.WallColor}");
            Check(r.Context.Roles.Floor == r.Profile.FloorColor, "context agrees");
            var bgRun = WfrCompiler.Run(b, profile with { BgColor = 1 }, iterations: 64, rolloutsPerCandidate: 4, quiet: true, confirmRollouts: 0, auditRollouts: 0);
            Check(bgRun.Original.BackgroundColorIndex == 1, "bg override applies");
        }),
        ("roles_presets_read_floor_1_wall_2", () =>
        {
            // Every bundled dungeon preset is black rock, grey floor, white wall rim.
            int total = 0;
            foreach (var f in Directory.GetFiles(Path.Combine(Root(), "presets"), "*.png", SearchOption.AllDirectories).OrderBy(f => f))
            {
                var b = PngDecoder.LoadIndexedPng(f, autoCropBorder: false);
                var r = ColorRoles.Resolve(true, -1, -1, b.Pixels, b.Width, b.Height, b.Palette.Length, b.BackgroundColorIndex);
                total++;
                Check(r.Floor == 1 && r.Wall == 2, $"{b.Name}: floor {r.Floor} wall {r.Wall}");
            }
            Check(total >= 30, $"found the presets ({total})");
            Console.WriteLine($"    {total} presets");
        }),
        ("warren_folded_into_dungeon", () =>
        {
            bool threw = false;
            try { WfrQud.Profiles.ProfileLibrary.Resolve("warren", 9, 45, null, null, null); }
            catch (ArgumentException e) { threw = true; Check(e.Message.Contains("--canyon"), e.Message); }
            Check(threw, "warren is gone and says where it went");
            threw = false;
            try { WfrQud.Profiles.ProfileLibrary.Resolve("network", 9, 45, null, null, null, canyon: true); }
            catch (ArgumentException) { threw = true; }
            Check(threw, "canyon carving needs a wall-rim profile");
            var p = WfrQud.Profiles.ProfileLibrary.Resolve("dungeon", 9, 45, null, null, null, canyon: true);
            Check(p.Mode == "canyon" && p.WallRim, "dungeon --canyon");
        }),
        ("dungeon_in_canyon_runs", () =>
        {
            var b = LoadArt(DungeonArt, c => c == '#' ? Rock : c == 'W' ? DarkWall : Sandstone);
            var profile = WfrQud.Profiles.ProfileLibrary.Resolve("dungeon", 4, 30, null, null, null, canyon: true) with { AutoCropBorder = false };
            var r = WfrCompiler.Run(b, profile, [AllCarvable(24, 16)], iterations: 32, rolloutsPerCandidate: 4, quiet: true, confirmRollouts: 0, auditRollouts: 0);
            Check(r.Profile.FloorColor == IndexOf(b, Sandstone), $"floor from dungeon's resolve, got {r.Profile.FloorColor}");
            Check(r.OriginalEval.Valid, "the original carves");
            Check(r.FilledCells > 0, "grid gets cells");
        }),

        // ---- #15 symmetry-aware motifs, wrapped novelty mask -----------------------------
        ("motif_canonical_orbits", () =>
        {
            int k = 0x1234;                 // 1 2 / 3 4
            int rot = 0x3142, mir = 0x2143; // rotated 90, mirrored
            Check(UniversalMetrics.CanonicalMotif(k, 1) == k, "sym 1 is identity");
            Check(UniversalMetrics.CanonicalMotif(k, 2) == UniversalMetrics.CanonicalMotif(mir, 2), "sym 2 folds mirrors");
            Check(UniversalMetrics.CanonicalMotif(k, 2) != UniversalMetrics.CanonicalMotif(rot, 2), "sym 2 keeps rotations apart");
            Check(UniversalMetrics.CanonicalMotif(k, 4) == UniversalMetrics.CanonicalMotif(rot, 4), "sym 4 folds rotations");
            Check(UniversalMetrics.CanonicalMotif(k, 4) != UniversalMetrics.CanonicalMotif(mir, 4), "sym 4 keeps mirrors apart");
            Check(UniversalMetrics.CanonicalMotif(k, 8) == UniversalMetrics.CanonicalMotif(rot, 8) && UniversalMetrics.CanonicalMotif(k, 8) == UniversalMetrics.CanonicalMotif(mir, 8), "sym 8 folds both");
        }),
        ("motif_mirrored_output_scores_full", () =>
        {
            // "\" diagonal stripes in, "/" stripes out: a pure mirror of the input.
            const int n = 12;
            var input = new byte[n * n]; var output = new byte[n * n];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    input[y * n + x] = (byte)(((x - y) % 3 + 3) % 3 == 0 ? 1 : 0);
                    output[y * n + x] = (byte)((x + y) % 3 == 0 ? 1 : 0);
                }
            var t1 = UniversalMetrics.Extract2x2Motifs(input, n, n, periodic: false, symmetry: 1);
            var t8 = UniversalMetrics.Extract2x2Motifs(input, n, n, periodic: false, symmetry: 8);
            double blind = UniversalMetrics.MotifCosine(t1, output, n, n, 1);
            double aware = UniversalMetrics.MotifCosine(t8, output, n, n, 8);
            Check(aware > 0.999, $"mirrored output matches under sym 8, got {aware:F3}");
            Check(blind < 0.9, $"and was penalised before, got {blind:F3}");
        }),
        ("novel_mask_wraps_when_periodic", () =>
        {
            // A lone 1 in the corner: only a wrapped 3x3 sees it from the opposite border.
            const int w = 6, h = 5;
            var px = new byte[w * h];
            px[0] = 1;
            var codes = WfrCompiler.Collect3x3Codes(new byte[w * h], w, h, 1, periodicInput: true); // all-zero patterns only
            var flat = WfrCompiler.ComputeNovelPatternMask(px, w, h, codes, periodic: false);
            var wrap = WfrCompiler.ComputeNovelPatternMask(px, w, h, codes, periodic: true);
            Check(!flat[0] && !flat[w - 1] && !flat[(h - 1) * w + (w - 1)], "non-periodic skips the border");
            Check(wrap[0] && wrap[w - 1] && wrap[(h - 1) * w] && wrap[(h - 1) * w + (w - 1)], "periodic checks border cells through the wrap");
            Check(flat[1 * w + 1] && wrap[1 * w + 1], "interior agrees");
        }),
        ("novel_mask_follows_n", () =>
        {
            // One odd pixel inside a blank 9x8: every N x N window holding it is new, so N*N anchor cells
            // light up, all within N-1 of it. N=3 must be exactly the old 3x3 check.
            const int w = 9, h = 8, px0 = 4, py0 = 3;
            var blank = new byte[w * h];
            var px = new byte[w * h];
            px[py0 * w + px0] = 1;
            foreach (int n in new[] { 2, 3, 4 })
            {
                var codes = WfrCompiler.CollectPatternCodes(blank, w, h, 1, periodicInput: true, patternSize: n);
                Check(codes.Count == 1, $"n={n}: blank sample has one pattern, got {codes.Count}");
                var mask = WfrCompiler.ComputeNovelPatternMask(px, w, h, codes, periodic: false, patternSize: n);
                int lit = mask.Count(v => v);
                Check(lit == n * n, $"n={n}: {n * n} windows hold the pixel, {lit} lit");
                int a = PatternWindow.Anchor(n);
                for (int i = 0; i < mask.Length; i++)
                    if (mask[i])
                    {
                        int dx = i % w - px0, dy = i / w - py0;
                        Check(dx >= a - n + 1 && dx <= a && dy >= a - n + 1 && dy <= a, $"n={n}: lit cell ({i % w},{i / w}) is an anchor of a window holding the pixel");
                    }
                // a sample that already has the odd pixel adds nothing new
                var own = WfrCompiler.CollectPatternCodes(px, w, h, 1, periodicInput: true, patternSize: n);
                Check(!WfrCompiler.ComputeNovelPatternMask(px, w, h, own, periodic: true, patternSize: n).Any(v => v), $"n={n}: a map's own patterns are never new");
            }
            var old = WfrCompiler.ComputeNovelPatternMask(px, w, h, WfrCompiler.Collect3x3Codes(blank, w, h, 1), periodic: false);
            var viaN = WfrCompiler.ComputeNovelPatternMask(px, w, h, WfrCompiler.CollectPatternCodes(blank, w, h, 1, true, 3), periodic: false, patternSize: 3);
            Check(old.AsSpan().SequenceEqual(viaN), "n=3 matches the old 3x3 check");
        }),
        ("preban_end_to_end_compile", () =>
        {
            // Full compile with periodic input off on a sample that has statically dead patterns. Without
            // the tick-0 pre-ban these samples pass ~0% (#26); with it the original should pass most rolls.
            var b = PngDecoder.LoadIndexedPng(Path.Combine(Root(), "inputs", "sideview_platformer.png"), autoCropBorder: false);
            var rep = StaticDeadPatterns.Analyze(b.Pixels, b.Width, b.Height, 1, false);
            Check(rep.Summary.DeadPatterns > 0, $"fixture has dead patterns non-periodic ({rep.Summary.DeadPatterns})");
            var profile = WfrQud.Profiles.ProfileLibrary.Resolve("repair", 9, 45, null, null, null) with { PeriodicInput = false, Symmetry = 1 };
            var r = WfrCompiler.Run(b, profile, iterations: 48, rolloutsPerCandidate: 8, quiet: true, confirmRollouts: 0, auditRollouts: 40);
            var o = r.OriginalEval;
            Check(o.Rolls == 40, $"original audited over 40 rolls ({o.Rolls})");
            Check(o.Passes >= 28, $"original passes most rolls with pre-ban, got {o.Passes}/{o.Rolls}");
            Check(r.FilledCells > 0, "search found elites");
        }),

        // ---- #12 report rows -------------------------------------------------------------
        ("canyon_rows_wall_rim", () =>
        {
            var mask = AllCarvable(4, 1);
            byte[] sym = [0, 2, 1, 3]; // rock, floor(2), wall(1), other
            var rim = CanyonRows.Build(sym, mask, new ColorRoles(0, Floor: 2, Wall: 1));
            Check(rim[0] == "#.X#", $"wall-rim rows use the roles, got '{rim[0]}'");
            var plain = CanyonRows.Build(sym, mask, new ColorRoles(0));
            Check(plain[0] == "#...", $"plain rows: background is rock, got '{plain[0]}'");
        }),
        ("profile_error_lists_dungeon", () =>
        {
            try { WfrQud.Profiles.ProfileLibrary.Resolve("nope", 9, 45, null, null, null); Check(false, "should throw"); }
            catch (ArgumentException e) { Check(e.Message.Contains("dungeon"), e.Message); }
        }),
    ];

    /// <summary>Runs every test whose name contains <paramref name="filter"/>. Returns the number that failed.</summary>
    public static int Run(string? filter)
    {
        int failed = 0, ran = 0;
        foreach (var (name, body) in All().Concat(StaticDeadPatternTests.All()).Concat(BorderPinTests.All()).Concat(EntropyHeapTests.All()).Concat(PatternSizeTests.All()).Concat(ExportTests.All()))
        {
            if (filter is not null && !name.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
            ran++;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                body();
                Console.WriteLine($"PASS {name} ({sw.Elapsed.TotalSeconds:F1}s)");
            }
            catch (Exception ex)
            {
                failed++;
                string reason = ex is CheckFailed ? ex.Message : ex.ToString();
                Console.WriteLine($"FAIL {name}: {reason}");
            }
        }
        Console.WriteLine($"{ran - failed}/{ran} passed");
        return failed;
    }
}
