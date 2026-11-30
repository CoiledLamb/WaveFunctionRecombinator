using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using WfrQud.Core;
using WfrQud.Export;

namespace WfrQud.Tests;

/// <summary>Tests for the engine exports: model JSON and Gumin samples.xml (issue #19).</summary>
public static class ExportTests
{
    private sealed class CheckFailed(string message) : Exception(message);

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new CheckFailed(message);
    }

    private static string Root()
    {
        string root = Directory.GetCurrentDirectory();
        foreach (var dir in new[] { root, AppContext.BaseDirectory, Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..")) })
            if (Directory.Exists(Path.Combine(dir, "inputs"))) return dir;
        return root;
    }

    private static IndexedBitmap Load(string rel) => PngDecoder.LoadIndexedPng(Path.Combine(Root(), rel), autoCropBorder: false);

    private static readonly string[] Samples = ["inputs/road_web_2color.png", "inputs/archipelago_4color.png"];

    private static OverlappingModel3x3? CompileOf(IndexedBitmap b, int n, int sym, bool perIn)
        => OverlappingModel3x3.Compile(b.Pixels, b.Width, b.Height, b.Palette.Length, b.BackgroundColorIndex,
            periodicInput: perIn, symmetry: sym, requireSolidBg: false, patternSize: n);

    private static string JsonOf(OverlappingModel3x3 m, int sym, bool perIn)
        => m.ToModelJson(new ModelExportInfo("t", sym, perIn, ["#000000", "#ffffff80"], new ModelExportOutput(20, 12, false, 1, -1, true)));

    private static void ExpectBad(string json, string what)
    {
        bool threw = false;
        try { OverlappingModel3x3.FromModelJson(json); }
        catch (InvalidDataException) { threw = true; }
        Check(threw, $"{what}: expected the loader to refuse it");
    }

    // Gumin's extraction, written from mxgmn/WaveFunctionCollapse OverlappingModel.cs (pattern(), rotate(),
    // reflect(), ps[0..7], first `symmetry` of them, every variant counted). Returns code -> count.
    private static Dictionary<ulong, double> GuminPatterns(byte[] sample, int sx, int sy, int n, int symmetry, bool periodicInput)
    {
        static byte[] Pattern(Func<int, int, byte> f, int n)
        {
            var r = new byte[n * n];
            for (int y = 0; y < n; y++) for (int x = 0; x < n; x++) r[x + y * n] = f(x, y);
            return r;
        }
        static byte[] Rotate(byte[] p, int n) => Pattern((x, y) => p[n - 1 - y + x * n], n);
        static byte[] Reflect(byte[] p, int n) => Pattern((x, y) => p[n - 1 - x + y * n], n);

        var counts = new Dictionary<ulong, double>();
        int xmax = periodicInput ? sx : sx - n + 1;
        int ymax = periodicInput ? sy : sy - n + 1;
        var ps = new byte[8][];
        for (int y = 0; y < ymax; y++)
            for (int x = 0; x < xmax; x++)
            {
                ps[0] = Pattern((dx, dy) => sample[(x + dx) % sx + (y + dy) % sy * sx], n);
                ps[1] = Reflect(ps[0], n);
                ps[2] = Rotate(ps[0], n);
                ps[3] = Reflect(ps[2], n);
                ps[4] = Rotate(ps[2], n);
                ps[5] = Reflect(ps[4], n);
                ps[6] = Rotate(ps[4], n);
                ps[7] = Reflect(ps[6], n);
                for (int k = 0; k < symmetry; k++)
                {
                    ulong code = PatternWindow.Encode(ps[k], n);
                    counts[code] = counts.GetValueOrDefault(code) + 1;
                }
            }
        return counts;
    }

    public static IEnumerable<(string Name, Action Body)> All() =>
    [
        ("export_json_round_trip", () =>
        {
            int tried = 0;
            foreach (var rel in Samples)
            {
                var b = Load(rel);
                foreach (int n in new[] { 2, 3, 4 })
                    foreach (int sym in new[] { 1, 4, 8 })
                        foreach (bool perIn in new[] { true, false })
                        {
                            var m = CompileOf(b, n, sym, perIn);
                            if (m is null) continue;
                            string tag = $"{rel} n={n} sym={sym} perIn={perIn}";
                            var r = OverlappingModel3x3.FromModelJson(JsonOf(m, sym, perIn), out var info);
                            tried++;
                            Check(r.PatternSize == n && r.ColorCount == m.ColorCount && r.BackgroundColor == m.BackgroundColor, $"{tag}: header");
                            Check(r.PatternCount == m.PatternCount && r.PatternCodes.SequenceEqual(m.PatternCodes), $"{tag}: patterns");
                            Check(r.CenterSymbol.SequenceEqual(m.CenterSymbol), $"{tag}: output symbols");
                            Check(r.Weights.SequenceEqual(m.Weights), $"{tag}: weights");
                            Check(r.NeighborOffsets.SequenceEqual(m.NeighborOffsets) && r.NeighborIds.SequenceEqual(m.NeighborIds), $"{tag}: adjacency");
                            Check(r.InitialCompatTemplate.SequenceEqual(m.InitialCompatTemplate), $"{tag}: compat counts");
                            Check(r.SolidBgPatternId == m.SolidBgPatternId && r.SolidBgCompat.SequenceEqual(m.SolidBgCompat), $"{tag}: solid background");
                            Check(r.FullEntropy == m.FullEntropy, $"{tag}: entropy");
                            Check(info.Symmetry == sym && info.PeriodicInput == perIn && info.Palette is ["#000000", "#ffffff80"], $"{tag}: info");
                            Check(info.Output == new ModelExportOutput(20, 12, false, 1, -1, true), $"{tag}: output settings");

                            // Same model, same seeds: the loaded model has to solve to the very same maps.
                            var wsA = new OverlappingWorkspace();
                            var wsB = new OverlappingWorkspace();
                            for (ulong seed = 1; seed <= 4; seed++)
                            {
                                var ra = new FastRng(seed * 7919);
                                var rb = new FastRng(seed * 7919);
                                bool okA = OverlappingWfcSolver.SolveOpen(m, 24, 16, ref ra, wsA, out var sa, periodic: false, copyOutput: true);
                                bool okB = OverlappingWfcSolver.SolveOpen(r, 24, 16, ref rb, wsB, out var sb, periodic: false, copyOutput: true);
                                Check(okA == okB && (!okA || sa.SequenceEqual(sb)), $"{tag}: seed {seed} solves differently after loading");
                            }
                        }
            }
            Check(tried >= 20, $"only {tried} sample/setting combinations compiled");
        }),
        ("export_json_refuses_bad_files", () =>
        {
            var m = CompileOf(Load(Samples[0]), 3, 8, true)!;
            string good = JsonOf(m, 8, true);
            OverlappingModel3x3.FromModelJson(good);
            ExpectBad(good.Replace("\"version\": 1", "\"version\": 2"), "future version");
            ExpectBad(good.Replace("\"format\": \"wfr-overlapping-model\"", "\"format\": \"other\""), "wrong format");
            ExpectBad(good.Replace("\"N\": 3", "\"N\": 5"), "N=5");
            int firstIds = good.IndexOf("\"ids\": [", StringComparison.Ordinal) + "\"ids\": [".Length;
            int comma = good.IndexOf(',', firstIds);
            ExpectBad(good[..firstIds] + "99999" + good[comma..], "id out of range");
            // Drop one id and shift the offsets after it: the edge is now listed from one end only.
            var ids = m.NeighborIds.ToList();
            var off = m.NeighborOffsets.ToArray();
            ids.RemoveAt(0);
            for (int k = 1; k < off.Length; k++) off[k]--;
            string asym = good
                .Replace("\"offsets\": [" + string.Join(",", m.NeighborOffsets) + "]", "\"offsets\": [" + string.Join(",", off) + "]")
                .Replace("\"ids\": [" + string.Join(",", m.NeighborIds) + "]", "\"ids\": [" + string.Join(",", ids) + "]");
            ExpectBad(asym, "one-sided adjacency");
            int pat = good.IndexOf("\"patterns\": [\n    [", StringComparison.Ordinal) + "\"patterns\": [\n    [".Length;
            ExpectBad(good[..pat] + "9" + good[(pat + 1)..], "pixel color outside the palette");
        }),
        ("export_gumin_pattern_sets", () =>
        {
            // WFR symmetry 1, 2 and 8 give exactly Gumin's patterns and weights; 4 does not (his 4 includes a mirror).
            bool fourDiffered = false;
            foreach (var rel in Samples)
            {
                var b = Load(rel);
                foreach (int n in new[] { 2, 3 })
                    foreach (bool perIn in new[] { true, false })
                        foreach (int sym in new[] { 1, 2, 4, 8 })
                        {
                            var m = CompileOf(b, n, sym, perIn);
                            if (m is null) continue;
                            var ours = new Dictionary<ulong, double>();
                            for (int p = 0; p < m.PatternCount; p++) ours[m.PatternCodes[p]] = m.Weights[p];
                            var his = GuminPatterns(b.Pixels, b.Width, b.Height, n, sym, perIn);
                            bool same = ours.Count == his.Count && ours.All(kv => his.TryGetValue(kv.Key, out var w) && w == kv.Value);
                            if (sym == 4) fourDiffered |= !same;
                            else Check(same, $"{rel} n={n} sym={sym} perIn={perIn}: {ours.Count} wfr patterns vs {his.Count} gumin");
                        }
            }
            Check(fourDiffered, "symmetry 4 matched gumin on every sample, so the samples.xml warning would be wrong");
        }),
        ("export_bundle_files", () =>
        {
            var b = Load(Samples[1]);
            var bundle = EngineExport.Build(new EngineExport.Request("my map (v2)", b.Pixels, b.Width, b.Height, b.Palette, b.BackgroundColorIndex,
                3, 4, true, false, 40, 30, GroundColor: 0));
            Check(bundle.BaseName == "my_map__v2", $"safe name, got {bundle.BaseName}");

            var zip = new ZipArchive(new MemoryStream(EngineExport.ToZip(bundle)));
            var names = zip.Entries.Select(e => e.FullName).OrderBy(s => s, StringComparer.Ordinal).ToArray();
            Check(names.SequenceEqual(new[] { "my_map__v2.samples.xml", "my_map__v2.wfr.json", "samples/my_map__v2.png" }), "zip entries: " + string.Join(", ", names));

            string xml = new StreamReader(zip.GetEntry("my_map__v2.samples.xml")!.Open(), Encoding.UTF8).ReadToEnd();
            var el = XDocument.Parse(xml).Root!.Element("overlapping")!;
            Check((string?)el.Attribute("name") == "my_map__v2" && (string?)el.Attribute("N") == "3" && (string?)el.Attribute("symmetry") == "4", "xml name/N/symmetry");
            Check((string?)el.Attribute("periodicInput") == "True" && (string?)el.Attribute("periodic") == "False", "xml periodic flags");
            Check((string?)el.Attribute("width") == "40" && (string?)el.Attribute("height") == "30", "xml size");
            Check(xml.Contains("symmetry 4") && xml.Contains("ground=\"True\"") && !xml.Contains("closed-border"), "xml warns about symmetry 4 and the ground pin only");

            using var png = new MemoryStream();
            zip.GetEntry("samples/my_map__v2.png")!.Open().CopyTo(png);
            var back = PngDecoder.LoadIndexedPng(png.ToArray(), "back", autoCropBorder: false, maxColors: 16);
            Check(back.Width == b.Width && back.Height == b.Height, "png size");
            for (int i = 0; i < b.Pixels.Length; i++)
            {
                var want = b.Palette[b.Pixels[i]];
                var got = back.Palette[back.Pixels[i]];
                Check(want.R == got.R && want.G == got.G && want.B == got.B, $"png pixel {i} color");
            }

            var model = OverlappingModel3x3.FromModelJson(bundle.ModelJson, out var info);
            Check(model.PatternCount == bundle.PatternCount && info.Name == "my_map__v2" && info.Palette!.Length == b.Palette.Length, "json in the bundle loads");

            Check(!bundle.SizeClamped, "40x30 is in range");
            var big = EngineExport.Build(new EngineExport.Request("big", b.Pixels, b.Width, b.Height, b.Palette, b.BackgroundColorIndex,
                3, 8, true, false, 2000, 2, -1));
            Check(big.SizeClamped && big.SamplesXml.Contains("width=\"512\"") && big.SamplesXml.Contains("height=\"4\""), "out-of-range size is clamped to 4..512");
            _ = OverlappingModel3x3.FromModelJson(big.ModelJson, out var bi);
            Check(bi.Output!.Width == 512 && bi.Output.Height == 4, "json carries the clamped size");

            var plain = EngineExport.GuminSamplesXml("x", new EngineExport.Request("x", b.Pixels, b.Width, b.Height, b.Palette, 0, 2, 8, false, true, 48, 48));
            Check(!plain.Contains("<!--"), "no warnings when nothing differs from gumin");
        }),
    ];
}
