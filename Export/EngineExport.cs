using System.IO.Compression;
using System.Text;
using WfrQud.Core;

namespace WfrQud.Export;

/// <summary>
/// One-click engine exports (issue #19): a precompiled model JSON (<see cref="OverlappingModel3x3.ToModelJson"/>)
/// and a samples.xml for Maxim Gumin's WaveFunctionCollapse, packed with the sample PNG it loads.
/// </summary>
public static class EngineExport
{
    /// <summary>Everything an export needs: the sample and the settings it compiles and runs with.</summary>
    public sealed record Request(
        string Name,
        byte[] Pixels,
        int Width,
        int Height,
        PngRenderer.Rgba[] Palette,
        byte BgColor,
        int PatternSize,
        int Symmetry,
        bool PeriodicInput,
        bool PeriodicOutput,
        int OutWidth,
        int OutHeight,
        int GroundColor = -1,
        int SkyColor = -1,
        bool ClosedBorder = false);

    /// <summary>Output sizes an export suggests are kept to this range, in Studio and the CLI alike.</summary>
    public const int MinOutSize = 4, MaxOutSize = 512;

    /// <summary>The files of one export, by file name. <see cref="SizeClamped"/> is set when the requested output size was out of range.</summary>
    public sealed record Bundle(string BaseName, string ModelJson, string SamplesXml, byte[] SamplePng, int PatternCount, bool SizeClamped = false)
    {
        public string ModelFile => $"{BaseName}.wfr.json";
        public string SampleFile => $"{BaseName}.png";
        /// <summary>A snippet, not a whole samples.xml: unzipping it into Gumin's repo must not replace his sample list.</summary>
        public string XmlFile => $"{BaseName}.samples.xml";
    }

