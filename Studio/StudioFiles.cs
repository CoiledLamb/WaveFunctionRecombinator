using System.Text.Json;
using WfrQud.Core;
using WfrQud.Export;

namespace WfrQud.Studio;

/// <summary>
/// What the studio serves from disk and from the exe: the example and snippet lists, and the page
/// itself (Studio/web/, embedded so the published exe stays a single file).
/// </summary>
public static class StudioFiles
{
    /// <summary>A file from Studio/web/, or null when there is no such file.</summary>
    public static byte[]? WebFile(string name)
    {
        using var s = typeof(StudioFiles).Assembly.GetManifestResourceStream("studio/" + name);
        if (s is null) return null;
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    public static List<object> BuildBuiltInExamples(string? inputsDir)
    {
        var list = new List<object>();

        // 1) Side-view platformer castle (showcases --ground + --sym 1/2!)
        string[] plat = [
            "................",
            "................",
            "....BBBB........",
            "....B..B...BB...",
            "....BBBB...BB...",
            "..BBBBBBBBBBBB..",
            "..B..B....B..B..",
            "gggggggggggggggg",
            "dddddddddddddddd",
            "dddddddddddddddd"
        ];
        var pPal = new[] { new[] { 20, 32, 52 }, new[] { 128, 86, 52 }, new[] { 76, 158, 72 }, new[] { 172, 162, 148 } };
        var pPix = new List<int>();
        foreach (var r in plat)
            foreach (char ch in r)
                pPix.Add(ch switch { '.' => 0, 'd' => 1, 'g' => 2, _ => 3 });
        list.Add(new
        {
            name = "sideview_platformer",
            recommendedProfile = "repair",
            recommendedSym = 2,
            recommendedGround = 1,
            recommendedPerIn = false,
            width = 16,
            height = 10,
            pixels = pPix.ToArray(),
            palette = pPal,
            bgColor = 0
        });

        // Load clean showcase sample PNGs present in inputs/ (skip lock masks and duplicates)
        if (inputsDir is not null && Directory.Exists(inputsDir))
        {
            foreach (var file in Directory.GetFiles(inputsDir, "*.png").OrderBy(f => f))
            {
                try
                {
                    string stem = Path.GetFileNameWithoutExtension(file).ToLowerInvariant();
                    if (stem.EndsWith("_lock") || stem is "sideview_platformer" or "mouse_24x24")
                        continue;

                    var bmp = PngDecoder.LoadIndexedPng(file, autoCropBorder: false, maxColors: 16);
                    string n = bmp.Name.ToLowerInvariant();
                    string prof = n.Contains("road") ? "network"
                                : n.Contains("archipelago") || n.Contains("island") ? "clusters"
                                : "repair";
                    list.Add(new
                    {
                        name = bmp.Name,
                        recommendedProfile = prof,
                        recommendedSym = 8,
                        recommendedGround = -1,
                        recommendedPerIn = true,
                        width = bmp.Width,
                        height = bmp.Height,
                        pixels = bmp.Pixels.Select(b => (int)b).ToArray(),
                        palette = PngRenderer.PaletteToJson(bmp.Palette),
                        bgColor = (int)bmp.BackgroundColorIndex
                    });
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"  [ui] Skipped {Path.GetFileName(file)}: {ex.Message}");
                }
            }
        }

        return list;
    }

    private sealed class SnippetManifestEntry
    {
        public string File { get; set; } = "";
        public string Category { get; set; } = "clusters";
    }

    public static List<object> BuildSnippetPresets(string? presetsDir)
    {
        var list = new List<object>();
        if (string.IsNullOrWhiteSpace(presetsDir) || !Directory.Exists(presetsDir))
            return list;

        var catByFile = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var orderedFiles = new List<string>();
        string manifestPath = Path.Combine(presetsDir, "manifest.json");
        if (File.Exists(manifestPath))
        {
            try
            {
                var entries = JsonSerializer.Deserialize<List<SnippetManifestEntry>>(File.ReadAllText(manifestPath), StudioApi.JsonOpts);
                if (entries is not null)
                {
                    foreach (var e in entries)
                    {
                        string full = Path.Combine(presetsDir, e.File);
                        if (File.Exists(full))
                        {
                            orderedFiles.Add(full);
                            catByFile[e.File] = e.Category;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"  [ui] Ignoring {manifestPath}: {ex.Message}");
            }
        }

        if (orderedFiles.Count == 0)
            orderedFiles.AddRange(Directory.GetFiles(presetsDir, "*.png").OrderBy(f => f));

        foreach (var file in orderedFiles)
        {
            try
            {
                var bmp = PngDecoder.LoadIndexedPng(file, autoCropBorder: false, maxColors: 16);
                string fn = Path.GetFileName(file);
                string cat = catByFile.TryGetValue(fn, out var c) ? c
                    : fn.StartsWith("corridor", StringComparison.OrdinalIgnoreCase) ? "corridors"
                    : fn.StartsWith("pair", StringComparison.OrdinalIgnoreCase) ? "pairs"
                    : fn.StartsWith("ring", StringComparison.OrdinalIgnoreCase) ? "rings"
                    : fn.StartsWith("chamber", StringComparison.OrdinalIgnoreCase) ? "chambers"
                    : "clusters";

                list.Add(new
                {
                    name = bmp.Name,
                    category = cat,
                    recommendedProfile = "dungeon",
                    recommendedSym = 8,
                    recommendedGround = -1,
                    recommendedPerIn = true,
                    width = bmp.Width,
                    height = bmp.Height,
                    pixels = bmp.Pixels.Select(b => (int)b).ToArray(),
                    palette = PngRenderer.PaletteToJson(bmp.Palette),
                    bgColor = (int)bmp.BackgroundColorIndex
                });
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"  [ui] Skipped {Path.GetFileName(file)}: {ex.Message}");
            }
        }

        return list;
    }
}
