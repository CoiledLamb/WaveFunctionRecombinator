namespace WfrQud.Core;

/// <summary>A rectangle of the input, in input pixels.</summary>
public readonly record struct RoomRect(int X, int Y, int W, int H)
{
    public int Area => W * H;
    public bool Overlaps(RoomRect o) => X < o.X + o.W && o.X < X + W && Y < o.Y + o.H && o.Y < Y + H;
}

/// <summary>Settings for <see cref="RoomSlicer.Slice"/>. Output settings are the ones the room is rolled with.</summary>
public sealed record RoomSliceOptions
{
    public int Symmetry { get; init; } = 8;
    public int PatternSize { get; init; } = 3;
    /// <summary>Smallest room side. 0 = auto (2N + 2).</summary>
    public int MinSide { get; init; }
    /// <summary>Largest room side. 0 = auto (half the input's longer side, at least the smallest side).</summary>
    public int MaxSide { get; init; }
    /// <summary>Rooms must have at least this many distinct patterns (as a non-periodic sample).</summary>
    public int MinPatterns { get; init; } = 6;
    /// <summary>Most candidate rectangles checked; above it positions and sizes are stepped by 2, 3, …</summary>
    public int MaxCandidates { get; init; } = 250_000;
    /// <summary>Fresh rolls per shortlisted room.</summary>
    public int Rollouts { get; init; } = 32;
    /// <summary>A room is kept when the low end of its 95% pass range is at least this.</summary>
    public double MinPassLow { get; init; } = 0.8;
    public int MaxRooms { get; init; } = 24;
    /// <summary>Stop after this many shortlisted rooms fail their rolls.</summary>
    public int MaxRejects { get; init; } = 32;
    public int GenWidth { get; init; } = 44;
    public int GenHeight { get; init; } = 30;
    public bool PeriodicOutput { get; init; }
    public BorderPins Border { get; init; }
    public ulong Seed { get; init; } = 0x5_11CE_0000UL;
    /// <summary>Rectangles already taken (rooms picked by hand): candidates overlapping them are skipped.</summary>
    public RoomRect[] Reserved { get; init; } = [];
    /// <summary>Thread cap (-1 = all cores). Changes speed only, never the result.</summary>
    public int MaxThreads { get; init; } = -1;
}

/// <summary>A room the slicer kept: its rectangle, pixels (row-major, W x H) and measured pass range.</summary>
public sealed record SlicedRoom(RoomRect Rect, int Patterns, PassRange Pass, byte[] Pixels);

/// <summary>Result of <see cref="RoomSlicer.Check"/>: the room, whether it clears the bar, and its dead cells (input indices).</summary>
public sealed record RoomCheck(SlicedRoom Room, bool Passes, int[] DeadCells);

/// <summary>A shortlisted room that failed its rolls (kept so a UI can show why it was skipped).</summary>
public sealed record RejectedRoom(RoomRect Rect, int Patterns, PassRange Pass);

public sealed record RoomSliceResult(
    SlicedRoom[] Rooms,
    RejectedRoom[] Rejected,
    int Candidates,
    int Clean,
    int Step,
    int MinSide,
    int MaxSide,
    /// <summary>Input cells inside no room.</summary>
    int Uncovered);

/// <summary>Live progress from <see cref="RoomSlicer.Slice"/>.</summary>
public abstract record RoomSliceEvent
{
    /// <summary>The static scan finished: how many rectangles were checked and how many are clean.</summary>
    public sealed record Scanned(int Candidates, int Clean, int Step) : RoomSliceEvent;
    /// <summary>Rolls start on this candidate.</summary>
    public sealed record Checking(RoomRect Rect) : RoomSliceEvent;
    public sealed record Kept(SlicedRoom Room) : RoomSliceEvent;
    public sealed record Skipped(RejectedRoom Room) : RoomSliceEvent;
}

