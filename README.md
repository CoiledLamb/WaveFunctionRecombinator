<p align="center">
  <img src="assets/wfr_medallion.png" alt="WFR Studio Emblem" width="150">
</p>
<p align="center">
  <img src="assets/wfr_studio_logo.png" alt="WFR STUDIO" width="380">
</p>

<p align="center">
  <b>Wave Function Recombination</b> — an AC-4 N=3 Overlapping WFC Bitmap Compiler &amp; Local Studio.<br>
  Turn rough 2–16 color sample PNGs into contradiction-free, topology-tuned WFC inputs with minimal pixel edits.
</p>

<p align="center">
  <img src="docs/images/wfr_studio_ui.png" alt="WFR Studio Local Web Workbench" width="960">
</p>

---

## What is WFR?

Authoring `N=3` Overlapping Wave Function Collapse (WFC) sample bitmaps by hand is notoriously brittle: a single missing corner junction or accidental seam can drop pass rates to 0%, chop up road networks, or starve dungeon carving.

**WFR Studio** treats your hand-drawn sample PNG as a genome and evolves minimal, targeted pixel edits using multi-threaded **MAP-Elites** on top of an **AC-4 supporter-count `N=3` Overlapping WFC engine** (~500–860 exact collapses/sec on modern desktop CPUs, zero external NuGet dependencies):

- **Paintable Cyan Lock Masks:** Protect hero rooms, sprites, or silhouettes you refuse to let the compiler touch.
- **5 Built-in Scoring Profiles (+ Custom JSON):** `repair`, `clusters`, `network`, `dungeon` (wall-rim rooms & corridors), and `warren` (masked canyon carving).
- **Live Streaming Compilation:** Watch the pelagic MAP-Elites heatmap, best edited bitmap, and freshly collapsed preview evolve batch-by-batch in real time.
- **39 Hand-Crafted Wall-Rim Dungeon Presets + Composer:** Browse categorized room clusters, corridor junctions, paired rooms, chambers, and loop rings—or multi-select and pack any mix into a custom composite sample.
- **Interactive WFC Workbench:** Instant **Live 4× Consistency Check**, **`▶ Watch Collapse`** superposition crystallization playback, **`∞ Living Morph`** live patch resampling, and one-click **1:1 exact-palette PNG export** for solved inputs, composed samples, and generated maps.

## How It Works

Under the hood, WFR runs a tight three-step evolutionary loop across all your CPU threads:

1. **Mutate:** Copies your input sprite (skipping any cyan-locked pixels) and tries simple targeted edits—flipping a pixel, copying a `3×3` patch from elsewhere in the image, or punching a clean doorway.
2. **Stress-test with AC-4 WFC:** Extracts every `3×3` pattern from that edited sprite and rolls a batch of fast Wave Function Collapse maps on random seeds, scoring pass rate, connectivity, room/island sizes, and fidelity to your original art.
3. **Sort with MAP-Elites:** Places the edited sprite into a clickable 2D grid indexed by two traits (such as floor coverage vs. connectivity). If it outscores whatever is currently in that slot, it takes over—and future batches mutate from the winners already on the grid. Because **MAP-Elites** is a quality-diversity algorithm, you get a whole clickable palette of distinct working variations rather than just one "best" answer.

---

## In Action

### Live AC-4 Crystallization (`cluster_01`)
Watching a wall-rim dungeon preset crystallize directly out of blended superposition haze via `▶ Watch Collapse`:

<p align="center">
  <img src="docs/images/cluster_01_collapse.gif" alt="cluster_01 Live AC-4 Collapse Crystallization" width="540">
</p>

### Connected Road Web (`--profile network`)
**Before (top)** vs. **After (bottom)** on `road_web_2color` — **7 px edited**, single-web connectivity **`49.7% → 98.3%`**, `100%` pass in `5.95s` (red outlines show the exact pixels edited and newly unlocked `3×3` patterns):

<p align="center">
  <img src="docs/images/road_network_before_after.png" alt="Road Web Before and After" width="880">
</p>

---

## Quick Start

### Option A — Prebuilt Release (No SDK Required)
Download the latest zip/archive for your OS from the **Releases** page, unzip, and double-click **`WfrQud.exe`** (Windows) or run **`./WfrQud`** (macOS/Linux)—it automatically starts WFR Studio and opens `http://localhost:5050/` in your browser.

### Option B — Run from Source
Requires the [.NET 9.0 SDK](https://dotnet.microsoft.com/download/dotnet/9.0) (zero third-party packages required):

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

Run `dotnet run -c Release -- help` for all CLI flags (`--sym 1|2|4|8`, `--periodic-input`, `--periodic-output`, `--ground`, `--lock-mask`, `--max-diffs`, `--min-size`, `--max-size`, `--gen-w`, `--gen-h`, `--profile custom.json`).

---

## Credits & Licenses

- **Development Note:** Built collaboratively with an AI coding assistant as an experimental procedural generation studio; the 39 warren presets, visual direction, and UX iteration are human-authored.
- **Code & 39 Warren Snippets:** MIT License (see [LICENSE](LICENSE)).
- **Wave Emblem & Medallion:** Public-domain book illustrations sourced from [Inside Out Library](https://insideoutlibrary.com/).
- **Color Scheme & UI Inspiration:** Inspired by Alistair Roberts' [*Blackbody*](https://alistair-roberts.co.uk/blackbody) oceanographic visualizations.
- **Display Logo Typography:** *WFR Studio* title mark rendered in **Pretoria** (baked PNG asset; original font file is not redistributed).
- **UI Typography:** Bundles Adobe's open-source **Source Code Pro** (`Regular`, `Semibold 600`, `Bold`) under the SIL Open Font License 1.1 (see [assets/fonts/OFL_NOTICE.txt](assets/fonts/OFL_NOTICE.txt)).
