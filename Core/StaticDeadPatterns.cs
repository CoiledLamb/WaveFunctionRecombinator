using System.Numerics;
using System.Runtime.CompilerServices;

namespace WfrQud.Core;

/// <summary>
/// Static arc-consistency check over the 3x3 pattern set of a bitmap (or any sub-rectangle of one),
/// run before a single WFC rollout (issue #6, first half).
///
/// A pattern is "dead" when no pattern in the set can sit next to it in some direction, or when every
/// pattern that could has itself died (the pruning repeats until nothing changes). The round it died in
/// says how bad it is: a round-r pattern can only appear within r-1 cells of an open output's edge
/// (round 1: only on the edge it faces), and never in a periodic output. Anywhere else, if the solver
/// picks it, a neighbor runs out of options.
///
/// What this finds depends on how the sample is read:
/// <list type="bullet">
/// <item>Periodic input (the default everywhere): every pattern has its wrapped neighbor in the sample, so
/// nothing is ever dead. The useful signal there is <see cref="DeadPatternSummary.SeamOnlyPatterns"/>:
/// patterns that only exist because the image wraps around (a junction nobody drew).</item>
/// <item>Non-periodic input: patterns cut by the sample's frame whose continuation never appears anywhere
/// else, plus everything that only leads into them.</item>
/// </list>
///
/// Pattern ids follow <see cref="OverlappingModel3x3.Compile(byte[],int,int,int,byte,bool,int,bool)"/>'s
/// numbering exactly when the whole bitmap is analysed with the same symmetry and periodic setting, so
/// runtime pattern ids (e.g. from <see cref="ContradictionLog"/>) can be mapped back to sample pixels.
///
/// Built to be called often (live brush overlay, room slicing): reuse a <see cref="DeadPatternWorkspace"/>
/// per thread and call <see cref="Summarize"/> for an allocation-free answer, or <see cref="Analyze"/> for
/// the full per-cell report.
/// </summary>
public static class StaticDeadPatterns
{
    /// <summary>
    /// Runs the check on the rectangle (rx, ry, rw, rh) of a width x height bitmap. The rectangle is read
    /// as a standalone sample: with <paramref name="periodicInput"/> it wraps within itself, not within the
    /// bitmap. Allocation-free once the workspace has grown to fit.
    /// </summary>
    public static DeadPatternSummary Summarize(
        byte[] bitmap, int width, int height,
        int rx, int ry, int rw, int rh,
        int symmetry, bool periodicInput,
        DeadPatternWorkspace ws)
    {
        Run(bitmap, width, height, rx, ry, rw, rh, symmetry, periodicInput, ws);
        return ws.Summary;
    }

    /// <summary>Same check as <see cref="Summarize"/>, returning per-pattern and per-cell detail.</summary>
    public static DeadPatternReport Analyze(
        byte[] bitmap, int width, int height,
        int rx, int ry, int rw, int rh,
        int symmetry, bool periodicInput,
        DeadPatternWorkspace? ws = null)
    {
        ws ??= new DeadPatternWorkspace();
        Run(bitmap, width, height, rx, ry, rw, rh, symmetry, periodicInput, ws);
        return ws.ToReport();
    }

    /// <summary>Whole-bitmap overload.</summary>
    public static DeadPatternReport Analyze(byte[] bitmap, int width, int height, int symmetry, bool periodicInput, DeadPatternWorkspace? ws = null)
        => Analyze(bitmap, width, height, 0, 0, width, height, symmetry, periodicInput, ws);

