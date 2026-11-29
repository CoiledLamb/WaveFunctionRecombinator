using System.Collections.Concurrent;
using System.Numerics;
using WfrQud.Core;

namespace WfrQud.Tests;

public sealed record Test1RunResult(
    SymbolGrid Subject,
    Tileset Tileset,
    string LiftMode,
    bool ExactReconstructionValid,
    int[] ExactAssignment,
    MapElitesArchive Archive
);

/// <summary>
/// Test 1: Wave Function Recombination on an exact 1x1 absolute bitmap subject.
/// 1. Factors the drawn 1x1 grid into contextual tiles (tries exact 3x3 8-neighbor lifting first
///    so diagonal structures like star growths decode faithfully; falls back to 4-neighbor if > 64 tiles).
/// 2. Deterministically proves the drawn shape is 100% legally reconstructible.
/// 3. Runs 32-thread MAP-Elites to tune tile weights + safe relaxations for contradiction-free
///    pinned-center growth and spontaneous free-collapse sprouting across arbitrary space.
/// </summary>
public static class Test1Recombination
{
    public const string DefaultQuarrySubjectAscii = """
        #####==#####
        ####,,,,####
        ##,,....,,##
        #,,..^^..,,#
        =,.^....^.,=
        =,.^....^.,=
        #,,..^^..,,#
        ##,,....,,##
        ####,,,,####
        #####==#####
        """;

    /// <summary>
    /// 2-color binary bitmap (only '.' blank background and '#' star-shaped growth)
    /// with 8-point cardinal + diagonal rays on an otherwise blank map.
    /// </summary>
    public const string StarGrowthSubjectAscii = """
        .............
        ......#......
        ......#......
        ...#.###.#...
        ....#####....
        ...#######...
        .###########.
        ...#######...
        ....#####....
        ...#.###.#...
        ......#......
        ......#......
        .............
        """;

