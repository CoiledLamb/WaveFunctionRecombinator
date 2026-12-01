using WfrQud.Core;
using WfrQud.Export;
using WfrQud.Studio;
using WfrQud.Profiles;
using WfrQud.Tests;

bool zeroArgsLaunch = args.Length == 0;
string mode = zeroArgsLaunch ? "ui" : args[0].ToLowerInvariant();
if (mode is "help" or "--help" or "-h")
{
    Console.WriteLine("""
    WFR — Wave Function Recombination (AC-4 N=3 Overlapping WFC Bitmap Compiler)

    Usage:
      wfr ui [--port 5050]
          Launch the local drag-and-drop Web GUI with interactive pixel lock-mask brush.

      wfr compile --input <sample.png|.txt|.rpm> [options]
          Evolve a contradiction-free, dial-calibrated WFC sample PNG across all CPU threads.

    Options:
      --profile <repair|clusters|network|dungeon|custom.json>   Scoring profile (default: repair)
      --sym <1|2|4|8>                 Pattern symmetry (1=none, 2=flipX, 4=rotations, 8=D4)
      --n <2|3|4>                     Overlapping pattern size N (default 3; 4 = 2-tile-thick walls, 2 = coarse tile grammars)
      --periodic-input <true|false>   Wrap sample PNG edges when extracting N x N patches
      --periodic-output <true|false>  Wrap generated map edges (for seamless tileable outputs)
      --ground <color_index>          Pin bottom row to color index (side-view platformers/facades)
      --sky <color_index>             Pin top row to color index
      --closed <true|false>           Pin every edge of generated maps to the background color (closed dungeon frame; sky/ground rows win)
      --bg-color <color_index>        Background color (default: the most common border color)
      --floor-color <color_index>     Walkable floor for wall-rim scoring (default: found from the picture; turns on dungeon scoring)
      --wall-color <color_index>      Wall rim color (default: the color that rims the floor)
      --lock-mask <mask.png>          Protect bright pixels in mask.png from being edited
      --max-diffs <N>                 Maximum pixels WFR is allowed to edit
      --min-size <N> --max-size <N>   Target cluster / room tile area range
      --gen-w <W> --gen-h <H>         Generated map dimensions for open profiles
      --iters2 <N> --rollouts <K>     MAP-Elites iterations and rollouts per candidate
      --no-crop                       Disable automatic border padding trim
      --confirm <N>                   Fresh rolls a candidate must win again on before taking a grid slot (default 20, 0 = off)
      --audit <N>                     Fresh rolls per elite after the search; pass rates print as a 95% range (default 100, 0 = skip)
      --crossover <0..1>              Share of children made by splicing two parents' edits (default 0.15, 0 = off)
      --parents <a.png,b.png>         Hand-edited copies of the input (same size and colors) to splice from
      --zero-abort <N>                Stop screening a candidate after N rolls with no pass (default 4, 0 = off)

      wfr export --input <sample.png> [--n 3] [--sym 8] [--periodic-input true] [--periodic-output false] [--gen-w W --gen-h H] [--out <dir>]
          Write <name>.wfr.json (precompiled patterns, weights, CSR adjacency), a Gumin <name>.samples.xml snippet
          and samples/<name>.png, ready for game engines or Maxim Gumin's WaveFunctionCollapse.

      wfr truthcheck --input <sample> [compile options] [--truth 500]
          Run a compile, then re-measure every elite and the original with --truth fresh
          collapses and print how far the reported pass rates sit from that truth.

      wfr selftest [filter]
          Run the built-in tests (optionally only those whose name contains filter).
    """);
    return;
}

if (mode == "rollout-bench")
{
    RolloutBench.Run(args.Length > 1 ? int.Parse(args[1]) : 5);
    return;
}

if (mode == "entropy-bench")
{
    EntropyBench.Run(args.Length > 1 ? int.Parse(args[1]) : 3);
    return;
}

if (mode == "deadcheck-bench")
{
    DeadPatternBench.Run(quick: args.Contains("--quick"));
    return;
}

if (mode == "selftest")
{
    int failedTests = SelfTest.Run(args.Length > 1 ? args[1] : null);
    Environment.Exit(failedTests > 0 ? 1 : 0);
}

