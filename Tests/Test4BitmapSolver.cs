using System.Diagnostics;
using WfrQud.Core;

namespace WfrQud.Tests;

public sealed record BitmapEval(
    bool Valid,
    double Fitness,
    int PatternCount,
    int PixelDiffs,
    double SuccessRate,
    double AvgMesaCoverage,
    double AvgPlayableCoverage,
    double AvgConnRooms,
    double AvgConnectivity,
    double AvgLoopRooms,
    double AvgHallwayPct,
    double AvgDeadEndPct,
    int TotalBreaches,
    byte[][] SampleSymbols,
    string[] SampleLabels
);

public sealed record BitmapElite(
    int BinX,
    int BinY,
    byte[] Bitmap,
    BitmapEval Eval
);

public sealed record BitmapSolverResult(
    string Name,
    int Width,
    int Height,
    byte[] OriginalBitmap,
    BitmapEval OriginalEval,
    int BinsX,
    int BinsY,
    double MinX,
    double MaxX,
    double MinY,
    double MaxY,
    BitmapElite?[,] Archive,
    int FilledCells,
    int TotalEvaluated,
    TimeSpan Elapsed,
    CanyonMask[] Canyons
);

/// <summary>
/// True Wave Function Recombination (WFR) Bitmap Compiler (AC-4 N=3 D4 Overlapping WFC):
/// - Auto-crops excess '#' rock padding down to a clean 1-tile frame
/// - Runs fast CSR AC-4 supporter-count propagation across 32 threads
/// - Penalizes 3x3 pattern bloat and scrubs noisy isolated 1-pixel specks
/// - Scores playable main-warren coverage, connected rooms in size range, loops, and zero breaches
/// </summary>
public static class Test4BitmapSolver
{
    private static readonly Tileset SymbolEvalTileset = new(
        "overlapping_3sym",
        [
            new TileDef(0, "Rock", '#', '#', "#332e2a", TileRole.Rock, 0, "Rock", 1, ["R","R","R","R"]),
            new TileDef(1, "Room", '.', '.', "#d4b475", TileRole.Floor, 1, "Room", 1, ["O","O","O","O"]),
            new TileDef(2, "Hall", '=', '=', "#4ca69a", TileRole.Hall, 2, "Hall", 1, ["H","H","H","H"])
        ],
        new UInt128[12]
    );

    public static byte[] SymbolGridToBytes(SymbolGrid g)
    {
        var b = new byte[g.Width * g.Height];
        for (int i = 0; i < b.Length; i++)
            b[i] = g.Cells[i] switch { '#' => 0, '.' => 1, '=' => 2, _ => 1 };
        return b;
    }

