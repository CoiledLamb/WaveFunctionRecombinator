using System.Text.Json;
using System.Xml.Linq;

namespace WfrQud.Core;

public enum MaskCell : byte
{
    Carvable = 0,
    Shell = 1,
    Air = 2
}

public sealed record SymbolGrid(string Name, int Width, int Height, char[] Cells);

public sealed record CanyonMask(
    string Name,
    int Width,
    int Height,
    MaskCell[] Cells,
    char[] OriginalChars,
    int[] RockIslandIds,
    int RockIslandCount,
    int CarvableCount)
{
    public UInt128[] BuildPinMasks(Tileset tileset, UInt128 rockMask, UInt128 airMask)
    {
        int n = Width * Height;
        var pins = new UInt128[n];
        UInt128 full = tileset.FullMask;
        for (int i = 0; i < n; i++)
        {
            pins[i] = Cells[i] switch
            {
                MaskCell.Air => airMask != UInt128.Zero ? airMask : rockMask,
                MaskCell.Shell => rockMask,
                _ => full
            };
        }
        return pins;
    }
}

/// <summary>
/// Loads ASCII grids, Caves of Qud .rpm XML map files, and TFWarrenDumps hostpool JSON zones.
/// </summary>
public static class QudMapLoader
{
    public static SymbolGrid LoadSymbolGrid(string path, bool autoCropPng = true)
    {
        if (path.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            return PngDecoder.Load3ColorBitmapFromPng(path, autoCropBorder: autoCropPng);
        if (path.EndsWith(".rpm", StringComparison.OrdinalIgnoreCase))
            return LoadFromRpm(path);
        if (path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            return LoadSymbolGridFromHostJson(path);

        var lines = File.ReadAllLines(path)
            .Select(l => l.TrimEnd('\r'))
            .Where(l => l.Length > 0 && !l.StartsWith("//"))
            .ToArray();

        if (lines.Length == 0)
            throw new InvalidDataException($"Empty grid file: {path}");

        int w = lines.Max(l => l.Length);
        int h = lines.Length;
        var cells = new char[w * h];
        for (int y = 0; y < h; y++)
        {
            string line = lines[y];
            for (int x = 0; x < w; x++)
                cells[y * w + x] = x < line.Length ? line[x] : '#';
        }
        return new SymbolGrid(Path.GetFileNameWithoutExtension(path), w, h, cells);
    }

    public static SymbolGrid ParseAscii(string name, string ascii)
    {
        var lines = ascii.Split('\n')
            .Select(l => l.TrimEnd('\r'))
            .Where(l => l.Length > 0)
            .ToArray();

        int w = lines.Max(l => l.Length);
        int h = lines.Length;
        var cells = new char[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                cells[y * w + x] = x < lines[y].Length ? lines[y][x] : '#';

        return new SymbolGrid(name, w, h, cells);
    }

    /// <summary>
    /// Loads a TFWarrenDumps host JSON:
    /// { "zone": "...", "w": 80, "h": 25, "cells": [25 strings of 80 chars] }
    /// Key: # rock, X constructed wall, , open ground, m canyon marker floor, ~ water, T tree.
    /// </summary>
    public static SymbolGrid LoadSymbolGridFromHostJson(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var root = doc.RootElement;
        string zoneName = root.TryGetProperty("zone", out var z) && z.ValueKind == JsonValueKind.String
            ? z.GetString()!
            : Path.GetFileNameWithoutExtension(path);
        int w = root.TryGetProperty("w", out var wp) ? wp.GetInt32() : 80;
        int h = root.TryGetProperty("h", out var hp) ? hp.GetInt32() : 25;

        var rows = root.GetProperty("cells");
        var cells = new char[w * h];
        Array.Fill(cells, '#');

        int y = 0;
        foreach (var rowEl in rows.EnumerateArray())
        {
            if (y >= h) break;
            string row = rowEl.GetString() ?? "";
            int len = Math.Min(w, row.Length);
            for (int x = 0; x < len; x++)
                cells[y * w + x] = row[x];
            y++;
        }

        return new SymbolGrid(zoneName, w, h, cells);
    }

    public static CanyonMask LoadQudHostJson(string path, bool pinOuterBorder = true)
    {
        var sg = LoadSymbolGridFromHostJson(path);
        return FromSymbolGridToCanyon(sg, pinOuterBorder);
    }

    /// <summary>
    /// Loads a stratified, representative sample of real Qud canyon hosts from a hostpool folder,
    /// picking zones across the rock-area spectrum (skipping tiny-rock zones below minCarvable).
    /// </summary>
    public static CanyonMask[] LoadQudHostPool(string directory, int maxCount = 8, int minCarvable = 400, bool pinOuterBorder = true)
    {
        var files = Directory.GetFiles(directory, "*.json")
            .OrderBy(f => f, StringComparer.Ordinal)
            .ToArray();

        if (files.Length == 0)
            throw new InvalidDataException($"No .json host files found in: {directory}");

        var allValid = new List<CanyonMask>(files.Length);
        foreach (var file in files)
        {
            try
            {
                var mask = LoadQudHostJson(file, pinOuterBorder);
                if (mask.CarvableCount >= minCarvable)
                    allValid.Add(mask);
            }
            catch
            {
                // Skip any malformed non-host JSON files
            }
        }

        if (allValid.Count == 0)
            throw new InvalidDataException($"No host zones in {directory} had >= {minCarvable} carvable rock tiles.");

        if (allValid.Count <= maxCount)
            return allValid.ToArray();

        // Sort by carvable rock count and pick evenly across the quantiles for broad canyon diversity
        allValid.Sort((a, b) => a.CarvableCount.CompareTo(b.CarvableCount));
        var selected = new CanyonMask[maxCount];
        for (int i = 0; i < maxCount; i++)
        {
            int idx = (int)Math.Round(i * (allValid.Count - 1.0) / Math.Max(1, maxCount - 1));
            selected[i] = allValid[idx];
        }
        return selected;
    }

    private static SymbolGrid LoadFromRpm(string path)
    {
        var doc = XDocument.Load(path);
        var map = doc.Root ?? throw new InvalidDataException("Missing XML root in .rpm file.");
        int w = int.Parse(map.Attribute("width")?.Value ?? "80");
        int h = int.Parse(map.Attribute("height")?.Value ?? "25");
        var cells = new char[w * h];
        Array.Fill(cells, '.');

        foreach (var cell in map.Elements("cell"))
        {
            int x = int.Parse(cell.Attribute("X")?.Value ?? "0");
            int y = int.Parse(cell.Attribute("Y")?.Value ?? "0");
            if ((uint)x >= (uint)w || (uint)y >= (uint)h) continue;

            char sym = '.';
            foreach (var obj in cell.Elements("object"))
            {
                string objName = obj.Attribute("Name")?.Value ?? "";
                if (objName.Contains("Wall", StringComparison.OrdinalIgnoreCase) ||
                    objName.Contains("Shale", StringComparison.OrdinalIgnoreCase) ||
                    objName.Contains("Limestone", StringComparison.OrdinalIgnoreCase) ||
                    objName.Contains("Rock", StringComparison.OrdinalIgnoreCase) ||
                    objName.Contains("Sandstone", StringComparison.OrdinalIgnoreCase) ||
                    objName.Contains("Slate", StringComparison.OrdinalIgnoreCase))
                {
                    sym = '#';
                    break;
                }
                if (objName.Contains("Stairs", StringComparison.OrdinalIgnoreCase) ||
                    objName.Contains("Ramp", StringComparison.OrdinalIgnoreCase))
                {
                    sym = '^';
                }
                else if (objName.Contains("Door", StringComparison.OrdinalIgnoreCase))
                {
                    sym = '+';
                }
            }
            cells[y * w + x] = sym;
        }

        return new SymbolGrid(Path.GetFileNameWithoutExtension(path), w, h, cells);
    }

    /// <summary>
    /// Converts a SymbolGrid into a CanyonMask:
    /// - '#' = potentially carvable rock; becomes Shell if 8-adjacent to non-rock (Air) or outer border
    /// - 'X' = pre-existing constructed wall -> always unbreachable Shell
    /// - ',', 'm', '~', 'T', '.', ' ' -> open canyon Air
    /// Also precomputes connected rock island IDs so connectivity is evaluated per rock mesa.
    /// </summary>
    public static CanyonMask FromSymbolGridToCanyon(SymbolGrid grid, bool pinOuterBorder = true)
    {
        int w = grid.Width;
        int h = grid.Height;
        int n = w * h;
        var baseCells = new MaskCell[n];

        for (int i = 0; i < n; i++)
        {
            char c = grid.Cells[i];
            baseCells[i] = c switch
            {
                '#' => MaskCell.Carvable,
                'X' => MaskCell.Shell,
                _ => MaskCell.Air
            };
        }

        var finalCells = (MaskCell[])baseCells.Clone();
        int carvable = 0;

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int idx = y * w + x;
                if (baseCells[idx] != MaskCell.Carvable) continue;

                bool touchesBoundary = pinOuterBorder && (x == 0 || y == 0 || x == w - 1 || y == h - 1);
                if (!touchesBoundary)
                {
                    for (int dy = -1; dy <= 1 && !touchesBoundary; dy++)
                    {
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int nx = x + dx;
                            int ny = y + dy;
                            if ((uint)nx < (uint)w && (uint)ny < (uint)h && baseCells[ny * w + nx] == MaskCell.Air)
                            {
                                touchesBoundary = true;
                                break;
                            }
                        }
                    }
                }

                if (touchesBoundary)
                    finalCells[idx] = MaskCell.Shell;
                else
                    carvable++;
            }
        }

        // Precompute 4-connected carvable rock islands (mesas)
        var islandIds = new int[n];
        Array.Fill(islandIds, -1);
        var queue = new int[n];
        var islandSizes = new List<int>();
        int islandCount = 0;

        for (int i = 0; i < n; i++)
        {
            if (finalCells[i] != MaskCell.Carvable || islandIds[i] != -1) continue;
            int id = islandCount++;
            int head = 0, tail = 0;
            queue[tail++] = i;
            islandIds[i] = id;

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
                    if (finalCells[ni] == MaskCell.Carvable && islandIds[ni] == -1)
                    {
                        islandIds[ni] = id;
                        queue[tail++] = ni;
                    }
                }
            }
            islandSizes.Add(tail);
        }

        // Choose the single rock mesa with the largest carvable wall mass; pin smaller splinters to solid rock.
        int primaryIsland = -1;
        int primarySize = 0;
        for (int k = 0; k < islandSizes.Count; k++)
        {
            if (islandSizes[k] > primarySize)
            {
                primarySize = islandSizes[k];
                primaryIsland = k;
            }
        }

        if (primaryIsland >= 0 && islandCount > 1)
        {
            carvable = 0;
            for (int i = 0; i < n; i++)
            {
                if (finalCells[i] == MaskCell.Carvable)
                {
                    if (islandIds[i] == primaryIsland)
                    {
                        islandIds[i] = 0;
                        carvable++;
                    }
                    else
                    {
                        // Leave non-primary rock splinters untouched as solid uncarved rock
                        finalCells[i] = MaskCell.Shell;
                        islandIds[i] = -1;
                    }
                }
            }
            islandCount = 1;
        }

        return new CanyonMask(grid.Name, w, h, finalCells, (char[])grid.Cells.Clone(), islandIds, islandCount, carvable);
    }

    public static CanyonMask[] GenerateQudCanyonSuite(int count = 6, int width = 80, int height = 25)
    {
        var suite = new CanyonMask[count];
        for (int c = 0; c < count; c++)
        {
            var rng = new FastRng(0xC0FFEE_0001UL + (ulong)c * 7919UL);
            var grid = new char[width * height];
            Array.Fill(grid, '#');

            bool horizontal = (c % 2 == 0);
            double phase = rng.NextDouble() * Math.PI * 2;
            double freq = 0.08 + rng.NextDouble() * 0.07;
            double amp = horizontal ? (2.5 + rng.NextDouble() * 3.0) : (6.0 + rng.NextDouble() * 7.0);
            double baseCenter = horizontal ? (height * (0.35 + rng.NextDouble() * 0.30)) : (width * (0.35 + rng.NextDouble() * 0.30));
            double halfWidth = horizontal ? (2.2 + rng.NextDouble() * 1.4) : (4.0 + rng.NextDouble() * 2.5);

            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    double primary = horizontal ? x : y;
                    double cross = horizontal ? y : x;
                    double center = baseCenter + Math.Sin(primary * freq + phase) * amp
                                               + Math.Cos(primary * freq * 2.1 + phase * 0.5) * (amp * 0.35);
                    double localW = halfWidth + Math.Sin(primary * 0.17 + c) * 1.1;

                    if (Math.Abs(cross - center) <= localW)
                        grid[y * width + x] = 'm';
                }
            }

            if (c >= 2)
            {
                int rx = 18 + rng.NextInt(width - 36);
                int ry = 6 + rng.NextInt(height - 12);
                double radX = 5 + rng.NextDouble() * 4;
                double radY = 2.5 + rng.NextDouble() * 2.5;
                for (int y = 0; y < height; y++)
                {
                    for (int x = 0; x < width; x++)
                    {
                        double dx = (x - rx) / radX;
                        double dy = (y - ry) / radY;
                        if (dx * dx + dy * dy <= 1.0)
                            grid[y * width + x] = ',';
                    }
                }
            }

            var sg = new SymbolGrid($"synth_canyon_{c + 1}", width, height, grid);
            suite[c] = FromSymbolGridToCanyon(sg, pinOuterBorder: true);
        }
        return suite;
    }
}
