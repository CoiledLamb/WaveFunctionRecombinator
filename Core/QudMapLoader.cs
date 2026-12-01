using System.Text.Json;
using System.Xml.Linq;

namespace WfrQud.Core;

public sealed record SymbolGrid(string Name, int Width, int Height, char[] Cells);

/// <summary>
/// Loads ASCII grids, Caves of Qud .rpm XML map files, and TFWarrenDumps zone JSON grids.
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
    /// Key: # rock, X constructed wall, , open ground, m marker floor, ~ water, T tree.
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
}
