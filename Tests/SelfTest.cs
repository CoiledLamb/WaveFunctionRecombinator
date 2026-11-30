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
