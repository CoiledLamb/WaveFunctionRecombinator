using System.Buffers.Binary;
using System.IO.Compression;
using WfrQud.Export;

namespace WfrQud.Core;

/// <summary>
/// A discrete K-color bitmap (2..16 colors) preserving the exact original RGB palette
/// so solved PNGs export back in the exact colors the user drew.
/// </summary>
public sealed record IndexedBitmap(
    string Name,
    int Width,
    int Height,
    byte[] Pixels,               // values in 0..Palette.Length-1
    PngRenderer.Rgba[] Palette,  // sorted darkest -> brightest (index 0 = background by default)
    byte BackgroundColorIndex = 0
);

/// <summary>
/// Zero-dependency pure-C# PNG decoder supporting standard 8-bit Grayscale, RGB,
/// Indexed-Palette, Grayscale+Alpha, and RGBA PNGs (all 5 scanline filters).
/// </summary>
public static class PngDecoder
{
    public static (int Width, int Height, byte[] Rgba) LoadPng(string path)
    {
        byte[] file = File.ReadAllBytes(path);
        if (file.Length < 33 || file[0] != 137 || file[1] != 80 || file[2] != 78 || file[3] != 71)
            throw new InvalidDataException($"Not a valid PNG file: {path}");

        int width = 0, height = 0;
        byte bitDepth = 0, colorType = 0, interlace = 0;
        byte[]? palette = null;
        using var idat = new MemoryStream();

        int pos = 8;
        while (pos + 12 <= file.Length)
        {
            int len = BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(pos, 4));
            string type = System.Text.Encoding.ASCII.GetString(file, pos + 4, 4);
            int dataStart = pos + 8;
            if (dataStart + len + 4 > file.Length) break;

            if (type == "IHDR")
            {
                width = BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(dataStart, 4));
                height = BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(dataStart + 4, 4));
                bitDepth = file[dataStart + 8];
                colorType = file[dataStart + 9];
                interlace = file[dataStart + 12];
            }
            else if (type == "PLTE")
            {
                palette = new byte[len];
                Buffer.BlockCopy(file, dataStart, palette, 0, len);
            }
            else if (type == "IDAT")
            {
                idat.Write(file, dataStart, len);
            }
            else if (type == "IEND")
            {
                break;
            }

            pos = dataStart + len + 4;
        }

        if (width <= 0 || height <= 0)
            throw new InvalidDataException($"Invalid PNG dimensions in {path}");
        if (bitDepth != 8 || interlace != 0)
            throw new NotSupportedException($"Only non-interlaced 8-bit PNGs are supported (got bitDepth={bitDepth}, interlace={interlace}).");

        int bpp = colorType switch
        {
            0 => 1,
            2 => 3,
            3 => 1,
            4 => 2,
            6 => 4,
            _ => throw new NotSupportedException($"Unsupported PNG colorType {colorType}")
        };

        idat.Position = 0;
        using var zlib = new ZLibStream(idat, CompressionMode.Decompress);
        int stride = width * bpp;
        byte[] raw = new byte[height * (stride + 1)];
        int readTotal = 0;
        while (readTotal < raw.Length)
        {
            int r = zlib.Read(raw, readTotal, raw.Length - readTotal);
            if (r == 0) break;
            readTotal += r;
        }

        byte[] prev = new byte[stride];
        byte[] curr = new byte[stride];
        byte[] rgba = new byte[width * height * 4];

        for (int y = 0; y < height; y++)
        {
            int srcRow = y * (stride + 1);
            byte filter = raw[srcRow];
            Buffer.BlockCopy(raw, srcRow + 1, curr, 0, stride);

            for (int x = 0; x < stride; x++)
            {
                byte a = x >= bpp ? curr[x - bpp] : (byte)0;
                byte b = prev[x];
                byte c = (x >= bpp) ? prev[x - bpp] : (byte)0;
                curr[x] = filter switch
                {
                    0 => curr[x],
                    1 => (byte)(curr[x] + a),
                    2 => (byte)(curr[x] + b),
                    3 => (byte)(curr[x] + ((a + b) >> 1)),
                    4 => (byte)(curr[x] + Paeth(a, b, c)),
                    _ => curr[x]
                };
            }

            int dstRow = y * width * 4;
            for (int x = 0; x < width; x++)
            {
                byte r = 0, g = 0, b = 0, a = 255;
                switch (colorType)
                {
                    case 0:
                        r = g = b = curr[x];
                        break;
                    case 2:
                        r = curr[x * 3]; g = curr[x * 3 + 1]; b = curr[x * 3 + 2];
                        break;
                    case 3:
                        int pi = curr[x] * 3;
                        if (palette is not null && pi + 2 < palette.Length)
                        { r = palette[pi]; g = palette[pi + 1]; b = palette[pi + 2]; }
                        break;
                    case 4:
                        r = g = b = curr[x * 2]; a = curr[x * 2 + 1];
                        break;
                    case 6:
                        r = curr[x * 4]; g = curr[x * 4 + 1]; b = curr[x * 4 + 2]; a = curr[x * 4 + 3];
                        break;
                }
                int di = dstRow + x * 4;
                rgba[di] = r; rgba[di + 1] = g; rgba[di + 2] = b; rgba[di + 3] = a;
            }

            (prev, curr) = (curr, prev);
        }

        return (width, height, rgba);
    }

    private static byte Paeth(byte a, byte b, byte c)
    {
        int p = a + b - c;
        int pa = Math.Abs(p - a);
        int pb = Math.Abs(p - b);
        int pc = Math.Abs(p - c);
        if (pa <= pb && pa <= pc) return a;
        return pb <= pc ? b : c;
    }

    /// <summary>
    /// Loads ANY 2..16 color PNG into an IndexedBitmap, preserving its exact RGB palette
    /// (sorted by luminance so index 0 is darkest / background by convention).
    /// </summary>
    public static IndexedBitmap LoadIndexedPng(string path, bool autoCropBorder = true, int maxColors = 16)
    {
        var (w, h, rgba) = LoadPng(path);
        var colorCounts = new Dictionary<PngRenderer.Rgba, int>();
        var rawColors = new PngRenderer.Rgba[w * h];

        for (int i = 0; i < w * h; i++)
        {
            byte a = rgba[i * 4 + 3];
            var col = a < 128
                ? new PngRenderer.Rgba(0, 0, 0, 255)
                : new PngRenderer.Rgba(rgba[i * 4], rgba[i * 4 + 1], rgba[i * 4 + 2], 255);
            rawColors[i] = col;
            colorCounts.TryGetValue(col, out int cnt);
            colorCounts[col] = cnt + 1;
        }

        // If > maxColors (e.g. anti-aliased PNG), keep top maxColors most frequent and snap others to nearest RGB
        var topPalette = colorCounts
            .OrderByDescending(kv => kv.Value)
            .Take(maxColors)
            .Select(kv => kv.Key)
            .OrderBy(c => 0.299 * c.R + 0.587 * c.G + 0.114 * c.B) // darkest -> brightest
            .ToArray();

        if (topPalette.Length < 2)
            throw new InvalidDataException($"PNG {path} must have at least 2 distinct colors.");

        var colorToIdx = new Dictionary<PngRenderer.Rgba, byte>();
        for (int i = 0; i < topPalette.Length; i++)
            colorToIdx[topPalette[i]] = (byte)i;

        var pixels = new byte[w * h];
        for (int i = 0; i < w * h; i++)
        {
            var col = rawColors[i];
            if (!colorToIdx.TryGetValue(col, out byte idx))
            {
                // Snap to nearest palette color
                int bestDist = int.MaxValue;
                byte bestIdx = 0;
                for (int p = 0; p < topPalette.Length; p++)
                {
                    int dr = col.R - topPalette[p].R;
                    int dg = col.G - topPalette[p].G;
                    int db = col.B - topPalette[p].B;
                    int dist = dr * dr + dg * dg + db * db;
                    if (dist < bestDist) { bestDist = dist; bestIdx = (byte)p; }
                }
                idx = bestIdx;
            }
            pixels[i] = idx;
        }

        // Detect dominant border color as the background index
        var borderCounts = new int[topPalette.Length];
        for (int x = 0; x < w; x++) { borderCounts[pixels[x]]++; borderCounts[pixels[(h - 1) * w + x]]++; }
        for (int y = 0; y < h; y++) { borderCounts[pixels[y * w]]++; borderCounts[pixels[y * w + (w - 1)]]++; }
        byte bgIdx = 0;
        int bgMax = -1;
        for (int p = 0; p < topPalette.Length; p++)
            if (borderCounts[p] > bgMax) { bgMax = borderCounts[p]; bgIdx = (byte)p; }

        var bmp = new IndexedBitmap(Path.GetFileNameWithoutExtension(path), w, h, pixels, topPalette, bgIdx);
        return autoCropBorder ? AutoCropBorder(bmp, margin: 1) : bmp;
    }

    public static IndexedBitmap LoadIndexedFromSymbolGrid(SymbolGrid grid, bool autoCropBorder = false)
    {
        var distinct = grid.Cells.Distinct().ToArray();
        // Order standard symbols nicely: '#' rock = 0, '.' floor = 1, '=' hall = 2, others after
        Array.Sort(distinct, (a, b) => SymbolOrder(a).CompareTo(SymbolOrder(b)));

        var map = new Dictionary<char, byte>();
        var palette = new PngRenderer.Rgba[distinct.Length];
        for (int i = 0; i < distinct.Length; i++)
        {
            map[distinct[i]] = (byte)i;
            palette[i] = distinct[i] switch
            {
                '#' => new PngRenderer.Rgba(0, 0, 0),
                '.' => new PngRenderer.Rgba(128, 128, 128),
                '=' => new PngRenderer.Rgba(255, 255, 255),
                '~' => new PngRenderer.Rgba(24, 74, 130),
                ',' => new PngRenderer.Rgba(210, 185, 125),
                'T' => new PngRenderer.Rgba(48, 130, 72),
                '^' => new PngRenderer.Rgba(224, 122, 61),
                _ => new PngRenderer.Rgba((byte)((i * 73 + 40) % 256), (byte)((i * 137 + 60) % 256), (byte)((i * 191 + 80) % 256))
            };
        }

        var pixels = new byte[grid.Width * grid.Height];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = map[grid.Cells[i]];

        var bmp = new IndexedBitmap(grid.Name, grid.Width, grid.Height, pixels, palette, BackgroundColorIndex: 0);
        return autoCropBorder ? AutoCropBorder(bmp, margin: 1) : bmp;
    }

    private static int SymbolOrder(char c) => c switch { '#' => 0, '.' => 1, '=' => 2, _ => 10 + c };

    public static IndexedBitmap AutoCropBorder(IndexedBitmap bmp, int margin = 1)
    {
        int w = bmp.Width, h = bmp.Height;
        byte bg = bmp.BackgroundColorIndex;
        int minX = w, maxX = -1, minY = h, maxY = -1;

        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                if (bmp.Pixels[y * w + x] != bg)
                {
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }

        if (maxX < minX || maxY < minY) return bmp;
        int nw = (maxX - minX + 1) + 2 * margin;
        int nh = (maxY - minY + 1) + 2 * margin;
        if (nw >= w && nh >= h) return bmp;

        var cropped = new byte[nw * nh];
        Array.Fill(cropped, bg);
        for (int y = minY; y <= maxY; y++)
            for (int x = minX; x <= maxX; x++)
                cropped[((y - minY) + margin) * nw + ((x - minX) + margin)] = bmp.Pixels[y * w + x];

        return bmp with { Width = nw, Height = nh, Pixels = cropped };
    }

    public static void SaveIndexedPng(byte[] pixels, int w, int h, PngRenderer.Rgba[] palette, string path)
    {
        var canvas = new PngRenderer.PixelCanvas(w, h, palette[0]);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                canvas.SetPixel(x, y, palette[pixels[y * w + x]]);
        canvas.SavePng(path);
    }

    public static SymbolGrid Load3ColorBitmapFromPng(string path, bool autoCropBorder = true)
    {
        var bmp = LoadIndexedPng(path, autoCropBorder, maxColors: 3);
        var cells = new char[bmp.Width * bmp.Height];
        for (int i = 0; i < cells.Length; i++)
            cells[i] = bmp.Pixels[i] switch { 0 => '#', 1 => '.', _ => '=' };
        return new SymbolGrid(bmp.Name, bmp.Width, bmp.Height, cells);
    }

    public static SymbolGrid AutoCropRockBorder(SymbolGrid grid, int margin = 1)
    {
        var bmp = LoadIndexedFromSymbolGrid(grid, autoCropBorder: false);
        var cropped = AutoCropBorder(bmp, margin);
        var cells = new char[cropped.Width * cropped.Height];
        for (int i = 0; i < cells.Length; i++)
            cells[i] = cropped.Pixels[i] switch { 0 => '#', 1 => '.', _ => '=' };
        return new SymbolGrid(cropped.Name, cropped.Width, cropped.Height, cells);
    }
}
