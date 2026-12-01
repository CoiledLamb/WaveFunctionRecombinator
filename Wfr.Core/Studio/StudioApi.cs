using System.Diagnostics;
using System.Text.Json;
using WfrQud.Core;
using WfrQud.Export;
using WfrQud.Profiles;

namespace WfrQud.Studio;

/// <summary>
/// What the studio page asks the engine for, without the transport: a request dto goes in, gets
/// validated, runs, and comes back as the json-ready payload the page reads (streamed endpoints hand
/// each line to a <c>send</c> callback instead). The local http server (<c>StudioServer</c>) is a thin
/// wrapper around this, and a WebAssembly worker for the hosted web build can be another.
/// Throws <see cref="InvalidDataException"/> for a bad request and <see cref="OperationCanceledException"/>
/// when stopped; the wrapper decides how those reach the page.
/// </summary>
public static class StudioApi
{
    public static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    public sealed class CompileRequestDto
    {
        public string Name { get; set; } = "sample";
        public int Width { get; set; }
        public int Height { get; set; }
        public int[] Pixels { get; set; } = [];
        public int[][] Palette { get; set; } = [];
        public int BgColor { get; set; } = 0;
        public bool[]? LockMask { get; set; }
        /// <summary>Hand-edited copies of the input (same size and colors) that crossover may splice from (issue #4).</summary>
        public int[][]? ExtraParents { get; set; }
        public string Profile { get; set; } = "repair";
        public int Symmetry { get; set; } = 8;
        public bool PeriodicInput { get; set; } = true;
        public bool PeriodicOutput { get; set; } = false;
        public int GroundColor { get; set; } = -1;
        public int SkyColor { get; set; } = -1;
        /// <summary>Overlapping pattern size N (2, 3 or 4).</summary>
        public int PatternSize { get; set; } = 3;
        public bool ClosedBorder { get; set; }
        /// <summary>Wall-rim floor / wall color (-1 = found from the picture).</summary>
        public int FloorColor { get; set; } = -1;
        public int WallColor { get; set; } = -1;
        public bool AutoCrop { get; set; } = false;
        public int Iterations { get; set; } = 640;
        public int Rollouts { get; set; } = 8;
        public int MinSize { get; set; } = 9;
        public int MaxSize { get; set; } = 45;
        public int MaxDiffs { get; set; } = 0;
        public int GenW { get; set; } = 44;
        public int GenH { get; set; } = 30;
        /// <summary>Fresh rolls a candidate must win again on before it takes a grid slot (0 = off).</summary>
        public int Confirm { get; set; } = 20;
        /// <summary>Fresh rolls per elite in the post-search audit (0 = skip).</summary>
        public int Audit { get; set; } = 100;
        /// <summary>Candidates per streamed batch; 0 = this machine's default. Same seed + same batch = same maps.</summary>
        public int Batch { get; set; } = 0;
    }

    /// <summary>Room-slice fields, read from the same body as <see cref="CompileRequestDto"/> (0 = auto).</summary>
    public sealed class SliceRequestDto
    {
        public int MinSide { get; set; }
        public int MaxSide { get; set; }
        /// <summary>[x, y, w, h] to check just that rectangle as a room (hand-picked), else null to slice.</summary>
        public int[]? Rect { get; set; }
        /// <summary>Rooms already picked by hand, as [x, y, w, h]: slicing works around them.</summary>
        public int[][]? Reserved { get; set; }
    }

    public sealed class RerollRequestDto
    {
        public int Width { get; set; }
        public int Height { get; set; }
        public int[] Pixels { get; set; } = [];
        public int[]? OriginalPixels { get; set; }
        public int ColorCount { get; set; } = 3;
        public int BgColor { get; set; } = 0;
        public string Profile { get; set; } = "repair";
        public int Symmetry { get; set; } = 8;
        public bool PeriodicInput { get; set; } = true;
        public bool PeriodicOutput { get; set; } = false;
        public int GroundColor { get; set; } = -1;
        public int SkyColor { get; set; } = -1;
        /// <summary>Overlapping pattern size N (2, 3 or 4).</summary>
        public int PatternSize { get; set; } = 3;
        public bool ClosedBorder { get; set; }
        public int FloorColor { get; set; } = -1;
        public int WallColor { get; set; } = -1;
        public int GenW { get; set; } = 44;
        public int GenH { get; set; } = 30;
        public int Count { get; set; } = 4;
    }