    /// <summary>
    /// A file-name-safe sample name: Gumin's runner loads <c>samples/{name}.png</c>, so keep it to letters, digits,
    /// '_' and '-'.
    /// </summary>
    public static string SafeName(string? name)
    {
        var sb = new StringBuilder();
        foreach (char ch in name ?? "")
            sb.Append(char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-' ? ch : '_');
        string s = sb.ToString().Trim('_');
        if (s.Length > 64) s = s[..64];
        return s.Length == 0 ? "sample" : s;
    }

    public static string PaletteHex(PngRenderer.Rgba c)
        => c.A == 255 ? $"#{c.R:x2}{c.G:x2}{c.B:x2}" : $"#{c.R:x2}{c.G:x2}{c.B:x2}{c.A:x2}";

    /// <summary>Compiles the sample and builds every export file. Throws when the sample has no usable model.</summary>
    public static Bundle Build(Request r)
    {
        if (r.Symmetry is not (1 or 2 or 4 or 8)) throw new ArgumentException($"symmetry {r.Symmetry} (must be 1, 2, 4 or 8)");
        string name = SafeName(r.Name);
        int outW = Math.Clamp(r.OutWidth, MinOutSize, MaxOutSize), outH = Math.Clamp(r.OutHeight, MinOutSize, MaxOutSize);
        bool clamped = outW != r.OutWidth || outH != r.OutHeight;
        r = r with { OutWidth = outW, OutHeight = outH };
        var model = OverlappingModel3x3.Compile(r.Pixels, r.Width, r.Height, r.Palette.Length, r.BgColor,
            periodicInput: r.PeriodicInput, symmetry: r.Symmetry, requireSolidBg: false, patternSize: r.PatternSize)
            ?? throw new InvalidOperationException($"no model: the sample has no patterns or more than {OverlappingModel3x3.MaxPatterns}");

        var info = new ModelExportInfo(name, r.Symmetry, r.PeriodicInput,
            r.Palette.Select(PaletteHex).ToArray(),
            new ModelExportOutput(r.OutWidth, r.OutHeight, r.PeriodicOutput, r.GroundColor, r.SkyColor, r.ClosedBorder));

        var canvas = new PngRenderer.PixelCanvas(r.Width, r.Height, r.Palette[r.BgColor < r.Palette.Length ? r.BgColor : 0]);
        for (int y = 0; y < r.Height; y++)
            for (int x = 0; x < r.Width; x++)
                canvas.SetPixel(x, y, r.Palette[r.Pixels[y * r.Width + x]]);

        return new Bundle(name, model.ToModelJson(info), GuminSamplesXml(name, r), canvas.ToPngBytes(), model.PatternCount, clamped);
    }

    /// <summary>
    /// A samples.xml snippet: one <c>&lt;overlapping&gt;</c> line to paste into Gumin's samples.xml (his runner reads
    /// <c>samples/{name}.png</c>).
    /// Gumin takes the first <c>symmetry</c> of: pattern, mirror, quarter turn, its mirror, half turn, ... so 1, 2 and 8
    /// give the same pattern set as WFR, but his 4 means {pattern, mirror, quarter turn, its mirror}, not WFR's four
    /// rotations. Border pins have no Gumin equivalent. Both cases get an XML comment instead of a silent mismatch.
    /// </summary>
    public static string GuminSamplesXml(string name, Request r)
    {
        static string B(bool v) => v ? "True" : "False";
        var sb = new StringBuilder();
        sb.Append("<samples>\n");
        if (r.Symmetry == 4)
            sb.Append("  <!-- wfr symmetry 4 is the four rotations. gumin's symmetry=\"4\" is {pattern, mirror, quarter turn, its mirror}, so his pattern set will differ; the .wfr.json has the exact one. -->\n");
        if (r.GroundColor >= 0)
            sb.Append("  <!-- wfr's ground pin is left out. the nearest gumin setting is ground=\"True\", which pins whichever pattern his scan finds last to the bottom row and bans it elsewhere. that only acts like a ground row when the sample's last new pattern is ground, so add it by hand if yours is. -->\n");
        if (r.SkyColor >= 0 || r.ClosedBorder)
            sb.Append("  <!-- sky and closed-border pins have no gumin setting and are left out. -->\n");
        sb.Append("  <overlapping name=\"").Append(name)
          .Append("\" N=\"").Append(r.PatternSize)
          .Append("\" symmetry=\"").Append(r.Symmetry)
          .Append("\" periodicInput=\"").Append(B(r.PeriodicInput))
          .Append("\" periodic=\"").Append(B(r.PeriodicOutput))
          .Append("\" width=\"").Append(r.OutWidth)
          .Append("\" height=\"").Append(r.OutHeight)
          .Append("\"/>\n");
        sb.Append("</samples>\n");
        return sb.ToString();
    }

    /// <summary>The bundle as a zip: <c>{name}.wfr.json</c>, <c>{name}.samples.xml</c> and <c>samples/{name}.png</c>.</summary>
    public static byte[] ToZip(Bundle b)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string path, byte[] data)
            {
                var e = zip.CreateEntry(path, CompressionLevel.Optimal);
                using var s = e.Open();
                s.Write(data);
            }
            Add(b.ModelFile, Encoding.UTF8.GetBytes(b.ModelJson));
            Add(b.XmlFile, Encoding.UTF8.GetBytes(b.SamplesXml));
            Add("samples/" + b.SampleFile, b.SamplePng);
        }
        return ms.ToArray();
    }

    /// <summary>Writes the bundle into <paramref name="dir"/> with the same layout as <see cref="ToZip"/>.</summary>
    public static void WriteTo(Bundle b, string dir)
    {
        Directory.CreateDirectory(Path.Combine(dir, "samples"));
        File.WriteAllText(Path.Combine(dir, b.ModelFile), b.ModelJson);
        File.WriteAllText(Path.Combine(dir, b.XmlFile), b.SamplesXml);
        File.WriteAllBytes(Path.Combine(dir, "samples", b.SampleFile), b.SamplePng);
    }
}
