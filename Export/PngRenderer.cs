using System.Buffers.Binary;
using System.IO.Compression;
using WfrQud.Core;

namespace WfrQud.Export;

/// <summary>
/// Zero-dependency pure-C# pixel-art PNG renderer (16x16 px per tile) for Caves of Qud
/// canyon warrens, MAP-Elites dial spectrums, and Test 1 bitmap decodes.
/// </summary>
public static class PngRenderer
{
    public readonly record struct Rgba(byte R, byte G, byte B, byte A = 255)
    {
        public static Rgba FromHex(string hex)
        {
            hex = hex.TrimStart('#');
            byte r = Convert.ToByte(hex[0..2], 16);
            byte g = Convert.ToByte(hex[2..4], 16);
            byte b = Convert.ToByte(hex[4..6], 16);
            return new Rgba(r, g, b, 255);
        }

        public Rgba Shade(double factor) => new(
            (byte)Math.Clamp((int)(R * factor), 0, 255),
            (byte)Math.Clamp((int)(G * factor), 0, 255),
            (byte)Math.Clamp((int)(B * factor), 0, 255),
            A);
    }

    /// <summary>A palette as JSON-ready [r, g, b, a] arrays, so pages can export the exact colors, alpha included.</summary>
    public static int[][] PaletteToJson(Rgba[] palette)
        => palette.Select(c => new[] { (int)c.R, (int)c.G, (int)c.B, (int)c.A }).ToArray();

    public sealed class PixelCanvas
    {
        public int Width { get; }
        public int Height { get; }
        public byte[] Pixels { get; } // RGBA

        public PixelCanvas(int width, int height, Rgba bg)
        {
            Width = width;
            Height = height;
            Pixels = new byte[width * height * 4];
            FillRect(0, 0, width, height, bg);
        }

        public void SetPixel(int x, int y, Rgba c)
        {
            if ((uint)x >= (uint)Width || (uint)y >= (uint)Height) return;
            int idx = (y * Width + x) * 4;
            Pixels[idx] = c.R;
            Pixels[idx + 1] = c.G;
            Pixels[idx + 2] = c.B;
            Pixels[idx + 3] = c.A;
        }

        public void FillRect(int x, int y, int w, int h, Rgba c)
        {
            int x0 = Math.Max(0, x), y0 = Math.Max(0, y);
            int x1 = Math.Min(Width, x + w), y1 = Math.Min(Height, y + h);
            for (int py = y0; py < y1; py++)
            {
                int row = py * Width;
                for (int px = x0; px < x1; px++)
                {
                    int idx = (row + px) * 4;
                    Pixels[idx] = c.R;
                    Pixels[idx + 1] = c.G;
                    Pixels[idx + 2] = c.B;
                    Pixels[idx + 3] = c.A;
                }
            }
        }

        public void DrawBorder(int x, int y, int w, int h, Rgba c)
        {
            FillRect(x, y, w, 1, c);
            FillRect(x, y + h - 1, w, 1, c);
            FillRect(x, y, 1, h, c);
            FillRect(x + w - 1, y, 1, h, c);
        }

        public void Blit(PixelCanvas src, int dstX, int dstY)
        {
            for (int sy = 0; sy < src.Height; sy++)
            {
                int dy = dstY + sy;
                if ((uint)dy >= (uint)Height) continue;
                int srcRow = sy * src.Width * 4;
                int dstRow = dy * Width * 4;
                for (int sx = 0; sx < src.Width; sx++)
                {
                    int dx = dstX + sx;
                    if ((uint)dx >= (uint)Width) continue;
                    int si = srcRow + sx * 4;
                    int di = dstRow + dx * 4;
                    Pixels[di] = src.Pixels[si];
                    Pixels[di + 1] = src.Pixels[si + 1];
                    Pixels[di + 2] = src.Pixels[si + 2];
                    Pixels[di + 3] = src.Pixels[si + 3];
                }
            }
        }

