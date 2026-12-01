using System.Globalization;
using System.Text;
using System.Text.Json;

namespace WfrQud.Core;

/// <summary>What a model JSON export says about how the model was built and how to run it.</summary>
/// <param name="Name">Sample name.</param>
/// <param name="Symmetry">Symmetry the patterns were extracted with (1, 2, 4 or 8).</param>
/// <param name="PeriodicInput">Whether the sample wrapped when its windows were read.</param>
/// <param name="Palette">Optional colors, one per color index, as "#rrggbb" or "#rrggbbaa".</param>
/// <param name="Output">Optional suggested run settings.</param>
public sealed record ModelExportInfo(
    string Name,
    int Symmetry,
    bool PeriodicInput,
    string[]? Palette = null,
    ModelExportOutput? Output = null);

/// <summary>Suggested run settings for an exported model (output size, wrap and border pins).</summary>
public sealed record ModelExportOutput(int Width, int Height, bool Periodic, int GroundColor = -1, int SkyColor = -1, bool ClosedBorder = false);

/// <summary>
/// Precompiled model export (issue #19): everything <see cref="OverlappingWfcSolver"/> needs, as plain JSON, so a
/// game can load the model without re-extracting patterns from the sample.
/// <para>
/// Format <c>wfr-overlapping-model</c> version 1:
/// <list type="bullet">
/// <item><c>N</c>, <c>anchor</c>: patterns are N x N; a cell outputs pattern pixel (anchor, anchor).</item>
/// <item><c>patterns[p]</c>: N*N color indices, row-major, top-left first. <c>weights[p]</c>: how often it was seen.</item>
/// <item><c>adjacency</c>: CSR. The patterns allowed on side d of pattern p are
/// <c>ids[offsets[p*4+d] .. offsets[p*4+d+1])</c>, with d indexing <c>directions</c> (north, east, south, west;
/// y grows downward). Pattern b may sit north of a exactly when b's bottom N-1 rows equal a's top N-1 rows.</item>
/// </list>
/// </para>
/// </summary>
public sealed partial class OverlappingModelNxN
{
    public const string JsonFormat = "wfr-overlapping-model";
    public const int JsonVersion = 1;

    private static readonly string[] DirNames = ["north", "east", "south", "west"];

    /// <summary>Writes this model as <c>wfr-overlapping-model</c> JSON (see the class remarks for the layout).</summary>
    public string ToModelJson(ModelExportInfo info)
    {
        if (PatternCodes.Length != PatternCount)
            throw new InvalidOperationException("this model has no pattern pixels to export");

        var ic = CultureInfo.InvariantCulture;
        int n = PatternSize;
        var sb = new StringBuilder(64 + PatternCount * (n * n * 2 + 40));
        sb.Append("{\n");
        sb.Append("  \"format\": \"").Append(JsonFormat).Append("\",\n");
        sb.Append("  \"version\": ").Append(JsonVersion).Append(",\n");
        sb.Append("  \"name\": ").Append(JsonSerializer.Serialize(info.Name)).Append(",\n");
        sb.Append("  \"N\": ").Append(n).Append(",\n");
        sb.Append("  \"anchor\": ").Append(PatternWindow.Anchor(n)).Append(",\n");
        sb.Append("  \"symmetry\": ").Append(info.Symmetry).Append(",\n");
        sb.Append("  \"periodicInput\": ").Append(info.PeriodicInput ? "true" : "false").Append(",\n");
        sb.Append("  \"colorCount\": ").Append(ColorCount).Append(",\n");
        sb.Append("  \"backgroundColor\": ").Append(BackgroundColor).Append(",\n");
        if (info.Palette is { } pal)
            sb.Append("  \"palette\": [").AppendJoin(", ", pal.Select(c => JsonSerializer.Serialize(c))).Append("],\n");
        if (info.Output is { } o)
            sb.Append("  \"output\": { \"width\": ").Append(o.Width)
              .Append(", \"height\": ").Append(o.Height)
              .Append(", \"periodic\": ").Append(o.Periodic ? "true" : "false")
              .Append(", \"groundColor\": ").Append(o.GroundColor)
              .Append(", \"skyColor\": ").Append(o.SkyColor)
              .Append(", \"closedBorder\": ").Append(o.ClosedBorder ? "true" : "false").Append(" },\n");
        sb.Append("  \"directions\": [");
        for (int d = 0; d < 4; d++)
            sb.Append(d == 0 ? "" : ", ").Append("{ \"name\": \"").Append(DirNames[d]).Append("\", \"dx\": ").Append(Dir.Dx[d]).Append(", \"dy\": ").Append(Dir.Dy[d]).Append(" }");
        sb.Append("],\n");
        sb.Append("  \"patternCount\": ").Append(PatternCount).Append(",\n");
        sb.Append("  \"patterns\": [\n");
        for (int p = 0; p < PatternCount; p++)
        {
            sb.Append("    [");
            for (int i = 0; i < n * n; i++) sb.Append(i == 0 ? "" : ",").Append(PatternWindow.Pixel(PatternCodes[p], n, i));
            sb.Append(p + 1 < PatternCount ? "],\n" : "]\n");
        }
        sb.Append("  ],\n");
        sb.Append("  \"weights\": [").AppendJoin(",", Weights.Select(w => w.ToString("R", ic))).Append("],\n");
        sb.Append("  \"adjacency\": {\n");
        sb.Append("    \"offsets\": [").AppendJoin(",", NeighborOffsets).Append("],\n");
        sb.Append("    \"ids\": [").AppendJoin(",", NeighborIds).Append("]\n");
        sb.Append("  }\n");
        sb.Append("}\n");
        return sb.ToString();
    }