    /// <summary>
    /// The same pruning on an already compiled model, from its support table
    /// (<c>InitialCompatTemplate[a * 4 + d] == 0</c> seeds it). Returns, per pattern id, 0 for alive or the
    /// pruning round it died in (1 = no neighbor at all in some direction). No source coordinates: the
    /// model does not keep them. Use <see cref="Analyze"/> on the same bitmap for those.
    /// </summary>
    public static byte[] AnalyzeModel(OverlappingModel3x3 model)
    {
        int n = model.PatternCount;
        var count = (short[])model.InitialCompatTemplate.Clone();
        var offsets = model.NeighborOffsets;
        var ids = model.NeighborIds;
        var round = new byte[n];
        var queue = new int[n];
        int head = 0, tail = 0;

        for (int a = 0; a < n; a++)
            for (int d = 0; d < 4; d++)
                if (count[a * 4 + d] == 0) { round[a] = 1; queue[tail++] = a; break; }

        while (head < tail)
        {
            int b = queue[head++];
            byte next = (byte)Math.Min(255, round[b] + 1);
            for (int d = 0; d < 4; d++)
            {
                // a sits in direction d of b  <=>  b supports a from direction Opposite[d]
                int opp = Dir.Opposite[d];
                for (int k = offsets[b * 4 + d]; k < offsets[b * 4 + d + 1]; k++)
                {
                    int a = ids[k];
                    if (--count[a * 4 + opp] == 0 && round[a] == 0)
                    {
                        round[a] = next;
                        queue[tail++] = a;
                    }
                }
            }
        }
        return round;
    }

    // ---------------------------------------------------------------------------------------------

    private static void Run(
        byte[] bitmap, int width, int height,
        int rx, int ry, int rw, int rh,
        int symmetry, bool periodicInput,
        DeadPatternWorkspace ws)
    {
        if ((uint)rx > (uint)width || (uint)ry > (uint)height || rw < 0 || rh < 0 || rx + rw > width || ry + rh > height)
            throw new ArgumentOutOfRangeException(nameof(rx), $"rect ({rx},{ry},{rw}x{rh}) is outside the {width}x{height} bitmap");
        if (bitmap.Length < width * height)
            throw new ArgumentException("bitmap is smaller than width x height", nameof(bitmap));

        int cells = rw * rh;
        int variantsPerWindow = symmetry <= 1 ? 1 : (symmetry >= 4 ? 4 : 1) * ((symmetry >= 8 || symmetry == 2) ? 2 : 1);
        ws.Begin(rx, ry, rw, rh, symmetry, periodicInput, cells, cells * variantsPerWindow);

        if (rw < 1 || rh < 1 || (!periodicInput && (rw < 3 || rh < 3)))
        {
            ws.FinishEmpty();
            return;
        }

        // ---- 1. extract patterns, same order and ids as OverlappingModel3x3.Compile --------------
        Span<byte> buf = stackalloc byte[9];
        Span<byte> rot = stackalloc byte[9];
        Span<byte> mir = stackalloc byte[9];
        Span<int> variantIds = stackalloc int[8];

        int start = periodicInput ? 0 : 1;
        int maxY = periodicInput ? rh : rh - 2;
        int maxX = periodicInput ? rw : rw - 2;

        for (int y = start; y < start + maxY; y++)
        {
            for (int x = start; x < start + maxX; x++)
            {
                int k = 0;
                for (int dy = -1; dy <= 1; dy++)
                {
                    int sy = y + dy;
                    if (sy < 0) sy += rh; else if (sy >= rh) sy -= rh;
                    int row = (ry + sy) * width + rx;
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int sx = x + dx;
                        if (sx < 0) sx += rw; else if (sx >= rw) sx -= rw;
                        buf[k++] = bitmap[row + sx];
                    }
                }

                bool interior = x >= 1 && x <= rw - 2 && y >= 1 && y <= rh - 2;
                int nv = 0;
                if (symmetry <= 1)
                {
                    variantIds[nv++] = ws.AddPattern(Encode(buf), interior);
                }
                else
                {
                    buf.CopyTo(rot);
                    int rots = symmetry >= 4 ? 4 : 1;
                    bool reflect = symmetry >= 8 || symmetry == 2;
                    for (int r = 0; r < rots; r++)
                    {
                        variantIds[nv++] = ws.AddPattern(Encode(rot), interior);
                        if (reflect)
                        {
                            for (int py = 0; py < 3; py++)
                            {
                                mir[py * 3 + 0] = rot[py * 3 + 2];
                                mir[py * 3 + 1] = rot[py * 3 + 1];
                                mir[py * 3 + 2] = rot[py * 3 + 0];
                            }
                            variantIds[nv++] = ws.AddPattern(Encode(mir), interior);
                        }
                        byte t0 = rot[6], t1 = rot[3], t2 = rot[0];
                        byte t3 = rot[7], t4 = rot[4], t5 = rot[1];
                        byte t6 = rot[8], t7 = rot[5], t8 = rot[2];
                        rot[0] = t0; rot[1] = t1; rot[2] = t2;
                        rot[3] = t3; rot[4] = t4; rot[5] = t5;
                        rot[6] = t6; rot[7] = t7; rot[8] = t8;
                    }
                }

                // The first window that shows any member of a symmetry orbit shows all of them.
                int orbit = ws.Orbit[variantIds[0]];
                if (orbit < 0) orbit = variantIds[0];
                for (int v = 0; v < nv; v++) ws.Orbit[variantIds[v]] = orbit;

                ws.CellPattern[y * rw + x] = variantIds[0];
            }
        }

