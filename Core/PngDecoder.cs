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
    PngRenderer.Rgba[] Palette,  // sorted darkest -> brightest (a transparent entry sorts first); roles never depend on this order
    byte BackgroundColorIndex = 0  // detected from the border pixels, not assumed to be 0
);

/// <summary>
/// Zero-dependency pure-C# PNG decoder supporting standard 8-bit Grayscale, RGB,
/// Indexed-Palette, Grayscale+Alpha, and RGBA PNGs (all 5 scanline filters).
/// </summary>
public static class PngDecoder
{
    /// <summary>Largest image (in pixels) the decoder will allocate for.</summary>
    public const int MaxPixels = 4096 * 4096;

    public static (int Width, int Height, byte[] Rgba) LoadPng(string path)
        => DecodePng(File.ReadAllBytes(path), path);

    /// <summary>
    /// Decodes a non-interlaced PNG held in memory. Handles every standard color type at every
    /// legal bit depth (1/2/4/8/16), including packed indexed pixel art and tRNS transparency.
    /// 16-bit samples are reduced to their high byte.
    /// </summary>
    public static (int Width, int Height, byte[] Rgba) DecodePng(byte[] file, string sourceName = "PNG data")
    {
        ReadOnlySpan<byte> signature = [137, 80, 78, 71, 13, 10, 26, 10];
        if (file.Length < 33 || !file.AsSpan(0, 8).SequenceEqual(signature))
            throw new InvalidDataException($"Not a valid PNG file: {sourceName}");

        int width = 0, height = 0;
        int bitDepth = 0, colorType = 0, interlace = 0;
        bool sawHeader = false;
        byte[]? palette = null;
        byte[]? trns = null;
        using var idat = new MemoryStream();

        long pos = 8;
        while (pos + 12 <= file.Length)
        {
            long len = BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan((int)pos, 4));
            string type = System.Text.Encoding.ASCII.GetString(file, (int)pos + 4, 4);
            long dataStart = pos + 8;
            if (dataStart + len + 4 > file.Length)
                throw new InvalidDataException($"Truncated '{type}' chunk in {sourceName}");
            int ds = (int)dataStart, dl = (int)len;

            if (type == "IHDR")
            {
                if (dl < 13) throw new InvalidDataException($"Malformed IHDR chunk in {sourceName}");
                width = BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(ds, 4));
                height = BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(ds + 4, 4));
                bitDepth = file[ds + 8];
                colorType = file[ds + 9];
                interlace = file[ds + 12];
                sawHeader = true;
            }
            else if (type == "PLTE")
            {
                palette = file.AsSpan(ds, dl).ToArray();
            }
            else if (type == "tRNS")
            {
                trns = file.AsSpan(ds, dl).ToArray();
            }
            else if (type == "IDAT")
            {
                idat.Write(file, ds, dl);
            }
            else if (type == "IEND")
            {
                break;
            }

            pos = dataStart + len + 4;
        }

        if (!sawHeader || width <= 0 || height <= 0)
            throw new InvalidDataException($"Invalid PNG dimensions in {sourceName}");
        if ((long)width * height > MaxPixels)
            throw new InvalidDataException($"PNG {sourceName} is {width}x{height}, larger than the {MaxPixels:N0}-pixel limit.");
        if (interlace != 0)
            throw new NotSupportedException("Interlaced (Adam7) PNGs are not supported; re-save without interlacing.");

        int channels = colorType switch
        {
            0 => 1,
            2 => 3,
            3 => 1,
            4 => 2,
            6 => 4,
            _ => throw new NotSupportedException($"Unsupported PNG colorType {colorType}")
        };
        bool depthOk = colorType switch
        {
            0 => bitDepth is 1 or 2 or 4 or 8 or 16,
            3 => bitDepth is 1 or 2 or 4 or 8,
            _ => bitDepth is 8 or 16
        };
        if (!depthOk)
            throw new InvalidDataException($"PNG {sourceName} has illegal bitDepth {bitDepth} for colorType {colorType}.");
        if (colorType == 3 && palette is null)
            throw new InvalidDataException($"Indexed PNG {sourceName} has no PLTE chunk.");

        int bitsPerPixel = channels * bitDepth;
        int bpp = Math.Max(1, bitsPerPixel / 8);                      // filter distance in bytes
        int stride = (int)(((long)width * bitsPerPixel + 7) / 8);     // packed scanline length

        idat.Position = 0;
        using var zlib = new ZLibStream(idat, CompressionMode.Decompress);
        byte[] raw = new byte[height * (stride + 1)];
        int readTotal = 0;
        while (readTotal < raw.Length)
        {
            int r = zlib.Read(raw, readTotal, raw.Length - readTotal);
            if (r == 0) break;
            readTotal += r;
        }
        if (readTotal < raw.Length)
            throw new InvalidDataException($"PNG {sourceName} is truncated: image data ends after {readTotal} of {raw.Length} bytes.");

        int maxSample = (1 << bitDepth) - 1;

        // Raw sample at full bit depth (packed sub-byte samples are MSB-first).
        int Raw(byte[] row, int x, int c)
        {
            if (bitDepth == 8) return row[x * channels + c];
            if (bitDepth == 16) { int o = (x * channels + c) * 2; return (row[o] << 8) | row[o + 1]; }
            int bit = x * bitDepth;
            return (row[bit >> 3] >> (8 - bitDepth - (bit & 7))) & maxSample;
        }

        byte To8(int v) => bitDepth switch
        {
            8 => (byte)v,
            16 => (byte)(v >> 8),
            _ => (byte)(v * 255 / maxSample)
        };

        // tRNS color keys for grayscale / truecolor are stored as 16-bit values at the image's bit depth.
        int keyGray = -1, keyR = -1, keyG = -1, keyB = -1;
        if (trns is not null)
        {
            if (colorType == 0 && trns.Length >= 2)
                keyGray = (trns[0] << 8) | trns[1];
            else if (colorType == 2 && trns.Length >= 6)
            {
                keyR = (trns[0] << 8) | trns[1];
                keyG = (trns[2] << 8) | trns[3];
                keyB = (trns[4] << 8) | trns[5];
            }
        }

        byte[] prev = new byte[stride];
        byte[] curr = new byte[stride];
        byte[] rgba = new byte[width * height * 4];

        for (int y = 0; y < height; y++)
        {
            int srcRow = y * (stride + 1);
            byte filter = raw[srcRow];
            if (filter > 4)
                throw new InvalidDataException($"PNG {sourceName} uses unknown scanline filter {filter} on row {y}.");
            Buffer.BlockCopy(raw, srcRow + 1, curr, 0, stride);

            if (filter != 0)
            {
                for (int x = 0; x < stride; x++)
                {
                    byte a = x >= bpp ? curr[x - bpp] : (byte)0;
                    byte b = prev[x];
                    byte c = (x >= bpp) ? prev[x - bpp] : (byte)0;
                    curr[x] = filter switch
                    {
                        1 => (byte)(curr[x] + a),
                        2 => (byte)(curr[x] + b),
                        3 => (byte)(curr[x] + ((a + b) >> 1)),
                        _ => (byte)(curr[x] + Paeth(a, b, c))
                    };
                }
            }

            int dstRow = y * width * 4;
            for (int x = 0; x < width; x++)
            {
                byte r = 0, g = 0, b = 0, a = 255;
                switch (colorType)
                {
                    case 0:
                    {
                        int v = Raw(curr, x, 0);
                        r = g = b = To8(v);
                        if (v == keyGray) a = 0;
                        break;
                    }
                    case 2:
                    {
                        int vr = Raw(curr, x, 0), vg = Raw(curr, x, 1), vb = Raw(curr, x, 2);
                        r = To8(vr); g = To8(vg); b = To8(vb);
                        if (vr == keyR && vg == keyG && vb == keyB) a = 0;
                        break;
                    }
                    case 3:
                    {
                        int idx = Raw(curr, x, 0);
                        int pi = idx * 3;
                        if (pi + 2 >= palette!.Length)
                            throw new InvalidDataException($"PNG {sourceName} references palette entry {idx} beyond its {palette.Length / 3}-color palette.");
                        r = palette[pi]; g = palette[pi + 1]; b = palette[pi + 2];
                        if (trns is not null && idx < trns.Length) a = trns[idx];
                        break;
                    }
                    case 4:
                        r = g = b = To8(Raw(curr, x, 0)); a = To8(Raw(curr, x, 1));
                        break;
                    case 6:
                        r = To8(Raw(curr, x, 0)); g = To8(Raw(curr, x, 1)); b = To8(Raw(curr, x, 2)); a = To8(Raw(curr, x, 3));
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
    /// (sorted by luminance for a stable order). Pixels with alpha below 128 become one transparent
    /// entry, (0,0,0,0), kept apart from opaque black. The background is the most common border color.
    /// </summary>
    public static IndexedBitmap LoadIndexedPng(string path, bool autoCropBorder = true, int maxColors = 16)
        => IndexDecoded(LoadPng(path), Path.GetFileNameWithoutExtension(path), path, autoCropBorder, maxColors);

    /// <summary>Same as <see cref="LoadIndexedPng(string, bool, int)"/> for a PNG already held in memory.</summary>
    public static IndexedBitmap LoadIndexedPng(byte[] data, string name, bool autoCropBorder = true, int maxColors = 16)
        => IndexDecoded(DecodePng(data, name), name, name, autoCropBorder, maxColors);

    private static IndexedBitmap IndexDecoded((int Width, int Height, byte[] Rgba) decoded, string name, string path, bool autoCropBorder, int maxColors)
    {
        var (w, h, rgba) = decoded;
        var colorCounts = new Dictionary<PngRenderer.Rgba, int>();
        var rawColors = new PngRenderer.Rgba[w * h];

        for (int i = 0; i < w * h; i++)
        {
            byte a = rgba[i * 4 + 3];
            var col = a < 128
                ? Transparent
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
            .ThenBy(c => c.A)                                     // transparent before opaque black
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
                    int da = col.A - topPalette[p].A;
                    int dist = dr * dr + dg * dg + db * db + da * da;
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

        var bmp = new IndexedBitmap(name, w, h, pixels, topPalette, bgIdx);
        return autoCropBorder ? AutoCropBorder(bmp, margin: 1) : bmp;
    }

    /// <summary>The single palette entry every transparent (alpha &lt; 128) pixel maps to.</summary>
    public static readonly PngRenderer.Rgba Transparent = new(0, 0, 0, 0);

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

    /// <summary>Writes a 1:1 PNG in the exact palette, alpha included.</summary>
    public static void SaveIndexedPng(byte[] pixels, int w, int h, PngRenderer.Rgba[] palette, string path, byte bgColor = 0)
    {
        var canvas = new PngRenderer.PixelCanvas(w, h, palette[bgColor < palette.Length ? bgColor : 0]);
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
