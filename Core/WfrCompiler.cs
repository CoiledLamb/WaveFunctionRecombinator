using System.Diagnostics;
using WfrQud.Export;
using WfrQud.Profiles;

namespace WfrQud.Core;

public sealed record WfrEval(
    bool Valid,
    double Fitness,
    double AxisX,
    double AxisY,
    int PatternCount,
    int PixelDiffs,
    double SuccessRate,
    Dictionary<string, double> Metrics,
    byte[][] SamplePixels,
    int SampleWidth,
    int SampleHeight,
    string[] SampleLabels
)
{
    /// <summary>Collapses attempted for this eval (0 when the sample never compiled to a model).</summary>
    public int Rolls { get; init; }
    /// <summary>Collapses that finished without a contradiction.</summary>
    public int Passes { get; init; }
    /// <summary>True once the numbers come from the post-search audit's fresh rolls.</summary>
    public bool Audited { get; init; }
    /// <summary>
    /// Per model pattern id: how often it was involved in a contradiction during this eval's failed
    /// rolls (<see cref="ContradictionLog.PatternHits"/>). Null when every roll passed or nothing was logged.
    /// </summary>
    public int[]? PatternHits { get; init; }
}

public sealed record WfrElite(
    int BinX,
    int BinY,
    byte[] Pixels,
    WfrEval Eval
)
{
    /// <summary>
    /// Cumulative mutation weights over the bitmap's cells (row-major), from where this bitmap's own
    /// rolls contradicted. Null means mutate uniformly (no contradictions seen, or bias is off).
    /// </summary>
    public double[]? HeatCdf { get; init; }
}

public sealed record WfrProgressCell(int Bx, int By, double Fitness);

public sealed record WfrProgressSnapshot(
    int Evaluated,
    int TotalIterations,
    int Filled,
    int BinsX,
    int BinsY,
    double CollapsesPerSec,
    double ElapsedSec,
    double BestFitness,
    int BestDiffs,
    int BestPatterns,
    int BestBx,
    int BestBy,
    int Bw,
    int Bh,
    byte[] OriginalBitmap,
    byte[]? BestBitmap,
    byte[]? OrigSamplePixels,
    byte[]? BestSamplePixels,
    int SampleW,
    int SampleH,
    WfrProgressCell[] Cells,
    string Phase
);

public sealed record WfrCompileResult(
    IndexedBitmap Original,
    bool[]? LockMask,
    ProfileTargetConfig Profile,
    WfrEval OriginalEval,
    WfrElite?[,] Archive,
    int FilledCells,
    int TotalEvaluated,
    TimeSpan Elapsed,
    CanyonMask[]? Canyons
)
{
    /// <summary>Everything needed to re-measure a bitmap the way the search measured it.</summary>
    public EvalContext Context { get; init; } = null!;
    /// <summary>Every WFC collapse the run attempted (screening, confirm and audit).</summary>
    public long TotalCollapses { get; init; }
    /// <summary>Children re-drawn because they went over the pattern cap.</summary>
    public int CapRedrawn { get; init; }
    /// <summary>Children still over the cap after every re-draw (evaluated as invalid).</summary>
    public int CapGaveUp { get; init; }
    /// <summary>Children made by crossover (issue #4).</summary>
    public int Crossed { get; init; }
}

/// <summary>Pass rate at one output size. <see cref="Clamped"/> means the size was shrunk to fit the solver.</summary>
public sealed record SizePoint(int Width, int Height, PassRange Pass, bool Clamped);

/// <summary>The fixed inputs of <c>EvaluateCandidate</c>, so it can be called outside <c>Run</c>.</summary>
public sealed record EvalContext(
    byte[] Orig,
    int OrigPatterns,
    int Bw,
    int Bh,
    int Colors,
    byte Bg,
    Dictionary<int, double> TargetMotifs,
    double[] TargetHist,
    ProfileTargetConfig Profile,
    CanyonMask[]? Canyons,
    ColorRoles Roles)
{
    /// <summary>True when the bitmap is read with wall-rim semantics (a floor color is known).</summary>
    public bool WallRim => Roles.WallRim;
}

/// <summary>
/// General-purpose WFR (Wave Function Recombination) Bitmap Compiler.
/// Supports 2..16 colors, artist pixel lock-masks (--lock-mask), periodic input/output,
/// side-view ground pinning (--ground), symmetry 1|2|4|8, and pluggable ScoringProfiles.
/// </summary>
public static class WfrCompiler
{
    /// <summary>
    /// Chance that a mutation op aims at a contradiction hotspot instead of a uniform cell (issue #6).
    /// Off by default: A/B runs (4 seeds each on dungeon, clusters, network, repair and a noisy archipelago)
    /// showed no gain at 0.5. Kept as --heat-bias for experiments.
    /// </summary>
    public const double DefaultHeatBias = 0.0;
    /// <summary>Times a child over the pattern cap is re-drawn from its parent before it is given up on.</summary>
    public const int DefaultCapRedraws = 4;
    /// <summary>
    /// Screening stops a candidate after this many rolls if none passed (0 = never). Measured on the
    /// shipped profiles: about 16% fewer collapses on repair, about none elsewhere, same elites.
    /// </summary>
    public const int DefaultZeroPassAbort = 4;
    /// <summary>Share of children made by crossing two parents' edits instead of mutating one (issue #4).</summary>
    public const double DefaultCrossoverRate = 0.15;
    /// <summary>Master seed of the search (the golden selftest numbers come from this one).</summary>
    public const ulong DefaultSeed = 20261128UL;

