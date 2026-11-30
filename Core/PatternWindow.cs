using System.Runtime.CompilerServices;

namespace WfrQud.Core;

/// <summary>
/// N x N overlapping-pattern geometry shared by <see cref="OverlappingModel3x3.Compile(byte[],int,int,int,byte,bool,int,bool,int)"/>
/// and <see cref="StaticDeadPatterns"/> (issue #16), for N in 2..4.
/// <para>
/// A pattern is packed row-major, top-left first, 4 bits per pixel: N=4 fills a ulong exactly. A window is
/// addressed by its anchor pixel, (N-1)/2 cells in from the top-left (the center for N=3, the top-left for
/// N=2), and the anchor pixel is the symbol a cell outputs. Neighbors overlap by N x (N-1) pixels; those
/// overlap halves are packed the same way into at most 48 bits.
/// </para>
/// </summary>
public static class PatternWindow
{
    public const int MinSize = 2;
    public const int MaxSize = 4;

    public static bool IsSupported(int n) => n is >= MinSize and <= MaxSize;

    public static void Validate(int n)
    {
        if (!IsSupported(n)) throw new ArgumentOutOfRangeException(nameof(n), n, "pattern size N must be 2, 3 or 4");
    }

    /// <summary>Offset of the anchor (output) pixel from the window's top-left, on both axes.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Anchor(int n) => (n - 1) >> 1;

    /// <summary>Number of anchor positions on one axis of a side-<paramref name="len"/> sample.</summary>
    public static int Positions(int len, int n, bool periodic) => periodic ? len : Math.Max(0, len - n + 1);

    /// <summary>First anchor coordinate on one axis.</summary>
    public static int FirstAnchor(int n, bool periodic) => periodic ? 0 : Anchor(n);

    /// <summary>
    /// Reads the window anchored at (x, y) of the rectangle (rx, ry, rw, rh) of a bitmap with row length
    /// <paramref name="stride"/>, wrapping within the rectangle.
    /// </summary>
    public static void Read(byte[] bitmap, int stride, int rx, int ry, int rw, int rh, int x, int y, int n, Span<byte> buf)
    {
        int a = Anchor(n);
        int k = 0;
        int x0 = x - a, y0 = y - a;
        if (x0 >= 0 && y0 >= 0 && x0 + n <= rw && y0 + n <= rh)
        {
            int at = (ry + y0) * stride + rx + x0;
            for (int dy = 0; dy < n; dy++, at += stride)
                for (int dx = 0; dx < n; dx++)
                    buf[k++] = bitmap[at + dx];
            return;
        }
        for (int dy = 0; dy < n; dy++)
        {
            int sy = Wrap(y - a + dy, rh);
            int row = (ry + sy) * stride + rx;
            for (int dx = 0; dx < n; dx++)
                buf[k++] = bitmap[row + Wrap(x - a + dx, rw)];
        }
    }

