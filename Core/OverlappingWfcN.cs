using System.Numerics;
using System.Runtime.CompilerServices;
using WfrQud.Export;

namespace WfrQud.Core;

/// <summary>
/// General-purpose compiled N x N (N = 2, 3 or 4; 3 by default) Overlapping WFC model supporting 2..16 discrete colors,
/// configurable symmetry (1 = none, 4 = 90-deg rotations, 8 = full D4 rotations + reflections),
/// and CSR neighbor lists for ultra-fast AC-4 supporter-count propagation.
/// </summary>
public sealed partial class OverlappingModel3x3
{
    public const int MaxPatterns = 1024;

    /// <summary>Pattern side N (2, 3 or 4). Cells output the pattern's anchor pixel, see <see cref="PatternWindow"/>.</summary>
    public int PatternSize { get; private init; } = 3;

    /// <summary>
    /// Each pattern's N x N pixels, packed by <see cref="PatternWindow.Encode"/> (row-major, 4 bits per pixel).
    /// What exports write out; see <see cref="ToModelJson"/>.
    /// </summary>
    public ulong[] PatternCodes { get; private init; } = [];
    public int ColorCount { get; }
    public byte BackgroundColor { get; }
    public int PatternCount { get; }
    public int Words { get; }
    public byte[] CenterSymbol { get; }     // 0..ColorCount-1: the anchor (output) pixel; the center for N=3
    public double[] Weights { get; }
    public double[] WeightLogWeights { get; }
    public double TotalWeight { get; }
    public double TotalWeightLogWeight { get; }
    public double FullEntropy { get; }
    public int SolidBgPatternId { get; }    // index of the N x N all-background pattern, or -1

    public int[] NeighborOffsets { get; }
    public int[] NeighborIds { get; }
    public short[] InitialCompatTemplate { get; }

    public ulong[] SolidBgCompat { get; }
    public ulong[] BgCenterMask { get; }

    private ulong[]? _deadOnSide;
    private ulong[]? _centerColorMasks;

    /// <summary>
    /// For each color c in 0..<see cref="ColorCount"/>-1, the patterns whose output symbol is c, one bitmask of
    /// <see cref="Words"/> words per color.
    /// </summary>
    public ulong[] CenterColorMasks => _centerColorMasks ??= BuildCenterColorMasks();

    private ulong[] BuildCenterColorMasks()
    {
        var mask = new ulong[Math.Max(ColorCount, 1) * Words];
        for (int p = 0; p < PatternCount; p++)
        {
            int c = CenterSymbol[p];
            if (c < ColorCount) mask[c * Words + (p >> 6)] |= 1UL << (p & 63);
        }
        return mask;
    }

    /// <summary>
    /// Patterns with no possible neighbor on side d (<c>InitialCompatTemplate[p * 4 + d] == 0</c>), one
    /// bitmask of <see cref="Words"/> words per side. Empty when there are none (always, for periodic input).
    /// </summary>
    public ulong[] DeadOnSideMask => _deadOnSide ??= BuildDeadOnSideMask();

    private ulong[] BuildDeadOnSideMask()
    {
        var mask = new ulong[4 * Words];
        bool any = false;
        for (int p = 0; p < PatternCount; p++)
            for (int d = 0; d < 4; d++)
                if (InitialCompatTemplate[p * 4 + d] == 0) { mask[d * Words + (p >> 6)] |= 1UL << (p & 63); any = true; }
        return any ? mask : [];
    }

    private OverlappingModel3x3(
        int colorCount,
        byte bgColor,
        int count,
        int words,
        byte[] centerSymbol,
        double[] weights,
        int solidBgId,
        int[] neighborOffsets,
        int[] neighborIds,
        short[] initialCompatTemplate,
        ulong[] solidBgCompat)
    {
        ColorCount = colorCount;
        BackgroundColor = bgColor;
        PatternCount = count;
        Words = words;
        CenterSymbol = centerSymbol;
        Weights = weights;
        WeightLogWeights = new double[count];
        double tw = 0, twlw = 0;
        for (int i = 0; i < count; i++)
        {
            double wlw = weights[i] * Math.Log(weights[i]);
            WeightLogWeights[i] = wlw;
            tw += weights[i];
            twlw += wlw;
        }
        TotalWeight = tw;
        TotalWeightLogWeight = twlw;
        FullEntropy = Math.Log(tw) - (twlw / tw);
        SolidBgPatternId = solidBgId;
        NeighborOffsets = neighborOffsets;
        NeighborIds = neighborIds;
        InitialCompatTemplate = initialCompatTemplate;
        SolidBgCompat = solidBgCompat;

        BgCenterMask = new ulong[words];
        for (int i = 0; i < count; i++)
            if (centerSymbol[i] == bgColor)
                BgCenterMask[i >> 6] |= 1UL << (i & 63);
    }

