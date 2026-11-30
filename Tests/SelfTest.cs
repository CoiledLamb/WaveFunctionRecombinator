using WfrQud.Core;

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
    private const double GoldenFitness = 97.7315;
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
    ];

    /// <summary>Runs every test whose name contains <paramref name="filter"/>. Returns the number that failed.</summary>
    public static int Run(string? filter)
    {
        int failed = 0, ran = 0;
        foreach (var (name, body) in All())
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