    public sealed class TraceRequestDto
    {
        public int Width { get; set; }
        public int Height { get; set; }
        public int[] Pixels { get; set; } = [];
        public int[][] Palette { get; set; } = [];
        public int BgColor { get; set; } = 0;
        public int Symmetry { get; set; } = 8;
        public bool PeriodicInput { get; set; } = true;
        public bool PeriodicOutput { get; set; } = false;
        public int GroundColor { get; set; } = -1;
        public int SkyColor { get; set; } = -1;
        /// <summary>Overlapping pattern size N (2, 3 or 4).</summary>
        public int PatternSize { get; set; } = 3;
        public bool ClosedBorder { get; set; }
        public int GenW { get; set; } = 44;
        public int GenH { get; set; } = 30;
    }

    public sealed class MorphStepRequestDto
    {
        public int Width { get; set; }
        public int Height { get; set; }
        public int[] SamplePixels { get; set; } = [];
        public int[]? OriginalSamplePixels { get; set; }
        public int ColorCount { get; set; } = 3;
        public int BgColor { get; set; } = 0;
        public int Symmetry { get; set; } = 8;
        public bool PeriodicInput { get; set; } = true;
        public bool PeriodicOutput { get; set; } = false;
        public int GroundColor { get; set; } = -1;
        public int SkyColor { get; set; } = -1;
        /// <summary>Overlapping pattern size N (2, 3 or 4).</summary>
        public int PatternSize { get; set; } = 3;
        public bool ClosedBorder { get; set; }
        public int MapW { get; set; } = 44;
        public int MapH { get; set; } = 30;
        public int[] CurrentMap { get; set; } = [];
    }

    public sealed class JunctionCheckRequestDto
    {
        public int Width { get; set; }
        public int Height { get; set; }
        public int[] Pixels { get; set; } = [];
        public int ColorCount { get; set; } = 16;
        public int Symmetry { get; set; } = 8;
        public bool PeriodicInput { get; set; } = true;
        public int PatternSize { get; set; } = 3;
    }

    /// <summary>
    /// Static 3x3 junction check for the studio brush overlay. <c>Dead</c> are cell indices whose window
    /// can't continue on some side (non-periodic input only), with <c>Round</c> the pruning round each died
    /// in. <c>Seam</c> are cells whose window only exists because the sample wraps (periodic input only).
    /// </summary>
    public sealed record JunctionCheckResult(int[] Dead, int[] Round, int[] Seam, int Patterns);

    /// <summary>Brush edits land here a few times a second; keep one workspace per pool thread.</summary>
    [ThreadStatic] private static DeadPatternWorkspace? _junctionWs;

    /// <summary>Caps the live check so a stray request can't tie up a thread (256x256 is ~7 ms).</summary>
    private const int MaxJunctionCheckPixels = 256 * 256;

    public static JunctionCheckResult CheckJunctions(int[]? pixels, int width, int height, int colorCount, int symmetry, bool periodicInput, int patternSize = 3)
    {
        if ((long)width * height > MaxJunctionCheckPixels)
            throw new InvalidDataException($"Bitmap size {width}x{height} is too big for the live check.");
        if (symmetry is not (1 or 2 or 4 or 8))
            throw new InvalidDataException($"Symmetry {symmetry} is not 1, 2, 4 or 8.");
        if (!PatternWindow.IsSupported(patternSize))
            throw new InvalidDataException($"Pattern size {patternSize} is not 2, 3 or 4.");
        var px = ToValidatedBitmap(pixels, width, height, colorCount, 0, "pixels");
        var rep = StaticDeadPatterns.Analyze(px, width, height, symmetry, periodicInput, _junctionWs ??= new DeadPatternWorkspace(), patternSize);
        var dead = new List<int>();
        var round = new List<int>();
        var seam = new List<int>();
        for (int i = 0; i < rep.CellPattern.Length; i++)
        {
            int p = rep.CellPattern[i];
            if (p < 0) continue;
            if (rep.DeadRound[p] != 0) { dead.Add(i); round.Add(rep.DeadRound[p]); }
            else if (rep.SeamOnly[p]) seam.Add(i);
        }
        return new JunctionCheckResult([.. dead], [.. round], [.. seam], rep.Summary.PatternCount);
    }

    /// <summary><c>/api/junctions</c>: the live brush overlay.</summary>
    public static object Junctions(JunctionCheckRequestDto req)
    {
        var jr = CheckJunctions(req.Pixels, req.Width, req.Height, req.ColorCount, req.Symmetry, req.PeriodicInput, req.PatternSize);
        return new { dead = jr.Dead, round = jr.Round, seam = jr.Seam, patterns = jr.Patterns };
    }

