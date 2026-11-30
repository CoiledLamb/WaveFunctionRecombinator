using System.Numerics;
using System.Text.Json;
using WfrQud.Core;

namespace WfrQud.Profiles;

public sealed record ProfileTargetConfig
{
    public string Name { get; init; } = "repair";
    public string Description { get; init; } = "";
    public string Mode { get; init; } = "open"; // "open" | "canyon"
    public int Symmetry { get; init; } = 8;
    public bool PeriodicInput { get; init; } = true;
    public bool PeriodicOutput { get; init; } = false;
    public int GroundColor { get; init; } = -1; // -1 = disabled; >= 0 pins bottom row to that color index
    public int SkyColor { get; init; } = -1;    // -1 = disabled; >= 0 pins top row to that color index
    public bool ClosedBorder { get; init; } = false; // pin every edge cell to the background color (sky/ground rows win where set)

    /// <summary>The border pins open-map solves use, from <see cref="GroundColor"/>, <see cref="SkyColor"/> and <see cref="ClosedBorder"/>.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public BorderPins Border => BorderPins.FromSettings(GroundColor, SkyColor, ClosedBorder);
    public int FloorColor { get; init; } = -1;  // -1 = any non-bg pixel is foreground (or inferred when WallRim); >= 0 = wall-rim dungeon mode (only FloorColor is walkable)
    public int WallColor { get; init; } = -1;   // -1 = inferred from the picture (the color rimming the floor); >= 0 = explicit wall-rim wall
    public int BgColor { get; init; } = -1;     // -1 = detected from the border; >= 0 = explicit background color index
    public bool WallRim { get; init; } = false; // score as a wall-rim dungeon, finding floor/wall from the picture unless FloorColor/WallColor say
    public bool AutoCropBorder { get; init; } = true;
    public bool KeepSolidBorder { get; init; } = false;
    public int GenWidth { get; init; } = 44;
    public int GenHeight { get; init; } = 30;
    public int MinClusterSize { get; init; } = 9;
    public int MaxClusterSize { get; init; } = 45;
    public int BinsX { get; init; } = 10;
    public int BinsY { get; init; } = 10;
    public string AxisXKey { get; init; } = "motif_fidelity";
    public string AxisXLabel { get; init; } = "2x2 Motif Fidelity";
    public double MinX { get; init; } = 0.45;
    public double MaxX { get; init; } = 1.00;
    public string AxisYKey { get; init; } = "fg_coverage_pct";
    public string AxisYLabel { get; init; } = "Foreground Coverage (%)";
    public double MinY { get; init; } = 10.0;
    public double MaxY { get; init; } = 85.0;
    public Dictionary<string, double> Weights { get; init; } = new();
}

/// <summary>
/// Computes universal geometric metrics on ANY K-color collapsed bitmap (2..16 colors):
/// foreground coverage, 2x2 motif fidelity, color balance, connected clusters in [min..max],
/// single-component connectivity, edge-to-edge traversal, loop/junction ratio, dead-ends,
/// plus optional warren room/hallway metrics when running in canyon mode.
/// </summary>
public static class UniversalMetrics
{
    private static readonly Tileset WarrenEvalTs = new(
        "warren_3sym",
        [
            new TileDef(0, "Rock", '#', '#', "#332e2a", TileRole.Rock, 0, "Rock", 1, ["R","R","R","R"]),
            new TileDef(1, "Room", '.', '.', "#d4b475", TileRole.Floor, 1, "Room", 1, ["O","O","O","O"]),
            new TileDef(2, "Hall", '=', '=', "#4ca69a", TileRole.Hall, 2, "Hall", 1, ["H","H","H","H"])
        ],
        new UInt128[12]
    );

