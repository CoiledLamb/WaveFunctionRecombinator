using System.Collections.Concurrent;
using WfrQud.Core;

namespace WfrQud.Tests;

public sealed record Test2RunResult(
    Tileset Tileset,
    CanyonMask[] Canyons,
    int MinRoomArea,
    int MaxRoomArea,
    MapElitesArchive Archive
);

/// <summary>
/// Test 2: Canyon Rock-Carving & Room-Size-Range Packing.
/// Takes procedural Caves of Qud 80x25 canyon masks, pre-pins the cliff shell so breaches are
/// mathematically impossible, and runs 32-thread MAP-Elites across 12 symmetry-grouped WFC dials
/// to maximize rock coverage and room count within [MinRoomArea, MaxRoomArea] with high connectivity.
/// </summary>
public static class Test2CanyonCarving
{
    public static Tileset BuildQuarryWarrenTileset()
    {
        var tiles = new List<TileDef>();

        void Add(string name, char glyph, char baseSym, string color, TileRole role, int group, string groupName, double w, string n, string e, string s, string wSock)
        {
            tiles.Add(new TileDef(
                Id: tiles.Count,
                Name: name,
                Glyph: glyph,
                BaseSymbol: baseSym,
                Color: color,
                Role: role,
                WeightGroup: group,
                WeightGroupName: groupName,
                DefaultWeight: w,
                Sockets: [n, e, s, wSock]
            ));
        }

        // Socket algebra:
        // "R" = Solid rock interface (cliff shell pinned to SolidRock (R,R,R,R) -> zero breaches!)
        // "O" = Open chamber floor interface (rooms are >= 2x2 by construction, support L/T rock-hugging shapes!)
        // "H" = 1-tile-wide warren hallway interface

        // Group 0: Solid Rock
        Add("SolidRock", '#', '#', "#332e2a", TileRole.Rock, 0, "SolidRock", 6.0, "R", "R", "R", "R");

        // Group 1: Room Interior Floor
        Add("RoomFloor", '.', '.', "#d4b475", TileRole.Floor, 1, "RoomFloor", 3.0, "O", "O", "O", "O");

        // Group 2: Room Support Pillar (same sockets as RoomFloor)
        Add("RoomPillar", 'o', '.', "#9b8359", TileRole.Pillar, 2, "RoomPillar", 0.2, "O", "O", "O", "O");

        // Group 3: Room Straight Edges (4 rotations)
        Add("RoomEdgeN", '.', '.', "#c7a667", TileRole.Floor, 3, "RoomEdge", 2.0, "R", "O", "O", "O");
        Add("RoomEdgeE", '.', '.', "#c7a667", TileRole.Floor, 3, "RoomEdge", 2.0, "O", "R", "O", "O");
        Add("RoomEdgeS", '.', '.', "#c7a667", TileRole.Floor, 3, "RoomEdge", 2.0, "O", "O", "R", "O");
        Add("RoomEdgeW", '.', '.', "#c7a667", TileRole.Floor, 3, "RoomEdge", 2.0, "O", "O", "O", "R");

        // Group 4: Room Outer Corners (4 rotations)
        Add("RoomCornerNW", '.', '.', "#ba985a", TileRole.Floor, 4, "RoomCorner", 2.5, "R", "O", "O", "R");
        Add("RoomCornerNE", '.', '.', "#ba985a", TileRole.Floor, 4, "RoomCorner", 2.5, "R", "R", "O", "O");
        Add("RoomCornerSE", '.', '.', "#ba985a", TileRole.Floor, 4, "RoomCorner", 2.5, "O", "R", "R", "O");
        Add("RoomCornerSW", '.', '.', "#ba985a", TileRole.Floor, 4, "RoomCorner", 2.5, "O", "O", "R", "R");

        // Group 5: Hallway Straights
        Add("HallH", '=', '=', "#4ca69a", TileRole.Hall, 5, "HallStraight", 2.2, "R", "H", "R", "H");
        Add("HallV", '|', '=', "#4ca69a", TileRole.Hall, 5, "HallStraight", 2.2, "H", "R", "H", "R");

        // Group 6: Hallway 90-deg Turns
        Add("HallTurnNE", '+', '=', "#4ca69a", TileRole.Hall, 6, "HallTurn", 1.8, "H", "H", "R", "R");
        Add("HallTurnSE", '+', '=', "#4ca69a", TileRole.Hall, 6, "HallTurn", 1.8, "R", "H", "H", "R");
        Add("HallTurnSW", '+', '=', "#4ca69a", TileRole.Hall, 6, "HallTurn", 1.8, "R", "R", "H", "H");
        Add("HallTurnNW", '+', '=', "#4ca69a", TileRole.Hall, 6, "HallTurn", 1.8, "H", "R", "R", "H");

        // Group 7: Hallway T-Junctions
        Add("HallTN", '+', '=', "#3e9186", TileRole.Hall, 7, "HallT", 1.0, "H", "H", "R", "H");
        Add("HallTE", '+', '=', "#3e9186", TileRole.Hall, 7, "HallT", 1.0, "H", "H", "H", "R");
        Add("HallTS", '+', '=', "#3e9186", TileRole.Hall, 7, "HallT", 1.0, "R", "H", "H", "H");
        Add("HallTW", '+', '=', "#3e9186", TileRole.Hall, 7, "HallT", 1.0, "H", "R", "H", "H");

        // Group 8: Hallway Cross
        Add("HallCross", '+', '=', "#347d73", TileRole.Hall, 8, "HallCross", 0.5, "H", "H", "H", "H");

        // Group 9: Hallway Dead-End Shafts
        Add("HallEndN", ':', '=', "#66b5aa", TileRole.Hall, 9, "HallEnd", 0.4, "H", "R", "R", "R");
        Add("HallEndE", ':', '=', "#66b5aa", TileRole.Hall, 9, "HallEnd", 0.4, "R", "H", "R", "R");
        Add("HallEndS", ':', '=', "#66b5aa", TileRole.Hall, 9, "HallEnd", 0.4, "R", "R", "H", "R");
        Add("HallEndW", ':', '=', "#66b5aa", TileRole.Hall, 9, "HallEnd", 0.4, "R", "R", "R", "H");

        // Group 10: Room Edge Doorways (connects room edge cleanly to a hallway)
        Add("RoomDoorN", 'D', '+', "#e38f44", TileRole.Door, 10, "RoomDoor", 1.6, "H", "O", "O", "O");
        Add("RoomDoorE", 'D', '+', "#e38f44", TileRole.Door, 10, "RoomDoor", 1.6, "O", "H", "O", "O");
        Add("RoomDoorS", 'D', '+', "#e38f44", TileRole.Door, 10, "RoomDoor", 1.6, "O", "O", "H", "O");
        Add("RoomDoorW", 'D', '+', "#e38f44", TileRole.Door, 10, "RoomDoor", 1.6, "O", "O", "O", "H");

        // Group 11: Room Corner Doorways (lets hallways enter right at tight rock corners!)
        Add("CornerDoorNW_N", 'D', '+', "#e38f44", TileRole.Door, 11, "RoomCornerDoor", 1.4, "H", "O", "O", "R");
        Add("CornerDoorNW_W", 'D', '+', "#e38f44", TileRole.Door, 11, "RoomCornerDoor", 1.4, "R", "O", "O", "H");
        Add("CornerDoorNE_N", 'D', '+', "#e38f44", TileRole.Door, 11, "RoomCornerDoor", 1.4, "H", "R", "O", "O");
        Add("CornerDoorNE_E", 'D', '+', "#e38f44", TileRole.Door, 11, "RoomCornerDoor", 1.4, "R", "H", "O", "O");
        Add("CornerDoorSE_S", 'D', '+', "#e38f44", TileRole.Door, 11, "RoomCornerDoor", 1.4, "O", "R", "H", "O");
        Add("CornerDoorSE_E", 'D', '+', "#e38f44", TileRole.Door, 11, "RoomCornerDoor", 1.4, "O", "H", "R", "O");
        Add("CornerDoorSW_S", 'D', '+', "#e38f44", TileRole.Door, 11, "RoomCornerDoor", 1.4, "O", "O", "H", "R");
        Add("CornerDoorSW_W", 'D', '+', "#e38f44", TileRole.Door, 11, "RoomCornerDoor", 1.4, "O", "O", "R", "H");

        // Group 12: Canyon Open Air (weight 0 so WFC never places it inside carvable rock; only used on Air pins)
        Add("CanyonAir", ' ', ' ', "#141b22", TileRole.Air, 12, "CanyonAir_PinnedOnly", 0.0, "R", "R", "R", "R");

        var ts = Tileset.FromSockets("qud_quarry_warrens_v1", tiles.ToArray());

        // 1) Strict Qud 1x1 rock-wall separation: any carved tile's "R" (Rock) edge MUST touch
        //    actual SolidRock (#), never another carved tile's "R" edge. This guarantees >= 1 full
        //    rock tile between parallel hallways and separate rooms, killing parallel :::: packing.
        // 2) Prevent 2x2 hallway blobs: forbid turns/T-junctions/crosses from touching directly.
        // 3) Prevent doorway spam & 1-tile door alcoves: forbid doors touching doors/HallEnd,
        //    and forbid HallEnd touching HallEnd (no isolated 2-tile :: capsules).
        UInt128 rockOnlyMask = ts.MaskForRole(TileRole.Rock);
        UInt128 junctionMask = UInt128.Zero;
        UInt128 doorMask = UInt128.Zero;
        UInt128 hallEndMask = UInt128.Zero;
        for (int i = 0; i < ts.Count; i++)
        {
            if (ts.Tiles[i].WeightGroup is 6 or 7 or 8) junctionMask |= UInt128.One << i;
            if (ts.Tiles[i].WeightGroup is 10 or 11) doorMask |= UInt128.One << i;
            if (ts.Tiles[i].WeightGroup == 9) hallEndMask |= UInt128.One << i;
        }

        for (int i = 0; i < ts.Count; i++)
        {
            var role = ts.Tiles[i].Role;
            if (role is not TileRole.Rock and not TileRole.Air)
            {
                for (int d = 0; d < 4; d++)
                    if (ts.Tiles[i].Sockets[d] == "R")
                        ts.Adjacency[i * 4 + d] &= rockOnlyMask;
            }

            if (((UInt128.One << i) & junctionMask) != UInt128.Zero)
                for (int d = 0; d < 4; d++)
                    ts.Adjacency[i * 4 + d] &= ~junctionMask;

            if (((UInt128.One << i) & doorMask) != UInt128.Zero)
                for (int d = 0; d < 4; d++)
                    ts.Adjacency[i * 4 + d] &= ~(doorMask | hallEndMask);

            if (((UInt128.One << i) & hallEndMask) != UInt128.Zero)
                for (int d = 0; d < 4; d++)
                    ts.Adjacency[i * 4 + d] &= ~(doorMask | hallEndMask);
        }

        return ts;
    }

