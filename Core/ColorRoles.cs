using WfrQud.Profiles;

namespace WfrQud.Core;

/// <summary>
/// Which palette index plays which part in a wall-rim (dungeon) bitmap: the background
/// (outer rock), the walkable floor, and the wall rim that shields the floor from the background.
/// Worked out from the picture's shape, never from how bright the colors are, so a light floor
/// with darker walls reads the same as a dark floor with light walls.
/// </summary>
public readonly record struct ColorRoles(byte Bg, int Floor = -1, int Wall = -1)
{
    /// <summary>True when a floor color is known, i.e. the bitmap is read with wall-rim semantics.</summary>
    public bool WallRim => Floor >= 0;

    /// <summary>
    /// Finds the floor and wall from the picture alone. A color counts as floor when at least 8 of
    /// its pixels exist and fewer than 8% of them touch the background (4-neighbors); its wall is the
    /// color that most often borders it. That wall must face the background itself (at least 10% of its
    /// pixels touch it) and at least 85% of its pixels must border the floor (8-neighbors), so a thin
    /// rim counts while a broad region, or a ring nested inside another ring (an island's beach inside
    /// its shallows), does not.
    /// When no color passes that test it still names a floor if there is a non-background color,
    /// taking the one that touches the background least.
    /// </summary>
    public static ColorRoles Infer(byte[] px, int w, int h, int colorCount, byte bg)
    {
        int k = Math.Max(colorCount, 1);
        var count = new int[16];
        var touch = new int[16];
        for (int y = 0; y < h; y++)
        {
            int row = y * w;
            for (int x = 0; x < w; x++)
            {
                int i = row + x;
                byte c = px[i];
                if (c == bg || c >= 16) continue;
                count[c]++;
                if ((x > 0 && px[i - 1] == bg) || (x + 1 < w && px[i + 1] == bg) ||
                    (y > 0 && px[i - w] == bg) || (y + 1 < h && px[i + w] == bg))
                    touch[c]++;
            }
        }

        if (colorCount >= 3)
        {
            // Largest shielded color whose shield is a thin rim around it.
            int best = -1, bestWall = -1;
            for (int c = 0; c < k && c < 16; c++)
            {
                if (c == bg || count[c] < 8 || touch[c] * 100 >= count[c] * 8) continue;
                int wall = RimOf(px, w, h, (byte)c, bg);
                // the rim must itself face the background (it is what holds the background out)...
                if (wall < 0 || touch[wall] * 10 < count[wall]) continue;
                // ...and be thin: most of it hugs the floor
                if (!IsThinRim(px, w, h, (byte)wall, (byte)c, count[wall])) continue;
                if (best < 0 || count[c] > count[best]) { best = c; bestWall = wall; }
            }
            if (best >= 0) return new ColorRoles(bg, best, bestWall);
        }

        int floor = -1;
        for (int c = 0; c < k && c < 16; c++)
        {
            if (c == bg || count[c] == 0) continue;
            if (floor < 0) { floor = c; continue; }
            // lower share of background-touching pixels wins; ties go to the bigger color
            long lhs = (long)touch[c] * count[floor], rhs = (long)touch[floor] * count[c];
            if (lhs < rhs || (lhs == rhs && count[c] > count[floor])) floor = c;
        }
        return floor < 0 ? new ColorRoles(bg) : WithFloor(px, w, h, colorCount, bg, floor);
    }

    /// <summary>Roles for a known floor color; the wall is whatever rims it (or any other color).</summary>
    public static ColorRoles WithFloor(byte[] px, int w, int h, int colorCount, byte bg, int floor)
    {
        int wall = RimOf(px, w, h, (byte)floor, bg);
        if (wall < 0)
        {
            // Nothing borders the floor: fall back to the most common remaining color.
            var count = new int[16];
            foreach (byte c in px) if (c < 16) count[c]++;
            for (int c = 0; c < colorCount && c < 16; c++)
                if (c != bg && c != floor && count[c] > 0 && (wall < 0 || count[c] > count[wall])) wall = c;
        }
        return new ColorRoles(bg, floor, wall);
    }

    /// <summary>
    /// Roles for a run: explicit <c>FloorColor</c>/<c>WallColor</c> win, then the picture's shape.
    /// A profile that asks for wall-rim scoring (<c>WallRim</c>, a <c>FloorColor</c>, or canyon carving)
    /// always gets a floor; any other profile gets the background alone.
    /// </summary>
    public static ColorRoles Resolve(ProfileTargetConfig profile, byte[] px, int w, int h, int colorCount, byte bg)
        => Resolve(profile.WallRim || profile.Mode == "canyon", profile.FloorColor, profile.WallColor, px, w, h, colorCount, bg);

    public static ColorRoles Resolve(bool wantWallRim, int floorOverride, int wallOverride, byte[] px, int w, int h, int colorCount, byte bg)
    {
        Validate(floorOverride, colorCount, "floor");
        Validate(wallOverride, colorCount, "wall");
        if (floorOverride >= 0 && floorOverride == bg)
            throw new ArgumentException($"Floor color {floorOverride} is also the background color.");

        if (!wantWallRim && floorOverride < 0) return new ColorRoles(bg);
        var roles = floorOverride >= 0
            ? WithFloor(px, w, h, colorCount, bg, floorOverride)
            : Infer(px, w, h, colorCount, bg);
        if (wallOverride >= 0 && roles.WallRim) roles = roles with { Wall = wallOverride };
        return roles;
    }

    private static void Validate(int idx, int colorCount, string what)
    {
        if (idx >= colorCount)
            throw new ArgumentException($"The {what} color {idx} is not one of the {colorCount} colors (0..{colorCount - 1}).");
    }

    /// <summary>The non-floor, non-background color that most often borders the floor (4-neighbors), or -1.</summary>
    private static int RimOf(byte[] px, int w, int h, byte floor, byte bg)
    {
        var adj = new int[16];
        for (int y = 0; y < h; y++)
        {
            int row = y * w;
            for (int x = 0; x < w; x++)
            {
                int i = row + x;
                if (px[i] != floor) continue;
                if (x > 0) Tally(px[i - 1]);
                if (x + 1 < w) Tally(px[i + 1]);
                if (y > 0) Tally(px[i - w]);
                if (y + 1 < h) Tally(px[i + w]);
            }
        }
        int best = -1;
        for (int c = 0; c < 16; c++)
            if (adj[c] > 0 && (best < 0 || adj[c] > adj[best])) best = c;
        return best;

        void Tally(byte c) { if (c != floor && c != bg && c < 16) adj[c]++; }
    }

    private static bool IsThinRim(byte[] px, int w, int h, byte wall, byte floor, int wallCount)
    {
        if (wallCount == 0) return false;
        int near = 0;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                if (px[y * w + x] != wall) continue;
                bool hit = false;
                for (int dy = -1; dy <= 1 && !hit; dy++)
                {
                    int ny = y + dy;
                    if ((uint)ny >= (uint)h) continue;
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int nx = x + dx;
                        if ((uint)nx < (uint)w && px[ny * w + nx] == floor) { hit = true; break; }
                    }
                }
                if (hit) near++;
            }
        }
        return near * 20 >= wallCount * 17;
    }
}
