using System.Text.Json.Serialization;

namespace WfrQud.Core;

public enum TileRole
{
    Rock,
    Floor,
    Hall,
    Door,
    Pillar,
    Ramp,
    Air,
    Shell
}

/// <summary>
/// Direction indices: 0 = North (y-1), 1 = East (x+1), 2 = South (y+1), 3 = West (x-1).
/// </summary>
public static class Dir
{
    public const int North = 0;
    public const int East = 1;
    public const int South = 2;
    public const int West = 3;

    public static readonly int[] Dx = [0, 1, 0, -1];
    public static readonly int[] Dy = [-1, 0, 1, 0];
    public static readonly int[] Opposite = [South, West, North, East];
    public static readonly string[] Names = ["N", "E", "S", "W"];
}

public sealed record TileDef(
    int Id,
    string Name,
    char Glyph,
    char BaseSymbol,
    string Color,
    TileRole Role,
    int WeightGroup,
    string WeightGroupName,
    double DefaultWeight,
    string[] Sockets // length 4: N, E, S, W (informational / socket builder)
);

/// <summary>
/// Compact Simple Tiled WFC tileset supporting up to 128 tiles via UInt128 bitmasks.
/// </summary>
public sealed class Tileset
{
    public string Name { get; }
    public TileDef[] Tiles { get; }
    public int Count => Tiles.Length;
    public UInt128 FullMask => Count == 128 ? UInt128.MaxValue : (UInt128.One << Count) - UInt128.One;

    /// <summary>
    /// Adjacency[tileId * 4 + dir] = bitmask of tiles permitted in direction `dir` from `tileId`.
    /// </summary>
    public UInt128[] Adjacency { get; }

    /// <summary>
    /// Weight groups let MAP-Elites mutate symmetric tile families (e.g. all 4 HallTurns) together.
    /// </summary>
    public int GroupCount { get; }
    public string[] GroupNames { get; }
    public double[] DefaultGroupWeights { get; }

    public Tileset(string name, TileDef[] tiles, UInt128[] adjacency)
    {
        if (tiles.Length is 0 or > 128)
            throw new ArgumentOutOfRangeException(nameof(tiles), "Tileset must have between 1 and 128 tiles.");

        Name = name;
        Tiles = tiles;
        Adjacency = adjacency;

        int maxGroup = tiles.Max(t => t.WeightGroup);
        GroupCount = maxGroup + 1;
        GroupNames = new string[GroupCount];
        DefaultGroupWeights = new double[GroupCount];

        for (int g = 0; g < GroupCount; g++)
        {
            var first = tiles.FirstOrDefault(t => t.WeightGroup == g);
            GroupNames[g] = first?.WeightGroupName ?? $"group_{g}";
            DefaultGroupWeights[g] = first?.DefaultWeight ?? 1.0;
        }
    }

    public static Tileset FromSockets(string name, TileDef[] tiles)
    {
        int n = tiles.Length;
        var adj = new UInt128[n * 4];
        for (int a = 0; a < n; a++)
        {
            for (int d = 0; d < 4; d++)
            {
                int opp = Dir.Opposite[d];
                UInt128 mask = UInt128.Zero;
                string sa = tiles[a].Sockets[d];
                for (int b = 0; b < n; b++)
                {
                    if (tiles[b].Sockets[opp] == sa)
                        mask |= UInt128.One << b;
                }
                adj[a * 4 + d] = mask;
            }
        }
        return new Tileset(name, tiles, adj);
    }

    public UInt128 MaskForRole(TileRole role)
    {
        UInt128 mask = UInt128.Zero;
        for (int i = 0; i < Tiles.Length; i++)
            if (Tiles[i].Role == role) mask |= UInt128.One << i;
        return mask;
    }

    public UInt128 MaskForBaseSymbol(char sym)
    {
        UInt128 mask = UInt128.Zero;
        for (int i = 0; i < Tiles.Length; i++)
            if (Tiles[i].BaseSymbol == sym) mask |= UInt128.One << i;
        return mask;
    }

    public double[] ExpandGroupWeights(ReadOnlySpan<double> groupWeights)
    {
        var w = new double[Count];
        for (int i = 0; i < Count; i++)
        {
            int g = Tiles[i].WeightGroup;
            w[i] = g < groupWeights.Length ? Math.Max(1e-6, groupWeights[g]) : Tiles[i].DefaultWeight;
        }
        return w;
    }

    public UInt128[] CloneAdjacency() => (UInt128[])Adjacency.Clone();
}

public sealed class ExportedTilesetDto
{
    public string Name { get; set; } = "";
    public string Format { get; set; } = "wfr-qud-simple-tiled-v1";
    public List<ExportedTileDto> Tiles { get; set; } = [];
    public Dictionary<string, double> GroupWeights { get; set; } = [];
    public Dictionary<string, double> Metrics { get; set; } = [];
}

public sealed class ExportedTileDto
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Glyph { get; set; } = "";
    public string BaseSymbol { get; set; } = "";
    public string Role { get; set; } = "";
    public string Color { get; set; } = "";
    public double Weight { get; set; }
    public string[] Sockets { get; set; } = [];
    public Dictionary<string, int[]> AllowedNeighbors { get; set; } = [];
}
