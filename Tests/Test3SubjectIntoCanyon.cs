using System.Collections.Concurrent;
using WfrQud.Core;

namespace WfrQud.Tests;

public sealed record SubjectCanyonRunResult(
    SymbolGrid Subject,
    Tileset Tileset,
    bool ExactReconstructionValid,
    CanyonMask[] Canyons,
    int MinRoomArea,
    int MaxRoomArea,
    MapElitesArchive Archive
);

/// <summary>
/// Wave Function Recombination -> Real Caves of Qud Canyons (with full 8-way D4 symmetry!).
/// Extracts every 4-neighbor contextual tile from your hand-drawn 1x1 bitmap across all 8
/// rotations & reflections (grouped by canonical symmetry class so MAP-Elites tunes ~22 clean dials),
/// proves 100% exact reconstruction, pins the unbreachable cliff shell, and carves directly into
/// real Qud 80x25 canyon host masks.
/// </summary>
public static class Test3SubjectIntoCanyon
{
    public static SubjectCanyonRunResult Run(
        SymbolGrid subject,
        CanyonMask[] canyons,
        int minRoomArea = 9,
        int maxRoomArea = 45,
        int iterations = 4000,
        int seedsPerCanyon = 2)
    {
        var (tileset, lockedAdj) = FactorizeSubjectWithD4AndCanyonAir(subject);

        var (isValid, _, fail) = BitmaskWfc.VerifyExactReconstruction(
            tileset, lockedAdj, subject.Cells, subject.Width, subject.Height, periodic: true);
        if (!isValid)
            throw new InvalidOperationException($"Subject exact reconstruction failed at {fail}");

        UInt128 rockMask = tileset.MaskForBaseSymbol('#');
        UInt128 airMask = tileset.MaskForRole(TileRole.Air);
        int airGroup = tileset.GroupCount - 1;
        var canyonPins = canyons.Select(c => c.BuildPinMasks(tileset, rockMask, airMask)).ToArray();

        int tunableGroups = tileset.GroupCount - 1;

        var config = new MapElitesConfig(
            BinsX: 12,
            BinsY: 12,
            MinX: 15.0,
            MaxX: 85.0,
            MinY: 0.0,
            MaxY: 18.0,
            AxisXName: "Primary Mesa Coverage (%)",
            AxisYName: $"Connected Rooms in [{minRoomArea}..{maxRoomArea}]",
            TotalIterations: iterations,
            InitialRandomBatch: Math.Min(320, iterations / 4),
            BatchSize: 160,
            Seed: 4242
        );

        var archive = new MapElitesArchive(config);

        Genome CreateRandom(FastRng rng)
        {
            var w = new double[tileset.GroupCount];
            for (int g = 0; g < tunableGroups; g++)
            {
                double baseW = tileset.DefaultGroupWeights[g];
                w[g] = Math.Clamp(baseW * Math.Exp(rng.NextGaussian() * 1.25), 0.02, 80.0);
            }
            w[airGroup] = 0.0;
            return new Genome(w);
        }

        Genome Mutate(Genome parent, FastRng rng)
        {
            var child = parent.DeepCopy();
            int mutCount = 1 + rng.NextInt(Math.Max(3, tunableGroups / 4));
            for (int m = 0; m < mutCount; m++)
            {
                int g = rng.NextInt(tunableGroups);
                child.GroupWeights[g] = Math.Clamp(
                    child.GroupWeights[g] * Math.Exp(rng.NextGaussian() * 0.45),
                    0.02, 80.0);
            }
            child.GroupWeights[airGroup] = 0.0;
            return child;
        }

        EvalOutcome Evaluate(Genome genome, WfcWorkspace ws, FastRng rng, ConcurrentDictionary<string, int> hotspots)
        {
            var tileWeights = tileset.ExpandGroupWeights(genome.GroupWeights);
            var adj = lockedAdj;
            int totalRollouts = canyons.Length * seedsPerCanyon;
            int successes = 0;
            int totalBreaches = 0;

            double sumCov = 0, sumConnRooms = 0, sumTotalRooms = 0, sumOversized = 0;
            double sumAvgArea = 0, sumHall = 0, sumConn = 0, sumLoops = 0, sumDead = 0;

            var sampleGrids = new List<int[]>(3);
            var sampleTags = new List<byte[]>(3);
            var sampleLabels = new List<string>(3);

            for (int c = 0; c < canyons.Length; c++)
            {
                var mask = canyons[c];
                var pins = canyonPins[c];

                for (int s = 0; s < seedsPerCanyon; s++)
                {
                    bool capture = s == 0 && sampleGrids.Count < 3;
                    var res = BitmaskWfc.Solve(
                        tileset, tileWeights, adj, mask.Width, mask.Height, ref rng, ws,
                        pinnedMasks: pins, periodic: false, copyOutput: capture);

                    if (!res.Succeeded)
                    {
                        if (res.Failure is { } f && f.NeighborTileA >= 0 && f.NeighborTileB >= 0)
                        {
                            string key = $"{tileset.Tiles[f.NeighborTileA].Name} --{Dir.Names[f.DirFromA]}--> {tileset.Tiles[f.NeighborTileB].Name}";
                            hotspots.AddOrUpdate(key, 1, (_, v) => v + 1);
                        }
                        continue;
                    }

                    successes++;
                    var st = Evaluator.AnalyzeCanyonCarving(tileset, res.Grid, mask, minRoomArea, maxRoomArea, ws: ws, captureCellTags: capture);
                    totalBreaches += st.Breaches;
                    sumCov += st.CoveragePct;
                    sumConnRooms += st.ConnectedRoomsInRange;
                    sumTotalRooms += st.TotalRooms;
                    sumOversized += st.OversizedRooms;
                    sumAvgArea += st.AvgRoomArea;
                    sumHall += st.HallwayRatio;
                    sumConn += st.LargestComponentRatio;
                    sumLoops += st.MultiEntranceRoomRatio;
                    sumDead += st.DeadEndRatio;

                    if (capture)
                    {
                        sampleGrids.Add(res.Grid);
                        sampleTags.Add(st.CellTags);
                        sampleLabels.Add($"{mask.Name} | mesa cov {st.CoveragePct:F0}% | {st.ConnectedRoomsInRange}/{st.TotalRooms} conn rooms | hall {st.HallwayRatio * 100:F0}% | conn {st.LargestComponentRatio * 100:F0}%");
                    }
                }
            }

            if (successes == 0 || totalBreaches > 0)
                return new EvalOutcome(false, -1, 0, 0, 1.0, new(), [], null, canyons[0].Width, canyons[0].Height, []);

            double succRate = (double)successes / totalRollouts;
            double avgCov = sumCov / successes;
            double avgConnRooms = sumConnRooms / successes;
            double avgTotalRooms = sumTotalRooms / successes;
            double avgOversized = sumOversized / successes;
            double avgArea = sumAvgArea / successes;
            double avgHall = sumHall / successes;
            double avgConn = sumConn / successes;
            double avgLoops = sumLoops / successes;
            double avgDead = sumDead / successes;

            double inRangePrec = avgTotalRooms > 0 ? (avgConnRooms / avgTotalRooms) : 0.0;
            double hallSweet = 1.0 - Math.Min(1.0, Math.Abs(avgHall - 0.25) / 0.30);

            double fitness = (succRate * 32.0)
                           + (avgConn * 28.0)
                           + (avgLoops * 16.0)
                           + (inRangePrec * 14.0)
                           + (hallSweet * 12.0)
                           - (avgDead * 20.0)
                           - (avgOversized * 4.0);

            var metrics = new Dictionary<string, double>
            {
                ["warren_score"] = Math.Round(fitness, 2),
                ["breaches"] = totalBreaches,
                ["contradiction_pct"] = Math.Round((1.0 - succRate) * 100.0, 1),
                ["mesa_coverage_pct"] = Math.Round(avgCov, 1),
                ["conn_rooms_in_range"] = Math.Round(avgConnRooms, 1),
                ["total_rooms"] = Math.Round(avgTotalRooms, 1),
                ["avg_room_area"] = Math.Round(avgArea, 1),
                ["loop_rooms_pct"] = Math.Round(avgLoops * 100.0, 1),
                ["dead_end_pct"] = Math.Round(avgDead * 100.0, 1),
                ["hallway_pct"] = Math.Round(avgHall * 100.0, 1),
                ["connectivity_pct"] = Math.Round(avgConn * 100.0, 1)
            };

            return new EvalOutcome(
                Valid: true,
                Fitness: fitness,
                BehaviorX: avgCov,
                BehaviorY: avgConnRooms,
                ContradictionRate: 1.0 - succRate,
                Metrics: metrics,
                SampleGrids: sampleGrids.ToArray(),
                SampleTags: sampleTags.ToArray(),
                SampleWidth: canyons[0].Width,
                SampleHeight: canyons[0].Height,
                SampleLabels: sampleLabels.ToArray()
            );
        }

        archive.Run(CreateRandom, Mutate, Evaluate);

        return new SubjectCanyonRunResult(subject, tileset, isValid, canyons, minRoomArea, maxRoomArea, archive);
    }