        // ---- 2. arc-consistency pruning over overlap-key buckets ------------------------------
        ws.Prune();
        ws.FinishCells();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong Encode(ReadOnlySpan<byte> p)
    {
        ulong c = 0;
        for (int i = 0; i < 9; i++) c = (c << 4) | (byte)(p[i] & 0xF);
        return c;
    }
}

/// <summary>Counts from one static check. All "cells" are cells of the analysed rectangle.</summary>
public readonly record struct DeadPatternSummary(
    int PatternCount,
    int DeadPatterns,
    int SeamOnlyPatterns,
    int WindowCells,
    int DeadCells,
    int SeamOnlyCells,
    int MaxRound)
{
    /// <summary>True when the rectangle has patterns and none of them are dead.</summary>
    public bool Clean => PatternCount > 0 && DeadPatterns == 0;
}

/// <summary>Per-pattern and per-cell result of a static check.</summary>
public sealed class DeadPatternReport
{
    public required int RectX { get; init; }
    public required int RectY { get; init; }
    public required int RectWidth { get; init; }
    public required int RectHeight { get; init; }
    public required int Symmetry { get; init; }
    public required bool PeriodicInput { get; init; }
    public required DeadPatternSummary Summary { get; init; }

    /// <summary>Packed 3x3 code per pattern id (same packing as Compile: 9 x 4 bits, top-left first).</summary>
    public required ulong[] Codes { get; init; }
    /// <summary>Occurrences per pattern id, counting symmetry variants (equals the model's weights).</summary>
    public required int[] Counts { get; init; }
    /// <summary>Per pattern: 0 = alive, else the pruning round it died in (1 = no neighbor at all on some side).</summary>
    public required byte[] DeadRound { get; init; }
    /// <summary>Per pattern: the side (Dir.North..West) that killed it, or -1 when alive.</summary>
    public required sbyte[] KillDir { get; init; }
    /// <summary>Per pattern: every occurrence crosses the wrap seam (periodic input only).</summary>
    public required bool[] SeamOnly { get; init; }
    /// <summary>Per pattern: the representative id of its symmetry orbit.</summary>
    public required int[] Orbit { get; init; }

    /// <summary>Per rect cell (row-major, rect coords): pattern id of the un-rotated window centred there, or -1 (no full window).</summary>
    public required int[] CellPattern { get; init; }

    /// <summary>Per rect cell: 0 = fine, else the pruning round of the window centred there.</summary>
    public byte CellDeadRound(int x, int y)
    {
        int p = CellPattern[y * RectWidth + x];
        return p < 0 ? (byte)0 : DeadRound[p];
    }

    /// <summary>Per rect cell: the side its window cannot continue on, in the sample's own orientation, or -1.</summary>
    public int CellKillDir(int x, int y)
    {
        int p = CellPattern[y * RectWidth + x];
        return p < 0 ? -1 : KillDir[p];
    }

    public bool CellSeamOnly(int x, int y)
    {
        int p = CellPattern[y * RectWidth + x];
        return p >= 0 && SeamOnly[p];
    }

    /// <summary>Every dead cell as (x, y, round, side) in BITMAP coordinates.</summary>
    public IEnumerable<(int X, int Y, int Round, int Dir)> DeadCells()
    {
        for (int y = 0; y < RectHeight; y++)
            for (int x = 0; x < RectWidth; x++)
            {
                int p = CellPattern[y * RectWidth + x];
                if (p >= 0 && DeadRound[p] != 0)
                    yield return (RectX + x, RectY + y, DeadRound[p], KillDir[p]);
            }
    }

