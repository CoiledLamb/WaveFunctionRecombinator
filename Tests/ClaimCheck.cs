using System.Diagnostics;
using WfrQud.Core;
using WfrQud.Profiles;

namespace WfrQud.Tests;

/// <summary>
/// Scratch harness that measures the numeric claims in the 2026-11-30 suggestion batch.
/// Not meant for main.
/// </summary>
public static class ClaimCheck
{
    static double Pct(double a, double b) => b > 0 ? 100.0 * a / b : 0;

    public static void Search(WfrCompileResult res, double runSec, int truthRolls, bool doDdmin, bool doCrnVar, long gcPauseMs, long allocBytes)
    {
        var recs = ClaimProbe.Records;
        var screen = recs.Where(r => r.Phase == "screen").ToList();
        var confirm = recs.Where(r => r.Phase == "confirm").ToList();
        long screenRolls = screen.Sum(r => (long)r.Eval.Rolls);
        long confirmRolls = confirm.Sum(r => (long)r.Eval.Rolls);
        long auditRolls = res.TotalCollapses - screenRolls - confirmRolls;

        Console.WriteLine($"RUN whole={runSec:F1}s search={res.Elapsed.TotalSeconds:F1}s candidates={res.TotalEvaluated} collapses={res.TotalCollapses:N0} (screen {screenRolls:N0} / confirm {confirmRolls:N0} / audit {auditRolls:N0}) elites={res.FilledCells}");
        Console.WriteLine($"GC pause={gcPauseMs}ms ({Pct(gcPauseMs / 1000.0, runSec):F1}% of whole run) allocated={allocBytes / 1e9:F2}GB");

        // ---- fitness desert ----
        int n = screen.Count;
        int noModel = screen.Count(r => r.Eval.Rolls == 0);
        var modeled = screen.Where(r => r.Eval.Rolls > 0).ToList();
        int zeroPass = modeled.Count(r => r.Eval.Passes == 0);
        int breach = modeled.Count(r => r.Eval.Passes > 0 && r.Eval.FirstBreach >= 0);
        int valid = modeled.Count(r => r.Eval.Valid);
        Console.WriteLine($"DESERT screened={n} no_model/bloat={noModel} ({Pct(noModel, n):F1}%) zero_pass={zeroPass} ({Pct(zeroPass, n):F1}% of all, {Pct(zeroPass, modeled.Count):F1}% of modeled) breach={breach} ({Pct(breach, n):F1}%) valid={valid} ({Pct(valid, n):F1}%)");
        // late-search share (second half of batches) since early batches mutate from the original only
        int maxB = screen.Count > 0 ? screen.Max(r => r.Batch) : 0;
        var late = modeled.Where(r => r.Batch > maxB / 2).ToList();
        if (late.Count > 0)
            Console.WriteLine($"DESERT late_half zero_pass={Pct(late.Count(r => r.Eval.Passes == 0), late.Count):F1}% of modeled");
        var zp = modeled.Where(r => r.Eval.Passes == 0).Select(r => r.Eval.FailFracSum / Math.Max(1, r.Eval.Rolls)).OrderBy(x => x).ToList();
        if (zp.Count > 0)
        {
            double mean = zp.Average(), sd = Math.Sqrt(zp.Average(x => (x - mean) * (x - mean)));
            string Q(double q) => (zp[(int)Math.Min(zp.Count - 1, q * zp.Count)] * 100).ToString("F0");
            Console.WriteLine($"DESERT zero_pass mean_collapsed_before_contradiction={mean * 100:F1}% sd={sd * 100:F1} p10={Q(0.1)}% p50={Q(0.5)}% p90={Q(0.9)}%");
        }
        // pass-rate histogram of modeled screening candidates
        var hist = new int[11];
        foreach (var r in modeled) hist[(int)Math.Round(10.0 * r.Eval.Passes / r.Eval.Rolls)]++;
        Console.WriteLine("DESERT pass_hist(0..10 of 10) " + string.Join(" ", hist));

        // ---- early abort simulation on screening ----
        long screenTicks = screen.Sum(r => r.Eval.RollTicks?.Sum() ?? 0) + screen.Sum(r => r.Eval.CompileTicks);
        foreach (int k in new[] { 2, 3, 4, 5 })
        {
            long savedRolls = 0, savedTicks = 0; int lost = 0, lostConf = 0, lostTook = 0;
            foreach (var r in modeled)
            {
                var e = r.Eval;
                if (e.Rolls <= k) continue;
                ulong firstK = e.PassMask & ((1UL << k) - 1);
                if (firstK != 0) continue;
                savedRolls += e.Rolls - k;
                for (int i = k; i < e.Rolls; i++) savedTicks += e.RollTicks![i];
                if (e.Valid) { lost++; if (r.Confirmed) lostConf++; if (r.TookSlot) lostTook++; }
            }
            Console.WriteLine($"ABORT0 k={k} screen_rolls_saved={Pct(savedRolls, screenRolls):F1}% screen_time_saved={Pct(savedTicks, screenTicks):F1}% all_collapses_saved={Pct(savedRolls, res.TotalCollapses):F1}% lost_valid={lost} lost_confirmed={lostConf} lost_slot_winners={lostTook}");
        }
        {
            long savedRolls = 0, savedTicks = 0;
            foreach (var r in modeled)
            {
                var e = r.Eval;
                if (e.FirstBreach < 0) continue;
                savedRolls += e.Rolls - (e.FirstBreach + 1);
                for (int i = e.FirstBreach + 1; i < e.Rolls; i++) savedTicks += e.RollTicks![i];
            }
            Console.WriteLine($"ABORTBREACH screen_rolls_saved={Pct(savedRolls, screenRolls):F1}% screen_time_saved={Pct(savedTicks, screenTicks):F1}% (lossless)");
        }
        // confirm-phase abort: stop a confirm after k rolls with 0 passes
        foreach (int k in new[] { 4, 8 })
        {
            long saved = 0; int lostTook = 0;
            foreach (var r in confirm)
            {
                var e = r.Eval;
                if (e.Rolls <= k || (e.PassMask & ((1UL << k) - 1)) != 0) continue;
                saved += e.Rolls - k;
                if (r.TookSlot) lostTook++;
            }
            Console.WriteLine($"ABORTCONFIRM k={k}/20 confirm_rolls_saved={Pct(saved, confirmRolls):F1}% all_collapses_saved={Pct(saved, res.TotalCollapses):F1}% lost_slot_winners={lostTook}");
        }

        // ---- per-roll cost breakdown (screening) ----
        long solveT = screen.Sum(r => r.Eval.SolveTicks), anaT = screen.Sum(r => r.Eval.AnalyzeTicks), compT = screen.Sum(r => r.Eval.CompileTicks);
        long solveA = screen.Sum(r => r.Eval.SolveAlloc), anaA = screen.Sum(r => r.Eval.AnalyzeAlloc), compA = screen.Sum(r => r.Eval.CompileAlloc);
        long passes = screen.Sum(r => (long)r.Eval.Passes);
        double tot = solveT + anaT + compT;
        Console.WriteLine($"COST screen time share: compile={Pct(compT, tot):F1}% solve={Pct(solveT, tot):F1}% analyze={Pct(anaT, tot):F1}% | alloc: compile={compA / Math.Max(1, n) / 1024.0:F0}KB/cand solve={solveA / Math.Max(1, screenRolls) / 1024.0:F1}KB/roll analyze={anaA / Math.Max(1, passes) / 1024.0:F1}KB/pass | analyze total {anaA / 1e6:F0}MB vs compile {compA / 1e6:F0}MB");

        // ---- truth ----
        var t = TruthCheck.Run(res, truthRolls);
        PrintTruthSummary("TRUTH", t);

        if (doDdmin) DeltaDebug(res, truthRolls);
        if (doCrnVar) CrnVariance(res);
    }