    /// <summary>
    /// 2x2 motif histogram. With <paramref name="symmetry"/> 2, 4 or 8 each motif is counted under one
    /// canonical key for its whole orbit (2 = left-right mirror, 4 = rotations, 8 = rotations and mirrors),
    /// matching how the 3x3 pattern model treats the input, so a rotated or mirrored copy of an input
    /// motif scores as the same motif.
    /// </summary>
    public static Dictionary<int, double> Extract2x2Motifs(byte[] pixels, int w, int h, bool periodic, int symmetry = 1)
    {
        var counts = new Dictionary<int, double>();
        int my = periodic ? h : h - 1;
        int mx = periodic ? w : w - 1;
        double total = 0;

        for (int y = 0; y < my; y++)
        {
            int y1 = (y + 1) % h;
            for (int x = 0; x < mx; x++)
            {
                int x1 = (x + 1) % w;
                int key = (pixels[y * w + x] << 12)
                        | (pixels[y * w + x1] << 8)
                        | (pixels[y1 * w + x] << 4)
                        | pixels[y1 * w + x1];
                if (symmetry > 1) key = CanonicalMotif(key, symmetry);
                counts.TryGetValue(key, out double cur);
                counts[key] = cur + 1.0;
                total += 1.0;
            }
        }
        if (total > 0)
            foreach (var k in counts.Keys.ToArray())
                counts[k] /= total;
        return counts;
    }

    /// <summary>
    /// Smallest key in a 2x2 motif's orbit. Key nibbles are a b / c d (a = top-left, high nibble).
    /// The group generated for each symmetry matches <c>Collect3x3Codes</c>: 2 = identity + mirror,
    /// 4 = the four rotations, 8 = all eight.
    /// </summary>
    public static int CanonicalMotif(int key, int symmetry)
    {
        if (symmetry <= 1) return key;
        int a = (key >> 12) & 0xF, b = (key >> 8) & 0xF, c = (key >> 4) & 0xF, d = key & 0xF;
        static int K(int a, int b, int c, int d) => (a << 12) | (b << 8) | (c << 4) | d;
        int best = key;
        if (symmetry == 2) return Math.Min(best, K(b, a, d, c));
        bool mirror = symmetry >= 8;
        for (int r = 0; r < 4; r++)
        {
            best = Math.Min(best, K(a, b, c, d));
            if (mirror) best = Math.Min(best, K(b, a, d, c));
            // rotate 90 degrees clockwise: a b / c d -> c a / d b
            (a, b, c, d) = (c, a, d, b);
        }
        return best;
    }

    public static double[] ExtractColorHistogram(byte[] pixels, int colorCount)
    {
        var hist = new double[colorCount];
        for (int i = 0; i < pixels.Length; i++)
            if (pixels[i] < colorCount) hist[pixels[i]] += 1.0;
        double inv = pixels.Length > 0 ? 1.0 / pixels.Length : 0;
        for (int c = 0; c < colorCount; c++) hist[c] *= inv;
        return hist;
    }

    /// <summary>Cosine between the target motif histogram and <paramref name="pixels"/>' own; <paramref name="symmetry"/> must match the one the target was extracted with.</summary>
    public static double MotifCosine(Dictionary<int, double> target, byte[] pixels, int w, int h, int symmetry = 1)
    {
        var gen = Extract2x2Motifs(pixels, w, h, periodic: false, symmetry: symmetry);
        double dot = 0, na = 0, nb = 0;
        foreach (var (k, v) in target)
        {
            na += v * v;
            if (gen.TryGetValue(k, out double gv)) dot += v * gv;
        }
        foreach (var (_, v) in gen) nb += v * v;
        return (na > 0 && nb > 0) ? dot / (Math.Sqrt(na) * Math.Sqrt(nb)) : 0.0;
    }

    public static double ColorBalanceScore(double[] targetHist, byte[] pixels, int colorCount)
    {
        var gen = ExtractColorHistogram(pixels, colorCount);
        double l1 = 0;
        for (int c = 0; c < colorCount; c++)
            l1 += Math.Abs(targetHist[c] - gen[c]);
        return Math.Clamp(1.0 - 0.5 * l1, 0.0, 1.0);
    }

