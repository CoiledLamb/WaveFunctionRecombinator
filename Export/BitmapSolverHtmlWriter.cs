using System.Text;
using System.Text.Json;
using WfrQud.Core;
using WfrQud.Tests;

namespace WfrQud.Export;

/// <summary>
/// Generates a self-contained interactive HTML viewer for WFR's Pixel-Evolving N=3 Bitmap Compiler:
/// click any cell on the MAP-Elites grid to inspect pixel diffs vs. original, view live Qud-palette
/// canyon collapses, and click "Download 1:1 Solved PNG" straight from the browser!
/// </summary>
public static class BitmapSolverHtmlWriter
{
    public static void WriteReport(string outputPath, BitmapSolverResult res)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);

        var cells = new List<object>();
        for (int by = 0; by < res.BinsY; by++)
        {
            for (int bx = 0; bx < res.BinsX; bx++)
            {
                var el = res.Archive[bx, by];
                if (el is null) continue;

                var ev = el.Eval;
                var samples = new List<object>();
                for (int s = 0; s < ev.SampleSymbols.Length && s < res.Canyons.Length; s++)
                {
                    var mask = res.Canyons[s];
                    samples.Add(new
                    {
                        label = s < ev.SampleLabels.Length ? ev.SampleLabels[s] : mask.Name,
                        w = mask.Width,
                        h = mask.Height,
                        rows = Test4BitmapSolver.BuildQudRenderRowsFromBytes(ev.SampleSymbols[s], mask)
                    });
                }

                cells.Add(new
                {
                    bx,
                    by,
                    fitness = Math.Round(ev.Fitness, 2),
                    playableCov = Math.Round(ev.AvgPlayableCoverage, 1),
                    rawCov = Math.Round(ev.AvgMesaCoverage, 1),
                    connRooms = Math.Round(ev.AvgConnRooms, 1),
                    connPct = Math.Round(ev.AvgConnectivity, 1),
                    loopsPct = Math.Round(ev.AvgLoopRooms, 1),
                    hallPct = Math.Round(ev.AvgHallwayPct, 1),
                    deadPct = Math.Round(ev.AvgDeadEndPct, 1),
                    successPct = Math.Round(ev.SuccessRate * 100.0, 1),
                    patterns = ev.PatternCount,
                    diffs = ev.PixelDiffs,
                    bitmap = el.Bitmap.Select(b => (int)b).ToArray(),
                    samples
                });
            }
        }

        var payload = new
        {
            name = res.Name,
            bw = res.Width,
            bh = res.Height,
            binsX = res.BinsX,
            binsY = res.BinsY,
            minX = res.MinX,
            maxX = res.MaxX,
            minY = res.MinY,
            maxY = res.MaxY,
            filled = res.FilledCells,
            totalEvaluated = res.TotalEvaluated,
            elapsedSec = Math.Round(res.Elapsed.TotalSeconds, 2),
            original = res.OriginalBitmap.Select(b => (int)b).ToArray(),
            origStats = new
            {
                patterns = res.OriginalEval.PatternCount,
                successPct = Math.Round(res.OriginalEval.SuccessRate * 100.0, 1),
                playableCov = Math.Round(res.OriginalEval.AvgPlayableCoverage, 1),
                rawCov = Math.Round(res.OriginalEval.AvgMesaCoverage, 1),
                connRooms = Math.Round(res.OriginalEval.AvgConnRooms, 1),
                connPct = Math.Round(res.OriginalEval.AvgConnectivity, 1),
                fitness = Math.Round(res.OriginalEval.Fitness, 2)
            },
            cells
        };

        string html = HtmlTemplate.Replace("__DATA_JSON__", JsonSerializer.Serialize(payload));
        File.WriteAllText(outputPath, html, Encoding.UTF8);
    }

    private const string HtmlTemplate = """
<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="UTF-8">
<meta name="viewport" content="width=device-width, initial-scale=1.0">
<title>WFR N=3 Bitmap Compiler — MAP-Elites Archive</title>
<style>
  :root {
    --bg: #0c2323;
    --panel: #113030;
    --border: #205252;
    --text: #d6e6e1;
    --muted: #84aba3;
    --gold: #cfc041;
    --accent: #b1c9c3;
    --diff: #d74200;
  }
  * { box-sizing: border-box; }
  body { margin: 0; padding: 20px; background: var(--bg); color: var(--text); font-family: 'Segoe UI', system-ui, sans-serif; }
  header { display: flex; flex-wrap: wrap; justify-content: space-between; align-items: baseline; gap: 12px; border-bottom: 1px solid var(--border); padding-bottom: 12px; margin-bottom: 18px; }
  h1 { margin: 0; font-size: 1.35rem; color: var(--gold); }
  .sub { color: var(--muted); font-size: 0.88rem; margin-top: 3px; }
  .pill { display: flex; gap: 14px; flex-wrap: wrap; background: var(--panel); border: 1px solid var(--border); border-radius: 8px; padding: 8px 14px; font-size: 0.84rem; }
  .pill b { color: var(--gold); }
  .layout { display: grid; grid-template-columns: 420px 1fr; gap: 18px; align-items: start; }
  @media (max-width: 1050px) { .layout { grid-template-columns: 1fr; } }
  .card { background: var(--panel); border: 1px solid var(--border); border-radius: 10px; padding: 14px; }
  .card h2 { margin: 0 0 10px; font-size: 0.98rem; color: var(--accent); display: flex; justify-content: space-between; align-items: center; }
  .grid-wrap { display: grid; grid-template-columns: 26px 1fr; gap: 6px; align-items: center; }
  .y-label { writing-mode: vertical-rl; transform: rotate(180deg); text-align: center; font-size: 0.8rem; color: var(--muted); }
  .x-label { text-align: center; font-size: 0.8rem; color: var(--muted); margin-top: 6px; padding-left: 26px; }
  .heatmap { display: grid; gap: 3px; background: #091b1b; padding: 6px; border-radius: 6px; border: 1px solid var(--border); }
  .cell { aspect-ratio: 1; border-radius: 4px; border: 1px solid #163d3d; display: flex; align-items: center; justify-content: center; font-size: 0.68rem; font-weight: 700; cursor: pointer; user-select: none; }
  .cell.empty { background: #0d2626; cursor: default; color: transparent; }
  .cell.filled:hover { transform: scale(1.08); border-color: #fff; z-index: 2; }
  .cell.selected { border: 2px solid #fff; box-shadow: 0 0 10px rgba(207,192,65,0.7); z-index: 3; }
  .bmp-compare { display: flex; gap: 18px; flex-wrap: wrap; align-items: flex-start; margin-top: 10px; }
  .bmp-box { background: #091b1b; border: 1px solid var(--border); border-radius: 8px; padding: 10px; }
  .bmp-title { font-size: 0.78rem; color: var(--muted); margin-bottom: 6px; }
  canvas { display: block; image-rendering: pixelated; }
  .metrics { display: grid; grid-template-columns: repeat(auto-fill, minmax(128px, 1fr)); gap: 8px; margin-bottom: 12px; }
  .m { background: #0b2222; border: 1px solid var(--border); border-radius: 6px; padding: 7px 9px; }
  .m .k { font-size: 0.68rem; color: var(--muted); text-transform: uppercase; }
  .m .v { font-size: 1rem; font-weight: 700; color: var(--gold); margin-top: 2px; }
  .samples { display: flex; flex-direction: column; gap: 12px; margin-top: 14px; }
  .sample-box { background: #091b1b; border: 1px solid var(--border); border-radius: 8px; padding: 10px; }
  .sample-title { font-size: 0.8rem; color: var(--muted); margin-bottom: 6px; }
  button { background: #1a4747; color: var(--text); border: 1px solid var(--border); padding: 6px 12px; border-radius: 6px; cursor: pointer; font-size: 0.82rem; font-weight: 600; }
  button:hover { border-color: var(--gold); color: var(--gold); }
</style>
</head>
<body>
<header>
  <div>
    <h1 id="title"></h1>
    <div class="sub" id="sub"></div>
  </div>
  <div class="pill" id="stats"></div>
</header>

<div class="layout">
  <div>
    <div class="card">
      <h2>MAP-Elites Solved Bitmaps <span style="font-size:0.74rem;color:var(--muted)">Click any cell</span></h2>
      <div class="grid-wrap">
        <div class="y-label" id="yLbl"></div>
        <div class="heatmap" id="heatmap"></div>
      </div>
      <div class="x-label" id="xLbl"></div>
    </div>

    <div class="card" style="margin-top:14px">
      <h2>Original vs. Selected Solved Bitmap</h2>
      <div class="bmp-compare">
        <div class="bmp-box">
          <div class="bmp-title" id="origTitle">Original</div>
          <canvas id="cOrig"></canvas>
        </div>
        <div class="bmp-box">
          <div class="bmp-title" id="selTitle">Solved (orange = diff)</div>
          <canvas id="cSel"></canvas>
        </div>
      </div>
    </div>
  </div>

  <div class="card">
    <h2>
      <span id="cellHead">Select a cell</span>
      <button id="btnDownload">Download 1:1 Solved PNG</button>
    </h2>
    <div class="metrics" id="metrics"></div>
    <div class="samples" id="samples"></div>
  </div>
</div>

<script>
const D = __DATA_JSON__;
document.getElementById('title').textContent = `WFR N=3 Bitmap Compiler — ${D.name} (${D.bw}×${D.bh})`;
document.getElementById('sub').textContent = `AC-4 exact 3×3 D4 Overlapping WFC pixel evolution across real Caves of Qud canyons (0 cliff breaches).`;
document.getElementById('xLbl').textContent = `Playable Main-Warren Coverage % (${D.minX} → ${D.maxX})`;
document.getElementById('yLbl').textContent = `Connected Rooms in Size Range (${D.minY} → ${D.maxY})`;
document.getElementById('stats').innerHTML = `
  <span>Evaluated: <b>${D.totalEvaluated}</b></span>
  <span>Archive Filled: <b>${D.filled}/${D.binsX * D.binsY}</b></span>
  <span>Orig Patterns: <b>${D.origStats.patterns}</b></span>
  <span>Time: <b>${D.elapsedSec}s</b></span>
`;
document.getElementById('origTitle').textContent = `Original (${D.origStats.successPct}% pass, ${D.origStats.playableCov}% playable)`;

const map = new Map();
let minF = Infinity, maxF = -Infinity, best = null;
for (const c of D.cells) {
  map.set(`${c.bx},${c.by}`, c);
  if (c.fitness < minF) minF = c.fitness;
  if (c.fitness > maxF) maxF = c.fitness;
  if (!best || c.fitness > best.fitness) best = c;
}
let sel = best;

function fitColor(f) {
  const t = maxF > minF ? Math.max(0, Math.min(1, (f - minF) / (maxF - minF))) : 1;
  const r = Math.round(25 + t * (207 - 25));
  const g = Math.round(95 + t * (192 - 95));
  const b = Math.round(95 - t * 30);
  return `rgb(${r},${g},${b})`;
}

const hm = document.getElementById('heatmap');
hm.style.gridTemplateColumns = `repeat(${D.binsX}, 1fr)`;

function renderHeatmap() {
  hm.innerHTML = '';
  for (let by = D.binsY - 1; by >= 0; by--) {
    for (let bx = 0; bx < D.binsX; bx++) {
      const div = document.createElement('div');
      const c = map.get(`${bx},${by}`);
      if (!c) { div.className = 'cell empty'; }
      else {
        div.className = 'cell filled' + (c === sel ? ' selected' : '');
        div.style.background = fitColor(c.fitness);
        div.style.color = '#071414';
        div.textContent = Math.round(c.fitness);
        div.title = `Playable cov: ${c.playableCov}% | Rooms: ${c.connRooms} | Pass: ${c.successPct}% | Patterns: ${c.patterns} | Diffs: ${c.diffs}px`;
        div.onclick = () => { sel = c; renderHeatmap(); renderSelected(); };
      }
      hm.appendChild(div);
    }
  }
}

function drawBitmap(canvas, arr, diffAgainst) {
  const px = Math.max(9, Math.min(15, Math.floor(170 / Math.max(D.bw, D.bh))));
  canvas.width = D.bw * px;
  canvas.height = D.bh * px;
  const ctx = canvas.getContext('2d');
  const cols = ['#10181b', '#868d8b', '#f2f7f5'];
  for (let y = 0; y < D.bh; y++) {
    for (let x = 0; x < D.bw; x++) {
      const i = y * D.bw + x;
      ctx.fillStyle = cols[arr[i]];
      ctx.fillRect(x * px, y * px, px, px);
      ctx.strokeStyle = 'rgba(255,255,255,0.06)';
      ctx.strokeRect(x * px, y * px, px, px);
      if (diffAgainst && arr[i] !== diffAgainst[i]) {
        ctx.strokeStyle = '#d74200';
        ctx.lineWidth = 2;
        ctx.strokeRect(x * px + 1, y * px + 1, px - 2, px - 2);
        ctx.lineWidth = 1;
      }
    }
  }
}

// Qud palette preview on HTML canvas (k/K/y/w/b/G + warm rock walls)
function drawQudSample(canvas, sample) {
  const tw = 8, th = 12;
  canvas.width = sample.w * tw;
  canvas.height = sample.h * th;
  canvas.style.width = '100%';
  canvas.style.height = 'auto';
  const ctx = canvas.getContext('2d');
  const rows = sample.rows;
  for (let y = 0; y < sample.h; y++) {
    const r = rows[y];
    for (let x = 0; x < sample.w; x++) {
      const ch = r[x];
      const px = x * tw, py = y * th;
      if (ch === '#' || ch === 'X') {
        ctx.fillStyle = '#5e4332';
        ctx.fillRect(px, py, tw, th);
        ctx.fillStyle = '#3d2a1f';
        ctx.fillRect(px + 1, py + 2, tw - 2, th - 3);
      } else if (ch === '.') {
        ctx.fillStyle = '#155352';
        ctx.fillRect(px, py, tw, th);
        ctx.fillStyle = '#b1c9c3';
        ctx.fillRect(px + 3, py + 5, 2, 2);
      } else if (ch === '~') {
        ctx.fillStyle = '#0048bd';
        ctx.fillRect(px, py, tw, th);
        ctx.fillStyle = '#0096ff';
        ctx.fillRect(px + 1, py + 5, tw - 2, 2);
      } else if (ch === 'T') {
        ctx.fillStyle = '#0f3b3a';
        ctx.fillRect(px, py, tw, th);
        ctx.fillStyle = '#00c420';
        ctx.fillRect(px + 1, py + 2, tw - 2, th - 5);
      } else {
        ctx.fillStyle = '#0f3b3a';
        ctx.fillRect(px, py, tw, th);
        ctx.fillStyle = '#98875f';
        ctx.fillRect(px + 3, py + 6, 1, 1);
      }
    }
  }
}

function renderSelected() {
  if (!sel) return;
  document.getElementById('cellHead').textContent = `Cell (${sel.bx}, ${sel.by}) — Fitness ${sel.fitness}`;
  document.getElementById('selTitle').textContent = `Solved (${sel.diffs} px changed, ${sel.patterns} patterns)`;
  drawBitmap(document.getElementById('cOrig'), D.original, null);
  drawBitmap(document.getElementById('cSel'), sel.bitmap, D.original);

  const items = [
    ['Pass Rate', sel.successPct + '%'],
    ['Playable Cov', sel.playableCov + '%'],
    ['Raw Mesa Cov', sel.rawCov + '%'],
    ['Conn Rooms', sel.connRooms],
    ['Connectivity', sel.connPct + '%'],
    ['Loop Rooms', sel.loopsPct + '%'],
    ['Hallways', sel.hallPct + '%'],
    ['3x3 Patterns', `${sel.patterns} (orig ${D.origStats.patterns})`],
    ['Pixel Diffs', sel.diffs + ' px'],
  ];
  document.getElementById('metrics').innerHTML = items.map(([k,v]) => `<div class="m"><div class="k">${k}</div><div class="v">${v}</div></div>`).join('');

  const sBox = document.getElementById('samples');
  sBox.innerHTML = '';
  for (const s of sel.samples) {
    const wrap = document.createElement('div');
    wrap.className = 'sample-box';
    wrap.innerHTML = `<div class="sample-title">${s.label}</div>`;
    const c = document.createElement('canvas');
    drawQudSample(c, s);
    wrap.appendChild(c);
    sBox.appendChild(wrap);
  }
}

document.getElementById('btnDownload').onclick = () => {
  if (!sel) return;
  const c = document.createElement('canvas');
  c.width = D.bw; c.height = D.bh;
  const ctx = c.getContext('2d');
  const img = ctx.createImageData(D.bw, D.bh);
  for (let i = 0; i < sel.bitmap.length; i++) {
    const v = sel.bitmap[i] === 0 ? 0 : (sel.bitmap[i] === 1 ? 128 : 255);
    img.data[i * 4] = v; img.data[i * 4 + 1] = v; img.data[i * 4 + 2] = v; img.data[i * 4 + 3] = 255;
  }
  ctx.putImageData(img, 0, 0);
  const a = document.createElement('a');
  a.download = `${D.name}_solved_${sel.bx}_${sel.by}.png`;
  a.href = c.toDataURL('image/png');
  a.click();
};

renderHeatmap();
renderSelected();
</script>
</body>
</html>
""";
}