    static void PrintTruthSummary(string tag, TruthReport t)
    {
        var el = t.Rows.Where(r => r.Bx >= 0).ToArray();
        double meanTrueFit = el.Length > 0 ? el.Average(r => r.TrueFitness) : 0;
        double bestTrueFit = el.Length > 0 ? el.Max(r => r.TrueFitness) : 0;
        double meanTrueRate = el.Length > 0 ? el.Average(r => r.TrueRate) * 100 : 0;
        Console.WriteLine($"{tag} elites={el.Length} mean_true_pass={meanTrueRate:F1}% mean_true_fitness={meanTrueFit:F2} best_true_fitness={bestTrueFit:F2} mean_gap={t.MeanAbsGapPts:F1}pts overclaims={t.Overclaims} in_range={t.InRange}/{t.Audited}");
    }

    /// <summary>
    /// One greedy pass per final elite: revert each edited pixel alone (random order) and keep the revert
    /// if, on the same 20 fixed-seed rolls, passes and fitness don't drop and the elite stays in its cell.
    /// </summary>
    public static void DeltaDebug(WfrCompileResult res, int truthRolls)
    {
        DeltaDebugVariant(res, truthRolls, tolerant: false);
        DeltaDebugVariant(res, truthRolls, tolerant: true);
    }