    /// <summary><c>/api/decode-png</c>: an uploaded png as an indexed sample (up to 16 colors).</summary>
    public static object DecodePng(byte[] png, string name)
    {
        var bmp = PngDecoder.LoadIndexedPng(png, name, autoCropBorder: false, maxColors: 16);
        return new
        {
            name,
            width = bmp.Width,
            height = bmp.Height,
            pixels = bmp.Pixels.Select(b => (int)b).ToArray(),
            palette = PngRenderer.PaletteToJson(bmp.Palette),
            bgColor = (int)bmp.BackgroundColorIndex
        };
    }

    /// <summary><c>/api/collapse-trace</c>: one solve with frames for the collapse animation (random seed).</summary>
    public static object CollapseTrace(TraceRequestDto req)
    {
        var sw = Stopwatch.StartNew();
        var pal = ToValidatedPalette(req.Palette);
        var pixels = ToValidatedBitmap(req.Pixels, req.Width, req.Height, pal.Length, req.BgColor, "pixels");
        var model = OverlappingModelNxN.Compile(
            pixels, req.Width, req.Height, pal.Length, (byte)req.BgColor,
            periodicInput: req.PeriodicInput, symmetry: req.Symmetry, patternSize: req.PatternSize)
            ?? throw new InvalidOperationException("Failed to compile the WFC model.");

        int gw = Math.Clamp(req.GenW, 12, 96);
        int gh = Math.Clamp(req.GenH, 12, 64);
        ulong seed = (ulong)Stopwatch.GetTimestamp() ^ ((ulong)Random.Shared.NextInt64());
        var rng = new FastRng(seed);
        var ws = new OverlappingWorkspace();

        List<byte[]>? frames = null;
        byte[]? finalSym = null;
        bool ok = false;
        for (int attempt = 0; attempt < 6; attempt++)
        {
            if (OverlappingWfcSolver.SolveOpenTrace(model, gw, gh, pal, ref rng, ws, out var sym, out var rf, periodic: req.PeriodicOutput, maxFrames: 42, border: BorderPins.FromSettings(req.GroundColor, req.SkyColor, req.ClosedBorder)))
            {
                ok = true; finalSym = sym; frames = rf; break;
            }
        }
        sw.Stop();
        if (!ok || frames is null || finalSym is null)
            throw new InvalidOperationException("Collapse trace failed: contradiction on all 6 attempts.");

        return new
        {
            w = gw,
            h = gh,
            elapsedMs = Math.Round(sw.Elapsed.TotalMilliseconds, 1),
            frameCount = frames.Count,
            framesB64 = frames.Select(Convert.ToBase64String).ToArray(),
            finalPixels = finalSym.Select(b => (int)b).ToArray()
        };
    }

    /// <summary><c>/api/morph-step</c>: re-solves one random patch of the current map (random seed).</summary>
    public static object MorphStep(MorphStepRequestDto req)
    {
        var sw = Stopwatch.StartNew();
        var samplePx = ToValidatedBitmap(req.SamplePixels, req.Width, req.Height, req.ColorCount, req.BgColor, "samplePixels");
        int mw = Math.Clamp(req.MapW, 12, 96);
        int mh = Math.Clamp(req.MapH, 12, 64);
        var curMap = ToValidatedBitmap(req.CurrentMap, mw, mh, req.ColorCount, req.BgColor, "currentMap");

        var model = OverlappingModelNxN.Compile(
            samplePx, req.Width, req.Height, req.ColorCount, (byte)req.BgColor,
            periodicInput: req.PeriodicInput, symmetry: req.Symmetry, patternSize: req.PatternSize)
            ?? throw new InvalidOperationException("Failed to compile the WFC model.");

        ulong seed = (ulong)Stopwatch.GetTimestamp() ^ ((ulong)Random.Shared.NextInt64());
        var rng = new FastRng(seed);
        var ws = new OverlappingWorkspace();

        int pw = Math.Clamp(mw / 3, 6, 14);
        int ph = Math.Clamp(mh / 3, 6, 12);
        int px = 0, py = 0;
        byte[]? nextMap = null;
        bool ok = false;

        for (int attempt = 0; attempt < 8; attempt++)
        {
            px = 1 + rng.NextInt(Math.Max(1, mw - pw - 2));
            py = 1 + rng.NextInt(Math.Max(1, mh - ph - 2));
            if (OverlappingWfcSolver.ResamplePatch(model, mw, mh, curMap, px, py, pw, ph, ref rng, ws, out var nm, periodic: req.PeriodicOutput, border: BorderPins.FromSettings(req.GroundColor, req.SkyColor, req.ClosedBorder)))
            {
                // Prefer a patch that actually changed at least 2 tiles
                int changed = 0;
                for (int i = 0; i < nm.Length; i++) if (nm[i] != curMap[i]) changed++;
                nextMap = nm;
                ok = true;
                if (changed >= 2) break;
            }
        }
        sw.Stop();

