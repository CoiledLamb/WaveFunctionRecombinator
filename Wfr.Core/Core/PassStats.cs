namespace WfrQud.Core;

/// <summary>A pass rate measured from <see cref="Rolls"/> collapses, with a 95% range.</summary>
public readonly record struct PassRange(int Passes, int Rolls, double Rate, double Low, double High);

/// <summary>
/// Pass-rate ranges. Uses the Wilson score interval, which stays honest at 0/n and n/n
/// where the usual plus-or-minus formula claims certainty it does not have.
/// </summary>
public static class PassStats
{
    public static PassRange Wilson(int passes, int rolls, double z = 1.96)
    {
        if (rolls <= 0) return new PassRange(0, 0, 0, 0, 1);
        passes = Math.Clamp(passes, 0, rolls);
        double n = rolls;
        double p = passes / n;
        double z2 = z * z;
        double denom = 1.0 + z2 / n;
        double centre = (p + z2 / (2 * n)) / denom;
        double half = z * Math.Sqrt(p * (1 - p) / n + z2 / (4 * n * n)) / denom;
        double low = Math.Clamp(centre - half, 0, 1);
        double high = Math.Clamp(centre + half, 0, 1);
        if (passes == 0) low = 0;
        if (passes == rolls) high = 1;
        return new PassRange(passes, rolls, p, low, high);
    }

    /// <summary>Formats as <c>98% (93–99%, n=100)</c>.</summary>
    public static string Format(PassRange r)
    {
        static int Pct(double v) => (int)Math.Round(v * 100.0, MidpointRounding.AwayFromZero);
        return $"{Pct(r.Rate)}% ({Pct(r.Low)}–{Pct(r.High)}%, n={r.Rolls})";
    }
}