    /// strict: same 20 fixed-seed rolls, passes and fitness must not drop vs the current best, cell kept.
    /// tolerant: vs the untouched elite, allow 1 fewer pass of 20 and 1.0 less fitness, cell kept.
    static void DeltaDebugVariant(WfrCompileResult res, int truthRolls, bool tolerant)
    {
        var ctx = res.Context;
        var p = res.Profile;
        var elites = new List<WfrElite>();
        for (int y = 0; y < p.BinsY; y++) for (int x = 0; x < p.BinsX; x++) if (res.Archive[x, y] is { } e) elites.Add(e);
        var orig = ctx.Orig;
        const int R = 20;
        var rows = new (int Before, int After, long Collapses, double TruePassB, double TruePassA, double TrueFitB, double TrueFitA, int MovedB, int MovedA)[elites.Count];
        var sw = Stopwatch.StartNew();
        bool InCell(WfrEval e, WfrElite el) => e.Valid
            && WfrCompiler.ToBin(e.AxisX, p.MinX, p.MaxX, p.BinsX) == el.BinX
            && WfrCompiler.ToBin(e.AxisY, p.MinY, p.MaxY, p.BinsY) == el.BinY;
        Parallel.For(0, elites.Count, ei =>
        {
            var el = elites[ei];
            var px = (byte[])el.Pixels.Clone();
            var diffs = Enumerable.Range(0, px.Length).Where(i => px[i] != orig[i]).ToList();
            var rng = new FastRng(0xDD_0000UL + (ulong)ei);
            for (int i = diffs.Count - 1; i > 0; i--) { int j = rng.NextInt(i + 1); (diffs[i], diffs[j]) = (diffs[j], diffs[i]); }
            ulong seed = 0xDD_5EEDUL + (ulong)(el.BinX + el.BinY * p.BinsX);
            var e0 = WfrCompiler.Measure(ctx, px, R, seed);
            var baseE = e0;
            long col = e0.Rolls;
            int before = diffs.Count;
            foreach (int i in diffs)
            {
                byte keep = px[i];
                px[i] = orig[i];
                var e = WfrCompiler.Measure(ctx, px, R, seed);
                col += e.Rolls;
                bool ok = tolerant
                    ? e.Valid && e.Passes >= e0.Passes - 1 && e.Fitness >= e0.Fitness - 1.0 && InCell(e, el)
                    : e.Valid && e.Passes >= baseE.Passes && e.Fitness >= baseE.Fitness && InCell(e, el);
                if (ok) baseE = e; else px[i] = keep;
            }
            int after = Enumerable.Range(0, px.Length).Count(i => px[i] != orig[i]);
            ulong tseed = 0x7207_0000UL + (ulong)(el.BinX + el.BinY * p.BinsX);
            var tb = WfrCompiler.Measure(ctx, el.Pixels, truthRolls, tseed);
            var ta = WfrCompiler.Measure(ctx, px, truthRolls, tseed);
            rows[ei] = (before, after, col, tb.Rolls > 0 ? (double)tb.Passes / tb.Rolls : 0, ta.Rolls > 0 ? (double)ta.Passes / ta.Rolls : 0, tb.Fitness, ta.Fitness, InCell(tb, el) ? 0 : 1, InCell(ta, el) ? 0 : 1);
        });
        double ddSec = sw.Elapsed.TotalSeconds;
        int totB = rows.Sum(r => r.Before), totA = rows.Sum(r => r.After);
        long col = rows.Sum(r => r.Collapses);
        var perElite = rows.Where(r => r.Before > 0).Select(r => 100.0 * (r.Before - r.After) / r.Before).OrderBy(x => x).ToList();
        string med = perElite.Count > 0 ? perElite[perElite.Count / 2].ToString("F0") : "-";
        int worsePass = rows.Count(r => r.TruePassA < r.TruePassB - 0.03);
        int worseFit = rows.Count(r => r.TrueFitA < r.TrueFitB - 0.5);
        string tag = tolerant ? "DDMIN-TOL" : "DDMIN";
        Console.WriteLine($"{tag} elites={rows.Length} edits {totB} -> {totA} (stripped {Pct(totB - totA, totB):F1}% pooled, median per elite {med}%) cost={col:N0} collapses ({Pct(col, res.TotalCollapses):F0}% of the whole run's) {ddSec:F1}s");
        Console.WriteLine($"{tag} truth({truthRolls}) mean pass {rows.Average(r => r.TruePassB) * 100:F1}% -> {rows.Average(r => r.TruePassA) * 100:F1}% | mean fitness {rows.Average(r => r.TrueFitB):F2} -> {rows.Average(r => r.TrueFitA):F2} | worse by >3pts pass: {worsePass}, by >0.5 fitness: {worseFit} | out of cell on truth rolls: before {rows.Sum(r => r.MovedB)}, after {rows.Sum(r => r.MovedA)}");
    }

