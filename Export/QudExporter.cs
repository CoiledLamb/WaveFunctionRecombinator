using System.Text.Json;
using WfrQud.Core;

namespace WfrQud.Export;

/// <summary>
/// Exports winning MAP-Elites tileset configurations to clean JSON that a lightweight
/// Caves of Qud C# ZoneBuilder (or LLM refactor pass) can ingest directly.
/// </summary>
public static class QudExporter
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public static string ExportEliteToJson(Tileset tileset, ArchiveCell elite, string outputPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);

        var weights = tileset.ExpandGroupWeights(elite.Genome.GroupWeights);
        var adj = elite.Genome.AdjacencyOverride ?? tileset.Adjacency;

        var dto = new ExportedTilesetDto
        {
            Name = tileset.Name,
            Metrics = new Dictionary<string, double>(elite.Outcome.Metrics)
        };

        for (int g = 0; g < tileset.GroupCount; g++)
            dto.GroupWeights[tileset.GroupNames[g]] = Math.Round(elite.Genome.GroupWeights[g], 4);

        for (int i = 0; i < tileset.Count; i++)
        {
            var t = tileset.Tiles[i];
            var neighbors = new Dictionary<string, int[]>();
            for (int d = 0; d < 4; d++)
            {
                var ids = new List<int>();
                UInt128 m = adj[i * 4 + d];
                for (int b = 0; b < tileset.Count; b++)
                    if ((m & (UInt128.One << b)) != UInt128.Zero) ids.Add(b);
                neighbors[Dir.Names[d]] = ids.ToArray();
            }

            dto.Tiles.Add(new ExportedTileDto
            {
                Id = t.Id,
                Name = t.Name,
                Glyph = t.Glyph.ToString(),
                BaseSymbol = t.BaseSymbol.ToString(),
                Role = t.Role.ToString(),
                Color = t.Color,
                Weight = Math.Round(weights[i], 4),
                Sockets = t.Sockets,
                AllowedNeighbors = neighbors
            });
        }

        string json = JsonSerializer.Serialize(dto, JsonOpts);
        File.WriteAllText(outputPath, json);
        return json;
    }
}