    private static (Tileset Tileset, UInt128[] Adjacency) FactorizeSubjectWithD4AndCanyonAir(SymbolGrid subject)
    {
        // Build all 8 dihedral transformations (4 rotations x 2 reflections) of the subject grid
        var variants = BuildD4Variants(subject);

        var sigMap = new Dictionary<string, int>();
        var counts = new List<int>();
        var baseSyms = new List<char>();
        var canonMap = new Dictionary<string, int>();
        var tileCanonGroup = new List<int>();
        var canonNames = new List<string>();

        static string CanonicalSig(char c, char n, char e, char s, char w)
        {
            string[] all =
            [
                $"{c}:{n}{e}{s}{w}", $"{c}:{w}{n}{e}{s}", $"{c}:{s}{w}{n}{e}", $"{c}:{e}{s}{w}{n}",
                $"{c}:{n}{w}{s}{e}", $"{c}:{e}{n}{w}{s}", $"{c}:{s}{e}{n}{w}", $"{c}:{w}{s}{e}{n}"
            ];
            return all.Min(StringComparer.Ordinal)!;
        }

        var variantAssigns = new List<(int W, int H, int[] Assign)>(8);

        foreach (var (vw, vh, cells) in variants)
        {
            char At(int x, int y) => cells[((y + vh) % vh) * vw + ((x + vw) % vw)];
            var assign = new int[vw * vh];

            for (int y = 0; y < vh; y++)
            {
                for (int x = 0; x < vw; x++)
                {
                    char c = At(x, y);
                    char sn = At(x, y - 1), se = At(x + 1, y), ss = At(x, y + 1), sw = At(x - 1, y);
                    string sig = $"{c}:{sn}{se}{ss}{sw}";
                    if (!sigMap.TryGetValue(sig, out int id))
                    {
                        id = sigMap.Count;
                        if (id >= 127)
                            throw new InvalidOperationException("D4-symmetrized subject exceeded 127 contextual tiles.");
                        sigMap[sig] = id;
                        counts.Add(0);
                        baseSyms.Add(c);

                        string canon = CanonicalSig(c, sn, se, ss, sw);
                        if (!canonMap.TryGetValue(canon, out int gid))
                        {
                            gid = canonMap.Count;
                            canonMap[canon] = gid;
                            canonNames.Add(canon);
                        }
                        tileCanonGroup.Add(gid);
                    }
                    counts[id]++;
                    assign[y * vw + x] = id;
                }
            }
            variantAssigns.Add((vw, vh, assign));
        }

        int n = sigMap.Count;
        int totalTiles = n + 1;
        int airId = n;
        int airGroup = canonMap.Count;

        var sigById = new string[n];
        foreach (var (s, id) in sigMap) sigById[id] = s;

        var tiles = new TileDef[totalTiles];
        for (int id = 0; id < n; id++)
        {
            char sym = baseSyms[id];
            string s = sigById[id];
            var (role, col) = sym switch
            {
                '#' => (TileRole.Rock, "#332e2a"),
                '.' => (TileRole.Floor, "#d4b475"),
                '=' => (TileRole.Hall, "#4ca69a"),
                _ => (TileRole.Floor, "#a89f91")
            };
            int gid = tileCanonGroup[id];
            tiles[id] = new TileDef(
                Id: id,
                Name: $"{sym}_{id:D2}({s[2..]})",
                Glyph: sym,
                BaseSymbol: sym,
                Color: col,
                Role: role,
                WeightGroup: gid,
                WeightGroupName: canonNames[gid],
                DefaultWeight: Math.Max(0.5, counts[id] / 8.0),
                Sockets: [s[2].ToString(), s[3].ToString(), s[4].ToString(), s[5].ToString()]
            );
        }

        tiles[airId] = new TileDef(
            Id: airId,
            Name: "CanyonAir",
            Glyph: ' ',
            BaseSymbol: ' ',
            Color: "#141b22",
            Role: TileRole.Air,
            WeightGroup: airGroup,
            WeightGroupName: "CanyonAir_PinnedOnly",
            DefaultWeight: 0.0,
            Sockets: ["#", "#", "#", "#"]
        );

        // Extract exact adjacencies across all 8 D4 variants + allow any D4-compatible socket match
        // whose base-symbol pair occurred in the subject (gives smooth, low-contradiction hallways!)
        var adj = new UInt128[totalTiles * 4];
        foreach (var (vw, vh, assign) in variantAssigns)
        {
            for (int y = 0; y < vh; y++)
            {
                for (int x = 0; x < vw; x++)
                {
                    int a = assign[y * vw + x];
                    for (int d = 0; d < 4; d++)
                    {
                        int nx = (x + Dir.Dx[d] + vw) % vw;
                        int ny = (y + Dir.Dy[d] + vh) % vh;
                        int b = assign[ny * vw + nx];
                        EnableSymmetric(adj, a, d, b);
                    }
                }
            }
        }

        // Also allow any two contextual tiles whose facing 4-neighbor sockets agree directly
        // (e.g. A expects '=' to its East AND B is '=' expecting A's base symbol to its West)
        for (int a = 0; a < n; a++)
        {
            for (int d = 0; d < 2; d++)
            {
                int opp = Dir.Opposite[d];
                for (int b = 0; b < n; b++)
                {
                    if (tiles[a].Sockets[d][0] == tiles[b].BaseSymbol &&
                        tiles[b].Sockets[opp][0] == tiles[a].BaseSymbol)
                    {
                        EnableSymmetric(adj, a, d, b);
                    }
                }
            }
        }

        // CanyonAir touches CanyonAir or any '#' rock tile whose side facing CanyonAir is '#'
        for (int d = 0; d < 4; d++)
        {
            EnableSymmetric(adj, airId, d, airId);
            int opp = Dir.Opposite[d];
            for (int t = 0; t < n; t++)
                if (tiles[t].BaseSymbol == '#' && tiles[t].Sockets[opp] == "#")
                    EnableSymmetric(adj, airId, d, t);
        }

        var ts = new Tileset($"recombined_d4_{subject.Name}", tiles, adj);
        return (ts, adj);
    }

    private static List<(int W, int H, char[] Cells)> BuildD4Variants(SymbolGrid s)
    {
        var list = new List<(int, int, char[])>(8);
        int w = s.Width, h = s.Height;
        var cur = (char[])s.Cells.Clone();

        for (int rot = 0; rot < 4; rot++)
        {
            list.Add((w, h, cur));

            // Horizontal mirror
            var mir = new char[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    mir[y * w + (w - 1 - x)] = cur[y * w + x];
            list.Add((w, h, mir));

            // Rotate 90 deg CW
            var next = new char[w * h];
            int nw = h, nh = w;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    next[x * nw + (nw - 1 - y)] = cur[y * w + x];
            cur = next;
            w = nw;
            h = nh;
        }
        return list;
    }

    private static void EnableSymmetric(UInt128[] adj, int a, int d, int b)
    {
        adj[a * 4 + d] |= UInt128.One << b;
        adj[b * 4 + Dir.Opposite[d]] |= UInt128.One << a;
    }
}