    public static BitmapSolverResult Run(
        SymbolGrid originalSubject,
        CanyonMask[] canyons,
        int minRoomArea = 9,
        int maxRoomArea = 45,
        int iterations = 1200,
        int seedsPerCanyon = 2,
        bool autoCropBorder = true)
    {
        var subject = autoCropBorder ? PngDecoder.AutoCropRockBorder(originalSubject, margin: 1) : originalSubject;
        if (subject.Width != originalSubject.Width || subject.Height != originalSubject.Height)
            Console.WriteLine($"  [Auto-Crop] Trimmed excess rock padding: {originalSubject.Width}x{originalSubject.Height} -> {subject.Width}x{subject.Height}");

        int bw = subject.Width;
        int bh = subject.Height;
        byte[] orig = SymbolGridToBytes(subject);

        // Baseline evaluation of unmodified (cropped) bitmap
        var baseWs = new OverlappingWorkspace();
        var baseRng = new FastRng(0x5017E_0001UL);
        var origModel = OverlappingModel3x3.Compile(orig, bw, bh, periodicInput: true, symmetryD4: true);
        int origPatterns = origModel?.PatternCount ?? 400;
        var origEval = EvaluateBitmap(orig, orig, origPatterns, bw, bh, canyons, minRoomArea, maxRoomArea, seedsPerCanyon, ref baseRng, baseWs, captureSamples: true);
        Console.WriteLine($"  [Baseline] patterns={origEval.PatternCount} | success={origEval.SuccessRate * 100:F1}% | playable_cov={origEval.AvgPlayableCoverage:F1}% (raw {origEval.AvgMesaCoverage:F1}%) | conn_rooms={origEval.AvgConnRooms:F1} | conn={origEval.AvgConnectivity:F1}%");

        const int binsX = 10;
        const int binsY = 10;
        const double minX = 8.0, maxX = 68.0;  // Playable main-warren coverage %
        const double minY = 0.0, maxY = 10.0;  // Connected rooms in [min..max]

        var archive = new BitmapElite?[binsX, binsY];
        var filledList = new List<BitmapElite>();

        if (origEval.Valid)
        {
            int bx = ToBin(origEval.AvgPlayableCoverage, minX, maxX, binsX);
            int by = ToBin(origEval.AvgConnRooms, minY, maxY, binsY);
            var origElite = new BitmapElite(bx, by, (byte[])orig.Clone(), origEval);
            archive[bx, by] = origElite;
            filledList.Add(origElite);
        }

        var sw = Stopwatch.StartNew();
        var masterRng = new FastRng(20261128UL);
        int evaluated = 0;
        int remaining = iterations;
        int batchIdx = 0;

        while (remaining > 0)
        {
            int count = Math.Min(remaining, batchIdx == 0 ? 192 : 128);
            var candidates = new byte[count][];
            var seeds = new ulong[count];

            for (int i = 0; i < count; i++)
            {
                seeds[i] = masterRng.NextU64();
                var mrng = new FastRng(masterRng.NextU64());
                if (batchIdx == 0 || filledList.Count == 0 || mrng.NextDouble() < 0.12)
                {
                    int strength = 1 + mrng.NextInt(batchIdx == 0 ? 10 : 5);
                    candidates[i] = MutateBitmap(orig, orig, bw, bh, strength, ref mrng);
                }
                else
                {
                    var parent = filledList[mrng.NextInt(filledList.Count)];
                    int strength = 1 + mrng.NextInt(4);
                    candidates[i] = MutateBitmap(parent.Bitmap, orig, bw, bh, strength, ref mrng);
                }
            }

            var evals = new BitmapEval[count];
            Parallel.For(
                0,
                count,
                () => new OverlappingWorkspace(),
                (i, _, ws) =>
                {
                    var rng = new FastRng(seeds[i]);
                    evals[i] = EvaluateBitmap(candidates[i], orig, origPatterns, bw, bh, canyons, minRoomArea, maxRoomArea, seedsPerCanyon, ref rng, ws, captureSamples: false);
                    return ws;
                },
                _ => { }
            );

            for (int i = 0; i < count; i++)
            {
                evaluated++;
                var ev = evals[i];
                if (!ev.Valid) continue;

                int bx = ToBin(ev.AvgPlayableCoverage, minX, maxX, binsX);
                int by = ToBin(ev.AvgConnRooms, minY, maxY, binsY);
                var existing = archive[bx, by];
                if (existing is null || ev.Fitness > existing.Eval.Fitness)
                {
                    archive[bx, by] = new BitmapElite(bx, by, candidates[i], ev);
                }
            }

            filledList.Clear();
            for (int y = 0; y < binsY; y++)
                for (int x = 0; x < binsX; x++)
                    if (archive[x, y] is { } el) filledList.Add(el);

            remaining -= count;
            batchIdx++;
            double bestFit = filledList.Count > 0 ? filledList.Max(e => e.Eval.Fitness) : 0;
            double cpsNow = (evaluated * canyons.Length * seedsPerCanyon) / Math.Max(0.001, sw.Elapsed.TotalSeconds);
            Console.WriteLine($"  [Batch {batchIdx}] eval={evaluated}/{iterations} | filled={filledList.Count}/{binsX * binsY} | bestFit={bestFit:F1} | {cpsNow:F0} collapses/s | elapsed={sw.Elapsed.TotalSeconds:F1}s");
        }

        sw.Stop();

        // Populate crisp preview collapses for every filled archive cell (fast parallel pass for the HTML viewer)
        var previewCanyons = canyons.Length >= 2 ? new[] { canyons[canyons.Length - 2], canyons[^1] } : canyons;
        Parallel.For(
            0,
            filledList.Count,
            () => new OverlappingWorkspace(),
            (idx, _, ws) =>
            {
                var el = filledList[idx];
                var rng = new FastRng(0xA11_0001UL + (ulong)idx * 7919UL);
                var model = OverlappingModel3x3.Compile(el.Bitmap, bw, bh, periodicInput: true, symmetryD4: true);
                if (model is null) return ws;

                var samples = new List<byte[]>(previewCanyons.Length);
                var labels = new List<string>(previewCanyons.Length);
                var intG = new int[previewCanyons[0].Width * previewCanyons[0].Height];

                foreach (var mask in previewCanyons)
                {
                    for (int attempt = 0; attempt < 15; attempt++)
                    {
                        if (OverlappingWfcSolver.SolveInCanyon(model, mask, ref rng, ws, out byte[] sym, copyOutput: true))
                        {
                            for (int k = 0; k < sym.Length; k++) intG[k] = sym[k];
                            var st = Evaluator.AnalyzeCanyonCarving(SymbolEvalTileset, intG, mask, minRoomArea, maxRoomArea, ws: ws.EvalWs);
                            double playCov = st.CoveragePct * st.LargestComponentRatio;
                            samples.Add(sym);
                            labels.Add($"{mask.Name} | playable {playCov:F0}% (raw {st.CoveragePct:F0}%) | {st.ConnectedRoomsInRange} conn rooms | conn {st.LargestComponentRatio * 100:F0}%");
                            break;
                        }
                    }
                }

                archive[el.BinX, el.BinY] = el with
                {
                    Eval = el.Eval with { SampleSymbols = samples.ToArray(), SampleLabels = labels.ToArray() }
                };
                return ws;
            },
            _ => { }
        );

        return new BitmapSolverResult(
            subject.Name, bw, bh, orig, origEval, binsX, binsY, minX, maxX, minY, maxY,
            archive, filledList.Count, evaluated, sw.Elapsed, previewCanyons);
    }

