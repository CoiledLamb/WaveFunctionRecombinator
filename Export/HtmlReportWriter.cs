using System.Text;
using System.Text.Json;
using WfrQud.Core;

namespace WfrQud.Export;

/// <summary>
/// Generates a self-contained, zero-dependency interactive HTML archive viewer for MAP-Elites
/// so you can click any behavioral dial cell, inspect live rendered collapses, compare
/// room-in-range highlights, and copy the Qud JSON tileset weights.
/// </summary>
public static class HtmlReportWriter
{
    public static void WriteReport(
        string outputPath,
        string title,
        string subtitle,
        Tileset tileset,
        MapElitesArchive archive,
        SymbolGrid? subject = null,
        CanyonMask[]? canyons = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);

        var tilePalette = tileset.Tiles.Select(t => new
        {
            id = t.Id,
            name = t.Name,
            glyph = t.Glyph.ToString(),
            baseSym = t.BaseSymbol.ToString(),
            color = t.Color,
            role = t.Role.ToString()
        }).ToArray();

        var cellsPayload = new List<object>();
        for (int by = 0; by < archive.Config.BinsY; by++)
        {
            for (int bx = 0; bx < archive.Config.BinsX; bx++)
            {
                var cell = archive.Grid[bx, by];
                if (cell is null) continue;

                var groupWeights = new Dictionary<string, double>();
                for (int g = 0; g < tileset.GroupCount; g++)
                    groupWeights[tileset.GroupNames[g]] = Math.Round(cell.Genome.GroupWeights[g], 3);

                var samples = new List<object>();
                for (int s = 0; s < cell.Outcome.SampleGrids.Length; s++)
                {
                    samples.Add(new
                    {
                        label = s < cell.Outcome.SampleLabels.Length ? cell.Outcome.SampleLabels[s] : $"Sample #{s + 1}",
                        w = cell.Outcome.SampleWidth,
                        h = cell.Outcome.SampleHeight,
                        grid = cell.Outcome.SampleGrids[s],
                        tags = cell.Outcome.SampleTags is not null && s < cell.Outcome.SampleTags.Length
                            ? cell.Outcome.SampleTags[s].Select(b => (int)b).ToArray()
                            : null
                    });
                }

                cellsPayload.Add(new
                {
                    bx,
                    by,
                    fitness = Math.Round(cell.Outcome.Fitness, 2),
                    behaviorX = Math.Round(cell.Outcome.BehaviorX, 3),
                    behaviorY = Math.Round(cell.Outcome.BehaviorY, 3),
                    metrics = cell.Outcome.Metrics,
                    groupWeights,
                    samples
                });
            }
        }

        var topHotspots = archive.ContradictionHotspots
            .OrderByDescending(kv => kv.Value)
            .Take(8)
            .Select(kv => new { pair = kv.Key, count = kv.Value })
            .ToArray();

        var payload = new
        {
            title,
            subtitle,
            binsX = archive.Config.BinsX,
            binsY = archive.Config.BinsY,
            minX = archive.Config.MinX,
            maxX = archive.Config.MaxX,
            minY = archive.Config.MinY,
            maxY = archive.Config.MaxY,
            axisX = archive.Config.AxisXName,
            axisY = archive.Config.AxisYName,
            totalEvaluated = archive.TotalEvaluated,
            totalValid = archive.TotalValid,
            filled = archive.FilledCells,
            elapsedMs = Math.Round(archive.Elapsed.TotalMilliseconds, 1),
            tiles = tilePalette,
            subject = subject is null ? null : new
            {
                name = subject.Name,
                w = subject.Width,
                h = subject.Height,
                rows = Enumerable.Range(0, subject.Height)
                    .Select(y => new string(subject.Cells, y * subject.Width, subject.Width))
                    .ToArray()
            },
            canyonShells = canyons?.Take(3).Select(c => new
            {
                name = c.Name,
                w = c.Width,
                h = c.Height,
                cells = c.Cells.Select(m => (int)m).ToArray(),
                orig = new string(c.OriginalChars)
            }).ToArray(),
            hotspots = topHotspots,
            cells = cellsPayload
        };