/// <summary>
/// The room slicer: cuts an input into non-overlapping rectangles that each work on their own as a
/// non-periodic WFC sample (no edge matching between rooms).
/// <list type="number">
/// <item>Scan: every rectangle with sides in [min, max] is run through the static dead-pattern check as a
/// non-periodic sample. Clean ones (nothing dead, enough distinct patterns) are candidates.</item>
/// <item>Rank: distinct patterns (the richest sample) times (1 - share of the frame that cuts through drawn
/// content)^4, so rooms prefer to end on background and only cut where they must (corridors). Ties go to
/// the smaller area, then position.</item>
/// <item>Confirm, greedily: walk the ranking, skip anything overlapping a kept room, roll the rest
/// <see cref="RoomSliceOptions.Rollouts"/> times at the output size, keep it when the 95% pass range's low
/// end clears <see cref="RoomSliceOptions.MinPassLow"/>.</item>
/// </list>
/// The result depends only on the input and options: each roll's seed comes from its room's rectangle
/// and roll number, and the walk is sequential, so thread count changes speed, not answers.
/// </summary>
public static class RoomSlicer
{
    public static RoomSliceResult Slice(
        byte[] bitmap, int width, int height, int colorCount, byte bgColor,
        RoomSliceOptions opt,
        Action<RoomSliceEvent>? onEvent = null,
        CancellationToken cancellationToken = default)
    {
        PatternWindow.Validate(opt.PatternSize);
        if (width < 1 || height < 1 || bitmap.Length < width * height)
            throw new ArgumentException("bitmap is smaller than width x height", nameof(bitmap));

        var (minSide, maxSide) = Sides(width, height, opt);
        var po = new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = opt.MaxThreads };

        // ---- 1. enumerate + static scan --------------------------------------------------------
        int step = 1;
        List<RoomRect> rects;
        while (true)
        {
            long count = CountRects(width, height, minSide, maxSide, step);
            if (count <= opt.MaxCandidates || step >= Math.Max(1, maxSide)) { rects = Enumerate(width, height, minSide, maxSide, step); break; }
            step++;
        }

        var patterns = new int[rects.Count]; // 0 = not a candidate
        var cuts = new int[rects.Count];
        Parallel.For(0, rects.Count, po,
            () => new DeadPatternWorkspace(),
            (i, _, ws) =>
            {
                var r = rects[i];
                var s = StaticDeadPatterns.Summarize(bitmap, width, height, r.X, r.Y, r.W, r.H,
                    opt.Symmetry, periodicInput: false, ws, opt.PatternSize);
                if (s.Clean && s.PatternCount >= opt.MinPatterns && s.PatternCount < OverlappingModel3x3.MaxPatterns
                    && HasTwoColors(bitmap, width, r))
                {
                    patterns[i] = s.PatternCount;
                    cuts[i] = Cuts(bitmap, width, height, bgColor, r);
                }
                return ws;
            },
            _ => { });

        var order = new List<int>();
        for (int i = 0; i < rects.Count; i++) if (patterns[i] > 0) order.Add(i);
        var score = new double[rects.Count];
        foreach (int i in order) score[i] = Score(patterns[i], cuts[i], rects[i]);
        order.Sort((a, b) =>
        {
            int c = score[b].CompareTo(score[a]); if (c != 0) return c;
            c = rects[a].Area.CompareTo(rects[b].Area); if (c != 0) return c;
            c = rects[a].Y.CompareTo(rects[b].Y); if (c != 0) return c;
            c = rects[a].X.CompareTo(rects[b].X); if (c != 0) return c;
            c = rects[a].H.CompareTo(rects[b].H); if (c != 0) return c;
            return rects[a].W.CompareTo(rects[b].W);
        });
        onEvent?.Invoke(new RoomSliceEvent.Scanned(rects.Count, order.Count, step));

