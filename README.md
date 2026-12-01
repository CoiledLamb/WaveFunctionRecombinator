<p align="center">
  <img src="assets/wfr_medallion.png" alt="WFR Studio Emblem" width="150">
</p>
<p align="center">
  <img src="assets/wfr_studio_logo.png" alt="WFR STUDIO" width="380">
</p>

<p align="center">
  <b>Wave Function Recombination</b>: a compiler and local studio for N=3 overlapping WFC sample bitmaps.<br>
  Give it a rough 2–16 color PNG and it makes the fewest pixel edits needed for the sample to collapse reliably.
</p>

<p align="center">
  <img src="docs/images/wfr_studio_ui.png" alt="WFR Studio Local Web Workbench" width="960">
</p>

---

## What is WFR?

Hand-drawn `N=3` overlapping Wave Function Collapse (WFC) samples break easily. One missing corner junction can take the pass rate to 0%, or split a road network in two.

**WFR Studio** treats your sample PNG as a genome. It tries small pixel edits, tests each one by running real collapses, and keeps the best. The search is multi-threaded **MAP-Elites** on an **AC-4 overlapping WFC engine**, at roughly 500–860 collapses per second on a desktop CPU. No NuGet dependencies.

- **Lock masks.** Paint pixels cyan to protect hero rooms, sprites, or silhouettes you refuse to let the compiler touch.
- **Four scoring profiles:** `repair`, `clusters`, `network` and `dungeon` (wall-rim rooms and corridors). Custom profiles load from JSON.
- **Live compilation.** The heatmap, the best bitmap so far, and a sample collapse update as each batch finishes.
- **39 hand-drawn dungeon presets:** room clusters, corridor junctions, paired rooms, chambers, and loop rings. Load one, or pick several and pack them into one sample.
- **A workbench for checking results.** Roll four new maps, replay a collapse step by step (`watch collapse`), and re-solve random patches in a loop (`morph`). The solved sample, a composed sample, and any generated map each save as a 1:1 PNG in the original palette.

## How It Works

Under the hood, WFR runs a tight three-step evolutionary loop across all your CPU threads:

1. **Mutate:** Copies your input sprite (skipping any cyan-locked pixels) and tries simple targeted edits—flipping a pixel, copying a `3×3` patch from elsewhere in the image, or punching a clean doorway.
2. **Stress-test with AC-4 WFC:** Extracts every `3×3` pattern from that edited sprite and rolls a batch of fast Wave Function Collapse maps on random seeds, scoring pass rate, connectivity, room/island sizes, and fidelity to your original art.
3. **Sort with MAP-Elites:** Places the edited sprite into a clickable 2D grid indexed by two traits (such as floor coverage vs. connectivity). If it outscores whatever is currently in that slot, it has to win again on 20 fresh rolls before it takes over—and future batches mutate from the winners already on the grid. **MAP-Elites** keeps the best candidate in every slot, so you finish with a grid of different working variations to pick from.
4. **Audit:** After the search, every winner and your original get 100 more fresh rolls, and pass rates are shown as a range with the roll count, like `98% (93–99%, n=100)`, so you can see how sure the number is.

---

## In Action

### Watching a collapse (`cluster_01`)
A wall-rim dungeon preset resolving step by step, recorded with `watch collapse`:

<p align="center">
  <img src="docs/images/cluster_01_collapse.gif" alt="cluster_01 Live AC-4 Collapse Crystallization" width="540">
</p>

### Connected road web (`--profile network`)
Before (top) and after (bottom) on `road_web_2color`. Seven edited pixels took single-web connectivity from 49.7% to 98.3%, with a 100% pass rate, in 5.95 s. Red outlines mark the edited pixels and the new `3×3` patterns they produced.

<p align="center">
  <img src="docs/images/road_network_before_after.png" alt="Road Web Before and After" width="880">
</p>

---

## Quick Start

### Option A — Prebuilt Release (No SDK Required)
Download the latest zip/archive for your OS from the **Releases** page, unzip, and double-click **`WfrQud.exe`** (Windows) or run **`./WfrQud`** (macOS/Linux)—it automatically starts WFR Studio and opens `http://localhost:5050/` in your browser.