    /// <summary>Loads a model written by <see cref="ToModelJson"/>.</summary>
    public static OverlappingModelNxN FromModelJson(string json) => FromModelJson(json, out _);

    /// <summary>
    /// Loads a model written by <see cref="ToModelJson"/>, checking it as it goes (sizes, ranges, and that every
    /// adjacency is listed from both sides). Throws <see cref="InvalidDataException"/> on a bad file.
    /// </summary>
    public static OverlappingModelNxN FromModelJson(string json, out ModelExportInfo info)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        static InvalidDataException Bad(string why) => new("model json: " + why);
        JsonElement Get(string key) => root.TryGetProperty(key, out var v) ? v : throw Bad($"missing \"{key}\"");

        if (Get("format").GetString() != JsonFormat) throw Bad($"format is not {JsonFormat}");
        int version = Get("version").GetInt32();
        if (version != JsonVersion) throw Bad($"version {version} is not supported (expected {JsonVersion})");

        int n = Get("N").GetInt32();
        if (!PatternWindow.IsSupported(n)) throw Bad($"N={n} (must be 2, 3 or 4)");
        int colorCount = Get("colorCount").GetInt32();
        if (colorCount is < 1 or > 16) throw Bad($"colorCount {colorCount} (must be 1..16)");
        int bg = Get("backgroundColor").GetInt32();
        if (bg < 0 || bg >= colorCount) throw Bad($"backgroundColor {bg} is not a color index");

        var patterns = Get("patterns");
        int count = patterns.GetArrayLength();
        if (count < 1 || count > MaxPatterns) throw Bad($"{count} patterns (must be 1..{MaxPatterns})");
        if (root.TryGetProperty("patternCount", out var pc) && pc.GetInt32() != count) throw Bad("patternCount does not match patterns");

        var codes = new ulong[count];
        var center = new byte[count];
        Span<byte> buf = stackalloc byte[16];
        var seen = new HashSet<ulong>(count);
        int p = 0;
        foreach (var pat in patterns.EnumerateArray())
        {
            if (pat.GetArrayLength() != n * n) throw Bad($"pattern {p} does not have {n * n} pixels");
            int i = 0;
            foreach (var px in pat.EnumerateArray())
            {
                int c = px.GetInt32();
                if (c < 0 || c >= colorCount) throw Bad($"pattern {p} pixel {i} is color {c}, outside 0..{colorCount - 1}");
                buf[i++] = (byte)c;
            }
            codes[p] = PatternWindow.Encode(buf[..(n * n)], n);
            if (!seen.Add(codes[p])) throw Bad($"pattern {p} is a duplicate");
            center[p] = PatternWindow.Symbol(codes[p], n);
            p++;
        }