    /// <summary>
    /// Variance of the child-minus-parent comparison at screening size (10 rolls): shared seed per lane (CRN)
    /// vs independent seeds. Ratio > 1 means CRN sharpens comparisons.
    /// </summary>
    public static void CrnVariance(WfrCompileResult res)
    {
        var ctx = res.Context;
        var p = res.Profile;
        var parents = new List<byte[]>();
        for (int y = 0; y < p.BinsY; y++) for (int x = 0; x < p.BinsX; x++) if (res.Archive[x, y] is { } e) parents.Add(e.Pixels);
        parents.Add(ctx.Orig);
        var mrng = new FastRng(0xC4E_7E57UL);
        var pairs = new List<(byte[] Par, byte[] Child)>();
        for (int k = 0; k < 40; k++)
        {
            var par = parents[mrng.NextInt(parents.Count)];
            int ops = 1 + mrng.NextInt(4);
            var child = WfrCompiler.MutateGeneral(par, ctx.Orig, res.LockMask, ctx.Bw, ctx.Bh, ctx.Colors, ctx.Bg, p.FloorColor, p.KeepSolidBorder, ops, null, ref mrng);
            pairs.Add((par, child));
        }
        const int L = 12;
        var outRows = new (double VarPassCrn, double VarPassInd, double VarFitCrn, double VarFitInd, int FitN)[pairs.Count];
        Parallel.For(0, pairs.Count, k =>
        {
            var (par, child) = pairs[k];
            var dpC = new List<double>(); var dpI = new List<double>(); var dfC = new List<double>(); var dfI = new List<double>();
            for (int l = 0; l < L; l++)
            {
                ulong s = 0x5EED_0000UL + (ulong)(k * 1000 + l) * 0x9E3779B97F4A7C15UL;
                ulong s2 = s ^ 0xABCDEF1234567UL;
                var c = WfrCompiler.Measure(ctx, child, 10, s);
                var pc = WfrCompiler.Measure(ctx, par, 10, s);
                var pi = WfrCompiler.Measure(ctx, par, 10, s2);
                dpC.Add(c.Passes - pc.Passes); dpI.Add(c.Passes - pi.Passes);
                if (c.Valid && pc.Valid && pi.Valid) { dfC.Add(c.Fitness - pc.Fitness); dfI.Add(c.Fitness - pi.Fitness); }
            }
            static double Var(List<double> v) { if (v.Count < 2) return double.NaN; double m = v.Average(); return v.Sum(x => (x - m) * (x - m)) / (v.Count - 1); }
            outRows[k] = (Var(dpC), Var(dpI), Var(dfC), Var(dfI), dfC.Count);
        });
        var fr = outRows.Where(r => r.FitN >= 4 && !double.IsNaN(r.VarFitCrn)).ToList();
        double vpc = outRows.Where(r => !double.IsNaN(r.VarPassCrn)).Average(r => r.VarPassCrn), vpi = outRows.Where(r => !double.IsNaN(r.VarPassInd)).Average(r => r.VarPassInd);
        string fit = fr.Count > 0 ? $"fitness diff var crn={fr.Average(r => r.VarFitCrn):F3} indep={fr.Average(r => r.VarFitInd):F3} (indep/crn x{fr.Average(r => r.VarFitInd) / Math.Max(1e-9, fr.Average(r => r.VarFitCrn)):F2}, n={fr.Count} pairs)" : "fitness: too few valid pairs";
        Console.WriteLine($"CRNVAR pairs={pairs.Count} lanes={L} pass-count diff var crn={vpc:F3} indep={vpi:F3} (indep/crn x{vpi / Math.Max(1e-9, vpc):F2}) | {fit}");
    }