    /// <summary>
    /// True when this report's pattern ids are the model's pattern ids (same bitmap, symmetry and
    /// periodic setting, whole image, under the model's pattern cap).
    /// </summary>
    public bool IsAlignedWith(OverlappingModel3x3 model)
    {
        if (model.PatternCount != Codes.Length) return false;
        for (int i = 0; i < Codes.Length; i++)
        {
            if (model.CenterSymbol[i] != (byte)((Codes[i] >> 16) & 0xF)) return false;
            if (model.Weights[i] != Counts[i]) return false;
        }
        return true;
    }

    /// <summary>
    /// Spreads per-pattern hit counts (e.g. <see cref="ContradictionLog.PatternHits"/>) onto the rect's
    /// cells. A window collects the hits of every symmetry variant of itself, since the solver may have
    /// used any of them. Requires <see cref="IsAlignedWith"/>.
    /// </summary>
    public double[] CellHeat(ReadOnlySpan<int> patternHits)
    {
        var orbitHits = new double[Codes.Length];
        int n = Math.Min(patternHits.Length, Codes.Length);
        for (int p = 0; p < n; p++) orbitHits[Orbit[p]] += patternHits[p];
        var heat = new double[CellPattern.Length];
        for (int i = 0; i < heat.Length; i++)
        {
            int p = CellPattern[i];
            if (p >= 0) heat[i] = orbitHits[Orbit[p]];
        }
        return heat;
    }
}

/// <summary>
/// Reusable buffers for <see cref="StaticDeadPatterns"/>. Not thread-safe: one per thread.
/// </summary>
public sealed class DeadPatternWorkspace
{
    // pattern table (open addressing, generation-stamped so clearing is O(1))
    private ulong[] _hKeys = new ulong[1024];
    private int[] _hVals = new int[1024];
    private int[] _hGen = new int[1024];
    private int _hShift = 54;
    private int _gen;

    private ulong[] _codes = new ulong[256];
    private int[] _counts = new int[256];
    private int[] _interiorCounts = new int[256];
    internal int[] Orbit = new int[256];
    private int _n;

    // overlap-key table: top/bottom halves share one key space, left/right halves another
    private ulong[] _eKeys = new ulong[2048];
    private int[] _eVals = new int[2048];
    private int[] _eGen = new int[2048];
    private int _eShift = 53;
    private int _eN;

    private int[] _pKey = new int[256 * 4];          // dense key id per (pattern, side): 0 top 1 right 2 bottom 3 left
    private int[] _alive = new int[1024 * 4];        // alive patterns per (key, side-as-provider)
    private int[] _csrOff = new int[1024 * 4 + 1];   // patterns grouped by (key, side)
    private int[] _csrIds = new int[256 * 4];
    private byte[] _round = new byte[256];
    private sbyte[] _killDir = new sbyte[256];
    private int[] _queue = new int[256];

    internal int[] CellPattern = [];
    private int _rx, _ry, _rw, _rh, _sym;
    private bool _periodic;
    internal DeadPatternSummary Summary;

    internal void Begin(int rx, int ry, int rw, int rh, int symmetry, bool periodic, int cells, int maxPatterns)
    {
        _rx = rx; _ry = ry; _rw = rw; _rh = rh; _sym = symmetry; _periodic = periodic;
        if (CellPattern.Length < cells) CellPattern = new int[Math.Max(cells, CellPattern.Length * 2)];
        Array.Fill(CellPattern, -1, 0, cells);

        int cap = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(64, maxPatterns * 2));
        if (_hKeys.Length < cap)
        {
            // _gen keeps counting: the edge table shares it and may still hold older stamps
            _hKeys = new ulong[cap]; _hVals = new int[cap]; _hGen = new int[cap];
            _hShift = 64 - BitOperations.Log2((uint)cap);
        }
        if (++_gen == int.MaxValue) { Array.Clear(_hGen); Array.Clear(_eGen); _gen = 1; }
        _n = 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal int AddPattern(ulong code, bool interior)
    {
        int mask = _hKeys.Length - 1;
        int h = (int)((code * 0x9E3779B97F4A7C15UL) >> _hShift);
        while (true)
        {
            if (_hGen[h] != _gen)
            {
                int id = _n++;
                if (id >= _codes.Length) GrowPatterns();
                _hGen[h] = _gen; _hKeys[h] = code; _hVals[h] = id;
                _codes[id] = code; _counts[id] = 1; _interiorCounts[id] = interior ? 1 : 0; Orbit[id] = -1;
                return id;
            }
            if (_hKeys[h] == code)
            {
                int id = _hVals[h];
                _counts[id]++;
                if (interior) _interiorCounts[id]++;
                return id;
            }
            h = (h + 1) & mask;
        }
    }