string? inputPath = GetArg(args, "--input");
string? lockMaskPath = GetArg(args, "--lock-mask");
string shapeName = (GetArg(args, "--shape") ?? "quarry").ToLowerInvariant();
string profileArg = GetArg(args, "--profile") ?? "repair";
int port = int.Parse(GetArg(args, "--port") ?? "5050");
int iters1 = int.Parse(GetArg(args, "--iters1") ?? "1600");
int iters2 = int.Parse(GetArg(args, "--iters2") ?? "1200");
int minRoom = int.Parse(GetArg(args, "--min-room") ?? GetArg(args, "--min-size") ?? "9");
int maxRoom = int.Parse(GetArg(args, "--max-room") ?? GetArg(args, "--max-size") ?? "45");
int? symOverride = GetArg(args, "--sym") is { } sv ? int.Parse(sv) : null;
int? genW = GetArg(args, "--gen-w") is { } gw ? int.Parse(gw) : null;
int? genH = GetArg(args, "--gen-h") is { } gh ? int.Parse(gh) : null;
int? maxDiffs = GetArg(args, "--max-diffs") is { } md ? int.Parse(md) : null;
bool? perInOverride = GetArg(args, "--periodic-input") is { } pi ? bool.Parse(pi) : null;
bool? perOutOverride = GetArg(args, "--periodic-output") is { } po ? bool.Parse(po) : null;
int? groundOverride = GetArg(args, "--ground") is { } gc ? int.Parse(gc) : null;
int? patternSizeOverride = GetArg(args, "--n") is { } nArg ? int.Parse(nArg) : null;
int? skyOverride = GetArg(args, "--sky") is { } skc ? int.Parse(skc) : null;
bool? closedOverride = GetArg(args, "--closed") is { } cb ? bool.Parse(cb) : null;
int? bgColorOverride = GetArg(args, "--bg-color") is { } bgc ? int.Parse(bgc) : null;
int? floorColorOverride = GetArg(args, "--floor-color") is { } fc ? int.Parse(fc) : null;
int? wallColorOverride = GetArg(args, "--wall-color") is { } wc ? int.Parse(wc) : null;
int rollouts = int.Parse(GetArg(args, "--rollouts") ?? "10");
int confirmRolls = int.Parse(GetArg(args, "--confirm") ?? "20");
int auditRolls = int.Parse(GetArg(args, "--audit") ?? "100");
double heatBias = double.Parse(GetArg(args, "--heat-bias") ?? WfrCompiler.DefaultHeatBias.ToString(System.Globalization.CultureInfo.InvariantCulture), System.Globalization.CultureInfo.InvariantCulture);
int capRedraws = int.Parse(GetArg(args, "--cap-redraws") ?? WfrCompiler.DefaultCapRedraws.ToString());
int zeroAbort = int.Parse(GetArg(args, "--zero-abort") ?? WfrCompiler.DefaultZeroPassAbort.ToString());
double crossoverRate = double.Parse(GetArg(args, "--crossover") ?? WfrCompiler.DefaultCrossoverRate.ToString(System.Globalization.CultureInfo.InvariantCulture), System.Globalization.CultureInfo.InvariantCulture);
string? parentPaths = GetArg(args, "--parents");
ulong searchSeed = ulong.Parse(GetArg(args, "--seed") ?? WfrCompiler.DefaultSeed.ToString());

string projectRoot = FindProjectRoot();
string outDir = Path.Combine(projectRoot, "output");
Directory.CreateDirectory(outDir);

static string FindProjectRoot()
{
    string[] probes = [
        Directory.GetCurrentDirectory(),
        AppContext.BaseDirectory,
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..")),
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."))
    ];
    foreach (var dir in probes)
    {
        if (Directory.Exists(Path.Combine(dir, "presets")) || Directory.Exists(Path.Combine(dir, "assets")))
            return dir;
    }
    return Directory.GetCurrentDirectory();
}

if (mode == "ui")
{
    string inputsDir = Path.Combine(projectRoot, "inputs");
    string presetsDir = Path.Combine(projectRoot, "presets", "warren_snippets");
    string assetsDir = Path.Combine(projectRoot, "assets");
    bool openBrowser = zeroArgsLaunch || args.Any(a => a.Equals("--open", StringComparison.OrdinalIgnoreCase));
    StudioServer.Run(port, inputsDir, presetsDir, assetsDir, openBrowser);
    return;
}

Console.WriteLine($"Wave Function Recombination (WFR-Qud) | Logical CPUs: {Environment.ProcessorCount}");
Console.WriteLine($"Output directory: {outDir}\n");