    public readonly record struct SingleRolloutMetrics(
        double FgCoveragePct,
        double PlayableCoveragePct,
        double ConnectivityPct,
        double ClustersInRange,
        double ClusterPrecision,
        double OversizedClusters,
        double EdgeTraversalPct,
        double LoopRatio,
        double DeadEndPct,
        double MotifFidelity,
        double ColorBalance,
        double HallwayPct,
        int Breaches,
        double WallLeakPct = 0.0
    );

    /// <summary>
    /// Whether a 3+ color bitmap reads as a wall-rim dungeon (background rock, walkable floor, wall rim),
    /// judged from its shape alone. See <see cref="ColorRoles.Infer"/>.
    /// </summary>
    public static bool IsWallRimEncoding(byte[] pixels, int w, int h, int colorCount, byte bgColor)
        => ColorRoles.Infer(pixels, w, h, colorCount, bgColor).WallRim;

    /// <summary>
    /// Analyzes a wall-rim dungeon (0=outer rock, floorColor=walkable rooms+corridors, other colors=walls).
    /// Separates >=2x2 rooms from 1-tile hallways, checks single-dungeon connectivity, and measures wall-rim integrity.
    /// </summary>
    public static SingleRolloutMetrics AnalyzeDungeonOpen(
        byte[] pixels,
        int w,
        int h,
        int colorCount,
        byte bgColor,
        byte floorColor,
        Dictionary<int, double> targetMotifs,
        double[] targetHist,
        int minRoomSize,
        int maxRoomSize,
        WfcWorkspace ws,
        int symmetry = 1)
    {
        int n = w * h;
        ws.EnsureCapacity(n);
        var visited = ws.EvalVisited;
        var queue = ws.EvalQueue;
        Array.Clear(visited, 0, n);

        int floorCount = 0;
        int deadEnds = 0;
        int degree3Plus = 0;
        int wallLeaks = 0;
        int wallCount = 0;
        int orphanWalls = 0;

        for (int y = 0; y < h; y++)
        {
            int row = y * w;
            for (int x = 0; x < w; x++)
            {
                int i = row + x;
                byte c = pixels[i];
                if (c != floorColor)
                {
                    if (c != bgColor)
                    {
                        wallCount++;
                        bool adjFloor = false;
                        for (int dy = -1; dy <= 1 && !adjFloor; dy++)
                        {
                            int ny = y + dy;
                            if ((uint)ny >= (uint)h) continue;
                            for (int dx = -1; dx <= 1; dx++)
                            {
                                int nx = x + dx;
                                if ((uint)nx < (uint)w && pixels[ny * w + nx] == floorColor)
                                {
                                    adjFloor = true;
                                    break;
                                }
                            }
                        }
                        if (!adjFloor) orphanWalls++;
                    }
                    continue;
                }
                floorCount++;

                int deg = 0;
                bool touchesBg = false;
                if (x > 0) { if (pixels[i - 1] == floorColor) deg++; else if (pixels[i - 1] == bgColor) touchesBg = true; }
                if (x + 1 < w) { if (pixels[i + 1] == floorColor) deg++; else if (pixels[i + 1] == bgColor) touchesBg = true; }
                if (y > 0) { if (pixels[i - w] == floorColor) deg++; else if (pixels[i - w] == bgColor) touchesBg = true; }
                if (y + 1 < h) { if (pixels[i + w] == floorColor) deg++; else if (pixels[i + w] == bgColor) touchesBg = true; }

                if (deg <= 1) deadEnds++;
                if (deg >= 3) degree3Plus++;
                if (touchesBg) wallLeaks++;
            }
        }

        // Connected components of walkable floor
        int largestComp = 0;
        int largestEdgesMask = 0;
        int largestCompSeed = -1;
        for (int i = 0; i < n; i++)
        {
            if (pixels[i] != floorColor || visited[i]) continue;
            int head = 0, tail = 0;
            queue[tail++] = i;
            visited[i] = true;
            int edgeBits = 0;
            while (head < tail)
            {
                int cur = queue[head++];
                int cx = cur % w, cy = cur / w;
                if (cy == 0) edgeBits |= 1;
                if (cx == w - 1) edgeBits |= 2;
                if (cy == h - 1) edgeBits |= 4;
                if (cx == 0) edgeBits |= 8;
                for (int d = 0; d < 4; d++)
                {
                    int nx = cx + Dir.Dx[d], ny = cy + Dir.Dy[d];
                    if ((uint)nx >= (uint)w || (uint)ny >= (uint)h) continue;
                    int ni = ny * w + nx;
                    if (pixels[ni] == floorColor && !visited[ni])
                    {
                        visited[ni] = true;
                        queue[tail++] = ni;
                    }
                }
            }
            if (tail > largestComp)
            {
                largestComp = tail;
                largestEdgesMask = edgeBits;
                largestCompSeed = i;
            }
        }

        // Mark cells in main walkable component + 2x2 morphological room cores
        var inMain = new bool[n];
        if (largestCompSeed >= 0)
        {
            int head = 0, tail = 0;
            queue[tail++] = largestCompSeed;
            inMain[largestCompSeed] = true;
            while (head < tail)
            {
                int cur = queue[head++];
                int cx = cur % w, cy = cur / w;
                for (int d = 0; d < 4; d++)
                {
                    int nx = cx + Dir.Dx[d], ny = cy + Dir.Dy[d];
                    if ((uint)nx >= (uint)w || (uint)ny >= (uint)h) continue;
                    int ni = ny * w + nx;
                    if (pixels[ni] == floorColor && !inMain[ni])
                    {
                        inMain[ni] = true;
                        queue[tail++] = ni;
                    }
                }
            }
        }

        var isRoom = new bool[n];
        for (int y = 0; y < h - 1; y++)
        {
            int row = y * w;
            for (int x = 0; x < w - 1; x++)
            {
                int i = row + x;
                if (pixels[i] == floorColor && pixels[i + 1] == floorColor &&
                    pixels[i + w] == floorColor && pixels[i + w + 1] == floorColor)
                {
                    isRoom[i] = isRoom[i + 1] = isRoom[i + w] = isRoom[i + w + 1] = true;
                }
            }
        }

        int roomFloorCount = 0;
        for (int i = 0; i < n; i++) if (isRoom[i]) roomFloorCount++;

        Array.Clear(visited, 0, n);
        int totalRooms = 0, connectedInRange = 0, oversized = 0;
        for (int i = 0; i < n; i++)
        {
            if (!isRoom[i] || visited[i]) continue;
            totalRooms++;
            int head = 0, tail = 0;
            queue[tail++] = i;
            visited[i] = true;
            bool touchesMain = inMain[i];
            while (head < tail)
            {
                int cur = queue[head++];
                int cx = cur % w, cy = cur / w;
                for (int d = 0; d < 4; d++)
                {
                    int nx = cx + Dir.Dx[d], ny = cy + Dir.Dy[d];
                    if ((uint)nx >= (uint)w || (uint)ny >= (uint)h) continue;
                    int ni = ny * w + nx;
                    if (isRoom[ni] && !visited[ni])
                    {
                        visited[ni] = true;
                        if (inMain[ni]) touchesMain = true;
                        queue[tail++] = ni;
                    }
                }
            }
            if (tail > maxRoomSize) oversized++;
            else if (tail >= minRoomSize && touchesMain) connectedInRange++;
        }

        double fgCov = 100.0 * floorCount / n;
        double playCov = 100.0 * largestComp / n;
        double connPct = floorCount > 0 ? (100.0 * largestComp / floorCount) : 0.0;
        double precision = totalRooms > 0 ? ((double)connectedInRange / totalRooms) : 0.0;
        double edgesTouched = BitOperations.PopCount((uint)largestEdgesMask) * 25.0;
        double deadPct = floorCount > 0 ? (100.0 * deadEnds / floorCount) : 0.0;
        double loopRatio = floorCount > 0 ? Math.Min(1.0, (double)degree3Plus / Math.Max(1.0, floorCount * 0.25)) : 0.0;
        double hallPct = floorCount > 0 ? (100.0 * (floorCount - roomFloorCount) / floorCount) : 0.0;
        double leakPct = (floorCount > 0 ? (100.0 * wallLeaks / floorCount) : 0.0)
                       + (wallCount > 0 ? (100.0 * orphanWalls / wallCount) : 0.0);
        double motif = MotifCosine(targetMotifs, pixels, w, h, symmetry);
        double balance = ColorBalanceScore(targetHist, pixels, colorCount);

        return new SingleRolloutMetrics(
            FgCoveragePct: fgCov,
            PlayableCoveragePct: playCov,
            ConnectivityPct: connPct,
            ClustersInRange: connectedInRange,
            ClusterPrecision: precision,
            OversizedClusters: oversized,
            EdgeTraversalPct: edgesTouched,
            LoopRatio: loopRatio,
            DeadEndPct: deadPct,
            MotifFidelity: motif,
            ColorBalance: balance,
            HallwayPct: hallPct,
            Breaches: 0,
            WallLeakPct: leakPct
        );
    }