        // ---- 2. greedy confirm -----------------------------------------------------------------
        var kept = new List<SlicedRoom>();
        var rejected = new List<RejectedRoom>();
        foreach (int idx in order)
        {
            if (kept.Count >= opt.MaxRooms || rejected.Count >= opt.MaxRejects) break;
            cancellationToken.ThrowIfCancellationRequested();
            var r = rects[idx];
            if (OverlapsAny(r, kept) || opt.Reserved.Any(r.Overlaps)) continue;
            onEvent?.Invoke(new RoomSliceEvent.Checking(r));
            var (pass, px) = Measure(bitmap, width, r, colorCount, bgColor, opt, po);
            if (pass.Rolls > 0 && pass.Low >= opt.MinPassLow)
            {
                var room = new SlicedRoom(r, patterns[idx], pass, px);
                kept.Add(room);
                onEvent?.Invoke(new RoomSliceEvent.Kept(room));
            }
            else
            {
                var rej = new RejectedRoom(r, patterns[idx], pass);
                rejected.Add(rej);
                onEvent?.Invoke(new RoomSliceEvent.Skipped(rej));
            }
        }

        int covered = kept.Sum(k => k.Rect.Area) + opt.Reserved.Sum(r => r.Area);
        return new RoomSliceResult(kept.ToArray(), rejected.ToArray(), rects.Count, order.Count, step,
            minSide, maxSide, width * height - covered);
    }

    /// <summary>
    /// Checks one hand-picked rectangle as a room: the static dead-pattern check, then the same rolls as
    /// <see cref="Slice"/>. Never refuses; <see cref="RoomCheck.Passes"/> says whether the slicer would
    /// have kept it.
    /// </summary>
    public static RoomCheck Check(
        byte[] bitmap, int width, int height, int colorCount, byte bgColor, RoomRect r,
        RoomSliceOptions opt, CancellationToken cancellationToken = default)
    {
        PatternWindow.Validate(opt.PatternSize);
        if (r.X < 0 || r.Y < 0 || r.W < 1 || r.H < 1 || r.X + r.W > width || r.Y + r.H > height)
            throw new ArgumentOutOfRangeException(nameof(r), $"room {r} is outside the {width}x{height} input");
        var rep = StaticDeadPatterns.Analyze(bitmap, width, height, r.X, r.Y, r.W, r.H, opt.Symmetry, periodicInput: false, patternSize: opt.PatternSize);
        var dead = rep.DeadCells().Select(c => c.Y * width + c.X).ToArray();
        var po = new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = opt.MaxThreads };
        var (pass, px) = Measure(bitmap, width, r, colorCount, bgColor, opt, po);
        bool ok = rep.Summary.Clean && pass.Rolls > 0 && pass.Low >= opt.MinPassLow;
        return new RoomCheck(new SlicedRoom(r, rep.Summary.PatternCount, pass, px), ok, dead);
    }

    /// <summary>Resolved [min, max] room side for an input and options.</summary>
    public static (int Min, int Max) Sides(int width, int height, RoomSliceOptions opt)
    {
        int n = opt.PatternSize;
        int longest = Math.Max(width, height);
        int min = opt.MinSide > 0 ? opt.MinSide : 2 * n + 2;
        min = Math.Max(min, n);
        int max = opt.MaxSide > 0 ? opt.MaxSide : Math.Max(min, longest / 2);
        max = Math.Min(max, longest);
        return (min, Math.Max(min, max));
    }

    /// <summary>Copies a rectangle out of a bitmap, row-major.</summary>
    public static byte[] Crop(byte[] bitmap, int width, RoomRect r)
    {
        var px = new byte[r.Area];
        for (int y = 0; y < r.H; y++)
            Array.Copy(bitmap, (r.Y + y) * width + r.X, px, y * r.W, r.W);
        return px;
    }

    /// <summary>Rolls one room as a standalone non-periodic sample. Seed comes from the rectangle only.</summary>
    public static (PassRange Pass, byte[] Pixels) Measure(byte[] bitmap, int width, RoomRect r, int colorCount, byte bgColor, RoomSliceOptions opt, ParallelOptions? po = null)
    {
        var px = Crop(bitmap, width, r);
        var model = OverlappingModel3x3.Compile(px, r.W, r.H, colorCount, bgColor,
            periodicInput: false, symmetry: opt.Symmetry, patternSize: opt.PatternSize);
        if (model is null) return (PassStats.Wilson(0, 0), px);

        ulong roomSeed = opt.Seed ^ ((ulong)r.X * 0x9E3779B97F4A7C15UL) ^ ((ulong)r.Y << 16) ^ ((ulong)r.W << 32) ^ ((ulong)r.H << 48);
        int passes = 0;
        // One stream per roll, so the count does not depend on how rolls spread over threads.
        Parallel.For(0, opt.Rollouts, po ?? new ParallelOptions(),
            () => (Ws: new OverlappingWorkspace(), Passes: 0),
            (i, loop, st) =>
            {
                var rng = new FastRng(roomSeed ^ ((ulong)(i + 1) * 0xD1B54A32D192ED03UL));
                if (OverlappingWfcSolver.SolveOpen(model, opt.GenWidth, opt.GenHeight, ref rng, st.Ws, out _,
                        periodic: opt.PeriodicOutput, copyOutput: false, border: opt.Border))
                    st.Passes++;
                return st;
            },
            st => Interlocked.Add(ref passes, st.Passes));
        return (PassStats.Wilson(passes, opt.Rollouts), px);
    }

    internal static double Score(int patterns, int cuts, RoomRect r)
    {
        int perim = 2 * (r.W + r.H);
        double cutFrac = (double)cuts / perim;
        double keep = 1 - cutFrac;
        keep *= keep;
        return patterns * keep * keep; // (1 - cut share)^4: tried 0/2/4/8 on a 48x32 dungeon, 4 cuts only through corridors

    }

    /// <summary>
    /// Frame cells where the room cuts through drawn content: the cell just inside the frame and the one
    /// just outside are both non-background. Outside the input counts as background.
    /// </summary>
    public static int Cuts(byte[] bmp, int width, int height, byte bg, RoomRect r)
    {
        int cuts = 0;
        for (int x = r.X; x < r.X + r.W; x++)
        {
            if (r.Y > 0 && bmp[r.Y * width + x] != bg && bmp[(r.Y - 1) * width + x] != bg) cuts++;
            int yb = r.Y + r.H - 1;
            if (yb + 1 < height && bmp[yb * width + x] != bg && bmp[(yb + 1) * width + x] != bg) cuts++;
        }
        for (int y = r.Y; y < r.Y + r.H; y++)
        {
            if (r.X > 0 && bmp[y * width + r.X] != bg && bmp[y * width + r.X - 1] != bg) cuts++;
            int xr = r.X + r.W - 1;
            if (xr + 1 < width && bmp[y * width + xr] != bg && bmp[y * width + xr + 1] != bg) cuts++;
        }
        return cuts;
    }

    private static bool OverlapsAny(RoomRect r, List<SlicedRoom> kept)
    {
        foreach (var k in kept) if (r.Overlaps(k.Rect)) return true;
        return false;
    }

    private static bool HasTwoColors(byte[] bmp, int width, RoomRect r)
    {
        byte first = bmp[r.Y * width + r.X];
        for (int y = r.Y; y < r.Y + r.H; y++)
            for (int x = r.X; x < r.X + r.W; x++)
                if (bmp[y * width + x] != first) return true;
        return false;
    }

    private static long CountRects(int width, int height, int min, int max, int step)
    {
        long total = 0;
        for (int h = min; h <= Math.Min(max, height); h += step)
            for (int w = min; w <= Math.Min(max, width); w += step)
                total += (long)((width - w) / step + 1) * ((height - h) / step + 1);
        return total;
    }

    private static List<RoomRect> Enumerate(int width, int height, int min, int max, int step)
    {
        var list = new List<RoomRect>();
        for (int h = min; h <= Math.Min(max, height); h += step)
            for (int w = min; w <= Math.Min(max, width); w += step)
                for (int y = 0; y + h <= height; y += step)
                    for (int x = 0; x + w <= width; x += step)
                        list.Add(new RoomRect(x, y, w, h));
        return list;
    }
}