    private void GrowPatterns()
    {
        int c = _codes.Length * 2;
        Array.Resize(ref _codes, c);
        Array.Resize(ref _counts, c);
        Array.Resize(ref _interiorCounts, c);
        Array.Resize(ref Orbit, c);
    }

    private int EdgeId(ulong key)
    {
        int mask = _eKeys.Length - 1;
        int h = (int)((key * 0x9E3779B97F4A7C15UL) >> _eShift);
        while (true)
        {
            if (_eGen[h] != _gen) { _eGen[h] = _gen; _eKeys[h] = key; return _eVals[h] = _eN++; }
            if (_eKeys[h] == key) return _eVals[h];
            h = (h + 1) & mask;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong Nib(ulong code, int i) => (code >> ((8 - i) * 4)) & 0xF;

    private static ulong Edge6(ulong code, int a, int b, int c, int d, int e, int f)
        => (Nib(code, a) << 20) | (Nib(code, b) << 16) | (Nib(code, c) << 12) | (Nib(code, d) << 8) | (Nib(code, e) << 4) | Nib(code, f);

    internal void Prune()
    {
        int n = _n;
        // edge key table sized for 4 keys per pattern
        int ecap = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(64, n * 8));
        if (_eKeys.Length < ecap)
        {
            _eKeys = new ulong[ecap]; _eVals = new int[ecap]; _eGen = new int[ecap];
            _eShift = 64 - BitOperations.Log2((uint)ecap);
        }
        // _eGen shares _gen with the pattern table; a fresh array is all zeros and _gen >= 1
        _eN = 0;
        if (_pKey.Length < n * 4) _pKey = new int[Math.Max(n * 4, _pKey.Length * 2)];
        if (_round.Length < n)
        {
            _round = new byte[Math.Max(n, _round.Length * 2)];
            _killDir = new sbyte[_round.Length];
            _queue = new int[_round.Length];
        }

        const ulong Horizontal = 1UL << 32; // marks the left/right key space
        for (int a = 0; a < n; a++)
        {
            ulong c = _codes[a];
            _pKey[a * 4 + 0] = EdgeId(Edge6(c, 0, 1, 2, 3, 4, 5));              // top two rows
            _pKey[a * 4 + 1] = EdgeId(Edge6(c, 1, 2, 4, 5, 7, 8) | Horizontal); // right two columns
            _pKey[a * 4 + 2] = EdgeId(Edge6(c, 3, 4, 5, 6, 7, 8));              // bottom two rows
            _pKey[a * 4 + 3] = EdgeId(Edge6(c, 0, 1, 3, 4, 6, 7) | Horizontal); // left two columns
        }

        // _alive[k * 4 + s]: alive patterns whose side s has key k.
        // Pattern a is supported on side d (N,E,S,W) iff some alive pattern's opposite side matches a's side d:
        //   N: neighbor's bottom == a's top, E: neighbor's left == a's right, etc.
        int slots = _eN * 4;
        if (_alive.Length < slots) _alive = new int[Math.Max(slots, _alive.Length * 2)];
        if (_csrOff.Length < slots + 1) _csrOff = new int[Math.Max(slots + 1, _csrOff.Length * 2)];
        if (_csrIds.Length < n * 4) _csrIds = new int[Math.Max(n * 4, _csrIds.Length * 2)];
        Array.Clear(_alive, 0, slots);
        Array.Clear(_csrOff, 0, slots + 1);

        for (int a = 0; a < n; a++)
            for (int s = 0; s < 4; s++)
                _alive[_pKey[a * 4 + s] * 4 + s]++;

        // CSR: patterns grouped by (key, side) so a bucket running dry finds who it was supporting
        for (int i = 0; i < slots; i++) _csrOff[i + 1] = _csrOff[i] + _alive[i];
        // reuse _queue-sized cursor: write positions via a temporary walk over _csrOff
        for (int a = 0; a < n; a++)
            for (int s = 0; s < 4; s++)
            {
                int slot = _pKey[a * 4 + s] * 4 + s;
                // fill from the end of the slot backwards using _alive as a countdown (restored below)
                _csrIds[_csrOff[slot] + --_alive[slot]] = a;
            }
        for (int i = 0; i < slots; i++) _alive[i] = _csrOff[i + 1] - _csrOff[i];

        Array.Clear(_round, 0, n);
        Array.Fill(_killDir, (sbyte)-1, 0, n);
        int head = 0, tail = 0;

        for (int a = 0; a < n; a++)
        {
            for (int d = 0; d < 4; d++)
            {
                int opp = (d + 2) & 3; // N<->S (0,2), E<->W (1,3); side index == Dir index here
                if (_alive[_pKey[a * 4 + d] * 4 + opp] == 0)
                {
                    _round[a] = 1; _killDir[a] = (sbyte)d; _queue[tail++] = a;
                    break;
                }
            }
        }

        int maxRound = tail > 0 ? 1 : 0;
        while (head < tail)
        {
            int b = _queue[head++];
            byte next = (byte)Math.Min(255, _round[b] + 1);
            for (int s = 0; s < 4; s++)
            {
                int slot = _pKey[b * 4 + s] * 4 + s;
                if (--_alive[slot] != 0) continue;
                // Nobody alive offers key k on side s any more: every pattern whose opposite side has
                // key k just lost its only support in that direction.
                int need = (s + 2) & 3;
                int other = _pKey[b * 4 + s] * 4 + need;
                for (int k = _csrOff[other]; k < _csrOff[other + 1]; k++)
                {
                    int a = _csrIds[k];
                    if (_round[a] != 0) continue;
                    _round[a] = next; _killDir[a] = (sbyte)need; _queue[tail++] = a;
                    if (next > maxRound) maxRound = next;
                }
            }
        }

        int seamOnly = 0;
        if (_periodic)
            for (int a = 0; a < n; a++) if (_interiorCounts[a] == 0) seamOnly++;

        Summary = new DeadPatternSummary(n, tail, seamOnly, 0, 0, 0, maxRound);
    }

    internal void FinishCells()
    {
        int cells = _rw * _rh, windows = 0, dead = 0, seam = 0;
        for (int i = 0; i < cells; i++)
        {
            int p = CellPattern[i];
            if (p < 0) continue;
            windows++;
            if (_round[p] != 0) dead++;
            if (_periodic && _interiorCounts[p] == 0) seam++;
        }
        Summary = Summary with { WindowCells = windows, DeadCells = dead, SeamOnlyCells = seam };
    }

    internal void FinishEmpty() => Summary = new DeadPatternSummary(0, 0, 0, 0, 0, 0, 0);

    internal DeadPatternReport ToReport()
    {
        int n = _n, cells = _rw * _rh;
        var seam = new bool[n];
        if (_periodic) for (int a = 0; a < n; a++) seam[a] = _interiorCounts[a] == 0;
        return new DeadPatternReport
        {
            RectX = _rx, RectY = _ry, RectWidth = _rw, RectHeight = _rh,
            Symmetry = _sym, PeriodicInput = _periodic, Summary = Summary,
            Codes = _codes.AsSpan(0, n).ToArray(),
            Counts = _counts.AsSpan(0, n).ToArray(),
            DeadRound = n == 0 ? [] : _round.AsSpan(0, n).ToArray(),
            KillDir = n == 0 ? [] : _killDir.AsSpan(0, n).ToArray(),
            SeamOnly = seam,
            Orbit = Orbit.AsSpan(0, n).ToArray(),
            CellPattern = CellPattern.AsSpan(0, cells).ToArray(),
        };
    }
}