        /// <summary>The canvas as PNG file bytes.</summary>
        public byte[] ToPngBytes()
        {
            using var ms = new MemoryStream();
            WritePng(ms, Width, Height, Pixels);
            return ms.ToArray();
        }

        public void SavePng(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var fs = File.Create(path);
            WritePng(fs, Width, Height, Pixels);
        }
    }

    public static PixelCanvas RenderCanyonMap(
        Tileset tileset,
        int[] grid,
        CanyonMask mask,
        byte[]? roomTags = null,
        int tileSize = 14)
    {
        var canvas = new PixelCanvas(mask.Width * tileSize, mask.Height * tileSize, new Rgba(15, 20, 26));

        for (int y = 0; y < mask.Height; y++)
        {
            for (int x = 0; x < mask.Width; x++)
            {
                int i = y * mask.Width + x;
                int px = x * tileSize;
                int py = y * tileSize;
                uint hash = Hash2D(x, y);

                var mCell = mask.Cells[i];
                char orig = mask.OriginalChars[i];

                if (mCell == MaskCell.Air)
                {
                    DrawCanyonTerrainTile(canvas, px, py, tileSize, orig, hash);
                    continue;
                }

                if (mCell == MaskCell.Shell)
                {
                    if (orig == 'X')
                        DrawConstructedWallTile(canvas, px, py, tileSize);
                    else
                        DrawCliffShellTile(canvas, px, py, tileSize, hash);
                    continue;
                }

                var tile = tileset.Tiles[grid[i]];
                byte tag = roomTags is not null ? roomTags[i] : (byte)0;

                switch (tile.Role)
                {
                    case TileRole.Rock:
                        DrawSolidRockTile(canvas, px, py, tileSize, hash);
                        break;
                    case TileRole.Floor:
                        DrawRoomFloorTile(canvas, px, py, tileSize, tag == 3, hash);
                        break;
                    case TileRole.Pillar:
                        DrawRoomFloorTile(canvas, px, py, tileSize, tag == 3, hash);
                        DrawPillarOverlay(canvas, px, py, tileSize);
                        break;
                    case TileRole.Door:
                        DrawDoorTile(canvas, px, py, tileSize, tile.Sockets);
                        break;
                    case TileRole.Hall:
                        DrawHallTile(canvas, px, py, tileSize, tile.Sockets);
                        break;
                    default:
                        canvas.FillRect(px, py, tileSize, tileSize, Rgba.FromHex(tile.Color));
                        break;
                }
            }
        }

        return canvas;
    }