        int[]? novel = null;
        if (ok && nextMap is not null && req.OriginalSamplePixels is { Length: > 0 } op && op.Length == samplePx.Length)
        {
            var origCodes = WfrCompiler.CollectPatternCodes(op.Select(v => (byte)v).ToArray(), req.Width, req.Height, req.Symmetry, req.PeriodicInput, req.PatternSize);
            novel = WfrCompiler.ComputeNovelPatternMask(nextMap, mw, mh, origCodes, req.PeriodicOutput, req.PatternSize).Select(b => b ? 1 : 0).ToArray();
        }

        return new
        {
            ok,
            px,
            py,
            pw,
            ph,
            elapsedMs = Math.Round(sw.Elapsed.TotalMilliseconds, 1),
            pixels = (nextMap ?? curMap).Select(b => (int)b).ToArray(),
            novel
        };
    }

    /// <summary><c>/api/reroll</c>: a few fresh maps from a sample (random seed).</summary>
    public static object Reroll(RerollRequestDto req)
    {
        var sw = Stopwatch.StartNew();
        var pixels = ToValidatedBitmap(req.Pixels, req.Width, req.Height, req.ColorCount, req.BgColor, "pixels");
        int count = Math.Clamp(req.Count, 1, 8);

        var model = OverlappingModelNxN.Compile(
            pixels, req.Width, req.Height, req.ColorCount, (byte)req.BgColor,
            periodicInput: req.PeriodicInput, symmetry: req.Symmetry, patternSize: req.PatternSize)
            ?? throw new InvalidOperationException("Failed to compile the WFC model from bitmap.");

        HashSet<ulong>? origCodes = null;
        if (req.OriginalPixels is { Length: > 0 } op && op.Length == pixels.Length)
        {
            origCodes = WfrCompiler.CollectPatternCodes(
                op.Select(v => (byte)v).ToArray(), req.Width, req.Height, req.Symmetry, req.PeriodicInput, req.PatternSize);
        }

        ulong baseSeed = (ulong)Stopwatch.GetTimestamp() ^ ((ulong)Random.Shared.NextInt64());
        var rng = new FastRng(baseSeed);
        var ws = new OverlappingWorkspace();
        var samples = new List<object>(count);
        int passed = 0;

        for (int i = 0; i < count; i++)
        {
            int gw = Math.Clamp(req.GenW, 12, 96);
            int gh = Math.Clamp(req.GenH, 12, 64);
            if (OverlappingWfcSolver.SolveOpen(model, gw, gh, ref rng, ws, out byte[] sym, periodic: req.PeriodicOutput, copyOutput: true, border: BorderPins.FromSettings(req.GroundColor, req.SkyColor, req.ClosedBorder)))
            {
                passed++;
                int[]? novel = origCodes is not null
                    ? WfrCompiler.ComputeNovelPatternMask(sym, gw, gh, origCodes, req.PeriodicOutput, req.PatternSize).Select(b => b ? 1 : 0).ToArray()
                    : null;
                samples.Add(new { ok = true, kind = "indexed", label = $"Roll #{i + 1}", w = gw, h = gh, pixels = sym.Select(b => (int)b).ToArray(), novel });
            }
            else
            {
                samples.Add(new { ok = false, kind = "fail", label = $"Roll #{i + 1} · Contradiction" });
            }
        }

        sw.Stop();
        return new
        {
            passed,
            total = count,
            elapsedMs = Math.Round(sw.Elapsed.TotalMilliseconds, 1),
            samples
        };
    }

    /// <summary><c>/api/compile</c>: the whole search plus audit, as one payload.</summary>
    public static object Compile(CompileRequestDto req, CancellationToken cancellationToken)
        => BuildCompilePayload(RunCompile(req, auditRollouts: Math.Clamp(req.Audit, 0, 400), cancellationToken, onProgress: null));