    public static WfrCompileResult Run(
        IndexedBitmap inputBitmap,
        ProfileTargetConfig profile,
        CanyonMask[]? canyons = null,
        int iterations = 1000,
        int rolloutsPerCandidate = 10,
        int? maxDiffs = null,
        bool[]? lockMask = null,
        bool quiet = false,
        Action<WfrProgressSnapshot>? onProgress = null,
        int confirmRollouts = 20,
        int auditRollouts = 100,
        CancellationToken cancellationToken = default,
        double heatBias = DefaultHeatBias,
        ulong seed = DefaultSeed,
        int capRedraws = DefaultCapRedraws,
        int zeroPassAbort = DefaultZeroPassAbort,
        double crossoverRate = DefaultCrossoverRate,
        IReadOnlyList<byte[]>? extraParents = null)
    {
        // Cancellation is checked between batches and by every parallel loop, so a stopped run
        // frees the cores within one batch instead of finishing the whole search.
        var po = new ParallelOptions { CancellationToken = cancellationToken };
        cancellationToken.ThrowIfCancellationRequested();
        if (profile.BgColor >= 0)
        {
            if (profile.BgColor >= inputBitmap.Palette.Length)
                throw new ArgumentException($"The background color {profile.BgColor} is not one of the {inputBitmap.Palette.Length} colors (0..{inputBitmap.Palette.Length - 1}).");
            inputBitmap = inputBitmap with { BackgroundColorIndex = (byte)profile.BgColor };
        }

        // Only auto-crop if no explicit lock mask was provided (so mask coordinates stay 1:1 aligned!)
        // Extra parents are in the input's coordinates, like a lock mask, so neither allows a crop.
        bool hasExtra = extraParents is { Count: > 0 };
        if (hasExtra && extraParents!.Any(p => p.Length != inputBitmap.Width * inputBitmap.Height))
            throw new ArgumentException($"Every extra parent must be {inputBitmap.Width}x{inputBitmap.Height}, the input's size.");
        var subject = (profile.AutoCropBorder && lockMask is null && !hasExtra)
            ? PngDecoder.AutoCropBorder(inputBitmap, margin: 1)
            : inputBitmap;

        if (!quiet && (subject.Width != inputBitmap.Width || subject.Height != inputBitmap.Height))
            Console.WriteLine($"  [Auto-Crop] Trimmed border padding: {inputBitmap.Width}x{inputBitmap.Height} -> {subject.Width}x{subject.Height}");

        int bw = subject.Width;
        int bh = subject.Height;
        int kColors = subject.Palette.Length;
        byte bg = subject.BackgroundColorIndex;
        byte[] orig = subject.Pixels;

        if (lockMask is not null && lockMask.Length != bw * bh)
            throw new ArgumentException($"Lock mask size ({lockMask.Length}) must match bitmap size ({bw}x{bh} = {bw * bh}).");

        int lockedCount = lockMask?.Count(b => b) ?? 0;
        var targetMotifs = UniversalMetrics.Extract2x2Motifs(orig, bw, bh, periodic: profile.PeriodicInput, symmetry: profile.Symmetry);
        var targetHist = UniversalMetrics.ExtractColorHistogram(orig, kColors);

        bool isCanyon = profile.Mode == "canyon" && canyons is { Length: > 0 };
        // Floor and wall come from explicit settings or the picture's shape, never from palette order.
        var roles = ColorRoles.Resolve(profile, orig, bw, bh, kColors, bg);
        if (profile.WallRim || profile.FloorColor >= 0 || profile.Mode == "canyon")
            profile = profile with { FloorColor = roles.Floor, WallColor = roles.Wall };
        var origModel = OverlappingModel3x3.Compile(orig, bw, bh, kColors, bg, periodicInput: profile.PeriodicInput, symmetry: profile.Symmetry, requireSolidBg: isCanyon, patternSize: profile.PatternSize);
        int origPatterns = origModel?.PatternCount ?? 300;

        var ctx = new EvalContext(orig, origPatterns, bw, bh, kColors, bg, targetMotifs, targetHist, profile, canyons, roles);
        long totalCollapses = 0;

        var baseWs = new OverlappingWorkspace();
        var baseRng = new FastRng(0x5017E_0001UL);
        bool useHeat = heatBias > 0;
        if (useHeat) baseWs.Contradictions = new ContradictionLog();
        var origEval = EvaluateCandidate(ctx, orig, rolloutsPerCandidate, ref baseRng, baseWs, captureMedianSample: true);
        var heatWs = useHeat ? new DeadPatternWorkspace() : null;
        double[]? HeatFor(byte[] pixels, params int[]?[] hits)
            => useHeat ? BuildHeatCdf(ctx, pixels, lockMask, heatWs!, hits) : null;

        if (!quiet)
        {
            Console.WriteLine($"  [Baseline] {subject.Name} ({bw}x{bh}, {kColors} colors, sym={profile.Symmetry}, n={profile.PatternSize}, perIn={profile.PeriodicInput}, perOut={profile.PeriodicOutput}, border={profile.Border}, locked={lockedCount}px)");
            Console.WriteLine($"    patterns={origEval.PatternCount} | pass={origEval.SuccessRate * 100:F1}% | {profile.AxisXKey}={origEval.AxisX:F2} | {profile.AxisYKey}={origEval.AxisY:F2} | fitness={origEval.Fitness:F1}");
        }

        int bxCount = profile.BinsX, byCount = profile.BinsY;
        var archive = new WfrElite?[bxCount, byCount];
        var filled = new List<WfrElite>();

        // The original seeds the grid. With confirm on, it is held to the same rule as every
        // candidate: its slot is decided, and its score stored, from fresh confirm rolls.
        var seedEval = origEval;
        if (confirmRollouts > 0 && origEval.Valid)
        {
            var cRng = new FastRng(0x5017E_0001UL ^ 0x9E3779B97F4A7C15UL);
            seedEval = EvaluateCandidate(ctx, orig, confirmRollouts, ref cRng, baseWs, captureMedianSample: false);
            totalCollapses += seedEval.Rolls;
        }

        // Where the original's own rolls contradict: mutations of the original aim there first.
        double[]? origHeat = HeatFor(orig, origEval.PatternHits, ReferenceEquals(seedEval, origEval) ? null : seedEval.PatternHits);

        if (seedEval.Valid)
        {
            int bx = ToBin(seedEval.AxisX, profile.MinX, profile.MaxX, bxCount);
            int by = ToBin(seedEval.AxisY, profile.MinY, profile.MaxY, byCount);
            var el = new WfrElite(bx, by, (byte[])orig.Clone(), seedEval) { HeatCdf = origHeat };
            archive[bx, by] = el;
            filled.Add(el);
        }

        int capLimit = MaxPatternsAllowed(origPatterns);
        var capWs = new DeadPatternWorkspace();
        int capRedrawn = 0, capGaveUp = 0, crossed = 0;
        byte[][]? extra = hasExtra ? extraParents!.Select(p => (byte[])p.Clone()).ToArray() : null;
        int extraCount = extra?.Length ?? 0;
        if (extra is not null && lockMask is not null)
            foreach (var px in extra)
                for (int k = 0; k < px.Length; k++)
                    if (lockMask[k]) px[k] = orig[k];

        var sw = Stopwatch.StartNew();
        var masterRng = new FastRng(seed);
        int evaluated = 0;
        int remaining = iterations;
        int batchIdx = 0;
        byte[]? lastPreviewBmp = null;
        byte[]? lastPreviewSample = null;
        int liveSampleW = isCanyon ? canyons![0].Width : profile.GenWidth;
        int liveSampleH = isCanyon ? canyons![0].Height : profile.GenHeight;
        byte[]? origSample0 = origEval.SamplePixels.Length > 0 ? origEval.SamplePixels[0] : null;

        void EmitProgress(string phase)
        {
            if (onProgress is null) return;
            WfrElite? best = null;
            var cells = new WfrProgressCell[filled.Count];
            for (int k = 0; k < filled.Count; k++)
            {
                var el = filled[k];
                cells[k] = new WfrProgressCell(el.BinX, el.BinY, Math.Round(el.Eval.Fitness, 2));
                if (best is null || el.Eval.Fitness > best.Eval.Fitness) best = el;
            }

            // Roll 1 live sample whenever a new best bitmap appears (~1.5 ms total per batch!)
            if (best is not null && !ReferenceEquals(best.Pixels, lastPreviewBmp))
            {
                var pModel = OverlappingModel3x3.Compile(best.Pixels, bw, bh, kColors, bg, periodicInput: profile.PeriodicInput, symmetry: profile.Symmetry, requireSolidBg: isCanyon, patternSize: profile.PatternSize);
                if (pModel is not null)
                {
                    var pRng = new FastRng(0xB17E_0001UL + (ulong)evaluated * 997UL);
                    for (int a = 0; a < 4; a++)
                    {
                        bool ok = isCanyon
                            ? OverlappingWfcSolver.SolveInCanyon(pModel, canyons![0], ref pRng, baseWs, out var s, copyOutput: true)
                            : OverlappingWfcSolver.SolveOpen(pModel, liveSampleW, liveSampleH, ref pRng, baseWs, out s, periodic: profile.PeriodicOutput, copyOutput: true, border: profile.Border);
                        if (ok) { lastPreviewSample = s; lastPreviewBmp = best.Pixels; break; }
                    }
                }
            }

            double elapsedSec = sw.Elapsed.TotalSeconds;
            double cpsNow = evaluated > 0 ? (evaluated * rolloutsPerCandidate) / Math.Max(0.001, elapsedSec) : 0;
            onProgress(new WfrProgressSnapshot(
                Evaluated: evaluated,
                TotalIterations: iterations,
                Filled: filled.Count,
                BinsX: bxCount,
                BinsY: byCount,
                CollapsesPerSec: Math.Round(cpsNow, 0),
                ElapsedSec: Math.Round(elapsedSec, 2),
                BestFitness: best is not null ? Math.Round(best.Eval.Fitness, 2) : 0,
                BestDiffs: best?.Eval.PixelDiffs ?? 0,
                BestPatterns: best?.Eval.PatternCount ?? origEval.PatternCount,
                BestBx: best?.BinX ?? -1,
                BestBy: best?.BinY ?? -1,
                Bw: bw,
                Bh: bh,
                OriginalBitmap: orig,
                BestBitmap: best?.Pixels,
                OrigSamplePixels: phase == "baseline" ? origSample0 : null,
                BestSamplePixels: lastPreviewSample,
                SampleW: liveSampleW,
                SampleH: liveSampleH,
                Cells: cells,
                Phase: phase
            ));
        }

        EmitProgress("baseline");

        int streamBatch = Environment.ProcessorCount >= 16 ? 96 : 48;
        while (remaining > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int targetBatch = onProgress is not null ? streamBatch : (batchIdx == 0 ? 192 : 128);
            int count = Math.Min(remaining, targetBatch);
            var candidates = new byte[count][];
            var seeds = new ulong[count];

            for (int i = 0; i < count; i++)
            {
                seeds[i] = masterRng.NextU64();
                var mrng = new FastRng(masterRng.NextU64());
                // Crossover (issue #4): splice the edits of two parents. The pool is the archive plus any
                // extra parents (e.g. the user's own hand-edited map of the same input).
                int poolCount = filled.Count + extraCount;
                if (crossoverRate > 0 && batchIdx > 0 && poolCount >= 2 && mrng.NextDouble() < crossoverRate)
                {
                    int ia = mrng.NextInt(poolCount);
                    int ib = mrng.NextInt(poolCount - 1);
                    if (ib >= ia) ib++;
                    byte[] pa = ia < filled.Count ? filled[ia].Pixels : extra![ia - filled.Count];
                    byte[] pb = ib < filled.Count ? filled[ib].Pixels : extra![ib - filled.Count];
                    var child = Crossover(pa, pb, orig, lockMask, bw, bh, maxDiffs, ref mrng);
                    bool fits = capRedraws <= 0
                        || StaticDeadPatterns.Summarize(child, bw, bh, 0, 0, bw, bh, profile.Symmetry, profile.PeriodicInput, capWs, profile.PatternSize).PatternCount <= capLimit;
                    if (fits && !child.AsSpan().SequenceEqual(pa) && !child.AsSpan().SequenceEqual(pb))
                    {
                        candidates[i] = child;
                        crossed++;
                        continue;
                    }
                    // A child equal to a parent teaches nothing, and one over the cap is wasted: mutate instead.
                }
                byte[] parentPx;
                double[]? parentHeat;
                int maxOps;
                if (batchIdx == 0 || filled.Count == 0 || mrng.NextDouble() < 0.12)
                {
                    parentPx = orig; parentHeat = origHeat; maxOps = batchIdx == 0 ? 8 : 4;
                }
                else
                {
                    var parent = filled[mrng.NextInt(filled.Count)];
                    parentPx = parent.Pixels; parentHeat = parent.HeatCdf; maxOps = 4;
                }
                // A child with more patterns than the cap is thrown away unrolled, which wastes its slot.
                // Re-draw it from the same parent a few times first (only when the cap is actually hit,
                // so runs that never reach it draw exactly the same children as before).
                for (int attempt = 0; ; attempt++)
                {
                    int ops = 1 + mrng.NextInt(maxOps);
                    candidates[i] = MutateGeneral(parentPx, orig, lockMask, bw, bh, kColors, bg, profile.FloorColor, profile.WallColor, profile.KeepSolidBorder, ops, maxDiffs, ref mrng, parentHeat, heatBias);
                    if (capRedraws <= 0) break;
                    int pc = StaticDeadPatterns.Summarize(candidates[i], bw, bh, 0, 0, bw, bh, profile.Symmetry, profile.PeriodicInput, capWs, profile.PatternSize).PatternCount;
                    if (pc <= capLimit) break;
                    if (attempt >= capRedraws) { capGaveUp++; break; }
                    capRedrawn++;
                }
            }

            var evals = new WfrEval[count];
            Parallel.For(
                0,
                count,
                po,
                () => new OverlappingWorkspace { Contradictions = useHeat ? new ContradictionLog() : null },
                (i, _, ws) =>
                {
                    var rng = new FastRng(seeds[i]);
                    evals[i] = EvaluateCandidate(ctx, candidates[i], rolloutsPerCandidate, ref rng, ws, captureMedianSample: false, zeroPassAbortAfter: zeroPassAbort);
                    return ws;
                },
                _ => { }
            );

            for (int i = 0; i < count; i++) totalCollapses += evals[i].Rolls;

            if (confirmRollouts <= 0)
            {
                // Single-pass promotion: the screening score decides and is stored.
                for (int i = 0; i < count; i++)
                {
                    evaluated++;
                    var ev = evals[i];
                    if (!ev.Valid) continue;

                    int bx = ToBin(ev.AxisX, profile.MinX, profile.MaxX, bxCount);
                    int by = ToBin(ev.AxisY, profile.MinY, profile.MaxY, byCount);
                    var existing = archive[bx, by];
                    if (existing is null || ev.Fitness > existing.Eval.Fitness)
                        archive[bx, by] = new WfrElite(bx, by, candidates[i], ev) { HeatCdf = HeatFor(candidates[i], ev.PatternHits) };
                }
            }
            else
            {
                // 1. Which candidates would take their screening cell? Walk the batch in order the way
                //    single-pass promotion would, so a later candidate has to beat an earlier one.
                var shadow = new double?[bxCount, byCount];
                for (int y = 0; y < byCount; y++)
                    for (int x = 0; x < bxCount; x++)
                        shadow[x, y] = archive[x, y]?.Eval.Fitness;

                var toConfirm = new List<int>();
                for (int i = 0; i < count; i++)
                {
                    evaluated++;
                    var ev = evals[i];
                    if (!ev.Valid) continue;
                    int bx = ToBin(ev.AxisX, profile.MinX, profile.MaxX, bxCount);
                    int by = ToBin(ev.AxisY, profile.MinY, profile.MaxY, byCount);
                    if (shadow[bx, by] is null || ev.Fitness > shadow[bx, by])
                    {
                        shadow[bx, by] = ev.Fitness;
                        toConfirm.Add(i);
                    }
                }

                // 2. Re-roll each on fresh seeds. Only these rolls decide, and only these get stored:
                //    the screening rolls were picked for being high, so they would bias the score upward.
                var confirms = new WfrEval[toConfirm.Count];
                Parallel.For(
                    0,
                    toConfirm.Count,
                    po,
                    () => new OverlappingWorkspace { Contradictions = useHeat ? new ContradictionLog() : null },
                    (k, _, ws) =>
                    {
                        int i = toConfirm[k];
                        var rng = new FastRng(seeds[i] ^ 0x9E3779B97F4A7C15UL);
                        confirms[k] = EvaluateCandidate(ctx, candidates[i], confirmRollouts, ref rng, ws, captureMedianSample: false);
                        return ws;
                    },
                    _ => { }
                );

                // 3. Apply in batch order, binned by the confirm axes.
                for (int k = 0; k < toConfirm.Count; k++)
                {
                    var cev = confirms[k];
                    totalCollapses += cev.Rolls;
                    if (!cev.Valid) continue;
                    int bx = ToBin(cev.AxisX, profile.MinX, profile.MaxX, bxCount);
                    int by = ToBin(cev.AxisY, profile.MinY, profile.MaxY, byCount);
                    var existing = archive[bx, by];
                    if (existing is null || cev.Fitness > existing.Eval.Fitness)
                    {
                        int i = toConfirm[k];
                        archive[bx, by] = new WfrElite(bx, by, candidates[i], cev) { HeatCdf = HeatFor(candidates[i], evals[i].PatternHits, cev.PatternHits) };
                    }
                }
            }

            filled.Clear();
            for (int y = 0; y < byCount; y++)
                for (int x = 0; x < bxCount; x++)
                    if (archive[x, y] is { } el) filled.Add(el);

            remaining -= count;
            batchIdx++;
            EmitProgress(remaining > 0 ? "evolving" : "previews");
            if (!quiet)
            {
                double bestFit = filled.Count > 0 ? filled.Max(e => e.Eval.Fitness) : 0;
                double cpsNow = (evaluated * rolloutsPerCandidate) / Math.Max(0.001, sw.Elapsed.TotalSeconds);
                Console.WriteLine($"  [Batch {batchIdx}] eval={evaluated}/{iterations} | filled={filled.Count}/{bxCount * byCount} | bestFit={bestFit:F1} | {cpsNow:F0} collapses/s | {sw.Elapsed.TotalSeconds:F1}s");
            }
        }

        sw.Stop();

        // Populate representative (median-of-5) visual preview collapses for every filled archive cell
        var previewCanyons = isCanyon
            ? (canyons!.Length >= 2 ? [canyons[canyons.Length - 2], canyons[^1]] : canyons)
            : null;

        Parallel.For(
            0,
            filled.Count,
            po,
            () => new OverlappingWorkspace(),
            (idx, _, ws) =>
            {
                var el = filled[idx];
                var rng = new FastRng(0xA11_0001UL + (ulong)idx * 7919UL);
                var model = OverlappingModel3x3.Compile(el.Pixels, bw, bh, kColors, bg, periodicInput: profile.PeriodicInput, symmetry: profile.Symmetry, requireSolidBg: isCanyon, patternSize: profile.PatternSize);
                if (model is null) return ws;

                var samples = new List<byte[]>(2);
                var labels = new List<string>(2);
                int swW = isCanyon ? previewCanyons![0].Width : profile.GenWidth;
                int swH = isCanyon ? previewCanyons![0].Height : profile.GenHeight;

                if (isCanyon)
                {
                    foreach (var mask in previewCanyons!)
                    {
                        for (int a = 0; a < 15; a++)
                        {
                            if (OverlappingWfcSolver.SolveInCanyon(model, mask, ref rng, ws, out byte[] sym, copyOutput: true))
                            {
                                var st = UniversalMetrics.AnalyzeCanyon(sym, mask, profile.MinClusterSize, profile.MaxClusterSize, ws.EvalWs, roles.Floor);
                                samples.Add(sym);
                                labels.Add($"{mask.Name} | playable {st.PlayableCoveragePct:F0}% (raw {st.FgCoveragePct:F0}%) | {st.ClustersInRange:F0} rooms | conn {st.ConnectivityPct:F0}%");
                                break;
                            }
                        }
                    }
                }
                else
                {
                    // Roll 5 candidates and pick the median + runner-up so previews honestly represent the distribution
                    var rolls = new List<(double Score, byte[] Pixels, string Label)>();
                    for (int a = 0; a < 12 && rolls.Count < 5; a++)
                    {
                        if (OverlappingWfcSolver.SolveOpen(model, swW, swH, ref rng, ws, out byte[] sym, periodic: profile.PeriodicOutput, copyOutput: true, border: profile.Border))
                        {
                            var st = profile.FloorColor >= 0 && profile.FloorColor < kColors
                                ? UniversalMetrics.AnalyzeDungeonOpen(sym, swW, swH, kColors, bg, (byte)profile.FloorColor, targetMotifs, targetHist, profile.MinClusterSize, profile.MaxClusterSize, ws.EvalWs, profile.Symmetry)
                                : UniversalMetrics.AnalyzeOpen(sym, swW, swH, kColors, bg, targetMotifs, targetHist, profile.MinClusterSize, profile.MaxClusterSize, ws.EvalWs, profile.Symmetry);
                            double sVal = st.ConnectivityPct * 0.4 + st.ClustersInRange * 3.0 + st.MotifFidelity * 20.0;
                            string lbl = profile.FloorColor >= 0
                                ? $"Median Dungeon | floor {st.PlayableCoveragePct:F0}% | {st.ClustersInRange:F0} rooms | conn {st.ConnectivityPct:F0}%"
                                : $"Median Collapse | cov {st.FgCoveragePct:F0}% | motif {st.MotifFidelity:F2} | clusters {st.ClustersInRange:F0} | conn {st.ConnectivityPct:F0}%";
                            rolls.Add((sVal, sym, lbl));
                        }
                    }
                    if (rolls.Count > 0)
                    {
                        rolls.Sort((a, b) => a.Score.CompareTo(b.Score));
                        int mid = rolls.Count / 2;
                        samples.Add(rolls[mid].Pixels);
                        labels.Add(rolls[mid].Label);
                        if (rolls.Count >= 3)
                        {
                            int alt = Math.Min(rolls.Count - 1, mid + 1);
                            samples.Add(rolls[alt].Pixels);
                            labels.Add(rolls[alt].Label.Replace("Median", "Sample #2"));
                        }
                    }
                }

                archive[el.BinX, el.BinY] = el with
                {
                    Eval = el.Eval with { SamplePixels = samples.ToArray(), SampleLabels = labels.ToArray(), SampleWidth = swW, SampleHeight = swH }
                };
                return ws;
            },
            _ => { }
        );

        var result = new WfrCompileResult(subject, lockMask, profile, origEval, archive, filled.Count, evaluated, sw.Elapsed, previewCanyons)
        {
            Context = ctx,
            TotalCollapses = totalCollapses,
            CapRedrawn = capRedrawn,
            CapGaveUp = capGaveUp,
            Crossed = crossed,
        };

        if (auditRollouts > 0)
        {
            EmitProgress("auditing");
            result = Audit(result, auditRollouts, cancellationToken: cancellationToken);
        }
        return result;
    }

