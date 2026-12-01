using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WfrQud.Core;
using WfrQud.Profiles;

namespace WfrQud.Export;

/// <summary>
/// Zero-dependency local drag-and-drop Web GUI (`wfr ui`) powered by System.Net.HttpListener.
/// Features interactive click/drag pixel lock-mask painting, all WFC toggles (periodic input/output,
/// side-view ground color, symmetry 1|2|4|8), live 32-thread AC-4 compilation, Before/After comparison
/// with causal red novel-pattern outlines, and one-click 1:1 exact-palette PNG download.
/// </summary>
public static class WfrWebServer
{
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    /// <summary>
    /// Per-process secret baked into the page and sent back as <c>X-Wfr-Token</c> on every POST.
    /// Another origin can't read the page, so it can't learn the token or forge a request.
    /// </summary>
    private static readonly string SessionToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

    /// <summary>One compile at a time: a new one (or stop) cancels the one before it.</summary>
    private static readonly JobSlot CompileJobs = new();

    /// <summary>One size check at a time, kept apart so it never stops a compile's audit.</summary>
    private static readonly JobSlot SizeJobs = new();

    /// <summary>One room slice at a time; a new slice (or <c>/api/slice-stop</c>) cancels the one before it.</summary>
    private static readonly JobSlot SliceJobs = new();

    /// <summary>
    /// A single-flight job slot. <see cref="Begin"/> cancels whatever holds the slot, waits for it to
    /// let go, then takes it, so two heavy jobs never share the cores.
    /// </summary>
    internal sealed class JobSlot
    {
        private readonly object _gate = new();
        private readonly SemaphoreSlim _running = new(1, 1);
        private CancellationTokenSource? _current;

        /// <summary>Throws <see cref="OperationCanceledException"/> if a newer job or a stop cancels this one while it waits.</summary>
        public Lease Begin()
        {
            var cts = new CancellationTokenSource();
            lock (_gate)
            {
                _current?.Cancel();
                _current = cts;
            }
            try
            {
                _running.Wait(cts.Token);
            }
            catch
            {
                Forget(cts);
                cts.Dispose();
                throw;
            }
            return new Lease(this, cts);
        }

        /// <summary>Cancels the job holding (or waiting for) the slot. False when there is none.</summary>
        public bool Stop()
        {
            lock (_gate)
            {
                if (_current is null) return false;
                _current.Cancel();
                return true;
            }
        }

        private void Forget(CancellationTokenSource cts)
        {
            lock (_gate)
                if (ReferenceEquals(_current, cts)) _current = null;
        }

        internal sealed class Lease(JobSlot slot, CancellationTokenSource cts) : IDisposable
        {
            private int _disposed;
            public CancellationToken Token => cts.Token;

            public void Cancel()
            {
                lock (slot._gate)
                    if (_disposed == 0) cts.Cancel();
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
                slot.Forget(cts);
                slot._running.Release();
                lock (slot._gate) cts.Dispose();
            }
        }
    }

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

    internal static JunctionCheckResult CheckJunctions(int[]? pixels, int width, int height, int colorCount, int symmetry, bool periodicInput, int patternSize = 3)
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

    public static void Run(int port = 5050, string? inputsDir = null, string? presetsDir = null, string? assetsDir = null, bool openBrowser = false)
    {
        HttpListener? listener = null;
        string url = $"http://localhost:{port}/";
        for (int p = port; p < port + 10; p++)
        {
            var tryUrl = $"http://localhost:{p}/";
            var l = new HttpListener();
            l.Prefixes.Add(tryUrl);
            try
            {
                l.Start();
                listener = l;
                url = tryUrl;
                break;
            }
            catch (HttpListenerException)
            {
                l.Close();
            }
        }
        if (listener is null)
            throw new InvalidOperationException($"Could not bind to localhost ports {port}..{port + 9}. Try --port <num>.");

        using (listener)
        {
            Console.WriteLine($"============================================================");
            Console.WriteLine($"  WFR Studio running at:  {url}");
            Console.WriteLine($"  CPU Threads: {Environment.ProcessorCount} | Press Ctrl+C to stop");
            Console.WriteLine($"============================================================");

            if (openBrowser)
            {
                try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
                catch { }
            }

            while (true)
            {
                HttpListenerContext ctx;
                try { ctx = listener.GetContext(); }
                catch { break; }

                Task.Run(() => HandleRequest(ctx, inputsDir, presetsDir, assetsDir));
            }
        }
    }

