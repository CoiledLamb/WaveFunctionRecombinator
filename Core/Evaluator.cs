namespace WfrQud.Core;

public readonly record struct RoomStats(
    int CarvableTiles,
    int CarvedTiles,
    double CoveragePct,
    int Breaches,
    int TotalRooms,
    int RoomsInRange,
    int ConnectedRoomsInRange,
    double MultiEntranceRoomRatio,
    double DeadEndRatio,
    int OversizedRooms,
    int UndersizedRooms,
    double AvgRoomArea,
    double HallwayRatio,
    double LargestComponentRatio,
    int ComponentCount,
    byte[] CellTags // 0=Rock/Shell/Air, 1=Hallway, 2=RoomInRange, 3=RoomOutOfRange
);

/// <summary>
/// Fast zero-allocation-friendly structural metrics for Test 1 (motif fidelity) and
/// Test 2 (canyon packing, room-in-size-range count, hallway ratio, connectivity, breaches).
/// </summary>
public static class Evaluator
{
    public static RoomStats AnalyzeCanyonCarving(
        Tileset tileset,
        int[] grid,
        CanyonMask mask,
        int minRoomArea,
        int maxRoomArea,
        WfcWorkspace? ws = null,
        bool captureCellTags = false)
    {
        int w = mask.Width;
        int h = mask.Height;
        int n = w * h;

        bool[] isCarved, isChamberCapable, isRoom, visited;
        int[] queue, compId;

        if (ws is not null)
        {
            ws.EnsureCapacity(n);
            isCarved = ws.EvalCarved;
            isChamberCapable = ws.EvalChamberCapable;
            isRoom = ws.EvalRoom;
            visited = ws.EvalVisited;
            queue = ws.EvalQueue;
            compId = ws.EvalCompId;
            Array.Clear(isCarved, 0, n);
            Array.Clear(isChamberCapable, 0, n);
            Array.Clear(isRoom, 0, n);
            Array.Clear(visited, 0, n);
            Array.Fill(compId, -1, 0, n);
        }
        else
        {
            isCarved = new bool[n];
            isChamberCapable = new bool[n];
            isRoom = new bool[n];
            visited = new bool[n];
            queue = new int[n];
            compId = new int[n];
            Array.Fill(compId, -1);
        }

        int carved = 0;
        int breaches = 0;
        var tiles = tileset.Tiles;
        var maskCells = mask.Cells;

        for (int i = 0; i < n; i++)
        {
            var role = tiles[grid[i]].Role;
            bool open = role is TileRole.Floor or TileRole.Hall or TileRole.Door or TileRole.Pillar or TileRole.Ramp;
            if (maskCells[i] == MaskCell.Shell && open)
                breaches++;

            if (maskCells[i] == MaskCell.Carvable && open)
            {
                isCarved[i] = true;
                carved++;
                if (role != TileRole.Hall)
                    isChamberCapable[i] = true;
            }
        }

        // Morphological 2x2 opening: any 2x2 block of Floor/Door/Pillar marks open chamber space;
        // 1-tile-wide corridors remain hallways.
        for (int y = 0; y < h - 1; y++)
        {
            int row = y * w;
            for (int x = 0; x < w - 1; x++)
            {
                int i = row + x;
                if (isChamberCapable[i] && isChamberCapable[i + 1] &&
                    isChamberCapable[i + w] && isChamberCapable[i + w + 1])
                {
                    isRoom[i] = true;
                    isRoom[i + 1] = true;
                    isRoom[i + w] = true;
                    isRoom[i + w + 1] = true;
                }
            }
        }

        // First flood-fill all carved space to find the main connected warren component
        int compCount = 0;
        int largestCompId = -1;
        int largestCompSize = 0;

        for (int i = 0; i < n; i++)
        {
            if (!isCarved[i] || visited[i]) continue;
            int cid = compCount++;
            int head = 0, tail = 0;
            queue[tail++] = i;
            visited[i] = true;
            compId[i] = cid;

            while (head < tail)
            {
                int cur = queue[head++];
                int cx = cur % w;
                int cy = cur / w;
                for (int d = 0; d < 4; d++)
                {
                    int nx = cx + Dir.Dx[d];
                    int ny = cy + Dir.Dy[d];
                    if ((uint)nx >= (uint)w || (uint)ny >= (uint)h) continue;
                    int ni = ny * w + nx;
                    if (isCarved[ni] && !visited[ni])
                    {
                        visited[ni] = true;
                        compId[ni] = cid;
                        queue[tail++] = ni;
                    }
                }
            }
            if (tail > largestCompSize)
            {
                largestCompSize = tail;
                largestCompId = cid;
            }
        }

        // Measure dead-end tiles (carved tiles with <= 1 carved 4-neighbor)
        int deadEnds = 0;
        for (int i = 0; i < n; i++)
        {
            if (!isCarved[i]) continue;
            int cx = i % w, cy = i / w, deg = 0;
            for (int d = 0; d < 4; d++)
            {
                int nx = cx + Dir.Dx[d], ny = cy + Dir.Dy[d];
                if ((uint)nx < (uint)w && (uint)ny < (uint)h && isCarved[ny * w + nx]) deg++;
            }
            if (deg <= 1) deadEnds++;
        }

        // Flood-fill rooms to measure exact room counts, areas, main-warren membership, and multi-entrance loops
        Array.Clear(visited, 0, n);
        var tags = captureCellTags ? new byte[n] : Array.Empty<byte>();
        if (captureCellTags)
        {
            for (int i = 0; i < n; i++)
                if (isCarved[i]) tags[i] = 1; // default hallway
        }

        int totalRooms = 0;
        int roomsInRange = 0;
        int connectedRoomsInRange = 0;
        int multiEntranceRooms = 0;
        int oversized = 0;
        int undersized = 0;
        int totalRoomArea = 0;

        for (int i = 0; i < n; i++)
        {
            if (!isRoom[i] || visited[i]) continue;
            totalRooms++;
            int head = 0, tail = 0;
            queue[tail++] = i;
            visited[i] = true;
            int entrances = 0;
            bool inMainComp = compId[i] == largestCompId;

            while (head < tail)
            {
                int cur = queue[head++];
                int cx = cur % w;
                int cy = cur / w;
                for (int d = 0; d < 4; d++)
                {
                    int nx = cx + Dir.Dx[d];
                    int ny = cy + Dir.Dy[d];
                    if ((uint)nx >= (uint)w || (uint)ny >= (uint)h) continue;
                    int ni = ny * w + nx;
                    if (isRoom[ni])
                    {
                        if (!visited[ni])
                        {
                            visited[ni] = true;
                            queue[tail++] = ni;
                        }
                    }
                    else if (isCarved[ni])
                    {
                        // Hallway tile adjacent to this room = entrance
                        entrances++;
                    }
                }
            }

            int area = tail;
            totalRoomArea += area;
            bool inRange = area >= minRoomArea && area <= maxRoomArea;
            if (inRange)
            {
                roomsInRange++;
                if (inMainComp) connectedRoomsInRange++;
            }
            else if (area > maxRoomArea) oversized++;
            else undersized++;

            if (entrances >= 2) multiEntranceRooms++;

            if (captureCellTags)
            {
                byte tag = inRange ? (byte)2 : (byte)3;
                for (int k = 0; k < tail; k++)
                    tags[queue[k]] = tag;
            }
        }

        double coveragePct = mask.CarvableCount > 0 ? (100.0 * carved / mask.CarvableCount) : 0.0;
        double largestRatio = carved > 0 ? ((double)largestCompSize / carved) : 0.0;
        double deadEndRatio = carved > 0 ? ((double)deadEnds / carved) : 0.0;
        double multiEntranceRatio = totalRooms > 0 ? ((double)multiEntranceRooms / totalRooms) : 0.0;
        int hallwayTiles = Math.Max(0, carved - totalRoomArea);
        double hallwayRatio = carved > 0 ? ((double)hallwayTiles / carved) : 0.0;
        double avgRoomArea = totalRooms > 0 ? ((double)totalRoomArea / totalRooms) : 0.0;

        return new RoomStats(
            mask.CarvableCount,
            carved,
            coveragePct,
            breaches,
            totalRooms,
            roomsInRange,
            connectedRoomsInRange,
            multiEntranceRatio,
            deadEndRatio,
            oversized,
            undersized,
            avgRoomArea,
            hallwayRatio,
            largestRatio,
            compCount,
            tags
        );
    }