    public static SingleRolloutMetrics AnalyzeOpen(
        byte[] pixels,
        int w,
        int h,
        int colorCount,
        byte bgColor,
        Dictionary<int, double> targetMotifs,
        double[] targetHist,
        int minClusterSize,
        int maxClusterSize,
        WfcWorkspace ws,
        int symmetry = 1)
    {
        int n = w * h;
        ws.EnsureCapacity(n);
        var visited = ws.EvalVisited;
        var queue = ws.EvalQueue;
        Array.Clear(visited, 0, n);

        int fgCount = 0;
        int deadEnds = 0;
        int degree3Plus = 0;

        for (int y = 0; y < h; y++)
        {
            int row = y * w;
            for (int x = 0; x < w; x++)
            {
                int i = row + x;
                if (pixels[i] == bgColor) continue;
                fgCount++;

                int deg = 0;
                if (x > 0 && pixels[i - 1] != bgColor) deg++;
                if (x + 1 < w && pixels[i + 1] != bgColor) deg++;
                if (y > 0 && pixels[i - w] != bgColor) deg++;
                if (y + 1 < h && pixels[i + w] != bgColor) deg++;

                if (deg <= 1) deadEnds++;
                if (deg >= 3) degree3Plus++;
            }
        }

        int largestComp = 0;
        int largestEdgesMask = 0;
        int totalClusters = 0;
        int inRangeClusters = 0;
        int oversized = 0;

        for (int i = 0; i < n; i++)
        {
            if (pixels[i] == bgColor || visited[i]) continue;
            totalClusters++;
            int head = 0, tail = 0;
            queue[tail++] = i;
            visited[i] = true;
            int edgeBits = 0;

            while (head < tail)
            {
                int cur = queue[head++];
                int cx = cur % w, cy = cur / w;
                if (cy == 0) edgeBits |= 1;
                if (cx == w - 1) edgeBits |= 2;
                if (cy == h - 1) edgeBits |= 4;
                if (cx == 0) edgeBits |= 8;

                for (int d = 0; d < 4; d++)
                {
                    int nx = cx + Dir.Dx[d], ny = cy + Dir.Dy[d];
                    if ((uint)nx >= (uint)w || (uint)ny >= (uint)h) continue;
                    int ni = ny * w + nx;
                    if (pixels[ni] != bgColor && !visited[ni])
                    {
                        visited[ni] = true;
                        queue[tail++] = ni;
                    }
                }
            }

            int area = tail;
            if (area > largestComp)
            {
                largestComp = area;
                largestEdgesMask = edgeBits;
            }
            if (area >= minClusterSize && area <= maxClusterSize) inRangeClusters++;
            else if (area > maxClusterSize) oversized++;
        }

        double fgCov = 100.0 * fgCount / n;
        double playCov = 100.0 * largestComp / n;
        double connPct = fgCount > 0 ? (100.0 * largestComp / fgCount) : 0.0;
        double precision = totalClusters > 0 ? ((double)inRangeClusters / totalClusters) : 0.0;
        double edgesTouched = BitOperations.PopCount((uint)largestEdgesMask) * 25.0; // 0, 25, 50, 75, 100%
        double deadPct = fgCount > 0 ? (100.0 * deadEnds / fgCount) : 0.0;
        double loopRatio = fgCount > 0 ? Math.Min(1.0, (double)degree3Plus / Math.Max(1.0, fgCount * 0.25)) : 0.0;
        double motif = MotifCosine(targetMotifs, pixels, w, h, symmetry);
        double balance = ColorBalanceScore(targetHist, pixels, colorCount);

        return new SingleRolloutMetrics(
            FgCoveragePct: fgCov,
            PlayableCoveragePct: playCov,
            ConnectivityPct: connPct,
            ClustersInRange: inRangeClusters,
            ClusterPrecision: precision,
            OversizedClusters: oversized,
            EdgeTraversalPct: edgesTouched,
            LoopRatio: loopRatio,
            DeadEndPct: deadPct,
            MotifFidelity: motif,
            ColorBalance: balance,
            HallwayPct: 0.0,
            Breaches: 0
        );
    }