    public static BitmapEval EvaluateBitmap(
        byte[] bitmap,
        byte[] original,
        int origPatternCount,
        int bw,
        int bh,
        CanyonMask[] canyons,
        int minRoomArea,
        int maxRoomArea,
        int seedsPerCanyon,
        ref FastRng rng,
        OverlappingWorkspace ws,
        bool captureSamples)
    {
        var model = OverlappingModel3x3.Compile(bitmap, bw, bh, periodicInput: true, symmetryD4: true);
        // Hard pattern-bloat ceiling so messy high-entropy bitmaps are discarded instantly
        int maxAllowedPatterns = Math.Min(OverlappingModel3x3.MaxPatterns - 1, Math.Max(520, (int)(origPatternCount * 1.45)));
        if (model is null || model.PatternCount > maxAllowedPatterns)
            return new BitmapEval(false, -1, model?.PatternCount ?? 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, [], []);

        int totalRollouts = canyons.Length * seedsPerCanyon;
        int successes = 0;
        int breaches = 0;
        double sumCov = 0, sumPlayCov = 0, sumConnRooms = 0, sumTotalRooms = 0, sumOversized = 0;
        double sumConn = 0, sumLoops = 0, sumHall = 0, sumDead = 0;

        var samples = new List<byte[]>();
        var labels = new List<string>();
        var intGrid = new int[canyons[0].Width * canyons[0].Height];

        for (int c = 0; c < canyons.Length; c++)
        {
            var mask = canyons[c];
            for (int s = 0; s < seedsPerCanyon; s++)
            {
                bool want = captureSamples && s == 0;
                bool ok = OverlappingWfcSolver.SolveInCanyon(model, mask, ref rng, ws, out byte[] sym, copyOutput: want);
                if (!ok) continue;

                successes++;
                for (int i = 0; i < sym.Length; i++) intGrid[i] = sym[i];
                var st = Evaluator.AnalyzeCanyonCarving(SymbolEvalTileset, intGrid, mask, minRoomArea, maxRoomArea, ws: ws.EvalWs, captureCellTags: false);

                double playableCov = st.CoveragePct * st.LargestComponentRatio;
                breaches += st.Breaches;
                sumCov += st.CoveragePct;
                sumPlayCov += playableCov;
                sumConnRooms += st.ConnectedRoomsInRange;
                sumTotalRooms += st.TotalRooms;
                sumOversized += st.OversizedRooms;
                sumConn += st.LargestComponentRatio * 100.0;
                sumLoops += st.MultiEntranceRoomRatio * 100.0;
                sumHall += st.HallwayRatio * 100.0;
                sumDead += st.DeadEndRatio * 100.0;

                if (want)
                {
                    samples.Add(sym);
                    labels.Add($"{mask.Name} | playable {playableCov:F0}% | {st.ConnectedRoomsInRange} conn rooms | conn {st.LargestComponentRatio * 100:F0}%");
                }
            }
        }

        int diffs = 0;
        for (int i = 0; i < bitmap.Length; i++)
            if (bitmap[i] != original[i]) diffs++;

        if (successes == 0 || breaches > 0)
            return new BitmapEval(false, -1, model.PatternCount, diffs, 0, 0, 0, 0, 0, 0, 0, 0, breaches, [], []);

        double succRate = (double)successes / totalRollouts;
        double avgCov = sumCov / successes;
        double avgPlayCov = sumPlayCov / successes;
        double avgConnRooms = sumConnRooms / successes;
        double avgTotalRooms = sumTotalRooms / successes;
        double avgOversized = sumOversized / successes;
        double avgConn = sumConn / successes;
        double avgLoops = sumLoops / successes;
        double avgHall = sumHall / successes;
        double avgDead = sumDead / successes;

        double inRangePrec = avgTotalRooms > 0 ? (avgConnRooms / avgTotalRooms) : 0.0;
        double hallSweet = 1.0 - Math.Min(1.0, Math.Abs((avgHall / 100.0) - 0.24) / 0.28);

        // Smooth pattern-bloat penalty above 1.1x original patterns (keeps bitmaps crisp and clean!)
        double bloatRatio = Math.Max(0.0, (model.PatternCount - origPatternCount * 1.10) / Math.Max(100.0, origPatternCount));
        double bloatPenalty = bloatRatio * 18.0;
        double editPenalty = (diffs / (double)bitmap.Length) * 6.0;

        // Tuned warren fitness:
        // - Near-100% contradiction-free success
        // - Strong single-warren connectivity (less orphan pocket waste!)
        // - Braided loop rooms + balanced hallways + clean room size precision
        // - Penalizes dead-end stubs, oversized blobs, and bloated noisy pattern counts
        double fitness = (succRate * 42.0)
                       + ((avgConn / 100.0) * 30.0)
                       + ((avgLoops / 100.0) * 12.0)
                       + (inRangePrec * 12.0)
                       + (hallSweet * 10.0)
                       - ((avgDead / 100.0) * 16.0)
                       - (avgOversized * 3.0)
                       - bloatPenalty
                       - editPenalty;

        return new BitmapEval(
            Valid: true,
            Fitness: fitness,
            PatternCount: model.PatternCount,
            PixelDiffs: diffs,
            SuccessRate: succRate,
            AvgMesaCoverage: avgCov,
            AvgPlayableCoverage: avgPlayCov,
            AvgConnRooms: avgConnRooms,
            AvgConnectivity: avgConn,
            AvgLoopRooms: avgLoops,
            AvgHallwayPct: avgHall,
            AvgDeadEndPct: avgDead,
            TotalBreaches: breaches,
            SampleSymbols: samples.ToArray(),
            SampleLabels: labels.ToArray()
        );
    }