    public static Test2RunResult Run(
        CanyonMask[] canyons,
        int minRoomArea = 9,
        int maxRoomArea = 40,
        int iterations = 2400,
        int seedsPerCanyon = 2)
    {
        var tileset = BuildQuarryWarrenTileset();
        UInt128 rockMask = tileset.MaskForRole(TileRole.Rock);
        UInt128 airMask = tileset.MaskForRole(TileRole.Air);

        // Prebuild pinned masks for every canyon in the evaluation suite
        var canyonPins = canyons.Select(c => c.BuildPinMasks(tileset, rockMask, airMask)).ToArray();

        // Active tunable groups are 0..11 (group 12 is CanyonAir pinned-only = 0.0)
        const int tunableGroups = 12;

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
            Seed: 2026
        );

        var archive = new MapElitesArchive(config);

        Genome CreateRandom(FastRng rng)
        {
            var w = new double[tileset.GroupCount];
            for (int g = 0; g < tunableGroups; g++)
            {
                // Log-uniform sampling across [0.02, 40] + occasional zeroing of optional groups (pillar, cross, dead-end)
                if ((g is 2 or 8 or 9) && rng.NextDouble() < 0.25)
                    w[g] = 0.0;
                else
                    w[g] = Math.Exp(-3.5 + rng.NextDouble() * 7.2);
            }
            w[12] = 0.0; // CanyonAir always 0 inside carvable space
            return new Genome(w);
        }