    public static PixelCanvas RenderTest1Grid(
        Tileset tileset,
        int[] grid,
        int width,
        int height,
        int tileSize = 14,
        int pinX = -1,
        int pinY = -1,
        int pinW = 0,
        int pinH = 0)
    {
        var canvas = new PixelCanvas(width * tileSize, height * tileSize, new Rgba(15, 20, 26));
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int i = y * width + x;
                var tile = tileset.Tiles[grid[i]];
                int px = x * tileSize;
                int py = y * tileSize;
                var baseCol = Rgba.FromHex(tile.Color);

                canvas.FillRect(px, py, tileSize, tileSize, baseCol);
                // Crisp subtle bevel on foreground tiles
                if (tile.Role == TileRole.Ramp)
                {
                    canvas.FillRect(px + 1, py + 1, tileSize - 2, 2, baseCol.Shade(1.22));
                    canvas.FillRect(px + 1, py + tileSize - 3, tileSize - 2, 2, baseCol.Shade(0.75));
                    canvas.FillRect(px + tileSize / 2 - 1, py + tileSize / 2 - 1, 3, 3, new Rgba(255, 244, 200));
                }
                else
                {
                    canvas.DrawBorder(px, py, tileSize, tileSize, baseCol.Shade(0.86));
                }
            }
        }

        // Optional subtle highlight frame around pinned target region
        if (pinX >= 0 && pinW > 0 && pinH > 0)
        {
            var cyan = new Rgba(78, 205, 196);
            canvas.DrawBorder(pinX * tileSize, pinY * tileSize, pinW * tileSize, pinH * tileSize, cyan);
            canvas.DrawBorder(pinX * tileSize + 1, pinY * tileSize + 1, pinW * tileSize - 2, pinH * tileSize - 2, cyan);
        }

        return canvas;
    }

    public static PixelCanvas RenderSymbolSubject(SymbolGrid subject, int tileSize = 18)
    {
        char bg = subject.Cells.GroupBy(c => c).OrderByDescending(g => g.Count()).First().Key;
        var canvas = new PixelCanvas(subject.Width * tileSize, subject.Height * tileSize, new Rgba(16, 23, 32));
        for (int y = 0; y < subject.Height; y++)
        {
            for (int x = 0; x < subject.Width; x++)
            {
                char c = subject.Cells[y * subject.Width + x];
                bool isFg = c != bg;
                var col = isFg ? new Rgba(233, 196, 106) : new Rgba(22, 32, 42);
                int px = x * tileSize, py = y * tileSize;
                canvas.FillRect(px, py, tileSize, tileSize, col);
                if (isFg)
                {
                    canvas.FillRect(px + 1, py + 1, tileSize - 2, 2, col.Shade(1.2));
                    canvas.FillRect(px + 1, py + tileSize - 3, tileSize - 2, 2, col.Shade(0.75));
                    canvas.FillRect(px + tileSize / 2 - 1, py + tileSize / 2 - 1, 3, 3, new Rgba(255, 245, 205));
                }
                else
                {
                    canvas.DrawBorder(px, py, tileSize, tileSize, col.Shade(0.85));
                }
            }
        }
        return canvas;
    }

    /// <summary>
    /// Stacks multiple rendered panels into a clean grid contact sheet with dark borders.
    /// </summary>
    public static PixelCanvas ComposeGrid(PixelCanvas[] panels, int cols, int padding = 16)
    {
        int rows = (panels.Length + cols - 1) / cols;
        int cellW = panels.Max(p => p.Width);
        int cellH = panels.Max(p => p.Height);

        int totalW = padding + cols * (cellW + padding);
        int totalH = padding + rows * (cellH + padding);
        var sheet = new PixelCanvas(totalW, totalH, new Rgba(10, 14, 19));
        var frameCol = new Rgba(58, 76, 94);

        for (int i = 0; i < panels.Length; i++)
        {
            int r = i / cols;
            int c = i % cols;
            int ox = padding + c * (cellW + padding) + (cellW - panels[i].Width) / 2;
            int oy = padding + r * (cellH + padding) + (cellH - panels[i].Height) / 2;
            sheet.Blit(panels[i], ox, oy);
            sheet.DrawBorder(ox - 2, oy - 2, panels[i].Width + 4, panels[i].Height + 4, frameCol);
        }

        return sheet;
    }

    private static void DrawCanyonTerrainTile(PixelCanvas c, int px, int py, int s, char orig, uint h)
    {
        if (orig == '~')
        {
            var water = new Rgba(24, 74, 118);
            var wave = new Rgba(54, 130, 188);
            c.FillRect(px, py, s, s, water);
            int wy = py + 3 + (int)(h % 4);
            c.FillRect(px + 2, wy, s - 5, 2, wave);
            c.FillRect(px + 4, py + s - 4, s - 6, 1, wave.Shade(0.85));
        }
        else if (orig == 'T')
        {
            c.FillRect(px, py, s, s, new Rgba(20, 31, 27));
            c.FillRect(px + s / 2 - 1, py + s - 5, 3, 4, new Rgba(92, 66, 44));
            c.FillRect(px + 2, py + 2, s - 4, s - 6, new Rgba(42, 114, 79));
            c.FillRect(px + 4, py + 3, s - 8, 3, new Rgba(74, 162, 118));
        }
        else if (orig == 'm')
        {
            var col = new Rgba(24, 32, 41);
            c.FillRect(px, py, s, s, col);
            if ((h & 3) == 0)
                c.SetPixel(px + 2 + (int)((h >> 2) % (uint)(s - 4)), py + 2 + (int)((h >> 6) % (uint)(s - 4)), new Rgba(39, 51, 64));
        }
        else
        {
            var col = new Rgba(17, 23, 30);
            c.FillRect(px, py, s, s, col);
            if ((h & 7) == 0)
                c.SetPixel(px + 2 + (int)((h >> 3) % (uint)(s - 4)), py + 2 + (int)((h >> 7) % (uint)(s - 4)), new Rgba(31, 41, 52));
        }
    }

    private static void DrawCliffShellTile(PixelCanvas c, int px, int py, int s, uint h)
    {
        var baseCol = new Rgba(76, 65, 55);
        c.FillRect(px, py, s, s, baseCol);
        c.FillRect(px, py, s, 2, baseCol.Shade(1.22));
        c.FillRect(px, py + s - 2, s, 2, baseCol.Shade(0.72));
        c.FillRect(px + 2 + (int)(h % 4), py + 4 + (int)((h >> 4) % 4), 3, 2, baseCol.Shade(0.82));
    }

    private static void DrawConstructedWallTile(PixelCanvas c, int px, int py, int s)
    {
        var stone = new Rgba(128, 112, 95);
        c.FillRect(px, py, s, s, stone);
        c.DrawBorder(px, py, s, s, stone.Shade(0.65));
        c.FillRect(px + 1, py + s / 2, s - 2, 1, stone.Shade(0.7));
        c.FillRect(px + s / 2, py + 1, 1, s / 2, stone.Shade(0.7));
    }

    private static void DrawSolidRockTile(PixelCanvas c, int px, int py, int s, uint h)
    {
        var rock = new Rgba(42, 37, 33);
        c.FillRect(px, py, s, s, rock);
        if ((h & 3) == 0)
            c.FillRect(px + 2 + (int)((h >> 2) % (uint)(s - 5)), py + 2 + (int)((h >> 6) % (uint)(s - 5)), 2, 2, new Rgba(54, 48, 43));
    }

    private static void DrawRoomFloorTile(PixelCanvas c, int px, int py, int s, bool outOfRange, uint h)
    {
        var floor = outOfRange ? new Rgba(214, 108, 79) : new Rgba(222, 184, 108);
        c.FillRect(px, py, s, s, floor);
        c.DrawBorder(px, py, s, s, floor.Shade(0.88));
        if ((h & 3) == 0)
            c.SetPixel(px + 3 + (int)((h >> 2) % (uint)(s - 6)), py + 3 + (int)((h >> 6) % (uint)(s - 6)), floor.Shade(0.82));
    }

    private static void DrawPillarOverlay(PixelCanvas c, int px, int py, int s)
    {
        int m = Math.Max(3, s / 4);
        var pillar = new Rgba(134, 110, 74);
        c.FillRect(px + m, py + m, s - 2 * m, s - 2 * m, pillar);
        c.FillRect(px + m, py + m, s - 2 * m, 2, pillar.Shade(1.25));
        c.DrawBorder(px + m, py + m, s - 2 * m, s - 2 * m, pillar.Shade(0.6));
    }

    private static void DrawDoorTile(PixelCanvas c, int px, int py, int s, string[] sockets)
    {
        var floor = new Rgba(222, 184, 108);
        var amber = new Rgba(226, 134, 58);
        var frame = new Rgba(140, 76, 30);
        c.FillRect(px, py, s, s, floor);
        c.FillRect(px + 2, py + 2, s - 4, s - 4, amber);
        c.DrawBorder(px + 2, py + 2, s - 4, s - 4, frame);

        // Draw directional threshold connector toward the H socket
        int mid = s / 2;
        if (sockets[Dir.North] == "H") c.FillRect(px + mid - 2, py, 4, 3, new Rgba(78, 205, 196));
        if (sockets[Dir.South] == "H") c.FillRect(px + mid - 2, py + s - 3, 4, 3, new Rgba(78, 205, 196));
        if (sockets[Dir.West] == "H") c.FillRect(px, py + mid - 2, 3, 4, new Rgba(78, 205, 196));
        if (sockets[Dir.East] == "H") c.FillRect(px + s - 3, py + mid - 2, 3, 4, new Rgba(78, 205, 196));
    }

    private static void DrawHallTile(PixelCanvas c, int px, int py, int s, string[] sockets)
    {
        var rockBg = new Rgba(42, 37, 33);
        var hall = new Rgba(62, 158, 146);
        var hi = new Rgba(104, 204, 192);
        c.FillRect(px, py, s, s, rockBg);

        int pad = Math.Max(2, s / 5);
        int core = s - 2 * pad;
        c.FillRect(px + pad, py + pad, core, core, hall);
        c.FillRect(px + pad + 1, py + pad + 1, Math.Max(1, core - 2), Math.Max(1, core - 2), hi);

        if (sockets[Dir.North] == "H") c.FillRect(px + pad, py, core, pad + 1, hall);
        if (sockets[Dir.South] == "H") c.FillRect(px + pad, py + s - pad - 1, core, pad + 1, hall);
        if (sockets[Dir.West] == "H") c.FillRect(px, py + pad, pad + 1, core, hall);
        if (sockets[Dir.East] == "H") c.FillRect(px + s - pad - 1, py + pad, pad + 1, core, hall);
    }

    private static uint Hash2D(int x, int y)
    {
        uint h = (uint)(x * 374761393 + y * 668265263);
        h = (h ^ (h >> 13)) * 1274126177U;
        return h ^ (h >> 16);
    }

    // --- Minimal standard RGBA PNG encoder using System.IO.Compression.ZLibStream ---

    private static void WritePng(Stream stream, int width, int height, byte[] rgba)
    {
        // PNG Signature
        stream.Write([137, 80, 78, 71, 13, 10, 26, 10]);

        // IHDR
        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(0, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4, 4), height);
        ihdr[8] = 8; // bit depth
        ihdr[9] = 6; // color type RGBA
        ihdr[10] = 0; // compression
        ihdr[11] = 0; // filter
        ihdr[12] = 0; // interlace
        WriteChunk(stream, "IHDR"u8, ihdr);

        // IDAT (filter byte 0 per scanline + zlib deflate)
        using var idatMs = new MemoryStream();
        using (var zlib = new ZLibStream(idatMs, CompressionLevel.Fastest, leaveOpen: true))
        {
            int stride = width * 4;
            var rowBuf = new byte[stride + 1];
            rowBuf[0] = 0; // filter: None
            for (int y = 0; y < height; y++)
            {
                Buffer.BlockCopy(rgba, y * stride, rowBuf, 1, stride);
                zlib.Write(rowBuf, 0, rowBuf.Length);
            }
        }
        WriteChunk(stream, "IDAT"u8, idatMs.ToArray());

        // IEND
        WriteChunk(stream, "IEND"u8, []);
    }

    private static void WriteChunk(Stream stream, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> lenBuf = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(lenBuf, data.Length);
        stream.Write(lenBuf);
        stream.Write(type);
        stream.Write(data);

        uint crc = ComputeCrc32(type, data);
        Span<byte> crcBuf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBuf, crc);
        stream.Write(crcBuf);
    }

    private static readonly uint[] CrcTable = BuildCrcTable();

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320U ^ (c >> 1) : (c >> 1);
            table[n] = c;
        }
        return table;
    }

    private static uint ComputeCrc32(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        uint c = 0xFFFFFFFFU;
        foreach (byte x in a) c = CrcTable[(c ^ x) & 0xFF] ^ (c >> 8);
        foreach (byte x in b) c = CrcTable[(c ^ x) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFU;
    }
}
