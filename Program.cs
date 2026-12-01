using WfrQud.Core;
using WfrQud.Export;
using WfrQud.Profiles;
using WfrQud.Tests;

bool zeroArgsLaunch = args.Length == 0;
string mode = zeroArgsLaunch ? "ui" : args[0].ToLowerInvariant();
if (mode is "help" or "--help" or "-h")
{
    Console.WriteLine("""
    WFR — Wave Function Recombination (AC-4 N=3 Overlapping WFC Bitmap Compiler)

    Usage:
      wfr ui [--port 5050] [--hostpool <dir>]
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
      --canyon                        Carve into canyon masks instead of an open rectangle (dungeon / wall-rim profiles)
      --hostpool <dir> --canyons <N>  Caves of Qud hostpool JSON directory for --canyon (default: 6 synthetic 80x25 canyons)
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
string? hostPoolDir = GetArg(args, "--hostpool");
int port = int.Parse(GetArg(args, "--port") ?? "5050");
int canyonCount = int.Parse(GetArg(args, "--canyons") ?? "8");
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
    string? defaultHp = hostPoolDir;
    if (defaultHp is null && OperatingSystem.IsWindows())
    {
        string guess = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "..", "LocalLow", "Freehold Games", "CavesOfQud", "TFWarrenDumps", "hostpool");
        if (Directory.Exists(guess)) defaultHp = Path.GetFullPath(guess);
    }
    bool openBrowser = zeroArgsLaunch || args.Any(a => a.Equals("--open", StringComparison.OrdinalIgnoreCase));
    WfrWebServer.Run(port, inputsDir, presetsDir, assetsDir, defaultHp, openBrowser);
    return;
}

Console.WriteLine($"Wave Function Recombination (WFR-Qud) | Logical CPUs: {Environment.ProcessorCount}");
Console.WriteLine($"Output directory: {outDir}\n");

if (mode is "test1" or "both")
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

if (mode is "test2" or "both")
{
    Console.WriteLine($"=== TEST 2: Qud Canyon Rock-Carving (Rooms in [{minRoom}..{maxRoom}] tiles, 0 Breaches) ===");
    CanyonMask[] canyons;
    string sourceDesc;
    if (hostPoolDir is not null)
    {
        canyons = QudMapLoader.LoadQudHostPool(hostPoolDir, maxCount: canyonCount, minCarvable: 400);
        sourceDesc = $"real Qud hostpool ({canyons.Length} stratified zones from {hostPoolDir})";
    }
    else if (inputPath is not null)
    {
        canyons = [QudMapLoader.FromSymbolGridToCanyon(QudMapLoader.LoadSymbolGrid(inputPath))];
        sourceDesc = $"single input ({inputPath})";
    }
    else
    {
        canyons = QudMapLoader.GenerateQudCanyonSuite(count: 6, width: 80, height: 25);
        sourceDesc = "6 synthetic 80x25 canyons";
    }

    Console.WriteLine($"  Source: {sourceDesc}");
    foreach (var c in canyons)
        Console.WriteLine($"    - {c.Name}: {c.CarvableCount} carvable rock tiles across {c.RockIslandCount} rock mesa(s)");

    int seedsPerCanyon = 2;
    var res2 = Test2CanyonCarving.Run(canyons, minRoomArea: minRoom, maxRoomArea: maxRoom, iterations: iters2, seedsPerCanyon: seedsPerCanyon);
    double collapses = res2.Archive.TotalEvaluated * canyons.Length * seedsPerCanyon;
    double cps = collapses / Math.Max(0.001, res2.Archive.Elapsed.TotalSeconds);

    Console.WriteLine($"  Canyon suite: {canyons.Length} x 80x25 masks | Tileset: {res2.Tileset.Count} tiles ({res2.Tileset.GroupCount - 1} tunable dial groups)");
    Console.WriteLine($"  MAP-Elites: {res2.Archive.TotalEvaluated} candidates ({collapses:N0} 80x25 collapses in {res2.Archive.Elapsed.TotalSeconds:F2}s => {cps:N0} collapses/sec)");
    Console.WriteLine($"  Archive filled: {res2.Archive.FilledCells}/{res2.Archive.Config.BinsX * res2.Archive.Config.BinsY} cells");

    if (res2.Archive.BestOverall is { } best2)
    {
        Console.WriteLine($"  Best overall: fitness={best2.Outcome.Fitness:F2}, coverage={best2.Outcome.BehaviorX:F1}%, rooms_in_range={best2.Outcome.BehaviorY:F1}, conn={best2.Outcome.Metrics["connectivity_pct"]:F1}%, breaches={best2.Outcome.Metrics["breaches"]}");
        string jsonPath = Path.Combine(outDir, "test2_best_tileset.json");
        QudExporter.ExportEliteToJson(res2.Tileset, best2, jsonPath);
        Console.WriteLine($"  Exported JSON: {jsonPath}");

        // Also find the highest-scoring braided dense warren in the archive!
        var maxPack = Enumerable.Range(0, res2.Archive.Config.BinsX)
            .SelectMany(x => Enumerable.Range(0, res2.Archive.Config.BinsY).Select(y => res2.Archive.Grid[x, y]))
            .Where(c => c is not null && c.Outcome.Metrics["connectivity_pct"] >= 85.0 && c.Outcome.ContradictionRate <= 0.15 && c.Outcome.BehaviorX >= 35.0)
            .OrderByDescending(c => c!.Outcome.Fitness + c.Outcome.BehaviorY * 2.5 + c.Outcome.BehaviorX * 0.25)
            .FirstOrDefault();

        if (maxPack is not null)
        {
            Console.WriteLine($"  Top braided warren (>=85% conn, >=35% mesa cov): score={maxPack.Outcome.Fitness:F1}, mesa_cov={maxPack.Outcome.BehaviorX:F1}%, conn_rooms={maxPack.Outcome.BehaviorY:F1}, loops={maxPack.Outcome.Metrics["loop_rooms_pct"]:F0}%, dead_ends={maxPack.Outcome.Metrics["dead_end_pct"]:F1}%, hall={maxPack.Outcome.Metrics["hallway_pct"]:F1}%, breaches={maxPack.Outcome.Metrics["breaches"]}");
            PrintAsciiPreview(res2.Tileset, maxPack.Outcome.SampleGrids[0], maxPack.Outcome.SampleWidth, maxPack.Outcome.SampleHeight);

            // Render high-res PNG images:
            // 1) 6-canyon showcase of the winning braided warren across 6 distinct real Qud canyons
            // 2) 4-step MAP-Elites Dial Spectrum carved into the SAME large Qud canyon (sparse -> balanced -> dense -> max)
            string imgDir2 = Path.Combine(outDir, "images");
            RenderTest2PngSuite(res2, maxPack, canyons, minRoom, maxRoom, imgDir2);

            if (hostPoolDir is not null)
            {
                Console.WriteLine("\n  === Full Hostpool Stress-Test (ALL eligible zones in hostpool) ===");
                var allHosts = QudMapLoader.LoadQudHostPool(hostPoolDir, maxCount: 1000, minCarvable: 200);
                var bench = Test2CanyonCarving.BenchmarkAcrossFullPool(res2.Tileset, maxPack.Genome, allHosts, minRoom, maxRoom, seedsPerHost: 4);
                Console.WriteLine($"  Tested across ALL {bench.HostCount} eligible real Qud canyon hosts x {bench.SeedsPerHost} seeds = {bench.TotalRollouts:N0} collapses");
                Console.WriteLine($"  Runtime: {bench.ElapsedSeconds:F2}s => {bench.CollapsesPerSec:N0} 80x25 collapses/sec!");
                Console.WriteLine($"  Success rate: {100.0 * bench.Successes / bench.TotalRollouts:F2}% | Total breaches: {bench.Breaches}");
                Console.WriteLine($"  Mean across entire hostpool: mesa_cov={bench.AvgMesaCoveragePct:F1}%, conn_rooms={bench.AvgConnRoomsInRange:F1}, conn={bench.AvgConnectivityPct:F1}%, loops={bench.AvgLoopRoomsPct:F1}%, dead_ends={bench.AvgDeadEndPct:F1}%");
            }
        }
    }

    string html2 = Path.Combine(outDir, "report_test2.html");
    HtmlReportWriter.WriteReport(
        html2,
        "Test 2 — Caves of Qud Canyon Rock-Carving Archive",
        $"32-thread MAP-Elites tuning {res2.Tileset.Count} Simple Tiled WFC shapes across {canyons.Length} Qud 80×25 canyons (target room size: {minRoom}–{maxRoom} tiles, 0 cliff breaches).",
        res2.Tileset,
        res2.Archive,
        canyons: canyons);
    Console.WriteLine($"  HTML archive viewer: {html2}\n");
}

if (mode == "recombine-canyon")
{
    if (inputPath is null)
        throw new ArgumentException("recombine-canyon requires --input <path_to_subject.txt|.rpm>");

    Console.WriteLine($"=== TEST 3: Subject-to-Canyon Recombination (Rooms in [{minRoom}..{maxRoom}], 0 Breaches) ===");
    var subject = QudMapLoader.LoadSymbolGrid(inputPath);
    CanyonMask[] canyons = hostPoolDir is not null
        ? QudMapLoader.LoadQudHostPool(hostPoolDir, maxCount: canyonCount, minCarvable: 400)
        : QudMapLoader.GenerateQudCanyonSuite(count: 6, width: 80, height: 25);

    int seedsPerCanyon = 2;
    var res3 = Test3SubjectIntoCanyon.Run(subject, canyons, minRoomArea: minRoom, maxRoomArea: maxRoom, iterations: iters2, seedsPerCanyon: seedsPerCanyon);
    double collapses = res3.Archive.TotalEvaluated * canyons.Length * seedsPerCanyon;
    double cps = collapses / Math.Max(0.001, res3.Archive.Elapsed.TotalSeconds);

    Console.WriteLine($"  Subject: {subject.Name} ({subject.Width}x{subject.Height}) -> {res3.Tileset.Count - 1} contextual tiles (+1 CanyonAir) | Exact check: {(res3.ExactReconstructionValid ? "PASS" : "FAIL")}");
    Console.WriteLine($"  MAP-Elites: {res3.Archive.TotalEvaluated} candidates ({collapses:N0} 80x25 collapses in {res3.Archive.Elapsed.TotalSeconds:F2}s => {cps:N0} collapses/sec)");
    Console.WriteLine($"  Archive filled: {res3.Archive.FilledCells}/{res3.Archive.Config.BinsX * res3.Archive.Config.BinsY} cells");

    var topElite = Enumerable.Range(0, res3.Archive.Config.BinsX)
        .SelectMany(x => Enumerable.Range(0, res3.Archive.Config.BinsY).Select(y => res3.Archive.Grid[x, y]))
        .Where(c => c is not null && c.Outcome.ContradictionRate <= 0.25 && c.Outcome.BehaviorX >= 25.0)
        .OrderByDescending(c => c!.Outcome.Fitness + c.Outcome.BehaviorY * 2.0 + c.Outcome.BehaviorX * 0.2)
        .FirstOrDefault() ?? res3.Archive.BestOverall;

    if (topElite is not null)
    {
        Console.WriteLine($"  Top recombined canyon warren: score={topElite.Outcome.Fitness:F1}, mesa_cov={topElite.Outcome.BehaviorX:F1}%, conn_rooms={topElite.Outcome.BehaviorY:F1}, conn={topElite.Outcome.Metrics["connectivity_pct"]:F1}%, hall={topElite.Outcome.Metrics["hallway_pct"]:F1}%, contradictions={topElite.Outcome.ContradictionRate * 100:F1}%, breaches={topElite.Outcome.Metrics["breaches"]}");
        string jsonPath = Path.Combine(outDir, $"test3_{subject.Name}_canyon_tileset.json");
        QudExporter.ExportEliteToJson(res3.Tileset, topElite, jsonPath);
        Console.WriteLine($"  Exported JSON: {jsonPath}");

        // Dump renders for authentic 16x24 Qud tile rendering
        var ts = res3.Tileset;
        var adj = topElite.Genome.AdjacencyOverride ?? ts.Adjacency;
        var weights = ts.ExpandGroupWeights(topElite.Genome.GroupWeights);
        UInt128 rockMask = ts.MaskForBaseSymbol('#');
        UInt128 airMask = ts.MaskForRole(TileRole.Air);
        var ws = new WfcWorkspace();

        var showcaseDumps = new List<object>();
        int pickCount = Math.Min(6, canyons.Length);
        for (int i = 0; i < pickCount; i++)
        {
            int cIdx = (int)Math.Round(i * (canyons.Length - 1.0) / Math.Max(1, pickCount - 1));
            var mask = canyons[cIdx];
            var pins = mask.BuildPinMasks(ts, rockMask, airMask);
            for (int attempt = 0; attempt < 40; attempt++)
            {
                var rng = new FastRng(0xF00D_0001UL + (ulong)i * 7919UL + (ulong)attempt * 9973UL);
                var r = BitmaskWfc.Solve(ts, weights, adj, mask.Width, mask.Height, ref rng, ws, pinnedMasks: pins, copyOutput: true);
                if (r.Succeeded)
                {
                    var st = Evaluator.AnalyzeCanyonCarving(ts, r.Grid, mask, minRoom, maxRoom, ws: ws, captureCellTags: false);
                    showcaseDumps.Add(new
                    {
                        name = mask.Name,
                        label = $"{mask.Name} | mesa cov {st.CoveragePct:F0}% | {st.ConnectedRoomsInRange} rooms | conn {st.LargestComponentRatio * 100:F0}%",
                        w = mask.Width,
                        h = mask.Height,
                        cells = BuildQudRenderRows(ts, r.Grid, mask)
                    });
                    break;
                }
            }
        }

        // Also dump 4-step dial spectrum on the same large real canyon
        var allElites = Enumerable.Range(0, res3.Archive.Config.BinsX)
            .SelectMany(x => Enumerable.Range(0, res3.Archive.Config.BinsY).Select(y => res3.Archive.Grid[x, y]))
            .Where(c => c is not null && c.Outcome.ContradictionRate <= 0.30)
            .Cast<ArchiveCell>()
            .ToList();

        double[] targetCovs = [25.0, 42.0, 58.0, 74.0];
        var spectrumDumps = new List<object>();
        var heroCanyon = canyons[canyons.Length > 2 ? canyons.Length - 2 : 0];
        var heroPins = heroCanyon.BuildPinMasks(ts, rockMask, airMask);

        foreach (double tc in targetCovs)
        {
            var match = allElites.OrderBy(e => Math.Abs(e.Outcome.BehaviorX - tc) - e.Outcome.Fitness * 0.15).FirstOrDefault();
            if (match is null) continue;
            var mw = ts.ExpandGroupWeights(match.Genome.GroupWeights);
            var ma = match.Genome.AdjacencyOverride ?? ts.Adjacency;
            for (int attempt = 0; attempt < 40; attempt++)
            {
                var rng = new FastRng(0xC0DE_0001UL + (ulong)(tc * 100) + (ulong)attempt * 9973UL);
                var r = BitmaskWfc.Solve(ts, mw, ma, heroCanyon.Width, heroCanyon.Height, ref rng, ws, pinnedMasks: heroPins, copyOutput: true);
                if (r.Succeeded)
                {
                    var st = Evaluator.AnalyzeCanyonCarving(ts, r.Grid, heroCanyon, minRoom, maxRoom, ws: ws, captureCellTags: false);
                    spectrumDumps.Add(new
                    {
                        name = $"{heroCanyon.Name}_cov{tc:F0}",
                        label = $"Dial ~{tc:F0}% -> cov {st.CoveragePct:F0}% | {st.ConnectedRoomsInRange} rooms | hall {st.HallwayRatio * 100:F0}% | conn {st.LargestComponentRatio * 100:F0}%",
                        w = heroCanyon.Width,
                        h = heroCanyon.Height,
                        cells = BuildQudRenderRows(ts, r.Grid, heroCanyon)
                    });
                    break;
                }
            }
        }

        string dumpPath = Path.Combine(outDir, $"dump_recombine_canyon_{subject.Name}.json");
        File.WriteAllText(dumpPath, System.Text.Json.JsonSerializer.Serialize(new { showcase = showcaseDumps, spectrum = spectrumDumps }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"  Exported render dump: {dumpPath}");
    }

    string html3 = Path.Combine(outDir, $"report_recombine_canyon_{subject.Name}.html");
    HtmlReportWriter.WriteReport(
        html3,
        $"WFR Subject-to-Canyon — {subject.Name}",
        $"Recombined {subject.Width}×{subject.Height} '{subject.Name}' bitmap into {res3.Tileset.Count - 1} contextual tiles and carved into {canyons.Length} real Qud 80×25 canyons (0 breaches).",
        res3.Tileset,
        res3.Archive,
        subject: subject,
        canyons: canyons);
    Console.WriteLine($"  HTML archive viewer: {html3}\n");
}

byte[][]? LoadParents(IndexedBitmap input)
    => parentPaths is null ? null
       : parentPaths.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
           .Select(p => WfrCompiler.LoadParentPng(p, input)).ToArray();

(ProfileTargetConfig Profile, IndexedBitmap Bmp, bool[]? LockMask, CanyonMask[]? Canyons) PrepareCompile(string what)
{
    if (inputPath is null)
        throw new ArgumentException($"{what} requires --input <sample.png|.txt|.rpm> [--profile repair|clusters|network|dungeon|custom.json] [--canyon]");

    bool noCrop = args.Any(a => a.Equals("--no-crop", StringComparison.OrdinalIgnoreCase));
    var profile = ProfileLibrary.Resolve(profileArg, minRoom, maxRoom, symOverride, genW, genH, perInOverride, perOutOverride, groundOverride,
        bgColor: bgColorOverride, floorColor: floorColorOverride, wallColor: wallColorOverride,
        canyon: args.Any(a => a.Equals("--canyon", StringComparison.OrdinalIgnoreCase)));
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

    CanyonMask[]? canyons = null;
    if (profile.Mode == "canyon")
    {
        canyons = hostPoolDir is not null
            ? QudMapLoader.LoadQudHostPool(hostPoolDir, maxCount: canyonCount, minCarvable: 400)
            : QudMapLoader.GenerateQudCanyonSuite(count: 6, width: 80, height: 25);
    }
    return (profile, bmp, lockMask, canyons);
}

if (mode == "searchbench")
{
    // A/B the search itself: same input, several master seeds, one line per (variant, seed) with the
    // audited outcome. Machine-independent apart from the seconds column.
    var (profile, bmp, lockMask, canyons) = PrepareCompile("searchbench");
    int nSeeds = int.Parse(GetArg(args, "--seeds") ?? "3");
    var biases = (GetArg(args, "--heat-biases") ?? "0,0.5").Split(',').Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
    Console.WriteLine($"=== WFR SEARCH BENCH | Profile: {profile.Name} | {iters2} candidates | seeds {nSeeds} | cap redraws {capRedraws} | zero-abort {zeroAbort} | crossover {crossoverRate} ===");
    foreach (double hb in biases)
    {
        var rows = new List<(int Filled, double Best, double MeanFit, double MeanPass, long Coll)>();
        for (int si = 0; si < nSeeds; si++)
        {
            ulong sd = WfrCompiler.DefaultSeed + (ulong)si * 1000003UL;
            var r = WfrCompiler.Run(bmp, profile, canyons, iterations: iters2, rolloutsPerCandidate: rollouts, maxDiffs: maxDiffs, lockMask: lockMask, quiet: true, confirmRollouts: confirmRolls, auditRollouts: auditRolls, heatBias: hb, seed: sd, capRedraws: capRedraws, zeroPassAbort: zeroAbort, crossoverRate: crossoverRate, extraParents: LoadParents(bmp));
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
    var (profile, bmp, lockMask, canyons) = PrepareCompile("truthcheck");
    int truthRolls = int.Parse(GetArg(args, "--truth") ?? "500");
    Console.WriteLine($"=== WFR TRUTH CHECK | Profile: {profile.Name} ({profile.Mode}) | truth rolls: {truthRolls} ===");
    var totalSw = System.Diagnostics.Stopwatch.StartNew();
    var res = WfrCompiler.Run(bmp, profile, canyons, iterations: iters2, rolloutsPerCandidate: rollouts, maxDiffs: maxDiffs, lockMask: lockMask, quiet: true, confirmRollouts: confirmRolls, auditRollouts: auditRolls, heatBias: heatBias, seed: searchSeed, capRedraws: capRedraws, zeroPassAbort: zeroAbort, crossoverRate: crossoverRate, extraParents: LoadParents(bmp));
    double runSec = totalSw.Elapsed.TotalSeconds;
    Console.WriteLine($"  search {res.Elapsed.TotalSeconds:F1}s | whole run {runSec:F1}s | {res.TotalEvaluated} candidates | {res.TotalCollapses:N0} collapses | {res.FilledCells} elites");
    var t = TruthCheck.Run(res, truthRolls);
    TruthCheck.Print(t);
    return;
}

if (mode == "export")
{
    var (profile, bmp, _, _) = PrepareCompile("export");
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

if (mode == "compile")
{
    var (profile, bmp, lockMask, canyons) = PrepareCompile("compile");

    Console.WriteLine($"=== WFR GENERAL COMPILER | Profile: {profile.Name} ({profile.Mode}) ===");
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
        res = WfrCompiler.Run(bmp, profile, canyons, iterations: iters2, rolloutsPerCandidate: rollouts, maxDiffs: maxDiffs, lockMask: lockMask, confirmRollouts: confirmRolls, auditRollouts: auditRolls, heatBias: heatBias, seed: searchSeed, capRedraws: capRedraws, zeroPassAbort: zeroAbort, crossoverRate: crossoverRate, extraParents: LoadParents(bmp), cancellationToken: stopCompile.Token);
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
        if (best.Eval.SamplePixels.Length > 0 && profile.Mode == "open")
        {
            var origModel = OverlappingModel3x3.Compile(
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

if (mode == "solve-bitmap")
{
    if (inputPath is null)
        throw new ArgumentException("solve-bitmap requires --input <path_to_sample.png|.txt|.rpm>");

    bool noCrop = args.Any(a => a.Equals("--no-crop", StringComparison.OrdinalIgnoreCase));
    Console.WriteLine($"=== WFR BITMAP COMPILER (AC-4 N=3 D4 Overlapping WFC | Rooms [{minRoom}..{maxRoom}]) ===");
    var subject = QudMapLoader.LoadSymbolGrid(inputPath, autoCropPng: !noCrop);
    CanyonMask[] canyons = hostPoolDir is not null
        ? QudMapLoader.LoadQudHostPool(hostPoolDir, maxCount: canyonCount, minCarvable: 400)
        : QudMapLoader.GenerateQudCanyonSuite(count: 6, width: 80, height: 25);

    int seedsPerCanyon = 2;
    var res = Test4BitmapSolver.Run(subject, canyons, minRoomArea: minRoom, maxRoomArea: maxRoom, iterations: iters2, seedsPerCanyon: seedsPerCanyon, autoCropBorder: !noCrop);
    double totalCollapses = res.TotalEvaluated * canyons.Length * seedsPerCanyon;
    double cps = totalCollapses / Math.Max(0.001, res.Elapsed.TotalSeconds);

    Console.WriteLine($"  Original '{res.Name}' ({res.Width}x{res.Height}) baseline under exact N=3 D4 Overlapping WFC:");
    if (res.OriginalEval.Valid)
        Console.WriteLine($"    patterns={res.OriginalEval.PatternCount} | success={res.OriginalEval.SuccessRate * 100:F1}% | playable_cov={res.OriginalEval.AvgPlayableCoverage:F1}% (raw {res.OriginalEval.AvgMesaCoverage:F1}%) | conn_rooms={res.OriginalEval.AvgConnRooms:F1} | conn={res.OriginalEval.AvgConnectivity:F1}% | hall={res.OriginalEval.AvgHallwayPct:F1}% | fitness={res.OriginalEval.Fitness:F1}");
    else
        Console.WriteLine($"    patterns={res.OriginalEval.PatternCount} | FAILED (0% success rate — 100% contradictions across canyon suite!)");

    Console.WriteLine($"  MAP-Elites pixel evolution: {res.TotalEvaluated} mutated bitmaps ({totalCollapses:N0} AC-4 N=3 collapses in {res.Elapsed.TotalSeconds:F2}s => {cps:N0} collapses/sec)");
    Console.WriteLine($"  Archive filled: {res.FilledCells}/{res.BinsX * res.BinsY} cells");

    string htmlSolver = Path.Combine(outDir, $"report_solve_bitmap_{res.Name}.html");
    BitmapSolverHtmlWriter.WriteReport(htmlSolver, res);
    Console.WriteLine($"  Interactive HTML Bitmap Viewer: {htmlSolver}");

    var allElites = new List<BitmapElite>();
    for (int y = 0; y < res.BinsY; y++)
        for (int x = 0; x < res.BinsX; x++)
            if (res.Archive[x, y] is { } el) allElites.Add(el);

    var solvedBest = allElites
        .Where(e => e.Eval.SuccessRate >= 0.80 && e.Eval.AvgPlayableCoverage >= 15.0)
        .OrderByDescending(e => e.Eval.Fitness + e.Eval.AvgConnRooms * 1.5)
        .FirstOrDefault() ?? allElites.OrderByDescending(e => e.Eval.Fitness).FirstOrDefault();

    var solvedMinimal = allElites
        .Where(e => e.Eval.SuccessRate >= 0.85 && e.Eval.PixelDiffs > 0 && e.Eval.AvgPlayableCoverage >= 12.0)
        .OrderBy(e => e.Eval.PixelDiffs)
        .ThenByDescending(e => e.Eval.Fitness)
        .FirstOrDefault() ?? solvedBest;

    var solvedDense = allElites
        .Where(e => e.Eval.SuccessRate >= 0.80 && e.Eval.AvgConnectivity >= 55.0)
        .OrderByDescending(e => e.Eval.AvgConnRooms * 3.0 + e.Eval.AvgPlayableCoverage * 0.5 + e.Eval.Fitness * 0.3)
        .FirstOrDefault() ?? solvedBest;

    string bmpDir = Path.Combine(outDir, "solved_bitmaps");
    Directory.CreateDirectory(bmpDir);
    string tag = res.Name;
    Test4BitmapSolver.Save3ColorSamplePng(res.OriginalBitmap, res.Width, res.Height, Path.Combine(bmpDir, $"{tag}_original.png"));

    if (solvedBest is not null)
    {
        Console.WriteLine($"\n  [SOLVED BEST] diffs={solvedBest.Eval.PixelDiffs} px | patterns={solvedBest.Eval.PatternCount} | success={solvedBest.Eval.SuccessRate * 100:F1}% | playable_cov={solvedBest.Eval.AvgPlayableCoverage:F1}% (raw {solvedBest.Eval.AvgMesaCoverage:F1}%) | conn_rooms={solvedBest.Eval.AvgConnRooms:F1} | conn={solvedBest.Eval.AvgConnectivity:F1}% | hall={solvedBest.Eval.AvgHallwayPct:F1}% | fitness={solvedBest.Eval.Fitness:F1}");
        Test4BitmapSolver.Save3ColorSamplePng(solvedBest.Bitmap, res.Width, res.Height, Path.Combine(bmpDir, $"{tag}_solved_best.png"));
        if (solvedMinimal is not null)
        {
            Console.WriteLine($"  [MINIMAL REPAIR] diffs={solvedMinimal.Eval.PixelDiffs} px | patterns={solvedMinimal.Eval.PatternCount} | success={solvedMinimal.Eval.SuccessRate * 100:F1}% | playable_cov={solvedMinimal.Eval.AvgPlayableCoverage:F1}% | conn_rooms={solvedMinimal.Eval.AvgConnRooms:F1} | conn={solvedMinimal.Eval.AvgConnectivity:F1}%");
            Test4BitmapSolver.Save3ColorSamplePng(solvedMinimal.Bitmap, res.Width, res.Height, Path.Combine(bmpDir, $"{tag}_solved_minimal.png"));
        }
        if (solvedDense is not null)
        {
            Console.WriteLine($"  [DENSE WARREN] diffs={solvedDense.Eval.PixelDiffs} px | patterns={solvedDense.Eval.PatternCount} | success={solvedDense.Eval.SuccessRate * 100:F1}% | playable_cov={solvedDense.Eval.AvgPlayableCoverage:F1}% | conn_rooms={solvedDense.Eval.AvgConnRooms:F1} | conn={solvedDense.Eval.AvgConnectivity:F1}%");
            Test4BitmapSolver.Save3ColorSamplePng(solvedDense.Bitmap, res.Width, res.Height, Path.Combine(bmpDir, $"{tag}_solved_dense.png"));
        }

        // Full 225-host head-to-head benchmark: Original vs Solved Best!
        if (hostPoolDir is not null)
        {
            Console.WriteLine("\n  === Head-to-Head Across ALL Eligible Real Qud Canyon Hosts (2 seeds/host) ===");
            var allHosts = QudMapLoader.LoadQudHostPool(hostPoolDir, maxCount: 1000, minCarvable: 200);
            var origFull = BenchmarkBitmapFullPool(res.OriginalBitmap, res.OriginalBitmap, res.Width, res.Height, allHosts, minRoom, maxRoom, 2);
            var bestFull = BenchmarkBitmapFullPool(solvedBest.Bitmap, res.OriginalBitmap, res.Width, res.Height, allHosts, minRoom, maxRoom, 2);
            Console.WriteLine($"  ORIGINAL {res.Width}x{res.Height} ({allHosts.Length} hosts x 2): success={origFull.SuccessRate * 100:F1}% | breaches={origFull.TotalBreaches} | playable_cov={origFull.AvgPlayableCoverage:F1}% (raw {origFull.AvgMesaCoverage:F1}%) | conn_rooms={origFull.AvgConnRooms:F1} | conn={origFull.AvgConnectivity:F1}% | hall={origFull.AvgHallwayPct:F1}%");
            Console.WriteLine($"  SOLVED   {res.Width}x{res.Height} ({allHosts.Length} hosts x 2): success={bestFull.SuccessRate * 100:F1}% | breaches={bestFull.TotalBreaches} | playable_cov={bestFull.AvgPlayableCoverage:F1}% (raw {bestFull.AvgMesaCoverage:F1}%) | conn_rooms={bestFull.AvgConnRooms:F1} | conn={bestFull.AvgConnectivity:F1}% | hall={bestFull.AvgHallwayPct:F1}%");
        }

        // Render showcase collapses of Solved Best across 6 real Qud canyons for authentic 16x24 Qud tile rendering!
        var solvedModel = OverlappingModel3x3.Compile(solvedBest.Bitmap, res.Width, res.Height, periodicInput: true, symmetryD4: true)!;
        var origModel = OverlappingModel3x3.Compile(res.OriginalBitmap, res.Width, res.Height, periodicInput: true, symmetryD4: true);
        var ws = new OverlappingWorkspace();

        var showcaseDumps = new List<object>();
        int pickCount = Math.Min(6, canyons.Length);
        for (int i = 0; i < pickCount; i++)
        {
            int cIdx = (int)Math.Round(i * (canyons.Length - 1.0) / Math.Max(1, pickCount - 1));
            var mask = canyons[cIdx];
            for (int attempt = 0; attempt < 30; attempt++)
            {
                var rng = new FastRng(0x5017_0001UL + (ulong)i * 7919UL + (ulong)attempt * 9973UL);
                if (OverlappingWfcSolver.SolveInCanyon(solvedModel, mask, ref rng, ws, out byte[] sym, copyOutput: true))
                {
                    var intG = sym.Select(b => (int)b).ToArray();
                    var dummyTs = new Tileset("d", [
                        new TileDef(0,"R",'#','#',"#000",TileRole.Rock,0,"R",1,["R","R","R","R"]),
                        new TileDef(1,"F",'.','.',"#888",TileRole.Floor,1,"F",1,["O","O","O","O"]),
                        new TileDef(2,"H",'=','=',"#fff",TileRole.Hall,2,"H",1,["H","H","H","H"])
                    ], new UInt128[12]);
                    var st = Evaluator.AnalyzeCanyonCarving(dummyTs, intG, mask, minRoom, maxRoom, ws: ws.EvalWs);
                    showcaseDumps.Add(new
                    {
                        name = mask.Name,
                        label = $"{mask.Name} | cov {st.CoveragePct:F0}% | {st.ConnectedRoomsInRange} rooms | hall {st.HallwayRatio * 100:F0}% | conn {st.LargestComponentRatio * 100:F0}%",
                        cells = Test4BitmapSolver.BuildQudRenderRowsFromBytes(sym, mask)
                    });
                    break;
                }
            }
        }

        // Also capture Original vs Solved on the exact same large canyon (if Original succeeds within 30 tries)
        var compareDumps = new List<object>();
        var heroCanyon = canyons[canyons.Length > 2 ? canyons.Length - 2 : 0];
        if (origModel is not null)
        {
            bool origOk = false;
            for (int attempt = 0; attempt < 30; attempt++)
            {
                var rng = new FastRng(0x1111_0001UL + (ulong)attempt * 9973UL);
                if (OverlappingWfcSolver.SolveInCanyon(origModel, heroCanyon, ref rng, ws, out byte[] sym, copyOutput: true))
                {
                    compareDumps.Add(new
                    {
                        label = $"ORIGINAL 17x14 ({res.OriginalEval.SuccessRate * 100:F0}% pass) on {heroCanyon.Name}",
                        cells = Test4BitmapSolver.BuildQudRenderRowsFromBytes(sym, heroCanyon)
                    });
                    origOk = true;
                    break;
                }
            }
            if (!origOk)
            {
                // Show raw uncarved canyon if original failed 30/30 times
                compareDumps.Add(new
                {
                    label = $"ORIGINAL 17x14 FAILED 30/30 CONTRADICTIONS on {heroCanyon.Name}",
                    cells = Test4BitmapSolver.BuildQudRenderRowsFromBytes(new byte[heroCanyon.Width * heroCanyon.Height], heroCanyon)
                });
            }
        }
        for (int attempt = 0; attempt < 30; attempt++)
        {
            var rng = new FastRng(0x2222_0001UL + (ulong)attempt * 9973UL);
            if (OverlappingWfcSolver.SolveInCanyon(solvedModel, heroCanyon, ref rng, ws, out byte[] sym, copyOutput: true))
            {
                compareDumps.Add(new
                {
                    label = $"SOLVED 17x14 ({solvedBest.Eval.SuccessRate * 100:F0}% pass, {solvedBest.Eval.PixelDiffs} px edited) on {heroCanyon.Name}",
                    cells = Test4BitmapSolver.BuildQudRenderRowsFromBytes(sym, heroCanyon)
                });
                break;
            }
        }

        var dumpObj = new
        {
            name = subject.Name,
            w = res.Width,
            h = res.Height,
            original = res.OriginalBitmap.Select(b => (int)b).ToArray(),
            solvedBest = solvedBest.Bitmap.Select(b => (int)b).ToArray(),
            solvedMinimal = (solvedMinimal ?? solvedBest).Bitmap.Select(b => (int)b).ToArray(),
            solvedDense = (solvedDense ?? solvedBest).Bitmap.Select(b => (int)b).ToArray(),
            meta = new
            {
                origSucc = Math.Round(res.OriginalEval.SuccessRate * 100, 1),
                bestSucc = Math.Round(solvedBest.Eval.SuccessRate * 100, 1),
                bestDiffs = solvedBest.Eval.PixelDiffs,
                minSucc = Math.Round((solvedMinimal ?? solvedBest).Eval.SuccessRate * 100, 1),
                minDiffs = (solvedMinimal ?? solvedBest).Eval.PixelDiffs,
                denseSucc = Math.Round((solvedDense ?? solvedBest).Eval.SuccessRate * 100, 1),
                denseDiffs = (solvedDense ?? solvedBest).Eval.PixelDiffs,
                denseRooms = Math.Round((solvedDense ?? solvedBest).Eval.AvgConnRooms, 1),
                denseCov = Math.Round((solvedDense ?? solvedBest).Eval.AvgMesaCoverage, 1)
            },
            compare = compareDumps,
            showcase = showcaseDumps
        };
        string dumpPath = Path.Combine(outDir, "dump_solved_bitmap.json");
        File.WriteAllText(dumpPath, System.Text.Json.JsonSerializer.Serialize(dumpObj, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"  Exported solved 17x14 PNGs to: {bmpDir}");
        Console.WriteLine($"  Exported render dump: {dumpPath}\n");
    }
}

static BitmapEval BenchmarkBitmapFullPool(byte[] bmp, byte[] orig, int bw, int bh, CanyonMask[] allHosts, int minRoom, int maxRoom, int seedsPerHost)
{
    var model = OverlappingModel3x3.Compile(bmp, bw, bh, periodicInput: true, symmetryD4: true);
    if (model is null)
        return new BitmapEval(false, -1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, [], []);

    var dummyTs = new Tileset("d", [
        new TileDef(0,"R",'#','#',"#000",TileRole.Rock,0,"R",1,["R","R","R","R"]),
        new TileDef(1,"F",'.','.',"#888",TileRole.Floor,1,"F",1,["O","O","O","O"]),
        new TileDef(2,"H",'=','=',"#fff",TileRole.Hall,2,"H",1,["H","H","H","H"])
    ], new UInt128[12]);

    int total = allHosts.Length * seedsPerHost;
    var results = new (bool ok, RoomStats st)[total];

    Parallel.For(
        0,
        allHosts.Length,
        () => new OverlappingWorkspace(),
        (hIdx, _, ws) =>
        {
            var mask = allHosts[hIdx];
            var rng = new FastRng(0xCAFE_0001UL + (ulong)hIdx * 10007UL);
            var intG = new int[mask.Width * mask.Height];
            for (int s = 0; s < seedsPerHost; s++)
            {
                if (OverlappingWfcSolver.SolveInCanyon(model, mask, ref rng, ws, out byte[] sym, copyOutput: false))
                {
                    for (int i = 0; i < sym.Length; i++) intG[i] = sym[i];
                    var st = Evaluator.AnalyzeCanyonCarving(dummyTs, intG, mask, minRoom, maxRoom, ws: ws.EvalWs);
                    results[hIdx * seedsPerHost + s] = (true, st);
                }
            }
            return ws;
        },
        _ => { }
    );

    int ok = 0, breaches = 0;
    double cov = 0, playCov = 0, rooms = 0, conn = 0, loops = 0, hall = 0, dead = 0;
    foreach (var (succ, st) in results)
    {
        if (!succ) continue;
        ok++;
        breaches += st.Breaches;
        cov += st.CoveragePct;
        playCov += st.CoveragePct * st.LargestComponentRatio;
        rooms += st.ConnectedRoomsInRange;
        conn += st.LargestComponentRatio * 100.0;
        loops += st.MultiEntranceRoomRatio * 100.0;
        hall += st.HallwayRatio * 100.0;
        dead += st.DeadEndRatio * 100.0;
    }

    int diffs = 0;
    for (int i = 0; i < bmp.Length; i++) if (bmp[i] != orig[i]) diffs++;

    return new BitmapEval(
        ok > 0, 0, model.PatternCount, diffs, (double)ok / total,
        ok > 0 ? cov / ok : 0, ok > 0 ? playCov / ok : 0, ok > 0 ? rooms / ok : 0, ok > 0 ? conn / ok : 0,
        ok > 0 ? loops / ok : 0, ok > 0 ? hall / ok : 0, ok > 0 ? dead / ok : 0,
        breaches, [], []);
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
    Console.WriteLine("  --- Sample 80x25 Canyon Carving Preview ---");
    for (int y = 0; y < h; y++)
    {
        var chars = new char[w];
        for (int x = 0; x < w; x++)
            chars[x] = ts.Tiles[grid[y * w + x]].Glyph;
        Console.WriteLine("  " + new string(chars));
    }
}

static void RenderTest2PngSuite(
    Test2RunResult res2,
    ArchiveCell topWarren,
    CanyonMask[] canyons,
    int minRoom,
    int maxRoom,
    string imgDir)
{
    Directory.CreateDirectory(imgDir);
    var ts = res2.Tileset;
    UInt128 rockMask = ts.MaskForRole(TileRole.Rock);
    UInt128 airMask = ts.MaskForRole(TileRole.Air);
    var ws = new WfcWorkspace();

    // Helper: collapse cleanly with retries so showcase renders always succeed
    (int[] Grid, RoomStats Stats)? CollapseBest(Genome g, CanyonMask mask, ulong seedBase)
    {
        var weights = ts.ExpandGroupWeights(g.GroupWeights);
        var pins = mask.BuildPinMasks(ts, rockMask, airMask);
        for (int attempt = 0; attempt < 25; attempt++)
        {
            var rng = new FastRng(seedBase + (ulong)attempt * 9973UL);
            var r = BitmaskWfc.Solve(ts, weights, ts.Adjacency, mask.Width, mask.Height, ref rng, ws, pinnedMasks: pins, copyOutput: true);
            if (r.Succeeded)
            {
                var st = Evaluator.AnalyzeCanyonCarving(ts, r.Grid, mask, minRoom, maxRoom, ws: ws, captureCellTags: true);
                return (r.Grid, st);
            }
        }
        return null;
    }

    // 1) 6-canyon showcase grid (2 cols x 3 rows) of the top braided warren across 6 real Qud canyons
    var showcasePanels = new List<PngRenderer.PixelCanvas>();
    var showcaseDumps = new List<object>();
    int pickCount = Math.Min(6, canyons.Length);
    for (int i = 0; i < pickCount; i++)
    {
        int cIdx = (int)Math.Round(i * (canyons.Length - 1.0) / Math.Max(1, pickCount - 1));
        var mask = canyons[cIdx];
        var solved = CollapseBest(topWarren.Genome, mask, 0xA11CE_001UL + (ulong)i * 7919UL);
        if (solved is { } s)
        {
            showcaseDumps.Add(new
            {
                name = mask.Name,
                label = $"{mask.Name} | mesa cov {s.Stats.CoveragePct:F0}% | {s.Stats.ConnectedRoomsInRange} rooms | conn {s.Stats.LargestComponentRatio * 100:F0}%",
                w = mask.Width,
                h = mask.Height,
                cells = BuildQudRenderRows(ts, s.Grid, mask)
            });
            var panel = PngRenderer.RenderCanyonMap(ts, s.Grid, mask, s.Stats.CellTags, tileSize: 12);
            showcasePanels.Add(panel);
            if (i == 0 || i == pickCount - 1)
            {
                var hero = PngRenderer.RenderCanyonMap(ts, s.Grid, mask, s.Stats.CellTags, tileSize: 16);
                string heroPath = Path.Combine(imgDir, $"warren_hero_{mask.Name}.png");
                hero.SavePng(heroPath);
                Console.WriteLine($"  Rendered Hero PNG: {heroPath}");
            }
        }
    }

    if (showcasePanels.Count > 0)
    {
        var sheet = PngRenderer.ComposeGrid(showcasePanels.ToArray(), cols: 2, padding: 16);
        string sheetPath = Path.Combine(imgDir, "test2_warren_6canyon_showcase.png");
        sheet.SavePng(sheetPath);
        Console.WriteLine($"  Rendered 6-Canyon Showcase PNG: {sheetPath}");
    }

    // 2) 4-Step MAP-Elites Dial Spectrum on the SAME large real Qud canyon
    var allElites = Enumerable.Range(0, res2.Archive.Config.BinsX)
        .SelectMany(x => Enumerable.Range(0, res2.Archive.Config.BinsY).Select(y => res2.Archive.Grid[x, y]))
        .Where(c => c is not null && c.Outcome.ContradictionRate <= 0.15)
        .Cast<ArchiveCell>()
        .ToList();

    double[] targetCovs = [28.0, 45.0, 62.0, 76.0];
    var spectrumPanels = new List<PngRenderer.PixelCanvas>();
    var spectrumDumps = new List<object>();
    var heroCanyon = canyons[canyons.Length > 2 ? canyons.Length - 2 : 0];

    foreach (double tc in targetCovs)
    {
        var match = allElites
            .OrderBy(e => Math.Abs(e.Outcome.BehaviorX - tc) - e.Outcome.Fitness * 0.15)
            .FirstOrDefault();
        if (match is null) continue;
        var solved = CollapseBest(match.Genome, heroCanyon, 0xD1A1_0001UL + (ulong)(tc * 100));
        if (solved is { } s)
        {
            spectrumDumps.Add(new
            {
                name = $"{heroCanyon.Name}_cov{tc:F0}",
                label = $"Dial ~{tc:F0}% -> cov {s.Stats.CoveragePct:F0}% | {s.Stats.ConnectedRoomsInRange} rooms | hall {s.Stats.HallwayRatio * 100:F0}% | conn {s.Stats.LargestComponentRatio * 100:F0}%",
                w = heroCanyon.Width,
                h = heroCanyon.Height,
                cells = BuildQudRenderRows(ts, s.Grid, heroCanyon)
            });
            spectrumPanels.Add(PngRenderer.RenderCanyonMap(ts, s.Grid, heroCanyon, s.Stats.CellTags, tileSize: 12));
        }
    }

    if (spectrumPanels.Count > 0)
    {
        var specSheet = PngRenderer.ComposeGrid(spectrumPanels.ToArray(), cols: 2, padding: 16);
        string specPath = Path.Combine(imgDir, "test2_dial_spectrum_same_canyon.png");
        specSheet.SavePng(specPath);
        Console.WriteLine($"  Rendered Dial Spectrum PNG: {specPath}");
    }

    // Export clean JSON dump for authentic 16x24 Caves of Qud tile rendering
    string dumpPath = Path.Combine(Path.GetDirectoryName(imgDir)!, "dump_test2_renders.json");
    var dumpObj = new { showcase = showcaseDumps, spectrum = spectrumDumps };
    File.WriteAllText(dumpPath, System.Text.Json.JsonSerializer.Serialize(dumpObj, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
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

static string[] BuildQudRenderRows(Tileset ts, int[] grid, CanyonMask mask)
{
    var rows = new string[mask.Height];
    for (int y = 0; y < mask.Height; y++)
    {
        var buf = new char[mask.Width];
        for (int x = 0; x < mask.Width; x++)
        {
            int i = y * mask.Width + x;
            if (mask.Cells[i] == MaskCell.Air)
            {
                buf[x] = mask.OriginalChars[i]; // ',', 'm', '~', 'T'
            }
            else if (mask.Cells[i] == MaskCell.Shell)
            {
                buf[x] = mask.OriginalChars[i] == 'X' ? 'X' : '#';
            }
            else
            {
                var role = ts.Tiles[grid[i]].Role;
                buf[x] = role switch
                {
                    TileRole.Rock => '#',
                    TileRole.Pillar => '#', // single-tile rock support pillar -> wall_rock autotile
                    TileRole.Floor => '.',
                    TileRole.Door => '.',
                    TileRole.Hall => '.',
                    _ => '.'
                };
            }
        }
        rows[y] = new string(buf);
    }
    return rows;
}