        Genome Mutate(Genome parent, FastRng rng)
        {
            var child = parent.DeepCopy();
            int count = 1 + rng.NextInt(4);
            for (int m = 0; m < count; m++)
            {
                int g = rng.NextInt(tunableGroups);
                if (child.GroupWeights[g] <= 1e-9)
                {
                    child.GroupWeights[g] = Math.Exp(-2.0 + rng.NextDouble() * 3.0);
                }
                else if ((g is 2 or 8 or 9) && rng.NextDouble() < 0.08)
                {
                    child.GroupWeights[g] = 0.0;
                }
                else
                {
                    child.GroupWeights[g] = Math.Clamp(
                        child.GroupWeights[g] * Math.Exp(rng.NextGaussian() * 0.5),
                        0.01, 60.0);
                }
            }
            child.GroupWeights[12] = 0.0;
            return child;
        }

        EvalOutcome Evaluate(Genome genome, WfcWorkspace ws, FastRng rng, ConcurrentDictionary<string, int> hotspots)
        {
            var tileWeights = tileset.ExpandGroupWeights(genome.GroupWeights);
            int totalRollouts = canyons.Length * seedsPerCanyon;
            int successes = 0;
            int totalBreaches = 0;

            double sumCoverage = 0;
            double sumRoomsInRange = 0;
            double sumConnectedInRange = 0;
            double sumMultiEntrance = 0;
            double sumDeadEnd = 0;
            double sumTotalRooms = 0;
            double sumOversized = 0;
            double sumAvgArea = 0;
            double sumHallRatio = 0;
            double sumConnectivity = 0;

            var sampleGrids = new List<int[]>(3);
            var sampleTags = new List<byte[]>(3);
            var sampleLabels = new List<string>(3);

            for (int c = 0; c < canyons.Length; c++)
            {
                var mask = canyons[c];
                var pins = canyonPins[c];

                for (int s = 0; s < seedsPerCanyon; s++)
                {
                    bool captureSample = s == 0 && sampleGrids.Count < 3;
                    var res = BitmaskWfc.Solve(
                        tileset, tileWeights, tileset.Adjacency,
                        mask.Width, mask.Height, ref rng, ws,
                        pinnedMasks: pins, periodic: false, copyOutput: captureSample);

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
                    var stats = Evaluator.AnalyzeCanyonCarving(
                        tileset, res.Grid, mask, minRoomArea, maxRoomArea, ws: ws, captureCellTags: captureSample);

                    totalBreaches += stats.Breaches;
                    sumCoverage += stats.CoveragePct;
                    sumRoomsInRange += stats.RoomsInRange;
                    sumConnectedInRange += stats.ConnectedRoomsInRange;
                    sumMultiEntrance += stats.MultiEntranceRoomRatio;
                    sumDeadEnd += stats.DeadEndRatio;
                    sumTotalRooms += stats.TotalRooms;
                    sumOversized += stats.OversizedRooms;
                    sumAvgArea += stats.AvgRoomArea;
                    sumHallRatio += stats.HallwayRatio;
                    sumConnectivity += stats.LargestComponentRatio;

                    if (captureSample)
                    {
                        sampleGrids.Add(res.Grid);
                        sampleTags.Add(stats.CellTags);
                        sampleLabels.Add($"{mask.Name} | mesa cov {stats.CoveragePct:F0}% | {stats.ConnectedRoomsInRange}/{stats.TotalRooms} conn rooms | loops {stats.MultiEntranceRoomRatio * 100:F0}% | conn {stats.LargestComponentRatio * 100:F0}%");
                    }
                }
            }

            if (successes == 0 || totalBreaches > 0)
            {
                return new EvalOutcome(false, -1, 0, 0, 1.0, new(), [], null, canyons[0].Width, canyons[0].Height, []);
            }

            double successRate = (double)successes / totalRollouts;
            double contradictionRate = 1.0 - successRate;
            double avgCov = sumCoverage / successes;
            double avgInRange = sumRoomsInRange / successes;
            double avgConnInRange = sumConnectedInRange / successes;
            double avgMultiEnt = sumMultiEntrance / successes;
            double avgDeadEnd = sumDeadEnd / successes;
            double avgTotalRooms = sumTotalRooms / successes;
            double avgOversized = sumOversized / successes;
            double avgArea = sumAvgArea / successes;
            double avgHall = sumHallRatio / successes;
            double avgConn = sumConnectivity / successes;

            // Warren score:
            // - Single cohesive warren inside the largest rock mesa (connectivity -> 100%)
            // - Low contradictions under greedy WFC
            // - Braided loopiness (rooms with >= 2 entrances!) + low stubby dead-end spam
            // - Rooms cleanly sized within [minRoomArea, maxRoomArea] with balanced hallway webbing (~25-35%)
            double inRangePrecision = avgTotalRooms > 0 ? (avgConnInRange / avgTotalRooms) : 0.0;
            double hallSweetSpot = 1.0 - Math.Min(1.0, Math.Abs(avgHall - 0.28) / 0.32);

            double fitness = (successRate * 32.0)
                           + (avgConn * 28.0)
                           + (avgMultiEnt * 18.0)
                           + (inRangePrecision * 14.0)
                           + (hallSweetSpot * 10.0)
                           - (avgDeadEnd * 30.0)
                           - (avgOversized * 4.0);

            var metrics = new Dictionary<string, double>
            {
                ["warren_score"] = Math.Round(fitness, 2),
                ["breaches"] = totalBreaches,
                ["contradiction_pct"] = Math.Round(contradictionRate * 100.0, 1),
                ["mesa_coverage_pct"] = Math.Round(avgCov, 1),
                ["conn_rooms_in_range"] = Math.Round(avgConnInRange, 1),
                ["total_rooms"] = Math.Round(avgTotalRooms, 1),
                ["avg_room_area"] = Math.Round(avgArea, 1),
                ["loop_rooms_pct"] = Math.Round(avgMultiEnt * 100.0, 1),
                ["dead_end_pct"] = Math.Round(avgDeadEnd * 100.0, 1),
                ["hallway_pct"] = Math.Round(avgHall * 100.0, 1),
                ["connectivity_pct"] = Math.Round(avgConn * 100.0, 1)
            };

            return new EvalOutcome(
                Valid: true,
                Fitness: fitness,
                BehaviorX: avgCov,
                BehaviorY: avgConnInRange,
                ContradictionRate: contradictionRate,
                Metrics: metrics,
                SampleGrids: sampleGrids.ToArray(),
                SampleTags: sampleTags.ToArray(),
                SampleWidth: canyons[0].Width,
                SampleHeight: canyons[0].Height,
                SampleLabels: sampleLabels.ToArray()
            );
        }