    private static byte[] MutateBitmap(byte[] parent, byte[] original, int w, int h, int ops, ref FastRng rng)
    {
        var child = (byte[])parent.Clone();

        for (int k = 0; k < ops; k++)
        {
            double mode = rng.NextDouble();
            int x = 1 + rng.NextInt(Math.Max(1, w - 2));
            int y = 1 + rng.NextInt(Math.Max(1, h - 2));

            if (mode < 0.35)
            {
                // Single-pixel flip biased toward neighboring values (reduces noisy stray specks!)
                int d = rng.NextInt(4);
                int nx = Math.Clamp(x + Dir.Dx[d], 1, w - 2);
                int ny = Math.Clamp(y + Dir.Dy[d], 1, h - 2);
                byte nb = child[ny * w + nx];
                child[y * w + x] = rng.NextDouble() < 0.70 ? nb : (byte)((child[y * w + x] + 1 + rng.NextInt(2)) % 3);
            }
            else if (mode < 0.62)
            {
                // Clean 2x2 or 3x2 room/rock brush
                int rw = 2 + rng.NextInt(2);
                int rh = 2 + rng.NextInt(2);
                byte val = rng.NextDouble() < 0.58 ? (byte)1 : (byte)0;
                for (int dy = 0; dy < rh; dy++)
                    for (int dx = 0; dx < rw; dx++)
                    {
                        int nx = x + dx, ny = y + dy;
                        if (nx >= 1 && nx < w - 1 && ny >= 1 && ny < h - 1)
                            child[ny * w + nx] = val;
                    }
            }
            else if (mode < 0.86)
            {
                // Clean 2-4 pixel hallway segment (or bridge between rooms)
                int len = 2 + rng.NextInt(3);
                bool horiz = rng.NextDouble() < 0.5;
                byte val = rng.NextDouble() < 0.78 ? (byte)2 : (byte)0;
                for (int s = 0; s < len; s++)
                {
                    int nx = horiz ? x + s : x;
                    int ny = horiz ? y : y + s;
                    if (nx >= 1 && nx < w - 1 && ny >= 1 && ny < h - 1)
                        child[ny * w + nx] = val;
                }
            }
            else
            {
                // Parsimony revert 1-2 pixels back toward original drawing
                child[y * w + x] = original[y * w + x];
            }
        }

        // Keep 1-tile outer '#' rock frame intact
        for (int i = 0; i < w; i++) { child[i] = 0; child[(h - 1) * w + i] = 0; }
        for (int j = 0; j < h; j++) { child[j * w] = 0; child[j * w + (w - 1)] = 0; }

        // Anti-noise architectural scrub:
        // 1) Remove isolated 1-pixel hallway specks completely surrounded on all 4 sides by '.' or all '#'
        // 2) Remove isolated 1-pixel room specks completely surrounded on all 4 sides by '#'
        for (int y = 1; y < h - 1; y++)
        {
            for (int x = 1; x < w - 1; x++)
            {
                int i = y * w + x;
                byte c = child[i];
                byte n = child[i - w], s = child[i + w], e = child[i + 1], l = child[i - 1];
                if (c == 2 && n == 1 && s == 1 && e == 1 && l == 1)
                    child[i] = 1; // no stray white dot in middle of a room
                else if (c != 0 && n == 0 && s == 0 && e == 0 && l == 0)
                    child[i] = 0; // no isolated 1x1 rock bubble
            }
        }

        return child;
    }

