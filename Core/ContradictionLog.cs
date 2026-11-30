namespace WfrQud.Core;

/// <summary>Why a rollout ran a cell out of options.</summary>
public enum ContradictionCause : byte
{
    /// <summary>A neighbor lost patterns and this cell's last option lost its support (AC-4 propagation).</summary>
    Propagation,
    /// <summary>Tick-0 pinning (ground row, canyon shell, Living Morph pins) banned everything here.</summary>
    Pin,
    /// <summary>Tick-0 statically dead pattern pre-ban (<see cref="OverlappingWorkspace.PreBanDeadPatterns"/>) banned everything here.</summary>
    PreBan,
}

/// <summary>
/// One contradiction: output cell (X, Y) ran out of patterns. <see cref="Pattern"/> is the last pattern
/// it lost. For propagation, (FromX, FromY) is the neighbor whose ban caused it, <see cref="Dir"/> is the
/// side of (X, Y) that neighbor sits on, and <see cref="FromPattern"/> is the neighbor's pattern if it had
/// already collapsed to one (else -1). <see cref="Step"/> is the observation count (0 = tick 0).
/// </summary>
public readonly record struct ContradictionEvent(
    int X, int Y, int Pattern,
    int FromX, int FromY, int FromPattern, int Dir,
    int Step, ContradictionCause Cause);

/// <summary>
/// Runtime contradiction hotspots (issue #6, second checkbox). Attach one to
/// <see cref="OverlappingWorkspace.Contradictions"/> and every failed rollout on that workspace adds to it.
/// Only the failure path writes here, so successful rollouts cost nothing extra.
///
/// Pattern ids are the model's ids. Map them back to sample pixels with
/// <see cref="DeadPatternReport.CellHeat"/> from a <see cref="StaticDeadPatterns.Analyze(byte[],int,int,int,bool,DeadPatternWorkspace?)"/>
/// run on the same bitmap and settings.
/// </summary>
public sealed class ContradictionLog
{
    /// <summary>Events kept in <see cref="Events"/>; later ones are only counted.</summary>
    public int MaxEvents { get; set; } = 256;

    /// <summary>Contradictions seen since the last <see cref="Reset"/>.</summary>
    public int Count { get; private set; }

    public List<ContradictionEvent> Events { get; } = new();

    /// <summary>Per model pattern id: times it was the last option of a cell that ran out.</summary>
    public int[] EmptiedHits { get; private set; } = [];

    /// <summary>Per model pattern id: times it was the collapsed neighbor whose ban emptied a cell.</summary>
    public int[] NeighborHits { get; private set; } = [];

    /// <summary>Per output cell (row-major, width of the last solve): contradictions there.</summary>
    public int[] CellHits { get; private set; } = [];

    public int OutputWidth { get; private set; }
    public int OutputHeight { get; private set; }

    /// <summary>EmptiedHits + NeighborHits, one entry per pattern.</summary>
    public int[] PatternHits()
    {
        var r = new int[Math.Max(EmptiedHits.Length, NeighborHits.Length)];
        for (int i = 0; i < EmptiedHits.Length; i++) r[i] += EmptiedHits[i];
        for (int i = 0; i < NeighborHits.Length; i++) r[i] += NeighborHits[i];
        return r;
    }

    public void Reset()
    {
        Count = 0;
        Events.Clear();
        Array.Clear(EmptiedHits);
        Array.Clear(NeighborHits);
        Array.Clear(CellHits);
    }

    internal void Record(int patternCount, int w, int h, in ContradictionEvent e)
    {
        if (EmptiedHits.Length < patternCount)
        {
            var a = EmptiedHits; EmptiedHits = new int[patternCount]; a.CopyTo(EmptiedHits, 0);
            var b = NeighborHits; NeighborHits = new int[patternCount]; b.CopyTo(NeighborHits, 0);
        }
        if (OutputWidth != w || OutputHeight != h)
        {
            // A different output size makes old cell coordinates meaningless.
            OutputWidth = w; OutputHeight = h;
            CellHits = new int[w * h];
        }

        Count++;
        if (Events.Count < MaxEvents) Events.Add(e);
        if ((uint)e.Pattern < (uint)patternCount) EmptiedHits[e.Pattern]++;
        if ((uint)e.FromPattern < (uint)patternCount) NeighborHits[e.FromPattern]++;
        if ((uint)e.X < (uint)w && (uint)e.Y < (uint)h) CellHits[e.Y * w + e.X]++;
    }
}