    /// <summary>True when the window anchored at (x, y) lies inside a w x h sample without wrapping.</summary>
    public static bool Inside(int x, int y, int w, int h, int n)
    {
        int a = Anchor(n);
        return x - a >= 0 && x - a + n <= w && y - a >= 0 && y - a + n <= h;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Wrap(int v, int len)
    {
        if ((uint)v < (uint)len) return v;
        v %= len;
        return v < 0 ? v + len : v;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong Encode(ReadOnlySpan<byte> p, int n)
    {
        ulong c = 0;
        int cells = n * n;
        for (int i = 0; i < cells; i++) c = (c << 4) | (byte)(p[i] & 0xF);
        return c;
    }

    /// <summary>Pixel i (row-major) of a packed N x N code.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Pixel(ulong code, int n, int i) => (int)((code >> ((n * n - 1 - i) * 4)) & 0xF);

    /// <summary>The anchor pixel of a packed code: what a cell holding this pattern outputs.</summary>
    public static byte Symbol(ulong code, int n)
    {
        int a = Anchor(n);
        return (byte)Pixel(code, n, a * n + a);
    }

    /// <summary>A window of one color, packed.</summary>
    public static ulong Solid(byte color, int n)
    {
        ulong c = 0;
        for (int i = 0; i < n * n; i++) c = (c << 4) | (byte)(color & 0xF);
        return c;
    }

    /// <summary>
    /// The packed codes of every symmetry variant of <paramref name="window"/>, in the order Compile has always
    /// added them: for each of the rotations, the rotation, then (when reflecting) its mirror. Returns the count.
    /// </summary>
    public static int Variants(ReadOnlySpan<byte> window, int n, int symmetry, Span<ulong> codes)
    {
        int cells = n * n;
        if (symmetry <= 1)
        {
            codes[0] = Encode(window, n);
            return 1;
        }

        bool rotate = symmetry >= 4;
        bool reflect = symmetry >= 8 || symmetry == 2;
        var perms = Perms[n];
        int count = 0;
        for (int v = 0; v < 8; v++)
        {
            if (!rotate && v >= 2) break;
            if (!reflect && (v & 1) == 1) continue;
            var perm = perms[v];
            ulong c = 0;
            for (int i = 0; i < cells; i++) c = (c << 4) | (byte)(window[perm[i]] & 0xF);
            codes[count++] = c;
        }
        return count;
    }

    // Perms[n][v][i] = source pixel of pixel i in variant v: v = 2 * quarterTurns + (mirrored ? 1 : 0),
    // the order Compile has always added variants in. A quarter turn clockwise is new[y][x] = old[n-1-x][y];
    // the mirror of a rotation is mir[y][x] = rot[y][n-1-x].
    private static readonly byte[][][] Perms = BuildPerms();

    private static byte[][][] BuildPerms()
    {
        var all = new byte[MaxSize + 1][][];
        for (int n = MinSize; n <= MaxSize; n++)
        {
            all[n] = new byte[8][];
            var rot = new byte[n * n];
            for (int i = 0; i < rot.Length; i++) rot[i] = (byte)i;
            for (int r = 0; r < 4; r++)
            {
                all[n][2 * r] = (byte[])rot.Clone();
                var mir = new byte[n * n];
                for (int y = 0; y < n; y++)
                    for (int x = 0; x < n; x++)
                        mir[y * n + x] = rot[y * n + (n - 1 - x)];
                all[n][2 * r + 1] = mir;
                var next = new byte[n * n];
                for (int y = 0; y < n; y++)
                    for (int x = 0; x < n; x++)
                        next[y * n + x] = rot[(n - 1 - x) * n + y];
                rot = next;
            }
        }
        return all;
    }

    /// <summary>How many variants <see cref="Variants"/> makes for a symmetry setting.</summary>
    public static int VariantCount(int symmetry)
        => symmetry <= 1 ? 1 : (symmetry >= 4 ? 4 : 1) * ((symmetry >= 8 || symmetry == 2) ? 2 : 1);

    /// <summary>
    /// The overlap half of a packed code on one side (0 top, 1 right, 2 bottom, 3 left): the N-1 rows or
    /// columns nearest that side, packed row-major. A pattern fits north of another when its bottom half
    /// equals the other's top half, and so on.
    /// </summary>
    public static ulong Half(ulong code, int n, int side)
    {
        int rowBits = n * 4;
        switch (side)
        {
            case 0: return code >> rowBits;                                       // drop the bottom row
            case 2: return code & ((1UL << ((n - 1) * rowBits)) - 1);              // drop the top row
        }
        // columns: per row keep the right (side 1) or left (side 3) N-1 pixels, top row first
        int keepBits = (n - 1) * 4;
        ulong keepMask = (1UL << keepBits) - 1;
        int shiftInRow = side == 3 ? 4 : 0;
        ulong k = 0;
        for (int y = 0; y < n; y++)
        {
            ulong row = (code >> ((n - 1 - y) * rowBits)) & ((1UL << rowBits) - 1);
            k = (k << keepBits) | ((row >> shiftInRow) & keepMask);
        }
        return k;
    }
}