        archive.Run(CreateRandom, Mutate, Evaluate);

        return new Test2RunResult(tileset, canyons, minRoomArea, maxRoomArea, archive);
    }

    public sealed record FullPoolBenchmark(
        int HostCount,
        int SeedsPerHost,
        int TotalRollouts,
        int Successes,
        int Breaches,
        double ElapsedSeconds,
        double CollapsesPerSec,
        double AvgMesaCoveragePct,
        double AvgConnRoomsInRange,
        double AvgConnectivityPct,
        double AvgLoopRoomsPct,
        double AvgDeadEndPct
    );

    /// <summary>
    /// Stress-tests an evolved elite across EVERY eligible host canyon in a full 300-zone hostpool in parallel.
    /// </summary>
    public static FullPoolBenchmark BenchmarkAcrossFullPool(
        Tileset tileset,
        Genome genome,
        CanyonMask[] allHosts,
        int minRoomArea,
        int maxRoomArea,
        int seedsPerHost = 4)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var tileWeights = tileset.ExpandGroupWeights(genome.GroupWeights);
        UInt128 rockMask = tileset.MaskForRole(TileRole.Rock);
        UInt128 airMask = tileset.MaskForRole(TileRole.Air);

        int total = allHosts.Length * seedsPerHost;
        var results = new (bool ok, RoomStats stats)[total];

        Parallel.For(
            0,
            allHosts.Length,
            () => new WfcWorkspace(),
            (hIdx, _, ws) =>
            {
                var mask = allHosts[hIdx];
                var pins = mask.BuildPinMasks(tileset, rockMask, airMask);
                var rng = new FastRng(0xBEEF_0001UL + (ulong)hIdx * 10007UL);

                for (int s = 0; s < seedsPerHost; s++)
                {
                    var res = BitmaskWfc.Solve(
                        tileset, tileWeights, tileset.Adjacency,
                        mask.Width, mask.Height, ref rng, ws,
                        pinnedMasks: pins, periodic: false, copyOutput: false);

                    if (res.Succeeded)
                    {
                        var st = Evaluator.AnalyzeCanyonCarving(tileset, res.Grid, mask, minRoomArea, maxRoomArea, ws: ws, captureCellTags: false);
                        results[hIdx * seedsPerHost + s] = (true, st);
                    }
                }
                return ws;
            },
            _ => { }
        );

        sw.Stop();
        int ok = 0, breaches = 0;
        double sumCov = 0, sumRooms = 0, sumConn = 0, sumLoops = 0, sumDead = 0;
        foreach (var (succ, st) in results)
        {
            if (!succ) continue;
            ok++;
            breaches += st.Breaches;
            sumCov += st.CoveragePct;
            sumRooms += st.ConnectedRoomsInRange;
            sumConn += st.LargestComponentRatio * 100.0;
            sumLoops += st.MultiEntranceRoomRatio * 100.0;
            sumDead += st.DeadEndRatio * 100.0;
        }

        double secs = Math.Max(0.0001, sw.Elapsed.TotalSeconds);
        return new FullPoolBenchmark(
            HostCount: allHosts.Length,
            SeedsPerHost: seedsPerHost,
            TotalRollouts: total,
            Successes: ok,
            Breaches: breaches,
            ElapsedSeconds: secs,
            CollapsesPerSec: total / secs,
            AvgMesaCoveragePct: ok > 0 ? sumCov / ok : 0,
            AvgConnRoomsInRange: ok > 0 ? sumRooms / ok : 0,
            AvgConnectivityPct: ok > 0 ? sumConn / ok : 0,
            AvgLoopRoomsPct: ok > 0 ? sumLoops / ok : 0,
            AvgDeadEndPct: ok > 0 ? sumDead / ok : 0
        );
    }
}