    public static OverlappingModel3x3? Compile(
        byte[] bitmap,
        int width,
        int height,
        int colorCount = 3,
        byte bgColor = 0,
        bool periodicInput = true,
        int symmetry = 8,
        bool requireSolidBg = false,
        int patternSize = 3)
    {
        PatternWindow.Validate(patternSize);
        int nSize = patternSize;

        // Pack any N x N patch of 4-bit color indices (0..15) into N*N*4 <= 64 bits of a ulong
        var codeToId = new Dictionary<ulong, int>(512);
        var idToCounts = new List<int>(256);
        var idToCode = new List<ulong>(256);

        Span<byte> buf = stackalloc byte[16];
        Span<ulong> variants = stackalloc ulong[8];

        int countY = PatternWindow.Positions(height, nSize, periodicInput);
        int countX = PatternWindow.Positions(width, nSize, periodicInput);
        int start = PatternWindow.FirstAnchor(nSize, periodicInput);

        for (int y = start; y < start + countY; y++)
        {
            for (int x = start; x < start + countX; x++)
            {
                PatternWindow.Read(bitmap, width, 0, 0, width, height, x, y, nSize, buf);
                int nv = PatternWindow.Variants(buf, nSize, symmetry, variants);
                for (int v = 0; v < nv; v++)
                {
                    ulong code = variants[v];
                    if (codeToId.TryGetValue(code, out int id))
                    {
                        idToCounts[id]++;
                    }
                    else
                    {
                        id = idToCounts.Count;
                        if (id >= MaxPatterns) continue;
                        codeToId[code] = id;
                        idToCounts.Add(1);
                        idToCode.Add(code);
                    }
                }
                if (idToCounts.Count >= MaxPatterns)
                    return null;
            }
        }

        int n = idToCounts.Count;
        if (n == 0) return null;

        ulong solidCode = PatternWindow.Solid(bgColor, nSize);
        int solidBgId = codeToId.TryGetValue(solidCode, out int sid) ? sid : -1;
        if (requireSolidBg && solidBgId < 0) return null;

        int words = (n + 63) >> 6;
        var center = new byte[n];
        var weights = new double[n];
        for (int i = 0; i < n; i++)
        {
            center[i] = PatternWindow.Symbol(idToCode[i], nSize);
            weights[i] = idToCounts[i];
        }

        // O(n) exact overlap bucket matching via packed N x (N-1) half keys (<= 48 bits)
        var topBuckets = new Dictionary<ulong, List<int>>(n);
        var botBuckets = new Dictionary<ulong, List<int>>(n);
        var leftBuckets = new Dictionary<ulong, List<int>>(n);
        var rightBuckets = new Dictionary<ulong, List<int>>(n);

        var pTop = new ulong[n];
        var pBot = new ulong[n];
        var pLeft = new ulong[n];
        var pRight = new ulong[n];

        static void AddBucket(Dictionary<ulong, List<int>> dict, ulong key, int id)
        {
            if (!dict.TryGetValue(key, out var list)) { list = []; dict[key] = list; }
            list.Add(id);
        }

        for (int i = 0; i < n; i++)
        {
            ulong c = idToCode[i];
            ulong tk = PatternWindow.Half(c, nSize, 0);
            ulong rk = PatternWindow.Half(c, nSize, 1);
            ulong bk = PatternWindow.Half(c, nSize, 2);
            ulong lk = PatternWindow.Half(c, nSize, 3);
            pTop[i] = tk; pBot[i] = bk; pLeft[i] = lk; pRight[i] = rk;
            AddBucket(topBuckets, tk, i);
            AddBucket(botBuckets, bk, i);
            AddBucket(leftBuckets, lk, i);
            AddBucket(rightBuckets, rk, i);
        }

        var offsets = new int[n * 4 + 1];
        var idsList = new List<int>(n * 16);
        var compatTemplate = new short[n * 4];
        var solidCompat = new ulong[4 * words];

        for (int a = 0; a < n; a++)
        {
            for (int d = 0; d < 4; d++)
            {
                offsets[a * 4 + d] = idsList.Count;
                List<int>? list = d switch
                {
                    Dir.North => botBuckets.GetValueOrDefault(pTop[a]),
                    Dir.East => leftBuckets.GetValueOrDefault(pRight[a]),
                    Dir.South => topBuckets.GetValueOrDefault(pBot[a]),
                    _ => rightBuckets.GetValueOrDefault(pLeft[a])
                };
                if (list is not null)
                {
                    compatTemplate[a * 4 + d] = (short)list.Count;
                    for (int j = 0; j < list.Count; j++)
                    {
                        int b = list[j];
                        idsList.Add(b);
                        if (b == solidBgId)
                            solidCompat[d * words + (a >> 6)] |= 1UL << (a & 63);
                    }
                }
            }
        }
        offsets[n * 4] = idsList.Count;

        return new OverlappingModel3x3(
            colorCount, bgColor, n, words, center, weights, solidBgId,
            offsets, idsList.ToArray(), compatTemplate, solidCompat)
        { PatternSize = nSize, PatternCodes = idToCode.ToArray() };
    }

    // Backwards-compatible overload for 3-color D4 warren callers
    public static OverlappingModel3x3? Compile(byte[] bitmap, int width, int height, bool periodicInput, bool symmetryD4)
        => Compile(bitmap, width, height, colorCount: 3, bgColor: 0, periodicInput: periodicInput, symmetry: symmetryD4 ? 8 : 1, requireSolidBg: true);
}

public sealed class OverlappingWorkspace
{
    public ulong[] Alive = [];
    public short[] Compat = [];
    public int[] Pops = [];
    public double[] SumW = [];
    public double[] SumWLogW = [];
    public double[] EntropyCache = [];
    public bool[] EntropyDirty = [];
    public int[] Uncollapsed = [];
    public int[] GridToActive = [];
    public int[] ActiveToGrid = [];
    public int[] BanCellStack = [];
    public int[] BanPatStack = [];
    public byte[] OutputSymbols = [];
    public ulong[] ScratchPinMask = new ulong[16];
    public WfcWorkspace EvalWs = new();

    /// <summary>When set, failed rollouts on this workspace record where and why they contradicted.</summary>
    public ContradictionLog? Contradictions;

    /// <summary>
    /// When true, tick 0 bans every pattern that has no possible neighbor on a side where the cell has one
    /// (<c>InitialCompatTemplate[p * 4 + d] == 0</c>) and propagates. Those patterns can never be part of a
    /// finished map there, so this only removes doomed choices. No effect on periodic-input models, which
    /// never have such patterns. On by default; turn it off only to reproduce pre-#6 rollouts.
    /// </summary>
    public bool PreBanDeadPatterns = true;

    /// <summary>
    /// When true, picks the next cell with the pre-#17 linear scan (fresh tie-break noise for every cell on every
    /// step) instead of the entropy heap. Only for reproducing older rollouts; the heap is faster on big maps.
    /// </summary>
    public bool LegacyEntropyScan;

    // Entropy heap (#17): cells by entropy + tick-0 jitter. HeapPos is -1 for cells not in the heap.
    public int[] HeapCells = [];
    public int[] HeapPos = [];
    public double[] HeapKey = [];
    public double[] Jitter = [];
    public int HeapCount;

