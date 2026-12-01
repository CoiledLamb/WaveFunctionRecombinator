using System.Buffers.Binary;
using System.IO.Compression;
using WfrQud.Core;

namespace WfrQud.Export;

/// <summary>
/// Zero-dependency pure-C# pixel-art PNG renderer for MAP-Elites sheets and Test 1 bitmap decodes.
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