    public static Test1RunResult Run(
        SymbolGrid subject,
        bool periodicSubject = true,
        int iterations = 1600,
        int rolloutsPerCandidate = 10,
        int genWidth = 48,
        int genHeight = 24)
    {
        // Step 1: Factor the exact 1x1 drawn subject into contextual tiles (capped <= 64).
        var (tileset, exactAssignment, lockedAdjacency, liftMode) = Factorize1x1Subject(subject, periodicSubject);

        // Step 2: Deterministic exact reconstruction check.
        var (isValid, verifiedAssign, fail) = BitmaskWfc.VerifyExactReconstruction(
            tileset, lockedAdjacency, subject.Cells, subject.Width, subject.Height, periodicSubject);

        if (!isValid || verifiedAssign is null)
            throw new InvalidOperationException($"Exact reconstruction unexpectedly failed at {fail}.");

        // Precompute target 2x2 motif distribution for measuring architectural fidelity.
        var targetMotifs = Evaluator.Extract2x2MotifDistribution(subject.Cells, subject.Width, subject.Height, periodicSubject);

        // Detect which symbol is the dominant "background" symbol (e.g. '#' in quarry, '.' in star-on-blank-map)
        char bgSymbol = subject.Cells
            .GroupBy(c => c)
            .OrderByDescending(g => g.Count())
            .First().Key;

        // Build pinned-center mask for testing seamless outward growth from the exact drawn shape.
        var pinnedCenter = new UInt128[genWidth * genHeight];
        Array.Fill(pinnedCenter, tileset.FullMask);
        int offX = (genWidth - subject.Width) / 2;
        int offY = (genHeight - subject.Height) / 2;
        for (int y = 0; y < subject.Height; y++)
            for (int x = 0; x < subject.Width; x++)
                pinnedCenter[(offY + y) * genWidth + (offX + x)] = UInt128.One << exactAssignment[y * subject.Width + x];

        // Safe relaxation edges (for 3x3 exact mode, keep strict overlap rules so exact star shapes stay intact;
        // for 4-neighbor mode, allow safe base-symbol-compatible relaxations).
        var candidateEdges = liftMode.StartsWith("3x3")
            ? new List<(int A, int Dir, int B)>()
            : BuildRelaxableEdges(tileset, lockedAdjacency, subject, periodicSubject);

        var config = new MapElitesConfig(
            BinsX: 10,
            BinsY: 10,
            MinX: 0.45,
            MaxX: 1.00,
            MinY: 0.05,
            MaxY: 0.70,
            AxisXName: "2x2 Motif Fidelity",
            AxisYName: $"Foreground ('{bgSymbol}'-excluded) Ratio",
            TotalIterations: iterations,
            InitialRandomBatch: Math.Min(256, iterations / 4),
            BatchSize: 128,
            Seed: 1337
        );

        var archive = new MapElitesArchive(config);

        Genome CreateRandom(FastRng rng)
        {
            var weights = new double[tileset.GroupCount];
            for (int g = 0; g < weights.Length; g++)
            {
                double baseW = tileset.DefaultGroupWeights[g];
                weights[g] = Math.Clamp(baseW * Math.Exp(rng.NextGaussian() * 1.1), 0.02, 80.0);
            }

            var adj = (UInt128[])lockedAdjacency.Clone();
            if (candidateEdges.Count > 0)
            {
                double relaxProb = rng.NextDouble() * 0.45;
                foreach (var (a, d, b) in candidateEdges)
                {
                    if (rng.NextDouble() < relaxProb)
                        EnableSymmetric(adj, a, d, b);
                }
            }
            return new Genome(weights, adj);
        }

        Genome Mutate(Genome parent, FastRng rng)
        {
            var child = parent.DeepCopy();
            int mutCount = 1 + rng.NextInt(Math.Max(2, child.GroupWeights.Length / 3));
            for (int m = 0; m < mutCount; m++)
            {
                int g = rng.NextInt(child.GroupWeights.Length);
                child.GroupWeights[g] = Math.Clamp(
                    child.GroupWeights[g] * Math.Exp(rng.NextGaussian() * 0.45),
                    0.02, 80.0);
            }

            if (child.AdjacencyOverride is not null && candidateEdges.Count > 0 && rng.NextDouble() < 0.5)
            {
                int edgeFlips = 1 + rng.NextInt(3);
                for (int e = 0; e < edgeFlips; e++)
                {
                    var (a, d, b) = candidateEdges[rng.NextInt(candidateEdges.Count)];
                    bool currentlyOn = (child.AdjacencyOverride[a * 4 + d] & (UInt128.One << b)) != UInt128.Zero;
                    if (currentlyOn)
                        DisableSymmetricIfUnlocked(child.AdjacencyOverride, lockedAdjacency, a, d, b);
                    else
                        EnableSymmetric(child.AdjacencyOverride, a, d, b);
                }
            }

            return child;
        }

        EvalOutcome Evaluate(Genome genome, WfcWorkspace ws, FastRng rng, ConcurrentDictionary<string, int> hotspots)
        {
            var tileWeights = tileset.ExpandGroupWeights(genome.GroupWeights);
            var adj = genome.AdjacencyOverride ?? lockedAdjacency;

            int pinnedSuccess = 0;
            int freeSuccess = 0;
            int half = Math.Max(2, rolloutsPerCandidate / 2);

            double sumMotif = 0;
            double sumFg = 0;
            double sumEntropy = 0;
            int freeNonBlank = 0;

            var sampleGrids = new List<int[]>(4);
            var sampleLabels = new List<string>(4);

            // Half rollouts: pinned exact target in center, growing outward into 48x24
            for (int r = 0; r < half; r++)
            {
                bool wantSample = sampleGrids.Count < 2;
                var res = BitmaskWfc.Solve(
                    tileset, tileWeights, adj, genWidth, genHeight, ref rng, ws,
                    pinnedMasks: pinnedCenter, periodic: false, copyOutput: wantSample);

                if (res.Succeeded)
                {
                    pinnedSuccess++;
                    sumMotif += Evaluator.MotifCosineSimilarity(targetMotifs, tileset, res.Grid, genWidth, genHeight);
                    sumFg += ComputeForegroundRatio(tileset, res.Grid, bgSymbol);
                    sumEntropy += ComputeSymbolEntropy(tileset, res.Grid);
                    if (wantSample)
                    {
                        sampleGrids.Add(res.Grid);
                        sampleLabels.Add($"Pinned Center Grow #{r + 1}");
                    }
                }
                else if (res.Failure is { } f && f.NeighborTileA >= 0 && f.NeighborTileB >= 0)
                {
                    string key = $"{tileset.Tiles[f.NeighborTileA].Name} --{Dir.Names[f.DirFromA]}--> {tileset.Tiles[f.NeighborTileB].Name}";
                    hotspots.AddOrUpdate(key, 1, (_, v) => v + 1);
                }
            }

            // Half rollouts: unconstrained free collapse on 48x24
            for (int r = 0; r < half; r++)
            {
                bool wantSample = sampleGrids.Count < 4;
                var res = BitmaskWfc.Solve(
                    tileset, tileWeights, adj, genWidth, genHeight, ref rng, ws,
                    pinnedMasks: default, periodic: false, copyOutput: wantSample);

                if (res.Succeeded)
                {
                    freeSuccess++;
                    double fg = ComputeForegroundRatio(tileset, res.Grid, bgSymbol);
                    if (fg >= 0.03 && fg <= 0.92) freeNonBlank++;
                    sumMotif += Evaluator.MotifCosineSimilarity(targetMotifs, tileset, res.Grid, genWidth, genHeight);
                    sumFg += fg;
                    sumEntropy += ComputeSymbolEntropy(tileset, res.Grid);
                    if (wantSample)
                    {
                        sampleGrids.Add(res.Grid);
                        sampleLabels.Add($"Free Collapse #{r + 1} (fg {fg * 100:F1}%)");
                    }
                }
                else if (res.Failure is { } f && f.NeighborTileA >= 0 && f.NeighborTileB >= 0)
                {
                    string key = $"{tileset.Tiles[f.NeighborTileA].Name} --{Dir.Names[f.DirFromA]}--> {tileset.Tiles[f.NeighborTileB].Name}";
                    hotspots.AddOrUpdate(key, 1, (_, v) => v + 1);
                }
            }

            int totalRuns = half * 2;
            int totalSuccess = pinnedSuccess + freeSuccess;
            if (totalSuccess == 0 || pinnedSuccess == 0)
            {
                return new EvalOutcome(false, -1, 0, 0, 1.0, new(), [], null, genWidth, genHeight, []);
            }

            double successRate = (double)totalSuccess / totalRuns;
            double contradictionRate = 1.0 - successRate;
            double avgMotif = sumMotif / totalSuccess;
            double avgFg = sumFg / totalSuccess;
            double avgEntropy = sumEntropy / totalSuccess;
            double freeSproutRate = (double)freeNonBlank / half;

            int extraEdges = CountExtraEdges(adj, lockedAdjacency);
            double edgePenalty = extraEdges * 0.002;

            // Fitness rewards contradiction-free generalization + motif fidelity + actually sprouting shapes on free maps (not all-blank!)
            double fitness = (successRate * 45.0)
                           + (avgMotif * 35.0)
                           + (freeSproutRate * 15.0)
                           + (Math.Min(avgEntropy, 2.0) * 2.5)
                           - edgePenalty;

            var metrics = new Dictionary<string, double>
            {
                ["fitness"] = Math.Round(fitness, 2),
                ["contradiction_pct"] = Math.Round(contradictionRate * 100.0, 1),
                ["pinned_success_pct"] = Math.Round(100.0 * pinnedSuccess / half, 1),
                ["free_success_pct"] = Math.Round(100.0 * freeSuccess / half, 1),
                ["free_sprout_pct"] = Math.Round(freeSproutRate * 100.0, 1),
                ["motif_fidelity"] = Math.Round(avgMotif, 3),
                ["foreground_pct"] = Math.Round(avgFg * 100.0, 1),
                ["extra_relaxed_edges"] = extraEdges
            };

            return new EvalOutcome(
                Valid: true,
                Fitness: fitness,
                BehaviorX: avgMotif,
                BehaviorY: avgFg,
                ContradictionRate: contradictionRate,
                Metrics: metrics,
                SampleGrids: sampleGrids.ToArray(),
                SampleTags: null,
                SampleWidth: genWidth,
                SampleHeight: genHeight,
                SampleLabels: sampleLabels.ToArray()
            );
        }

        archive.Run(CreateRandom, Mutate, Evaluate);

        return new Test1RunResult(subject, tileset, liftMode, isValid, exactAssignment, archive);
    }