    /// <summary>
    /// <c>/api/compile-stream</c>: "progress" lines while the search runs, "done" with the payload, then one
    /// "audit" line per elite and "audit-done". A stop sends "cancelled", a failure "error"; it never throws.
    /// </summary>
    public static void CompileStream(CompileRequestDto req, Action<object> send, CancellationToken cancellationToken)
    {
        try
        {
            HashSet<ulong>? origCodesCache = null;
            var res = RunCompile(req, auditRollouts: 0, cancellationToken, onProgress: snap =>
            {
                origCodesCache ??= WfrCompiler.CollectPatternCodes(snap.OriginalBitmap, snap.Bw, snap.Bh, req.Symmetry, req.PeriodicInput, req.PatternSize);

                object? MakeLiveSample(byte[]? px, bool withNovel)
                {
                    if (px is null) return null;
                    int[]? novel = withNovel
                        ? WfrCompiler.ComputeNovelPatternMask(px, snap.SampleW, snap.SampleH, origCodesCache, req.PeriodicOutput, req.PatternSize).Select(b => b ? 1 : 0).ToArray()
                        : null;
                    return new { kind = "indexed", w = snap.SampleW, h = snap.SampleH, pixels = px.Select(b => (int)b).ToArray(), novel };
                }

                send(new
                {
                    type = "progress",
                    evaluated = snap.Evaluated,
                    total = snap.TotalIterations,
                    filled = snap.Filled,
                    binsX = snap.BinsX,
                    binsY = snap.BinsY,
                    cps = snap.CollapsesPerSec,
                    elapsedSec = snap.ElapsedSec,
                    bestFit = snap.BestFitness,
                    bestDiffs = snap.BestDiffs,
                    bestPatterns = snap.BestPatterns,
                    bestBx = snap.BestBx,
                    bestBy = snap.BestBy,
                    bw = snap.Bw,
                    bh = snap.Bh,
                    phase = snap.Phase,
                    original = snap.OriginalBitmap.Select(b => (int)b).ToArray(),
                    bestBitmap = snap.BestBitmap?.Select(b => (int)b).ToArray(),
                    liveBefore = MakeLiveSample(snap.OrigSamplePixels, withNovel: false),
                    liveSample = MakeLiveSample(snap.BestSamplePixels, withNovel: true),
                    cells = snap.Cells.Select(c => new { bx = c.Bx, by = c.By, fitness = c.Fitness }).ToArray()
                });
            });
            send(new { type = "done", result = BuildCompilePayload(res) });

            // Search-time numbers are on screen; now replace them with audited ones, best first.
            int auditN = Math.Clamp(req.Audit, 0, 400);
            if (auditN > 0)
            {
                var audited = WfrCompiler.Audit(res, auditN, el =>
                {
                    if (el is null) return;
                    send(new { type = "audit", bx = el.BinX, by = el.BinY, fitness = Math.Round(el.Eval.Fitness, 2), metrics = el.Eval.Metrics, pass = PassObj(el.Eval) });
                }, cancellationToken: cancellationToken);
                send(new { type = "audit", original = true, metrics = audited.OriginalEval.Metrics, pass = PassObj(audited.OriginalEval) });
                send(new { type = "audit-done" });
            }
        }
        catch (OperationCanceledException)
        {
            send(new { type = "cancelled" });
        }
        catch (Exception ex)
        {
            send(new { type = "error", error = ex.Message });
        }
    }

    /// <summary><c>/api/export</c>: the engine export bundle (model json, gumin xml, sample png).</summary>
    public static EngineExport.Bundle Export(CompileRequestDto req)
    {
        var palette = ToValidatedPalette(req.Palette);
        var pixels = ToValidatedBitmap(req.Pixels, req.Width, req.Height, palette.Length, req.BgColor, "pixels");
        return EngineExport.Build(new EngineExport.Request(
            req.Name, pixels, req.Width, req.Height, palette, (byte)req.BgColor,
            req.PatternSize, req.Symmetry, req.PeriodicInput, req.PeriodicOutput,
            req.GenW, req.GenH,
            req.GroundColor, req.SkyColor, req.ClosedBorder));
    }

    /// <summary>
    /// <c>/api/slice</c>, checked up front so a bad request fails before it takes the slice slot.
    /// <see cref="RoomSliceJob.Run"/> then streams one "scan" line, a "check" and a "room" or "skip" line per
    /// shortlisted rectangle, and "done" (or "cancelled" / "error"; it never throws).
    /// </summary>
    public static RoomSliceJob PrepareSlice(CompileRequestDto req, SliceRequestDto sliceReq)
    {
        var palette = ToValidatedPalette(req.Palette);
        var pixels = ToValidatedBitmap(req.Pixels, req.Width, req.Height, palette.Length, req.BgColor, "pixels");
        var profile = ResolveRequestProfile(req);
        var opt = new RoomSliceOptions
        {
            Symmetry = profile.Symmetry,
            PatternSize = profile.PatternSize,
            MinSide = Math.Clamp(sliceReq.MinSide, 0, 256),
            MaxSide = Math.Clamp(sliceReq.MaxSide, 0, 256),
            GenWidth = profile.GenWidth,
            GenHeight = profile.GenHeight,
            PeriodicOutput = profile.PeriodicOutput,
            Border = profile.Border,
            Reserved = (sliceReq.Reserved ?? []).Take(256).Select(a => ToRoomRect(a, req.Width, req.Height)).ToArray(),
        };
        RoomRect? pick = sliceReq.Rect is { } pr ? ToRoomRect(pr, req.Width, req.Height) : null;
        return new RoomSliceJob(req, pixels, palette.Length, opt, pick);
    }