    public void EnsureCapacity(int gridSize, int activeCount, int patternCount, int words)
    {
        if (GridToActive.Length < gridSize)
        {
            GridToActive = new int[gridSize];
            ActiveToGrid = new int[gridSize];
            OutputSymbols = new byte[gridSize];
        }

        int needAlive = activeCount * words;
        if (Alive.Length < needAlive)
            Alive = new ulong[Math.Max(needAlive, gridSize * 16)];

        // Per-cell buffers are sized by the grid, independently of Alive: a reused workspace can
        // already hold a large enough Alive (small pattern set) while the grid itself has grown.
        if (Pops.Length < gridSize)
        {
            Pops = new int[gridSize];
            SumW = new double[gridSize];
            SumWLogW = new double[gridSize];
            EntropyCache = new double[gridSize];
            EntropyDirty = new bool[gridSize];
            Uncollapsed = new int[gridSize];
            HeapCells = new int[gridSize];
            HeapPos = new int[gridSize];
            HeapKey = new double[gridSize];
            Jitter = new double[gridSize];
        }

        int needCompat = activeCount * patternCount * 4;
        if (Compat.Length < needCompat)
            Compat = new short[needCompat];

        int needStack = activeCount * patternCount;
        if (BanCellStack.Length < needStack)
        {
            BanCellStack = new int[needStack];
            BanPatStack = new int[needStack];
        }

        if (ScratchPinMask.Length < words)
            ScratchPinMask = new ulong[words];
    }
}

/// <summary>
/// Ultra-fast AC-4 supporter-count solver for N=3 Overlapping WFC.
/// Supports both masked/pinned boundary carving (SolveInCanyon) and unconstrained open maps (SolveOpen).
/// </summary>
public static class OverlappingWfcSolver
{
    public static bool SolveOpen(
        OverlappingModel3x3 model,
        int width,
        int height,
        ref FastRng rng,
        OverlappingWorkspace ws,
        out byte[] symbols,
        bool periodic = false,
        bool copyOutput = false,
        int groundColor = -1,
        BorderPins border = default)
    {
        int gridN = width * height;
        int pCount = model.PatternCount;
        int words = model.Words;
        ws.EnsureCapacity(gridN, gridN, pCount, words);

        var g2a = ws.GridToActive;
        var a2g = ws.ActiveToGrid;
        for (int i = 0; i < gridN; i++) { g2a[i] = i; a2g[i] = i; }

        return RunAc4Core(model, gridN, gridN, width, height, maskCells: null, periodic, border.WithGroundFallback(groundColor), ref rng, ws, out symbols, copyOutput);
    }

    /// <summary>
    /// Solves an open map while recording RGB superposition-blend frames for live Collapse Crystallization playback.
    /// </summary>
    public static bool SolveOpenTrace(
        OverlappingModel3x3 model,
        int width,
        int height,
        PngRenderer.Rgba[] palette,
        ref FastRng rng,
        OverlappingWorkspace ws,
        out byte[] symbols,
        out List<byte[]> rgbFrames,
        bool periodic = false,
        int groundColor = -1,
        int maxFrames = 44,
        BorderPins border = default)
    {
        int gridN = width * height;
        int pCount = model.PatternCount;
        int words = model.Words;
        ws.EnsureCapacity(gridN, gridN, pCount, words);

        var g2a = ws.GridToActive;
        var a2g = ws.ActiveToGrid;
        for (int i = 0; i < gridN; i++) { g2a[i] = i; a2g[i] = i; }

        rgbFrames = new List<byte[]>(maxFrames + 2);
        int stride = Math.Max(1, gridN / Math.Max(8, maxFrames));
        return RunAc4Core(
            model, gridN, gridN, width, height, maskCells: null, periodic, border.WithGroundFallback(groundColor),
            ref rng, ws, out symbols, copyOutput: true,
            pinnedSymbols: null, pinFlags: null,
            traceRgbFrames: rgbFrames, tracePalette: palette, traceStride: stride);
    }