    public static SingleRolloutMetrics AnalyzeCanyonWarren(
        byte[] pixels,
        CanyonMask mask,
        int minRoomSize,
        int maxRoomSize,
        WfcWorkspace ws,
        bool wallRimMode = false,
        int floorColor = 1)
    {
        var intG = new int[pixels.Length];
        if (wallRimMode)
        {
            // Wall-rim semantics: only the floor color is walkable; rock and constructed walls are solid
            for (int i = 0; i < pixels.Length; i++) intG[i] = pixels[i] == floorColor ? 1 : 0;
        }
        else
        {
            for (int i = 0; i < pixels.Length; i++) intG[i] = Math.Min((int)pixels[i], 2);
        }
        var st = Evaluator.AnalyzeCanyonCarving(WarrenEvalTs, intG, mask, minRoomSize, maxRoomSize, ws: ws, captureCellTags: false);

        double playCov = st.CoveragePct * st.LargestComponentRatio;
        double prec = st.TotalRooms > 0 ? ((double)st.ConnectedRoomsInRange / st.TotalRooms) : 0.0;
        return new SingleRolloutMetrics(
            FgCoveragePct: st.CoveragePct,
            PlayableCoveragePct: playCov,
            ConnectivityPct: st.LargestComponentRatio * 100.0,
            ClustersInRange: st.ConnectedRoomsInRange,
            ClusterPrecision: prec,
            OversizedClusters: st.OversizedRooms,
            EdgeTraversalPct: 0.0,
            LoopRatio: st.MultiEntranceRoomRatio,
            DeadEndPct: st.DeadEndRatio * 100.0,
            MotifFidelity: 1.0,
            ColorBalance: 1.0,
            HallwayPct: st.HallwayRatio * 100.0,
            Breaches: st.Breaches
        );
    }
}