### Option B — Run from Source
Requires the [.NET 9.0 SDK](https://dotnet.microsoft.com/download/dotnet/9.0). No other packages.

- **Windows:** Double-click `Launch WFR Studio.bat`
- **macOS / Linux:** `chmod +x launch.sh && ./launch.sh`
- **Any OS (CLI):**
  ```bash
  dotnet run -c Release -- ui --port 5050 --open
  ```
  *(If port `5050` is busy, WFR automatically falls back to the next open port and prints the bound URL.)*

### Command-Line Compiler

```bash
# Wall-rim dungeon preset (Black=rock, Grey=floor, White=1-tile wall)
dotnet run -c Release -- compile --input presets/warren_snippets/cluster_01_20x13.png --profile dungeon

# Connected road / tunnel / pipe networks
dotnet run -c Release -- compile --input inputs/road_web_2color.png --profile network

# Discrete islands / villages / ruins
dotnet run -c Release -- compile --input inputs/archipelago_4color.png --profile clusters

# Side-view platformer with cyan lock mask & ground row pin
dotnet run -c Release -- compile --input inputs/sideview_platformer.png \
  --lock-mask inputs/sideview_lock.png --profile repair --sym 2 \
  --periodic-input false --ground 1
```

Run `dotnet run -c Release -- help` for all CLI flags (`--sym 1|2|4|8`, `--n 2|3|4`, `--periodic-input`, `--periodic-output`, `--ground`, `--sky`, `--closed`, `--lock-mask`, `--max-diffs`, `--min-size`, `--max-size`, `--gen-w`, `--gen-h`, `--confirm`, `--audit`, `--profile custom.json`). `truthcheck` takes the same flags plus `--truth N` and reports how far the run's pass rates sit from an N-roll re-measurement; `selftest` runs the built-in tests.

### Exporting a model to your engine

`dotnet run -c Release -- export --input my_sample.png --n 3 --sym 8` (or the box button next to a sample's save button in Studio) writes:

- `<name>.wfr.json`: the precompiled model, ready to load without re-reading the sample. `patterns[p]` holds N×N color indices (row-major), `weights[p]` how often each was seen, and `adjacency` is CSR: the patterns allowed on side `d` of pattern `p` are `ids[offsets[p*4+d] .. offsets[p*4+d+1])`, with `d` = north, east, south, west (y grows downward). A cell outputs pattern pixel (`anchor`, `anchor`). `OverlappingModelNxN.FromModelJson` loads it back in C#, and [`examples/js/wfr-model.js`](examples/js/wfr-model.js) is a dependency-free reader and solver (about 150 lines) to port to GDScript, Lua or whatever your engine speaks.
- `<name>.samples.xml` + `samples/<name>.png`: a snippet to paste into the `samples.xml` of Maxim Gumin's [WaveFunctionCollapse](https://github.com/mxgmn/WaveFunctionCollapse). Symmetry 1, 2 and 8 give the same patterns and weights there; Gumin's `symmetry="4"` means pattern + mirror + quarter turn + its mirror rather than four rotations, and border pins have no exact Gumin setting (his `ground="True"` pins whichever pattern his scan finds last to the bottom row), so the file says so in a comment when either applies.

### Code layout

- `Wfr.Core/`: the engine as a class library with no http or ui (solver, compiler, scoring, dead-pattern check, room slicer, exports), plus `Studio/StudioApi.cs`, which turns a studio request into a result without knowing how it arrived. It builds for .NET WebAssembly as is.
- `Studio/`: the local studio. `StudioServer.cs` is the http side (port, host/origin/token checks, routing, streaming), and `web/` is the page (`index.html`, `studio.css`, `studio.js`, `studio-api.js`), embedded in the exe. Every call the page makes goes through `studio-api.js`.
- `Program.cs`, `Export/` (html reports) and `Tests/` (`wfr selftest`) make up the `WfrQud` command-line app.

---

## Credits & Licenses

- **Development Note:** Built collaboratively with an AI coding assistant as an experimental procedural generation studio; the 39 warren presets, visual direction, and UX iteration are human-authored.
- **Code & 39 Warren Snippets:** MIT License (see [LICENSE](LICENSE)).
- **Wave Emblem & Medallion:** Public-domain book illustrations sourced from [Inside Out Library](https://insideoutlibrary.com/).
- **Color Scheme & UI Inspiration:** Inspired by Alistair Roberts' [*Blackbody*](https://alistair-roberts.co.uk/blackbody) oceanographic visualizations.
- **Display Logo Typography:** *WFR Studio* title mark rendered in **Pretoria** (baked PNG asset; original font file is not redistributed).
- **UI Typography:** Bundles Adobe's open-source **Source Code Pro** (`Regular`, `Semibold 600`, `Bold`) under the SIL Open Font License 1.1 (see [assets/fonts/OFL_NOTICE.txt](assets/fonts/OFL_NOTICE.txt)).
