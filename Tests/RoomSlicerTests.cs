using WfrQud.Core;

namespace WfrQud.Tests;

/// <summary>Tests for the room slicer (bonus pieces).</summary>
public static class RoomSlicerTests
{
    private sealed class CheckFailed(string message) : Exception(message);

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new CheckFailed(message);
    }

    // '#' rock (background), 'W' wall, '.' floor: three walled rooms joined by corridors.
    private static readonly string[] Dungeon =
    [
        "################################",
        "#WWWWWWWW###########WWWWWWWWWW##",
        "#W......W###########W........W##",
        "#W......WWWWWWWWWWWWW........W##",
        "#W...........................W##",
        "#W......WWWWWWWWWWWWW....W...W##",
        "#W......W###########W........W##",
        "#WWWW.WWW###########WWWWWW.WWW##",
        "####W.W####################W.W##",
        "####W.W####################W.W##",
        "####W.W####################W.W##",
        "##WWW.WWWWWW#########WWWWWWW.W##",
        "##W........W#########W.......W##",
        "##W........W#########W.......W##",
        "##W...W....WWWWWWWWWWW.......W##",
        "##W.................W........W##",
        "##W........WWWWWWWWWW....W...W##",
        "##W........W#########W.......W##",
        "##WWWWWWWWWW#########WWWWWWWWW##",
        "################################",
    ];

    private static (byte[] Px, int W, int H) Art(string[] art)
    {
        int w = art[0].Length, h = art.Length;
        var px = new byte[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                px[y * w + x] = art[y][x] switch { '#' => 0, 'W' => 1, _ => 2 };
        return (px, w, h);
    }

    private static readonly RoomSliceOptions Quick = new()
    {
        Rollouts = 16, GenWidth = 24, GenHeight = 16, MaxSide = 16,
    };

    private static string Describe(RoomSliceResult r)
        => string.Join(" ", r.Rooms.Select(k => $"{k.Rect.X},{k.Rect.Y},{k.Rect.W}x{k.Rect.H}:{k.Pass.Passes}"));

    public static IEnumerable<(string Name, Action Body)> All() =>
    [
        ("slice_rooms_clean_disjoint_confirmed", () =>
        {
            var (px, w, h) = Art(Dungeon);
            var res = RoomSlicer.Slice(px, w, h, 3, 0, Quick);
            Check(res.Rooms.Length >= 2, $"expected at least 2 rooms, got {res.Rooms.Length}");
            var ws = new DeadPatternWorkspace();
            for (int i = 0; i < res.Rooms.Length; i++)
            {
                var room = res.Rooms[i];
                var r = room.Rect;
                Check(r.W >= res.MinSide && r.H >= res.MinSide && r.W <= res.MaxSide && r.H <= res.MaxSide, $"room {r} outside sides {res.MinSide}..{res.MaxSide}");
                Check(room.Pixels.AsSpan().SequenceEqual(RoomSlicer.Crop(px, w, r)), $"room {r} pixels are not its crop");
                var s = StaticDeadPatterns.Summarize(px, w, h, r.X, r.Y, r.W, r.H, Quick.Symmetry, false, ws);
                Check(s.Clean, $"room {r} has dead patterns: {s}");
                Check(room.Pass.Low >= Quick.MinPassLow, $"room {r} kept at {PassStats.Format(room.Pass)}");
                for (int j = 0; j < i; j++)
                    Check(!r.Overlaps(res.Rooms[j].Rect), $"rooms {r} and {res.Rooms[j].Rect} overlap");
            }
            int covered = res.Rooms.Sum(k => k.Rect.Area);
            Check(res.Uncovered == w * h - covered, "uncovered count is off");
        }),
        ("slice_same_answer_any_thread_count", () =>
        {
            var (px, w, h) = Art(Dungeon);
            var one = RoomSlicer.Slice(px, w, h, 3, 0, Quick with { MaxThreads = 1 });
            var all = RoomSlicer.Slice(px, w, h, 3, 0, Quick);
            Check(Describe(one) == Describe(all), $"1 thread: {Describe(one)} | all: {Describe(all)}");
        }),
        ("slice_rooms_avoid_cutting_content", () =>
        {
            // A room that ends on rock beats the same room cut through its floor.
            var (px, w, h) = Art(Dungeon);
            int whole = RoomSlicer.Cuts(px, w, h, 0, new RoomRect(1, 0, 9, 9));
            int cut = RoomSlicer.Cuts(px, w, h, 0, new RoomRect(1, 0, 6, 9));
            Check(cut > whole, $"cut room {cut} vs whole room {whole}");
            Check(RoomSlicer.Cuts(px, w, h, 0, new RoomRect(0, 0, w, h)) == 0, "the whole image cuts nothing");
        }),
        ("slice_streams_every_decision", () =>
        {
            var (px, w, h) = Art(Dungeon);
            int scanned = 0, kept = 0, skipped = 0, checking = 0;
            var res = RoomSlicer.Slice(px, w, h, 3, 0, Quick, ev =>
            {
                switch (ev)
                {
                    case RoomSliceEvent.Scanned: scanned++; break;
                    case RoomSliceEvent.Checking: checking++; break;
                    case RoomSliceEvent.Kept: kept++; break;
                    case RoomSliceEvent.Skipped: skipped++; break;
                }
            });
            Check(scanned == 1 && kept == res.Rooms.Length && skipped == res.Rejected.Length && checking == kept + skipped, $"events {scanned}/{checking}/{kept}/{skipped}");
        }),
        ("slice_reserved_and_hand_picked", () =>
        {
            var (px, w, h) = Art(Dungeon);
            var mine = new RoomRect(0, 0, 10, 9);
            var res = RoomSlicer.Slice(px, w, h, 3, 0, Quick with { Reserved = [mine] });
            Check(res.Rooms.All(r => !r.Rect.Overlaps(mine)), "a sliced room overlaps the hand-picked one");
            // Checking a room the slicer kept agrees with the slicer.
            var auto = RoomSlicer.Slice(px, w, h, 3, 0, Quick).Rooms[0];
            var good = RoomSlicer.Check(px, w, h, 3, 0, auto.Rect, Quick);
            Check(good.Passes && good.DeadCells.Length == 0 && good.Room.Pass == auto.Pass, $"kept room {auto.Rect} fails a hand check");
            // A box cut through a corridor has dead patterns: kept by hand, but not passing, with its dead cells.
            var bad = RoomSlicer.Check(px, w, h, 3, 0, mine, Quick);
            Check(!bad.Passes && bad.DeadCells.Length > 0, $"cut box {mine} should not pass");
            Check(bad.DeadCells.All(i => mine.X <= i % w && i % w < mine.X + mine.W && mine.Y <= i / w && i / w < mine.Y + mine.H), "dead cells outside the box");
        }),
        ("slice_nothing_to_find", () =>
        {
            // One color: no candidate has two colors, so no rooms and no rolls.
            var px = new byte[20 * 20];
            var res = RoomSlicer.Slice(px, 20, 20, 2, 0, Quick);
            Check(res.Rooms.Length == 0 && res.Rejected.Length == 0 && res.Clean == 0, $"got {res.Rooms.Length} rooms");
            Check(res.Uncovered == 400, "everything is uncovered");
        }),
        ("slice_steps_large_inputs", () =>
        {
            var (px, w, h) = Art(Dungeon);
            var res = RoomSlicer.Slice(px, w, h, 3, 0, Quick with { MaxCandidates = 2000, MaxRooms = 1 });
            Check(res.Step > 1 && res.Candidates <= 2000, $"step {res.Step}, {res.Candidates} candidates");
        }),
        ("slice_cancels", () =>
        {
            var (px, w, h) = Art(Dungeon);
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            bool threw = false;
            try { RoomSlicer.Slice(px, w, h, 3, 0, Quick, cancellationToken: cts.Token); }
            catch (OperationCanceledException) { threw = true; }
            Check(threw, "a cancelled slice should throw");
        }),
    ];
}