    public sealed class RoomSliceJob
    {
        private readonly CompileRequestDto req;
        private readonly byte[] pixels;
        private readonly int colorCount;
        private readonly RoomSliceOptions opt;
        private readonly RoomRect? pick;

        internal RoomSliceJob(CompileRequestDto req, byte[] pixels, int colorCount, RoomSliceOptions opt, RoomRect? pick)
        {
            this.req = req;
            this.pixels = pixels;
            this.colorCount = colorCount;
            this.opt = opt;
            this.pick = pick;
        }

        public void Run(Action<object> send, CancellationToken cancellationToken)
        {
            try
            {
            if (pick is { } one)
            {
                var chk = RoomSlicer.Check(pixels, req.Width, req.Height, colorCount, (byte)req.BgColor, one, opt, cancellationToken);
                var rr = chk.Room;
                send(new { type = chk.Passes ? "room" : "skip", x = rr.Rect.X, y = rr.Rect.Y, w = rr.Rect.W, h = rr.Rect.H, patterns = rr.Patterns, pass = PassObj(rr.Pass, audited: true), dead = chk.DeadCells });
                send(new { type = "done", rooms = 1 });
                return;
            }
            var res = RoomSlicer.Slice(pixels, req.Width, req.Height, colorCount, (byte)req.BgColor, opt, ev =>
            {
                switch (ev)
                {
                    case RoomSliceEvent.Scanned s:
                        send(new { type = "scan", candidates = s.Candidates, clean = s.Clean, step = s.Step });
                        break;
                    case RoomSliceEvent.Checking c:
                        send(new { type = "check", x = c.Rect.X, y = c.Rect.Y, w = c.Rect.W, h = c.Rect.H });
                        break;
                    case RoomSliceEvent.Kept k:
                        send(new { type = "room", x = k.Room.Rect.X, y = k.Room.Rect.Y, w = k.Room.Rect.W, h = k.Room.Rect.H, patterns = k.Room.Patterns, pass = PassObj(k.Room.Pass, audited: true) });
                        break;
                    case RoomSliceEvent.Skipped r:
                        send(new { type = "skip", x = r.Room.Rect.X, y = r.Room.Rect.Y, w = r.Room.Rect.W, h = r.Room.Rect.H, patterns = r.Room.Patterns, pass = PassObj(r.Room.Pass, audited: true) });
                        break;
                }
            }, cancellationToken);
            send(new { type = "done", rooms = res.Rooms.Length, uncovered = res.Uncovered, minSide = res.MinSide, maxSide = res.MaxSide });
            }
            catch (OperationCanceledException)
            {
                send(new { type = "cancelled" });
            }
            catch (Exception ex)
            {
                send(new { type = "error", error = ex.Message });
            }
        }
    }

    /// <summary><c>/api/size-curve</c>, checked up front so a bad request fails before it takes the size slot.</summary>
    public static Func<CancellationToken, object> PrepareSizeCurve(CompileRequestDto req)
    {
        var palette = ToValidatedPalette(req.Palette);
        var pixels = ToValidatedBitmap(req.Pixels, req.Width, req.Height, palette.Length, req.BgColor, "pixels");
        var profile = ResolveRequestProfile(req);
        return cancellationToken =>
        {
            var points = WfrCompiler.SizeCurve(pixels, req.Width, req.Height, palette.Length, (byte)req.BgColor, profile, cancellationToken: cancellationToken);
            return new
            {
                points = points.Select(p => new { w = p.Width, h = p.Height, pass = PassObj(p.Pass, audited: true), clamped = p.Clamped }).ToArray()
            };
        };
    }

    private const int MaxSamplePixels = 1 << 20;

    private static RoomRect ToRoomRect(int[] a, int width, int height)
    {
        if (a is not { Length: 4 } || a[0] < 0 || a[1] < 0 || a[2] < 1 || a[3] < 1 || a[0] + a[2] > width || a[1] + a[3] > height)
            throw new InvalidDataException("Room rectangles are [x, y, w, h] inside the sample.");
        return new RoomRect(a[0], a[1], a[2], a[3]);
    }

    /// <summary>
    /// Checks a request bitmap against its declared size and color count before it reaches the
    /// solver, which indexes by width/height and packs color indices into 4 bits.
    /// </summary>
    private const int MaxExtraParents = 16;