public static class ProfileLibrary
{
    public static ProfileTargetConfig Resolve(
        string profileArg,
        int minSize,
        int maxSize,
        int? symOverride,
        int? genW,
        int? genH,
        bool? periodicInput = null,
        bool? periodicOutput = null,
        int? groundColor = null,
        int? bgColor = null,
        int? floorColor = null,
        int? wallColor = null)
    {
        ProfileTargetConfig baseCfg;
        if (File.Exists(profileArg))
        {
            baseCfg = JsonSerializer.Deserialize<ProfileTargetConfig>(
                File.ReadAllText(profileArg),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                ?? throw new InvalidDataException($"Could not parse custom profile JSON: {profileArg}");
        }
        else
        {
            baseCfg = profileArg.ToLowerInvariant() switch
            {
                "repair" => new ProfileTargetConfig
                {
                    Name = "repair",
                    Description = "Universal WFC bitmap fixer: 0% contradictions, high 2x2 motif fidelity, balanced palette, minimal pixel edits.",
                    Mode = "open",
                    Symmetry = 8,
                    AutoCropBorder = false,
                    KeepSolidBorder = false,
                    GenWidth = 40,
                    GenHeight = 28,
                    AxisXKey = "motif_fidelity",
                    AxisXLabel = "2x2 Motif Fidelity",
                    MinX = 0.50,
                    MaxX = 1.00,
                    AxisYKey = "fg_coverage_pct",
                    AxisYLabel = "Foreground Coverage (%)",
                    MinY = 10.0,
                    MaxY = 85.0,
                    Weights = new()
                    {
                        ["success_rate"] = 48.0,
                        ["motif_fidelity"] = 30.0,
                        ["color_balance"] = 20.0,
                        ["bloat_penalty"] = -18.0,
                        ["edit_penalty"] = -12.0
                    }
                },
                "clusters" => new ProfileTargetConfig
                {
                    Name = "clusters",
                    Description = "Discrete islands, villages, ruins, clearings, or star growths: maximize clusters in [min..max] size with clean separation.",
                    Mode = "open",
                    Symmetry = 8,
                    AutoCropBorder = true,
                    KeepSolidBorder = true,
                    GenWidth = 48,
                    GenHeight = 32,
                    AxisXKey = "fg_coverage_pct",
                    AxisXLabel = "Foreground Coverage (%)",
                    MinX = 10.0,
                    MaxX = 68.0,
                    AxisYKey = "clusters_in_range",
                    AxisYLabel = $"Clusters in [{minSize}..{maxSize}] Tiles",
                    MinY = 0.0,
                    MaxY = 16.0,
                    Weights = new()
                    {
                        ["success_rate"] = 38.0,
                        ["cluster_precision"] = 26.0,
                        ["motif_fidelity"] = 18.0,
                        ["color_balance"] = 14.0,
                        ["oversized"] = -4.0,
                        ["bloat_penalty"] = -16.0,
                        ["edit_penalty"] = -8.0
                    }
                },
                "network" => new ProfileTargetConfig
                {
                    Name = "network",
                    Description = "Connected roads, rivers, pipes, cave tunnels, or circuit webs: 100% single-component connectivity, edge-to-edge traversal, low dead ends.",
                    Mode = "open",
                    Symmetry = 8,
                    AutoCropBorder = false,
                    KeepSolidBorder = false,
                    GenWidth = 48,
                    GenHeight = 32,
                    AxisXKey = "fg_coverage_pct",
                    AxisXLabel = "Network Density (%)",
                    MinX = 12.0,
                    MaxX = 62.0,
                    AxisYKey = "connectivity_pct",
                    AxisYLabel = "Connectivity (%)",
                    MinY = 20.0,
                    MaxY = 100.0,
                    Weights = new()
                    {
                        ["success_rate"] = 36.0,
                        ["connectivity_norm"] = 28.0,
                        ["edge_traversal_norm"] = 20.0,
                        ["loop_ratio"] = 14.0,
                        ["motif_fidelity"] = 10.0,
                        ["dead_end_norm"] = -24.0,
                        ["bloat_penalty"] = -16.0,
                        ["edit_penalty"] = -8.0
                    }
                },
                "dungeon" => new ProfileTargetConfig
                {
                    Name = "dungeon",
                    Description = "Wall-rim dungeon / roguelike carver (background rock, walkable floor, wall rim; floor and wall found from the picture): connected rooms & corridors, crisp 1-tile walls, 0% contradictions.",
                    Mode = "open",
                    Symmetry = 8,
                    WallRim = true,
                    AutoCropBorder = true,
                    KeepSolidBorder = true,
                    ClosedBorder = true, // edges are rock, so rooms are never sliced open by the map frame (#17)
                    GenWidth = 48,
                    GenHeight = 32,
                    AxisXKey = "playable_cov_pct",
                    AxisXLabel = "Playable floor (%)",
                    MinX = 8.0,
                    MaxX = 52.0,
                    AxisYKey = "connectivity_pct",
                    AxisYLabel = "Connectivity (%)",
                    MinY = 25.0,
                    MaxY = 100.0,
                    Weights = new()
                    {
                        ["success_rate"] = 40.0,
                        ["connectivity_norm"] = 28.0,
                        ["cluster_precision"] = 14.0,
                        ["motif_fidelity"] = 14.0,
                        ["color_balance"] = 10.0,
                        ["hall_sweet_spot"] = 10.0,
                        ["loop_ratio"] = 8.0,
                        ["dead_end_norm"] = -14.0,
                        ["wall_leak_norm"] = -30.0,
                        ["oversized"] = -2.5,
                        ["bloat_penalty"] = -16.0,
                        ["edit_penalty"] = -6.0
                    }
                },
                "warren" => new ProfileTargetConfig
                {
                    Name = "warren",
                    Description = "Caves of Qud canyon/dungeon carver: playable main-warren coverage, connected rooms in [min..max], loops, 0 cliff breaches.",
                    Mode = "canyon",
                    Symmetry = 8,
                    AutoCropBorder = true,
                    KeepSolidBorder = true,
                    GenWidth = 80,
                    GenHeight = 25,
                    AxisXKey = "playable_cov_pct",
                    AxisXLabel = "Playable floor (%)",
                    MinX = 8.0,
                    MaxX = 68.0,
                    AxisYKey = "clusters_in_range",
                    AxisYLabel = $"Connected Rooms in [{minSize}..{maxSize}]",
                    MinY = 0.0,
                    MaxY = 10.0,
                    Weights = new()
                    {
                        ["success_rate"] = 42.0,
                        ["connectivity_norm"] = 30.0,
                        ["loop_ratio"] = 12.0,
                        ["cluster_precision"] = 12.0,
                        ["hall_sweet_spot"] = 10.0,
                        ["dead_end_norm"] = -16.0,
                        ["oversized"] = -3.0,
                        ["bloat_penalty"] = -18.0,
                        ["edit_penalty"] = -6.0
                    }
                },
                _ => throw new ArgumentException($"Unknown profile '{profileArg}'. Use repair | clusters | network | dungeon | warren | path/to/custom.json")
            };
        }

        return baseCfg with
        {
            MinClusterSize = minSize,
            MaxClusterSize = maxSize,
            Symmetry = symOverride ?? baseCfg.Symmetry,
            PeriodicInput = periodicInput ?? baseCfg.PeriodicInput,
            PeriodicOutput = periodicOutput ?? baseCfg.PeriodicOutput,
            GroundColor = groundColor ?? baseCfg.GroundColor,
            BgColor = bgColor ?? baseCfg.BgColor,
            FloorColor = floorColor ?? baseCfg.FloorColor,
            WallColor = wallColor ?? baseCfg.WallColor,
            GenWidth = genW ?? baseCfg.GenWidth,
            GenHeight = genH ?? baseCfg.GenHeight
        };
    }

    public static double ScoreFitness(ProfileTargetConfig profile, Dictionary<string, double> m)
    {
        double f = 0;
        foreach (var (key, weight) in profile.Weights)
            if (m.TryGetValue(key, out double val))
                f += val * weight;
        return f;
    }
}
