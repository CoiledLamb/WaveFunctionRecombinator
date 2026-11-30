using WfrQud.Core;

namespace WfrQud.Tests;

/// <summary>One elite (or the original, at -1,-1): what the run reported versus a long fresh measurement.</summary>
public sealed record TruthRow(int Bx, int By, double ReportedRate, int ReportedRolls, double TrueRate, bool? InRange)
{
    /// <summary>Fitness the run stored for this bitmap, and fitness from the truth rolls (-1 = invalid).</summary>
    public double ReportedFitness { get; init; }
    public double TrueFitness { get; init; }
}

public sealed record TruthReport(TruthRow[] Rows, double MeanAbsGapPts, double MaxGapPts, int Overclaims, int InRange, int Audited)
{
    /// <summary>Mean of (reported - true) fitness over elites: positive means the grid flatters itself.</summary>
    public double MeanFitnessOverclaim { get; init; }
    public double MaxFitnessOverclaim { get; init; }
}

/// <summary>
/// Measures how far reported pass rates sit from the truth: every elite and the original
/// get <c>truthRollouts</c> fresh collapses on seeds no other part of WFR uses.
/// </summary>
public static class TruthCheck
{
    public static TruthReport Run(WfrCompileResult res, int truthRollouts = 500)
    {
        var jobs = new List<(int Bx, int By, byte[] Pixels, WfrEval Eval)>
        {
            (-1, -1, res.Original.Pixels, res.OriginalEval)
        };
        for (int y = 0; y < res.Profile.BinsY; y++)
            for (int x = 0; x < res.Profile.BinsX; x++)
                if (res.Archive[x, y] is { } el) jobs.Add((x, y, el.Pixels, el.Eval));

        var rows = new TruthRow[jobs.Count];
        Parallel.For(0, jobs.Count, i =>
        {
            var (bx, by, pixels, ev) = jobs[i];
            // The original's truth seed sits just below cell (0,0)'s.
            ulong seed = bx < 0 ? 0x7206_FFFFUL : 0x7207_0000UL + (ulong)(bx + by * res.Profile.BinsX);
            var truth = WfrCompiler.Measure(res.Context, pixels, truthRollouts, seed);
            double trueRate = truth.Rolls > 0 ? (double)truth.Passes / truth.Rolls : 0;
            double reported = ev.Rolls > 0 ? (double)ev.Passes / ev.Rolls : ev.SuccessRate;
            bool? inRange = null;
            if (ev.Audited)
            {
                var r = PassStats.Wilson(ev.Passes, ev.Rolls);
                inRange = trueRate >= r.Low && trueRate <= r.High;
            }
            rows[i] = new TruthRow(bx, by, reported, ev.Rolls, trueRate, inRange) { ReportedFitness = ev.Fitness, TrueFitness = truth.Fitness };
        });

        // Elites only for the summary; the original is shown but not counted as an elite.
        var elites = rows.Where(r => r.Bx >= 0).ToArray();
        double meanGap = elites.Length > 0 ? elites.Average(r => Math.Abs(r.ReportedRate - r.TrueRate)) * 100 : 0;
        double maxGap = elites.Length > 0 ? elites.Max(r => Math.Abs(r.ReportedRate - r.TrueRate)) * 100 : 0;
        int over = elites.Count(r => r.ReportedRate - r.TrueRate > 0.02);
        int audited = elites.Count(r => r.InRange is not null);
        int inRangeCount = elites.Count(r => r.InRange == true);
        double meanFit = elites.Length > 0 ? elites.Average(r => r.ReportedFitness - r.TrueFitness) : 0;
        double maxFit = elites.Length > 0 ? elites.Max(r => r.ReportedFitness - r.TrueFitness) : 0;
        return new TruthReport(rows, meanGap, maxGap, over, inRangeCount, audited) { MeanFitnessOverclaim = meanFit, MaxFitnessOverclaim = maxFit };
    }

    public static void Print(TruthReport t)
    {
        foreach (var r in t.Rows)
        {
            string who = r.Bx < 0 ? "original" : $"cell({r.Bx},{r.By})";
            string range = r.InRange switch { true => " in range", false => " OUT OF RANGE", null => "" };
            Console.WriteLine($"  {who,-12} reported={r.ReportedRate * 100,5:F1}% (n={r.ReportedRolls}) true={r.TrueRate * 100,5:F1}% gap={(r.ReportedRate - r.TrueRate) * 100,6:+0.0;-0.0}pts{range} fitness {r.ReportedFitness,6:F1} vs {r.TrueFitness,6:F1}");
        }
        int n = t.Rows.Count(r => r.Bx >= 0);
        Console.WriteLine($"FITNESS mean_overclaim={t.MeanFitnessOverclaim:+0.00;-0.00} max_overclaim={t.MaxFitnessOverclaim:+0.00;-0.00}");
        Console.WriteLine($"TRUTH elites={n} mean_abs_gap={t.MeanAbsGapPts:F1}pts max_gap={t.MaxGapPts:F1}pts overclaims={t.Overclaims}/{n} in_range={t.InRange}/{t.Audited}");
    }
}
