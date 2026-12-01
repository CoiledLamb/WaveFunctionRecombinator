using System.Numerics;
using System.Runtime.CompilerServices;

namespace WfrQud.Core;

/// <summary>
/// Fast, deterministic SplitMix64 + Xoshiro256** PRNG (allocation-free, thread-local).
/// </summary>
public struct FastRng
{
    private ulong _s0, _s1, _s2, _s3;

    public FastRng(ulong seed)
    {
        _s0 = SplitMix(ref seed);
        _s1 = SplitMix(ref seed);
        _s2 = SplitMix(ref seed);
        _s3 = SplitMix(ref seed);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong SplitMix(ref ulong x)
    {
        ulong z = x += 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ulong NextU64()
    {
        ulong result = BitOperations.RotateLeft(_s1 * 5, 7) * 9;
        ulong t = _s1 << 17;
        _s2 ^= _s0;
        _s3 ^= _s1;
        _s1 ^= _s2;
        _s0 ^= _s3;
        _s2 ^= t;
        _s3 = BitOperations.RotateLeft(_s3, 45);
        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public double NextDouble() => (NextU64() >> 11) * (1.0 / (1UL << 53));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int NextInt(int maxExclusive) => (int)(NextU64() % (ulong)maxExclusive);

    public double NextGaussian()
    {
        double u1 = Math.Max(1e-12, NextDouble());
        double u2 = NextDouble();
        return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
    }
}

public readonly record struct ContradictionInfo(int X, int Y, int NeighborTileA, int NeighborTileB, int DirFromA);

public readonly record struct WfcResult(
    bool Succeeded,
    int Width,
    int Height,
    int[] Grid,
    ContradictionInfo? Failure
);

/// <summary>
/// Reusable per-thread buffers for both WFC (up to 128 tiles via UInt128) and Evaluator.
/// </summary>
public sealed class WfcWorkspace
{
    public UInt128[] Wave = [];
    public int[] Stack = [];
    public int[] Output = [];
    public int[] Active = [];
    public UInt128[] EntropyMaskCache = [];
    public double[] EntropyCache = [];
    public double[] Weights = new double[128];
    public double[] WeightLogWeights = new double[128];

    // Reusable Evaluator scratch buffers
    public bool[] EvalCarved = [];
    public bool[] EvalChamberCapable = [];
    public bool[] EvalRoom = [];
    public bool[] EvalVisited = [];
    public int[] EvalQueue = [];
    public int[] EvalCompId = [];

    public void EnsureCapacity(int cellCount)
    {
        if (Wave.Length < cellCount)
        {
            Wave = new UInt128[cellCount];
            Stack = new int[cellCount * 4];
            Output = new int[cellCount];
            Active = new int[cellCount];
            EntropyMaskCache = new UInt128[cellCount];
            EntropyCache = new double[cellCount];

            EvalCarved = new bool[cellCount];
            EvalChamberCapable = new bool[cellCount];
            EvalRoom = new bool[cellCount];
            EvalVisited = new bool[cellCount];
            EvalQueue = new int[cellCount];
            EvalCompId = new int[cellCount];
        }
    }
}

/// <summary>
/// High-speed 128-bit bitmask Simple Tiled WFC solver with compact swap-remove active list
/// and lazy Shannon entropy caching.
/// </summary>
public static class BitmaskWfc
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int PopCount(UInt128 v) => (int)UInt128.PopCount(v);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int TrailingZeroCount(UInt128 v) => (int)UInt128.TrailingZeroCount(v);

    public static WfcResult Solve(
        Tileset tileset,
        ReadOnlySpan<double> tileWeights,
        UInt128[] adjacency,
        int width,
        int height,
        ref FastRng rng,
        WfcWorkspace ws,
        ReadOnlySpan<UInt128> pinnedMasks = default,
        bool periodic = false,
        bool copyOutput = false)
    {
        int n = width * height;
        int tileCount = tileset.Count;
        UInt128 fullMask = tileset.FullMask;
        ws.EnsureCapacity(n);

        UInt128 activeMask = UInt128.Zero;
        double fullSumW = 0;
        double fullSumWLogW = 0;
        for (int t = 0; t < tileCount; t++)
        {
            double w = tileWeights[t];
            if (w > 1e-9)
            {
                activeMask |= UInt128.One << t;
                double wlw = w * Math.Log(w);
                ws.Weights[t] = w;
                ws.WeightLogWeights[t] = wlw;
                fullSumW += w;
                fullSumWLogW += wlw;
            }
            else
            {
                ws.Weights[t] = 0;
                ws.WeightLogWeights[t] = 0;
            }
        }

        if (activeMask == UInt128.Zero)
        {
            activeMask = fullMask;
            fullSumW = tileCount;
            fullSumWLogW = 0;
        }

        double baseEntropy = Math.Log(fullSumW) - (fullSumWLogW / fullSumW);

        var wave = ws.Wave;
        var stack = ws.Stack;
        var active = ws.Active;
        var entMask = ws.EntropyMaskCache;
        var entVal = ws.EntropyCache;
        int stackTop = 0;

        bool hasPins = !pinnedMasks.IsEmpty;
        for (int i = 0; i < n; i++)
        {
            UInt128 m = hasPins ? pinnedMasks[i] : activeMask;
            if (hasPins)
            {
                if (m == fullMask)
                    m = activeMask;
                else if ((m & activeMask) != UInt128.Zero)
                    m &= activeMask;
            }

            wave[i] = m;
            entMask[i] = activeMask;
            entVal[i] = baseEntropy;

            if (m == UInt128.Zero)
                return new WfcResult(false, width, height, copyOutput ? new int[n] : ws.Output, new ContradictionInfo(i % width, i / width, -1, -1, -1));

            if (m != activeMask)
                stack[stackTop++] = i;
        }

        if (stackTop > 0)
        {
            var fail = Propagate(wave, ref stack, ref stackTop, adjacency, width, height, periodic);
            ws.Stack = stack;
            if (fail is not null)
                return new WfcResult(false, width, height, copyOutput ? new int[n] : ws.Output, fail);
        }

        int activeCount = 0;
        for (int i = 0; i < n; i++)
        {
            UInt128 m = wave[i];
            int pop = PopCount(m);
            if (pop > 1)
                active[activeCount++] = i;
            else if (pop == 0)
                return new WfcResult(false, width, height, copyOutput ? new int[n] : ws.Output, new ContradictionInfo(i % width, i / width, -1, -1, -1));
        }

        while (activeCount > 0)
        {
            int bestActivePos = -1;
            int bestIdx = -1;
            double bestEntropy = double.PositiveInfinity;

            for (int k = 0; k < activeCount; )
            {
                int i = active[k];
                UInt128 m = wave[i];
                int pop = PopCount(m);
                if (pop <= 1)
                {
                    if (pop == 0)
                        return new WfcResult(false, width, height, copyOutput ? new int[n] : ws.Output, new ContradictionInfo(i % width, i / width, -1, -1, -1));
                    active[k] = active[--activeCount];
                    continue;
                }

                double entropy;
                if (entMask[i] == m)
                {
                    entropy = entVal[i];
                }
                else
                {
                    double sumW = 0;
                    double sumWLogW = 0;
                    UInt128 tmp = m;
                    while (tmp != UInt128.Zero)
                    {
                        int t = TrailingZeroCount(tmp);
                        tmp &= tmp - UInt128.One;
                        double w = ws.Weights[t];
                        if (w <= 0) w = 1e-6;
                        sumW += w;
                        sumWLogW += ws.WeightLogWeights[t];
                    }
                    entropy = Math.Log(sumW) - (sumWLogW / sumW);
                    entMask[i] = m;
                    entVal[i] = entropy;
                }

                double noisy = entropy + rng.NextDouble() * 1e-4;
                if (noisy < bestEntropy)
                {
                    bestEntropy = noisy;
                    bestIdx = i;
                    bestActivePos = k;
                }
                k++;
            }

            if (bestIdx == -1)
                break;

            active[bestActivePos] = active[--activeCount];

            UInt128 domain = wave[bestIdx];
            double totalW = 0;
            UInt128 scan = domain;
            while (scan != UInt128.Zero)
            {
                int t = TrailingZeroCount(scan);
                scan &= scan - UInt128.One;
                double w = ws.Weights[t];
                totalW += w > 0 ? w : 1e-6;
            }

            double pick = rng.NextDouble() * totalW;
            int chosen = TrailingZeroCount(domain);
            scan = domain;
            double acc = 0;
            while (scan != UInt128.Zero)
            {
                int t = TrailingZeroCount(scan);
                scan &= scan - UInt128.One;
                double w = ws.Weights[t];
                acc += w > 0 ? w : 1e-6;
                if (acc >= pick)
                {
                    chosen = t;
                    break;
                }
            }

            wave[bestIdx] = UInt128.One << chosen;
            stackTop = 0;
            stack[stackTop++] = bestIdx;

            var failure = Propagate(wave, ref stack, ref stackTop, adjacency, width, height, periodic);
            ws.Stack = stack;
            if (failure is not null)
                return new WfcResult(false, width, height, copyOutput ? new int[n] : ws.Output, failure);
        }

        int[] output = copyOutput ? new int[n] : ws.Output;
        for (int i = 0; i < n; i++)
            output[i] = TrailingZeroCount(wave[i]);

        return new WfcResult(true, width, height, output, null);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ContradictionInfo? Propagate(
        UInt128[] wave,
        ref int[] stack,
        ref int stackTop,
        UInt128[] adjacency,
        int width,
        int height,
        bool periodic)
    {
        while (stackTop > 0)
        {
            int idx = stack[--stackTop];
            UInt128 srcMask = wave[idx];
            int x = idx % width;
            int y = idx / width;

            for (int d = 0; d < 4; d++)
            {
                int nx = x + Dir.Dx[d];
                int ny = y + Dir.Dy[d];

                if (periodic)
                {
                    if (nx < 0) nx += width;
                    else if (nx >= width) nx -= width;
                    if (ny < 0) ny += height;
                    else if (ny >= height) ny -= height;
                }
                else
                {
                    if ((uint)nx >= (uint)width || (uint)ny >= (uint)height)
                        continue;
                }

                int nIdx = ny * width + nx;
                UInt128 curNeighbor = wave[nIdx];

                UInt128 allowed;
                if ((srcMask & (srcMask - UInt128.One)) == UInt128.Zero)
                {
                    int t = TrailingZeroCount(srcMask);
                    allowed = adjacency[(t << 2) + d];
                }
                else
                {
                    allowed = UInt128.Zero;
                    UInt128 tmp = srcMask;
                    while (tmp != UInt128.Zero)
                    {
                        int t = TrailingZeroCount(tmp);
                        tmp &= tmp - UInt128.One;
                        allowed |= adjacency[(t << 2) + d];
                    }
                }

                UInt128 nextNeighbor = curNeighbor & allowed;
                if (nextNeighbor != curNeighbor)
                {
                    wave[nIdx] = nextNeighbor;
                    if (nextNeighbor == UInt128.Zero)
                    {
                        int a = TrailingZeroCount(srcMask);
                        int b = TrailingZeroCount(curNeighbor);
                        return new ContradictionInfo(nx, ny, a, b, d);
                    }
                    // A cell is re-queued every time its domain shrinks, so the queue can outgrow
                    // its initial size. Grow it: dropping the entry would skip propagation and
                    // let an adjacency violation through silently.
                    if (stackTop == stack.Length)
                        Array.Resize(ref stack, Math.Max(16, stack.Length * 2));
                    stack[stackTop++] = nIdx;
                }
            }
        }
        return null;
    }

    public static (bool IsValid, int[]? Assignment, ContradictionInfo? Failure) VerifyExactReconstruction(
        Tileset tileset,
        UInt128[] adjacency,
        char[] symbolGrid,
        int width,
        int height,
        bool periodic,
        int maxBacktracks = 5000)
    {
        int n = width * height;
        var initial = new UInt128[n];
        for (int i = 0; i < n; i++)
        {
            UInt128 m = tileset.MaskForBaseSymbol(symbolGrid[i]);
            if (m == UInt128.Zero)
                return (false, null, new ContradictionInfo(i % width, i / width, -1, -1, -1));
            initial[i] = m;
        }

        var stack = new int[n * 4];
        int stackTop = 0;
        for (int i = 0; i < n; i++) stack[stackTop++] = i;

        var firstFail = Propagate(initial, ref stack, ref stackTop, adjacency, width, height, periodic);
        if (firstFail is not null)
            return (false, null, firstFail);

        int backtracks = 0;
        ContradictionInfo? lastFail = null;

        bool Search(UInt128[] state)
        {
            int pick = -1;
            int minPop = int.MaxValue;
            for (int i = 0; i < n; i++)
            {
                int pop = PopCount(state[i]);
                if (pop == 0) return false;
                if (pop > 1 && pop < minPop)
                {
                    minPop = pop;
                    pick = i;
                    if (pop == 2) break;
                }
            }

            if (pick == -1) return true;
            if (backtracks >= maxBacktracks) return false;

            UInt128 choices = state[pick];
            while (choices != UInt128.Zero)
            {
                int t = TrailingZeroCount(choices);
                choices &= choices - UInt128.One;

                var clone = (UInt128[])state.Clone();
                clone[pick] = UInt128.One << t;
                int top = 0;
                stack[top++] = pick;
                var fail = Propagate(clone, ref stack, ref top, adjacency, width, height, periodic);
                if (fail is null)
                {
                    if (Search(clone))
                    {
                        Array.Copy(clone, state, n);
                        return true;
                    }
                }
                else
                {
                    lastFail = fail;
                }
                backtracks++;
                if (backtracks >= maxBacktracks) return false;
            }
            return false;
        }

        if (Search(initial))
        {
            var result = new int[n];
            for (int i = 0; i < n; i++)
                result[i] = TrailingZeroCount(initial[i]);
            return (true, result, null);
        }

        return (false, null, lastFail);
    }
}