    /// <summary>
    /// Computes cosine similarity between 2x2 visual symbol motif histograms of a target grid
    /// and a generated grid (used in Test 1 to measure whether freeform collapses preserve the
    /// exact architectural grammar of the drawn subject).
    /// </summary>
    public static Dictionary<int, double> Extract2x2MotifDistribution(char[] symbols, int width, int height, bool periodic)
    {
        var counts = new Dictionary<int, double>();
        int maxY = periodic ? height : height - 1;
        int maxX = periodic ? width : width - 1;
        double total = 0;

        for (int y = 0; y < maxY; y++)
        {
            int y1 = (y + 1) % height;
            for (int x = 0; x < maxX; x++)
            {
                int x1 = (x + 1) % width;
                int key = (symbols[y * width + x] << 24)
                        | (symbols[y * width + x1] << 16)
                        | (symbols[y1 * width + x] << 8)
                        | symbols[y1 * width + x1];
                counts.TryGetValue(key, out double cur);
                counts[key] = cur + 1.0;
                total += 1.0;
            }
        }

        if (total > 0)
        {
            foreach (var k in counts.Keys.ToArray())
                counts[k] /= total;
        }
        return counts;
    }

    public static double MotifCosineSimilarity(
        Dictionary<int, double> targetDist,
        Tileset tileset,
        int[] grid,
        int width,
        int height)
    {
        var sym = new char[width * height];
        for (int i = 0; i < sym.Length; i++)
            sym[i] = tileset.Tiles[grid[i]].BaseSymbol;

        var genDist = Extract2x2MotifDistribution(sym, width, height, periodic: false);

        double dot = 0, normA = 0, normB = 0;
        foreach (var (k, v) in targetDist)
        {
            normA += v * v;
            if (genDist.TryGetValue(k, out double gv))
                dot += v * gv;
        }
        foreach (var (_, v) in genDist)
            normB += v * v;

        return (normA > 0 && normB > 0) ? dot / (Math.Sqrt(normA) * Math.Sqrt(normB)) : 0.0;
    }
}