    public static void Save3ColorSamplePng(byte[] bitmap, int w, int h, string path)
    {
        var c = new WfrQud.Export.PngRenderer.PixelCanvas(w, h, new WfrQud.Export.PngRenderer.Rgba(0, 0, 0));
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                byte v = bitmap[y * w + x];
                var col = v == 0
                    ? new WfrQud.Export.PngRenderer.Rgba(0, 0, 0)
                    : v == 1
                        ? new WfrQud.Export.PngRenderer.Rgba(128, 128, 128)
                        : new WfrQud.Export.PngRenderer.Rgba(255, 255, 255);
                c.SetPixel(x, y, col);
            }
        }
        c.SavePng(path);
    }

    public static string[] BuildQudRenderRowsFromBytes(byte[] sym, CanyonMask mask)
    {
        var rows = new string[mask.Height];
        for (int y = 0; y < mask.Height; y++)
        {
            var buf = new char[mask.Width];
            for (int x = 0; x < mask.Width; x++)
            {
                int i = y * mask.Width + x;
                if (mask.Cells[i] == MaskCell.Air)
                    buf[x] = mask.OriginalChars[i];
                else if (mask.Cells[i] == MaskCell.Shell)
                    buf[x] = mask.OriginalChars[i] == 'X' ? 'X' : '#';
                else
                    buf[x] = sym[i] == 0 ? '#' : '.';
            }
            rows[y] = new string(buf);
        }
        return rows;
    }

    private static int ToBin(double value, double min, double max, int bins)
    {
        double norm = (value - min) / Math.Max(1e-9, max - min);
        return Math.Clamp((int)Math.Floor(norm * bins), 0, bins - 1);
    }
}