if (mode == "test1")
{
    Console.WriteLine("=== TEST 1: 1x1 Absolute Bitmap Recombination ===");
    var subject = inputPath is not null
        ? QudMapLoader.LoadSymbolGrid(inputPath)
        : shapeName == "star"
            ? QudMapLoader.ParseAscii("star_growth_1x1", Test1Recombination.StarGrowthSubjectAscii)
            : QudMapLoader.ParseAscii("stepped_quarry_1x1", Test1Recombination.DefaultQuarrySubjectAscii);

    var res1 = Test1Recombination.Run(subject, periodicSubject: true, iterations: iters1, rolloutsPerCandidate: 10);
    double collapses = res1.Archive.TotalEvaluated * 10.0;
    double cps = collapses / Math.Max(0.001, res1.Archive.Elapsed.TotalSeconds);

    Console.WriteLine($"  Subject: {subject.Name} ({subject.Width}x{subject.Height}) -> Factored via [{res1.LiftMode}] into {res1.Tileset.Count} tiles");
    Console.WriteLine($"  Exact reconstruction check: {(res1.ExactReconstructionValid ? "PASS (100% legal)" : "FAIL")}");
    Console.WriteLine($"  MAP-Elites: {res1.Archive.TotalEvaluated} candidates ({collapses:N0} WFC collapses in {res1.Archive.Elapsed.TotalSeconds:F2}s => {cps:N0} collapses/sec)");
    Console.WriteLine($"  Archive filled: {res1.Archive.FilledCells}/{res1.Archive.Config.BinsX * res1.Archive.Config.BinsY} cells");

    if (res1.Archive.BestOverall is { } best1)
    {
        Console.WriteLine($"  Best overall: fitness={best1.Outcome.Fitness:F2}, motif={best1.Outcome.BehaviorX:F3}, fg={best1.Outcome.BehaviorY * 100:F1}%, free_sprout={best1.Outcome.Metrics["free_sprout_pct"]:F0}%, contradictions={best1.Outcome.ContradictionRate * 100:F1}%");
        string jsonPath = Path.Combine(outDir, $"test1_{subject.Name}_tileset.json");
        QudExporter.ExportEliteToJson(res1.Tileset, best1, jsonPath);
        Console.WriteLine($"  Exported JSON: {jsonPath}");
        int freeIdx = best1.Outcome.SampleGrids.Length > 2 ? 2 : 0;
        Console.WriteLine($"  --- Sample Decoded Free Collapse ({best1.Outcome.SampleLabels[freeIdx]}) ---");
        PrintAsciiPreview(res1.Tileset, best1.Outcome.SampleGrids[freeIdx], best1.Outcome.SampleWidth, best1.Outcome.SampleHeight);

        // Render Test 1 showcase PNG (exact input subject, pinned-center growth, free collapse)
        string imgDir1 = Path.Combine(outDir, "images");
        var subjCanvas = PngRenderer.RenderSymbolSubject(subject, tileSize: 20);
        int offX = (best1.Outcome.SampleWidth - subject.Width) / 2;
        int offY = (best1.Outcome.SampleHeight - subject.Height) / 2;
        var pinCanvas = PngRenderer.RenderTest1Grid(
            res1.Tileset, best1.Outcome.SampleGrids[0], best1.Outcome.SampleWidth, best1.Outcome.SampleHeight,
            tileSize: 12, pinX: offX, pinY: offY, pinW: subject.Width, pinH: subject.Height);
        var freeCanvas = PngRenderer.RenderTest1Grid(
            res1.Tileset, best1.Outcome.SampleGrids[freeIdx], best1.Outcome.SampleWidth, best1.Outcome.SampleHeight,
            tileSize: 12);
        var t1Sheet = PngRenderer.ComposeGrid([subjCanvas, pinCanvas, freeCanvas], cols: 3, padding: 18);
        string t1Png = Path.Combine(imgDir1, $"test1_{subject.Name}_decode.png");
        t1Sheet.SavePng(t1Png);
        Console.WriteLine($"  Rendered PNG: {t1Png}");

        // Export exact char grids for authentic Qud 16x24 tile rendering
        var t1Dump = new
        {
            name = subject.Name,
            subject = Enumerable.Range(0, subject.Height).Select(y => new string(subject.Cells, y * subject.Width, subject.Width)).ToArray(),
            pinned = GridToBaseRows(res1.Tileset, best1.Outcome.SampleGrids[0], best1.Outcome.SampleWidth, best1.Outcome.SampleHeight),
            free = GridToBaseRows(res1.Tileset, best1.Outcome.SampleGrids[freeIdx], best1.Outcome.SampleWidth, best1.Outcome.SampleHeight),
            pinX = offX,
            pinY = offY,
            pinW = subject.Width,
            pinH = subject.Height
        };
        File.WriteAllText(Path.Combine(outDir, $"dump_test1_{subject.Name}.json"), System.Text.Json.JsonSerializer.Serialize(t1Dump, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
    }

    var topHot = res1.Archive.ContradictionHotspots.OrderByDescending(kv => kv.Value).Take(3).ToArray();
    if (topHot.Length > 0)
    {
        Console.WriteLine("  Top contradiction hotspots:");
        foreach (var kv in topHot)
            Console.WriteLine($"    - {kv.Key} ({kv.Value}x)");
    }

    string html1 = Path.Combine(outDir, $"report_test1_{subject.Name}.html");
    HtmlReportWriter.WriteReport(
        html1,
        $"Test 1 — Wave Function Recombination ({subject.Name})",
        $"Subject '{subject.Name}' ({subject.Width}x{subject.Height}) factored via [{res1.LiftMode}] into {res1.Tileset.Count} tiles & stress-tested across pinned-center + free collapses.",
        res1.Tileset,
        res1.Archive,
        subject: subject);
    Console.WriteLine($"  HTML archive viewer: {html1}\n");
}

byte[][]? LoadParents(IndexedBitmap input)
    => parentPaths is null ? null
       : parentPaths.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
           .Select(p => WfrCompiler.LoadParentPng(p, input)).ToArray();

(ProfileTargetConfig Profile, IndexedBitmap Bmp, bool[]? LockMask) PrepareCompile(string what)
{
    if (inputPath is null)
        throw new ArgumentException($"{what} requires --input <sample.png|.txt|.rpm> [--profile repair|clusters|network|dungeon|custom.json]");

    bool noCrop = args.Any(a => a.Equals("--no-crop", StringComparison.OrdinalIgnoreCase));
    var profile = ProfileLibrary.Resolve(profileArg, minRoom, maxRoom, symOverride, genW, genH, perInOverride, perOutOverride, groundOverride,
        bgColor: bgColorOverride, floorColor: floorColorOverride, wallColor: wallColorOverride);
    if (noCrop) profile = profile with { AutoCropBorder = false };
    if (skyOverride is { } skyC) profile = profile with { SkyColor = skyC };
    if (patternSizeOverride is { } nSize)
    {
        PatternWindow.Validate(nSize);
        profile = profile with { PatternSize = nSize };
    }
    if (closedOverride is { } closedB) profile = profile with { ClosedBorder = closedB };

    IndexedBitmap bmp = inputPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
        ? PngDecoder.LoadIndexedPng(inputPath, autoCropBorder: false)
        : PngDecoder.LoadIndexedFromSymbolGrid(QudMapLoader.LoadSymbolGrid(inputPath), autoCropBorder: false);

    bool[]? lockMask = lockMaskPath is not null
        ? WfrCompiler.LoadLockMaskPng(lockMaskPath, bmp.Width, bmp.Height)
        : null;

    return (profile, bmp, lockMask);
}

if (mode == "searchbench")
{
    // A/B the search itself: same input, several master seeds, one line per (variant, seed) with the
    // audited outcome. Machine-independent apart from the seconds column.
    var (profile, bmp, lockMask) = PrepareCompile("searchbench");
    int nSeeds = int.Parse(GetArg(args, "--seeds") ?? "3");
    var biases = (GetArg(args, "--heat-biases") ?? "0,0.5").Split(',').Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
    Console.WriteLine($"=== WFR SEARCH BENCH | Profile: {profile.Name} | {iters2} candidates | seeds {nSeeds} | cap redraws {capRedraws} | zero-abort {zeroAbort} | crossover {crossoverRate} ===");
    foreach (double hb in biases)
    {
        var rows = new List<(int Filled, double Best, double MeanFit, double MeanPass, long Coll)>();
        for (int si = 0; si < nSeeds; si++)
        {
            ulong sd = WfrCompiler.DefaultSeed + (ulong)si * 1000003UL;
            var r = WfrCompiler.Run(bmp, profile, iterations: iters2, rolloutsPerCandidate: rollouts, maxDiffs: maxDiffs, lockMask: lockMask, quiet: true, confirmRollouts: confirmRolls, auditRollouts: auditRolls, heatBias: hb, seed: sd, capRedraws: capRedraws, zeroPassAbort: zeroAbort, crossoverRate: crossoverRate, extraParents: LoadParents(bmp));
            var els = new List<WfrElite>();
            for (int y = 0; y < profile.BinsY; y++)
                for (int x = 0; x < profile.BinsX; x++)
                    if (r.Archive[x, y] is { } el) els.Add(el);
            double best = els.Count > 0 ? els.Max(e => e.Eval.Fitness) : 0;
            double meanFit = els.Count > 0 ? els.Average(e => e.Eval.Fitness) : 0;
            double meanPass = els.Count > 0 ? els.Average(e => e.Eval.SuccessRate) : 0;
            rows.Add((r.FilledCells, best, meanFit, meanPass, r.TotalCollapses));
            Console.WriteLine($"  bias={hb:F2} seed#{si} filled={r.FilledCells} best={best:F2} meanFit={meanFit:F2} meanPass={meanPass * 100:F1}% collapses={r.TotalCollapses:N0} capRedrawn={r.CapRedrawn} capGaveUp={r.CapGaveUp} crossed={r.Crossed} search={r.Elapsed.TotalSeconds:F1}s");
        }
        Console.WriteLine($"BENCH bias={hb:F2} filled={rows.Average(r => r.Filled):F1} best={rows.Average(r => r.Best):F2} meanFit={rows.Average(r => r.MeanFit):F2} meanPass={rows.Average(r => r.MeanPass) * 100:F1}% collapses={rows.Average(r => (double)r.Coll):N0}");
    }
    return;
}

if (mode == "truthcheck")
{
    var (profile, bmp, lockMask) = PrepareCompile("truthcheck");
    int truthRolls = int.Parse(GetArg(args, "--truth") ?? "500");
    Console.WriteLine($"=== WFR TRUTH CHECK | Profile: {profile.Name} | truth rolls: {truthRolls} ===");
    var totalSw = System.Diagnostics.Stopwatch.StartNew();
    var res = WfrCompiler.Run(bmp, profile, iterations: iters2, rolloutsPerCandidate: rollouts, maxDiffs: maxDiffs, lockMask: lockMask, quiet: true, confirmRollouts: confirmRolls, auditRollouts: auditRolls, heatBias: heatBias, seed: searchSeed, capRedraws: capRedraws, zeroPassAbort: zeroAbort, crossoverRate: crossoverRate, extraParents: LoadParents(bmp));
    double runSec = totalSw.Elapsed.TotalSeconds;
    Console.WriteLine($"  search {res.Elapsed.TotalSeconds:F1}s | whole run {runSec:F1}s | {res.TotalEvaluated} candidates | {res.TotalCollapses:N0} collapses | {res.FilledCells} elites");
    var t = TruthCheck.Run(res, truthRolls);
    TruthCheck.Print(t);
    return;
}

if (mode == "export")
{
    var (profile, bmp, _) = PrepareCompile("export");
    var bundle = EngineExport.Build(new EngineExport.Request(
        bmp.Name, bmp.Pixels, bmp.Width, bmp.Height, bmp.Palette, bmp.BackgroundColorIndex,
        profile.PatternSize, profile.Symmetry, profile.PeriodicInput, profile.PeriodicOutput,
        profile.GenWidth, profile.GenHeight, profile.GroundColor, profile.SkyColor, profile.ClosedBorder));
    string exportDir = GetArg(args, "--out") ?? Path.Combine(outDir, "export", bundle.BaseName);
    EngineExport.WriteTo(bundle, exportDir);
    Console.WriteLine($"Exported {bundle.PatternCount} patterns (N={profile.PatternSize}, symmetry {profile.Symmetry}) to {exportDir}");
    Console.WriteLine($"  {bundle.ModelFile}, {bundle.XmlFile}, samples/{bundle.SampleFile}");
    if (bundle.SizeClamped)
        Console.WriteLine($"  note: --gen-w/--gen-h kept to {EngineExport.MinOutSize}..{EngineExport.MaxOutSize} in the export");
    return;
}

if (mode == "slice")
{
    var (profile, bmp, _) = PrepareCompile("slice");
    var opt = new RoomSliceOptions
    {
        Symmetry = profile.Symmetry, PatternSize = profile.PatternSize,
        MinSide = int.Parse(GetArg(args, "--min-side") ?? "0"),
        MaxSide = int.Parse(GetArg(args, "--max-side") ?? "0"),
        Rollouts = int.Parse(GetArg(args, "--rollouts") ?? "32"),
        GenWidth = profile.GenWidth, GenHeight = profile.GenHeight,
        PeriodicOutput = profile.PeriodicOutput, Border = profile.Border,
    };
    var sw = System.Diagnostics.Stopwatch.StartNew();
    double scanMs = 0;
    var res = RoomSlicer.Slice(bmp.Pixels, bmp.Width, bmp.Height, bmp.Palette.Length, bmp.BackgroundColorIndex, opt, ev =>
    {
        switch (ev)
        {
            case RoomSliceEvent.Scanned s:
                scanMs = sw.Elapsed.TotalMilliseconds;
                Console.WriteLine($"scan: {s.Candidates:N0} rects (step {s.Step}), {s.Clean:N0} clean, {scanMs:F0} ms");
                break;
            case RoomSliceEvent.Kept k:
                Console.WriteLine($"  kept    {k.Room.Rect.X},{k.Room.Rect.Y} {k.Room.Rect.W}x{k.Room.Rect.H}  {k.Room.Patterns} patterns  {PassStats.Format(k.Room.Pass)}");
                break;
            case RoomSliceEvent.Skipped r:
                Console.WriteLine($"  skipped {r.Room.Rect.X},{r.Room.Rect.Y} {r.Room.Rect.W}x{r.Room.Rect.H}  {r.Room.Patterns} patterns  {PassStats.Format(r.Room.Pass)}");
                break;
        }
    });
    Console.WriteLine($"{res.Rooms.Length} rooms, sides {res.MinSide}..{res.MaxSide}, {res.Uncovered} of {bmp.Width * bmp.Height} cells uncovered, {sw.Elapsed.TotalMilliseconds:F0} ms total");
    if (GetArg(args, "--json") is { } jsonPath)
        File.WriteAllText(jsonPath, System.Text.Json.JsonSerializer.Serialize(new
        {
            w = bmp.Width, h = bmp.Height, pixels = bmp.Pixels.Select(b => (int)b),
            palette = bmp.Palette.Select(c => new[] { (int)c.R, c.G, c.B }),
            rooms = res.Rooms.Select(r => new[] { r.Rect.X, r.Rect.Y, r.Rect.W, r.Rect.H }),
            rejected = res.Rejected.Select(r => new[] { r.Rect.X, r.Rect.Y, r.Rect.W, r.Rect.H }),
        }));
    return;
}

if (mode == "compile")
{
    var (profile, bmp, lockMask) = PrepareCompile("compile");

    Console.WriteLine($"=== WFR GENERAL COMPILER | Profile: {profile.Name} ===");
    Console.WriteLine($"  {profile.Description}");

    // ctrl+c stops the search through its cancellation token (cores free within one batch) instead
    // of killing the process mid-batch; a second ctrl+c falls through to the default hard kill.
    using var stopCompile = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) =>
    {
        if (stopCompile.IsCancellationRequested) return;
        e.Cancel = true;
        stopCompile.Cancel();
        Console.Error.WriteLine("\n  stopping... (ctrl+c again to kill)");
    };
    WfrCompileResult res;
    try
    {
        res = WfrCompiler.Run(bmp, profile, iterations: iters2, rolloutsPerCandidate: rollouts, maxDiffs: maxDiffs, lockMask: lockMask, confirmRollouts: confirmRolls, auditRollouts: auditRolls, heatBias: heatBias, seed: searchSeed, capRedraws: capRedraws, zeroPassAbort: zeroAbort, crossoverRate: crossoverRate, extraParents: LoadParents(bmp), cancellationToken: stopCompile.Token);
    }
    catch (OperationCanceledException)
    {
        Console.WriteLine("  stopped. nothing was written.");
        Environment.Exit(130);
        return;
    }
    double totalCollapses = res.TotalCollapses;
    double cps = totalCollapses / Math.Max(0.001, res.Elapsed.TotalSeconds);

    Console.WriteLine($"  Finished {res.TotalEvaluated} bitmaps ({totalCollapses:N0} AC-4 collapses in {res.Elapsed.TotalSeconds:F2}s => {cps:N0} collapses/s)");
    Console.WriteLine($"  Archive filled: {res.FilledCells}/{profile.BinsX * profile.BinsY} cells");

    var elites = new List<WfrElite>();
    for (int y = 0; y < profile.BinsY; y++)
        for (int x = 0; x < profile.BinsX; x++)
            if (res.Archive[x, y] is { } el) elites.Add(el);

    var best = elites.OrderByDescending(e => e.Eval.Fitness).FirstOrDefault();
    string bmpOutDir = Path.Combine(outDir, "compiled", $"{res.Original.Name}_{profile.Name}");
    Directory.CreateDirectory(bmpOutDir);
    PngDecoder.SaveIndexedPng(res.Original.Pixels, res.Original.Width, res.Original.Height, res.Original.Palette, Path.Combine(bmpOutDir, "original.png"), res.Original.BackgroundColorIndex);

    if (best is null) Console.WriteLine("  No elite: no candidate ever passed.");
    if (best is not null)
    {
        Console.WriteLine($"  Best elite: fitness={best.Eval.Fitness:F2} | pass={PassText(best.Eval)} | {profile.AxisXKey}={best.Eval.AxisX:F2} | {profile.AxisYKey}={best.Eval.AxisY:F2} | patterns={best.Eval.PatternCount} | diffs={best.Eval.PixelDiffs}px");
        // a ctrl+c during the size curve just skips it; the search result still gets saved below
        SizePoint[] curve;
        try { curve = WfrCompiler.SizeCurve(best.Pixels, res.Original.Width, res.Original.Height, res.Original.Palette.Length, res.Original.BackgroundColorIndex, profile, cancellationToken: stopCompile.Token); }
        catch (OperationCanceledException) { curve = []; Console.WriteLine("  Size curve: skipped (stopped)"); }
        if (curve.Length > 0)
            Console.WriteLine("  Size curve: " + string.Join(" | ", curve.Select(p => $"{p.Width}x{p.Height} {PassStats.Format(p.Pass)}{(p.Clamped ? " (clamped)" : "")}")));
        string solvedPng = Path.Combine(bmpOutDir, "solved_best.png");
        PngDecoder.SaveIndexedPng(best.Pixels, res.Original.Width, res.Original.Height, res.Original.Palette, solvedPng, res.Original.BackgroundColorIndex);
        Console.WriteLine($"  Saved exact-palette PNG: {solvedPng}");

        // Render 2x2 Before/After + causal new-pattern-highlighted preview card!
        // Top row:    [Original Sample]  -> [Full-size Before Collapse]
        // Bottom row: [Solved Sample w/ red pixel diffs] -> [Full-size After Collapse w/ red outlines on cells using newly-invented 3x3 patterns!]
        if (best.Eval.SamplePixels.Length > 0)
        {
            var origModel = OverlappingModelNxN.Compile(
                res.Original.Pixels, res.Original.Width, res.Original.Height,
                res.Original.Palette.Length, res.Original.BackgroundColorIndex,
                periodicInput: profile.PeriodicInput, symmetry: profile.Symmetry, requireSolidBg: false, patternSize: profile.PatternSize);

            var origPatternSet = WfrCompiler.CollectPatternCodes(res.Original.Pixels, res.Original.Width, res.Original.Height, profile.Symmetry, profile.PeriodicInput, profile.PatternSize);

            // Generate a clean full-size Before collapse from the Original sample
            byte[] beforePixels = res.OriginalEval.SamplePixels.Length > 0
                ? res.OriginalEval.SamplePixels[0]
                : new byte[best.Eval.SampleWidth * best.Eval.SampleHeight];

            if (res.OriginalEval.SamplePixels.Length == 0 && origModel is not null)
            {
                var wsPrev = new OverlappingWorkspace();
                for (int a = 0; a < 20; a++)
                {
                    var rngPrev = new FastRng(0xB3F0_0001UL + (ulong)a * 7919UL);
                    if (OverlappingWfcSolver.SolveOpen(origModel, best.Eval.SampleWidth, best.Eval.SampleHeight, ref rngPrev, wsPrev, out byte[] sym, periodic: profile.PeriodicOutput, copyOutput: true, groundColor: profile.GroundColor))
                    {
                        beforePixels = sym;
                        break;
                    }
                }
            }

            // Compute mask of which cells in the After collapse use an N x N pattern invented by WFR's edits
            byte[] afterPixels = best.Eval.SamplePixels[0];
            var newPatMask = WfrCompiler.ComputeNovelPatternMask(afterPixels, best.Eval.SampleWidth, best.Eval.SampleHeight, origPatternSet, profile.PeriodicOutput, profile.PatternSize);

            var pOrig = RenderIndexedCanvas(res.Original.Pixels, res.Original.Width, res.Original.Height, res.Original.Palette, 18, null, null, res.LockMask, res.Original.BackgroundColorIndex);
            var pBefore = RenderIndexedCanvas(beforePixels, best.Eval.SampleWidth, best.Eval.SampleHeight, res.Original.Palette, 10, null, null, null, res.Original.BackgroundColorIndex);
            var pSolved = RenderIndexedCanvas(best.Pixels, res.Original.Width, res.Original.Height, res.Original.Palette, 18, res.Original.Pixels, null, res.LockMask, res.Original.BackgroundColorIndex);
            var pAfter = RenderIndexedCanvas(afterPixels, best.Eval.SampleWidth, best.Eval.SampleHeight, res.Original.Palette, 10, null, newPatMask, null, res.Original.BackgroundColorIndex);

            var sheet = ComposeBeforeAfterCard(pOrig, pBefore, pSolved, pAfter, padding: 18);
            string prevPath = Path.Combine(bmpOutDir, "preview.png");
            sheet.SavePng(prevPath);
            Console.WriteLine($"  Saved 2x2 Before/After + causal diff preview: {prevPath}");
        }
    }

    Console.WriteLine($"  Original: pass={PassText(res.OriginalEval)}");

    string htmlPath = Path.Combine(outDir, $"report_wfr_{res.Original.Name}_{profile.Name}.html");
    WfrHtmlViewer.WriteReport(htmlPath, res);
    Console.WriteLine($"  Interactive HTML archive (with Download 1:1 PNG): {htmlPath}\n");
}

// "98% (93–99%, n=100)", with "provisional" when the numbers are still the search-time ones.
static string PassText(WfrEval ev)
{
    string txt = PassStats.Format(PassStats.Wilson(ev.Passes, ev.Rolls));
    return ev.Audited ? txt : txt + " provisional";
}

static PngRenderer.PixelCanvas RenderIndexedCanvas(byte[] pixels, int w, int h, PngRenderer.Rgba[] palette, int scale, byte[]? diffAgainst, bool[]? highlightMask, bool[]? lockMask, byte bgColor = 0)
{
    var c = new PngRenderer.PixelCanvas(w * scale, h * scale, palette[bgColor < palette.Length ? bgColor : 0]);
    var diffCol = new PngRenderer.Rgba(255, 72, 36);
    var lockCol = new PngRenderer.Rgba(78, 205, 196);
    for (int y = 0; y < h; y++)
    {
        for (int x = 0; x < w; x++)
        {
            int i = y * w + x;
            c.FillRect(x * scale, y * scale, scale, scale, palette[pixels[i]]);
            if (lockMask is not null && lockMask[i])
                c.DrawBorder(x * scale + 1, y * scale + 1, scale - 2, scale - 2, lockCol);
            bool hl = (diffAgainst is not null && pixels[i] != diffAgainst[i])
                   || (highlightMask is not null && highlightMask[i]);
            if (hl)
            {
                c.DrawBorder(x * scale, y * scale, scale, scale, diffCol);
                if (scale >= 12)
                    c.DrawBorder(x * scale + 1, y * scale + 1, scale - 2, scale - 2, diffCol);
            }
        }
    }
    return c;
}

static PngRenderer.PixelCanvas ComposeBeforeAfterCard(
    PngRenderer.PixelCanvas origBmp,
    PngRenderer.PixelCanvas beforeMap,
    PngRenderer.PixelCanvas solvedBmp,
    PngRenderer.PixelCanvas afterMap,
    int padding = 18)
{
    int leftW = Math.Max(origBmp.Width, solvedBmp.Width);
    int rightW = Math.Max(beforeMap.Width, afterMap.Width);
    int row1H = Math.Max(origBmp.Height, beforeMap.Height);
    int row2H = Math.Max(solvedBmp.Height, afterMap.Height);

    int totalW = padding * 3 + leftW + rightW;
    int totalH = padding * 3 + row1H + row2H;

    var sheet = new PngRenderer.PixelCanvas(totalW, totalH, new PngRenderer.Rgba(10, 14, 19));
    var frame = new PngRenderer.Rgba(58, 76, 94);
    var div = new PngRenderer.Rgba(36, 49, 62);

    void Place(PngRenderer.PixelCanvas p, int x, int y)
    {
        sheet.Blit(p, x, y);
        sheet.DrawBorder(x - 2, y - 2, p.Width + 4, p.Height + 4, frame);
    }

    // Row 1: Original Sample -> Before Collapse
    Place(origBmp, padding + (leftW - origBmp.Width) / 2, padding + (row1H - origBmp.Height) / 2);
    Place(beforeMap, padding * 2 + leftW, padding + (row1H - beforeMap.Height) / 2);

    // Subtle horizontal separator between Before and After rows
    sheet.FillRect(padding, padding + row1H + padding / 2, totalW - 2 * padding, 1, div);

    // Row 2: Solved Sample (red edits) -> After Collapse (red outlines on newly unlocked 3x3 patterns!)
    int y2 = padding * 2 + row1H;
    Place(solvedBmp, padding + (leftW - solvedBmp.Width) / 2, y2 + (row2H - solvedBmp.Height) / 2);
    Place(afterMap, padding * 2 + leftW, y2 + (row2H - afterMap.Height) / 2);

    return sheet;
}

static string? GetArg(string[] args, string flag)
{
    for (int i = 0; i < args.Length - 1; i++)
        if (args[i].Equals(flag, StringComparison.OrdinalIgnoreCase))
            return args[i + 1];
    return null;
}

static void PrintAsciiPreview(Tileset ts, int[] grid, int w, int h)
{
    Console.WriteLine("  --- Sample Free Collapse Preview ---");
    for (int y = 0; y < h; y++)
    {
        var chars = new char[w];
        for (int x = 0; x < w; x++)
            chars[x] = ts.Tiles[grid[y * w + x]].Glyph;
        Console.WriteLine("  " + new string(chars));
    }
}

static string[] GridToBaseRows(Tileset ts, int[] grid, int w, int h)
{
    var rows = new string[h];
    for (int y = 0; y < h; y++)
    {
        var buf = new char[w];
        for (int x = 0; x < w; x++)
            buf[x] = ts.Tiles[grid[y * w + x]].BaseSymbol;
        rows[y] = new string(buf);
    }
    return rows;
}