    private static byte[] ToValidatedBitmap(int[]? values, int width, int height, int colorCount, int bgColor, string field)
    {
        if (width < 1 || height < 1 || (long)width * height > MaxSamplePixels)
            throw new InvalidDataException($"Bitmap size {width}x{height} is out of range.");
        if (colorCount < 2 || colorCount > 16)
            throw new InvalidDataException($"Color count {colorCount} is out of range (2..16).");
        if ((uint)bgColor >= (uint)colorCount)
            throw new InvalidDataException($"Background color {bgColor} is not one of the {colorCount} colors.");
        if (values is null || values.Length != width * height)
            throw new InvalidDataException($"'{field}' has {values?.Length ?? 0} entries, expected {width}x{height} = {width * height}.");

        var px = new byte[values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            int v = values[i];
            if ((uint)v >= (uint)colorCount)
                throw new InvalidDataException($"'{field}'[{i}] = {v} is not one of the {colorCount} colors.");
            px[i] = (byte)v;
        }
        return px;
    }

    private static PngRenderer.Rgba[] ToValidatedPalette(int[][]? palette)
    {
        if (palette is null || palette.Length < 2 || palette.Length > 16)
            throw new InvalidDataException($"Palette has {palette?.Length ?? 0} colors, expected 2..16.");

        var result = new PngRenderer.Rgba[palette.Length];
        for (int i = 0; i < palette.Length; i++)
        {
            var c = palette[i];
            if (c is null || c.Length < 3)
                throw new InvalidDataException($"Palette entry {i} must be [r, g, b] or [r, g, b, a].");
            byte alpha = c.Length >= 4 ? (byte)Math.Clamp(c[3], 0, 255) : (byte)255;
            result[i] = new PngRenderer.Rgba((byte)Math.Clamp(c[0], 0, 255), (byte)Math.Clamp(c[1], 0, 255), (byte)Math.Clamp(c[2], 0, 255), alpha);
        }
        return result;
    }

    /// <summary>A pass rate with its 95% range, as sent to the page.</summary>
    private static object PassObj(WfrEval ev) => PassObj(PassStats.Wilson(ev.Passes, ev.Rolls), ev.Audited);

    private static object PassObj(PassRange r, bool audited) => new
    {
        passes = r.Passes,
        rolls = r.Rolls,
        rate = Math.Round(r.Rate, 4),
        low = Math.Round(r.Low, 4),
        high = Math.Round(r.High, 4),
        audited
    };

    internal static ProfileTargetConfig ResolveRequestProfile(CompileRequestDto req)
    {
        // Every size is clamped to the studio's own field ranges, so a hand-made request (or, in the web
        // build, a crafted share link) can't ask for a map big enough to hang the run.
        var profile = ProfileLibrary.Resolve(
            req.Profile, Math.Clamp(req.MinSize, 2, 200), Math.Clamp(req.MaxSize, 4, 400), req.Symmetry,
            Math.Clamp(req.GenW, 12, 96), Math.Clamp(req.GenH, 12, 64),
            periodicInput: req.PeriodicInput,
            periodicOutput: req.PeriodicOutput,
            groundColor: req.GroundColor,
            floorColor: req.FloorColor >= 0 ? req.FloorColor : null,
            wallColor: req.WallColor >= 0 ? req.WallColor : null);
        return profile with
        {
            AutoCropBorder = req.AutoCrop && (req.LockMask is null || !req.LockMask.Any(x => x)),
            SkyColor = req.SkyColor,
            ClosedBorder = req.ClosedBorder,
            PatternSize = req.PatternSize
        };
    }

    private static WfrCompileResult RunCompile(CompileRequestDto req, int auditRollouts, CancellationToken cancellationToken, Action<WfrProgressSnapshot>? onProgress)
    {
        var palette = ToValidatedPalette(req.Palette);
        var pixels = ToValidatedBitmap(req.Pixels, req.Width, req.Height, palette.Length, req.BgColor, "pixels");
        var bmp = new IndexedBitmap(req.Name, req.Width, req.Height, pixels, palette, (byte)req.BgColor);

        var profile = ResolveRequestProfile(req);

        bool[]? lockMask = (req.LockMask is not null && req.LockMask.Length == pixels.Length && req.LockMask.Any(b => b))
            ? req.LockMask
            : null;

        // Copies equal to the input carry no edits, so they are dropped rather than sent as parents.
        List<byte[]>? extraParents = null;
        if (req.ExtraParents is { Length: > 0 })
        {
            if (req.ExtraParents.Length > MaxExtraParents)
                throw new InvalidDataException($"At most {MaxExtraParents} extra parents, got {req.ExtraParents.Length}.");
            for (int i = 0; i < req.ExtraParents.Length; i++)
            {
                var p = ToValidatedBitmap(req.ExtraParents[i], req.Width, req.Height, palette.Length, req.BgColor, $"extraParents[{i}]");
                if (!p.AsSpan().SequenceEqual(pixels)) (extraParents ??= []).Add(p);
            }
        }

        int? maxDiffs = req.MaxDiffs > 0 ? Math.Min(req.MaxDiffs, pixels.Length) : null;
        var res = WfrCompiler.Run(
            bmp, profile,
            iterations: Math.Clamp(req.Iterations, 64, 5000),
            rolloutsPerCandidate: Math.Clamp(req.Rollouts, 4, 24),
            maxDiffs: maxDiffs,
            lockMask: lockMask,
            quiet: true,
            onProgress: onProgress,
            confirmRollouts: Math.Clamp(req.Confirm, 0, 60),
            auditRollouts: auditRollouts,
            cancellationToken: cancellationToken,
            extraParents: extraParents,
            streamBatch: Math.Clamp(req.Batch, 0, WfrCompiler.MaxStreamBatch));
        return res;
    }

