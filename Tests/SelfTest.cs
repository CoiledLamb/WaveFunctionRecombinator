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
        return WfrCompiler.Run(bmp, profile, iterations: 192, rolloutsPerCandidate: 10, quiet: true);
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