    private static void HandleRequest(HttpListenerContext ctx, string? inputsDir, string? presetsDir, string? assetsDir)
    {
        try
        {
            string path = ctx.Request.Url?.AbsolutePath ?? "/";
            string method = ctx.Request.HttpMethod.ToUpperInvariant();

            // DNS rebinding: a page on evil.example can re-point its own name at 127.0.0.1 and then
            // talk to us as "same origin". Its requests still carry its own Host, so only answer ours.
            if (!IsLocalHost(ctx.Request.Headers["Host"], ctx.Request.LocalEndPoint?.Port ?? 0))
            {
                WriteJson(ctx.Response, 403, new { error = "Host not allowed." });
                return;
            }

            // Browsers attach Origin to every cross-site POST. Without this check any web page the
            // user has open could drive the solver blind.
            if (method != "GET" && !IsLocalOrigin(ctx.Request.Headers["Origin"]))
            {
                WriteJson(ctx.Response, 403, new { error = "Cross-origin requests are not allowed." });
                return;
            }

            if (method == "POST" && path.StartsWith("/api/", StringComparison.Ordinal) && !HasSessionToken(ctx.Request.Headers["X-Wfr-Token"]))
            {
                WriteJson(ctx.Response, 403, new { error = "Studio token missing or stale. Reload the page." });
                return;
            }

            if (method == "GET" && path == "/")
            {
                int defIters = Environment.ProcessorCount >= 16 ? 640 : (Environment.ProcessorCount >= 8 ? 384 : 256);
                string page = UiHtml
                    .Replace("__DEFAULT_ITERS__", defIters.ToString())
                    .Replace("__THREADS__", Environment.ProcessorCount.ToString())
                    .Replace("__WFR_TOKEN__", JsonSerializer.Serialize(SessionToken));
                WriteBytes(ctx.Response, 200, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(page));
                return;
            }

            if (method == "GET" && (path.StartsWith("/assets/", StringComparison.OrdinalIgnoreCase) || path == "/favicon.ico"))
            {
                (string fileName, string contentType) = path.ToLowerInvariant() switch
                {
                    "/assets/logo.png" => ("wfr_studio_logo.png", "image/png"),
                    "/assets/icon.png" => ("wfr_icon.png", "image/png"),
                    "/assets/badge.png" => ("wfr_badge.png", "image/png"),
                    "/assets/favicon.png" => ("wfr_favicon.png", "image/png"),
                    "/assets/medallion.png" => ("wfr_medallion.png", "image/png"),
                    "/assets/fonts/scp-400.ttf" => (Path.Combine("fonts", "SourceCodePro-Regular.ttf"), "font/ttf"),
                    "/assets/fonts/scp-600.ttf" => (Path.Combine("fonts", "SourceCodePro-Semibold.ttf"), "font/ttf"),
                    "/assets/fonts/scp-700.ttf" => (Path.Combine("fonts", "SourceCodePro-Bold.ttf"), "font/ttf"),
                    "/favicon.ico" => ("wfr_studio.ico", "image/x-icon"),
                    _ => ("", "")
                };
                string? assetPath = (assetsDir is not null && fileName.Length > 0) ? Path.Combine(assetsDir, fileName) : null;
                if (assetPath is not null && File.Exists(assetPath))
                {
                    WriteBytes(ctx.Response, 200, contentType, File.ReadAllBytes(assetPath));
                    return;
                }
                WriteBytes(ctx.Response, 404, "text/plain", "Asset not found"u8.ToArray());
                return;
            }

            if (method == "GET" && path == "/api/examples")
            {
                var list = BuildBuiltInExamples(inputsDir);
                WriteJson(ctx.Response, 200, list);
                return;
            }

            if (method == "GET" && path == "/api/snippets")
            {
                var list = BuildSnippetPresets(presetsDir);
                WriteJson(ctx.Response, 200, list);
                return;
            }

            if (method == "POST" && path == "/api/decode-png")
            {
                using var ms = new MemoryStream();
                ctx.Request.InputStream.CopyTo(ms);
                string name = Path.GetFileNameWithoutExtension(ctx.Request.QueryString["name"] ?? "uploaded");
                var bmp = PngDecoder.LoadIndexedPng(ms.ToArray(), name, autoCropBorder: false, maxColors: 16);
                WriteJson(ctx.Response, 200, new
                {
                    name,
                    width = bmp.Width,
                    height = bmp.Height,
                    pixels = bmp.Pixels.Select(b => (int)b).ToArray(),
                    palette = PngRenderer.PaletteToJson(bmp.Palette),
                    bgColor = (int)bmp.BackgroundColorIndex
                });
                return;
            }

            if (method == "POST" && path == "/api/junctions")
            {
                using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                var req = JsonSerializer.Deserialize<JunctionCheckRequestDto>(reader.ReadToEnd(), JsonOpts)
                    ?? throw new InvalidDataException("Invalid junction check request.");
                var jr = CheckJunctions(req.Pixels, req.Width, req.Height, req.ColorCount, req.Symmetry, req.PeriodicInput, req.PatternSize);
                WriteJson(ctx.Response, 200, new { dead = jr.Dead, round = jr.Round, seam = jr.Seam, patterns = jr.Patterns });
                return;
            }

            if (method == "POST" && path == "/api/collapse-trace")
            {
                using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                var req = JsonSerializer.Deserialize<TraceRequestDto>(reader.ReadToEnd(), JsonOpts)
                    ?? throw new InvalidDataException("Invalid collapse-trace request.");

                var sw = Stopwatch.StartNew();
                var pal = ToValidatedPalette(req.Palette);
                var pixels = ToValidatedBitmap(req.Pixels, req.Width, req.Height, pal.Length, req.BgColor, "pixels");
                var model = OverlappingModel3x3.Compile(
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

                WriteJson(ctx.Response, 200, new
                {
                    w = gw,
                    h = gh,
                    elapsedMs = Math.Round(sw.Elapsed.TotalMilliseconds, 1),
                    frameCount = frames.Count,
                    framesB64 = frames.Select(Convert.ToBase64String).ToArray(),
                    finalPixels = finalSym.Select(b => (int)b).ToArray()
                });
                return;
            }

            if (method == "POST" && path == "/api/morph-step")
            {
                using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                var req = JsonSerializer.Deserialize<MorphStepRequestDto>(reader.ReadToEnd(), JsonOpts)
                    ?? throw new InvalidDataException("Invalid morph-step request.");

                var sw = Stopwatch.StartNew();
                var samplePx = ToValidatedBitmap(req.SamplePixels, req.Width, req.Height, req.ColorCount, req.BgColor, "samplePixels");
                int mw = Math.Clamp(req.MapW, 12, 96);
                int mh = Math.Clamp(req.MapH, 12, 64);
                var curMap = ToValidatedBitmap(req.CurrentMap, mw, mh, req.ColorCount, req.BgColor, "currentMap");

                var model = OverlappingModel3x3.Compile(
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

                WriteJson(ctx.Response, 200, new
                {
                    ok,
                    px,
                    py,
                    pw,
                    ph,
                    elapsedMs = Math.Round(sw.Elapsed.TotalMilliseconds, 1),
                    pixels = (nextMap ?? curMap).Select(b => (int)b).ToArray(),
                    novel
                });
                return;
            }

            if (method == "POST" && path == "/api/reroll")
            {
                using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                string body = reader.ReadToEnd();
                var req = JsonSerializer.Deserialize<RerollRequestDto>(body, JsonOpts)
                    ?? throw new InvalidDataException("Invalid reroll request JSON.");

                var sw = Stopwatch.StartNew();
                var pixels = ToValidatedBitmap(req.Pixels, req.Width, req.Height, req.ColorCount, req.BgColor, "pixels");
                int count = Math.Clamp(req.Count, 1, 8);

                var model = OverlappingModel3x3.Compile(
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
                WriteJson(ctx.Response, 200, new
                {
                    passed,
                    total = count,
                    elapsedMs = Math.Round(sw.Elapsed.TotalMilliseconds, 1),
                    samples
                });
                return;
            }

            if (method == "POST" && path == "/api/stop")
            {
                WriteJson(ctx.Response, 200, new { stopped = CompileJobs.Stop() });
                return;
            }

            if (method == "POST" && (path == "/api/compile" || path == "/api/compile-stream"))
            {
                using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                string body = reader.ReadToEnd();
                var req = JsonSerializer.Deserialize<CompileRequestDto>(body, JsonOpts)
                    ?? throw new InvalidDataException("Invalid compile request JSON.");

                // Starting a compile stops the previous one and waits for its cores to come back.
                using var job = CompileJobs.Begin();

                if (path == "/api/compile-stream")
                {
                    ctx.Response.StatusCode = 200;
                    ctx.Response.ContentType = "application/x-ndjson; charset=utf-8";
                    ctx.Response.SendChunked = true;
                    ctx.Response.Headers["Cache-Control"] = "no-cache";
                    ctx.Response.Headers["X-Accel-Buffering"] = "no";

                    // HttpListener has no disconnect event, so a failed write is how we learn the tab
                    // went away. Cancel the job then; nobody is left to read the rest.
                    bool clientGone = false;
                    void SendLine(object payload)
                    {
                        if (clientGone) return;
                        try
                        {
                            byte[] line = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload) + "\n");
                            ctx.Response.OutputStream.Write(line, 0, line.Length);
                            ctx.Response.OutputStream.Flush();
                        }
                        catch (Exception ex) when (ex is IOException or HttpListenerException or ObjectDisposedException)
                        {
                            clientGone = true;
                            job.Cancel();
                        }
                    }

                    try
                    {
                        HashSet<ulong>? origCodesCache = null;
                        var res = RunCompile(req, auditRollouts: 0, job.Token, onProgress: snap =>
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

                            SendLine(new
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
                        SendLine(new { type = "done", result = BuildCompilePayload(res) });

                        // Search-time numbers are on screen; now replace them with audited ones, best first.
                        int auditN = Math.Clamp(req.Audit, 0, 400);
                        if (auditN > 0)
                        {
                            var audited = WfrCompiler.Audit(res, auditN, el =>
                            {
                                if (el is null) return;
                                SendLine(new { type = "audit", bx = el.BinX, by = el.BinY, fitness = Math.Round(el.Eval.Fitness, 2), metrics = el.Eval.Metrics, pass = PassObj(el.Eval) });
                            }, cancellationToken: job.Token);
                            SendLine(new { type = "audit", original = true, metrics = audited.OriginalEval.Metrics, pass = PassObj(audited.OriginalEval) });
                            SendLine(new { type = "audit-done" });
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        SendLine(new { type = "cancelled" });
                    }
                    catch (Exception ex)
                    {
                        SendLine(new { type = "error", error = ex.Message });
                    }
                    finally
                    {
                        try { ctx.Response.OutputStream.Close(); } catch { }
                    }
                    return;
                }

                var resultObj = BuildCompilePayload(RunCompile(req, auditRollouts: Math.Clamp(req.Audit, 0, 400), job.Token, onProgress: null));
                WriteJson(ctx.Response, 200, resultObj);
                return;
            }

            if (method == "POST" && path == "/api/export")
            {
                using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                var req = JsonSerializer.Deserialize<CompileRequestDto>(reader.ReadToEnd(), JsonOpts)
                    ?? throw new InvalidDataException("Invalid export request JSON.");
                var palette = ToValidatedPalette(req.Palette);
                var pixels = ToValidatedBitmap(req.Pixels, req.Width, req.Height, palette.Length, req.BgColor, "pixels");
                var bundle = EngineExport.Build(new EngineExport.Request(
                    req.Name, pixels, req.Width, req.Height, palette, (byte)req.BgColor,
                    req.PatternSize, req.Symmetry, req.PeriodicInput, req.PeriodicOutput,
                    req.GenW, req.GenH,
                    req.GroundColor, req.SkyColor, req.ClosedBorder));
                ctx.Response.Headers["X-Wfr-Patterns"] = bundle.PatternCount.ToString();
                if (bundle.SizeClamped) ctx.Response.Headers["X-Wfr-Size-Clamped"] = $"{EngineExport.MinOutSize}..{EngineExport.MaxOutSize}";
                ctx.Response.Headers["Content-Disposition"] = $"attachment; filename=\"{bundle.BaseName}_export.zip\"";
                WriteBytes(ctx.Response, 200, "application/zip", EngineExport.ToZip(bundle));
                return;
            }

            if (method == "POST" && path == "/api/slice-stop")
            {
                WriteJson(ctx.Response, 200, new { stopped = SliceJobs.Stop() });
                return;
            }

            if (method == "POST" && path == "/api/slice")
            {
                // NDJSON: one "scan" line, then a "room" or "skip" line per shortlisted rectangle, then "done".
                using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                string body = reader.ReadToEnd();
                var req = JsonSerializer.Deserialize<CompileRequestDto>(body, JsonOpts)
                    ?? throw new InvalidDataException("Invalid slice request JSON.");
                var sliceReq = JsonSerializer.Deserialize<SliceRequestDto>(body, JsonOpts) ?? new SliceRequestDto();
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

                using var job = SliceJobs.Begin();
                ctx.Response.StatusCode = 200;
                ctx.Response.ContentType = "application/x-ndjson; charset=utf-8";
                ctx.Response.SendChunked = true;
                ctx.Response.Headers["Cache-Control"] = "no-cache";
                bool clientGone = false;
                void SendLine(object payload)
                {
                    if (clientGone) return;
                    try
                    {
                        byte[] line = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload) + "\n");
                        ctx.Response.OutputStream.Write(line, 0, line.Length);
                        ctx.Response.OutputStream.Flush();
                    }
                    catch (Exception ex) when (ex is IOException or HttpListenerException or ObjectDisposedException)
                    {
                        clientGone = true;
                        job.Cancel();
                    }
                }

                try
                {
                    if (pick is { } one)
                    {
                        var chk = RoomSlicer.Check(pixels, req.Width, req.Height, palette.Length, (byte)req.BgColor, one, opt, job.Token);
                        var rr = chk.Room;
                        SendLine(new { type = chk.Passes ? "room" : "skip", x = rr.Rect.X, y = rr.Rect.Y, w = rr.Rect.W, h = rr.Rect.H, patterns = rr.Patterns, pass = PassObj(rr.Pass, audited: true), dead = chk.DeadCells });
                        SendLine(new { type = "done", rooms = 1 });
                        return;
                    }
                    var res = RoomSlicer.Slice(pixels, req.Width, req.Height, palette.Length, (byte)req.BgColor, opt, ev =>
                    {
                        switch (ev)
                        {
                            case RoomSliceEvent.Scanned s:
                                SendLine(new { type = "scan", candidates = s.Candidates, clean = s.Clean, step = s.Step });
                                break;
                            case RoomSliceEvent.Checking c:
                                SendLine(new { type = "check", x = c.Rect.X, y = c.Rect.Y, w = c.Rect.W, h = c.Rect.H });
                                break;
                            case RoomSliceEvent.Kept k:
                                SendLine(new { type = "room", x = k.Room.Rect.X, y = k.Room.Rect.Y, w = k.Room.Rect.W, h = k.Room.Rect.H, patterns = k.Room.Patterns, pass = PassObj(k.Room.Pass, audited: true) });
                                break;
                            case RoomSliceEvent.Skipped r:
                                SendLine(new { type = "skip", x = r.Room.Rect.X, y = r.Room.Rect.Y, w = r.Room.Rect.W, h = r.Room.Rect.H, patterns = r.Room.Patterns, pass = PassObj(r.Room.Pass, audited: true) });
                                break;
                        }
                    }, job.Token);
                    SendLine(new { type = "done", rooms = res.Rooms.Length, uncovered = res.Uncovered, minSide = res.MinSide, maxSide = res.MaxSide });
                }
                catch (OperationCanceledException)
                {
                    SendLine(new { type = "cancelled" });
                }
                catch (Exception ex)
                {
                    SendLine(new { type = "error", error = ex.Message });
                }
                finally
                {
                    try { ctx.Response.OutputStream.Close(); } catch { }
                }
                return;
            }

            if (method == "POST" && path == "/api/size-curve")
            {
                using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                var req = JsonSerializer.Deserialize<CompileRequestDto>(reader.ReadToEnd(), JsonOpts)
                    ?? throw new InvalidDataException("Invalid size-curve request JSON.");
                var palette = ToValidatedPalette(req.Palette);
                var pixels = ToValidatedBitmap(req.Pixels, req.Width, req.Height, palette.Length, req.BgColor, "pixels");
                var profile = ResolveRequestProfile(req);
                using var job = SizeJobs.Begin();
                var points = WfrCompiler.SizeCurve(pixels, req.Width, req.Height, palette.Length, (byte)req.BgColor, profile, cancellationToken: job.Token);
                WriteJson(ctx.Response, 200, new
                {
                    points = points.Select(p => new { w = p.Width, h = p.Height, pass = PassObj(p.Pass, audited: true), clamped = p.Clamped }).ToArray()
                });
                return;
            }

            WriteBytes(ctx.Response, 404, "text/plain", "Not Found"u8.ToArray());
        }
        catch (Exception ex)
        {
            int status = ex is OperationCanceledException ? 409
                : ex is InvalidDataException or ArgumentException or JsonException or NotSupportedException ? 400 : 500;
            string msg = ex is OperationCanceledException ? "Cancelled." : ex.Message;
            try { WriteJson(ctx.Response, status, new { error = msg }); } catch { }
        }
    }

    private const int MaxSamplePixels = 1 << 20;

    private static RoomRect ToRoomRect(int[] a, int width, int height)
    {
        if (a is not { Length: 4 } || a[0] < 0 || a[1] < 0 || a[2] < 1 || a[3] < 1 || a[0] + a[2] > width || a[1] + a[3] > height)
            throw new InvalidDataException("Room rectangles are [x, y, w, h] inside the sample.");
        return new RoomRect(a[0], a[1], a[2], a[3]);
    }

    private static bool IsLocalOrigin(string? origin)
    {
        if (string.IsNullOrEmpty(origin)) return true; // non-browser client (curl, scripts)
        return Uri.TryCreate(origin, UriKind.Absolute, out var uri) && uri.IsLoopback;
    }

    /// <summary>
    /// True when a Host header names this machine by a loopback name (localhost, 127.0.0.1, [::1])
    /// on the port we listen on. <paramref name="port"/> 0 skips the port check.
    /// </summary>
    internal static bool IsLocalHost(string? host, int port)
    {
        if (string.IsNullOrWhiteSpace(host)) return false;
        if (!Uri.TryCreate("http://" + host.Trim() + "/", UriKind.Absolute, out var uri)) return false;
        if (uri.UserInfo.Length > 0 || uri.PathAndQuery != "/") return false;
        if (uri.Host is not ("localhost" or "127.0.0.1" or "[::1]")) return false;
        return port == 0 || uri.Port == port;
    }

    internal static bool HasSessionToken(string? token) => IsSessionToken(token, SessionToken);

    internal static bool IsSessionToken(string? token, string expected)
    {
        if (string.IsNullOrEmpty(token)) return false;
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(token), Encoding.UTF8.GetBytes(expected));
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

    private static ProfileTargetConfig ResolveRequestProfile(CompileRequestDto req)
    {
        var profile = ProfileLibrary.Resolve(
            req.Profile, req.MinSize, req.MaxSize, req.Symmetry, req.GenW, req.GenH,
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

        int? maxDiffs = req.MaxDiffs > 0 ? req.MaxDiffs : null;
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
            extraParents: extraParents);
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

    private static List<object> BuildBuiltInExamples(string? inputsDir)
    {
        var list = new List<object>();

        // 1) Side-view platformer castle (showcases --ground + --sym 1/2!)
        string[] plat = [
            "................",
            "................",
            "....BBBB........",
            "....B..B...BB...",
            "....BBBB...BB...",
            "..BBBBBBBBBBBB..",
            "..B..B....B..B..",
            "gggggggggggggggg",
            "dddddddddddddddd",
            "dddddddddddddddd"
        ];
        var pPal = new[] { new[] { 20, 32, 52 }, new[] { 128, 86, 52 }, new[] { 76, 158, 72 }, new[] { 172, 162, 148 } };
        var pPix = new List<int>();
        foreach (var r in plat)
            foreach (char ch in r)
                pPix.Add(ch switch { '.' => 0, 'd' => 1, 'g' => 2, _ => 3 });
        list.Add(new
        {
            name = "sideview_platformer",
            recommendedProfile = "repair",
            recommendedSym = 2,
            recommendedGround = 1,
            recommendedPerIn = false,
            width = 16,
            height = 10,
            pixels = pPix.ToArray(),
            palette = pPal,
            bgColor = 0
        });

        // Load clean showcase sample PNGs present in inputs/ (skip lock masks and duplicates)
        if (inputsDir is not null && Directory.Exists(inputsDir))
        {
            foreach (var file in Directory.GetFiles(inputsDir, "*.png").OrderBy(f => f))
            {
                try
                {
                    string stem = Path.GetFileNameWithoutExtension(file).ToLowerInvariant();
                    if (stem.EndsWith("_lock") || stem is "sideview_platformer" or "mouse_24x24")
                        continue;

                    var bmp = PngDecoder.LoadIndexedPng(file, autoCropBorder: false, maxColors: 16);
                    string n = bmp.Name.ToLowerInvariant();
                    string prof = n.Contains("road") ? "network"
                                : n.Contains("archipelago") || n.Contains("island") ? "clusters"
                                : "repair";
                    list.Add(new
                    {
                        name = bmp.Name,
                        recommendedProfile = prof,
                        recommendedSym = 8,
                        recommendedGround = -1,
                        recommendedPerIn = true,
                        width = bmp.Width,
                        height = bmp.Height,
                        pixels = bmp.Pixels.Select(b => (int)b).ToArray(),
                        palette = PngRenderer.PaletteToJson(bmp.Palette),
                        bgColor = (int)bmp.BackgroundColorIndex
                    });
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"  [ui] Skipped {Path.GetFileName(file)}: {ex.Message}");
                }
            }
        }

        return list;
    }

    private sealed class SnippetManifestEntry
    {
        public string File { get; set; } = "";
        public string Category { get; set; } = "clusters";
    }

    private static List<object> BuildSnippetPresets(string? presetsDir)
    {
        var list = new List<object>();
        if (string.IsNullOrWhiteSpace(presetsDir) || !Directory.Exists(presetsDir))
            return list;

        var catByFile = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var orderedFiles = new List<string>();
        string manifestPath = Path.Combine(presetsDir, "manifest.json");
        if (File.Exists(manifestPath))
        {
            try
            {
                var entries = JsonSerializer.Deserialize<List<SnippetManifestEntry>>(File.ReadAllText(manifestPath), JsonOpts);
                if (entries is not null)
                {
                    foreach (var e in entries)
                    {
                        string full = Path.Combine(presetsDir, e.File);
                        if (File.Exists(full))
                        {
                            orderedFiles.Add(full);
                            catByFile[e.File] = e.Category;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"  [ui] Ignoring {manifestPath}: {ex.Message}");
            }
        }

        if (orderedFiles.Count == 0)
            orderedFiles.AddRange(Directory.GetFiles(presetsDir, "*.png").OrderBy(f => f));

        foreach (var file in orderedFiles)
        {
            try
            {
                var bmp = PngDecoder.LoadIndexedPng(file, autoCropBorder: false, maxColors: 16);
                string fn = Path.GetFileName(file);
                string cat = catByFile.TryGetValue(fn, out var c) ? c
                    : fn.StartsWith("corridor", StringComparison.OrdinalIgnoreCase) ? "corridors"
                    : fn.StartsWith("pair", StringComparison.OrdinalIgnoreCase) ? "pairs"
                    : fn.StartsWith("ring", StringComparison.OrdinalIgnoreCase) ? "rings"
                    : fn.StartsWith("chamber", StringComparison.OrdinalIgnoreCase) ? "chambers"
                    : "clusters";

                list.Add(new
                {
                    name = bmp.Name,
                    category = cat,
                    recommendedProfile = "dungeon",
                    recommendedSym = 8,
                    recommendedGround = -1,
                    recommendedPerIn = true,
                    width = bmp.Width,
                    height = bmp.Height,
                    pixels = bmp.Pixels.Select(b => (int)b).ToArray(),
                    palette = PngRenderer.PaletteToJson(bmp.Palette),
                    bgColor = (int)bmp.BackgroundColorIndex
                });
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"  [ui] Skipped {Path.GetFileName(file)}: {ex.Message}");
            }
        }

        return list;
    }

    private static void WriteJson(HttpListenerResponse resp, int status, object data)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(data));
        WriteBytes(resp, status, "application/json; charset=utf-8", bytes);
    }

    private static void WriteBytes(HttpListenerResponse resp, int status, string contentType, byte[] bytes)
    {
        resp.StatusCode = status;
        resp.ContentType = contentType;
        resp.ContentLength64 = bytes.Length;
        resp.OutputStream.Write(bytes, 0, bytes.Length);
        resp.OutputStream.Close();
    }

    private const string UiHtml = """
<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="UTF-8">
<meta name="viewport" content="width=device-width, initial-scale=1.0">
<title>WFR Studio</title>
<link rel="icon" type="image/png" href="/assets/favicon.png">
<link rel="shortcut icon" href="/favicon.ico">
<style>
  @font-face { font-family: 'Source Code Pro'; src: url('/assets/fonts/scp-400.ttf') format('truetype'); font-weight: 400; font-style: normal; font-display: swap; }
  @font-face { font-family: 'Source Code Pro'; src: url('/assets/fonts/scp-600.ttf') format('truetype'); font-weight: 600; font-style: normal; font-display: swap; }
  @font-face { font-family: 'Source Code Pro'; src: url('/assets/fonts/scp-700.ttf') format('truetype'); font-weight: 700; font-style: normal; font-display: swap; }
  :root {
    --void: #020608;
    --bg: #040b10;
    --panel: rgba(3, 11, 17, 0.72);
    --panel-deep: rgba(2, 8, 13, 0.80);
    --border: rgba(24, 134, 150, 0.24);
    --border-bright: rgba(74, 214, 198, 0.50);
    --text: #d4ebe9;
    --muted: #6c9ba6;
    --ivory: #eae1ca;
    --gold: #eae1ca;
    --seafoam: #9cf5c5;
    --accent: #2dd4bf;
    --pelagic: #0e8ca8;
    --deep-navy: #05223d;
    --red: #ff5a43;
    --room-risk: #f07a2a;   /* darker and more orange than the mint, so the two differ in brightness too */
    --mono: 'Source Code Pro', 'Consolas', ui-monospace, monospace;
  }
  * { box-sizing: border-box; }
  body {
    margin: 0;
    padding: 20px 24px 28px;
    min-height: 100vh;
    background-color: var(--void);
    background-image:
      radial-gradient(ellipse 70% 45% at 74% 8%, rgba(14, 140, 168, 0.12), rgba(6, 36, 62, 0.05) 52%, transparent 78%),
      radial-gradient(ellipse 50% 40% at 15% 85%, rgba(45, 212, 191, 0.05), transparent 70%);
    color: var(--text);
    font-family: 'Source Code Pro', 'Consolas', ui-monospace, monospace;
    font-weight: 600;
  }
  header {
    position: relative;
    z-index: 1;
    display: flex;
    flex-wrap: wrap;
    justify-content: space-between;
    align-items: center;
    gap: 16px;
    border-bottom: 1px solid var(--border);
    padding-bottom: 14px;
    margin-bottom: 18px;
  }
  #bgWfc {
    position: fixed;
    inset: 0;
    width: 100vw;
    height: 100vh;
    z-index: 0;
    pointer-events: none;
    image-rendering: auto;
    transition: opacity 0.7s ease;
    opacity: 0.62;
  }
  #bgWfc.compiling { opacity: 0.95; }
  .shell { position: relative; z-index: 1; }
  button.active-toggle {
    background: rgba(45, 212, 191, 0.22);
    border-color: var(--seafoam);
    color: var(--seafoam);

  }
  .brand { display: flex; align-items: center; }
  .brand-row { display: flex; align-items: center; gap: 14px; }
  .brand-emblem { width: 46px; height: 46px; display: block; border-radius: 10px; image-rendering: auto; }
  .brand-logo { height: 46px; width: auto; display: block; image-rendering: auto; }
  button.primary { display: inline-flex; align-items: center; justify-content: center; gap: 9px; }
  .top-ctrl {
    display: inline-flex;
    align-items: center;
    justify-content: center;
    width: 36px;
    height: 36px;
    padding: 0;
    border-radius: 7px;
    background: rgba(234, 225, 202, 0.05);
    border: 1px solid rgba(234, 225, 202, 0.24);
    color: var(--muted);
    cursor: pointer;
    user-select: none;
    transition: border-color 0.15s, background 0.15s, color 0.15s, box-shadow 0.15s;
  }
  .top-ctrl svg { width: 18px; height: 18px; display: block; }
  .top-ctrl.is-on, button.top-ctrl:not(:disabled) {
    background: rgba(234, 225, 202, 0.10);
    border-color: rgba(234, 225, 202, 0.44);
    color: var(--ivory);
  }
  .top-ctrl:hover:not(:disabled) {
    background: rgba(234, 225, 202, 0.18);
    border-color: var(--ivory);
    color: #fff;

  }
  .top-ctrl .slash { opacity: 0; transition: opacity 0.15s; }
  .top-ctrl:not(.is-on) .slash { opacity: 0.9; }
  .top-ctrl .hi-dot { fill: var(--red); transition: opacity 0.15s; }
  .top-ctrl:not(.is-on) .hi-dot { opacity: 0.25; }
  .top-ctrl input { display: none; }
  .shell { display: grid; grid-template-columns: 376px 1fr; gap: 18px; align-items: start; }
  @media (max-width: 1080px) { .shell { grid-template-columns: 1fr; } }
  .card {
    background: var(--panel);
    border: 1px solid var(--border);
    border-radius: 10px;
    padding: 15px 16px;
    margin-bottom: 16px;

    backdrop-filter: blur(6px);
  }
  .card h2 {
    margin: 0 0 12px;
    font-family: var(--mono);
    font-size: 0.76rem;
    font-weight: 600;
    letter-spacing: 0.01em;

    color: var(--seafoam);
    display: flex;
    justify-content: space-between;
    align-items: center;
    padding-bottom: 8px;
    border-bottom: 1px solid rgba(24, 134, 150, 0.16);
  }
  .dropzone {
    border: 1px dashed rgba(45, 212, 191, 0.35);
    border-radius: 8px;
    padding: 13px;
    text-align: center;
    background: var(--panel-deep);
    cursor: pointer;
    font-size: 0.80rem;
    color: var(--muted);
    transition: border-color 0.15s, background 0.15s, color 0.15s;
  }
  .dropzone:hover, .dropzone.drag {
    border-color: var(--seafoam);
    background: rgba(10, 42, 56, 0.55);
    color: var(--ivory);
  }
  .examples { display: flex; flex-wrap: wrap; gap: 6px; margin-top: 10px; }
  button, select, input {
    background: #061722;
    color: var(--text);
    border: 1px solid var(--border);
    border-radius: 6px;
    padding: 6px 10px;
    font-family: var(--mono);
    font-weight: 600;
    font-size: 0.78rem;
    transition: border-color 0.14s, background 0.14s, color 0.14s, box-shadow 0.14s;
  }
  select:focus, input:focus { outline: none; border-color: var(--accent); box-shadow: 0 0 0 2px rgba(45, 212, 191, 0.15); }
  button { cursor: pointer; font-weight: 600; }
  button:hover:not(:disabled) {
    border-color: var(--accent);
    color: var(--seafoam);
    background: #0a2535;
  }
  button:disabled { opacity: 0.42; cursor: not-allowed; }
  button.btn-ivory {
    background: rgba(234, 225, 202, 0.10);
    border-color: rgba(234, 225, 202, 0.45);
    color: var(--ivory);
    font-family: var(--mono);
    font-size: 0.76rem;
    letter-spacing: 0.05em;
  }
  button.btn-ivory:hover:not(:disabled) {
    background: rgba(234, 225, 202, 0.18);
    border-color: var(--ivory);
    color: #fff;

  }
  button.primary {
    background: rgba(8, 52, 74, 0.72);
    border: 1px solid rgba(45, 212, 191, 0.46);
    color: var(--ivory);
    width: 100%;
    padding: 10px 14px;
    font-family: var(--mono);
    font-size: 0.80rem;


  }
  button.primary:hover:not(:disabled) {
    background: rgba(12, 76, 102, 0.85);
    color: #fff;
    border-color: var(--seafoam);

  }
  button.primary:disabled { opacity: 0.6; cursor: wait; }
  .form-grid { display: grid; grid-template-columns: 1fr 1fr; gap: 9px; margin-top: 6px; }
  .field label {
    display: block;
    font-family: var(--mono);
    font-size: 0.72rem;

    color: var(--muted);
    margin-bottom: 4px;

  }
  .field input, .field select { width: 100%; font-family: var(--mono); font-size: 0.78rem; }
  .field.wide { grid-column: 1 / -1; }
  details.adv {
    margin: 12px 0;
    border: 1px solid rgba(24, 134, 150, 0.18);
    border-radius: 8px;
    background: var(--panel-deep);
    padding: 8px 10px;
  }
  details.adv summary {
    cursor: pointer;
    font-family: var(--mono);
    font-size: 0.71rem;


    color: var(--muted);
    user-select: none;
  }
  details.adv summary:hover { color: var(--seafoam); }
  details.adv[open] summary { color: var(--accent); margin-bottom: 8px; }
  .checks { display: flex; flex-wrap: wrap; gap: 12px; margin: 10px 0 4px; font-size: 0.78rem; color: var(--muted); }
  .checks label { display: flex; align-items: center; gap: 5px; cursor: pointer; }
  .checks input { width: auto; accent-color: var(--accent); }
  canvas { display: block; image-rendering: pixelated; }
  #lockCanvas {
    cursor: crosshair;
    border: 1px solid rgba(45, 212, 191, 0.28);
    border-radius: 6px;
    margin: 0 auto;

  }
  .hint { font-family: var(--mono); font-size: 0.71rem; color: var(--muted); margin-top: 6px; }
  .brush-bar { display: flex; align-items: center; gap: 8px; margin-top: 8px; flex-wrap: wrap; }
  .brush-bar button { padding: 3px 9px; font-size: 0.72rem; }
  .seg { display: inline-flex; }
  .seg button { border-radius: 0; }
  .seg button + button { border-left-width: 0; }
  .seg button:first-child { border-radius: 6px 0 0 6px; }
  .seg button:last-child { border-radius: 0 6px 6px 0; }
  .swatches { display: flex; flex-wrap: wrap; gap: 4px; }
  button.swatch, button.swatch:hover:not(:disabled) {
    width: 18px; height: 18px; padding: 0; border-radius: 4px;
    background: var(--sw); background-size: 8px 8px; border: 1px solid rgba(234, 225, 202, 0.24);
  }
  button.swatch.is-on { outline: 2px solid var(--seafoam); outline-offset: 1px; }
  .brush-bar .icon-btn { padding: 3px 6px; line-height: 1; }
  button.swatch.add { --sw: transparent; color: var(--muted); font-size: 0.8rem; line-height: 1; display: inline-flex; align-items: center; justify-content: center; }
  .save-btn.is-on { color: var(--seafoam); border-color: rgba(45, 212, 191, 0.46); }
  .parent-strip { display: flex; align-items: center; gap: 8px; margin-top: 8px; flex-wrap: wrap; font-family: var(--mono); font-size: 0.72rem; color: var(--muted); }
  .parent-strip .parent { position: relative; display: inline-block; }
  .parent-strip canvas { display: block; image-rendering: pixelated; border: 1px solid rgba(234, 225, 202, 0.25); border-radius: 3px; }
  .parent-strip .parent .save-btn { position: absolute; top: -6px; right: -6px; padding: 0 4px; font-size: 0.7rem; line-height: 1.2; }
  .size-panel { display: flex; align-items: center; gap: 6px; margin-top: 8px; flex-wrap: wrap; font-family: var(--mono); font-size: 0.72rem; color: var(--muted); }
  .size-panel .num { width: 64px; }
  .size-panel input { padding: 3px 22px 3px 6px; font-size: 0.72rem; }
  .size-panel button { padding: 3px 9px; font-size: 0.72rem; }
  .tile-wrap { margin-top: 10px; text-align: center; }
  /* Number inputs: the browser's grey spinner is swapped for two small theme-colored steppers. */
  input[type=number] { -moz-appearance: textfield; appearance: textfield; }
  input[type=number]::-webkit-inner-spin-button, input[type=number]::-webkit-outer-spin-button { -webkit-appearance: none; margin: 0; }
  .num { position: relative; display: block; }
  .size-panel .num { display: inline-block; }
  .num input { width: 100%; padding-right: 22px; }
  .num-steps { position: absolute; top: 1px; right: 1px; bottom: 1px; width: 17px; display: flex; flex-direction: column; border-left: 1px solid var(--border); border-radius: 0 5px 5px 0; overflow: hidden; }
  .num-steps button { flex: 1; padding: 0; border: 0; border-radius: 0; background: transparent; color: var(--muted); display: flex; align-items: center; justify-content: center; min-height: 0; }
  .num-steps button + button { border-top: 1px solid var(--border); }
  .num-steps button:hover:not(:disabled) { background: #0a2535; color: var(--seafoam); }
  .canvas-view { margin: 12px auto 0; text-align: center; overflow: auto; max-width: 100%; line-height: 0; scrollbar-color: var(--pelagic) transparent; scrollbar-width: thin; }
  .canvas-view.zoomed { border: 1px solid rgba(45, 212, 191, 0.28); border-radius: 6px; }
  .canvas-view.panning, .canvas-view.panning canvas { cursor: grabbing !important; }
  .canvas-stack { position: relative; display: inline-block; line-height: 0; }
  .room-pulse { position: absolute; pointer-events: none; border: 2px solid var(--seafoam); border-radius: 1px; animation: room-pulse 1s ease-in-out infinite alternate; }
  @keyframes room-pulse { from { opacity: 0.15; } to { opacity: 0.9; } }
  #roomStrip { gap: 12px; }
  .parent-strip .room canvas { cursor: pointer; }
  .parent-strip .room.risky canvas { border: 2px dotted var(--room-risk); }
  #lockCanvas { display: block; max-width: 100%; }
  #cursorCanvas { position: absolute; left: 0; top: 0; width: 100%; height: 100%; pointer-events: none; border: 1px solid transparent; box-sizing: border-box; }
  #tileCanvas { display: block; margin: 0 auto; border: 1px solid rgba(45, 212, 191, 0.18); border-radius: 4px; image-rendering: pixelated; }
  .res-grid { display: grid; grid-template-columns: 332px 1fr; gap: 18px; align-items: start; }
  @media (max-width: 1220px) { .res-grid { grid-template-columns: 1fr; } }
  .heatmap {
    display: grid;
    gap: 3px;
    background: var(--panel-deep);
    padding: 7px;
    border-radius: 8px;
    border: 1px solid var(--border);
  }
  .cell {
    aspect-ratio: 1;
    border-radius: 4px;
    border: 1px solid rgba(14, 138, 168, 0.15);
    display: flex;
    align-items: center;
    justify-content: center;
    font-family: var(--mono);
    font-variant-numeric: tabular-nums;
    font-size: 0.63rem;
    font-weight: 600;
    cursor: pointer;
    transition: transform 0.08s, box-shadow 0.12s;
  }
  button.cell { padding: 0; min-width: 0; line-height: 1; }
  button.cell:hover:not(:disabled) { background: inherit; color: inherit; border-color: var(--ivory); }
  .cell:focus-visible { outline: 2px solid var(--ivory); outline-offset: 2px; z-index: 4; }
  .hm-wrap { display: grid; grid-template-columns: 18px minmax(0, 1fr); gap: 4px 5px; }
  @media (max-width: 1220px) { .hm-wrap { max-width: 440px; margin: 0 auto; } }
  .hm-y, .hm-x {
    display: flex; justify-content: space-between; align-items: center; gap: 6px;
    font-family: var(--mono); font-size: 0.66rem; color: var(--muted); font-variant-numeric: tabular-nums;
  }
  .hm-y { writing-mode: vertical-rl; transform: rotate(180deg); }
  .hm-x { grid-column: 2; min-height: 1lh; } /* keeps its row while the labels are blank mid-run */
  .hm-lbl { min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; color: var(--text); letter-spacing: 0.04em; }
  .cell:hover:not(.empty) { transform: scale(1.06); z-index: 2; }
  .cell.empty { background: rgba(5, 19, 29, 0.65); border-color: rgba(14, 80, 102, 0.14); cursor: default; color: transparent; }
  .cell.selected { border: 2px solid var(--ivory); box-shadow: 0 0 0 2px var(--void); z-index: 3; }
  .pane-sub { font-family: var(--mono); font-size: 0.7rem; color: var(--muted); margin-top: 7px; font-variant-numeric: tabular-nums; }
  /* One weight everywhere: Source Code Pro 600. Emphasis is carried by colour, not by a heavier face. */
  b, strong { font-weight: 600; color: var(--ivory); }
  .readout { display: grid; grid-template-columns: repeat(3, max-content); gap: 2px 20px; margin-top: 7px; }
  .readout .rh { opacity: 0.7; }
  .pane-sub .shown { display: block; margin-top: 2px; opacity: 0.85; }
  #sizeCheckOut:not(:empty)::before { content: ', '; }
  .res-grid.stale { opacity: 0.4; filter: saturate(0.5); }
  .is-error { color: var(--red) !important; }
  .telemetry {
    background: var(--panel-deep);
    border: 1px solid var(--border);
    border-radius: 7px;
    padding: 7px 12px;
    margin: 0 0 10px;
    font-family: var(--mono);
    font-variant-numeric: tabular-nums;
    font-size: 0.72rem;
  }
  .telemetry .tk { color: var(--muted); margin-right: 5px; font-size: 0.72rem; }
  .telemetry .tv { color: var(--ivory); font-weight: 600; }
  .telemetry .sep { color: rgba(24, 134, 150, 0.45); }
  .mini-pair { display: grid; grid-template-columns: 1fr; gap: 10px; margin-top: 12px; }
  .mini-pair .pane { display: flex; flex-direction: column; align-items: center; min-width: 0; }
  .mini-pair canvas { max-width: 100%; height: auto; }
  .mini-pair .pane-title { width: 100%; text-align: left; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  @media (min-width: 700px) and (max-width: 1220px) { .mini-pair { grid-template-columns: 1fr 1fr; } }
  .ba-grid { display: grid; grid-template-columns: minmax(0, 1fr) minmax(0, 1fr); gap: 12px; margin-top: 10px; }
  @media (max-width: 560px) { .ba-grid { grid-template-columns: 1fr; } }
  .pane {
    background: var(--panel-deep);
    border: 1px solid var(--border);
    border-radius: 8px;
    padding: 10px 11px;
  }
  .pane-title {
    font-family: var(--mono);
    font-size: 0.72rem;
    letter-spacing: 0.04em;
    color: var(--muted);
    margin-bottom: 7px;
  }
  .pane { background: none; border: 0; border-radius: 0; padding: 0; }
  /* Every title row is the same height whether or not it holds a save button, so paired images sit level. */
  .pane-head { display: flex; justify-content: space-between; align-items: center; gap: 8px; width: 100%; min-height: 23px; margin-bottom: 5px; }
  .roll-ph { width: 100%; background: var(--panel-deep); }
  /* The right half sets the height and the left half fills it exactly: the two
     sample bitmaps share whatever is left under the heatmap, so neither half ends in dead space.
     height:0 keeps the left half from stretching the row; min-height:100% then fills it. */
  @media (min-width: 1221px) {
    .res-grid.fit .res-left { display: flex; flex-direction: column; height: 0; min-height: 100%; }
    .res-grid.fit .ba-grid .pane-sub { min-height: calc(4lh + 2px); } /* captions fill in at the end; hold their four lines from the start */
    .res-grid.fit .res-left #metrics { min-height: 99px; } /* room for the full readout, so it can't push the bitmaps when it fills in */
    .res-grid.fit .res-left .mini-pair { flex: 1 1 0; min-height: 0; display: flex; flex-direction: column; }
    .res-grid.fit .res-left .mini-pair .pane { flex: 1 1 0; min-height: 0; }
    .res-grid.fit .res-left .mini-pair canvas { flex: 1 1 0; min-height: 0; width: 100%; max-width: none; object-fit: contain; }
  }
  .pane-head .pane-title { margin: 0; min-width: 0; }
  .save-btn { padding: 3px 5px; line-height: 1; flex-shrink: 0; }
  .mini-pair { gap: 18px; margin-top: 18px; }
  details.adv { background: none; border: 0; border-radius: 0; padding: 0; }
  .status {
    font-family: var(--mono);
    font-size: 0.74rem;
    color: var(--seafoam);
    margin-top: 9px;
    min-height: 2lh; /* always room for two lines, so a longer message can't nudge the card */
  }
  .prog-wrap {
    height: 5px;
    margin-top: 8px;
    border-radius: 999px;
    background: rgba(6, 32, 48, 0.85);
    border: 1px solid rgba(24, 134, 150, 0.25);
    overflow: hidden;
    visibility: hidden; /* keeps its slot while idle, so showing it doesn't push the card */
  }
  .prog-wrap.active { visibility: visible; }
  .prog-fill {
    height: 100%;
    width: 0%;
    background: linear-gradient(90deg, #0b6d8f 0%, #2dd4bf 65%, #c4f2c8 100%);
    transition: width 0.18s ease-out;
  }
  .empty-state {
    padding: 36px 20px;
    text-align: center;
    border: 1px dashed rgba(24, 134, 150, 0.25);
    border-radius: 8px;
    background: rgba(3, 9, 13, 0.6);
    color: var(--muted);
    font-family: var(--mono);
    font-size: 0.78rem;
    line-height: 1.7;
  }
  .empty-state b { color: var(--ivory); font-weight: 600; }
  .snip-drawer { margin-top: 10px; background: var(--panel-deep); border: 1px solid var(--border); border-radius: 8px; padding: 10px; }
  .snip-tabs { display: flex; flex-wrap: wrap; gap: 5px; margin-bottom: 8px; }
  .snip-tabs button { padding: 3px 8px; font-family: var(--mono); font-size: 0.68rem; }
  .snip-tabs button.active { background: #0c4d63; border-color: var(--seafoam); color: #fff; }
  .snip-actions { display: flex; flex-wrap: wrap; gap: 6px; align-items: center; margin-bottom: 8px; font-size: 0.72rem; color: var(--muted); }
  .snip-grid { display: grid; grid-template-columns: repeat(auto-fill, minmax(70px, 1fr)); gap: 6px; max-height: 240px; overflow-y: auto; padding-right: 2px; }
  .snip-grid::-webkit-scrollbar { width: 6px; }
  .snip-grid::-webkit-scrollbar-track { background: #03090d; }
  .snip-grid::-webkit-scrollbar-thumb { background: #144d5e; border-radius: 3px; }
  .snip-item { position: relative; background: #000; border: 1px solid rgba(24, 134, 150, 0.28); border-radius: 6px; padding: 4px; display: flex; flex-direction: column; align-items: center; cursor: pointer; transition: border-color 0.12s, box-shadow 0.12s; }
  .snip-item:hover { border-color: var(--accent); }
  .snip-item.picked { border: 2px solid var(--ivory); }
  .snip-item canvas { max-width: 58px; max-height: 52px; width: auto; height: auto; }
  .snip-item .lbl { font-family: var(--mono); font-size: 0.58rem; color: var(--muted); margin-top: 3px; text-align: center; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; max-width: 64px; }
  .snip-pick { position: absolute; top: 2px; right: 2px; width: 17px; height: 17px; border-radius: 4px; border: 1px solid rgba(45, 212, 191, 0.35); background: rgba(3, 10, 15, 0.90); color: var(--text); font-size: 0.68rem; line-height: 15px; text-align: center; padding: 0; }
  .snip-item.picked .snip-pick { background: var(--ivory); color: #030a0f; border-color: var(--ivory); font-weight: 600; }
</style>
</head>
<body>
<canvas id="bgWfc"></canvas>
<header>
  <div class="brand">
    <div class="brand-row">
      <img src="/assets/badge.png" alt="" class="brand-emblem">
      <img src="/assets/logo.png" alt="WFR STUDIO" class="brand-logo">
    </div>
  </div>
  <div id="topActions" style="display:flex;gap:8px;align-items:center">
    <button id="btnMotion" class="top-ctrl is-on" title="background motion: on" aria-label="Toggle background motion">
      <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round">
        <path d="M2 8.5c2.2-2.2 4.8-2.2 7 0s4.8 2.2 7 0 4-2.2 6 0"/>
        <path d="M2 15.5c2.2-2.2 4.8-2.2 7 0s4.8 2.2 7 0 4-2.2 6 0"/>
        <line class="slash" x1="4" y1="20" x2="20" y2="4" stroke="currentColor" stroke-width="2"/>
      </svg>
    </button>
    <label id="lblNovel" class="top-ctrl is-on" title="highlight new 3×3 patterns: on" aria-label="Highlight new 3x3 patterns">
      <input type="checkbox" id="chkNovel" checked>
      <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linejoin="round">
        <rect x="3" y="3" width="5" height="5" rx="0.8"/>
        <rect x="9.5" y="3" width="5" height="5" rx="0.8"/>
        <rect x="16" y="3" width="5" height="5" rx="0.8"/>
        <rect x="3" y="9.5" width="5" height="5" rx="0.8"/>
        <rect class="hi-dot" x="9.5" y="9.5" width="5" height="5" rx="0.8" stroke="var(--red)"/>
        <rect x="16" y="9.5" width="5" height="5" rx="0.8"/>
        <rect x="3" y="16" width="5" height="5" rx="0.8"/>
        <rect x="9.5" y="16" width="5" height="5" rx="0.8"/>
        <rect x="16" y="16" width="5" height="5" rx="0.8"/>
      </svg>
    </label>
    <button id="btnNewBg" class="top-ctrl" title="new background" aria-label="New background">
      <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round">
        <path d="M20.5 12a8.5 8.5 0 1 1-2.6-6.1"/>
        <path d="M20.5 3.5v5h-5"/>
      </svg>
    </button>
  </div>
</header>

<div class="shell">
  <div>
    <div class="card">
      <h2>1. sample</h2>
      <div class="dropzone" id="dropzone">
        drop a PNG (2-16 colors) or click to browse
        <input type="file" id="fileInput" accept="image/png" aria-label="Sample PNG file" style="display:none">
      </div>
      <div class="examples" id="examples"></div>

      <div id="snipDrawer" class="snip-drawer" style="display:none">
        <div class="snip-tabs" id="snipTabs"></div>
        <div class="snip-actions">
          <button id="btnPackSnips" disabled style="padding:4px 8px;font-size:0.72rem;border-color:var(--ivory);color:var(--ivory)">combine selected (0)</button>
          <button id="btnStarterMix" style="padding:4px 8px;font-size:0.72rem">starter mix (4)</button>
          <button id="btnClearSnips" style="padding:4px 8px;font-size:0.72rem">clear</button>
          <span style="font-family:var(--mono);font-size:0.64rem">click to load, <b>+</b> to combine</span>
        </div>
        <div class="snip-grid" id="snipGrid"></div>
      </div>

      <div id="canvasView" class="canvas-view">
        <span class="canvas-stack"><canvas id="lockCanvas"></canvas><canvas id="cursorCanvas" aria-hidden="true"></canvas><span id="roomPulse" class="room-pulse" style="display:none"></span></span>
      </div>
      <div class="brush-bar">
        <div class="seg" role="group" aria-label="Brush mode">
          <button id="btnModeLock" type="button" class="icon-btn" title="lock: click or drag to lock pixels, shift-click locks a line" aria-label="Lock pixels"><svg viewBox="0 0 24 24" width="14" height="14" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round" style="display:block"><rect x="5" y="11" width="14" height="10" rx="2"/><path d="M8 11V7a4 4 0 0 1 8 0v4"/></svg></button>
          <button id="btnModePaint" type="button" class="icon-btn" title="paint: shift-click draws a line, alt-click picks a color" aria-label="Paint pixels"><svg viewBox="0 0 24 24" width="14" height="14" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round" style="display:block"><path d="M18.4 2.6a2 2 0 0 1 2.9 2.9L12 14.8 9.2 12z"/><path d="M9.2 12c-2.6 0-4.2 1.6-4.2 4.2 0 1.6-.8 2.8-2.4 3.4 1.2 1 2.7 1.4 4.2 1.4 3 0 5.2-2.2 5.2-5"/></svg></button>
          <button id="btnModeLine" type="button" class="icon-btn" title="line: drag from one end to the other" aria-label="Draw a line"><svg viewBox="0 0 24 24" width="14" height="14" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round" style="display:block"><path d="M5 19 19 5"/><circle cx="5" cy="19" r="1.6" fill="currentColor"/><circle cx="19" cy="5" r="1.6" fill="currentColor"/></svg></button>
          <button id="btnModeFill" type="button" class="icon-btn" title="fill: click floods the connected same-color area (inside the selection, if there is one)" aria-label="Fill area"><svg viewBox="0 0 24 24" width="14" height="14" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round" style="display:block"><path d="m5 11 6-6 8 8-6 6a2 2 0 0 1-2.8 0L5 13.8a2 2 0 0 1 0-2.8z"/><path d="M5 12h13"/><path d="M8 2.5 11 5"/><path d="M20 15.5s1.8 2.2 1.8 3.4a1.8 1.8 0 0 1-3.6 0c0-1.2 1.8-3.4 1.8-3.4z"/></svg></button>
          <button id="btnModeSelect" type="button" class="icon-btn" title="select: drag a box, drag inside to move, del clears, ctrl+c / ctrl+v, L locks, a swatch fills" aria-label="Select pixels"><svg viewBox="0 0 24 24" width="14" height="14" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round" style="display:block" stroke-dasharray="3 2.6"><rect x="4" y="4" width="16" height="16" rx="1"/></svg></button>
          <button id="btnModeMove" type="button" class="icon-btn" title="move: drag a room to move it, drag its edge to resize; drag empty canvas to pan when zoomed in" aria-label="Move rooms"><svg viewBox="0 0 24 24" width="14" height="14" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round" style="display:block"><path d="M12 3v18M3 12h18"/><path d="m9 6 3-3 3 3M9 18l3 3 3-3M6 9l-3 3 3 3M18 9l3 3-3 3"/></svg></button>
        </div>
        <button id="btnBrushSize" type="button" class="icon-btn" title="brush size 1 ([ and ])" aria-label="Brush size 1"></button>
        <div style="display:flex;gap:4px;margin-left:auto">
          <button id="btnUndo" type="button" class="icon-btn" disabled title="undo (ctrl+z)" aria-label="Undo"><svg viewBox="0 0 24 24" width="13" height="13" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" style="display:block"><path d="M9 14 4 9l5-5"/><path d="M4 9h10.5a5.5 5.5 0 0 1 0 11H11"/></svg></button>
          <button id="btnRedo" type="button" class="icon-btn" disabled title="redo (ctrl+y)" aria-label="Redo"><svg viewBox="0 0 24 24" width="13" height="13" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" style="display:block"><path d="m15 14 5-5-5-5"/><path d="M20 9H9.5a5.5 5.5 0 0 0 0 11H13"/></svg></button>
        </div>
      </div>
      <div class="brush-bar">
        <div class="swatches" id="swatches" role="group" aria-label="Paint color"></div>
        <input type="color" id="colorPick" tabindex="-1" aria-hidden="true" style="position:absolute;width:0;height:0;opacity:0;pointer-events:none;border:0;padding:0">
      </div>
      <div style="display:flex;justify-content:space-between;align-items:center;gap:6px;margin-top:6px">
        <span class="hint" id="lockInfo" style="margin-top:0;line-height:1.25">click or drag to lock pixels</span>
        <div style="display:flex;gap:5px;flex-shrink:0">
          <button id="btnSlice" class="save-btn" title="slice into rooms (with a selection: check just that box)" aria-label="Slice into rooms"><svg viewBox="0 0 24 24" width="13" height="13" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round" style="display:block"><circle cx="6" cy="6" r="3"/><circle cx="6" cy="18" r="3"/><path d="M20 4 8.1 15.9"/><path d="M14.5 14.5 20 20"/><path d="M8.1 8.1 12 12"/></svg></button>
          <button id="btnKeepParent" class="save-btn" title="keep these edits as a parent (only the selected ones, with a selection)" aria-label="Keep these edits as a crossover parent"><svg viewBox="0 0 24 24" width="13" height="13" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round" style="display:block"><circle cx="6" cy="5" r="2"/><circle cx="18" cy="5" r="2"/><circle cx="12" cy="19" r="2"/><path d="M6 7v2a3 3 0 0 0 3 3h6a3 3 0 0 0 3-3V7"/><path d="M12 12v5"/></svg></button>
          <button id="btnCanvasSize" class="save-btn" title="canvas size" aria-label="Canvas size" aria-expanded="false"><svg viewBox="0 0 24 24" width="13" height="13" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round" style="display:block"><path d="M15 3h6v6"/><path d="M9 21H3v-6"/><path d="m21 3-7 7"/><path d="m3 21 7-7"/></svg></button>
          <button id="btnTilePreview" class="save-btn" title="wrap preview: off" aria-label="Wrap preview" aria-pressed="false"><svg viewBox="0 0 24 24" width="13" height="13" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round" style="display:block"><rect x="3" y="3" width="18" height="18" rx="1.5"/><path d="M9 3v18M15 3v18M3 9h18M3 15h18"/></svg></button>
          <button id="btnExportInput" class="save-btn" title="export model for engines (json + gumin xml)" aria-label="Export input sample model"><svg viewBox="0 0 24 24" width="13" height="13" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" style="display:block"><path d="M4 7.5 12 3l8 4.5v9L12 21l-8-4.5z"/><path d="M4 7.5 12 12l8-4.5"/><path d="M12 12v9"/></svg></button>
          <button id="btnSaveInput" class="save-btn" title="save sample (1:1 PNG)" aria-label="Save input sample PNG"></button>
          <button id="btnClearLock" style="padding:3px 9px;font-size:0.72rem">clear locks</button>
        </div>
      </div>
      <div id="parentStrip" class="parent-strip" style="display:none"></div>
      <div id="roomStrip" class="parent-strip" style="display:none"></div>
      <div id="sizePanel" class="size-panel" style="display:none">
        <label for="inCanvasW">w</label><input type="number" id="inCanvasW" min="3" max="128">
        <label for="inCanvasH">h</label><input type="number" id="inCanvasH" min="3" max="128">
        <button id="btnApplySize" type="button">resize</button>
        <span class="hint" style="margin:0">crops or pads with background from the top-left</span>
      </div>
      <div id="tileWrap" class="tile-wrap" style="display:none">
        <canvas id="tileCanvas" title="how the sample meets itself when it wraps"></canvas>
      </div>
    </div>

    <div class="card">
      <h2>2. settings</h2>
      <div class="form-grid">
        <div class="field wide">
          <label for="selProfile">profile</label>
          <select id="selProfile">
            <option value="repair">repair: general fixes</option>
            <option value="clusters">clusters: islands, ruins</option>
            <option value="network">network: roads, webs</option>
            <option value="dungeon">dungeon: rooms, corridors</option>
          </select>
        </div>
        <div class="field wide">
          <label for="selSym">symmetry</label>
          <select id="selSym">
            <option value="8" selected>8: rotations and flips</option>
            <option value="4">4: 90° rotations</option>
            <option value="2">2: horizontal flip</option>
            <option value="1">1: none</option>
          </select>
        </div>
        <div class="field">
          <label for="inIters">iterations</label>
          <input type="number" id="inIters" value="__DEFAULT_ITERS__" min="64" max="4000" step="64">
        </div>
        <div class="field">
          <label for="inMaxDiffs">max pixel edits (0=any)</label>
          <input type="number" id="inMaxDiffs" value="0" min="0" max="200">
        </div>
      </div>

      <details class="adv">
        <summary>advanced settings</summary>
        <div class="form-grid">
          <div class="field">
            <label for="selGround">ground row pin</label>
            <select id="selGround"><option value="-1">none</option></select>
          </div>
          <div class="field">
            <label for="selN">pattern size</label>
            <select id="selN"><option value="2">2x2</option><option value="3" selected>3x3</option><option value="4">4x4</option></select>
          </div>
          <div class="field">
            <label for="selSky">sky row pin</label>
            <select id="selSky"><option value="-1">none</option></select>
          </div>
          <div class="field">
            <label for="selBg">background</label>
            <select id="selBg"></select>
          </div>
          <div class="field">
            <label for="selFloor">floor</label>
            <select id="selFloor"><option value="-1">auto</option></select>
          </div>
          <div class="field">
            <label for="selWall">wall</label>
            <select id="selWall"><option value="-1">auto</option></select>
          </div>
          <div class="field">
            <label for="inRollouts">rollouts per candidate</label>
            <input type="number" id="inRollouts" value="8" min="4" max="20">
          </div>
          <div class="field">
            <label for="inMinSize">min cluster/room size</label>
            <input type="number" id="inMinSize" value="9" min="2" max="200">
          </div>
          <div class="field">
            <label for="inMaxSize">max cluster/room size</label>
            <input type="number" id="inMaxSize" value="45" min="4" max="400">
          </div>
          <div class="field">
            <label for="inGenW">output width</label>
            <input type="number" id="inGenW" value="44" min="16" max="96">
          </div>
          <div class="field">
            <label for="inGenH">output height</label>
            <input type="number" id="inGenH" value="30" min="12" max="64">
          </div>
        </div>
        <div class="checks">
          <label><input type="checkbox" id="chkPerIn" checked> periodic input</label>
          <label><input type="checkbox" id="chkPerOut"> periodic output</label>
          <label><input type="checkbox" id="chkClosed"> closed border</label>
          <label><input type="checkbox" id="chkCrop"> auto-crop border</label>
        </div>
      </details>

      <button class="primary" id="btnRun">compile</button>
      <div class="prog-wrap" id="progWrap"><div class="prog-fill" id="progFill"></div></div>
      <div class="status" id="status" role="status" aria-live="polite"></div>
    </div>
  </div>

  <div class="card">
    <h2 id="resTitle">3. results</h2>
    <div id="emptyPrompt" class="empty-state">
      no results yet. load a sample and click <b>compile</b>.
    </div>
    <div class="res-grid fit" id="resGrid" style="display:none">
      <div class="res-left">
        <div class="hm-wrap">
          <div class="hm-y" aria-hidden="true"><span id="axisYMin"></span><span class="hm-lbl" id="axisYLbl"></span><span id="axisYMax"></span></div>
          <div class="heatmap" id="heatmap" role="group" aria-label="MAP-Elites archive. Arrow keys move between elites."></div>
          <div class="hm-x" aria-hidden="true"><span id="axisXMin"></span><span class="hm-lbl" id="axisXLbl"></span><span id="axisXMax"></span></div>
        </div>
        <div class="pane-sub" id="metrics" aria-live="polite"></div>
        <div class="mini-pair">
          <div class="pane"><div class="pane-head"><div class="pane-title">original</div></div><canvas id="cOrigSmall"></canvas></div>
          <div class="pane"><div class="pane-head"><div class="pane-title" id="selSmallTitle">solved</div><button id="btnPromote" class="save-btn" style="margin-left:auto" disabled title="use solved as input" aria-label="Use solved sample as input"><svg viewBox="0 0 24 24" width="13" height="13" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" style="display:block"><path d="M12 15V4"/><path d="m7 9 5-5 5 5"/><path d="M4 15v4a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2v-4"/></svg></button><button id="btnExportSolved" class="save-btn" disabled title="export model for engines (json + gumin xml)" aria-label="Export solved sample model"><svg viewBox="0 0 24 24" width="13" height="13" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" style="display:block"><path d="M4 7.5 12 3l8 4.5v9L12 21l-8-4.5z"/><path d="M4 7.5 12 12l8-4.5"/><path d="M12 12v9"/></svg></button><button id="btnDownload" class="save-btn" disabled title="save solved sample (1:1 PNG)" aria-label="Save solved sample PNG"></button></div><canvas id="cSelSmall"></canvas></div>
        </div>
      </div>

      <div>
        <div class="ba-grid">
          <div class="pane">
            <div class="pane-head"><div class="pane-title" id="beforeTitle" style="white-space:nowrap;overflow:hidden;text-overflow:ellipsis">before (original)</div></div>
            <canvas id="cBefore" style="width:100%;height:auto"></canvas>
            <div class="pane-sub" id="beforeSub"></div>
          </div>
          <div class="pane">
            <div class="pane-head"><div class="pane-title" id="afterTitle" style="white-space:nowrap;overflow:hidden;text-overflow:ellipsis">after (solved)</div><button id="btnDownloadAfter" class="save-btn" disabled title="save map (1:1 PNG)" aria-label="Save generated map PNG"></button></div>
            <canvas id="cAfter" style="width:100%;height:auto"></canvas>
            <div class="pane-sub" id="afterSub"></div>
          </div>
        </div>
        <div style="display:flex;justify-content:flex-end;gap:6px;margin-top:8px;flex-wrap:wrap">
          <button id="btnSizeCheck" disabled style="padding:4px 10px;font-size:0.72rem;font-family:var(--mono)" title="does the pass rate hold as the map grows?">size check</button>
          <button id="btnWatchCollapse" disabled style="padding:4px 10px;font-size:0.72rem;font-family:var(--mono)" title="replay the collapse step by step">watch collapse</button>
          <button id="btnLivingMorph" disabled style="padding:4px 10px;font-size:0.72rem;font-family:var(--mono)" title="re-solve random patches of the map in a loop">morph</button>
        </div>

        <div class="pane" style="margin-top:12px">
          <div style="display:flex;flex-wrap:wrap;justify-content:space-between;align-items:center;gap:8px;margin-bottom:8px">
            <div class="pane-title" id="rerollTitle" style="margin:0;flex:1 1 100%;white-space:nowrap;overflow:hidden;text-overflow:ellipsis">rerolls</div>
            <div style="display:flex;gap:6px">
              <button id="btnRerollSolved" disabled style="padding:4px 10px;font-size:0.74rem" title="run 4 new seeds from the solved sample">roll solved</button>
              <button id="btnRerollOrig" disabled style="padding:4px 10px;font-size:0.74rem" title="run 4 new seeds from the original sample">roll original</button>
            </div>
          </div>
          <div id="rerollGrid" class="ba-grid" style="margin-top:0"></div>
        </div>
      </div>
    </div>
  </div>
</div>

<script>
const WFR_TOKEN = __WFR_TOKEN__;
// Every POST carries the per-run token the server baked into this page.
function postApi(url, body, opts = {}) {
  const headers = { 'X-Wfr-Token': WFR_TOKEN };
  if (typeof body === 'string') headers['Content-Type'] = 'application/json';
  return fetch(url, { method: 'POST', headers, body, signal: opts.signal });
}

let currentBmp = null;   // { name, width, height, pixels, palette, bgColor }
let lockMask = [];
let painting = false;
let paintVal = true;
let brushMode = 'lock';   // 'lock' paints the lock mask, 'paint' paints pixels
let brushColor = 1;
let lastBrushIdx = -1;
let lastEndIdx = -1;      // where the last stroke ended, for shift-click lines
let tilePreview = false;
let zoom = 1;             // canvas zoom over the fit-to-card size (wheel), 1 = fit
let lineStart = -1;       // line tool: the cell the drag started on
let brushSize = 1;        // square brush, 1..3 cells across
let sel = null;           // select tool box { x0, y0, x1, y1 } (inclusive cell coords)
let selDrag = null;       // drag in progress: new box, or moving the boxed pixels
let clipboard = null;     // { w, h, pixels } from ctrl+c / ctrl+x
// Undo history: whole-editor snapshots (a 128x128 sample is 16k ints, so copies are cheap).
let undoStack = [], redoStack = [];
let strokeSnap = null;    // state before the current stroke, pushed on its first real change
// Last static 3x3 check of the editor: dead = Map(cell -> pruning round), seam = Set(cell).
let junctions = null;
let lastResult = null;
let lastRunPayload = null;   // the settings the last compile ran with (exports of its results use these)
let selCell = null;

function displayPalette(pal) {
  // Theme-match pure 3-color grayscale dungeon bitmaps to Abyssal / Cyan / Sea-Ivory for preview clarity
  // (1:1 PNG downloads always export the exact original RGB palette!)
  // Transparent entries are stored as 0,0,0, so they'd pass as gray: only all-opaque palettes count.
  if (pal && pal.length === 3 && pal.every(c => !(c.length > 3 && c[3] < 128) && Math.abs(c[0] - c[1]) <= 4 && Math.abs(c[1] - c[2]) <= 4)) {
    return [[3, 12, 20], [14, 88, 112], [234, 225, 202]];
  }
  return pal;
}

function setStatus(msg, isError) {
  const el = document.getElementById('status');
  el.textContent = msg;
  el.classList.toggle('is-error', !!isError);
}
const lcFirst = t => t ? t[0].toLowerCase() + t.slice(1) : t;
function friendlyError(err) {
  if (err instanceof TypeError) return "error: can't connect to the WFR server.";
  return 'error: ' + lcFirst(err.message);
}
// Pick whichever ink (dark or light) has the higher WCAG contrast on a heatmap cell.
function cellInk(r, g, b) {
  const lin = v => { v /= 255; return v <= 0.03928 ? v / 12.92 : Math.pow((v + 0.055) / 1.055, 2.4); };
  const L = 0.2126 * lin(r) + 0.7152 * lin(g) + 0.0722 * lin(b);
  // Near-black and white are the only pair that clears 4.5:1 on every mid-teal stop.
  const dark = (L + 0.05) / 0.0505, light = 1.05 / (L + 0.05);
  return dark >= light ? '#010507' : '#ffffff';
}
// Transparent palette entries draw as a checkerboard in two of the theme's own blues, so they
// read as "empty" instead of black. One shared pattern, aligned to each canvas's origin.
let checkerFill = null;
function checker() {
  if (!checkerFill) {
    const css = getComputedStyle(document.documentElement);
    const c = document.createElement('canvas');
    c.width = c.height = 8;
    const x = c.getContext('2d');
    x.fillStyle = css.getPropertyValue('--bg').trim() || '#040b10';
    x.fillRect(0, 0, 8, 8);
    x.fillStyle = css.getPropertyValue('--deep-navy').trim() || '#05223d';
    x.fillRect(0, 0, 4, 4); x.fillRect(4, 4, 4, 4);
    checkerFill = x.createPattern(c, 'repeat');
  }
  return checkerFill;
}
function rgb(pal, idx) {
  const o = pal && pal[idx];
  if (o && o.length > 3 && o[3] < 128) return checker();
  const dp = displayPalette(pal);
  const c = (dp && dp[idx]) || [255, 0, 255];
  return `rgb(${c[0]},${c[1]},${c[2]})`;
}

function colorLabel(c, i) {
  return c.length > 3 && c[3] < 128 ? `color ${i} (transparent)` : `color ${i} (rgb ${c[0]},${c[1]},${c[2]})`;
}
document.getElementById('selBg').addEventListener('change', e => { if (currentBmp) currentBmp.bgColor = Number(e.target.value); });

// Fills the color-role selects for a palette. A fresh sample resets them; otherwise picks that still
// name a color are kept.
function setColorOptions(pal, reset) {
  const colorOpts = pal.map((c, i) => `<option value="${i}">${colorLabel(c, i)}</option>`).join('');
  for (const [id, first] of [['selGround', '<option value="-1">none</option>'], ['selSky', '<option value="-1">none</option>'], ['selBg', ''], ['selFloor', '<option value="-1">auto</option>'], ['selWall', '<option value="-1">auto</option>']]) {
    const sel = document.getElementById(id), keep = sel.value;
    sel.innerHTML = first + colorOpts;
    if (!reset && Number(keep) < pal.length) sel.value = keep;
  }
}

function loadBitmapIntoEditor(b) {
  // Loading is an undo step like any edit, so a stray click on an example can't eat a drawing.
  if (currentBmp) pushUndo(editorSnapshot());
  // Copy the pixels: the brush edits in place, and example/snippet objects must stay as shipped.
  currentBmp = { ...b, pixels: b.pixels.slice(), sourcePixels: b.pixels.slice(), parents: [], rooms: [] };
  b = currentBmp;
  lockMask = new Array(b.width * b.height).fill(false);
  sel = null; lastEndIdx = -1; zoom = 1;
  brushColor = b.palette.findIndex((_, i) => i !== (b.bgColor ?? 0));
  junctions = null;
  setColorOptions(b.palette, true);
  const selG = document.getElementById('selGround');
  document.getElementById('selBg').value = String(b.bgColor ?? 0);
  if (b.recommendedProfile) document.getElementById('selProfile').value = b.recommendedProfile;
  if (b.recommendedSym) document.getElementById('selSym').value = String(b.recommendedSym);
  if (b.recommendedGround !== undefined) selG.value = String(b.recommendedGround);
  if (b.recommendedPerIn !== undefined) document.getElementById('chkPerIn').checked = !!b.recommendedPerIn;
  syncClosedBorder();
  renderSwatches();
  drawLockEditor();
  scheduleJunctionCheck();
  closeSnipDrawer();
}

// Loading a sample is the end of browsing: fold the drawer so the editor, Compile and status are back in view.
function closeSnipDrawer() {
  const dr = document.getElementById('snipDrawer'), toggle = document.getElementById('btnToggleSnips');
  if (!dr || !toggle || dr.style.display === 'none') return;
  dr.style.display = 'none';
  toggle.textContent = toggle.textContent.replace('▴', '▾');
}

// A new run must not sit next to the last run's numbers: blank everything the live stream doesn't repaint.
function clearResultsForRun() {
  lastReroll = null;
  for (const id of ['metrics', 'beforeSub', 'afterSub', 'axisXLbl', 'axisYLbl', 'axisXMin', 'axisXMax', 'axisYMin', 'axisYMax'])
    document.getElementById(id).textContent = '';
  const rt = document.getElementById('rerollTitle');
  rt.classList.remove('is-error');
  rt.textContent = 'rerolls';
  for (const id of ['btnRerollSolved', 'btnRerollOrig', 'btnDownloadAfter', 'btnDownload', 'btnPromote', 'btnSizeCheck', 'btnWatchCollapse', 'btnLivingMorph'])
    document.getElementById(id).disabled = true;
  document.getElementById('resGrid').classList.add('stale');
  rollPlaceholders();
}

function drawLockEditor() {
  if (!currentBmp) return;
  const c = document.getElementById('lockCanvas');
  // Cells fill the card's width (up to 32px each, and no taller than ~60% of the window), down to 3px
  // for big samples, so the canvas never spills out of its card.
  // Zoom (wheel) multiplies that; past the fit size the view scrolls, capped so the canvas stays <= 4096px.
  const view = document.getElementById('canvasView');
  const avail = Math.max(120, (view.parentElement.clientWidth || 300) - 2);
  const fitW = Math.floor(avail / currentBmp.width), fitH = Math.floor(Math.max(240, window.innerHeight * 0.6) / currentBmp.height);
  const basePx = Math.max(3, Math.min(32, fitW, fitH));
  const maxPx = Math.max(basePx, Math.min(64, Math.floor(4096 / Math.max(currentBmp.width, currentBmp.height))));
  const px = Math.max(basePx, Math.min(maxPx, Math.round(basePx * zoom)));
  zoom = Math.max(1, Math.min(zoom, maxPx / basePx));   // keep the step value (150%), px is rounded
  c.width = currentBmp.width * px;
  c.height = currentBmp.height * px;
  c.dataset.px = px;
  c.dataset.basePx = basePx;
  c.dataset.maxPx = maxPx;
  const zoomed = px > basePx;
  view.classList.toggle('zoomed', zoomed);
  view.style.width = zoomed ? (currentBmp.width * basePx + 2) + 'px' : '';
  view.style.height = zoomed ? (currentBmp.height * basePx + 2) + 'px' : '';
  c.style.border = zoomed ? '0' : '';
  c.style.maxWidth = zoomed ? 'none' : '';
  const cur = document.getElementById('cursorCanvas');
  cur.width = c.width; cur.height = c.height;
  const ctx = c.getContext('2d');
  const grid = px >= 8;   // below that the lines are all you'd see
  for (let y = 0; y < currentBmp.height; y++) {
    for (let x = 0; x < currentBmp.width; x++) {
      const i = y * currentBmp.width + x;
      ctx.fillStyle = rgb(currentBmp.palette, currentBmp.pixels[i]);
      ctx.fillRect(x * px, y * px, px, px);
      if (grid) { ctx.strokeStyle = 'rgba(255,255,255,0.08)'; ctx.strokeRect(x * px, y * px, px, px); }
      if (lockMask[i]) {
        ctx.strokeStyle = '#4ecdc4';
        ctx.lineWidth = 2;
        ctx.strokeRect(x * px + 1, y * px + 1, px - 2, px - 2);
        ctx.lineWidth = 1;
      }
    }
  }
  // Static 3x3 check: a red dot is a window that can't continue on some side (solid: no neighbor at
  // all, ring: only leads into one that can't). Periodic input is never dead; its only signal is
  // windows that exist just because the edges wrap. Most samples have a whole frame of those (52 of
  // 56 edge cells on archipelago), so a small ivory dot marks only the ones your painting touched.
  const seamShown = seamTouchedByEdits();
  if (junctions) {
    const dot = (i, r, fill, ring) => {
      const cx = (i % currentBmp.width + 0.5) * px, cy = (Math.floor(i / currentBmp.width) + 0.5) * px;
      ctx.beginPath(); ctx.arc(cx, cy, r, 0, Math.PI * 2);
      ctx.lineWidth = 1.5; ctx.strokeStyle = 'rgba(2,6,8,0.85)';
      if (ring) { ctx.lineWidth = 3; ctx.stroke(); ctx.lineWidth = 1.5; ctx.strokeStyle = fill; ctx.stroke(); }
      else { ctx.fillStyle = fill; ctx.fill(); ctx.stroke(); }
      ctx.lineWidth = 1;
    };
    const red = getComputedStyle(document.documentElement).getPropertyValue('--red').trim() || '#ff5a43';
    for (const [i, round] of junctions.dead) dot(i, px * 0.2, red, round > 1);
    for (const i of seamShown) dot(i, px * 0.11, 'rgba(234,225,202,0.75)', false);
  }
  drawRooms(ctx, px);
  const sr = selRect();
  if (sr && sr.x + sr.w <= currentBmp.width && sr.y + sr.h <= currentBmp.height) {
    ctx.save();
    ctx.lineWidth = 1.5;
    ctx.setLineDash([4, 3]);
    ctx.strokeStyle = 'rgba(2,6,8,0.9)';
    ctx.strokeRect(sr.x * px + 1, sr.y * px + 1, sr.w * px - 2, sr.h * px - 2);
    ctx.lineDashOffset = 3.5;
    ctx.strokeStyle = '#eae1ca';
    ctx.strokeRect(sr.x * px + 1, sr.y * px + 1, sr.w * px - 2, sr.h * px - 2);
    ctx.restore();
  }
  const bits = [`${currentBmp.width}×${currentBmp.height}`];
  if (junctions && junctions.dead.size) bits.push(`${junctions.dead.size} dead`);
  else if (seamShown.length) bits.push(`${seamShown.length} wrap-only`);
  const info = document.getElementById('lockInfo');
  const line = (t) => { const s = document.createElement('span'); s.style.whiteSpace = 'nowrap'; s.textContent = t; return s; };
  info.replaceChildren(line(bits.join(' · ')), document.createElement('br'), line(`${Math.round(zoom * 100)}%`));
  drawTilePreview();
  syncSizePanel();
  renderParents();
  renderRooms();
  info.title = junctions && junctions.dead.size ? "red: a 3×3 here can't continue on some side, so solves stall on it"
    : seamShown.length ? 'dots: a 3×3 you painted here only exists where the edges wrap around' : '';
}

// Wrap-only windows whose 3x3 covers a painted pixel (the window wraps, so neighbors wrap too).
function seamTouchedByEdits() {
  if (!junctions || !junctions.seam.size) return [];
  const diff = editDiff();
  if (!diff.length) return [];
  const w = currentBmp.width, h = currentBmp.height, near = new Set();
  for (const i of diff) {
    const x = i % w, y = Math.floor(i / w);
    for (let dy = -1; dy <= 1; dy++)
      for (let dx = -1; dx <= 1; dx++) near.add(((y + dy + h) % h) * w + (x + dx + w) % w);
  }
  return [...junctions.seam].filter(i => near.has(i));
}

// Pixels painted since this sample was loaded or promoted, as cell indices. With sourcePixels this is
// the hand edit's diff against its input, the form a crossover parent needs (#4).
function editDiff() {
  const b = currentBmp;
  if (!b || !b.sourcePixels || b.sourcePixels.length !== b.pixels.length) return [];
  const out = [];
  for (let i = 0; i < b.pixels.length; i++) if (b.pixels[i] !== b.sourcePixels[i]) out.push(i);
  return out;
}

// ---- crossover parents (#4) ------------------------------------------------------------------------
// A kept parent is an overlay over the input: a color per painted cell, -1 elsewhere. Stored that way it
// still lines up after more painting, a resize or a palette change. The array is replaced, never
// mutated, so undo snapshots can hold it by reference.
function parentPixels(ov) {
  const px = currentBmp.pixels.slice();
  for (let i = 0; i < ov.length; i++) if (ov[i] >= 0) px[i] = ov[i];
  return px;
}
function keepParent() {
  const b = currentBmp;
  if (!b) return;
  // With a selection, only the edits inside it become the parent; the rest stay on the canvas.
  const boxed = !!sel;
  const diff = editDiff().filter(i => !boxed || insideSel(i % b.width, Math.floor(i / b.width)));
  if (!diff.length) { setStatus(boxed ? 'no edits inside the selection.' : 'paint some edits first, then keep them as a parent.', true); return; }
  pushUndo(editorSnapshot());
  const ov = new Array(b.pixels.length).fill(-1);
  for (const i of diff) { ov[i] = b.pixels[i]; b.pixels[i] = b.sourcePixels[i]; }
  b.parents = [...(b.parents || []), ov];
  sel = null;
  drawLockEditor();
  scheduleJunctionCheck();
  setStatus('kept as a parent. compile splices it in. ctrl+z to go back.');
}
// Un-keeping is the reverse of keeping: the parent's edits go back onto the canvas, so nothing is lost.
function unkeepParent(k) {
  const b = currentBmp, ov = b.parents[k];
  pushUndo(editorSnapshot());
  b.pixels = parentPixels(ov);
  b.parents = b.parents.filter((_, j) => j !== k);
  drawLockEditor();
  scheduleJunctionCheck();
}
function renderParents() {
  const strip = document.getElementById('parentStrip');
  const list = (currentBmp && currentBmp.parents) || [];
  strip.style.display = list.length ? '' : 'none';
  strip.textContent = '';
  if (!list.length) return;
  const lab = document.createElement('span');
  lab.textContent = 'parents';
  strip.appendChild(lab);
  const w = currentBmp.width, h = currentBmp.height, s = Math.max(1, Math.floor(36 / Math.max(w, h)));
  list.forEach((ov, k) => {
    const wrap = document.createElement('span');
    wrap.className = 'parent';
    const c = document.createElement('canvas');
    c.width = w * s; c.height = h * s;
    c.title = `parent ${k + 1}: ${ov.filter(v => v >= 0).length} painted px`;
    const g = c.getContext('2d'), px = parentPixels(ov);
    for (let i = 0; i < px.length; i++) { g.fillStyle = rgb(currentBmp.palette, px[i]); g.fillRect((i % w) * s, Math.floor(i / w) * s, s, s); }
    const x = document.createElement('button');
    x.type = 'button';
    x.className = 'save-btn';
    x.textContent = '×';
    x.title = 'put back on the canvas';
    x.setAttribute('aria-label', `Put parent ${k + 1} back on the canvas`);
    x.onclick = () => unkeepParent(k);
    wrap.append(c, x);
    strip.appendChild(wrap);
  });
}
// ---- rooms (room slicer) -------------------------------------------------------------------
// A room is a rectangle of the canvas that works on its own as a non-periodic sample. Rooms live on
// currentBmp with a copy of their pixels; painting inside one drops it, since its check no longer holds.
let roomHover = -1;
let sliceCtl = null;      // AbortController of the running slice
function roomCrop(r) {
  const b = currentBmp, out = [];
  for (let y = r.y; y < r.y + r.h; y++) for (let x = r.x; x < r.x + r.w; x++) out.push(b.pixels[y * b.width + x]);
  return out;
}
function liveRooms() {
  const b = currentBmp;
  if (!b || !b.rooms || !b.rooms.length) return [];
  const keep = b.rooms.filter(r => r.x + r.w <= b.width && r.y + r.h <= b.height && roomCrop(r).every((v, i) => v === r.px[i]));
  if (keep.length !== b.rooms.length) { b.rooms = keep; roomHover = -1; }
  return keep;
}
function strokeRoom(ctx, px, r, color, dotted, width) {
  const x = r.x * px + 1, y = r.y * px + 1, w = r.w * px - 2, h = r.h * px - 2;
  ctx.save();
  ctx.lineWidth = width + 2; ctx.strokeStyle = 'rgba(2,6,8,0.85)';
  if (dotted) ctx.setLineDash([1, width + 3]), ctx.lineCap = 'round';
  ctx.strokeRect(x, y, w, h);
  ctx.lineWidth = width; ctx.strokeStyle = color;
  ctx.strokeRect(x, y, w, h);
  ctx.restore();
}
function drawRooms(ctx, px) {
  const css = getComputedStyle(document.documentElement);
  const ok = css.getPropertyValue('--seafoam').trim() || '#9cf5c5', risk = css.getPropertyValue('--room-risk').trim() || '#f07a2a';
  const red = css.getPropertyValue('--red').trim() || '#ff5a43';
  const lw = Math.max(1.5, Math.min(3, px / 6));
  liveRooms().forEach((r, k) => {
    strokeRoom(ctx, px, r, k === roomHover || r.pending ? '#eae1ca' : r.risky ? risk : ok, r.risky, k === roomHover ? lw + 1 : lw);
    for (const i of r.dead || []) {
      const cx = (i % currentBmp.width + 0.5) * px, cy = (Math.floor(i / currentBmp.width) + 0.5) * px;
      ctx.beginPath(); ctx.arc(cx, cy, px * 0.2, 0, Math.PI * 2);
      ctx.fillStyle = red; ctx.fill(); ctx.lineWidth = 1.5; ctx.strokeStyle = 'rgba(2,6,8,0.85)'; ctx.stroke(); ctx.lineWidth = 1;
    }
  });
}
function showRoomPulse(r) {
  const el = document.getElementById('roomPulse'), b = currentBmp;
  if (!r || !b) { el.style.display = 'none'; return; }
  Object.assign(el.style, { display: '', left: (r.x / b.width * 100) + '%', top: (r.y / b.height * 100) + '%', width: (r.w / b.width * 100) + '%', height: (r.h / b.height * 100) + '%' });
}
let roomStripKey = '';
function renderRooms() {
  const strip = document.getElementById('roomStrip');
  const list = liveRooms();
  // Hovering a thumb redraws the canvas; rebuilding the strip then would pull the thumb out from under the mouse.
  const key = JSON.stringify([list.map(r => [r.x, r.y, r.w, r.h, r.risky]), currentBmp.palette]);
  if (key === roomStripKey) return;
  roomStripKey = key;
  strip.style.display = list.length ? '' : 'none';
  strip.textContent = '';
  if (!list.length) return;
  const lab = document.createElement('span');
  lab.textContent = 'rooms';
  strip.appendChild(lab);
  list.forEach((r, k) => {
    const wrap = document.createElement('span');
    wrap.className = 'parent room' + (r.risky ? ' risky' : '');
    const s = Math.max(1, Math.floor(40 / Math.max(r.w, r.h)));
    const c = document.createElement('canvas');
    c.width = r.w * s; c.height = r.h * s;
    if (r.risky) c.title = `${r.pass.passes}/${r.pass.rolls}`;
    c.setAttribute('aria-label', `Use room ${k + 1} (${r.w}×${r.h}) as the sample`);
    const g = c.getContext('2d');
    r.px.forEach((v, i) => { g.fillStyle = rgb(currentBmp.palette, v); g.fillRect((i % r.w) * s, Math.floor(i / r.w) * s, s, s); });
    c.onmouseenter = () => { roomHover = k; drawLockEditor(); };
    c.onmouseleave = () => { roomHover = -1; drawLockEditor(); };
    c.onclick = () => useRoom(r, k);
    const x = document.createElement('button');
    x.type = 'button';
    x.className = 'save-btn';
    x.textContent = '×';
    x.title = 'remove room';
    x.setAttribute('aria-label', `Remove room ${k + 1}`);
    x.onclick = () => removeRoom(r);
    wrap.append(c, x);
    strip.appendChild(wrap);
  });
}
// Removing a room is an undo step; a later full slice can fill the space again.
function removeRoom(r) {
  const b = currentBmp;
  pushUndo(editorSnapshot());
  b.rooms = (b.rooms || []).filter(o => o !== r);
  roomHover = -1;
  drawLockEditor();
}
// Loads a room as the sample. Loading is an undo step, so ctrl+z brings the full image (and its rooms) back.
function useRoom(r, k) {
  const b = currentBmp;
  roomHover = -1;
  loadBitmapIntoEditor({ name: `${b.name || 'sample'}_room${k + 1}`, width: r.w, height: r.h, pixels: r.px.slice(), palette: b.palette, bgColor: b.bgColor });
  setStatus(`room ${k + 1} is the sample now. ctrl+z goes back to the full image.`);
}
function sliceSettings() {
  return {
    profile: document.getElementById('selProfile').value,
    symmetry: Number(document.getElementById('selSym').value),
    periodicInput: document.getElementById('chkPerIn').checked,
    periodicOutput: document.getElementById('chkPerOut').checked,
    groundColor: Number(document.getElementById('selGround').value),
    skyColor: Number(document.getElementById('selSky').value),
    closedBorder: document.getElementById('chkClosed').checked,
    patternSize: Number(document.getElementById('selN').value),
    minSize: Number(document.getElementById('inMinSize').value),
    maxSize: Number(document.getElementById('inMaxSize').value),
    genW: Number(document.getElementById('inGenW').value),
    genH: Number(document.getElementById('inGenH').value)
  };
}
const SCISSORS_SVG = document.getElementById('btnSlice').innerHTML;
const STOP_SVG = '<svg viewBox="0 0 24 24" width="13" height="13" style="display:block"><rect x="7" y="7" width="10" height="10" rx="1.5" fill="currentColor"/></svg>';
function setSliceRunning(on) {
  const btn = document.getElementById('btnSlice');
  btn.innerHTML = on ? STOP_SVG : SCISSORS_SVG;
  btn.style.borderColor = on ? 'var(--ivory)' : '';
  btn.title = on ? 'stop slicing' : 'slice into rooms (with a selection: check just that box)';
  if (!on) showRoomPulse(null);
}
function stopSlice() {
  if (!sliceCtl) return false;
  sliceCtl.abort();
  sliceCtl = null;
  postApi('/api/slice-stop', '{}').catch(() => {});
  return true;
}
// opts.box checks that box instead of the selection; opts.noUndo when the caller already pushed the step.
async function sliceRooms(opts = {}) {
  if (stopSlice() && !opts.box) return;
  const b = currentBmp;
  if (!b) return;
  // Each slice (or box check) is one undo step: ctrl+z puts the rooms back as they were.
  if (!opts.noUndo) pushUndo(editorSnapshot());
  const box = opts.box || (sel ? selRect() : null);
  // A hand-picked box replaces any room it overlaps; a full slice keeps hand-picked rooms and redoes the rest.
  const manual = liveRooms().filter(r => r.manual && !(box && overlaps(r, box)));
  const payload = { name: b.name, width: b.width, height: b.height, pixels: b.pixels, palette: b.palette, bgColor: b.bgColor ?? 0, ...sliceSettings(),
    rect: box ? [box.x, box.y, box.w, box.h] : null, reserved: box ? null : manual.map(r => [r.x, r.y, r.w, r.h]) };
  const snapshot = b.pixels.slice();
  // A checked box takes the strip slot of the first room it replaces (a dragged room stays in place).
  let slot = box ? liveRooms().findIndex(r => overlaps(r, box)) : -1;
  b.rooms = box ? liveRooms().filter(r => !overlaps(r, box)) : manual;
  sel = null;
  drawLockEditor();
  const ctl = sliceCtl = new AbortController();
  setSliceRunning(true);
  showRoomPulse(box);
  setStatus(box ? 'checking the box…' : 'slicing…');
  let found = 0, stopped = false;
  try {
    const resp = await postApi('/api/slice', JSON.stringify(payload), { signal: ctl.signal });
    if (!resp.ok || !resp.body) { const j = await resp.json().catch(() => ({})); throw new Error(j.error || `HTTP ${resp.status}`); }
    const reader = resp.body.getReader(), decoder = new TextDecoder();
    let buf = '';
    while (true) {
      const { value, done } = await reader.read();
      if (done) break;
      buf += decoder.decode(value, { stream: true });
      let nl;
      while ((nl = buf.indexOf('\n')) >= 0) {
        const line = buf.slice(0, nl).trim();
        buf = buf.slice(nl + 1);
        if (!line) continue;
        const m = JSON.parse(line);
        if (m.type === 'error') throw new Error(m.error);
        if (m.type === 'cancelled') stopped = true;
        if (m.type === 'check' && currentBmp === b && sliceCtl === ctl) showRoomPulse(m);
        if (m.type !== 'room' && !(m.type === 'skip' && box)) continue;
        // Rooms are checked against the pixels sent; if the canvas changed meanwhile, liveRooms drops them.
        const r = { x: m.x, y: m.y, w: m.w, h: m.h, pass: m.pass, risky: m.type === 'skip', manual: !!box, dead: m.dead || [] };
        r.px = [];
        for (let y = r.y; y < r.y + r.h; y++) for (let x = r.x; x < r.x + r.w; x++) r.px.push(snapshot[y * b.width + x]);
        if (currentBmp === b && sliceCtl === ctl) {
          const list = [...(b.rooms || [])];
          list.splice(slot >= 0 ? slot : list.length, 0, r);
          b.rooms = list; found++; drawLockEditor();
        }
      }
    }
    if (currentBmp === b) setStatus(stopped ? 'slicing stopped.' : box ? '' : found ? '' : 'no rooms found at these settings.');
  } catch (err) {
    if (err.name !== 'AbortError') setStatus('slice failed: ' + err.message, true);
    else setStatus('slicing stopped.');
  } finally {
    if (sliceCtl === ctl) sliceCtl = null;
    if (!sliceCtl) setSliceRunning(false);   // a newer slice may already be running
  }
}
function overlaps(a, b) { return a.x < b.x + b.w && b.x < a.x + a.w && a.y < b.y + b.h && b.y < a.y + a.h; }
document.getElementById('btnSlice').onclick = () => sliceRooms();

// Move tool: dragging a room's edge (or corner) moves that cut, dragging inside a room moves the whole
// box; either way the room is re-checked on release. Anywhere else it pans (when zoomed in).
let roomDrag = null;
function roomHit(e) {
  const edge = roomEdgeAt(e);
  if (edge) return edge;
  const [fx, fy] = canvasCellF(e);
  const r = liveRooms().find(r => fx >= r.x && fy >= r.y && fx < r.x + r.w && fy < r.y + r.h);
  return r ? { room: r, sides: null } : null;
}
function startRoomDrag(e) {
  const hit = roomHit(e);
  if (!hit) return false;
  const [fx, fy] = canvasCellF(e);
  roomDrag = { room: hit.room, orig: { ...hit.room }, sides: hit.sides || [], move: !hit.sides, sx: fx, sy: fy, base: editorSnapshot() };
  return true;
}
function canvasCellF(e) {
  const c = lockCanvas, r = c.getBoundingClientRect(), px = Number(c.dataset.px || 14);
  return [(e.clientX - r.left - c.clientLeft) * (c.width / (c.clientWidth || r.width)) / px,
          (e.clientY - r.top - c.clientTop) * (c.height / (c.clientHeight || r.height)) / px];
}
function roomEdgeAt(e) {
  const [fx, fy] = canvasCellF(e), t = 0.35;
  let best = null, bestD = t;
  for (const r of liveRooms()) {
    if (fx < r.x - t || fx > r.x + r.w + t || fy < r.y - t || fy > r.y + r.h + t) continue;
    const d = { l: Math.abs(fx - r.x), r: Math.abs(fx - (r.x + r.w)), t: Math.abs(fy - r.y), b: Math.abs(fy - (r.y + r.h)) };
    const sides = Object.keys(d).filter(k => d[k] < t);
    if (!sides.length) continue;
    const m = Math.min(...sides.map(k => d[k]));
    if (m < bestD || !best) { best = { room: r, sides: sides.filter(k => !(k === 'r' && sides.includes('l')) && !(k === 'b' && sides.includes('t'))) }; bestD = m; }
  }
  return best;
}
function edgeCursor(sides) {
  const h = sides.includes('l') || sides.includes('r'), v = sides.includes('t') || sides.includes('b');
  if (h && v) return (sides.includes('l') === sides.includes('t')) ? 'nwse-resize' : 'nesw-resize';
  return h ? 'ew-resize' : 'ns-resize';
}
function dragRoomEdge(e) {
  const d = roomDrag, b = currentBmp, [fx, fy] = canvasCellF(e);
  const minSide = Math.max(3, Number(document.getElementById('selN').value) || 3);
  const o = d.orig;
  let x0 = o.x, y0 = o.y, x1 = o.x + o.w, y1 = o.y + o.h;
  const gx = Math.round(fx), gy = Math.round(fy);
  if (d.move) {
    // Alt+drag inside a room moves the whole box, kept inside the canvas.
    const dx = Math.max(-o.x, Math.min(b.width - o.x - o.w, Math.round(fx - d.sx)));
    const dy = Math.max(-o.y, Math.min(b.height - o.y - o.h, Math.round(fy - d.sy)));
    x0 += dx; x1 += dx; y0 += dy; y1 += dy;
  } else {
  if (d.sides.includes('l')) x0 = Math.max(0, Math.min(gx, x1 - minSide));
  if (d.sides.includes('r')) x1 = Math.min(b.width, Math.max(gx, x0 + minSide));
  if (d.sides.includes('t')) y0 = Math.max(0, Math.min(gy, y1 - minSide));
  if (d.sides.includes('b')) y1 = Math.min(b.height, Math.max(gy, y0 + minSide));
  }
  const next = { x: x0, y: y0, w: x1 - x0, h: y1 - y0 };
  const cur = d.room;
  if (next.x === cur.x && next.y === cur.y && next.w === cur.w && next.h === cur.h) return;
  if (b.rooms.some(r => r !== cur && overlaps(r, next))) return;   // cuts stop at the neighbor's edge
  const moved = { ...cur, ...next, pass: null, risky: false, dead: [], manual: true, pending: true };
  moved.px = roomCrop(moved);
  b.rooms = b.rooms.map(r => r === cur ? moved : r);
  d.room = moved;
  drawLockEditor();
}

// What compile sends. Parents are scored against the input, so a blank input would just win as itself:
// when the canvas is one color, parent 1 becomes the input and the rest are spliced into it.
function compileInputs() {
  const parents = (currentBmp.parents || []).map(parentPixels), px = currentBmp.pixels;
  if (parents.length && px.every(v => v === px[0])) return { pixels: parents[0], parents: parents.slice(1) };
  return { pixels: px, parents };
}
document.getElementById('btnKeepParent').onclick = keepParent;

function renderSwatches() {
  const box = document.getElementById('swatches');
  box.innerHTML = '';
  if (!currentBmp) return;
  const dp = displayPalette(currentBmp.palette);
  currentBmp.palette.forEach((c, i) => {
    const sw = document.createElement('button');
    sw.type = 'button';
    sw.className = 'swatch' + (brushMode !== 'lock' && i === brushColor ? ' is-on' : '');
    const clear = c.length > 3 && c[3] < 128;
    sw.style.setProperty('--sw', clear
      ? 'conic-gradient(var(--deep-navy) 25%, var(--bg) 0 50%, var(--deep-navy) 0 75%, var(--bg) 0)'
      : `rgb(${dp[i][0]},${dp[i][1]},${dp[i][2]})`);
    sw.title = colorLabel(c, i);
    sw.setAttribute('aria-label', 'paint with ' + colorLabel(c, i));
    sw.setAttribute('aria-pressed', brushMode !== 'lock' && i === brushColor ? 'true' : 'false');
    sw.title = colorLabel(c, i) + ' (double-click to change, right-click to remove)';
    sw.onclick = () => {
      brushColor = i;
      if (brushMode === 'select' && sel) fillSelection(i);
      if (brushMode === 'lock') setBrushMode('paint'); else renderSwatches();
    };
    sw.ondblclick = () => pickColor(i);
    sw.oncontextmenu = e => { e.preventDefault(); removeColor(i); };
    box.appendChild(sw);
  });
  if (currentBmp.palette.length < 16) {
    const add = document.createElement('button');
    add.type = 'button';
    add.className = 'swatch add';
    add.textContent = '+';
    add.title = 'add a color';
    add.setAttribute('aria-label', 'Add a color');
    add.onclick = () => pickColor(currentBmp.palette.length);
    box.appendChild(add);
  }
}

// Right-click a swatch: drop a color nothing on the canvas (or in the sample it started from) uses.
function removeColor(k) {
  const b = currentBmp;
  if (b.palette.length <= 2) { setStatus('a sample needs at least 2 colors.', true); return; }
  if (k === (b.bgColor ?? 0)) { setStatus("that's the background color, so it stays.", true); return; }
  if (b.pixels.includes(k) || (b.sourcePixels && b.sourcePixels.includes(k)) || (b.parents || []).some(ov => ov.includes(k))) { setStatus('that color is still used on the canvas.', true); return; }
  pushUndo(editorSnapshot());
  const shift = v => v > k ? v - 1 : v;
  b.palette = b.palette.filter((_, j) => j !== k);
  b.pixels = b.pixels.map(shift);
  if (b.sourcePixels) b.sourcePixels = b.sourcePixels.map(shift);
  if (b.parents) b.parents = b.parents.map(ov => ov.map(shift));
  b.bgColor = shift(b.bgColor ?? 0);
  if (brushColor === k) brushColor = b.palette.findIndex((_, j) => j !== b.bgColor);
  else brushColor = shift(brushColor);
  setColorOptions(b.palette, true);
  document.getElementById('selBg').value = String(b.bgColor);
  setStatus('');
  renderSwatches();
  drawLockEditor();
  scheduleJunctionCheck();
}

// Palette edits change the real palette (what compiles and exports), as one undo step each.
// idx == palette.length adds a color.
function pickColor(idx) {
  const inp = document.getElementById('colorPick');
  const cur = currentBmp.palette[idx];
  const hex = v => v.toString(16).padStart(2, '0');
  inp.value = cur ? '#' + hex(cur[0]) + hex(cur[1]) + hex(cur[2]) : '#c8643c';
  inp.onchange = () => {
    const v = inp.value, rgbNew = [parseInt(v.slice(1, 3), 16), parseInt(v.slice(3, 5), 16), parseInt(v.slice(5, 7), 16)];
    if (currentBmp.palette.some((c, j) => j !== idx && c.length < 4 && c[0] === rgbNew[0] && c[1] === rgbNew[1] && c[2] === rgbNew[2])) {
      setStatus('that color is already in the palette.', true);
      return;
    }
    pushUndo(editorSnapshot());
    const pal = currentBmp.palette.slice();
    pal[idx] = rgbNew;
    currentBmp.palette = pal;
    brushColor = idx;
    setColorOptions(pal, false);
    if (brushMode === 'lock') setBrushMode('paint'); else renderSwatches();
    drawLockEditor();
    scheduleJunctionCheck();
  };
  inp.click();
}

function setBrushMode(mode) {
  brushMode = mode;
  for (const [id, m] of [['btnModeLock', 'lock'], ['btnModePaint', 'paint'], ['btnModeLine', 'line'], ['btnModeFill', 'fill'], ['btnModeSelect', 'select'], ['btnModeMove', 'move']]) {
    const b = document.getElementById(id);
    b.classList.toggle('active-toggle', m === mode);
    b.setAttribute('aria-pressed', m === mode ? 'true' : 'false');
  }
  // A box survives into fill mode, so you can select an area and then bucket it.
  if (mode !== 'select' && mode !== 'fill' && sel) { sel = null; drawLockEditor(); }
  document.getElementById('btnBrushSize').disabled = mode === 'select' || mode === 'fill' || mode === 'move';
  document.getElementById('lockCanvas').style.cursor = '';
  renderSwatches();
}
document.getElementById('btnModeLock').onclick = () => setBrushMode('lock');
document.getElementById('btnModePaint').onclick = () => setBrushMode('paint');
document.getElementById('btnModeSelect').onclick = () => setBrushMode('select');
document.getElementById('btnModeFill').onclick = () => setBrushMode('fill');
document.getElementById('btnModeLine').onclick = () => setBrushMode('line');
document.getElementById('btnModeMove').onclick = () => setBrushMode('move');

// Bucket: 4-connected flood of the clicked color, as one undo step.
// With a selection box, the flood stays inside it.
function floodFill(start, color) {
  const px = currentBmp.pixels, from = px[start], w = currentBmp.width, h = currentBmp.height;
  if (from === color) return;
  const r = selRect() || { x: 0, y: 0, w, h };
  pushUndo(editorSnapshot());
  const stack = [start];
  px[start] = color;
  while (stack.length) {
    const i = stack.pop(), x = i % w, y = (i - x) / w;
    for (const j of [x > r.x ? i - 1 : -1, x < r.x + r.w - 1 ? i + 1 : -1, y > r.y ? i - w : -1, y < r.y + r.h - 1 ? i + w : -1])
      if (j >= 0 && px[j] === from) { px[j] = color; stack.push(j); }
  }
  drawLockEditor();
  scheduleJunctionCheck();
}

// ---- canvas size ----------------------------------------------------------------------------------
function resizeCanvas(w, h) {
  const b = currentBmp;
  w = Math.max(3, Math.min(128, Math.round(w) || 0)); h = Math.max(3, Math.min(128, Math.round(h) || 0));
  if (w === b.width && h === b.height) return;
  pushUndo(editorSnapshot());
  const bg = b.bgColor ?? 0;
  const fit = (arr, fill) => {
    const out = new Array(w * h).fill(fill);
    for (let y = 0; y < Math.min(h, b.height); y++)
      for (let x = 0; x < Math.min(w, b.width); x++) out[y * w + x] = arr[y * b.width + x];
    return out;
  };
  const pixels = fit(b.pixels, bg), source = b.sourcePixels ? fit(b.sourcePixels, bg) : pixels.slice();
  lockMask = fit(lockMask, false);
  const parents = (b.parents || []).map(ov => fit(ov, -1)).filter(ov => ov.some(v => v >= 0));
  Object.assign(b, { width: w, height: h, pixels, sourcePixels: source, parents });
  sel = null; lastEndIdx = -1; junctions = null; zoom = 1;
  drawLockEditor();
  scheduleJunctionCheck();
}
function syncSizePanel() {
  if (!currentBmp) return;
  document.getElementById('inCanvasW').value = currentBmp.width;
  document.getElementById('inCanvasH').value = currentBmp.height;
}
document.getElementById('btnCanvasSize').onclick = () => {
  const panel = document.getElementById('sizePanel'), open = panel.style.display === 'none';
  panel.style.display = open ? 'flex' : 'none';
  document.getElementById('btnCanvasSize').setAttribute('aria-expanded', String(open));
  document.getElementById('btnCanvasSize').classList.toggle('is-on', open);
  syncSizePanel();
};
const applySize = () => resizeCanvas(Number(document.getElementById('inCanvasW').value), Number(document.getElementById('inCanvasH').value));
document.getElementById('btnApplySize').onclick = applySize;
for (const id of ['inCanvasW', 'inCanvasH']) document.getElementById(id).addEventListener('keydown', e => { if (e.key === 'Enter') applySize(); });

// ---- number steppers -----------------------------------------------------------------------------
// Wraps every number input with two theme-colored step buttons (hold to repeat). The input itself
// still owns the value, min, max and step.
function enhanceNumberInputs() {
  const chev = d => `<svg viewBox="0 0 10 6" width="8" height="5" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round"><path d="${d}"/></svg>`;
  for (const inp of document.querySelectorAll('input[type=number]')) {
    if (inp.parentElement.classList.contains('num')) continue;
    const wrap = document.createElement('span');
    wrap.className = 'num';
    inp.parentNode.insertBefore(wrap, inp);
    wrap.appendChild(inp);
    const steps = document.createElement('span');
    steps.className = 'num-steps';
    for (const [dir, path, label] of [[1, 'M1 5 5 1l4 4', 'increase'], [-1, 'M1 1l4 4 4-4', 'decrease']]) {
      const b = document.createElement('button');
      b.type = 'button'; b.tabIndex = -1; b.innerHTML = chev(path);
      b.setAttribute('aria-label', `${label} ${inp.id}`);
      let timer = null;
      const step = () => {
        dir > 0 ? inp.stepUp() : inp.stepDown();
        inp.dispatchEvent(new Event('input', { bubbles: true }));
        inp.dispatchEvent(new Event('change', { bubbles: true }));
      };
      const stop = () => { clearTimeout(timer); clearInterval(timer); timer = null; };
      b.onmousedown = e => { e.preventDefault(); step(); timer = setTimeout(() => { timer = setInterval(step, 60); }, 350); };
      b.onmouseup = b.onmouseleave = stop;
      steps.appendChild(b);
    }
    wrap.appendChild(steps);
  }
}
enhanceNumberInputs();

// ---- wrap preview ---------------------------------------------------------------------------------
// With periodic input the solver reads the sample as a tile; this shows it 3x3 so the seams are visible.
function drawTilePreview() {
  const wrap = document.getElementById('tileWrap');
  const show = tilePreview && currentBmp && document.getElementById('chkPerIn').checked;
  wrap.style.display = show ? 'block' : 'none';
  if (!show) return;
  const b = currentBmp, dp = displayPalette(b.palette);
  const tile = document.createElement('canvas');
  tile.width = b.width; tile.height = b.height;
  const tctx = tile.getContext('2d'), img = tctx.createImageData(b.width, b.height);
  for (let i = 0; i < b.pixels.length; i++) {
    const o = b.palette[b.pixels[i]], c = o && o.length > 3 && o[3] < 128 ? [4, 11, 16] : (dp[b.pixels[i]] || [255, 0, 255]);
    img.data[i * 4] = c[0]; img.data[i * 4 + 1] = c[1]; img.data[i * 4 + 2] = c[2]; img.data[i * 4 + 3] = 255;
  }
  tctx.putImageData(img, 0, 0);
  const avail = Math.max(120, wrap.clientWidth - 2);
  const scale = Math.max(1, Math.min(12, Math.floor(avail / (3 * b.width)), Math.floor(Math.max(240, window.innerHeight * 0.6) / (3 * b.height))));
  const c = document.getElementById('tileCanvas');
  c.width = b.width * 3 * scale; c.height = b.height * 3 * scale;
  const ctx = c.getContext('2d');
  ctx.imageSmoothingEnabled = false;
  for (let ty = 0; ty < 3; ty++) for (let tx = 0; tx < 3; tx++)
    ctx.drawImage(tile, tx * b.width * scale, ty * b.height * scale, b.width * scale, b.height * scale);
  ctx.globalAlpha = 0.45;   // dim the copies so the real tile in the middle stands out
  ctx.fillStyle = '#020608';
  for (let ty = 0; ty < 3; ty++) for (let tx = 0; tx < 3; tx++)
    if (tx !== 1 || ty !== 1) ctx.fillRect(tx * b.width * scale, ty * b.height * scale, b.width * scale, b.height * scale);
  ctx.globalAlpha = 1;
}
document.getElementById('btnTilePreview').onclick = () => {
  tilePreview = !tilePreview;
  const btn = document.getElementById('btnTilePreview');
  btn.classList.toggle('is-on', tilePreview);
  btn.setAttribute('aria-pressed', String(tilePreview));
  btn.title = `wrap preview: ${tilePreview ? 'on' : 'off'}`;
  drawTilePreview();
};
document.getElementById('chkPerIn').addEventListener('change', drawTilePreview);

function setBrushSize(n) {
  brushSize = Math.max(1, Math.min(3, n));
  const b = document.getElementById('btnBrushSize');
  const side = 4 + brushSize * 4, o = (24 - side) / 2;
  b.innerHTML = `<svg viewBox="0 0 24 24" width="14" height="14" style="display:block"><rect x="${o}" y="${o}" width="${side}" height="${side}" rx="1.2" fill="currentColor"/></svg>`;
  b.title = `brush size ${brushSize} ([ and ])`;
  b.setAttribute('aria-label', `Brush size ${brushSize}`);
}
document.getElementById('btnBrushSize').onclick = () => setBrushSize(brushSize % 3 + 1);
setBrushSize(1);

// ---- select tool ----------------------------------------------------------------------------------
function selRect() {
  return sel && { x: Math.min(sel.x0, sel.x1), y: Math.min(sel.y0, sel.y1), w: Math.abs(sel.x1 - sel.x0) + 1, h: Math.abs(sel.y1 - sel.y0) + 1 };
}
function editSelection(fn) {   // one undo step for a whole-box edit; fn returns true if it changed anything
  const snap = editorSnapshot();
  if (!fn(selRect())) return;
  pushUndo(snap);
  drawLockEditor();
  scheduleJunctionCheck();
}
function fillSelection(color) {
  editSelection(r => {
    let changed = false;
    for (let y = r.y; y < r.y + r.h; y++)
      for (let x = r.x; x < r.x + r.w; x++) {
        const i = y * currentBmp.width + x;
        if (currentBmp.pixels[i] !== color) { currentBmp.pixels[i] = color; changed = true; }
      }
    return changed;
  });
}
function copySelection() {
  const r = selRect(), w = currentBmp.width, px = [];
  for (let y = r.y; y < r.y + r.h; y++) for (let x = r.x; x < r.x + r.w; x++) px.push(currentBmp.pixels[y * w + x]);
  clipboard = { w: r.w, h: r.h, pixels: px };
}
// Pastes at the box's top-left corner (click a cell to choose where), clipped to the canvas.
function pasteClipboard() {
  if (!clipboard || clipboard.pixels.some(v => v >= currentBmp.palette.length)) return;
  const r = sel ? selRect() : { x: 0, y: 0 };
  const W = currentBmp.width, H = currentBmp.height;
  sel = { x0: r.x, y0: r.y, x1: Math.min(W, r.x + clipboard.w) - 1, y1: Math.min(H, r.y + clipboard.h) - 1 };
  editSelection(() => {
    let changed = false;
    for (let y = 0; y < clipboard.h && r.y + y < H; y++)
      for (let x = 0; x < clipboard.w && r.x + x < W; x++) {
        const i = (r.y + y) * W + r.x + x, v = clipboard.pixels[y * clipboard.w + x];
        if (currentBmp.pixels[i] !== v) { currentBmp.pixels[i] = v; changed = true; }
      }
    return changed;
  });
  drawLockEditor();
}
// L: lock the box, or unlock it when it's already all locked.
function toggleLockSelection() {
  editSelection(r => {
    let all = true;
    for (let y = r.y; y < r.y + r.h; y++) for (let x = r.x; x < r.x + r.w; x++) all = all && lockMask[y * currentBmp.width + x];
    for (let y = r.y; y < r.y + r.h; y++) for (let x = r.x; x < r.x + r.w; x++) lockMask[y * currentBmp.width + x] = !all;
    return true;
  });
}
// Moving: the boxed pixels float with the mouse over the picture as it was when the drag began; the
// spot they left becomes background.
function moveSelectionPreview(dx, dy) {
  const d = selDrag, W = currentBmp.width, H = currentBmp.height, r = d.rect, bg = currentBmp.bgColor ?? 0;
  const px = d.base.pixels.slice();
  for (let y = r.y; y < r.y + r.h; y++) for (let x = r.x; x < r.x + r.w; x++) px[y * W + x] = bg;
  for (let y = 0; y < r.h; y++)
    for (let x = 0; x < r.w; x++) {
      const tx = r.x + x + dx, ty = r.y + y + dy;
      if (tx >= 0 && ty >= 0 && tx < W && ty < H) px[ty * W + tx] = d.base.pixels[(r.y + y) * W + r.x + x];
    }
  currentBmp.pixels = px;
  const x0 = Math.max(0, r.x + dx), y0 = Math.max(0, r.y + dy);
  const x1 = Math.min(W - 1, r.x + dx + r.w - 1), y1 = Math.min(H - 1, r.y + dy + r.h - 1);
  sel = x0 <= x1 && y0 <= y1 ? { x0, y0, x1, y1 } : null;
}

// ---- undo / redo --------------------------------------------------------------------------------
// Palette, size and source are replaced (never mutated) by edits, so keeping references is enough.
function editorSnapshot() {
  const b = currentBmp;
  return { bmp: b, pixels: b.pixels.slice(), lock: lockMask.slice(), palette: b.palette, width: b.width, height: b.height, source: b.sourcePixels, bg: b.bgColor, parents: b.parents, rooms: b.rooms || [] };
}
function restoreSnapshot(s) {
  const paletteChanged = s.bmp !== currentBmp || s.palette !== currentBmp.palette;
  if (s.bmp !== currentBmp || s.width !== currentBmp.width || s.height !== currentBmp.height) { sel = null; lastEndIdx = -1; zoom = 1; }
  currentBmp = s.bmp;
  Object.assign(currentBmp, { pixels: s.pixels, palette: s.palette, width: s.width, height: s.height, sourcePixels: s.source, bgColor: s.bg, parents: s.parents, rooms: s.rooms || [] });
  lockMask = s.lock;
  if (paletteChanged) setColorOptions(currentBmp.palette);
  document.getElementById('selBg').value = String(currentBmp.bgColor ?? 0);
  if (brushColor >= currentBmp.palette.length) brushColor = 0;
  renderSwatches();
  drawLockEditor();
  scheduleJunctionCheck();
}
function pushUndo(s) {
  undoStack.push(s);
  if (undoStack.length > 200) undoStack.shift();
  redoStack = [];
  syncUndoButtons();
}
function undo() {
  if (!undoStack.length || !currentBmp) return false;
  stopSlice();   // a running slice is the newest step: undo stops it and takes its rooms back
  redoStack.push(editorSnapshot());
  restoreSnapshot(undoStack.pop());
  syncUndoButtons();
  return true;
}
function redo() {
  if (!redoStack.length || !currentBmp) return false;
  stopSlice();
  undoStack.push(editorSnapshot());
  restoreSnapshot(redoStack.pop());
  syncUndoButtons();
  return true;
}
function syncUndoButtons() {
  document.getElementById('btnUndo').disabled = !undoStack.length;
  document.getElementById('btnRedo').disabled = !redoStack.length;
}
document.getElementById('btnUndo').onclick = undo;
document.getElementById('btnRedo').onclick = redo;
document.addEventListener('keydown', e => {
  const t = e.target;
  if (!currentBmp || e.altKey || (t && (t.tagName === 'INPUT' || t.tagName === 'TEXTAREA' || t.tagName === 'SELECT' || t.isContentEditable))) return;
  const k = e.key.toLowerCase(), mod = e.ctrlKey || e.metaKey;
  if (mod && k === 'z' && !e.shiftKey) { if (undo()) e.preventDefault(); return; }
  if (mod && (k === 'y' || (k === 'z' && e.shiftKey))) { if (redo()) e.preventDefault(); return; }
  if (!mod && (k === '[' || k === ']')) { setBrushSize(brushSize + (k === ']' ? 1 : -1)); e.preventDefault(); return; }
  if (brushMode !== 'select' || selDrag) return;
  const W = currentBmp.width, H = currentBmp.height;
  if (mod && k === 'a') { sel = { x0: 0, y0: 0, x1: W - 1, y1: H - 1 }; drawLockEditor(); e.preventDefault(); return; }
  if (mod && k === 'v' && clipboard) { pasteClipboard(); e.preventDefault(); return; }
  if (!sel) return;
  if (mod && (k === 'c' || k === 'x')) {
    copySelection();
    if (k === 'x') fillSelection(currentBmp.bgColor ?? 0);
    e.preventDefault();
  } else if (!mod && (k === 'delete' || k === 'backspace')) { fillSelection(currentBmp.bgColor ?? 0); e.preventDefault(); }
  else if (!mod && k === 'l') { toggleLockSelection(); e.preventDefault(); }
  else if (!mod && k === 'escape') { sel = null; drawLockEditor(); e.preventDefault(); }
});

// ---- live 3x3 junction check ----------------------------------------------------------------------
// One request in flight; edits made meanwhile coalesce into a single re-check (~2 ms for 128x128).
let jcBusy = false, jcDirty = false;
function scheduleJunctionCheck() {
  jcDirty = true;
  if (!jcBusy) runJunctionCheck();
}
async function runJunctionCheck() {
  jcBusy = true;
  try {
    while (jcDirty && currentBmp) {
      jcDirty = false;
      const bmp = currentBmp;
      const payload = {
        width: bmp.width, height: bmp.height, pixels: bmp.pixels.slice(), colorCount: bmp.palette.length,
        symmetry: Number(document.getElementById('selSym').value),
        periodicInput: document.getElementById('chkPerIn').checked,
        patternSize: Number(document.getElementById('selN').value)
      };
      let res = null;
      try {
        const d = await (await postApi('/api/junctions', JSON.stringify(payload))).json();
        if (!d.error) res = d;
      } catch { }
      if (jcDirty || bmp !== currentBmp) continue;
      junctions = res && { dead: new Map(res.dead.map((c, k) => [c, res.round[k]])), seam: new Set(res.seam) };
      drawLockEditor();
    }
  } finally { jcBusy = false; }
}
document.getElementById('selSym').addEventListener('change', scheduleJunctionCheck);
document.getElementById('chkPerIn').addEventListener('change', scheduleJunctionCheck);
document.getElementById('selN').addEventListener('change', scheduleJunctionCheck);

function canvasPixelFromEvent(e) {
  const c = document.getElementById('lockCanvas');
  const r = c.getBoundingClientRect();
  const px = Number(c.dataset.px || 14);
  const x = Math.floor((e.clientX - r.left - c.clientLeft) * (c.width / (c.clientWidth || r.width)) / px);
  const y = Math.floor((e.clientY - r.top - c.clientTop) * (c.height / (c.clientHeight || r.height)) / px);
  if (!currentBmp || x < 0 || y < 0 || x >= currentBmp.width || y >= currentBmp.height) return -1;
  return y * currentBmp.width + x;
}

// Applies the brush to one cell. The stroke's undo snapshot is pushed on its first real change, so a
// click that changes nothing leaves no empty step behind.
function brushAt(i) {
  if (brushSize === 1) return brushCell(i);
  const w = currentBmp.width, h = currentBmp.height, cx = i % w, cy = Math.floor(i / w), lo = -Math.floor((brushSize - 1) / 2);
  let changed = false;
  for (let y = cy + lo; y < cy + lo + brushSize; y++)
    for (let x = cx + lo; x < cx + lo + brushSize; x++)
      if (x >= 0 && y >= 0 && x < w && y < h) changed = brushCell(y * w + x) || changed;
  return changed;
}
function brushCell(i) {
  if (brushMode !== 'lock') {
    if (currentBmp.pixels[i] === brushColor) return false;
    if (strokeSnap) { pushUndo(strokeSnap); strokeSnap = null; }
    currentBmp.pixels[i] = brushColor;
  } else {
    if (lockMask[i] === paintVal) return false;
    if (strokeSnap) { pushUndo(strokeSnap); strokeSnap = null; }
    lockMask[i] = paintVal;
  }
  return true;
}
// A fast drag skips cells between mouse events; walk the line between them so strokes stay solid.
function brushLine(from, to) {
  const w = currentBmp.width;
  let x0 = from % w, y0 = Math.floor(from / w);
  const x1 = to % w, y1 = Math.floor(to / w);
  const dx = Math.abs(x1 - x0), dy = -Math.abs(y1 - y0), sx = x0 < x1 ? 1 : -1, sy = y0 < y1 ? 1 : -1;
  let err = dx + dy, changed = false;
  while (true) {
    changed = brushAt(y0 * w + x0) || changed;
    if (x0 === x1 && y0 === y1) break;
    const e2 = 2 * err;
    if (e2 >= dy) { err += dy; x0 += sx; }
    if (e2 <= dx) { err += dx; y0 += sy; }
  }
  return changed;
}
function afterBrush() {
  drawLockEditor();
  if (brushMode !== 'lock') scheduleJunctionCheck();
}

const lockCanvas = document.getElementById('lockCanvas');
function cellXY(i) { return [i % currentBmp.width, Math.floor(i / currentBmp.width)]; }
function insideSel(x, y) { const r = selRect(); return r && x >= r.x && y >= r.y && x < r.x + r.w && y < r.y + r.h; }
lockCanvas.onmousedown = e => {
  const i = canvasPixelFromEvent(e);
  if (i < 0 || e.button !== 0) return;
  e.preventDefault();
  if (brushMode === 'move') { startRoomDrag(e); return; }
  if (brushMode === 'select') {
    const [x, y] = cellXY(i);
    if (insideSel(x, y) && !e.shiftKey) selDrag = { move: true, sx: x, sy: y, rect: selRect(), base: editorSnapshot(), moved: false };
    else { sel = { x0: x, y0: y, x1: x, y1: y }; selDrag = { move: false }; drawLockEditor(); }
    return;
  }
  if ((brushMode === 'paint' || brushMode === 'fill') && e.altKey) {   // eyedropper
    brushColor = currentBmp.pixels[i];
    renderSwatches();
    return;
  }
  if (brushMode === 'fill') {
    const [fx, fy] = cellXY(i);
    if (sel && !insideSel(fx, fy)) { sel = null; drawLockEditor(); }   // clicking outside the box drops it
    floodFill(i, brushColor);
    return;
  }
  if (brushMode === 'line') { lineStart = i; lineEnd = i; drawLinePreview(i); return; }
  if (e.shiftKey && lastEndIdx >= 0 && lastEndIdx < currentBmp.pixels.length) {   // straight line from the last stroke
    strokeSnap = editorSnapshot();
    paintVal = true;
    const changed = brushLine(lastEndIdx, i);
    strokeSnap = null;
    lastEndIdx = i;
    if (changed) afterBrush();
    return;
  }
  painting = true;
  strokeSnap = editorSnapshot();
  paintVal = !lockMask[i];
  lastBrushIdx = i;
  if (brushAt(i)) afterBrush();
};
// Hover outline of what a click would touch: the brush square, or one cell for fill.
function drawCursor(i) {
  const cur = document.getElementById('cursorCanvas'), ctx = cur.getContext('2d');
  ctx.clearRect(0, 0, cur.width, cur.height);
  if (i < 0 || !currentBmp || brushMode === 'select' || brushMode === 'move') return;
  const px = Number(lockCanvas.dataset.px || 14), w = currentBmp.width, h = currentBmp.height;
  const n = brushMode === 'fill' ? 1 : brushSize, lo = -Math.floor((n - 1) / 2);
  const x0 = Math.max(0, i % w + lo), y0 = Math.max(0, Math.floor(i / w) + lo);
  const x1 = Math.min(w, i % w + lo + n), y1 = Math.min(h, Math.floor(i / w) + lo + n);
  ctx.lineWidth = 2; ctx.strokeStyle = 'rgba(2,6,8,0.85)';
  ctx.strokeRect(x0 * px + 1, y0 * px + 1, (x1 - x0) * px - 2, (y1 - y0) * px - 2);
  ctx.lineWidth = 1; ctx.strokeStyle = 'rgba(234,225,202,0.9)';
  ctx.strokeRect(x0 * px + 1.5, y0 * px + 1.5, (x1 - x0) * px - 3, (y1 - y0) * px - 3);
}
// Line tool: while dragging, the cells the line will cover show in the brush color over the canvas.
function lineCells(from, to) {
  const w = currentBmp.width, h = currentBmp.height, out = new Set(), lo = -Math.floor((brushSize - 1) / 2);
  let x0 = from % w, y0 = Math.floor(from / w);
  const x1 = to % w, y1 = Math.floor(to / w);
  const dx = Math.abs(x1 - x0), dy = -Math.abs(y1 - y0), sx = x0 < x1 ? 1 : -1, sy = y0 < y1 ? 1 : -1;
  let err = dx + dy;
  while (true) {
    for (let y = y0 + lo; y < y0 + lo + brushSize; y++)
      for (let x = x0 + lo; x < x0 + lo + brushSize; x++)
        if (x >= 0 && y >= 0 && x < w && y < h) out.add(y * w + x);
    if (x0 === x1 && y0 === y1) break;
    const e2 = 2 * err;
    if (e2 >= dy) { err += dy; x0 += sx; }
    if (e2 <= dx) { err += dx; y0 += sy; }
  }
  return out;
}
function drawLinePreview(to) {
  const cur = document.getElementById('cursorCanvas'), ctx = cur.getContext('2d');
  ctx.clearRect(0, 0, cur.width, cur.height);
  const px = Number(lockCanvas.dataset.px || 14), w = currentBmp.width;
  ctx.globalAlpha = 0.8;
  ctx.fillStyle = rgb(currentBmp.palette, brushColor);
  for (const i of lineCells(lineStart, to)) ctx.fillRect((i % w) * px, Math.floor(i / w) * px, px, px);
  ctx.globalAlpha = 1;
}
let lastPointer = null;   // last pointer spot over the canvas, so the outline can follow a pan or zoom
function refreshCursor() {
  if (!lastPointer || (brushMode === 'line' && lineStart >= 0)) return;
  drawCursor(canvasPixelFromEvent(lastPointer));
}
lockCanvas.addEventListener('mouseleave', () => { lastPointer = null; });
document.getElementById('canvasView').addEventListener('scroll', refreshCursor);
lockCanvas.addEventListener('mousemove', e => {
  lastPointer = { clientX: e.clientX, clientY: e.clientY };
  const i = canvasPixelFromEvent(e);
  if (brushMode === 'line' && lineStart >= 0) { if (i >= 0) { lineEnd = i; drawLinePreview(i); } }
  else drawCursor(i);
});
lockCanvas.addEventListener('mouseleave', () => drawCursor(-1));
// ---- zoom & pan -----------------------------------------------------------------------------------
// Wheel zooms around the cell under the pointer; middle-drag or space+drag pans; 0 goes back to fit.
// Fixed wheel steps (like aseprite) so the readout lands on round numbers; setZoom still caps at the max.
const ZOOM_STEPS = [1, 1.5, 2, 3, 4, 6, 8, 12, 16, 24, 32];
function nextZoomStep(dir) {
  if (dir > 0) return ZOOM_STEPS.find(z => z > zoom + 0.01) ?? zoom;
  return [...ZOOM_STEPS].reverse().find(z => z < zoom - 0.01) ?? 1;
}
function setZoom(z, clientX, clientY) {
  if (!currentBmp) return;
  const view = document.getElementById('canvasView'), c = lockCanvas;
  const r = c.getBoundingClientRect(), oldPx = Number(c.dataset.px);
  const vr = view.getBoundingClientRect();
  if (clientX === undefined) { clientX = vr.left + vr.width / 2; clientY = vr.top + vr.height / 2; }
  const cx = (clientX - r.left - c.clientLeft) / oldPx, cy = (clientY - r.top - c.clientTop) / oldPx;   // cell coords under the pointer
  const base = Number(c.dataset.basePx), max = Number(c.dataset.maxPx);
  zoom = Math.max(1, Math.min(max / base, z));
  drawLockEditor();
  const px = Number(c.dataset.px), nv = view.getBoundingClientRect();   // the view itself resizes when zoom starts
  view.scrollLeft = cx * px - (clientX - nv.left - view.clientLeft);
  view.scrollTop = cy * px - (clientY - nv.top - view.clientTop);
  refreshCursor();
}
document.getElementById('canvasView').addEventListener('wheel', e => {
  if (!currentBmp) return;
  e.preventDefault();
  setZoom(nextZoomStep(e.deltaY < 0 ? 1 : -1), e.clientX, e.clientY);
}, { passive: false });
let spaceDown = false, pan = null;
document.addEventListener('keydown', e => {
  const t = e.target;
  if (t && (t.tagName === 'INPUT' || t.tagName === 'TEXTAREA' || t.tagName === 'SELECT' || t.isContentEditable)) return;
  if (e.code === 'Space' && zoom > 1) { spaceDown = true; e.preventDefault(); }
  if (e.key === '0' && !e.ctrlKey && !e.metaKey && zoom > 1) { setZoom(1); e.preventDefault(); }
});
document.addEventListener('keyup', e => { if (e.code === 'Space') spaceDown = false; });
document.getElementById('canvasView').addEventListener('mousedown', e => {
  const moveTool = e.button === 0 && brushMode === 'move' && !roomHit(e);
  if (zoom <= 1 || !(e.button === 1 || (e.button === 0 && spaceDown) || moveTool)) return;
  const view = document.getElementById('canvasView');
  pan = { x: e.clientX, y: e.clientY, sl: view.scrollLeft, st: view.scrollTop };
  view.classList.add('panning');
  e.preventDefault();
  e.stopImmediatePropagation();
}, true);
window.addEventListener('mousemove', e => {
  if (!pan) return;
  const view = document.getElementById('canvasView');
  view.scrollLeft = pan.sl - (e.clientX - pan.x);
  view.scrollTop = pan.st - (e.clientY - pan.y);
});
window.addEventListener('mouseup', () => { if (pan) { pan = null; document.getElementById('canvasView').classList.remove('panning'); } });

let resizeTimer = null;
window.addEventListener('resize', () => { clearTimeout(resizeTimer); resizeTimer = setTimeout(drawLockEditor, 80); });

lockCanvas.onmousemove = e => {
  if (brushMode === 'move') {
    if (roomDrag) { dragRoomEdge(e); return; }
    const hit = roomHit(e);
    lockCanvas.style.cursor = hit && hit.sides ? edgeCursor(hit.sides) : hit ? 'move' : zoom > 1 ? 'grab' : '';
    return;
  }
  if (brushMode === 'select') {
    const i = canvasPixelFromEvent(e);
    if (i < 0) return;
    const [x, y] = cellXY(i);
    if (!selDrag) { lockCanvas.style.cursor = insideSel(x, y) ? 'move' : ''; return; }
    if (selDrag.move) {
      const dx = x - selDrag.sx, dy = y - selDrag.sy;
      if (!dx && !dy && !selDrag.moved) return;
      selDrag.moved = true;
      moveSelectionPreview(dx, dy);
    } else { sel.x1 = x; sel.y1 = y; }
    drawLockEditor();
    return;
  }
  if (!painting) return;
  const i = canvasPixelFromEvent(e);
  if (i < 0) return;
  const changed = lastBrushIdx >= 0 ? brushLine(lastBrushIdx, i) : brushAt(i);
  lastBrushIdx = i;
  if (changed) afterBrush();
};
let lineEnd = -1;
window.onmouseup = () => {
  if (brushMode === 'line' && lineStart >= 0) {
    const end = lineEnd >= 0 ? lineEnd : lineStart;
    strokeSnap = editorSnapshot();
    let changed = false;
    for (const i of lineCells(lineStart, end)) changed = brushCell(i) || changed;
    strokeSnap = null;
    lineStart = -1; lineEnd = -1;
    lastEndIdx = end;
    drawCursor(-1);
    if (changed) afterBrush();
  }
  if (selDrag && selDrag.move && selDrag.moved) {
    const changed = selDrag.base.pixels.some((v, k) => v !== currentBmp.pixels[k]);
    if (changed) pushUndo(selDrag.base);
    scheduleJunctionCheck();
  }
  selDrag = null;
  if (roomDrag) {
    const d = roomDrag;
    roomDrag = null;
    if (d.room !== d.orig && d.room.pending) {
      pushUndo(d.base);
      sliceRooms({ box: { x: d.room.x, y: d.room.y, w: d.room.w, h: d.room.h }, noUndo: true });
    }
  }
  if (painting && lastBrushIdx >= 0) lastEndIdx = lastBrushIdx;
  painting = false; strokeSnap = null; lastBrushIdx = -1;
};
document.getElementById('btnClearLock').onclick = () => {
  if (!currentBmp || !lockMask.some(Boolean)) return;
  pushUndo(editorSnapshot());
  lockMask.fill(false);
  drawLockEditor();
};

function syncClosedBorder() {
  // dungeon maps default to a closed rock frame; other profiles default to open edges
  document.getElementById('chkClosed').checked = document.getElementById('selProfile').value === 'dungeon';
}
document.getElementById('selProfile').addEventListener('change', syncClosedBorder);
syncClosedBorder();

// Drag-and-drop PNG upload
const dz = document.getElementById('dropzone');
const fi = document.getElementById('fileInput');
dz.onclick = () => fi.click();
dz.ondragover = e => { e.preventDefault(); dz.classList.add('drag'); };
dz.ondragleave = () => dz.classList.remove('drag');
dz.ondrop = e => { e.preventDefault(); dz.classList.remove('drag'); if (e.dataTransfer.files[0]) uploadPng(e.dataTransfer.files[0]); };
fi.onchange = () => { if (fi.files[0]) uploadPng(fi.files[0]); };

async function uploadPng(file) {
  setStatus(`loading ${file.name}...`);
  const resp = await postApi(`/api/decode-png?name=${encodeURIComponent(file.name)}`, file);
  const data = await resp.json();
  if (data.error) { setStatus('error: ' + lcFirst(data.error), true); return; }
  loadBitmapIntoEditor(data);
  setStatus(`loaded ${data.name} (${data.width}×${data.height}, ${data.palette.length} colors)`);
}

let allSnippets = [];
let activeSnipCat = 'all';
const pickedSnips = new Set();

function renderSnipDrawer() {
  const tabsEl = document.getElementById('snipTabs');
  const gridEl = document.getElementById('snipGrid');
  const cats = ['all', 'clusters', 'corridors', 'pairs', 'chambers', 'rings'];
  const counts = { all: allSnippets.length };
  for (const s of allSnippets) counts[s.category] = (counts[s.category] || 0) + 1;

  tabsEl.innerHTML = '';
  for (const c of cats) {
    if (c !== 'all' && !counts[c]) continue;
    const b = document.createElement('button');
    b.className = activeSnipCat === c ? 'active' : '';
    b.textContent = `${c} (${counts[c] || 0})`;
    b.onclick = () => { activeSnipCat = c; renderSnipDrawer(); };
    tabsEl.appendChild(b);
  }

  const btnPack = document.getElementById('btnPackSnips');
  btnPack.textContent = `combine selected (${pickedSnips.size})`;
  btnPack.disabled = pickedSnips.size < 2;

  gridEl.innerHTML = '';
  const shown = activeSnipCat === 'all' ? allSnippets : allSnippets.filter(s => s.category === activeSnipCat);
  for (const s of shown) {
    const item = document.createElement('div');
    const isPicked = pickedSnips.has(s.name);
    item.className = 'snip-item' + (isPicked ? ' picked' : '');
    item.title = `${s.name} (${s.width}×${s.height}). click to load, + to combine.`;

    const cv = document.createElement('canvas');
    const sc = 3;
    cv.width = s.width * sc; cv.height = s.height * sc;
    const ctx = cv.getContext('2d');
    for (let y = 0; y < s.height; y++) {
      for (let x = 0; x < s.width; x++) {
        ctx.fillStyle = rgb(s.palette, s.pixels[y * s.width + x]);
        ctx.fillRect(x * sc, y * sc, sc, sc);
      }
    }
    item.appendChild(cv);

    const lbl = document.createElement('div');
    lbl.className = 'lbl';
    lbl.textContent = s.name.replace(/_\d+x\d+$/, '');
    item.appendChild(lbl);

    const pickBtn = document.createElement('button');
    pickBtn.className = 'snip-pick';
    pickBtn.textContent = isPicked ? '✓' : '+';
    pickBtn.onclick = e => {
      e.stopPropagation();
      if (pickedSnips.has(s.name)) pickedSnips.delete(s.name);
      else pickedSnips.add(s.name);
      renderSnipDrawer();
    };
    item.appendChild(pickBtn);

    item.onclick = e => {
      if (e.shiftKey || e.ctrlKey) {
        if (pickedSnips.has(s.name)) pickedSnips.delete(s.name);
        else pickedSnips.add(s.name);
        renderSnipDrawer();
      } else {
        loadBitmapIntoEditor(s);
        setStatus(`loaded ${s.name} (${s.width}×${s.height}). profile set to dungeon.`);
      }
    };
    gridEl.appendChild(item);
  }
}

function packSnippets(snips, packName) {
  if (!snips || snips.length === 0) return;
  if (snips.length === 1) { loadBitmapIntoEditor(snips[0]); return; }
  // Strip outer 1px black margin from each snippet, pack cleanly with 1px gutter & 1px outer border
  const trimmed = snips.map(s => {
    const iw = Math.max(1, s.width - 2), ih = Math.max(1, s.height - 2);
    const pix = new Array(iw * ih).fill(0);
    for (let y = 0; y < ih; y++)
      for (let x = 0; x < iw; x++)
        pix[y * iw + x] = s.pixels[(y + 1) * s.width + (x + 1)];
    return { name: s.name, w: iw, h: ih, pix };
  }).sort((a, b) => b.h - a.h);

  const totalArea = trimmed.reduce((acc, t) => acc + (t.w + 1) * (t.h + 1), 0);
  const maxW = Math.max(Math.ceil(Math.sqrt(totalArea * 1.15)), trimmed[0].w + 2);

  let cx = 1, cy = 1, rowH = 0, outW = 2, outH = 2;
  const placed = [];
  for (const t of trimmed) {
    if (cx > 1 && cx + t.w + 1 > maxW) {
      cy += rowH + 1;
      cx = 1;
      rowH = 0;
    }
    placed.push({ x: cx, y: cy, t });
    outW = Math.max(outW, cx + t.w + 1);
    rowH = Math.max(rowH, t.h);
    outH = Math.max(outH, cy + rowH + 1);
    cx += t.w + 1;
  }

  const outPix = new Array(outW * outH).fill(0);
  for (const p of placed) {
    for (let y = 0; y < p.t.h; y++)
      for (let x = 0; x < p.t.w; x++)
        outPix[(p.y + y) * outW + (p.x + x)] = p.t.pix[y * p.t.w + x];
  }

  const composite = {
    name: packName || `warren_mix_${snips.length}snips`,
    recommendedProfile: 'dungeon',
    recommendedSym: 8,
    recommendedGround: -1,
    recommendedPerIn: true,
    width: outW,
    height: outH,
    pixels: outPix,
    palette: snips[0].palette,
    bgColor: 0
  };
  loadBitmapIntoEditor(composite);
  setStatus(`combined ${snips.length} snippets into ${composite.name} (${outW}×${outH}).`);
}

document.getElementById('btnPackSnips').onclick = () => {
  const chosen = allSnippets.filter(s => pickedSnips.has(s.name));
  packSnippets(chosen, `warren_custom_${chosen.length}`);
};
document.getElementById('btnClearSnips').onclick = () => { pickedSnips.clear(); renderSnipDrawer(); };
document.getElementById('btnStarterMix').onclick = () => {
  const pickNames = ['cluster_03_mouse_22x22', 'cluster_01_20x13', 'corridor_01_13x13', 'ring_01_15x14'];
  const chosen = pickNames.map(n => allSnippets.find(s => s.name === n)).filter(Boolean);
  if (chosen.length > 0) {
    pickedSnips.clear();
    chosen.forEach(s => pickedSnips.add(s.name));
    renderSnipDrawer();
    packSnippets(chosen, 'warren_starter_mix');
  }
};

async function initExamples() {
  const [exResp, snResp] = await Promise.all([fetch('/api/examples'), fetch('/api/snippets')]);
  const exs = await exResp.json();
  allSnippets = await snResp.json();

  const box = document.getElementById('examples');
  box.innerHTML = '';
  const blankBtn = document.createElement('button');
  blankBtn.textContent = 'blank';
  blankBtn.style.fontSize = '0.75rem';
  blankBtn.title = 'empty 16×16 canvas to draw on';
  blankBtn.onclick = () => { loadBitmapIntoEditor(blankSample()); setBrushMode('paint'); };
  box.appendChild(blankBtn);
  exs.forEach((ex, i) => {
    const btn = document.createElement('button');
    btn.textContent = ex.name;
    btn.style.fontSize = '0.75rem';
    btn.onclick = () => loadBitmapIntoEditor(ex);
    box.appendChild(btn);
  });

  if (allSnippets.length > 0) {
    const toggle = document.createElement('button');
    toggle.id = 'btnToggleSnips';
    toggle.textContent = `snippets (${allSnippets.length}) ▾`;
    toggle.style.fontSize = '0.75rem';
    toggle.style.borderColor = 'var(--gold)';
    toggle.style.color = 'var(--gold)';
    toggle.onclick = () => {
      const dr = document.getElementById('snipDrawer');
      const open = dr.style.display === 'none';
      dr.style.display = open ? 'block' : 'none';
      toggle.textContent = `snippets (${allSnippets.length}) ${open ? '▴' : '▾'}`;
      if (open) renderSnipDrawer();
    };
    box.appendChild(toggle);

  }
  // Studio opens on an empty canvas with the brush in hand, so drawing your own sample is the default.
  loadBitmapIntoEditor(blankSample());
  setBrushMode('paint');
}

// The studio's own abyss / sea / ivory as real colors (not grays that only the preview recolors), so
// what you draw is what a save exports, and adding a 4th color doesn't repaint the first three.
function blankSample(w = 16, h = 16) {
  return { name: 'blank', width: w, height: h, pixels: new Array(w * h).fill(0),
    palette: [[3, 12, 20], [14, 88, 112], [234, 225, 202]], bgColor: 0 };
}

function renderLiveProgress(p) {
  if (!currentBmp) return;
  document.getElementById('emptyPrompt').style.display = 'none';
  document.getElementById('resGrid').style.display = 'grid';

  const pct = p.phase === 'previews'
    ? 96
    : Math.max(4, Math.min(94, Math.round((p.evaluated / Math.max(1, p.total)) * 92)));
  document.getElementById('progFill').style.width = pct + '%';

  const phaseTxt = p.phase === 'baseline'
    ? 'baseline done. evolving...'
    : p.phase === 'previews'
      ? `rendering ${p.filled} previews...`
      : `evolving ${p.evaluated}/${p.total}, ${p.filled} elites, best ${p.bestFit} (${p.cps} collapses/s)`;
  setStatus(phaseTxt);
  document.getElementById('resGrid').classList.remove('stale');

  // Live pelagic MAP-Elites heatmap update
  const map = new Map();
  let minF = Infinity, maxF = -Infinity;
  for (const c of p.cells) {
    map.set(`${c.bx},${c.by}`, c);
    if (c.fitness < minF) minF = c.fitness;
    if (c.fitness > maxF) maxF = c.fitness;
  }
  const hm = document.getElementById('heatmap');
  hm.style.gridTemplateColumns = `repeat(${p.binsX}, 1fr)`;
  hm.innerHTML = '';
  for (let by = p.binsY - 1; by >= 0; by--) {
    for (let bx = 0; bx < p.binsX; bx++) {
      const c = map.get(`${bx},${by}`);
      const d = document.createElement('div');
      if (!c) d.className = 'cell empty';
      else {
        const t = maxF > minF ? (c.fitness - minF) / (maxF - minF) : 1;
        const [r, g, b] = pelagicColor(t);
        const isBest = bx === p.bestBx && by === p.bestBy;
        d.className = 'cell' + (isBest ? ' selected' : '');
        d.style.background = `rgb(${r},${g},${b})`;
        d.style.color = cellInk(r, g, b);
        d.textContent = Math.round(c.fitness);
      }
      hm.appendChild(d);
    }
  }

  // Live Original vs Best-So-Far bitmap with red diffs!
  const locks = (p.bw === currentBmp.width && p.bh === currentBmp.height) ? lockMask : null;
  if (p.original) {
    drawMiniBmp(document.getElementById('cOrigSmall'), p.original, null, locks, currentBmp.palette, p.bw, p.bh);
  }
  if (p.bestBitmap) {
    drawMiniBmp(document.getElementById('cSelSmall'), p.bestBitmap, p.original, locks, currentBmp.palette, p.bw, p.bh);
    document.getElementById('selSmallTitle').textContent = `best so far (${p.bestDiffs} px edited, ${p.bestPatterns} patterns)`;
  }
  if (p.liveBefore) {
    document.getElementById('beforeTitle').textContent = 'before (original)';
    document.getElementById('beforeSub').textContent = '';
    document.getElementById('afterSub').textContent = '';
    drawMapCanvas(document.getElementById('cBefore'), p.liveBefore, currentBmp.palette, false);
  }
  if (p.liveSample) {
    document.getElementById('afterTitle').textContent = `after (best so far, ${p.bestDiffs} px edited)`;
    drawMapCanvas(document.getElementById('cAfter'), p.liveSample, currentBmp.palette, document.getElementById('chkNovel').checked);
  }
}

// While a compile runs, the compile button is its stop button.
let compileCtl = null;
let stopRequested = false;
async function stopCompile() {
  if (!compileCtl || stopRequested) return;
  stopRequested = true;
  const ctl = compileCtl;
  document.getElementById('btnRun').disabled = true;
  setStatus('stopping...');
  try { await postApi('/api/stop', '{}'); } catch { }
  // If the server never answers the stream, drop the connection; that cancels the job too.
  setTimeout(() => ctl.abort(), 3000);
}

document.getElementById('btnRun').onclick = async () => {
  if (compileCtl) { stopCompile(); return; }
  if (!currentBmp) return;
  stopAnimations();
  const btn = document.getElementById('btnRun');
  const progWrap = document.getElementById('progWrap');
  const progFill = document.getElementById('progFill');
  const ctl = new AbortController();
  compileCtl = ctl;
  stopRequested = false;
  btn.textContent = 'stop';
  let stopped = false;
  let finalData = null;
  progWrap.classList.add('active');
  progFill.style.width = '3%';
  wfcBg.setCompiling(true);
  clearResultsForRun();
  setStatus('starting...');
  try {
    const run = compileInputs();
    const payload = {
      name: currentBmp.name,
      width: currentBmp.width,
      height: currentBmp.height,
      pixels: run.pixels,
      palette: currentBmp.palette,
      bgColor: currentBmp.bgColor,
      lockMask: lockMask,
      extraParents: run.parents,
      profile: document.getElementById('selProfile').value,
      symmetry: Number(document.getElementById('selSym').value),
      periodicInput: document.getElementById('chkPerIn').checked,
      periodicOutput: document.getElementById('chkPerOut').checked,
      groundColor: Number(document.getElementById('selGround').value),
      skyColor: Number(document.getElementById('selSky').value),
      closedBorder: document.getElementById('chkClosed').checked,
      patternSize: Number(document.getElementById('selN').value),
      floorColor: Number(document.getElementById('selFloor').value),
      wallColor: Number(document.getElementById('selWall').value),
      autoCrop: document.getElementById('chkCrop').checked,
      iterations: Number(document.getElementById('inIters').value),
      rollouts: Number(document.getElementById('inRollouts').value),
      minSize: Number(document.getElementById('inMinSize').value),
      maxSize: Number(document.getElementById('inMaxSize').value),
      maxDiffs: Number(document.getElementById('inMaxDiffs').value),
      genW: Number(document.getElementById('inGenW').value),
      genH: Number(document.getElementById('inGenH').value)
    };
    lastRunPayload = payload;
    const resp = await postApi('/api/compile-stream', JSON.stringify(payload), { signal: ctl.signal });
    if (!resp.ok || !resp.body) throw new Error(`HTTP ${resp.status}`);

    const reader = resp.body.getReader();
    const decoder = new TextDecoder();
    let buf = '';

    while (true) {
      const { value, done } = await reader.read();
      if (done) break;
      buf += decoder.decode(value, { stream: true });
      let nl;
      while ((nl = buf.indexOf('\n')) >= 0) {
        const line = buf.slice(0, nl).trim();
        buf = buf.slice(nl + 1);
        if (!line) continue;
        const msg = JSON.parse(line);
        if (msg.type === 'progress') renderLiveProgress(msg);
        else if (msg.type === 'done') { finalData = msg.result; showFinal(finalData); }
        else if (msg.type === 'audit') applyAudit(finalData, msg);
        else if (msg.type === 'audit-done') setStatus(doneText(finalData) + ' pass rates audited.');
        else if (msg.type === 'cancelled') stopped = true;
        else if (msg.type === 'error') throw new Error(msg.error);
      }
    }

    if (!finalData && !stopped) throw new Error('Stream ended without final compile result.');
  } catch (err) {
    if (!stopRequested) { setStatus(friendlyError(err), true); document.getElementById('resGrid').classList.add('stale'); }
    stopped = stopRequested;
  } finally {
    if (stopped) setStatus(finalData ? doneText(finalData) + ' audit stopped.' : 'stopped.');
    compileCtl = null;
    stopRequested = false;
    wfcBg.setCompiling(false);
    btn.textContent = 'compile';
    btn.disabled = false;
    setTimeout(() => progWrap.classList.remove('active'), 650);
  }
};

function doneText(D) {
  return `done in ${D.elapsedSec}s. ${D.filled} of ${D.binsX*D.binsY} cells filled, ${D.totalEvaluated} bitmaps tried.`;
}

// Results go on screen as soon as the search ends; pass rates are marked provisional until the
// audit's fresh rolls replace them, cell by cell, best first.
function showFinal(D) {
  document.getElementById('progFill').style.width = '100%';
  lastResult = D;
  D.runSettings = lastRunPayload;
  selCell = D.cells.reduce((a, b) => (!a || b.fitness > a.fitness ? b : a), null);
  const auditing = D.cells.some(c => c.pass && !c.pass.audited) || (D.origPass && !D.origPass.audited);
  setStatus(doneText(D) + (auditing ? ' auditing pass rates…' : ''));
  document.getElementById('btnDownload').disabled = !selCell;
  document.getElementById('btnExportSolved').disabled = !selCell;
  document.getElementById('btnPromote').disabled = !selCell;
  renderResult();
  if (selCell) runReroll(true);
}

function applyAudit(D, msg) {
  if (!D) return;
  if (msg.original) {
    D.origMetrics = msg.metrics; D.origPass = msg.pass;
    if (selCell) renderSelectedCell();
    return;
  }
  const c = D.cells.find(c => c.bx === msg.bx && c.by === msg.by);
  if (!c) return;
  c.metrics = msg.metrics; c.pass = msg.pass;
  if (c === selCell) renderSelectedCell();
}

// "98% (93–99%, n=100)", plus the word provisional while the number is still the search-time one.
function passText(p, fallbackPct) {
  if (!p || !p.rolls) return `${fallbackPct ?? '?'}%`;
  const pct = v => Math.round(v * 100);
  return `${pct(p.rate)}% (${pct(p.low)}–${pct(p.high)}%)` + (p.audited ? '' : ' provisional');
}

// Hover text for a pass rate: the roll count behind it, in words.
function passTitle(p) {
  if (!p || !p.rolls) return '';
  const pct = v => Math.round(v * 100);
  return `${p.passes} of ${p.rolls} rolls passed; 95% range ${pct(p.low)}–${pct(p.high)}%` +
    (p.audited ? '' : '; provisional until the audit re-rolls it');
}

document.getElementById('btnSizeCheck').onclick = runSizeCheck;

// One line for the size check: does the pass rate hold as the map grows?
function sizeVerdict(points) {
  const pct = v => Math.round(v * 100);
  const base = points[0].pass.rate;
  const drop = points.slice(1).find(p => p.pass.high < base || p.pass.rate < base - 0.05);
  const last = points[points.length - 1];
  return drop
    ? `drops to ${pct(drop.pass.rate)}% at ${drop.w}x${drop.h}`
    : `holds up to ${last.w}x${last.h}${last.clamped ? ' (clamped)' : ''}`;
}

async function runSizeCheck() {
  const D = lastResult, c = selCell;
  if (!D || !c) return;
  const key = `${c.bx},${c.by}`;
  // The caption is rebuilt whenever an audit line lands, so look the output span up each time.
  const show = (txt, title = '') => { const o = document.getElementById('sizeCheckOut'); if (o && o.dataset.cell === key) { o.textContent = txt; o.title = title; } };
  show('size check running…');
  try {
    const payload = {
      width: D.bw, height: D.bh, pixels: c.bitmap, palette: D.palette, bgColor: D.bgColor,
      profile: document.getElementById('selProfile').value,
      symmetry: Number(document.getElementById('selSym').value),
      periodicInput: document.getElementById('chkPerIn').checked,
      periodicOutput: document.getElementById('chkPerOut').checked,
      groundColor: Number(document.getElementById('selGround').value),
      skyColor: Number(document.getElementById('selSky').value),
      closedBorder: document.getElementById('chkClosed').checked,
      patternSize: Number(document.getElementById('selN').value),
      minSize: Number(document.getElementById('inMinSize').value),
      maxSize: Number(document.getElementById('inMaxSize').value),
      genW: Number(document.getElementById('inGenW').value),
      genH: Number(document.getElementById('inGenH').value)
    };
    const resp = await postApi('/api/size-curve', JSON.stringify(payload));
    const j = await resp.json();
    if (resp.status === 409) return; // a newer size check replaced this one
    if (!resp.ok) throw new Error(j.error || `HTTP ${resp.status}`);
    if (!j.points.length) { show('no size check for mask profiles'); return; }
    show('size ' + sizeVerdict(j.points),
      j.points.map(p => `${p.w}x${p.h}: ${p.pass.passes} of ${p.pass.rolls} passed (${Math.round(p.pass.low * 100)}–${Math.round(p.pass.high * 100)}%)${p.clamped ? ', clamped' : ''}`).join('\n'));
  } catch (err) {
    show('size check failed: ' + err.message);
  }
}

function pelagicColor(t) {
  const stops = [
    [5, 34, 61],     // deep abyssal navy
    [8, 84, 125],    // ocean sapphire
    [14, 148, 174],  // pelagic cyan
    [45, 212, 191],  // electric aqua
    [182, 247, 200]  // bioluminescent seafoam crest
  ];
  const u = Math.max(0, Math.min(1, t)) * (stops.length - 1);
  const i = Math.min(stops.length - 2, Math.floor(u));
  const f = u - i;
  const a = stops[i], b = stops[i + 1];
  return [
    Math.round(a[0] + (b[0] - a[0]) * f),
    Math.round(a[1] + (b[1] - a[1]) * f),
    Math.round(a[2] + (b[2] - a[2]) * f)
  ];
}

function renderResult() {
  const D = lastResult;
  if (!D) return;
  document.getElementById('emptyPrompt').style.display = 'none';
  document.getElementById('resGrid').style.display = 'grid';
  document.getElementById('axisXLbl').textContent = D.axisXLabel.toLowerCase();
  document.getElementById('axisYLbl').textContent = D.axisYLabel.toLowerCase();
  document.getElementById('axisXMin').textContent = D.minX; document.getElementById('axisXMax').textContent = D.maxX;
  document.getElementById('axisYMin').textContent = D.minY; document.getElementById('axisYMax').textContent = D.maxY;
  document.getElementById('resGrid').classList.remove('stale');
  const map = new Map();
  let minF = Infinity, maxF = -Infinity;
  for (const c of D.cells) {
    map.set(`${c.bx},${c.by}`, c);
    if (c.fitness < minF) minF = c.fitness;
    if (c.fitness > maxF) maxF = c.fitness;
  }
  const hm = document.getElementById('heatmap');
  hm.style.gridTemplateColumns = `repeat(${D.binsX}, 1fr)`;
  const hadFocus = hm.contains(document.activeElement);
  hm.innerHTML = '';
  for (let by = D.binsY - 1; by >= 0; by--) {
    for (let bx = 0; bx < D.binsX; bx++) {
      const c = map.get(`${bx},${by}`);
      const d = document.createElement(c ? 'button' : 'div');
      if (!c) d.className = 'cell empty';
      else {
        const t = maxF > minF ? (c.fitness - minF) / (maxF - minF) : 1;
        const [r, g, b] = pelagicColor(t);
        const isSel = c === selCell;
        d.type = 'button';
        d.className = 'cell' + (isSel ? ' selected' : '');
        d.style.background = `rgb(${r},${g},${b})`;
        d.style.color = cellInk(r, g, b);
        d.textContent = Math.round(c.fitness);
        d.tabIndex = isSel ? 0 : -1;
        d.dataset.bx = bx; d.dataset.by = by;
        d.setAttribute('aria-pressed', isSel ? 'true' : 'false');
        d.setAttribute('aria-label', `Elite, fitness ${c.fitness}, ${c.diffs} px edited. ${D.axisXLabel} ${c.axisX}, ${D.axisYLabel} ${c.axisY}`);
        d.onclick = () => { stopAnimations(); selCell = c; renderResult(); runReroll(true); };
      }
      hm.appendChild(d);
    }
  }
  // Roving focus: one tab stop for the grid, arrow keys walk to the nearest elite in that direction.
  hm.onkeydown = (e) => {
    const dir = { ArrowLeft: [-1, 0], ArrowRight: [1, 0], ArrowUp: [0, 1], ArrowDown: [0, -1] }[e.key];
    const cur = document.activeElement;
    if (!dir || !cur || !cur.dataset || cur.dataset.bx === undefined) return;
    e.preventDefault();
    const cx = +cur.dataset.bx, cy = +cur.dataset.by;
    let best = null, bestCost = Infinity;
    for (const b of hm.querySelectorAll('button.cell')) {
      const dx = +b.dataset.bx - cx, dy = +b.dataset.by - cy;
      const along = dx * dir[0] + dy * dir[1], across = Math.abs(dx * dir[1]) + Math.abs(dy * dir[0]);
      if (along <= 0) continue;
      const cost = along + across * 2.5;
      if (cost < bestCost) { bestCost = cost; best = b; }
    }
    if (best) best.focus();
  };
  if (hadFocus) { const s = hm.querySelector('.cell.selected'); if (s) s.focus(); }
  renderSelectedCell();
}

function drawMiniBmp(canvas, arr, orig, locks, pal, bw, bh) {
  const px = Math.max(4, Math.min(24, Math.floor(300 / Math.max(bw, bh))));
  canvas.width = bw * px; canvas.height = bh * px;
  const ctx = canvas.getContext('2d');
  const edits = [];
  for (let y = 0; y < bh; y++) {
    for (let x = 0; x < bw; x++) {
      const i = y * bw + x;
      ctx.fillStyle = rgb(pal, arr[i]);
      ctx.fillRect(x * px, y * px, px, px);
      if (locks && locks[i]) {
        ctx.strokeStyle = '#4ecdc4'; ctx.strokeRect(x * px + 1, y * px + 1, px - 2, px - 2);
      }
      if (orig && arr[i] !== orig[i]) edits.push([x, y]);
    }
  }
  // Edited pixels get a ring drawn last, outside the pixel, so neighbours can't paint over it.
  // Adjacent edits share one outline: a side is only drawn where the neighbour isn't edited too.
  const isEdit = new Set(edits.map(([x, y]) => x + ',' + y));
  const has = (x, y) => isEdit.has(x + ',' + y);
  const outline = (t, color) => {
    ctx.fillStyle = color;
    for (const [x, y] of edits) {
      const L = has(x - 1, y), R = has(x + 1, y), U = has(x, y - 1), D = has(x, y + 1);
      const x0 = x * px, y0 = y * px;
      const hx = x0 - (L ? 0 : t), hw = px + (L ? 0 : t) + (R ? 0 : t);
      const vy = y0 - (U ? 0 : t), vh = px + (U ? 0 : t) + (D ? 0 : t);
      if (!U) ctx.fillRect(hx, y0 - t, hw, t);
      if (!D) ctx.fillRect(hx, y0 + px, hw, t);
      if (!L) ctx.fillRect(x0 - t, vy, t, vh);
      if (!R) ctx.fillRect(x0 + px, vy, t, vh);
    }
  };
  outline(4, '#020608');
  outline(3, '#ff4824');
}

function drawMapCanvas(canvas, sample, pal, showNovel) {
  if (!sample) { canvas.width = 1; canvas.height = 1; return; }
  const px = 10;
  canvas.width = sample.w * px; canvas.height = sample.h * px;
  const ctx = canvas.getContext('2d');
  for (let y = 0; y < sample.h; y++) {
    for (let x = 0; x < sample.w; x++) {
      const i = y * sample.w + x;
      ctx.fillStyle = rgb(pal, sample.pixels[i]);
      ctx.fillRect(x * px, y * px, px, px);
    }
  }
  if (showNovel && sample.novel) {
    // New-pattern cells are outlined as regions: a side is drawn only where the neighbour isn't
    // new too, so a cluster gets one border and the map stays visible inside it. The line is 2px
    // because these canvases are shown smaller than drawn, with pixelated scaling, and a 1px line
    // vanishes wherever the sampler skips its row or column.
    const nv = sample.novel, w = sample.w, h = sample.h, t = 2;
    ctx.fillStyle = '#ff4824';
    for (let y = 0; y < h; y++) {
      for (let x = 0; x < w; x++) {
        if (!nv[y * w + x]) continue;
        const x0 = x * px, y0 = y * px;
        if (y === 0 || !nv[(y - 1) * w + x]) ctx.fillRect(x0, y0, px, t);
        if (y === h - 1 || !nv[(y + 1) * w + x]) ctx.fillRect(x0, y0 + px - t, px, t);
        if (x === 0 || !nv[y * w + x - 1]) ctx.fillRect(x0, y0, t, px);
        if (x === w - 1 || !nv[y * w + x + 1]) ctx.fillRect(x0 + px - t, y0, t, px);
      }
    }
  }
}

function renderSelectedCell() {
  const D = lastResult;
  if (!D || !selCell) return;
  drawMiniBmp(document.getElementById('cOrigSmall'), D.original, null, D.lockMask, D.palette, D.bw, D.bh);
  drawMiniBmp(document.getElementById('cSelSmall'), selCell.bitmap, D.original, D.lockMask, D.palette, D.bw, D.bh);
  document.getElementById('selSmallTitle').textContent = `solved (${selCell.diffs} px edited, ${selCell.patterns} patterns)`;

  // The profile's signed weights decide which numbers lead and which direction counts as worse.
  // Weight keys are the scorer's internal names; this maps them to the metric shown and its label.
  const WEIGHT_DISPLAY = {
    success_rate: ['success_pct', 'Pass', '%'], connectivity_norm: ['connectivity_pct', 'Conn', '%'],
    edge_traversal_norm: ['edge_traversal_pct', 'Edge reach', '%'], dead_end_norm: ['dead_end_pct', 'Dead ends', '%'],
    wall_leak_norm: ['wall_leak_pct', 'Wall leaks', '%'], cluster_precision: ['cluster_precision', 'Precision', ''],
    motif_fidelity: ['motif_fidelity', 'Motif', ''], color_balance: ['color_balance', 'Color balance', ''],
    loop_ratio: ['loop_ratio', 'Loops', ''], hall_sweet_spot: ['hall_sweet_spot', 'Hallway fit', ''],
    oversized: ['oversized', 'Oversized', '']
  };
  const OM = D.origMetrics || {}, SM = selCell.metrics, W = D.weights || {};
  const signOf = {};   // shown metric key -> +1 (higher is better) or -1 (lower is better)
  const goals = [];    // positively weighted metrics other than pass rate, heaviest first
  for (const [wk, w] of Object.entries(W)) {
    if (wk === 'bloat_penalty' || wk === 'edit_penalty' || !w) continue;
    const [mk, label, unit] = WEIGHT_DISPLAY[wk] || [wk, wk.replace(/_/g, ' '), ''];
    if (SM[mk] === undefined) continue;
    signOf[mk] = Math.sign(w);
    if (w > 0 && wk !== 'success_rate') goals.push([mk, label, unit, w]);
  }
  goals.sort((a, b) => b[3] - a[3]);
  // The readout is a caption under the heatmap, in the same voice as the captions under the maps:
  // the tile you picked, then what the profile scores, as original → solved where it moved.
  // Monospace type is made for columns, so the comparison is a small aligned table: one row per
  // scored metric that actually moved, heaviest first, capped at four.
  const changed = ([k]) => OM[k] !== undefined && SM[k] !== undefined && Math.abs(SM[k] - OM[k]) > 1e-9;
  const rows = [['success_pct', 'Pass', '%'], ...goals.map(g => g.slice(0, 3))].filter(changed).slice(0, 4).map(([k, l, u]) => {
    const worse = signOf[k] && (SM[k] - OM[k]) * signOf[k] < 0;
    return `<span>${l.toLowerCase()}</span><span>${OM[k]}${u}</span><b${worse ? ' class="is-error"' : ''}>${SM[k]}${u}${worse ? ' (worse)' : ''}</b>`;
  });
  document.getElementById('metrics').innerHTML =
    `selected: fitness <b title="${selCell.fitness}">${Math.round(selCell.fitness)}</b>, <b>${selCell.diffs}</b> px edited` +
    (rows.length
      ? `<div class="readout"><span></span><span class="rh">was</span><span class="rh">now</span>${rows.join('')}</div>`
      : `<span class="shown">no score changes</span>`);

  // Both captions carry the same averaged numbers; the single map on screen is labelled as one roll.
  const capFor = (m, pass, passHover = '') => {
    const bits = [`pass <b title="${passHover}">${pass}</b>`];
    if (m.connectivity_pct !== undefined) bits.push(`conn <b>${m.connectivity_pct}%</b>`);
    if (m.playable_cov_pct !== undefined) bits.push(`playable <b>${m.playable_cov_pct}%</b>`);
    return 'average: ' + bits.join(', ');
  };
  const rawAfterLbl = (selCell.samples[0]?.label || '').replace(/^Median (Dungeon|Collapse) \| /i, '').replace(/ \| /g, ', ');
  document.getElementById('beforeTitle').textContent = 'before (original)';
  document.getElementById('afterTitle').textContent = `after (solved, ${selCell.diffs} px edited)`;
  document.getElementById('beforeSub').innerHTML = capFor(OM, passText(D.origPass, D.origSuccessPct), passTitle(D.origPass)) + '<span class="shown">shown: 1 sample roll</span>';
  const keepSize = document.getElementById('sizeCheckOut');
  const sameCell = keepSize && keepSize.dataset.cell === `${selCell.bx},${selCell.by}`;
  const sizeTxt = sameCell ? keepSize.textContent : '', sizeTitle = sameCell ? keepSize.title : '';
  document.getElementById('afterSub').innerHTML = capFor(selCell.metrics, passText(selCell.pass, selCell.metrics.success_pct), passTitle(selCell.pass)) +
    `<span id="sizeCheckOut" data-cell="${selCell.bx},${selCell.by}"></span>` +
    `<span class="shown">shown: median roll${rawAfterLbl ? ', ' + rawAfterLbl : ''}</span>`;
  document.getElementById('sizeCheckOut').textContent = sizeTxt;
  document.getElementById('sizeCheckOut').title = sizeTitle;
  document.getElementById('btnSizeCheck').disabled = false;
  drawMapCanvas(document.getElementById('cBefore'), D.beforeSample, D.palette, false);
  if (!morphActive) {
    drawMapCanvas(document.getElementById('cAfter'), selCell.samples[0], D.palette, document.getElementById('chkNovel').checked);
  }
  document.getElementById('btnRerollSolved').disabled = false;
  document.getElementById('btnRerollOrig').disabled = false;
  const isOpenSample = selCell.samples[0] && selCell.samples[0].kind === 'indexed';
  document.getElementById('btnDownloadAfter').disabled = !selCell.samples[0];
  document.getElementById('btnWatchCollapse').disabled = !isOpenSample;
  document.getElementById('btnLivingMorph').disabled = !isOpenSample;
  renderRerollGrid();
}

const MINI_FLOPPY_SVG = '<svg viewBox="0 0 24 24" width="13" height="13" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" style="display:block"><path d="M5 3h11l5 5v11a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2z"/><path d="M7 3v6h8V3"/><rect x="7" y="13" width="10" height="8" rx="0.6"/></svg>';
// Every saveable image carries the same floppy in its title row, matching the roll tiles.
for (const id of ['btnSaveInput', 'btnDownload', 'btnDownloadAfter']) document.getElementById(id).innerHTML = MINI_FLOPPY_SVG;

function downloadIndexedPng(pixels, palette, w, h, filename) {
  const c = document.createElement('canvas');
  c.width = w; c.height = h;
  const ctx = c.getContext('2d');
  const img = ctx.createImageData(w, h);
  for (let i = 0; i < pixels.length; i++) {
    const col = palette[pixels[i]] || [0, 0, 0];
    img.data[i * 4] = col[0];
    img.data[i * 4 + 1] = col[1];
    img.data[i * 4 + 2] = col[2];
    img.data[i * 4 + 3] = col.length > 3 ? col[3] : 255;
  }
  ctx.putImageData(img, 0, 0);
  const a = document.createElement('a');
  a.download = filename;
  a.href = c.toDataURL('image/png');
  a.click();
}

function downloadSampleOutput(sample, palette, baseName) {
  if (!sample) return;
  if (sample.kind === 'indexed' && sample.pixels) {
    downloadIndexedPng(sample.pixels, palette, sample.w, sample.h, `${baseName}.png`);
  }
}

let lastReroll = null;
// Empty roll tiles hold the rolls' exact footprint, so the panel is its final size from the first
// frame of a run and nothing has to resize when the real rolls land.
function rollPlaceholders() {
  const w = Number(document.getElementById('inGenW').value) || 44, h = Number(document.getElementById('inGenH').value) || 30;
  document.getElementById('rerollGrid').innerHTML = [1, 2, 3, 4].map(n =>
    `<div><div class="pane-head"><div class="pane-title" style="font-size:0.72rem">roll #${n}</div></div>` +
    `<div class="roll-ph" style="aspect-ratio:${w}/${h}"></div></div>`).join('');
}

function renderRerollGrid() {
  const grid = document.getElementById('rerollGrid');
  if (!lastResult || !lastReroll) { rollPlaceholders(); return; }
  const showNovel = document.getElementById('chkNovel').checked;
  grid.innerHTML = '';
  lastReroll.samples.forEach((s, idx) => {
    const box = document.createElement('div');
    const hdr = document.createElement('div');
    hdr.className = 'pane-head';
    const t = document.createElement('div');
    t.className = 'pane-title';
    t.style.fontSize = '0.72rem';
    t.style.margin = '0';
    t.textContent = s.label.toLowerCase();
    hdr.appendChild(t);
    if (s.ok) {
      const dl = document.createElement('button');
      dl.innerHTML = MINI_FLOPPY_SVG;
      dl.title = 'save map (1:1 PNG)';
      dl.style.padding = '3px 5px';
      dl.style.lineHeight = '1';
      dl.onclick = () => downloadSampleOutput(s, lastResult.palette, `${lastResult.name}_${lastResult.profile}_roll${idx + 1}`);
      hdr.appendChild(dl);
    }
    box.appendChild(hdr);
    if (s.ok) {
      const cv = document.createElement('canvas');
      cv.style.width = '100%';
      cv.style.height = 'auto';
      drawMapCanvas(cv, s, lastResult.palette, showNovel && lastReroll.isSolved);
      box.appendChild(cv);
    } else {
      const fail = document.createElement('div');
      fail.style.color = 'var(--red)';
      fail.style.padding = '22px 8px';
      fail.style.textAlign = 'center';
      fail.style.fontSize = '0.78rem';
      fail.textContent = 'contradiction';
      box.appendChild(fail);
    }
    grid.appendChild(box);
  });
}

async function runReroll(useSolved) {
  if (!lastResult || (useSolved && !selCell)) return;
  const title = document.getElementById('rerollTitle');
  title.textContent = `rolling 4 seeds from ${useSolved ? 'solved' : 'original'}...`;
  try {
    const payload = {
      width: lastResult.bw,
      height: lastResult.bh,
      pixels: useSolved ? selCell.bitmap : lastResult.original,
      originalPixels: useSolved ? lastResult.original : null,
      colorCount: lastResult.palette.length,
      bgColor: lastResult.bgColor ?? 0,
      profile: document.getElementById('selProfile').value,
      symmetry: Number(document.getElementById('selSym').value),
      periodicInput: document.getElementById('chkPerIn').checked,
      periodicOutput: document.getElementById('chkPerOut').checked,
      groundColor: Number(document.getElementById('selGround').value),
      skyColor: Number(document.getElementById('selSky').value),
      closedBorder: document.getElementById('chkClosed').checked,
      patternSize: Number(document.getElementById('selN').value),
      floorColor: lastResult.floorColor ?? -1,
      wallColor: lastResult.wallColor ?? -1,
      genW: Number(document.getElementById('inGenW').value),
      genH: Number(document.getElementById('inGenH').value),
      count: 4
    };
    const resp = await postApi('/api/reroll', JSON.stringify(payload));
    const data = await resp.json();
    if (data.error) throw new Error(data.error);
    lastReroll = { ...data, isSolved: useSolved };
    title.classList.remove('is-error');
    title.textContent = `4 rolls from ${useSolved ? 'solved' : 'original'}: ${data.passed}/${data.total} passed in ${data.elapsedMs} ms`;
    renderRerollGrid();
  } catch (err) {
    title.classList.add('is-error');
    title.textContent = 'reroll ' + friendlyError(err);
  }
}

document.getElementById('btnRerollSolved').onclick = () => runReroll(true);

// Promote: the selected elite's repaired sample becomes the editor's input, so the next pass can lock
// what's good and re-solve the rest. Undoable like any other edit; locks survive when the size does.
document.getElementById('btnPromote').onclick = () => {
  const D = lastResult;
  if (!D || !selCell || !currentBmp) return;
  pushUndo(editorSnapshot());
  const sameSize = D.bw === currentBmp.width && D.bh === currentBmp.height;
  const paletteChanged = D.palette.length !== currentBmp.palette.length;
  currentBmp = {
    name: currentBmp.name.replace(/_solved$/, '') + '_solved',
    width: D.bw, height: D.bh,
    pixels: selCell.bitmap.slice(), sourcePixels: selCell.bitmap.slice(),
    palette: D.palette, bgColor: D.bgColor ?? currentBmp.bgColor
  };
  if (!sameSize) lockMask = new Array(D.bw * D.bh).fill(false);
  sel = null;
  if (paletteChanged) setColorOptions(currentBmp.palette, false);
  if (brushColor >= currentBmp.palette.length) brushColor = 0;
  renderSwatches();
  drawLockEditor();
  scheduleJunctionCheck();
  setStatus('solved sample is now the input. ctrl+z to go back.');
};
document.getElementById('btnRerollOrig').onclick = () => runReroll(false);

document.getElementById('chkNovel').onchange = e => {
  const lbl = document.getElementById('lblNovel');
  lbl.classList.toggle('is-on', e.target.checked);
  lbl.title = `highlight new 3×3 patterns: ${e.target.checked ? 'on' : 'off'}`;
  renderSelectedCell();
};
document.getElementById('btnDownload').onclick = () => {
  if (!lastResult || !selCell) return;
  downloadIndexedPng(selCell.bitmap, lastResult.palette, lastResult.bw, lastResult.bh, `${lastResult.name}_${lastResult.profile}_solved.png`);
};
// Engine export: the server compiles the sample and sends back a zip (model json, a gumin
// samples.xml snippet, samples/<name>.png). The input pane exports with the controls as they are now;
// a solved sample exports with the settings its compile ran with.
function liveExportSettings() {
  return {
    symmetry: Number(document.getElementById('selSym').value),
    periodicInput: document.getElementById('chkPerIn').checked,
    periodicOutput: document.getElementById('chkPerOut').checked,
    groundColor: Number(document.getElementById('selGround').value),
    skyColor: Number(document.getElementById('selSky').value),
    closedBorder: document.getElementById('chkClosed').checked,
    patternSize: Number(document.getElementById('selN').value),
    genW: Number(document.getElementById('inGenW').value),
    genH: Number(document.getElementById('inGenH').value)
  };
}
async function exportModel(name, w, h, pixels, palette, bgColor, settings, btn) {
  btn.disabled = true;
  try {
    const { symmetry, periodicInput, periodicOutput, groundColor, skyColor, closedBorder, patternSize, genW, genH } = settings;
    const payload = { name, width: w, height: h, pixels, palette, bgColor,
      symmetry, periodicInput, periodicOutput, groundColor, skyColor, closedBorder, patternSize, genW, genH };
    const resp = await postApi('/api/export', JSON.stringify(payload));
    if (!resp.ok) { let msg = `HTTP ${resp.status}`; try { msg = (await resp.json()).error || msg; } catch {} throw new Error(msg); }
    const blob = await resp.blob();
    const m = /filename="([^"]+)"/.exec(resp.headers.get('Content-Disposition') || '');
    const url = URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.download = m ? m[1] : `${name}_export.zip`;
    a.href = url;
    a.click();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
    const n = resp.headers.get('X-Wfr-Patterns');
    const clamp = resp.headers.get('X-Wfr-Size-Clamped');
    setStatus(`exported ${n ? n + ' patterns' : a.download} (n=${patternSize}, sym ${symmetry})${clamp ? `, map size kept to ${clamp}` : ''}.`);
  } catch (err) {
    setStatus('export failed: ' + lcFirst(err.message), true);
  } finally {
    btn.disabled = false;
  }
}
document.getElementById('btnExportInput').onclick = e => {
  if (!currentBmp) return;
  // the same sample compile would use: a blank canvas with parents exports parent 1
  exportModel(currentBmp.name, currentBmp.width, currentBmp.height, compileInputs().pixels, currentBmp.palette, currentBmp.bgColor, liveExportSettings(), e.currentTarget);
};
document.getElementById('btnExportSolved').onclick = e => {
  if (!lastResult || !selCell) return;
  const run = lastResult.runSettings || liveExportSettings();
  const bg = lastResult.bgColor ?? run.bgColor ?? 0;
  exportModel(`${lastResult.name}_${lastResult.profile}_solved`, lastResult.bw, lastResult.bh, selCell.bitmap, lastResult.palette, bg, run, e.currentTarget);
};
document.getElementById('btnSaveInput').onclick = () => {
  if (!currentBmp) return;
  downloadIndexedPng(currentBmp.pixels, currentBmp.palette, currentBmp.width, currentBmp.height, `${currentBmp.name}_input.png`);
};
document.getElementById('btnDownloadAfter').onclick = () => {
  if (!lastResult || !selCell) return;
  if (morphMap && morphW > 0 && morphH > 0) {
    downloadIndexedPng(morphMap, lastResult.palette, morphW, morphH, `${lastResult.name}_${lastResult.profile}_map.png`);
  } else {
    downloadSampleOutput(selCell.samples[0], lastResult.palette, `${lastResult.name}_${lastResult.profile}_map`);
  }
};

// ======================== WATCH COLLAPSE & LIVING MORPH ========================
let traceTimer = null;
let morphActive = false;
let morphMap = null;
let morphW = 0, morphH = 0;

function stopAnimations() {
  if (traceTimer) { clearInterval(traceTimer); traceTimer = null; }
  morphActive = false;
  morphMap = null;
  const bm = document.getElementById('btnLivingMorph');
  if (bm) { bm.classList.remove('active-toggle'); bm.textContent = 'morph'; }
}

document.getElementById('btnWatchCollapse').onclick = async () => {
  if (!lastResult || !selCell) return;
  stopAnimations();
  const title = document.getElementById('afterTitle');
  title.textContent = 'recording collapse...';
  try {
    const payload = {
      width: lastResult.bw,
      height: lastResult.bh,
      pixels: selCell.bitmap,
      palette: displayPalette(lastResult.palette),
      bgColor: lastResult.bgColor ?? 0,
      symmetry: Number(document.getElementById('selSym').value),
      periodicInput: document.getElementById('chkPerIn').checked,
      periodicOutput: document.getElementById('chkPerOut').checked,
      groundColor: Number(document.getElementById('selGround').value),
      skyColor: Number(document.getElementById('selSky').value),
      closedBorder: document.getElementById('chkClosed').checked,
      patternSize: Number(document.getElementById('selN').value),
      genW: Number(document.getElementById('inGenW').value),
      genH: Number(document.getElementById('inGenH').value)
    };
    const resp = await postApi('/api/collapse-trace', JSON.stringify(payload));
    const data = await resp.json();
    if (data.error) throw new Error(data.error);

    const frames = data.framesB64.map(b64 => {
      const bin = atob(b64);
      const arr = new Uint8Array(bin.length);
      for (let i = 0; i < bin.length; i++) arr[i] = bin.charCodeAt(i);
      return arr;
    });

    const cv = document.getElementById('cAfter');
    const px = 10;
    cv.width = data.w * px;
    cv.height = data.h * px;
    const ctx = cv.getContext('2d');
    // A cell that ends transparent draws as the checkerboard once its frame color is the transparent
    // entry's own color, i.e. once it has collapsed there (the frames only carry rgb, no alpha).
    const tracePal = payload.palette; // the colors the frames were drawn in
    const isClear = s => { const c = lastResult.palette[s]; return !!c && c.length > 3 && c[3] < 128; };
    let fi = 0;
    traceTimer = setInterval(() => {
      const rgbArr = frames[fi];
      for (let y = 0; y < data.h; y++) {
        for (let x = 0; x < data.w; x++) {
          const o = (y * data.w + x) * 3;
          const fin = data.finalPixels[y * data.w + x];
          const clear = isClear(fin) && rgbArr[o] === tracePal[fin][0] && rgbArr[o+1] === tracePal[fin][1] && rgbArr[o+2] === tracePal[fin][2];
          ctx.fillStyle = clear ? checker() : `rgb(${rgbArr[o]},${rgbArr[o+1]},${rgbArr[o+2]})`;
          ctx.fillRect(x * px, y * px, px, px);
        }
      }
      title.textContent = `collapse step ${fi + 1}/${frames.length} (${data.elapsedMs} ms solve)`;
      fi++;
      if (fi >= frames.length) {
        clearInterval(traceTimer);
        traceTimer = null;
        title.textContent = `collapse done: ${frames.length} steps (${data.elapsedMs} ms)`;
        morphMap = data.finalPixels; morphW = data.w; morphH = data.h;
      }
    }, 36);
  } catch (err) {
    title.textContent = 'collapse trace error: ' + lcFirst(err.message);
  }
};

async function tickLivingMorph() {
  if (!morphActive || !lastResult || !selCell || !morphMap) return;
  try {
    const payload = {
      width: lastResult.bw,
      height: lastResult.bh,
      samplePixels: selCell.bitmap,
      originalSamplePixels: lastResult.original,
      colorCount: lastResult.palette.length,
      bgColor: lastResult.bgColor ?? 0,
      symmetry: Number(document.getElementById('selSym').value),
      periodicInput: document.getElementById('chkPerIn').checked,
      periodicOutput: document.getElementById('chkPerOut').checked,
      groundColor: Number(document.getElementById('selGround').value),
      skyColor: Number(document.getElementById('selSky').value),
      closedBorder: document.getElementById('chkClosed').checked,
      patternSize: Number(document.getElementById('selN').value),
      mapW: morphW,
      mapH: morphH,
      currentMap: morphMap
    };
    const resp = await postApi('/api/morph-step', JSON.stringify(payload));
    const data = await resp.json();
    if (!morphActive) return;
    if (data.ok && data.pixels) {
      morphMap = data.pixels;
      const cv = document.getElementById('cAfter');
      drawMapCanvas(cv, { kind: 'indexed', w: morphW, h: morphH, pixels: morphMap, novel: data.novel }, lastResult.palette, document.getElementById('chkNovel').checked);
      // Soft bioluminescent pulse around the newly re-collapsed patch!
      const ctx = cv.getContext('2d');
      const px = 10;
      ctx.strokeStyle = 'rgba(156, 245, 197, 0.72)';
      ctx.lineWidth = 2;
      ctx.strokeRect(data.px * px + 1, data.py * px + 1, data.pw * px - 2, data.ph * px - 2);
      ctx.lineWidth = 1;
      document.getElementById('afterTitle').textContent = `morph: re-solved ${data.pw}×${data.ph} patch in ${data.elapsedMs} ms`;
    }
  } catch { }
  if (morphActive) setTimeout(tickLivingMorph, 240);
}

document.getElementById('btnLivingMorph').onclick = () => {
  if (!lastResult || !selCell || !selCell.samples[0] || selCell.samples[0].kind !== 'indexed') return;
  if (morphActive) {
    stopAnimations();
    renderSelectedCell();
    return;
  }
  stopAnimations();
  morphActive = true;
  const s0 = selCell.samples[0];
  morphMap = s0.pixels.slice();
  morphW = s0.w; morphH = s0.h;
  const bm = document.getElementById('btnLivingMorph');
  bm.classList.add('active-toggle');
  bm.textContent = 'stop morph';
  tickLivingMorph();
};

// ======================== REAL WFC GULF STREAM CONTOUR BACKGROUND ========================
const wfcBg = (() => {
  const cv = document.getElementById('bgWfc');
  const ctx = cv.getContext('2d');
  const osReduced = !!(window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches);
  const savedMotion = localStorage.getItem('wfr_motion');
  let motionEnabled = savedMotion !== null ? savedMotion === '1' : !osReduced;
  let rafId = null;

  // Coarse 16-tile socket-matched Ocean Current & Eddy WFC grid (bits: N=1, E=2, S=4, W=8)
  const WFC_CELL = 132;
  const WEIGHTS = [
    0.75, 2.20, 2.20, 4.60,
    2.20, 2.80, 4.60, 2.10,
    2.20, 4.60, 3.00, 2.10,
    4.60, 2.10, 2.10, 2.20
  ];
  const DX = [0, 1, 0, -1], DY = [-1, 0, 1, 0], OPP = [2, 3, 0, 1];
  const COMPAT = Array.from({ length: 16 }, (_, t) =>
    Array.from({ length: 4 }, (_, d) => {
      const bit = (t >> d) & 1;
      let m = 0;
      for (let q = 0; q < 16; q++) if (((q >> OPP[d]) & 1) === bit) m |= (1 << q);
      return m;
    })
  );
  const POP = Array.from({ length: 16 }, (_, m) => {
    let c = 0; for (let b = 0; b < 4; b++) if ((m >> b) & 1) c++; return c;
  });

  // Marching Squares edge lookup table (edges: 0=top, 1=right, 2=bottom, 3=left)
  const MS_TABLE = [
    [], [3, 2], [2, 1], [3, 1],
    [0, 1], [3, 0, 2, 1], [0, 2], [3, 0],
    [0, 3], [0, 2], [0, 1, 3, 2], [0, 1],
    [3, 1], [2, 1], [3, 2], []
  ];

  // 5-band Gulf Stream contour palette (even, crisp 1px lines colored by local gradient / crowding!)
  const BANDS = [
    { col: 'rgba(24, 62, 134, 0.52)',  w: 0.90 }, // calm deep sapphire basin rings
    { col: 'rgba(26, 114, 158, 0.64)', w: 1.00 }, // pelagic blue slopes
    { col: 'rgba(42, 174, 170, 0.76)', w: 1.05 }, // ocean teal currents
    { col: 'rgba(136, 224, 178, 0.85)', w: 1.15 }, // fast seafoam jet
    { col: 'rgba(228, 238, 198, 0.92)', w: 1.25 }  // tightest Gulf Stream core crest
  ];

  let wCols = 0, wRows = 0, wN = 0;
  let domains = new Uint16Array(0);
  let collapsed = new Int8Array(0);
  let signGrid = new Int8Array(0);

  // Smooth scalar streamfunction grid for crisp Marching Squares contours
  const NX = 84, NY = 48;
  const curField = new Float32Array(NX * NY);
  const tgtField = new Float32Array(NX * NY);
  // Contours are traced on a 2x upsampled copy of the field so curves bend instead of kinking at every coarse cell.
  const FX = (NX - 1) * 2 + 1, FY = (NY - 1) * 2 + 1;
  const fineRows = new Float32Array(NY * FX);
  const fine = new Float32Array(FX * FY);
  let targetDirty = true;
  let compiling = false;
  let sweepX = 0;
  let idleTick = 0;
  let time = 0;

  function bitCount16(v) {
    let c = 0; while (v) { v &= v - 1; c++; } return c;
  }

  function resize() {
    cv.width = window.innerWidth;
    cv.height = window.innerHeight;
    wCols = Math.max(6, Math.ceil(cv.width / WFC_CELL) + 2);
    wRows = Math.max(4, Math.ceil(cv.height / WFC_CELL) + 2);
    wN = wCols * wRows;
    domains = new Uint16Array(wN);
    collapsed = new Int8Array(wN);
    signGrid = new Int8Array(wN);
    for (let i = 0; i < wN; i++) signGrid[i] = ((i * 11 + ((i / wCols) | 0) * 17) & 1) ? 1 : -1;
    domains.fill(0xFFFF);
    collapsed.fill(-1);
    solveAllFast();
    rebuildWfcScalarTarget();
    curField.set(tgtField);
    renderContours();
  }

  function propagate(queue) {
    let head = 0;
    while (head < queue.length) {
      const i = queue[head++];
      const dom = domains[i];
      if (dom === 0) return false;
      const x = i % wCols, y = (i / wCols) | 0;
      for (let d = 0; d < 4; d++) {
        const nx = x + DX[d], ny = y + DY[d];
        if (nx < 0 || nx >= wCols || ny < 0 || ny >= wRows) continue;
        const ni = ny * wCols + nx;
        let allowed = 0, bits = dom;
        while (bits) {
          const lsb = bits & -bits;
          allowed |= COMPAT[31 - Math.clz32(lsb)][d];
          bits ^= lsb;
        }
        const nextDom = domains[ni] & allowed;
        if (nextDom !== domains[ni]) {
          domains[ni] = nextDom;
          if (nextDom === 0) return false;
          if (bitCount16(nextDom) === 1 && collapsed[ni] < 0) {
            collapsed[ni] = 31 - Math.clz32(nextDom);
            targetDirty = true;
          }
          queue.push(ni);
        }
      }
    }
    return true;
  }

  function stepOneWfc() {
    let bestI = -1, bestE = 999;
    for (let i = 0; i < wN; i++) {
      if (collapsed[i] >= 0) continue;
      const pc = bitCount16(domains[i]);
      if (pc <= 1) {
        if (pc === 1) { collapsed[i] = 31 - Math.clz32(domains[i]); targetDirty = true; }
        else { domains[i] = 0xFFFF; }
        continue;
      }
      const ent = pc + Math.random() * 0.35;
      if (ent < bestE) { bestE = ent; bestI = i; }
    }
    if (bestI < 0) return false;

    let totalW = 0, bits = domains[bestI];
    while (bits) { const lsb = bits & -bits; totalW += WEIGHTS[31 - Math.clz32(lsb)]; bits ^= lsb; }
    let pick = Math.random() * totalW, chosen = 0;
    bits = domains[bestI];
    while (bits) {
      const lsb = bits & -bits;
      const t = 31 - Math.clz32(lsb);
      pick -= WEIGHTS[t];
      if (pick <= 0) { chosen = t; break; }
      bits ^= lsb;
    }
    domains[bestI] = (1 << chosen);
    collapsed[bestI] = chosen;
    targetDirty = true;
    if (!propagate([bestI])) {
      const bx = bestI % wCols, by = (bestI / wCols) | 0;
      for (let dy = -1; dy <= 1; dy++)
        for (let dx = -1; dx <= 1; dx++) {
          const nx = bx + dx, ny = by + dy;
          if (nx >= 0 && nx < wCols && ny >= 0 && ny < wRows) {
            const ni = ny * wCols + nx;
            domains[ni] = 0xFFFF; collapsed[ni] = -1;
          }
        }
    }
    return true;
  }

  function solveAllFast() {
    let guard = wN * 2;
    while (guard-- > 0 && stepOneWfc()) {}
  }

  function dissolvePatch(cx, cy, rad) {
    const boundary = [];
    for (let y = Math.max(0, cy - rad - 1); y <= Math.min(wRows - 1, cy + rad + 1); y++) {
      for (let x = Math.max(0, cx - rad - 1); x <= Math.min(wCols - 1, cx + rad + 1); x++) {
        const dist = Math.hypot(x - cx, y - cy);
        const i = y * wCols + x;
        if (dist <= rad) {
          domains[i] = 0xFFFF;
          collapsed[i] = -1;
          // Flip ring polarity occasionally so new warm/cold eddies bud off naturally!
          if (Math.random() < 0.35) signGrid[i] = -signGrid[i];
          targetDirty = true;
        } else if (dist <= rad + 1.5 && collapsed[i] >= 0) {
          boundary.push(i);
        }
      }
    }
    propagate(boundary);
  }

  // Convert the real WFC-solved tile grid into a smooth geostrophic streamfunction heightfield
  function rebuildWfcScalarTarget() {
    targetDirty = false;
    // Collect active WFC vortex rings & current ridges
    const features = [];
    for (let wy = 0; wy < wRows; wy++) {
      for (let wx = 0; wx < wCols; wx++) {
        const i = wy * wCols + wx;
        const mask = collapsed[i];
        const u = (wx + 0.5) / wCols;
        const v = (wy + 0.5) / wRows;
        if (mask < 0) {
          features.push({ u, v, amp: 0.72 * signGrid[i], invR2: 95 });
        } else {
          const pc = POP[mask];
          if (pc === 1 || pc === 4) {
            // Warm-core or cold-core Gulf Stream eddy ring!
            features.push({ u, v, amp: (pc === 4 ? 1.15 : 0.88) * signGrid[i], invR2: pc === 4 ? 115 : 145 });
          } else if (pc === 2 && mask !== 5 && mask !== 10) {
            // Sweeping meander lobe
            features.push({ u, v, amp: 0.44 * signGrid[i], invR2: 75 });
          } else if (pc === 3) {
            features.push({ u, v, amp: 0.55 * signGrid[i], invR2: 90 });
          }
        }
      }
    }

    for (let gy = 0; gy < NY; gy++) {
      const v = gy / (NY - 1);
      for (let gx = 0; gx < NX; gx++) {
        const u = gx / (NX - 1);
        // Meandering diagonal Gulf Stream jet (bottom-left -> top-right) where contour lines crowd tightly!
        const meander = 0.085 * Math.sin(u * 9.5 + 0.8) + 0.045 * Math.sin(u * 18.0 - 1.2);
        const jetDist = (v - (0.76 - 0.56 * u + meander)) * 5.8;
        let psi = Math.tanh(jetDist) * 1.45;

        // Add all real WFC-solved eddy rings & current lobes
        for (let f = 0; f < features.length; f++) {
          const ft = features[f];
          const du = u - ft.u;
          const dv = (v - ft.v) * 0.62;
          const d2 = du * du + dv * dv;
          if (d2 < 0.09) psi += ft.amp * Math.exp(-d2 * ft.invR2);
        }
        tgtField[gy * NX + gx] = psi;
      }
    }
  }

  function renderContours() {
    ctx.clearRect(0, 0, cv.width, cv.height);
    const sx = cv.width / (FX - 1);
    const sy = cv.height / (FY - 1);

    // Subtle slow meandering phase wave so contours breathe serenely even while idle
    // Kept well under one contour interval (4.3 / 19 = 0.226). At the old 0.14 + 0.10 the offset
    // swung past a whole interval, so lines swept through each other's places and kept merging
    // and splitting at every saddle, back and forth, for as long as the page was open.
    const breathe = Math.sin(time * 0.55) * 0.05;
    const shift = Math.cos(time * 0.32) * 0.035;

    // 5 batched segment lists (one per gradient-crowding color band -> just 5 crisp stroke calls!)
    const segs = [[], [], [], [], []];
    const numLevels = 19;
    const minL = -2.15, maxL = 2.15;

    // Catmull-Rom midpoints (weights -1, 9, 9, -1 over 16): first along rows, then down columns.
    for (let y = 0; y < NY; y++) {
      const r = y * NX, o = y * FX;
      for (let x = 0; x < NX - 1; x++) {
        const p0 = curField[r + Math.max(0, x - 1)], p1 = curField[r + x], p2 = curField[r + x + 1], p3 = curField[r + Math.min(NX - 1, x + 2)];
        fineRows[o + x * 2] = p1;
        fineRows[o + x * 2 + 1] = (-p0 + 9 * p1 + 9 * p2 - p3) / 16;
      }
      fineRows[o + FX - 1] = curField[r + NX - 1];
    }
    // The drift is added per vertex. Adding it per cell gave neighbouring cells different values on
    // their shared edge, so each contour's segments failed to meet and the line looked broken.
    for (let fx = 0; fx < FX; fx++) {
      const du = breathe * Math.sin((fx / (FX - 1)) * 6.5 + time * 0.4);
      for (let y = 0; y < NY; y++) {
        const p1 = fineRows[y * FX + fx];
        fine[(y * 2) * FX + fx] = p1 + du + shift * Math.cos(((y * 2) / (FY - 1)) * 5.0 - time * 0.3);
        if (y < NY - 1) {
          const p0 = fineRows[Math.max(0, y - 1) * FX + fx], p2 = fineRows[(y + 1) * FX + fx], p3 = fineRows[Math.min(NY - 1, y + 2) * FX + fx];
          fine[(y * 2 + 1) * FX + fx] = (-p0 + 9 * p1 + 9 * p2 - p3) / 16 + du + shift * Math.cos(((y * 2 + 1) / (FY - 1)) * 5.0 - time * 0.3);
        }
      }
    }

    for (let gy = 0; gy < FY - 1; gy++) {
      const row0 = gy * FX, row1 = row0 + FX;
      for (let gx = 0; gx < FX - 1; gx++) {
        const v0 = fine[row0 + gx];
        const v1 = fine[row0 + gx + 1];
        const v2 = fine[row1 + gx + 1];
        const v3 = fine[row1 + gx];

        const cMin = Math.min(v0, v1, v2, v3);
        const cMax = Math.max(v0, v1, v2, v3);
        if (cMax < minL || cMin > maxL) continue;

        // Local gradient magnitude == contour crowding == current speed!
        const dfx = (v1 + v2 - v0 - v3) * 0.5;
        const dfy = (v3 + v2 - v0 - v1) * 0.5;
        const grad = Math.hypot(dfx, dfy) * 2; // fine cells are half the size, so differences are halved
        const normGrad = Math.min(1, grad * (compiling ? 4.3 : 3.6));
        const band = normGrad < 0.22 ? 0 : normGrad < 0.42 ? 1 : normGrad < 0.64 ? 2 : normGrad < 0.82 ? 3 : 4;
        const out = segs[band];

        const x0 = gx * sx, y0 = gy * sy;
        const lStart = Math.max(0, Math.floor(((cMin - minL) / (maxL - minL)) * numLevels));
        const lEnd = Math.min(numLevels, Math.ceil(((cMax - minL) / (maxL - minL)) * numLevels));

        for (let li = lStart; li <= lEnd; li++) {
          const lv = minL + (li / numLevels) * (maxL - minL);
          const idx = (v0 >= lv ? 8 : 0) | (v1 >= lv ? 4 : 0) | (v2 >= lv ? 2 : 0) | (v3 >= lv ? 1 : 0);
          const edges = MS_TABLE[idx];
          if (edges.length === 0) continue;

          for (let e = 0; e < edges.length; e += 2) {
            let ax, ay, bx, by;
            const eA = edges[e], eB = edges[e + 1];

            if (eA === 0) { const t = (lv - v0) / (v1 - v0 || 1e-6); ax = x0 + t * sx; ay = y0; }
            else if (eA === 1) { const t = (lv - v1) / (v2 - v1 || 1e-6); ax = x0 + sx; ay = y0 + t * sy; }
            else if (eA === 2) { const t = (lv - v3) / (v2 - v3 || 1e-6); ax = x0 + t * sx; ay = y0 + sy; }
            else { const t = (lv - v0) / (v3 - v0 || 1e-6); ax = x0; ay = y0 + t * sy; }

            if (eB === 0) { const t = (lv - v0) / (v1 - v0 || 1e-6); bx = x0 + t * sx; by = y0; }
            else if (eB === 1) { const t = (lv - v1) / (v2 - v1 || 1e-6); bx = x0 + sx; by = y0 + t * sy; }
            else if (eB === 2) { const t = (lv - v3) / (v2 - v3 || 1e-6); bx = x0 + t * sx; by = y0 + sy; }
            else { const t = (lv - v0) / (v3 - v0 || 1e-6); bx = x0; by = y0 + t * sy; }

            out.push(ax, ay, bx, by);
          }
        }
      }
    }

    ctx.lineCap = 'round';
    for (let b = 0; b < 5; b++) {
      const arr = segs[b];
      if (arr.length === 0) continue;
      ctx.strokeStyle = BANDS[b].col;
      ctx.lineWidth = BANDS[b].w;
      ctx.beginPath();
      for (let i = 0; i < arr.length; i += 4) {
        ctx.moveTo(arr[i], arr[i + 1]);
        ctx.lineTo(arr[i + 2], arr[i + 3]);
      }
      ctx.stroke();
    }
  }

  function frame() {
    rafId = null;
    if (!motionEnabled) return;
    time += compiling ? 0.020 : 0.0045;

    if (compiling) {
      if (Math.random() < 0.14) {
        sweepX = (sweepX + 1) % Math.max(1, wCols);
        dissolvePatch(sweepX, Math.floor(Math.random() * wRows), 1.8);
      }
      stepOneWfc();
      stepOneWfc();
    } else {
      stepOneWfc();
      idleTick++;
      if (idleTick > 420) {
        idleTick = 0;
        dissolvePatch(Math.floor(Math.random() * wCols), Math.floor(Math.random() * wRows), 1.4);
      }
    }

    if (targetDirty) rebuildWfcScalarTarget();

    // Silky-slow interpolation toward WFC target heightfield -> serene, majestic eddy morphing!
    const lerp = compiling ? 0.042 : boostFrames > 0 ? 0.05 : 0.008;
    if (boostFrames > 0) boostFrames--;
    for (let i = 0; i < curField.length; i++) {
      curField[i] += (tgtField[i] - curField[i]) * lerp;
    }

    renderContours();
    rafId = requestAnimationFrame(frame);
  }

  function syncMotionBtn() {
    const b = document.getElementById('btnMotion');
    if (!b) return;
    b.classList.toggle('is-on', motionEnabled);
    b.title = motionEnabled ? 'background motion: on' : 'background motion: off';
  }

  // Throw the whole field away and solve a fresh one. With motion on, the contours flow into the new
  // layout (briefly faster than the idle drift, so the click visibly does something). With motion off
  // there is no animation loop, so the new chart is drawn at once.
  let boostFrames = 0;
  function newBackground() {
    domains.fill(0xFFFF);
    collapsed.fill(-1);
    solveAllFast();
    rebuildWfcScalarTarget();
    if (motionEnabled) boostFrames = 120;
    else { curField.set(tgtField); renderContours(); }
  }
  document.getElementById('btnNewBg').onclick = newBackground;

  window.addEventListener('resize', resize);
  resize();
  syncMotionBtn();
  if (motionEnabled) rafId = requestAnimationFrame(frame);

  document.getElementById('btnMotion').onclick = () => {
    motionEnabled = !motionEnabled;
    localStorage.setItem('wfr_motion', motionEnabled ? '1' : '0');
    syncMotionBtn();
    if (motionEnabled) {
      if (!rafId) rafId = requestAnimationFrame(frame);
    } else {
      if (rafId) { cancelAnimationFrame(rafId); rafId = null; }
      renderContours(); // Freeze cleanly as a static cartographic chart
    }
  };

  return {
    setCompiling(active) {
      compiling = !!active;
      cv.classList.toggle('compiling', compiling && motionEnabled);
      if (!motionEnabled) return;
      if (compiling) {
        dissolvePatch(Math.floor(wCols * 0.35), Math.floor(wRows * 0.50), 2.2);
        dissolvePatch(Math.floor(wCols * 0.72), Math.floor(wRows * 0.45), 2.2);
      } else {
        solveAllFast();
        rebuildWfcScalarTarget();
      }
    }
  };
})();

initExamples();
</script>
</body>
</html>
""";
}