    private static object BuildCompilePayload(WfrCompileResult res)
    {
        var profile = res.Profile;
        var origCodes = WfrCompiler.CollectPatternCodes(
            res.Original.Pixels, res.Original.Width, res.Original.Height,
            profile.Symmetry, profile.PeriodicInput, profile.PatternSize);

        var roles = res.Context?.Roles ?? ColorRoles.Resolve(profile, res.Original.Pixels, res.Original.Width, res.Original.Height, res.Original.Palette.Length, res.Original.BackgroundColorIndex);

        object? beforeSample = null;
        if (res.OriginalEval.SamplePixels.Length > 0)
        {
            beforeSample = new
            {
                kind = "indexed",
                w = res.OriginalEval.SampleWidth,
                h = res.OriginalEval.SampleHeight,
                pixels = res.OriginalEval.SamplePixels[0].Select(b => (int)b).ToArray()
            };
        }

        var cells = new List<object>();
        for (int by = 0; by < profile.BinsY; by++)
        {
            for (int bx = 0; bx < profile.BinsX; bx++)
            {
                var el = res.Archive[bx, by];
                if (el is null) continue;
                var ev = el.Eval;

                var samples = new List<object>();
                for (int s = 0; s < ev.SamplePixels.Length; s++)
                {
                    var novel = WfrCompiler.ComputeNovelPatternMask(ev.SamplePixels[s], ev.SampleWidth, ev.SampleHeight, origCodes, profile.PeriodicOutput, profile.PatternSize);
                    samples.Add(new
                    {
                        kind = "indexed",
                        label = s < ev.SampleLabels.Length ? ev.SampleLabels[s] : $"Sample #{s + 1}",
                        w = ev.SampleWidth,
                        h = ev.SampleHeight,
                        pixels = ev.SamplePixels[s].Select(b => (int)b).ToArray(),
                        novel = novel.Select(b => b ? 1 : 0).ToArray()
                    });
                }

                cells.Add(new
                {
                    bx,
                    by,
                    fitness = Math.Round(ev.Fitness, 2),
                    axisX = Math.Round(ev.AxisX, 3),
                    axisY = Math.Round(ev.AxisY, 3),
                    patterns = ev.PatternCount,
                    diffs = ev.PixelDiffs,
                    metrics = ev.Metrics,
                    pass = PassObj(ev),
                    bitmap = el.Pixels.Select(b => (int)b).ToArray(),
                    samples
                });
            }
        }

        return new
        {
            name = res.Original.Name,
            profile = profile.Name,
            bw = res.Original.Width,
            bh = res.Original.Height,
            bgColor = (int)res.Original.BackgroundColorIndex,
            floorColor = roles.Floor,
            wallColor = roles.Wall,
            palette = PngRenderer.PaletteToJson(res.Original.Palette),
            original = res.Original.Pixels.Select(b => (int)b).ToArray(),
            lockMask = res.LockMask?.Select(b => b ? 1 : 0).ToArray(),
            origPatterns = res.OriginalEval.PatternCount,
            origSuccessPct = Math.Round(res.OriginalEval.SuccessRate * 100.0, 1),
            origMetrics = res.OriginalEval.Metrics,
            origPass = PassObj(res.OriginalEval),
            weights = profile.Weights,
            beforeSample,
            binsX = profile.BinsX,
            binsY = profile.BinsY,
            axisXLabel = profile.AxisXLabel,
            axisYLabel = profile.AxisYLabel,
            minX = profile.MinX,
            maxX = profile.MaxX,
            minY = profile.MinY,
            maxY = profile.MaxY,
            filled = res.FilledCells,
            totalEvaluated = res.TotalEvaluated,
            elapsedSec = Math.Round(res.Elapsed.TotalSeconds, 2),
            cells
        };
    }
}
