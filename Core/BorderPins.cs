namespace WfrQud.Core;

public enum BorderSide { Top, Right, Bottom, Left }

/// <summary>
/// A run of border cells on one side that does not take that side's pin: <paramref name="Color"/> -1 leaves
/// them free, any other value pins them to that color instead (a door in a closed frame, say).
/// <paramref name="Start"/> counts from the left (top and bottom sides) or from the top (left and right sides).
/// </summary>
public readonly record struct BorderGap(BorderSide Side, int Start, int Length, int Color = -1);

/// <summary>
/// Tick-0 border pins for open maps: each side can pin its outermost row or column of cells to one color.
/// A cell is pinned by banning every pattern whose output symbol is another color, then propagating, so the
/// map still has to be a valid collapse everywhere else.
/// <para>
/// Colors are palette indices, -1 for a free side, or <see cref="Background"/> for the model's background
/// color. Where two sides meet at a corner, the top or bottom row wins over the left or right column.
/// Gaps win over both, which is what exits and doors build on.
/// </para>
/// <c>default(BorderPins)</c> pins nothing.
/// </summary>
public readonly struct BorderPins : IEquatable<BorderPins>
{
    /// <summary>Stands for the model's background color (resolved when the map is solved).</summary>
    public const int Background = -2;

    // Stored as color + 3 so that default(BorderPins) is all free: 0 = free, 1 = background, 3.. = color 0..
    private readonly byte _top, _right, _bottom, _left;

    public IReadOnlyList<BorderGap>? Gaps { get; }

    public BorderPins(int top = -1, int right = -1, int bottom = -1, int left = -1, IReadOnlyList<BorderGap>? gaps = null)
    {
        _top = Store(top);
        _right = Store(right);
        _bottom = Store(bottom);
        _left = Store(left);
        Gaps = gaps is { Count: > 0 } ? gaps : null;
    }

    private static byte Store(int c) => c switch
    {
        -1 => 0,
        Background => 1,
        >= 0 and < 16 => (byte)(c + 3),
        _ => throw new ArgumentOutOfRangeException(nameof(c), c, "a border pin is a color index 0..15, -1 (free) or BorderPins.Background")
    };

    private static int Load(byte s) => s switch { 0 => -1, 1 => Background, _ => s - 3 };

    public int Top => Load(_top);
    public int Right => Load(_right);
    public int Bottom => Load(_bottom);
    public int Left => Load(_left);

    public bool IsEmpty => _top == 0 && _right == 0 && _bottom == 0 && _left == 0 && Gaps is null;

    public static BorderPins None => default;

    /// <summary>Bottom row only, as the old <c>groundColor</c> argument did.</summary>
    public static BorderPins Ground(int color) => color < 0 ? default : new(bottom: color);

    /// <summary>All four sides pinned to one color (closed frame).</summary>
    public static BorderPins Frame(int color = Background) => new(color, color, color, color);

    /// <summary>
    /// The pins the profile fields describe: a closed frame in the background color, with the sky and ground
    /// rows (when set) taking the top and bottom rows instead. Negative sky/ground mean unset.
    /// </summary>
    public static BorderPins FromSettings(int groundColor, int skyColor = -1, bool closed = false)
    {
        int side = closed ? Background : -1;
        int top = skyColor is >= 0 and < 16 ? skyColor : side;
        int bottom = groundColor is >= 0 and < 16 ? groundColor : side;
        if (top == -1 && bottom == -1 && side == -1) return default;
        return new(top, side, bottom, side);
    }

    /// <summary>The same pins with the bottom row set to <paramref name="groundColor"/> when it is free.</summary>
    public BorderPins WithGroundFallback(int groundColor)
        => groundColor < 0 || _bottom != 0 ? this : new(Top, Right, groundColor, Left, Gaps);

    /// <summary>
    /// The pin for cell (x, y) of a w x h map, with <see cref="Background"/> resolved to <paramref name="bg"/>:
    /// a color index, or -1 when the cell is free.
    /// </summary>
    public int ColorAt(int x, int y, int w, int h, int bg)
    {
        if (Gaps is { } gaps)
        {
            for (int i = 0; i < gaps.Count; i++)
            {
                var g = gaps[i];
                bool onSide = g.Side switch
                {
                    BorderSide.Top => y == 0,
                    BorderSide.Bottom => y == h - 1,
                    BorderSide.Left => x == 0,
                    _ => x == w - 1
                };
                if (!onSide) continue;
                int along = g.Side is BorderSide.Top or BorderSide.Bottom ? x : y;
                if (along >= g.Start && along < g.Start + g.Length) return g.Color < 0 ? -1 : g.Color;
            }
        }

        byte s = 0;
        if (y == 0) s = _top;
        if (s == 0 && y == h - 1) s = _bottom;
        if (s == 0 && x == 0) s = _left;
        if (s == 0 && x == w - 1) s = _right;
        return s switch { 0 => -1, 1 => bg, _ => s - 3 };
    }

    public bool Equals(BorderPins other)
        => _top == other._top && _right == other._right && _bottom == other._bottom && _left == other._left
           && ReferenceEquals(Gaps, other.Gaps);

    public override bool Equals(object? obj) => obj is BorderPins o && Equals(o);
    public override int GetHashCode() => HashCode.Combine(_top, _right, _bottom, _left, Gaps);

    public override string ToString()
    {
        if (IsEmpty) return "none";
        static string F(int c) => c switch { -1 => "-", Background => "bg", _ => c.ToString() };
        string s = $"top={F(Top)} right={F(Right)} bottom={F(Bottom)} left={F(Left)}";
        return Gaps is null ? s : s + $" gaps={Gaps.Count}";
    }
}