    /// <summary>
    /// Factors a 1x1 drawn bitmap into contextual tiles (capped <= 64 for 64-bit bitmask WFC):
    /// Tier 1: Exact 3x3 (8-neighbor) patch lifting — preserves diagonal rays & exact shapes!
    /// Tier 2: Exact 4-neighbor (N,E,S,W) lifting — compact contextual tiles for larger multi-symbol maps.
    /// Tier 3: Coarse wall/open 4-neighbor lifting — fallback for very high-entropy subjects.
    /// </summary>
    private static (Tileset Tileset, int[] Assignment, UInt128[] LockedAdjacency, string LiftMode) Factorize1x1Subject(
        SymbolGrid subject,
        bool periodic)
    {
        int w = subject.Width;
        int h = subject.Height;
        int n = w * h;

        char SymAt(int x, int y)
        {
            if (periodic)
            {
                x = (x + w) % w;
                y = (y + h) % h;
                return subject.Cells[y * w + x];
            }
            if ((uint)x >= (uint)w || (uint)y >= (uint)h) return subject.Cells[0];
            return subject.Cells[y * w + x];
        }

        var sigMap = new Dictionary<string, int>();
        var assign = new int[n];
        var sigCounts = new List<int>();
        var sigBaseSym = new List<char>();

        bool TryLift(int tier)
        {
            sigMap.Clear();
            sigCounts.Clear();
            sigBaseSym.Clear();
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    char c = SymAt(x, y);
                    string sig;
                    if (tier == 1)
                    {
                        // Full 3x3 patch (9 chars row-major)
                        sig = new string([
                            SymAt(x - 1, y - 1), SymAt(x, y - 1), SymAt(x + 1, y - 1),
                            SymAt(x - 1, y),     c,               SymAt(x + 1, y),
                            SymAt(x - 1, y + 1), SymAt(x, y + 1), SymAt(x + 1, y + 1)
                        ]);
                    }
                    else if (tier == 2)
                    {
                        sig = $"{c}:{SymAt(x, y - 1)}{SymAt(x + 1, y)}{SymAt(x, y + 1)}{SymAt(x - 1, y)}";
                    }
                    else
                    {
                        static char Coarse(char ch) => ch == '#' ? '#' : '.';
                        sig = $"{c}:{Coarse(SymAt(x, y - 1))}{Coarse(SymAt(x + 1, y))}{Coarse(SymAt(x, y + 1))}{Coarse(SymAt(x - 1, y))}";
                    }

                    if (!sigMap.TryGetValue(sig, out int id))
                    {
                        id = sigMap.Count;
                        if (id >= 128) return false;
                        sigMap[sig] = id;
                        sigCounts.Add(0);
                        sigBaseSym.Add(c);
                    }
                    sigCounts[id]++;
                    assign[y * w + x] = id;
                }
            }
            return true;
        }

        string liftMode;
        int chosenTier;
        if (TryLift(1)) { chosenTier = 1; liftMode = "3x3 exact 8-neighbor patch"; }
        else if (TryLift(2)) { chosenTier = 2; liftMode = "4-neighbor exact"; }
        else { TryLift(3); chosenTier = 3; liftMode = "4-neighbor coarse"; }

        int tileCount = sigMap.Count;
        var tiles = new TileDef[tileCount];
        var sigById = new string[tileCount];
        foreach (var (sig, id) in sigMap) sigById[id] = sig;

        // Detect dominant background symbol to color foreground cleanly
        char bg = subject.Cells.GroupBy(c => c).OrderByDescending(g => g.Count()).First().Key;

        for (int id = 0; id < tileCount; id++)
        {
            char sym = sigBaseSym[id];
            var (role, color) = StyleForSymbol(sym, bg);
            string s = sigById[id];
            string label = chosenTier == 1
                ? $"{sym}_{id:D2}[{s[..3]}/{s[3..6]}/{s[6..9]}]"
                : $"{sym}_{id:D2}({s[2..]})";

            string[] sockets = chosenTier == 1
                ? [s[1].ToString(), s[5].ToString(), s[7].ToString(), s[3].ToString()]
                : [s[2].ToString(), s[3].ToString(), s[4].ToString(), s[5].ToString()];

            tiles[id] = new TileDef(
                Id: id,
                Name: label,
                Glyph: sym,
                BaseSymbol: sym,
                Color: color,
                Role: role,
                WeightGroup: id,
                WeightGroupName: label,
                DefaultWeight: Math.Max(0.5, sigCounts[id]),
                Sockets: sockets
            );
        }

        var adj = new UInt128[tileCount * 4];
        if (chosenTier == 1)
        {
            // For 3x3 exact patches, two patches A and B are legal neighbors in direction d
            // iff their 2x3 or 3x2 overlapping region matches identically!
            for (int a = 0; a < tileCount; a++)
            {
                string pa = sigById[a];
                for (int b = 0; b < tileCount; b++)
                {
                    string pb = sigById[b];
                    // North: A's top 2 rows (0..5) == B's bottom 2 rows (3..8)
                    if (pa[0] == pb[3] && pa[1] == pb[4] && pa[2] == pb[5] &&
                        pa[3] == pb[6] && pa[4] == pb[7] && pa[5] == pb[8])
                        EnableSymmetric(adj, a, Dir.North, b);

                    // East: A's right 2 cols (1,2, 4,5, 7,8) == B's left 2 cols (0,1, 3,4, 6,7)
                    if (pa[1] == pb[0] && pa[2] == pb[1] &&
                        pa[4] == pb[3] && pa[5] == pb[4] &&
                        pa[7] == pb[6] && pa[8] == pb[7])
                        EnableSymmetric(adj, a, Dir.East, b);
                }
            }
        }
        else
        {
            // Extract exact observed adjacencies from the drawn subject
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int a = assign[y * w + x];
                    for (int d = 0; d < 4; d++)
                    {
                        int nx = x + Dir.Dx[d];
                        int ny = y + Dir.Dy[d];
                        if (periodic) { nx = (nx + w) % w; ny = (ny + h) % h; }
                        else if ((uint)nx >= (uint)w || (uint)ny >= (uint)h) continue;
                        int b = assign[ny * w + nx];
                        EnableSymmetric(adj, a, d, b);
                    }
                }
            }
        }

        var tileset = new Tileset($"recombined_{subject.Name}", tiles, adj);
        return (tileset, assign, adj, liftMode);
    }

    private static List<(int A, int Dir, int B)> BuildRelaxableEdges(
        Tileset tileset,
        UInt128[] lockedAdj,
        SymbolGrid subject,
        bool periodic)
    {
        var allowedSymPairs = new HashSet<(char, int, char)>();
        int w = subject.Width, h = subject.Height;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                char a = subject.Cells[y * w + x];
                for (int d = 0; d < 4; d++)
                {
                    int nx = x + Dir.Dx[d];
                    int ny = y + Dir.Dy[d];
                    if (periodic) { nx = (nx + w) % w; ny = (ny + h) % h; }
                    else if ((uint)nx >= (uint)w || (uint)ny >= (uint)h) continue;
                    char b = subject.Cells[ny * w + nx];
                    allowedSymPairs.Add((a, d, b));
                }
            }
        }

        var list = new List<(int, int, int)>();
        for (int a = 0; a < tileset.Count; a++)
        {
            for (int d = 0; d < 2; d++)
            {
                for (int b = 0; b < tileset.Count; b++)
                {
                    if ((lockedAdj[a * 4 + d] & (UInt128.One << b)) != UInt128.Zero) continue;
                    if (allowedSymPairs.Contains((tileset.Tiles[a].BaseSymbol, d, tileset.Tiles[b].BaseSymbol)) &&
                        tileset.Tiles[a].Sockets[d][0] == tileset.Tiles[b].BaseSymbol &&
                        tileset.Tiles[b].Sockets[Dir.Opposite[d]][0] == tileset.Tiles[a].BaseSymbol)
                    {
                        list.Add((a, d, b));
                    }
                }
            }
        }
        return list;
    }

    private static void EnableSymmetric(UInt128[] adj, int a, int d, int b)
    {
        adj[a * 4 + d] |= UInt128.One << b;
        adj[b * 4 + Dir.Opposite[d]] |= UInt128.One << a;
    }

    private static void DisableSymmetricIfUnlocked(UInt128[] adj, UInt128[] locked, int a, int d, int b)
    {
        if ((locked[a * 4 + d] & (UInt128.One << b)) != UInt128.Zero) return;
        adj[a * 4 + d] &= ~(UInt128.One << b);
        adj[b * 4 + Dir.Opposite[d]] &= ~(UInt128.One << a);
    }

    private static int CountExtraEdges(UInt128[] adj, UInt128[] locked)
    {
        int extra = 0;
        for (int i = 0; i < adj.Length; i++)
            extra += BitmaskWfc.PopCount(adj[i] & ~locked[i]);
        return extra / 2;
    }

    private static double ComputeForegroundRatio(Tileset ts, int[] grid, char bgSymbol)
    {
        int fg = 0;
        for (int i = 0; i < grid.Length; i++)
            if (ts.Tiles[grid[i]].BaseSymbol != bgSymbol) fg++;
        return (double)fg / grid.Length;
    }

    private static double ComputeSymbolEntropy(Tileset ts, int[] grid)
    {
        Span<int> counts = stackalloc int[128];
        for (int i = 0; i < grid.Length; i++)
        {
            char c = ts.Tiles[grid[i]].BaseSymbol;
            if (c < 128) counts[c]++;
        }
        double h = 0;
        double n = grid.Length;
        for (int c = 0; c < 128; c++)
        {
            if (counts[c] == 0) continue;
            double p = counts[c] / n;
            h -= p * Math.Log2(p);
        }
        return h;
    }

    private static (TileRole Role, string Color) StyleForSymbol(char sym, char bgSymbol)
    {
        if (bgSymbol == '.' && sym == '#')
            return (TileRole.Ramp, "#e9c46a"); // glowing star growth on dark blank map
        if (bgSymbol == '.' && sym == '.')
            return (TileRole.Floor, "#16202a");

        return sym switch
        {
            '#' => (TileRole.Rock, "#3b3530"),
            ',' => (TileRole.Floor, "#8c7b65"),
            '.' => (TileRole.Floor, "#d6b87c"),
            '^' => (TileRole.Ramp, "#e07a3d"),
            '=' => (TileRole.Hall, "#4ea89b"),
            '+' => (TileRole.Door, "#e9c46a"),
            _ => (TileRole.Floor, "#a89f91")
        };
    }
}