    /// <summary>
    /// Single-threaded cost breakdown of one rollout on the original bitmap: solve vs min-entropy scan vs
    /// analyze, plus bytes allocated per analyze. Run on the reference machine for timings.
    /// </summary>
    public static void Profile(WfrCompileResult res, int rolls)
    {
        var ctx = res.Context;
        var targets = new List<(string Name, byte[] Px)> { ("original", ctx.Orig) };
        var best = Enumerable.Range(0, res.Profile.BinsX).SelectMany(x => Enumerable.Range(0, res.Profile.BinsY).Select(y => res.Archive[x, y])).Where(e => e is not null).OrderByDescending(e => e!.Eval.Fitness).FirstOrDefault();
        if (best is not null) targets.Add(("best elite", best.Pixels));
        foreach (var (name, px) in targets)
        {
            foreach (var scale in new[] { 1, 4 })
            {
                int? gw = null, gh = null;
                if (scale > 1 && res.Profile.Mode != "canyon") { gw = res.Profile.GenWidth * 2; gh = res.Profile.GenHeight * 2; }
                else if (scale > 1) continue;
                var c = gw is null ? ctx : ctx with { Profile = ctx.Profile with { GenWidth = gw.Value, GenHeight = gh!.Value } };
                var ws = new OverlappingWorkspace();
                var rng = new FastRng(0x9F0F_0001UL);
                // warmup
                WfrCompiler.EvaluateCandidate(c, px, 20, ref rng, ws, false);
                long g0 = GC.CollectionCount(0);
                OverlappingWfcSolver.ProbeTiming = true;
                ws.ProbeSelTicks = 0; ws.ProbeSteps = 0; ws.ProbeScanned = 0;
                var sw = Stopwatch.StartNew();
                var e = WfrCompiler.EvaluateCandidate(c, px, rolls, ref rng, ws, false);
                sw.Stop();
                OverlappingWfcSolver.ProbeTiming = false;
                double tot = e.CompileTicks + e.SolveTicks + e.AnalyzeTicks;
                double f = 1000.0 / Stopwatch.Frequency;
                Console.WriteLine($"PROF {name} {(gw ?? res.Profile.GenWidth)}x{(gh ?? res.Profile.GenHeight)} rolls={e.Rolls} pass={e.Passes} wall={sw.Elapsed.TotalMilliseconds:F0}ms | solve {Pct(e.SolveTicks, tot):F1}% (entropy scan {Pct(ws.ProbeSelTicks, tot):F1}%, {ws.ProbeScanned / Math.Max(1.0, ws.ProbeSteps):F0} cells scanned/step) analyze {Pct(e.AnalyzeTicks, tot):F1}% compile {Pct(e.CompileTicks, tot):F1}% | per roll {e.SolveTicks * f / e.Rolls:F2}ms solve, {e.AnalyzeTicks * f / Math.Max(1, e.Passes):F3}ms analyze | analyze alloc {e.AnalyzeAlloc / Math.Max(1, e.Passes) / 1024.0:F1}KB/pass, solve alloc {e.SolveAlloc / Math.Max(1, e.Rolls) / 1024.0:F1}KB/roll | gen0 GCs {GC.CollectionCount(0) - g0}");
            }
        }
    }
}