        string jsonData = JsonSerializer.Serialize(payload);
        string html = HtmlTemplate.Replace("__DATA_JSON__", jsonData);
        File.WriteAllText(outputPath, html, Encoding.UTF8);
    }

    private const string HtmlTemplate = """
<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="UTF-8">
<meta name="viewport" content="width=device-width, initial-scale=1.0">
<title>Wave Function Recombination — MAP-Elites Archive</title>
<style>
  :root {
    --bg: #0f1419;
    --panel: #171f27;
    --border: #2a3744;
    --text: #dce3ea;
    --muted: #8496a8;
    --accent: #4ecdc4;
    --gold: #e9c46a;
    --coral: #e76f51;
  }
  * { box-sizing: border-box; }
  body {
    margin: 0;
    padding: 20px;
    background: var(--bg);
    color: var(--text);
    font-family: 'Segoe UI', system-ui, -apple-system, sans-serif;
  }
  header {
    display: flex;
    flex-wrap: wrap;
    justify-content: space-between;
    align-items: baseline;
    gap: 12px;
    border-bottom: 1px solid var(--border);
    padding-bottom: 14px;
    margin-bottom: 18px;
  }
  h1 { margin: 0; font-size: 1.4rem; color: var(--gold); letter-spacing: 0.02em; }
  .subtitle { color: var(--muted); font-size: 0.92rem; margin-top: 4px; }
  .stats-pill {
    display: flex; gap: 14px; flex-wrap: wrap;
    background: var(--panel); border: 1px solid var(--border);
    border-radius: 8px; padding: 8px 14px; font-size: 0.85rem;
  }
  .stats-pill span b { color: var(--accent); }
  .layout {
    display: grid;
    grid-template-columns: 440px 1fr;
    gap: 20px;
    align-items: start;
  }
  @media (max-width: 1050px) { .layout { grid-template-columns: 1fr; } }
  .card {
    background: var(--panel);
    border: 1px solid var(--border);
    border-radius: 10px;
    padding: 16px;
  }
  .card h2 {
    margin: 0 0 10px;
    font-size: 1rem;
    color: var(--accent);
    display: flex;
    justify-content: space-between;
    align-items: center;
  }
  .grid-wrap {
    display: grid;
    grid-template-columns: 28px 1fr;
    gap: 6px;
    align-items: center;
  }
  .y-label {
    writing-mode: vertical-rl;
    transform: rotate(180deg);
    text-align: center;
    font-size: 0.82rem;
    color: var(--muted);
  }
  .x-label {
    text-align: center;
    font-size: 0.82rem;
    color: var(--muted);
    margin-top: 6px;
    padding-left: 28px;
  }
  .heatmap {
    display: grid;
    gap: 3px;
    background: #0b0f13;
    padding: 6px;
    border-radius: 6px;
    border: 1px solid var(--border);
  }
  .cell {
    aspect-ratio: 1;
    border-radius: 4px;
    border: 1px solid #1d2731;
    display: flex;
    align-items: center;
    justify-content: center;
    font-size: 0.68rem;
    font-weight: 600;
    cursor: pointer;
    transition: transform 0.08s ease, border-color 0.08s ease;
    user-select: none;
  }
  .cell.empty { background: #131a21; cursor: default; color: transparent; }
  .cell.filled:hover { transform: scale(1.08); border-color: #fff; z-index: 2; }
  .cell.selected { border: 2px solid #fff; box-shadow: 0 0 10px rgba(78,205,196,0.65); z-index: 3; }
  .controls {
    display: flex; gap: 10px; flex-wrap: wrap; align-items: center;
    margin-bottom: 12px;
  }
  button {
    background: #22303d; color: var(--text); border: 1px solid var(--border);
    padding: 6px 12px; border-radius: 6px; cursor: pointer; font-size: 0.82rem;
  }
  button:hover { border-color: var(--accent); color: var(--accent); }
  button.active { background: #264653; border-color: var(--accent); color: #fff; }
  .metrics-grid {
    display: grid;
    grid-template-columns: repeat(auto-fill, minmax(140px, 1fr));
    gap: 8px;
    margin-bottom: 14px;
  }
  .metric {
    background: #111820;
    border: 1px solid var(--border);
    border-radius: 6px;
    padding: 8px 10px;
  }
  .metric .k { font-size: 0.72rem; color: var(--muted); text-transform: uppercase; }
  .metric .v { font-size: 1.05rem; font-weight: 700; color: var(--gold); margin-top: 2px; }
  .samples { display: flex; flex-direction: column; gap: 14px; }
  .sample-box {
    background: #0b0f13;
    border: 1px solid var(--border);
    border-radius: 8px;
    padding: 10px;
  }
  .sample-title { font-size: 0.82rem; color: var(--muted); margin-bottom: 8px; }
  canvas.map-canvas {
    display: block;
    width: 100%;
    height: auto;
    image-rendering: pixelated;
    border-radius: 4px;
  }
  pre.ascii {
    margin: 0;
    font-family: 'Cascadia Code', 'Consolas', monospace;
    font-size: 11px;
    line-height: 1.08;
    overflow-x: auto;
    color: #d6dde6;
  }
  .weights {
    display: grid;
    grid-template-columns: repeat(auto-fill, minmax(175px, 1fr));
    gap: 6px;
    margin-top: 12px;
  }
  .w-row {
    background: #111820;
    border-radius: 5px;
    padding: 5px 8px;
    font-size: 0.78rem;
  }
  .w-bar-bg { height: 5px; background: #212d38; border-radius: 3px; margin-top: 4px; overflow: hidden; }
  .w-bar { height: 100%; background: var(--accent); }
  .legend {
    display: flex; gap: 12px; flex-wrap: wrap; font-size: 0.76rem; color: var(--muted); margin-top: 10px;
  }
  .swatch { display: inline-block; width: 11px; height: 11px; border-radius: 2px; margin-right: 4px; vertical-align: -1px; }
  .hotspot-list { font-size: 0.78rem; color: var(--muted); margin-top: 8px; padding-left: 18px; }
  .hotspot-list li { margin-bottom: 3px; }
</style>
</head>
<body>
<header>
  <div>
    <h1 id="title"></h1>
    <div class="subtitle" id="subtitle"></div>
  </div>
  <div class="stats-pill" id="stats"></div>
</header>

<div class="layout">
  <div>
    <div class="card">
      <h2>MAP-Elites Dial Archive <span style="font-size:0.75rem;color:var(--muted)">Click any cell</span></h2>
      <div class="grid-wrap">
        <div class="y-label" id="yLabel"></div>
        <div class="heatmap" id="heatmap"></div>
      </div>
      <div class="x-label" id="xLabel"></div>
      <div class="legend" id="legend"></div>
    </div>

    <div class="card" style="margin-top:16px" id="extraCard"></div>
  </div>

  <div class="card">
    <h2>
      <span id="cellHeading">Select an archive cell</span>
      <span style="display:flex;gap:8px">
        <button id="btnRender" class="active">Tile View</button>
        <button id="btnRooms">Room Highlight</button>
        <button id="btnAscii">ASCII</button>
        <button id="btnCopy">Copy Weights JSON</button>
      </span>
    </h2>
    <div class="metrics-grid" id="metrics"></div>
    <div class="samples" id="samples"></div>
    <h2 style="margin-top:16px;font-size:0.9rem">Evolved Tile Group Weights</h2>
    <div class="weights" id="weights"></div>
  </div>
</div>

<script>
const DATA = __DATA_JSON__;

document.getElementById('title').textContent = DATA.title;
document.getElementById('subtitle').textContent = DATA.subtitle;
document.getElementById('xLabel').textContent = `${DATA.axisX} (${DATA.minX} → ${DATA.maxX})`;
document.getElementById('yLabel').textContent = `${DATA.axisY} (${DATA.minY} → ${DATA.maxY})`;

const totalBins = DATA.binsX * DATA.binsY;
document.getElementById('stats').innerHTML = `
  <span>Evaluated: <b>${DATA.totalEvaluated.toLocaleString()}</b></span>
  <span>Valid: <b>${DATA.totalValid.toLocaleString()}</b></span>
  <span>Archive Filled: <b>${DATA.filled}/${totalBins} (${Math.round(100*DATA.filled/totalBins)}%)</b></span>
  <span>Time: <b>${(DATA.elapsedMs/1000).toFixed(2)}s</b></span>
`;

const cellMap = new Map();
let minFit = Infinity, maxFit = -Infinity;
let bestCell = null;
for (const c of DATA.cells) {
  cellMap.set(`${c.bx},${c.by}`, c);
  if (c.fitness < minFit) minFit = c.fitness;
  if (c.fitness > maxFit) maxFit = c.fitness;
  if (!bestCell || c.fitness > bestCell.fitness) bestCell = c;
}

function fitColor(f) {
  const t = maxFit > minFit ? Math.max(0, Math.min(1, (f - minFit) / (maxFit - minFit))) : 1;
  // Deep slate -> teal -> amber
  const r = Math.round(28 + t * (233 - 28));
  const g = Math.round(70 + t * (196 - 70));
  const b = Math.round(95 + (1 - Math.abs(t - 0.5) * 2) * 105 - t * 25);
  return `rgb(${r},${g},${b})`;
}

const hm = document.getElementById('heatmap');
hm.style.gridTemplateColumns = `repeat(${DATA.binsX}, 1fr)`;

let selectedCell = bestCell;
let viewMode = 'tile'; // 'tile' | 'rooms' | 'ascii'

function renderHeatmap() {
  hm.innerHTML = '';
  for (let by = DATA.binsY - 1; by >= 0; by--) {
    for (let bx = 0; bx < DATA.binsX; bx++) {
      const div = document.createElement('div');
      const c = cellMap.get(`${bx},${by}`);
      if (!c) {
        div.className = 'cell empty';
      } else {
        div.className = 'cell filled' + (selectedCell === c ? ' selected' : '');
        div.style.background = fitColor(c.fitness);
        div.style.color = '#091016';
        div.textContent = Math.round(c.fitness);
        div.title = `${DATA.axisX}: ${c.behaviorX}\n${DATA.axisY}: ${c.behaviorY}\nFitness: ${c.fitness}`;
        div.onclick = () => { selectedCell = c; renderHeatmap(); renderInspector(); };
      }
      hm.appendChild(div);
    }
  }
}

function renderExtraCard() {
  const box = document.getElementById('extraCard');
  let html = '';
  if (DATA.subject) {
    html += `<h2>Exact 1x1 Target Subject (${DATA.subject.w}×${DATA.subject.h})</h2>`;
    html += `<pre class="ascii" style="font-size:13px;line-height:1.15;background:#0b0f13;padding:10px;border-radius:6px">${DATA.subject.rows.join('\n')}</pre>`;
  }
  if (DATA.hotspots && DATA.hotspots.length > 0) {
    html += `<h2 style="margin-top:${DATA.subject ? '14px' : '0'}">Top Contradiction Hotspots</h2>`;
    html += `<ul class="hotspot-list">` + DATA.hotspots.map(h => `<li><code>${h.pair}</code> (${h.count}×)</li>`).join('') + `</ul>`;
  } else {
    html += `<h2>Contradiction Diagnostics</h2><div style="font-size:0.82rem;color:var(--accent)">Zero contradiction hotspots recorded!</div>`;
  }
  box.innerHTML = html;

  const legend = document.getElementById('legend');
  if (DATA.canyonShells) {
    legend.innerHTML = `
      <span><i class="swatch" style="background:#1c252e;border:1px solid #354454"></i>Canyon Floor (m/,)</span>
      <span><i class="swatch" style="background:#1e568a"></i>Water (~)</span>
      <span><i class="swatch" style="background:#2d6a4f"></i>Tree (T)</span>
      <span><i class="swatch" style="background:#56493d"></i>Unbreachable Shell</span>
      <span><i class="swatch" style="background:#332e2a"></i>Solid Rock</span>
      <span><i class="swatch" style="background:#4ecdc4"></i>Hallway</span>
      <span><i class="swatch" style="background:#e9c46a"></i>Room (In Size Range)</span>
      <span><i class="swatch" style="background:#e76f51"></i>Room (Out of Range)</span>
    `;
  }
}

function renderInspector() {
  if (!selectedCell) return;
  document.getElementById('cellHeading').textContent =
    `Cell (${selectedCell.bx}, ${selectedCell.by}) — ${DATA.axisX}: ${selectedCell.behaviorX} | ${DATA.axisY}: ${selectedCell.behaviorY}`;

  const metricsEl = document.getElementById('metrics');
  metricsEl.innerHTML = Object.entries(selectedCell.metrics)
    .map(([k, v]) => `<div class="metric"><div class="k">${k.replaceAll('_', ' ')}</div><div class="v">${v}</div></div>`)
    .join('');

  const samplesEl = document.getElementById('samples');
  samplesEl.innerHTML = '';

  selectedCell.samples.forEach((s, idx) => {
    const wrap = document.createElement('div');
    wrap.className = 'sample-box';
    const title = document.createElement('div');
    title.className = 'sample-title';
    title.textContent = s.label;
    wrap.appendChild(title);

    if (viewMode === 'ascii') {
      const pre = document.createElement('pre');
      pre.className = 'ascii';
      let lines = [];
      for (let y = 0; y < s.h; y++) {
        let row = '';
        for (let x = 0; x < s.w; x++) {
          const t = DATA.tiles[s.grid[y * s.w + x]];
          row += t ? t.glyph : '?';
        }
        lines.push(row);
      }
      pre.textContent = lines.join('\n');
      wrap.appendChild(pre);
    } else {
      const scale = s.w > 60 ? 9 : 12;
      const canvas = document.createElement('canvas');
      canvas.className = 'map-canvas';
      canvas.width = s.w * scale;
      canvas.height = s.h * scale;
      const ctx = canvas.getContext('2d');
      const shellMask = DATA.canyonShells && DATA.canyonShells[idx] ? DATA.canyonShells[idx].cells : null;
      const origChars = DATA.canyonShells && DATA.canyonShells[idx] ? DATA.canyonShells[idx].orig : null;

      for (let y = 0; y < s.h; y++) {
        for (let x = 0; x < s.w; x++) {
          const i = y * s.w + x;
          const tile = DATA.tiles[s.grid[i]];
          let col = tile ? tile.color : '#ff00ff';

          if (shellMask) {
            if (shellMask[i] === 1) {
              col = (origChars && origChars[i] === 'X') ? '#8d7b68' : '#56493d';
            } else if (shellMask[i] === 2 && origChars) {
              const oc = origChars[i];
              if (oc === '~') col = '#1e568a';
              else if (oc === 'T') col = '#2d6a4f';
              else if (oc === 'm') col = '#1c252e';
              else col = '#141b22';
            }
          }
          if (viewMode === 'rooms' && s.tags) {
            const tag = s.tags[i];
            if (tag === 1) col = '#4ecdc4';
            else if (tag === 2) col = '#e9c46a';
            else if (tag === 3) col = '#e76f51';
          }

          ctx.fillStyle = col;
          ctx.fillRect(x * scale, y * scale, scale, scale);
          ctx.strokeStyle = 'rgba(0,0,0,0.16)';
          ctx.strokeRect(x * scale, y * scale, scale, scale);
        }
      }
      wrap.appendChild(canvas);
    }
    samplesEl.appendChild(wrap);
  });

  const weightsEl = document.getElementById('weights');
  const entries = Object.entries(selectedCell.groupWeights).filter(([k]) => !k.includes('PinnedOnly'));
  const maxW = Math.max(0.01, ...entries.map(([, v]) => v));
  weightsEl.innerHTML = entries.map(([k, v]) => `
    <div class="w-row">
      <div style="display:flex;justify-content:space-between"><span>${k}</span><b>${v}</b></div>
      <div class="w-bar-bg"><div class="w-bar" style="width:${Math.round(100 * v / maxW)}%"></div></div>
    </div>
  `).join('');
}

function setMode(m) {
  viewMode = m;
  document.getElementById('btnRender').classList.toggle('active', m === 'tile');
  document.getElementById('btnRooms').classList.toggle('active', m === 'rooms');
  document.getElementById('btnAscii').classList.toggle('active', m === 'ascii');
  renderInspector();
}

document.getElementById('btnRender').onclick = () => setMode('tile');
document.getElementById('btnRooms').onclick = () => setMode('rooms');
document.getElementById('btnAscii').onclick = () => setMode('ascii');
document.getElementById('btnCopy').onclick = () => {
  if (!selectedCell) return;
  navigator.clipboard.writeText(JSON.stringify(selectedCell.groupWeights, null, 2));
  const btn = document.getElementById('btnCopy');
  btn.textContent = 'Copied!';
  setTimeout(() => btn.textContent = 'Copy Weights JSON', 1200);
};

renderExtraCard();
renderHeatmap();
renderInspector();
</script>
</body>
</html>
""";
}