        var weights = ReadDoubles(Get("weights"));
        if (weights.Length != count) throw Bad("weights length does not match patterns");
        foreach (double w in weights)
            if (!(w > 0) || double.IsInfinity(w)) throw Bad("weights must be positive and finite");

        var adj = Get("adjacency");
        var offsets = ReadInts(adj.TryGetProperty("offsets", out var off) ? off : throw Bad("missing adjacency.offsets"));
        var ids = ReadInts(adj.TryGetProperty("ids", out var idv) ? idv : throw Bad("missing adjacency.ids"));
        if (offsets.Length != count * 4 + 1 || offsets[0] != 0 || offsets[^1] != ids.Length) throw Bad("adjacency.offsets has the wrong shape");
        for (int k = 0; k < count * 4; k++)
            if (offsets[k + 1] < offsets[k]) throw Bad("adjacency.offsets must not decrease");
        foreach (int b in ids)
            if ((uint)b >= (uint)count) throw Bad($"adjacency id {b} is not a pattern");

        // Every edge has to be listed from both ends; the propagator counts supporters assuming it is.
        var edges = new HashSet<(int, int, int)>(ids.Length);
        for (int a = 0; a < count; a++)
            for (int d = 0; d < 4; d++)
                for (int k = offsets[a * 4 + d]; k < offsets[a * 4 + d + 1]; k++)
                    if (!edges.Add((a, d, ids[k]))) throw Bad($"pattern {a} lists neighbor {ids[k]} twice on side {d}");
        foreach (var (a, d, b) in edges)
            if (!edges.Contains((b, (d + 2) & 3, a))) throw Bad($"pattern {b} may sit on side {d} of {a}, but not the other way round");

        int words = (count + 63) >> 6;
        ulong solidCode = PatternWindow.Solid((byte)bg, n);
        int solidBgId = Array.IndexOf(codes, solidCode);
        var compat = new short[count * 4];
        var solidCompat = new ulong[4 * words];
        for (int a = 0; a < count; a++)
            for (int d = 0; d < 4; d++)
            {
                int from = offsets[a * 4 + d], to = offsets[a * 4 + d + 1];
                if (to - from > short.MaxValue) throw Bad("too many neighbors on one side");
                compat[a * 4 + d] = (short)(to - from);
                if (solidBgId >= 0)
                    for (int k = from; k < to; k++)
                        if (ids[k] == solidBgId) solidCompat[d * words + (a >> 6)] |= 1UL << (a & 63);
            }

        string[]? palette = root.TryGetProperty("palette", out var palEl) && palEl.ValueKind == JsonValueKind.Array
            ? palEl.EnumerateArray().Select(e => e.GetString() ?? "").ToArray()
            : null;
        ModelExportOutput? output = null;
        if (root.TryGetProperty("output", out var o) && o.ValueKind == JsonValueKind.Object)
        {
            int OInt(string k, int def) => o.TryGetProperty(k, out var v) ? v.GetInt32() : def;
            bool OBool(string k) => o.TryGetProperty(k, out var v) && v.GetBoolean();
            output = new ModelExportOutput(OInt("width", 0), OInt("height", 0), OBool("periodic"), OInt("groundColor", -1), OInt("skyColor", -1), OBool("closedBorder"));
        }
        info = new ModelExportInfo(
            root.TryGetProperty("name", out var nm) ? nm.GetString() ?? "" : "",
            root.TryGetProperty("symmetry", out var sy) ? sy.GetInt32() : 1,
            root.TryGetProperty("periodicInput", out var pi) && pi.GetBoolean(),
            palette, output);

        return new OverlappingModelNxN(colorCount, (byte)bg, count, words, center, weights, solidBgId, offsets, ids, compat, solidCompat)
        { PatternSize = n, PatternCodes = codes };

        static int[] ReadInts(JsonElement a) => a.EnumerateArray().Select(e => e.GetInt32()).ToArray();
        static double[] ReadDoubles(JsonElement a) => a.EnumerateArray().Select(e => e.GetDouble()).ToArray();
    }
}
