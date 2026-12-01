namespace WfrQud.Core;

/// <summary>
/// 2x2 motif metrics for Test 1 (motif fidelity of symbol grids).
/// </summary>
public static class Evaluator
{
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
