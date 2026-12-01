using System.Collections.Concurrent;
using System.Diagnostics;

namespace WfrQud.Core;

public sealed record Genome(
    double[] GroupWeights,
    UInt128[]? AdjacencyOverride = null
)
{
    public Genome DeepCopy() => new(
        (double[])GroupWeights.Clone(),
        AdjacencyOverride is null ? null : (UInt128[])AdjacencyOverride.Clone()
    );
}

public sealed record EvalOutcome(
    bool Valid,
    double Fitness,
    double BehaviorX,
    double BehaviorY,
    double ContradictionRate,
    Dictionary<string, double> Metrics,
    int[][] SampleGrids,
    byte[][]? SampleTags,
    int SampleWidth,
    int SampleHeight,
    string[] SampleLabels
);

public sealed record ArchiveCell(
    int BinX,
    int BinY,
    Genome Genome,
    EvalOutcome Outcome
);

public sealed record MapElitesConfig(
    int BinsX,
    int BinsY,
    double MinX,
    double MaxX,
    double MinY,
    double MaxY,
    string AxisXName,
    string AxisYName,
    int TotalIterations,
    int InitialRandomBatch,
    int BatchSize,
    ulong Seed = 42
);

public sealed class MapElitesArchive
{
    public MapElitesConfig Config { get; }
    public ArchiveCell?[,] Grid { get; }
    public long TotalEvaluated { get; private set; }
    public long TotalValid { get; private set; }
    public TimeSpan Elapsed { get; private set; }
    public ConcurrentDictionary<string, int> ContradictionHotspots { get; } = new();

    public MapElitesArchive(MapElitesConfig config)
    {
        Config = config;
        Grid = new ArchiveCell?[config.BinsX, config.BinsY];
    }

    public int FilledCells
    {
        get
        {
            int c = 0;
            for (int y = 0; y < Config.BinsY; y++)
                for (int x = 0; x < Config.BinsX; x++)
                    if (Grid[x, y] is not null) c++;
            return c;
        }
    }

    public ArchiveCell? BestOverall
    {
        get
        {
            ArchiveCell? best = null;
            for (int y = 0; y < Config.BinsY; y++)
                for (int x = 0; x < Config.BinsX; x++)
                {
                    var cell = Grid[x, y];
                    if (cell is not null && (best is null || cell.Outcome.Fitness > best.Outcome.Fitness))
                        best = cell;
                }
            return best;
        }
    }

    public void Run(
        Func<FastRng, Genome> createRandomGenome,
        Func<Genome, FastRng, Genome> mutateGenome,
        Func<Genome, WfcWorkspace, FastRng, ConcurrentDictionary<string, int>, EvalOutcome> evaluate)
    {
        var sw = Stopwatch.StartNew();
        var masterRng = new FastRng(Config.Seed);
        var filledList = new List<ArchiveCell>();

        int remaining = Config.TotalIterations;
        int batchIndex = 0;

        while (remaining > 0)
        {
            int count = Math.Min(remaining, batchIndex == 0 ? Config.InitialRandomBatch : Config.BatchSize);
            var candidates = new Genome[count];
            var seeds = new ulong[count];

            for (int i = 0; i < count; i++)
            {
                seeds[i] = masterRng.NextU64();
                var childRng = new FastRng(masterRng.NextU64());
                if (filledList.Count == 0 || batchIndex == 0 || childRng.NextDouble() < 0.08)
                {
                    candidates[i] = createRandomGenome(childRng);
                }
                else
                {
                    var parent = filledList[childRng.NextInt(filledList.Count)];
                    candidates[i] = mutateGenome(parent.Genome, childRng);
                }
            }

            var outcomes = new EvalOutcome[count];

            Parallel.For(
                0,
                count,
                () => new WfcWorkspace(),
                (i, _, ws) =>
                {
                    var localRng = new FastRng(seeds[i]);
                    outcomes[i] = evaluate(candidates[i], ws, localRng, ContradictionHotspots);
                    return ws;
                },
                _ => { }
            );

            for (int i = 0; i < count; i++)
            {
                TotalEvaluated++;
                var o = outcomes[i];
                if (!o.Valid) continue;
                TotalValid++;

                int bx = ToBin(o.BehaviorX, Config.MinX, Config.MaxX, Config.BinsX);
                int by = ToBin(o.BehaviorY, Config.MinY, Config.MaxY, Config.BinsY);

                var existing = Grid[bx, by];
                if (existing is null || o.Fitness > existing.Outcome.Fitness)
                {
                    Grid[bx, by] = new ArchiveCell(bx, by, candidates[i], o);
                }
            }

            filledList.Clear();
            for (int y = 0; y < Config.BinsY; y++)
                for (int x = 0; x < Config.BinsX; x++)
                    if (Grid[x, y] is { } c) filledList.Add(c);

            remaining -= count;
            batchIndex++;
        }

        sw.Stop();
        Elapsed = sw.Elapsed;
    }

    private static int ToBin(double value, double min, double max, int bins)
    {
        if (max <= min) return 0;
        double norm = (value - min) / (max - min);
        int idx = (int)Math.Floor(norm * bins);
        return Math.Clamp(idx, 0, bins - 1);
    }
}