    /// <summary>
    /// Living Morph / Gibbs Resampling: un-collapses a rectangular patch (px, py, pw, ph)
    /// while pinning all surrounding cells to their existing symbols, then re-solves with AC-4.
    /// </summary>
    public static bool ResamplePatch(
        OverlappingModel3x3 model,
        int width,
        int height,
        byte[] currentSymbols,
        int px,
        int py,
        int pw,
        int ph,
        ref FastRng rng,
        OverlappingWorkspace ws,
        out byte[] nextSymbols,
        bool periodic = false,
        int groundColor = -1,
        BorderPins border = default)
    {
        int gridN = width * height;
        int pCount = model.PatternCount;
        int words = model.Words;
        ws.EnsureCapacity(gridN, gridN, pCount, words);

        var g2a = ws.GridToActive;
        var a2g = ws.ActiveToGrid;
        for (int i = 0; i < gridN; i++) { g2a[i] = i; a2g[i] = i; }

        var pinFlags = new bool[gridN];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                bool inside = x >= px && x < px + pw && y >= py && y < py + ph;
                pinFlags[y * width + x] = !inside;
            }
        }

        return RunAc4Core(
            model, gridN, gridN, width, height, maskCells: null, periodic, border.WithGroundFallback(groundColor),
            ref rng, ws, out nextSymbols, copyOutput: true,
            pinnedSymbols: currentSymbols, pinFlags: pinFlags);
    }

    public static bool SolveInCanyon(
        OverlappingModel3x3 model,
        CanyonMask mask,
        ref FastRng rng,
        OverlappingWorkspace ws,
        out byte[] symbols,
        bool copyOutput = false)
    {
        int w = mask.Width;
        int h = mask.Height;
        int gridN = w * h;
        var maskCells = mask.Cells;

        ws.EnsureCapacity(gridN, gridN, 1, model.Words);
        var g2a = ws.GridToActive;
        var a2g = ws.ActiveToGrid;
        Array.Fill(g2a, -1, 0, gridN);

        int activeN = 0;
        for (int y = 0; y < h; y++)
        {
            int row = y * w;
            for (int x = 0; x < w; x++)
            {
                int i = row + x;
                var mc = maskCells[i];
                bool isActive = mc == MaskCell.Carvable;
                if (!isActive && mc == MaskCell.Shell)
                {
                    if ((x > 0 && maskCells[i - 1] == MaskCell.Carvable) ||
                        (x + 1 < w && maskCells[i + 1] == MaskCell.Carvable) ||
                        (y > 0 && maskCells[i - w] == MaskCell.Carvable) ||
                        (y + 1 < h && maskCells[i + w] == MaskCell.Carvable))
                    {
                        isActive = true;
                    }
                }
                if (isActive)
                {
                    g2a[i] = activeN;
                    a2g[activeN] = i;
                    activeN++;
                }
            }
        }

        if (activeN == 0)
        {
            symbols = copyOutput ? new byte[gridN] : ws.OutputSymbols;
            Array.Fill(symbols, model.BackgroundColor, 0, gridN);
            return true;
        }

        return RunAc4Core(model, gridN, activeN, w, h, maskCells, periodic: false, border: default, ref rng, ws, out symbols, copyOutput);
    }

    private static bool RunAc4Core(
        OverlappingModel3x3 model,
        int gridN,
        int activeN,
        int w,
        int h,
        MaskCell[]? maskCells,
        bool periodic,
        BorderPins border,
        ref FastRng rng,
        OverlappingWorkspace ws,
        out byte[] symbols,
        bool copyOutput,
        byte[]? pinnedSymbols = null,
        bool[]? pinFlags = null,
        List<byte[]>? traceRgbFrames = null,
        PngRenderer.Rgba[]? tracePalette = null,
        int traceStride = 16)
    {
        int pCount = model.PatternCount;
        int words = model.Words;
        ws.EnsureCapacity(gridN, activeN, pCount, words);

        var alive = ws.Alive;
        var compat = ws.Compat;
        var pops = ws.Pops;
        var sumW = ws.SumW;
        var sumWLW = ws.SumWLogW;
        var entVal = ws.EntropyCache;
        var entDirty = ws.EntropyDirty;
        var banCell = ws.BanCellStack;
        var banPat = ws.BanPatStack;
        var g2a = ws.GridToActive;
        var a2g = ws.ActiveToGrid;
        var pinMask = ws.ScratchPinMask;

        ulong lastWordMask = (pCount & 63) == 0 ? ulong.MaxValue : ((1UL << (pCount & 63)) - 1UL);
        int cellCompatBytes = pCount * 4 * sizeof(short);
        var template = model.InitialCompatTemplate;

        for (int ai = 0; ai < activeN; ai++)
        {
            int aOff = ai * words;
            for (int wd = 0; wd < words - 1; wd++) alive[aOff + wd] = ulong.MaxValue;
            alive[aOff + words - 1] = lastWordMask;

            Buffer.BlockCopy(template, 0, compat, ai * cellCompatBytes, cellCompatBytes);
            pops[ai] = pCount;
            sumW[ai] = model.TotalWeight;
            sumWLW[ai] = model.TotalWeightLogWeight;
            entVal[ai] = model.FullEntropy;
            entDirty[ai] = false;
        }

        int stackTop = 0;

        // Tick-0 border pins (closed frame, sky row, ground row) for open maps
        if (maskCells is null && !border.IsEmpty && !PinBorder(model, ws, border, alive, pops, sumW, sumWLW, entDirty, banCell, banPat, ref stackTop, g2a, a2g, w, h))
        {
            symbols = copyOutput ? new byte[gridN] : ws.OutputSymbols;
            return false;
        }

        // Tick-0 boundary pinning when running inside a mask (e.g. Qud canyon cliff shell)
        if (maskCells is not null)
        {
            for (int ai = 0; ai < activeN; ai++)
            {
                int gi = a2g[ai];
                bool isShell = maskCells[gi] == MaskCell.Shell;
                int gx = gi % w;
                int gy = gi / w;

                bool needsPin = isShell;
                for (int wd = 0; wd < words - 1; wd++) pinMask[wd] = ulong.MaxValue;
                pinMask[words - 1] = lastWordMask;

                if (isShell)
                {
                    for (int wd = 0; wd < words; wd++)
                        pinMask[wd] &= model.BgCenterMask[wd];
                }

                for (int d = 0; d < 4; d++)
                {
                    int nx = gx + Dir.Dx[d];
                    int ny = gy + Dir.Dy[d];
                    if ((uint)nx >= (uint)w || (uint)ny >= (uint)h) continue;
                    int nGi = ny * w + nx;
                    if (g2a[nGi] < 0)
                    {
                        needsPin = true;
                        int scOff = d * words;
                        for (int wd = 0; wd < words; wd++)
                            pinMask[wd] &= model.SolidBgCompat[scOff + wd];
                    }
                }

                if (needsPin)
                {
                    int aOff = ai * words;
                    for (int wd = 0; wd < words; wd++)
                    {
                        ulong toBan = alive[aOff + wd] & ~pinMask[wd];
                        int baseId = wd << 6;
                        while (toBan != 0)
                        {
                            int p = baseId + BitOperations.TrailingZeroCount(toBan);
                            toBan &= toBan - 1;
                            if (!Ban(model, alive, pops, sumW, sumWLW, entDirty, banCell, banPat, ref stackTop, ai, p))
                            {
                                LogTickZero(ws, model, a2g, w, h, ai, p, ContradictionCause.Pin);
                                symbols = copyOutput ? new byte[gridN] : ws.OutputSymbols;
                                return false;
                            }
                        }
                    }
                }
            }
        }

        // Tick-0 explicit symbol pinning for Living Morph / partial-patch resampling
        if (pinnedSymbols is not null && pinFlags is not null)
        {
            for (int ai = 0; ai < activeN; ai++)
            {
                int gi = a2g[ai];
                if (!pinFlags[gi]) continue;
                byte targetSym = pinnedSymbols[gi];
                for (int p = 0; p < pCount; p++)
                {
                    if (model.CenterSymbol[p] != targetSym)
                    {
                        if (!Ban(model, alive, pops, sumW, sumWLW, entDirty, banCell, banPat, ref stackTop, ai, p))
                        {
                            LogTickZero(ws, model, a2g, w, h, ai, p, ContradictionCause.Pin);
                            symbols = copyOutput ? new byte[gridN] : ws.OutputSymbols;
                            return false;
                        }
                    }
                }
            }
        }

        // Tick-0 static pre-ban: patterns with no possible neighbor on a side that has a neighbor cell
        if (ws.PreBanDeadPatterns && !PreBanDead(model, ws, alive, pops, sumW, sumWLW, entDirty, banCell, banPat, ref stackTop, g2a, a2g, activeN, w, h, periodic))
        {
            symbols = copyOutput ? new byte[gridN] : ws.OutputSymbols;
            return false;
        }

        if (stackTop > 0 && !PropagateAc4(model, alive, compat, pops, sumW, sumWLW, entDirty, banCell, banPat, ref stackTop, g2a, a2g, w, h, periodic))
        {
            LogPropagationFailure(ws, model, alive, pops, g2a, a2g, w, h, periodic, banCell[stackTop], banPat[stackTop], 0);
            symbols = copyOutput ? new byte[gridN] : ws.OutputSymbols;
            return false;
        }

        if (traceRgbFrames is not null && tracePalette is not null)
            traceRgbFrames.Add(CaptureSuperpositionRgb(model, alive, pops, activeN, gridN, a2g, words, tracePalette));

        // Observation order: lowest entropy first, ties broken by per-cell jitter drawn once at tick 0 and kept in an
        // indexed min-heap (#17). LegacyEntropyScan restores the old linear scan with fresh noise every step.
        bool useHeap = !ws.LegacyEntropyScan;
        var uncol = ws.Uncollapsed;
        int uncolCount = 0;
        if (useHeap)
        {
            if (!EntropyHeap.Build(ws, pops, sumW, sumWLW, entDirty, activeN, ref rng))
            {
                LogEmptyCell(ws, model, pops, a2g, activeN, w, h, -1, 0);
                symbols = copyOutput ? new byte[gridN] : ws.OutputSymbols;
                return false;
            }
        }
        else
        {
            for (int ai = 0; ai < activeN; ai++)
            {
                int pop = pops[ai];
                if (pop == 0)
                {
                    LogEmptyCell(ws, model, pops, a2g, activeN, w, h, ai, 0);
                    symbols = copyOutput ? new byte[gridN] : ws.OutputSymbols;
                    return false;
                }
                if (pop > 1) uncol[uncolCount++] = ai;
            }
        }

        int observeSteps = 0;
        while (true)
        {
            int bestAi = -1;
            if (useHeap)
            {
                bestAi = EntropyHeap.Next(ws, pops, sumW, sumWLW, entDirty, activeN);
                if (bestAi == EntropyHeap.Emptied)
                {
                    LogEmptyCell(ws, model, pops, a2g, activeN, w, h, -1, observeSteps);
                    symbols = copyOutput ? new byte[gridN] : ws.OutputSymbols;
                    return false;
                }
                if (bestAi < 0) break;
            }
            else
            {
                if (uncolCount == 0) break;
                int bestPos = -1;
                double bestEnt = double.PositiveInfinity;

                for (int k = 0; k < uncolCount; )
                {
                    int ai = uncol[k];
                    int pop = pops[ai];
                    if (pop <= 1)
                    {
                        if (pop == 0)
                        {
                            LogEmptyCell(ws, model, pops, a2g, activeN, w, h, ai, observeSteps);
                            symbols = copyOutput ? new byte[gridN] : ws.OutputSymbols;
                            return false;
                        }
                        uncol[k] = uncol[--uncolCount];
                        continue;
                    }

                    double e;
                    if (!entDirty[ai])
                    {
                        e = entVal[ai];
                    }
                    else
                    {
                        double sw = sumW[ai];
                        e = sw > 1e-12 ? Math.Log(sw) - (sumWLW[ai] / sw) : 0.0;
                        entVal[ai] = e;
                        entDirty[ai] = false;
                    }

                    double noisy = e + rng.NextDouble() * 1e-4;
                    if (noisy < bestEnt)
                    {
                        bestEnt = noisy;
                        bestAi = ai;
                        bestPos = k;
                    }
                    k++;
                }

                if (bestAi == -1) break;
                uncol[bestPos] = uncol[--uncolCount];
            }

            int bOff = bestAi * words;
            double pick = rng.NextDouble() * Math.Max(1e-12, sumW[bestAi]);
            int chosen = -1;
            double acc = 0;
            for (int wd = 0; wd < words && chosen < 0; wd++)
            {
                ulong bits = alive[bOff + wd];
                int baseId = wd << 6;
                while (bits != 0)
                {
                    int p = baseId + BitOperations.TrailingZeroCount(bits);
                    bits &= bits - 1;
                    acc += model.Weights[p];
                    if (acc >= pick) { chosen = p; break; }
                }
            }
            if (chosen < 0)
            {
                for (int wd = 0; wd < words; wd++)
                    if (alive[bOff + wd] != 0) { chosen = (wd << 6) + BitOperations.TrailingZeroCount(alive[bOff + wd]); break; }
            }

            stackTop = 0;
            for (int wd = 0; wd < words; wd++)
            {
                ulong bits = alive[bOff + wd];
                if (wd == (chosen >> 6)) bits &= ~(1UL << (chosen & 63));
                int baseId = wd << 6;
                while (bits != 0)
                {
                    int p = baseId + BitOperations.TrailingZeroCount(bits);
                    bits &= bits - 1;
                    if (!Ban(model, alive, pops, sumW, sumWLW, entDirty, banCell, banPat, ref stackTop, bestAi, p))
                    {
                        symbols = copyOutput ? new byte[gridN] : ws.OutputSymbols;
                        return false;
                    }
                }
            }

            if (stackTop > 0 && !PropagateAc4(model, alive, compat, pops, sumW, sumWLW, entDirty, banCell, banPat, ref stackTop, g2a, a2g, w, h, periodic))
            {
                LogPropagationFailure(ws, model, alive, pops, g2a, a2g, w, h, periodic, banCell[stackTop], banPat[stackTop], observeSteps + 1);
                symbols = copyOutput ? new byte[gridN] : ws.OutputSymbols;
                return false;
            }

            observeSteps++;
            if (traceRgbFrames is not null && tracePalette is not null && (observeSteps % traceStride == 0))
                traceRgbFrames.Add(CaptureSuperpositionRgb(model, alive, pops, activeN, gridN, a2g, words, tracePalette));
        }

        if (traceRgbFrames is not null && tracePalette is not null)
            traceRgbFrames.Add(CaptureSuperpositionRgb(model, alive, pops, activeN, gridN, a2g, words, tracePalette));

        symbols = copyOutput ? new byte[gridN] : ws.OutputSymbols;
        Array.Fill(symbols, model.BackgroundColor, 0, gridN);
        for (int ai = 0; ai < activeN; ai++)
        {
            int aOff = ai * words;
            int chosen = 0;
            for (int wd = 0; wd < words; wd++)
            {
                ulong bits = alive[aOff + wd];
                if (bits != 0) { chosen = (wd << 6) + BitOperations.TrailingZeroCount(bits); break; }
            }
            symbols[a2g[ai]] = model.CenterSymbol[chosen];
        }
        return true;
    }

    private static byte[] CaptureSuperpositionRgb(
        OverlappingModel3x3 model,
        ulong[] alive,
        int[] pops,
        int activeN,
        int gridN,
        int[] a2g,
        int words,
        PngRenderer.Rgba[] palette)
    {
        var rgb = new byte[gridN * 3];
        double invMaxPop = 1.0 / Math.Max(1, model.PatternCount);
        for (int ai = 0; ai < activeN; ai++)
        {
            int aOff = ai * words;
            double sr = 0, sg = 0, sb = 0, sw = 0;
            for (int wd = 0; wd < words; wd++)
            {
                ulong bits = alive[aOff + wd];
                int baseId = wd << 6;
                while (bits != 0)
                {
                    int p = baseId + BitOperations.TrailingZeroCount(bits);
                    bits &= bits - 1;
                    double w = model.Weights[p];
                    byte sym = model.CenterSymbol[p];
                    var col = sym < palette.Length ? palette[sym] : default;
                    sr += col.R * w;
                    sg += col.G * w;
                    sb += col.B * w;
                    sw += w;
                }
            }
            int di = a2g[ai] * 3;
            if (sw > 1e-9)
            {
                double r = sr / sw, g = sg / sw, b = sb / sw;
                if (pops[ai] > 1)
                {
                    // Uncollapsed superposition cell: cool abyssal pelagic shimmer brightening near crystallization frontier
                    double ent = Math.Clamp(pops[ai] * invMaxPop, 0.0, 1.0);
                    double frontier = 1.0 - ent; // 0 = deep unresolved, 1 = about to collapse!
                    double tr = 5 + frontier * 76;
                    double tg = 32 + frontier * 168;
                    double tb = 52 + frontier * 138;
                    double mix = 0.72 - frontier * 0.14;
                    r = r * (1.0 - mix) + tr * mix;
                    g = g * (1.0 - mix) + tg * mix;
                    b = b * (1.0 - mix) + tb * mix;
                }
                rgb[di] = (byte)Math.Clamp((int)Math.Round(r), 0, 255);
                rgb[di + 1] = (byte)Math.Clamp((int)Math.Round(g), 0, 255);
                rgb[di + 2] = (byte)Math.Clamp((int)Math.Round(b), 0, 255);
            }
        }
        return rgb;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int FirstAlive(ulong[] alive, int ai, int words)
    {
        int off = ai * words;
        for (int wd = 0; wd < words; wd++)
            if (alive[off + wd] != 0) return (wd << 6) + BitOperations.TrailingZeroCount(alive[off + wd]);
        return -1;
    }

    /// <summary>
    /// After a failed propagation: cell <paramref name="ai"/> just lost its last pattern <paramref name="q"/>.
    /// Finds the side whose neighbor no longer offers q any support (the cause) and records it.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void LogPropagationFailure(
        OverlappingWorkspace ws, OverlappingModel3x3 model, ulong[] alive, int[] pops,
        int[] g2a, int[] a2g, int w, int h, bool periodic, int ai, int q, int step)
    {
        var log = ws.Contradictions;
        if (log is null) return;
        int words = model.Words;
        int gi = a2g[ai];
        int gx = gi % w, gy = gi / w;
        int fromX = -1, fromY = -1, fromPattern = -1, side = -1;
        var offsets = model.NeighborOffsets;
        var ids = model.NeighborIds;
        for (int d = 0; d < 4 && side < 0; d++)
        {
            int nx = gx + Dir.Dx[d], ny = gy + Dir.Dy[d];
            if (periodic)
            {
                if (nx < 0) nx += w; else if (nx >= w) nx -= w;
                if (ny < 0) ny += h; else if (ny >= h) ny -= h;
            }
            else if ((uint)nx >= (uint)w || (uint)ny >= (uint)h) continue;
            int nAi = g2a[ny * w + nx];
            if (nAi < 0) continue;
            bool supported = false;
            for (int k = offsets[q * 4 + d]; k < offsets[q * 4 + d + 1] && !supported; k++)
            {
                int b = ids[k];
                supported = (alive[nAi * words + (b >> 6)] & (1UL << (b & 63))) != 0;
            }
            if (!supported)
            {
                side = d; fromX = nx; fromY = ny;
                fromPattern = pops[nAi] == 1 ? FirstAlive(alive, nAi, words) : -1;
            }
        }
        log.Record(model.PatternCount, w, h, new ContradictionEvent(gx, gy, q, fromX, fromY, fromPattern, side, step, ContradictionCause.Propagation));
    }

    /// <summary>
    /// A cell found with no pattern left outside propagation (the observation loop's pop == 0 exits). AC-4
    /// normally fails first, so these are rare, but the log should count every failed rollout. The last
    /// pattern lost and its source are unknown here, so they are -1. <paramref name="ai"/> = -1 finds the
    /// first emptied cell. Failure path only.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void LogEmptyCell(OverlappingWorkspace ws, OverlappingModel3x3 model, int[] pops, int[] a2g, int activeN, int w, int h, int ai, int step)
    {
        var log = ws.Contradictions;
        if (log is null) return;
        if (ai < 0)
            for (int i = 0; i < activeN; i++)
                if (pops[i] == 0) { ai = i; break; }
        int x = -1, y = -1;
        if (ai >= 0) { int gi = a2g[ai]; x = gi % w; y = gi / w; }
        log.Record(model.PatternCount, w, h, new ContradictionEvent(x, y, -1, -1, -1, -1, -1, step, ContradictionCause.Propagation));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void LogTickZero(OverlappingWorkspace ws, OverlappingModel3x3 model, int[] a2g, int w, int h, int ai, int p, ContradictionCause cause)
    {
        var log = ws.Contradictions;
        if (log is null) return;
        int gi = a2g[ai];
        log.Record(model.PatternCount, w, h, new ContradictionEvent(gi % w, gi / w, p, -1, -1, -1, -1, 0, cause));
    }

    /// <summary>
    /// Tick 0: on every border cell the pins name a color for, bans each pattern whose output symbol is another
    /// color. Walks the top row, the bottom row, then the left and right columns, so a bottom-row-only pin bans
    /// in the same order the old ground-row loop did.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool PinBorder(
        OverlappingModel3x3 model,
        OverlappingWorkspace ws,
        BorderPins border,
        ulong[] alive,
        int[] pops,
        double[] sumW,
        double[] sumWLW,
        bool[] entDirty,
        int[] banCell,
        int[] banPat,
        ref int stackTop,
        int[] g2a,
        int[] a2g,
        int w,
        int h)
    {
        int bg = model.BackgroundColor;
        for (int y = 0; y < h; y++)
        {
            bool edgeRow = y == 0 || y == h - 1;
            int step = edgeRow || w == 1 ? 1 : w - 1;
            for (int x = 0; x < w; x += step)
            {
                int color = border.ColorAt(x, y, w, h, bg);
                if (color < 0 || color >= model.ColorCount) continue; // out-of-palette pins are ignored, as ground was
                int ai = g2a[y * w + x];
                if (ai < 0) continue;
                if (!PinCellToColor(model, ws, alive, pops, sumW, sumWLW, entDirty, banCell, banPat, ref stackTop, a2g, w, h, ai, color))
                    return false;
            }
        }
        return true;
    }

    private static bool PinCellToColor(
        OverlappingModel3x3 model,
        OverlappingWorkspace ws,
        ulong[] alive,
        int[] pops,
        double[] sumW,
        double[] sumWLW,
        bool[] entDirty,
        int[] banCell,
        int[] banPat,
        ref int stackTop,
        int[] a2g,
        int w,
        int h,
        int ai,
        int color)
    {
        int words = model.Words;
        var keep = model.CenterColorMasks;
        int kOff = color * words;
        int aOff = ai * words;
        for (int wd = 0; wd < words; wd++)
        {
            ulong toBan = alive[aOff + wd] & ~keep[kOff + wd];
            int baseId = wd << 6;
            while (toBan != 0)
            {
                int p = baseId + BitOperations.TrailingZeroCount(toBan);
                toBan &= toBan - 1;
                if (!Ban(model, alive, pops, sumW, sumWLW, entDirty, banCell, banPat, ref stackTop, ai, p))
                {
                    LogTickZero(ws, model, a2g, w, h, ai, p, ContradictionCause.Pin);
                    return false;
                }
            }
        }
        return true;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool PreBanDead(
        OverlappingModel3x3 model,
        OverlappingWorkspace ws,
        ulong[] alive,
        int[] pops,
        double[] sumW,
        double[] sumWLW,
        bool[] entDirty,
        int[] banCell,
        int[] banPat,
        ref int stackTop,
        int[] g2a,
        int[] a2g,
        int activeN,
        int w,
        int h,
        bool periodic)
    {
        var deadOnSide = model.DeadOnSideMask;
        if (deadOnSide.Length == 0) return true; // periodic-input models never have any
        int words = model.Words;

        for (int ai = 0; ai < activeN; ai++)
        {
            int gi = a2g[ai];
            int gx = gi % w, gy = gi / w;
            for (int d = 0; d < 4; d++)
            {
                int nx = gx + Dir.Dx[d], ny = gy + Dir.Dy[d];
                if (periodic)
                {
                    if (nx < 0) nx += w; else if (nx >= w) nx -= w;
                    if (ny < 0) ny += h; else if (ny >= h) ny -= h;
                }
                else if ((uint)nx >= (uint)w || (uint)ny >= (uint)h) continue;
                if (g2a[ny * w + nx] < 0) continue;

                for (int wd = 0; wd < words; wd++)
                {
                    ulong bits = deadOnSide[d * words + wd] & alive[ai * words + wd];
                    int baseId = wd << 6;
                    while (bits != 0)
                    {
                        int p = baseId + BitOperations.TrailingZeroCount(bits);
                        bits &= bits - 1;
                        if (!Ban(model, alive, pops, sumW, sumWLW, entDirty, banCell, banPat, ref stackTop, ai, p))
                        {
                            LogTickZero(ws, model, a2g, w, h, ai, p, ContradictionCause.PreBan);
                            return false;
                        }
                    }
                }
            }
        }
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool Ban(
        OverlappingModel3x3 model,
        ulong[] alive,
        int[] pops,
        double[] sumW,
        double[] sumWLW,
        bool[] entDirty,
        int[] banCell,
        int[] banPat,
        ref int stackTop,
        int ai,
        int p)
    {
        int idx = ai * model.Words + (p >> 6);
        ulong bit = 1UL << (p & 63);
        if ((alive[idx] & bit) == 0) return true;

        alive[idx] &= ~bit;
        int rem = --pops[ai];
        if (rem <= 0)
        {
            // Failure path only: leave the emptied cell and its last pattern just past the stack top,
            // so a caller can explain the contradiction without the hot loop carrying anything extra.
            banCell[stackTop] = ai;
            banPat[stackTop] = p;
            return false;
        }

        sumW[ai] -= model.Weights[p];
        sumWLW[ai] -= model.WeightLogWeights[p];
        entDirty[ai] = true;

        banCell[stackTop] = ai;
        banPat[stackTop] = p;
        stackTop++;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool PropagateAc4(
        OverlappingModel3x3 model,
        ulong[] alive,
        short[] compat,
        int[] pops,
        double[] sumW,
        double[] sumWLW,
        bool[] entDirty,
        int[] banCell,
        int[] banPat,
        ref int stackTop,
        int[] g2a,
        int[] a2g,
        int w,
        int h,
        bool periodic)
    {
        int pCount = model.PatternCount;
        int cellCompatStride = pCount * 4;
        var offsets = model.NeighborOffsets;
        var nIds = model.NeighborIds;

        while (stackTop > 0)
        {
            stackTop--;
            int ai = banCell[stackTop];
            int p = banPat[stackTop];
            int gi = a2g[ai];
            int gx = gi % w;
            int gy = gi / w;
            int pBase = p * 4;

            for (int d = 0; d < 4; d++)
            {
                int nx = gx + Dir.Dx[d];
                int ny = gy + Dir.Dy[d];
                if (periodic)
                {
                    if (nx < 0) nx += w; else if (nx >= w) nx -= w;
                    if (ny < 0) ny += h; else if (ny >= h) ny -= h;
                }
                else
                {
                    if ((uint)nx >= (uint)w || (uint)ny >= (uint)h) continue;
                }

                int nAi = g2a[ny * w + nx];
                if (nAi < 0) continue;

                int opp = Dir.Opposite[d];
                int start = offsets[pBase + d];
                int end = offsets[pBase + d + 1];
                int nCompatBase = nAi * cellCompatStride + opp;

                for (int k = start; k < end; k++)
                {
                    int q = nIds[k];
                    int cIdx = nCompatBase + (q << 2);
                    if (--compat[cIdx] == 0)
                    {
                        if (!Ban(model, alive, pops, sumW, sumWLW, entDirty, banCell, banPat, ref stackTop, nAi, q))
                            return false;
                    }
                }
            }
        }
        return true;
    }
}

/// <summary>
/// Indexed binary min-heap over cells keyed by Shannon entropy plus a per-cell jitter drawn once at tick 0 (#17).
/// Keys are refreshed after each propagation from <c>EntropyDirty</c>, which <c>Ban</c> already sets, so the AC-4 hot
/// loop is unchanged; finding the dirty cells is one vectorized byte scan instead of a log, a random draw and a
/// compare for every open cell.
/// </summary>
internal static class EntropyHeap
{
    public const int Emptied = -2;

    private static double Entropy(double sw, double swlw) => sw > 1e-12 ? Math.Log(sw) - (swlw / sw) : 0.0;

    /// <summary>Draws the jitter, clears the dirty flags and heapifies every open cell. False if a cell is already empty.</summary>
    public static bool Build(OverlappingWorkspace ws, int[] pops, double[] sumW, double[] sumWLW, bool[] entDirty, int activeN, ref FastRng rng)
    {
        var cells = ws.HeapCells;
        var pos = ws.HeapPos;
        var key = ws.HeapKey;
        var jitter = ws.Jitter;
        int n = 0;
        for (int ai = 0; ai < activeN; ai++)
        {
            jitter[ai] = rng.NextDouble() * 1e-4;
            entDirty[ai] = false;
            int pop = pops[ai];
            if (pop == 0) return false;
            if (pop > 1)
            {
                key[ai] = Entropy(sumW[ai], sumWLW[ai]) + jitter[ai];
                pos[ai] = n;
                cells[n++] = ai;
            }
            else pos[ai] = -1;
        }
        ws.HeapCount = n;
        for (int i = (n >> 1) - 1; i >= 0; i--) SiftDown(cells, pos, key, n, i);
        return true;
    }

    /// <summary>
    /// Refreshes every cell the last propagation touched, then pops the lowest-entropy open cell.
    /// Returns the cell, -1 when every cell is collapsed, or <see cref="Emptied"/> if a cell has no pattern left.
    /// </summary>
    public static int Next(OverlappingWorkspace ws, int[] pops, double[] sumW, double[] sumWLW, bool[] entDirty, int activeN)
    {
        var cells = ws.HeapCells;
        var pos = ws.HeapPos;
        var key = ws.HeapKey;
        var jitter = ws.Jitter;
        int n = ws.HeapCount;

        var dirty = System.Runtime.InteropServices.MemoryMarshal.AsBytes(entDirty.AsSpan(0, activeN));
        int at = 0;
        while (true)
        {
            int k = dirty.Slice(at).IndexOfAnyExcept((byte)0);
            if (k < 0) break;
            int ai = at + k;
            at = ai + 1;
            dirty[ai] = 0;
            int pop = pops[ai];
            int i = pos[ai];
            if (pop <= 1)
            {
                if (pop == 0) { ws.HeapCount = n; return Emptied; }
                if (i >= 0) Remove(cells, pos, key, ref n, i);
                continue;
            }
            if (i < 0) continue; // already observed (its entry was popped); cannot happen while pop > 1, but stay safe
            double nk = Entropy(sumW[ai], sumWLW[ai]) + jitter[ai];
            double old = key[ai];
            key[ai] = nk;
            if (nk < old) SiftUp(cells, pos, key, i);
            else if (nk > old) SiftDown(cells, pos, key, n, i);
        }

        if (n == 0) { ws.HeapCount = 0; return -1; }
        int best = cells[0];
        Remove(cells, pos, key, ref n, 0);
        ws.HeapCount = n;
        return best;
    }

    private static void Remove(int[] cells, int[] pos, double[] key, ref int n, int i)
    {
        int gone = cells[i];
        pos[gone] = -1;
        n--;
        if (i == n) return;
        int last = cells[n];
        cells[i] = last;
        pos[last] = i;
        if (i > 0 && key[last] < key[cells[(i - 1) >> 1]]) SiftUp(cells, pos, key, i);
        else SiftDown(cells, pos, key, n, i);
    }

    private static void SiftUp(int[] cells, int[] pos, double[] key, int i)
    {
        int c = cells[i];
        double ck = key[c];
        while (i > 0)
        {
            int parent = (i - 1) >> 1;
            int pc = cells[parent];
            if (key[pc] <= ck) break;
            cells[i] = pc;
            pos[pc] = i;
            i = parent;
        }
        cells[i] = c;
        pos[c] = i;
    }

    private static void SiftDown(int[] cells, int[] pos, double[] key, int n, int i)
    {
        int c = cells[i];
        double ck = key[c];
        while (true)
        {
            int l = 2 * i + 1;
            if (l >= n) break;
            int r = l + 1;
            int m = r < n && key[cells[r]] < key[cells[l]] ? r : l;
            int mc = cells[m];
            if (key[mc] >= ck) break;
            cells[i] = mc;
            pos[mc] = i;
            i = m;
        }
        cells[i] = c;
        pos[c] = i;
    }
}