    /// <summary>
    /// Re-measures every elite, then the original, on <paramref name="rollouts"/> fresh collapses and
    /// reports those numbers instead of the search-time ones. Never changes which elite owns a slot,
    /// and keeps an elite even when it passes none of its audit rolls (it is reported as 0%).
    /// Elites go best search fitness first, so a caller streaming <paramref name="onAudited"/> shows
    /// the ones people look at first; the original comes last, as <c>onAudited(null)</c>.
    /// </summary>
    public static WfrCompileResult Audit(
        WfrCompileResult res,
        int rollouts,
        Action<WfrElite?>? onAudited = null,
        Func<byte[], ulong, WfrEval>? measure = null,
        CancellationToken cancellationToken = default)
    {
        var po = new ParallelOptions { CancellationToken = cancellationToken };
        measure ??= (pixels, seed) => Measure(res.Context, pixels, rollouts, seed);
        int binsX = res.Profile.BinsX, binsY = res.Profile.BinsY;
        var archive = (WfrElite?[,])res.Archive.Clone();

        var order = new List<WfrElite>();
        for (int y = 0; y < binsY; y++)
            for (int x = 0; x < binsX; x++)
                if (archive[x, y] is { } el) order.Add(el);
        order = order.OrderByDescending(e => e.Eval.Fitness).ThenBy(e => e.BinY).ThenBy(e => e.BinX).ToList();

        static WfrEval Audited(WfrEval fresh, WfrEval old) => fresh with
        {
            Audited = true,
            SamplePixels = old.SamplePixels,
            SampleWidth = old.SampleWidth,
            SampleHeight = old.SampleHeight,
            SampleLabels = old.SampleLabels,
        };

        long collapses = 0;
        int chunk = Math.Max(1, Environment.ProcessorCount);
        for (int start = 0; start < order.Count; start += chunk)
        {
            int n = Math.Min(chunk, order.Count - start);
            var fresh = new WfrEval[n];
            Parallel.For(0, n, po, k =>
            {
                var el = order[start + k];
                fresh[k] = measure(el.Pixels, 0xA0D1_7000UL + (ulong)(el.BinX + el.BinY * binsX));
            });
            for (int k = 0; k < n; k++)
            {
                var el = order[start + k];
                collapses += fresh[k].Rolls;
                var updated = el with { Eval = Audited(fresh[k], el.Eval) };
                archive[el.BinX, el.BinY] = updated;
                onAudited?.Invoke(updated);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        var origFresh = measure(res.Original.Pixels, 0xA0D1_6FFFUL);
        collapses += origFresh.Rolls;
        var origEval = Audited(origFresh, res.OriginalEval);
        var result = res with { OriginalEval = origEval, Archive = archive };
        result = result with { TotalCollapses = res.TotalCollapses + collapses };
        onAudited?.Invoke(null);
        return result;
    }

    /// <summary>
    /// Measures <paramref name="pixels"/> exactly as the search does, on its own workspace and seed.
    /// A size override applies to open profiles only (canyon profiles take their size from the masks).
    /// </summary>
    public static WfrEval Measure(EvalContext ctx, byte[] pixels, int rollouts, ulong seed, int? genW = null, int? genH = null)
    {
        var c = (genW is not null || genH is not null)
            ? ctx with { Profile = ctx.Profile with { GenWidth = genW ?? ctx.Profile.GenWidth, GenHeight = genH ?? ctx.Profile.GenHeight } }
            : ctx;
        var ws = new OverlappingWorkspace();
        var rng = new FastRng(seed);
        return EvaluateCandidate(c, pixels, rollouts, ref rng, ws, captureMedianSample: false);
    }

    /// <summary>
    /// Pass rate of <paramref name="pixels"/> at 1×, 2× and 4× the profile's output area (same aspect
    /// ratio), each from <paramref name="rollouts"/> collapses. Counts passes only, no metrics.
    /// Empty for canyon profiles (their size comes from the masks) and for samples with no model.
    /// </summary>
    public static SizePoint[] SizeCurve(byte[] pixels, int w, int h, int colors, byte bg, ProfileTargetConfig profile, int rollouts = 50, CancellationToken cancellationToken = default)
    {
        var po = new ParallelOptions { CancellationToken = cancellationToken };
        if (profile.Mode == "canyon") return [];
        var model = OverlappingModel3x3.Compile(pixels, w, h, colors, bg, periodicInput: profile.PeriodicInput, symmetry: profile.Symmetry, requireSolidBg: false, patternSize: profile.PatternSize);
        if (model is null) return [];

        // The solver's per-cell tables are single arrays of cells × patterns × 4 entries, so one
        // .NET array length is the ceiling on grid size. Nothing else caps it.
        long maxCells = Array.MaxLength / Math.Max(1L, model.PatternCount * 4L);

        int[] scales = [1, 2, 4];
        var points = new SizePoint[scales.Length];
        for (int si = 0; si < scales.Length; si++)
        {
            int s = scales[si];
            int gw = Math.Max(3, (int)Math.Round(profile.GenWidth * Math.Sqrt(s)));
            int gh = Math.Max(3, (int)Math.Round(profile.GenHeight * Math.Sqrt(s)));
            bool clamped = false;
            if ((long)gw * gh > maxCells)
            {
                double shrink = Math.Sqrt((double)maxCells / ((long)gw * gh));
                gw = Math.Max(3, (int)Math.Floor(gw * shrink));
                gh = Math.Max(3, (int)Math.Floor(gh * shrink));
                clamped = true;
            }

            ulong scaleSeed = 0x517E_0000UL + (ulong)s;
            int passes = 0;
            Parallel.For(
                0,
                rollouts,
                po,
                () => (Ws: new OverlappingWorkspace(), Passes: 0),
                (r, loop, st) =>
                {
                    // One stream per roll, derived from the scale's seed, so the answer does not
                    // depend on how rolls are spread over threads.
                    var rng = new FastRng(scaleSeed ^ ((ulong)(r + 1) * 0x9E3779B97F4A7C15UL));
                    if (OverlappingWfcSolver.SolveOpen(model, gw, gh, ref rng, st.Ws, out byte[] _, periodic: profile.PeriodicOutput, copyOutput: false, border: profile.Border))
                        st.Passes++;
                    return st;
                },
                st => Interlocked.Add(ref passes, st.Passes)
            );
            points[si] = new SizePoint(gw, gh, PassStats.Wilson(passes, rollouts), clamped);
        }
        return points;
    }

    /// <summary>
    /// Loads a lock-mask PNG of the same dimensions as the sample: any bright/non-black pixel (lum >= 64)
    /// marks that coordinate as LOCKED (untouchable by MAP-Elites).
    /// </summary>
    public static bool[] LoadLockMaskPng(string path, int expectedW, int expectedH)
    {
        var (w, h, rgba) = PngDecoder.LoadPng(path);
        if (w != expectedW || h != expectedH)
            throw new ArgumentException($"Lock mask {path} is {w}x{h}, expected {expectedW}x{expectedH} to match sample.");

        var mask = new bool[w * h];
        for (int i = 0; i < w * h; i++)
        {
            byte a = rgba[i * 4 + 3];
            double lum = (rgba[i * 4] + rgba[i * 4 + 1] + rgba[i * 4 + 2]) / 3.0;
            mask[i] = a >= 128 && lum >= 64.0;
        }
        return mask;
    }

    /// <summary>
    /// Every N x N pattern code (all symmetry variants) of a sample, packed like <see cref="PatternWindow.Encode"/>.
    /// N=3 goes through <see cref="Collect3x3Codes"/> so its codes and the red "new pattern" outlines stay as they were.
    /// </summary>
    public static HashSet<ulong> CollectPatternCodes(byte[] bmp, int w, int h, int symmetry, bool periodicInput, int patternSize)
    {
        if (patternSize == 3) return Collect3x3Codes(bmp, w, h, symmetry, periodicInput);
        PatternWindow.Validate(patternSize);
        int n = patternSize;
        var set = new HashSet<ulong>();
        Span<byte> buf = stackalloc byte[16];
        Span<ulong> codes = stackalloc ulong[8];
        int first = PatternWindow.FirstAnchor(n, periodicInput);
        int nx = PatternWindow.Positions(w, n, periodicInput), ny = PatternWindow.Positions(h, n, periodicInput);
        for (int y = first; y < first + ny; y++)
            for (int x = first; x < first + nx; x++)
            {
                PatternWindow.Read(bmp, w, 0, 0, w, h, x, y, n, buf);
                int c = PatternWindow.Variants(buf, n, symmetry, codes);
                for (int i = 0; i < c; i++) set.Add(codes[i]);
            }
        return set;
    }

    /// <summary>
    /// Marks each cell whose N x N window (anchored at the cell, like the solver's output) is not in
    /// <paramref name="origCodes"/> from <see cref="CollectPatternCodes"/> with the same N.
    /// </summary>
    public static bool[] ComputeNovelPatternMask(byte[] pixels, int w, int h, HashSet<ulong> origCodes, bool periodic, int patternSize)
    {
        if (patternSize == 3) return ComputeNovelPatternMask(pixels, w, h, origCodes, periodic);
        PatternWindow.Validate(patternSize);
        int n = patternSize;
        var mask = new bool[w * h];
        Span<byte> buf = stackalloc byte[16];
        int first = PatternWindow.FirstAnchor(n, periodic);
        int nx = PatternWindow.Positions(w, n, periodic), ny = PatternWindow.Positions(h, n, periodic);
        for (int y = first; y < first + ny; y++)
            for (int x = first; x < first + nx; x++)
            {
                PatternWindow.Read(pixels, w, 0, 0, w, h, x, y, n, buf);
                if (!origCodes.Contains(PatternWindow.Encode(buf[..(n * n)], n))) mask[y * w + x] = true;
            }
        return mask;
    }

    public static HashSet<ulong> Collect3x3Codes(byte[] bmp, int w, int h, int symmetry, bool periodicInput = true)
    {
        var set = new HashSet<ulong>();
        byte At(int x, int y) => bmp[((y + h) % h) * w + ((x + w) % w)];
        static ulong Enc(ReadOnlySpan<byte> p) { ulong c = 0; for (int i = 0; i < 9; i++) c = (c << 4) | (byte)(p[i] & 0xF); return c; }

        Span<byte> buf = stackalloc byte[9];
        Span<byte> rot = stackalloc byte[9];
        Span<byte> mir = stackalloc byte[9];

        int maxY = periodicInput ? h : h - 2;
        int maxX = periodicInput ? w : w - 2;
        int start = periodicInput ? 0 : 1;

        for (int y = start; y < start + maxY; y++)
        {
            for (int x = start; x < start + maxX; x++)
            {
                int k = 0;
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                        buf[k++] = At(x + dx, y + dy);

                if (symmetry <= 1) { set.Add(Enc(buf)); continue; }
                buf.CopyTo(rot);
                int rots = symmetry >= 4 ? 4 : 1;
                bool refl = symmetry >= 8 || symmetry == 2;
                for (int r = 0; r < rots; r++)
                {
                    set.Add(Enc(rot));
                    if (refl)
                    {
                        for (int py = 0; py < 3; py++)
                        {
                            mir[py * 3 + 0] = rot[py * 3 + 2];
                            mir[py * 3 + 1] = rot[py * 3 + 1];
                            mir[py * 3 + 2] = rot[py * 3 + 0];
                        }
                        set.Add(Enc(mir));
                    }
                    byte t0 = rot[6], t1 = rot[3], t2 = rot[0];
                    byte t3 = rot[7], t4 = rot[4], t5 = rot[1];
                    byte t6 = rot[8], t7 = rot[5], t8 = rot[2];
                    rot[0] = t0; rot[1] = t1; rot[2] = t2;
                    rot[3] = t3; rot[4] = t4; rot[5] = t5;
                    rot[6] = t6; rot[7] = t7; rot[8] = t8;
                }
            }
        }
        return set;
    }

    /// <summary>
    /// Marks every cell whose 3x3 neighborhood is not among <paramref name="origCodes"/>. On a periodic
    /// output the neighborhoods wrap, so border cells are checked too; otherwise the 1-cell border is skipped.
    /// </summary>
    public static bool[] ComputeNovelPatternMask(byte[] pixels, int w, int h, HashSet<ulong> origCodes, bool periodic = false)
    {
        var mask = new bool[w * h];
        Span<byte> p = stackalloc byte[9];
        int y0 = periodic ? 0 : 1, y1 = periodic ? h : h - 1;
        int x0 = periodic ? 0 : 1, x1 = periodic ? w : w - 1;
        for (int y = y0; y < y1; y++)
        {
            for (int x = x0; x < x1; x++)
            {
                int k = 0;
                for (int dy = -1; dy <= 1; dy++)
                {
                    int yy = (y + dy + h) % h;
                    for (int dx = -1; dx <= 1; dx++)
                        p[k++] = pixels[yy * w + (x + dx + w) % w];
                }
                ulong code = 0;
                for (int i = 0; i < 9; i++) code = (code << 4) | (byte)(p[i] & 0xF);
                if (!origCodes.Contains(code))
                    mask[y * w + x] = true;
            }
        }
        return mask;
    }

    private static WfrEval EvaluateCandidate(
        EvalContext ctx,
        byte[] bitmap,
        int rollouts,
        ref FastRng rng,
        OverlappingWorkspace ws,
        bool captureMedianSample,
        int zeroPassAbortAfter = 0)
    {
        byte[] original = ctx.Orig;
        int origPatterns = ctx.OrigPatterns;
        int bw = ctx.Bw, bh = ctx.Bh, colorCount = ctx.Colors;
        byte bg = ctx.Bg;
        var targetMotifs = ctx.TargetMotifs;
        var targetHist = ctx.TargetHist;
        var profile = ctx.Profile;
        var canyons = ctx.Canyons;
        bool isCanyon = profile.Mode == "canyon" && canyons is { Length: > 0 };
        var model = OverlappingModel3x3.Compile(bitmap, bw, bh, colorCount, bg, periodicInput: profile.PeriodicInput, symmetry: profile.Symmetry, requireSolidBg: isCanyon, patternSize: profile.PatternSize);
        int maxAllowed = MaxPatternsAllowed(origPatterns);
        if (model is null || model.PatternCount > maxAllowed)
            return new WfrEval(false, -1, 0, 0, model?.PatternCount ?? 0, 0, 0, new(), [], profile.GenWidth, profile.GenHeight, []);

        int successes = 0;
        int breaches = 0;
        double sumFg = 0, sumPlay = 0, sumConn = 0, sumClust = 0, sumPrec = 0, sumOver = 0;
        double sumEdge = 0, sumLoop = 0, sumDead = 0, sumMotif = 0, sumBal = 0, sumHall = 0, sumLeak = 0;

        int genW = isCanyon ? canyons![0].Width : profile.GenWidth;
        int genH = isCanyon ? canyons![0].Height : profile.GenHeight;

        int totalRuns = isCanyon ? Math.Max(canyons!.Length, rollouts) : rollouts;
        var captured = captureMedianSample ? new List<(double Score, byte[] Sym)>() : null;
        var log = ws.Contradictions;
        log?.Reset();

        for (int r = 0; r < totalRuns; r++)
        {
            // Screening only: a candidate that has failed every one of its first rolls is dropped now.
            // It can't be valid anyway unless a later roll passes, and on hard inputs almost none do.
            if (zeroPassAbortAfter > 0 && r >= zeroPassAbortAfter && successes == 0)
            {
                totalRuns = r;
                break;
            }
            bool ok;
            byte[] sym;
            UniversalMetrics.SingleRolloutMetrics m;

            if (isCanyon)
            {
                var mask = canyons![r % canyons.Length];
                ok = OverlappingWfcSolver.SolveInCanyon(model, mask, ref rng, ws, out sym, copyOutput: captureMedianSample);
                if (!ok) continue;
                m = UniversalMetrics.AnalyzeCanyon(sym, mask, profile.MinClusterSize, profile.MaxClusterSize, ws.EvalWs, ctx.Roles.Floor);
            }
            else
            {
                ok = OverlappingWfcSolver.SolveOpen(model, genW, genH, ref rng, ws, out sym, periodic: profile.PeriodicOutput, copyOutput: captureMedianSample, border: profile.Border);
                if (!ok) continue;
                m = profile.FloorColor >= 0 && profile.FloorColor < colorCount
                    ? UniversalMetrics.AnalyzeDungeonOpen(sym, genW, genH, colorCount, bg, (byte)profile.FloorColor, targetMotifs, targetHist, profile.MinClusterSize, profile.MaxClusterSize, ws.EvalWs, profile.Symmetry)
                    : UniversalMetrics.AnalyzeOpen(sym, genW, genH, colorCount, bg, targetMotifs, targetHist, profile.MinClusterSize, profile.MaxClusterSize, ws.EvalWs, profile.Symmetry);
            }

            successes++;
            breaches += m.Breaches;
            sumFg += m.FgCoveragePct;
            sumPlay += m.PlayableCoveragePct;
            sumConn += m.ConnectivityPct;
            sumClust += m.ClustersInRange;
            sumPrec += m.ClusterPrecision;
            sumOver += m.OversizedClusters;
            sumEdge += m.EdgeTraversalPct;
            sumLoop += m.LoopRatio;
            sumDead += m.DeadEndPct;
            sumMotif += m.MotifFidelity;
            sumBal += m.ColorBalance;
            sumHall += m.HallwayPct;
            sumLeak += m.WallLeakPct;

            if (captured is not null)
            {
                double s = m.ConnectivityPct * 0.4 + m.ClustersInRange * 3.0 + m.MotifFidelity * 20.0;
                captured.Add((s, sym));
            }
        }

        int diffs = 0;
        for (int i = 0; i < bitmap.Length; i++) if (bitmap[i] != original[i]) diffs++;

        int[]? hits = null;
        if (log is { Count: > 0 })
        {
            hits = log.PatternHits();
            if (hits.Length > model.PatternCount) Array.Resize(ref hits, model.PatternCount);
        }

        if (successes == 0 || breaches > 0)
            return new WfrEval(false, -1, 0, 0, model.PatternCount, diffs, 0, new(), [], genW, genH, []) { Rolls = totalRuns, Passes = successes, PatternHits = hits };

        double succRate = (double)successes / totalRuns;
        double avgFg = sumFg / successes;
        double avgPlay = sumPlay / successes;
        double avgConn = sumConn / successes;
        double avgClust = sumClust / successes;
        double avgPrec = sumPrec / successes;
        double avgOver = sumOver / successes;
        double avgEdge = sumEdge / successes;
        double avgLoop = sumLoop / successes;
        double avgDead = sumDead / successes;
        double avgMotif = sumMotif / successes;
        double avgBal = sumBal / successes;
        double avgHall = sumHall / successes;
        double avgLeak = sumLeak / successes;

        double bloatRatio = Math.Max(0.0, (model.PatternCount - origPatterns * 1.10) / Math.Max(80.0, origPatterns));
        double editFrac = (double)diffs / bitmap.Length;
        double hallSweet = 1.0 - Math.Min(1.0, Math.Abs((avgHall / 100.0) - 0.24) / 0.28);

        var metrics = new Dictionary<string, double>
        {
            ["success_rate"] = succRate,
            ["success_pct"] = Math.Round(succRate * 100.0, 1),
            ["fg_coverage_pct"] = Math.Round(avgFg, 1),
            ["playable_cov_pct"] = Math.Round(avgPlay, 1),
            ["connectivity_pct"] = Math.Round(avgConn, 1),
            ["connectivity_norm"] = avgConn / 100.0,
            ["clusters_in_range"] = Math.Round(avgClust, 1),
            ["cluster_precision"] = Math.Round(avgPrec, 3),
            ["oversized"] = Math.Round(avgOver, 2),
            ["edge_traversal_pct"] = Math.Round(avgEdge, 1),
            ["edge_traversal_norm"] = avgEdge / 100.0,
            ["loop_ratio"] = Math.Round(avgLoop, 3),
            ["dead_end_pct"] = Math.Round(avgDead, 1),
            ["dead_end_norm"] = avgDead / 100.0,
            ["motif_fidelity"] = Math.Round(avgMotif, 3),
            ["color_balance"] = Math.Round(avgBal, 3),
            ["hallway_pct"] = Math.Round(avgHall, 1),
            ["hall_sweet_spot"] = Math.Round(hallSweet, 3),
            ["wall_leak_pct"] = Math.Round(avgLeak, 1),
            ["wall_leak_norm"] = avgLeak / 100.0,
            ["bloat_penalty"] = Math.Round(bloatRatio, 3),
            ["edit_penalty"] = Math.Round(editFrac, 3),
            ["pattern_count"] = model.PatternCount,
            ["pixel_diffs"] = diffs
        };

        double fitness = ProfileLibrary.ScoreFitness(profile, metrics);
        metrics["fitness"] = Math.Round(fitness, 2);

        double axisX = metrics.GetValueOrDefault(profile.AxisXKey, avgFg);
        double axisY = metrics.GetValueOrDefault(profile.AxisYKey, avgClust);

        byte[][] sampleArr = [];
        string[] sampleLbl = [];
        if (captured is { Count: > 0 })
        {
            captured.Sort((a, b) => a.Score.CompareTo(b.Score));
            var median = captured[captured.Count / 2];
            sampleArr = [median.Sym];
            sampleLbl = ["Original Median Rollout"];
        }

        return new WfrEval(true, fitness, axisX, axisY, model.PatternCount, diffs, succRate, metrics, sampleArr, genW, genH, sampleLbl) { Rolls = totalRuns, Passes = successes, PatternHits = hits };
    }

    private static byte[] MutateGeneral(
        byte[] parent,
        byte[] original,
        bool[]? lockMask,
        int w,
        int h,
        int kColors,
        byte bg,
        int floorColor,
        int wallColor,
        bool keepSolidBorder,
        int ops,
        int? maxDiffs,
        ref FastRng rng,
        double[]? heatCdf = null,
        double heatBias = 0)
    {
        var child = (byte[])parent.Clone();
        int pad = keepSolidBorder ? 1 : 0;
        int minX = pad, maxX = Math.Max(pad + 1, w - pad);
        int minY = pad, maxY = Math.Max(pad + 1, h - pad);

        bool IsLocked(int idx) => lockMask is not null && lockMask[idx];
        bool InBounds(int px, int py) => px >= minX && px < maxX && py >= minY && py < maxY;
        void TrySet(int px, int py, byte val)
        {
            if (InBounds(px, py))
            {
                int ni = py * w + px;
                if (!IsLocked(ni)) child[ni] = val;
            }
        }

        Span<byte> patch = stackalloc byte[9];
        for (int k = 0; k < ops; k++)
        {
            double mode = rng.NextDouble();
            int x = minX + rng.NextInt(Math.Max(1, maxX - minX));
            int y = minY + rng.NextInt(Math.Max(1, maxY - minY));
            // Aim at a contradiction hotspot instead (issue #6). Only draws extra random numbers when
            // there is heat, so a parent whose rolls all pass mutates exactly as before.
            bool aimed = false;
            if (heatCdf is not null && rng.NextDouble() < heatBias)
            {
                int hot = PickWeighted(heatCdf, rng.NextDouble());
                // A hot cell is the centre of a 3x3 window; any pixel of the window can be the fix.
                x = Math.Clamp(hot % w + rng.NextInt(3) - 1, minX, maxX - 1);
                y = Math.Clamp(hot / w + rng.NextInt(3) - 1, minY, maxY - 1);
                aimed = true;
            }
            int idx = y * w + x;

            if (floorColor >= 0 && floorColor < kColors && kColors >= 3 && mode < 0.24)
            {
                // Wall-rim structural move: punch an interior doorway OR sprout a walled 2-3 tile corridor stub
                byte fl = (byte)floorColor;
                byte wall = wallColor >= 0 && wallColor < kColors && wallColor != floorColor
                    ? (byte)wallColor
                    : (byte)(kColors - 1 == floorColor ? 1 : kColors - 1);
                for (int tries = 0; tries < 14; tries++)
                {
                    int wx = minX + 1 + rng.NextInt(Math.Max(1, maxX - minX - 2));
                    int wy = minY + 1 + rng.NextInt(Math.Max(1, maxY - minY - 2));
                    int wi = wy * w + wx;
                    if (child[wi] != wall || IsLocked(wi)) continue;

                    // Check orthogonal axis: (N,S) or (E,W)
                    for (int axis = 0; axis < 2; axis++)
                    {
                        int dx = axis == 0 ? 1 : 0;
                        int dy = axis == 0 ? 0 : 1;
                        int px = -dy, py = dx; // perpendicular wall flanking direction

                        byte a = child[(wy - dy) * w + (wx - dx)];
                        byte b = child[(wy + dy) * w + (wx + dx)];

                        // Case 1: interior wall separating two floor rooms -> clean doorway
                        if (a == fl && b == fl)
                        {
                            TrySet(wx, wy, fl);
                            tries = 99;
                            break;
                        }
                        // Case 2: outer wall separating floor from bg rock -> sprout walled corridor stub
                        if ((a == fl && b == bg) || (b == fl && a == bg))
                        {
                            int dir = (a == fl) ? 1 : -1;
                            int stubLen = 2 + rng.NextInt(2); // 2 or 3 tiles
                            // Only sprout if destination stays inside safe border with room for wall flanks
                            int endX = wx + dx * dir * stubLen;
                            int endY = wy + dy * dir * stubLen;
                            if (!InBounds(endX + px, endY + py) || !InBounds(endX - px, endY - py)) continue;

                            for (int s = 0; s < stubLen; s++)
                            {
                                int cx = wx + dx * dir * s;
                                int cy = wy + dy * dir * s;
                                TrySet(cx, cy, fl);
                                if (InBounds(cx + px, cy + py) && child[(cy + py) * w + (cx + px)] == bg)
                                    TrySet(cx + px, cy + py, wall);
                                if (InBounds(cx - px, cy - py) && child[(cy - py) * w + (cx - px)] == bg)
                                    TrySet(cx - px, cy - py, wall);
                            }
                            // Optionally cap tip with wall if it doesn't hit another floor
                            if (InBounds(endX, endY) && child[endY * w + endX] == bg && rng.NextDouble() < 0.65)
                            {
                                TrySet(endX, endY, wall);
                                if (child[(endY + py) * w + (endX + px)] == bg) TrySet(endX + px, endY + py, wall);
                                if (child[(endY - py) * w + (endX - px)] == bg) TrySet(endX - px, endY - py, wall);
                            }
                            tries = 99;
                            break;
                        }
                    }
                }
            }
            else if (mode < 0.44)
            {
                if (IsLocked(idx)) continue;
                int d = rng.NextInt(4);
                int nx = Math.Clamp(x + Dir.Dx[d], minX, maxX - 1);
                int ny = Math.Clamp(y + Dir.Dy[d], minY, maxY - 1);
                byte nb = child[ny * w + nx];
                child[idx] = rng.NextDouble() < 0.68 ? nb : (byte)((child[idx] + 1 + rng.NextInt(Math.Max(1, kColors - 1))) % kColors);
            }
            else if (mode < 0.62 && (maxX - minX) >= 4 && (maxY - minY) >= 4)
            {
                // General-purpose 3x3 self-patch copy (recombines existing local structure cleanly)
                int sx = minX + rng.NextInt(maxX - minX - 2);
                int sy = minY + rng.NextInt(maxY - minY - 2);
                int tx = minX + rng.NextInt(maxX - minX - 2);
                int ty = minY + rng.NextInt(maxY - minY - 2);
                if (aimed)
                {
                    // Paste the patch over the hotspot instead of anywhere.
                    tx = Math.Clamp(x - 1, minX, maxX - 3);
                    ty = Math.Clamp(y - 1, minY, maxY - 3);
                }
                for (int dy = 0; dy < 3; dy++)
                    for (int dx = 0; dx < 3; dx++)
                        patch[dy * 3 + dx] = child[(sy + dy) * w + (sx + dx)];
                for (int dy = 0; dy < 3; dy++)
                    for (int dx = 0; dx < 3; dx++)
                        TrySet(tx + dx, ty + dy, patch[dy * 3 + dx]);
            }
            else if (mode < 0.76)
            {
                int rw = 2 + rng.NextInt(2), rh = 2 + rng.NextInt(2);
                byte val = (byte)rng.NextInt(kColors);
                for (int dy = 0; dy < rh; dy++)
                    for (int dx = 0; dx < rw; dx++)
                        TrySet(x + dx, y + dy, val);
            }
            else if (mode < 0.88)
            {
                int len = 2 + rng.NextInt(3);
                bool horiz = rng.NextDouble() < 0.5;
                byte val = (byte)(kColors > 2 ? (rng.NextDouble() < 0.7 ? kColors - 1 : rng.NextInt(kColors)) : (1 - bg));
                for (int s = 0; s < len; s++)
                    TrySet(horiz ? x + s : x, horiz ? y : y + s, val);
            }
            else
            {
                if (!IsLocked(idx)) child[idx] = original[idx];
            }
        }

        if (keepSolidBorder)
        {
            for (int x = 0; x < w; x++)
            {
                if (!IsLocked(x)) child[x] = bg;
                int bot = (h - 1) * w + x;
                if (!IsLocked(bot)) child[bot] = bg;
            }
            for (int y = 0; y < h; y++)
            {
                int lft = y * w;
                int rgt = y * w + (w - 1);
                if (!IsLocked(lft)) child[lft] = bg;
                if (!IsLocked(rgt)) child[rgt] = bg;
            }
        }

        // Anti-noise scrub (never touches locked pixels!)
        for (int y = 1; y < h - 1; y++)
        {
            for (int x = 1; x < w - 1; x++)
            {
                int i = y * w + x;
                if (IsLocked(i)) continue;
                byte c = child[i];
                byte n = child[i - w], s = child[i + w], e = child[i + 1], l = child[i - 1];
                if (n == s && s == e && e == l && c != n && original[i] != c)
                    child[i] = n;
            }
        }

        if (maxDiffs is { } cap && cap > 0)
        {
            var diffIdx = new List<int>();
            for (int i = 0; i < child.Length; i++)
                if (child[i] != original[i] && !IsLocked(i)) diffIdx.Add(i);

            while (diffIdx.Count > cap)
            {
                int pick = rng.NextInt(diffIdx.Count);
                int i = diffIdx[pick];
                child[i] = original[i];
                diffIdx[pick] = diffIdx[^1];
                diffIdx.RemoveAt(diffIdx.Count - 1);
            }
        }

        // Belt-and-suspenders lock guarantee
        if (lockMask is not null)
        {
            for (int i = 0; i < child.Length; i++)
                if (lockMask[i]) child[i] = original[i];
        }

        return child;
    }

    /// <summary>
    /// Turns contradiction hits from <paramref name="pixels"/>' own rolls into cumulative mutation weights
    /// per sample cell: each cell weighs the hits of the 3x3 window centred on it (all symmetry variants).
    /// Seam-only windows (periodic input) get a small extra nudge. Locked cells weigh 0. Returns null when
    /// there were no hits, the pattern ids can't be mapped back, or every hot cell is locked.
    /// </summary>
    internal static double[]? BuildHeatCdf(EvalContext ctx, byte[] pixels, bool[]? lockMask, DeadPatternWorkspace dws, params int[]?[] hitSets)
    {
        int[]? hits = null;
        foreach (var h in hitSets)
        {
            if (h is null) continue;
            if (hits is null) { hits = (int[])h.Clone(); continue; }
            if (h.Length > hits.Length) Array.Resize(ref hits, h.Length);
            for (int i = 0; i < h.Length; i++) hits[i] += h[i];
        }
        if (hits is null) return null;

        var p = ctx.Profile;
        var report = StaticDeadPatterns.Analyze(pixels, ctx.Bw, ctx.Bh, p.Symmetry, p.PeriodicInput, dws, p.PatternSize);
        // The report numbers patterns the way Compile does; if the counts differ (pattern cap) the ids
        // can't be trusted, so fall back to uniform.
        if (report.Codes.Length < hits.Length) return null;
        var heat = report.CellHeat(hits);

        double total = 0;
        int seam = 0;
        for (int i = 0; i < heat.Length; i++)
        {
            if (lockMask is not null && lockMask[i]) { heat[i] = 0; continue; }
            total += heat[i];
            if (report.CellPattern[i] >= 0 && report.SeamOnly[report.CellPattern[i]]) seam++;
        }
        if (total <= 0) return null;

        // Seam-only windows are junctions nobody drew; give them a tenth of the runtime heat between them.
        double seamBonus = seam > 0 ? 0.1 * total / seam : 0;
        double run = 0;
        for (int i = 0; i < heat.Length; i++)
        {
            if (lockMask is null || !lockMask[i])
            {
                int pid = report.CellPattern[i];
                if (pid >= 0 && report.SeamOnly[pid]) heat[i] += seamBonus;
            }
            run += heat[i];
            heat[i] = run;
        }
        return heat;
    }

    /// <summary>
    /// Two-parent crossover on edit sets (issue #4). Each parent's edits are its pixels that differ from
    /// <paramref name="original"/>, grouped into 8-connected clumps (a junction fix is usually a clump).
    /// The child starts as the original and takes each clump of either parent with probability 1/2, where
    /// a later clump overwrites an earlier one on overlap; if no clump was taken it takes one at random.
    /// Locked pixels stay original and <paramref name="maxDiffs"/> is enforced by reverting random edits.
    /// </summary>
    internal static byte[] Crossover(byte[] a, byte[] b, byte[] original, bool[]? lockMask, int w, int h, int? maxDiffs, ref FastRng rng)
    {
        var child = (byte[])original.Clone();
        var clumps = new List<(byte[] Src, List<int> Cells)>();
        foreach (var src in rng.NextDouble() < 0.5 ? new[] { a, b } : new[] { b, a })
        {
            var seen = new bool[src.Length];
            var stack = new Stack<int>();
            for (int i = 0; i < src.Length; i++)
            {
                if (seen[i] || src[i] == original[i]) continue;
                var cells = new List<int>();
                seen[i] = true;
                stack.Push(i);
                while (stack.Count > 0)
                {
                    int c = stack.Pop();
                    cells.Add(c);
                    int cx = c % w, cy = c / w;
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int nx = cx + dx, ny = cy + dy;
                            if ((uint)nx >= (uint)w || (uint)ny >= (uint)h) continue;
                            int n = ny * w + nx;
                            if (!seen[n] && src[n] != original[n]) { seen[n] = true; stack.Push(n); }
                        }
                }
                clumps.Add((src, cells));
            }
        }
        if (clumps.Count == 0) return child;

        int taken = 0;
        foreach (var (src, cells) in clumps)
        {
            if (rng.NextDouble() >= 0.5) continue;
            foreach (int c in cells) child[c] = src[c];
            taken++;
        }
        if (taken == 0)
        {
            var (src, cells) = clumps[rng.NextInt(clumps.Count)];
            foreach (int c in cells) child[c] = src[c];
        }

        if (lockMask is not null)
            for (int i = 0; i < child.Length; i++)
                if (lockMask[i]) child[i] = original[i];

        if (maxDiffs is { } cap && cap > 0)
        {
            var diffIdx = new List<int>();
            for (int i = 0; i < child.Length; i++)
                if (child[i] != original[i]) diffIdx.Add(i);
            while (diffIdx.Count > cap)
            {
                int pick = rng.NextInt(diffIdx.Count);
                child[diffIdx[pick]] = original[diffIdx[pick]];
                diffIdx[pick] = diffIdx[^1];
                diffIdx.RemoveAt(diffIdx.Count - 1);
            }
        }
        return child;
    }

    /// <summary>
    /// Loads a hand-edited copy of the input (same size, same colors) for use as an extra crossover parent.
    /// Colors are matched exactly against the input's palette; fully transparent pixels match the
    /// transparent entry.
    /// </summary>
    public static byte[] LoadParentPng(string path, IndexedBitmap input)
    {
        var (w, h, rgba) = PngDecoder.LoadPng(path);
        if (w != input.Width || h != input.Height)
            throw new ArgumentException($"Parent {path} is {w}x{h}, expected {input.Width}x{input.Height} to match the input.");
        var px = new byte[w * h];
        for (int i = 0; i < w * h; i++)
        {
            byte al = rgba[i * 4 + 3];
            int found = -1;
            for (int k = 0; k < input.Palette.Length && found < 0; k++)
            {
                var c = input.Palette[k];
                bool match = al < 128
                    ? c.A < 128
                    : c.A >= 128 && c.R == rgba[i * 4] && c.G == rgba[i * 4 + 1] && c.B == rgba[i * 4 + 2];
                if (match) found = k;
            }
            if (found < 0)
                throw new ArgumentException($"Parent {path} has a color at ({i % w},{i / w}) that the input doesn't use.");
            px[i] = (byte)found;
        }
        return px;
    }

    /// <summary>Candidates whose model has more patterns than this are discarded without a roll.</summary>
    public static int MaxPatternsAllowed(int origPatterns)
        => Math.Min(OverlappingModel3x3.MaxPatterns - 1, Math.Max(480, (int)(origPatterns * 1.45)));

    private static int PickWeighted(double[] cdf, double u)
    {
        double target = u * cdf[^1];
        int lo = 0, hi = cdf.Length - 1;
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;
            if (cdf[mid] > target) hi = mid; else lo = mid + 1;
        }
        return lo;
    }

    private static int ToBin(double value, double min, double max, int bins)
    {
        double norm = (value - min) / Math.Max(1e-9, max - min);
        return Math.Clamp((int)Math.Floor(norm * bins), 0, bins - 1);
    }
}
