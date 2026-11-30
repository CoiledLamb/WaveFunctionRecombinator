using System.Text;
using System.Text.Json;
using WfrQud.Core;

namespace WfrQud.Export;

/// <summary>
/// Universal K-color interactive HTML archive viewer for WfrCompiler.
/// Works for ANY scoring profile (repair | clusters | network | warren | custom.json),
/// renders bitmaps & previews in the input PNG's exact RGB palette (or Qud canyon terrain
/// for warren mode), and downloads exact 1:1 solved PNGs directly from the browser.
/// </summary>
public static class WfrHtmlViewer
{
    public static void WriteReport(string outputPath, WfrCompileResult res)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);

        var paletteRgb = PngRenderer.PaletteToJson(res.Original.Palette);
        bool isCanyon = res.Profile.Mode == "canyon" && res.Canyons is { Length: > 0 };
        var roles = res.Context?.Roles ?? ColorRoles.Resolve(res.Profile, res.Original.Pixels, res.Original.Width, res.Original.Height, res.Original.Palette.Length, res.Original.BackgroundColorIndex);

        var cells = new List<object>();
        for (int by = 0; by < res.Profile.BinsY; by++)
        {
            for (int bx = 0; bx < res.Profile.BinsX; bx++)
            {
                var el = res.Archive[bx, by];
                if (el is null) continue;
                var ev = el.Eval;

                var samples = new List<object>();
                for (int s = 0; s < ev.SamplePixels.Length; s++)
                {
                    if (isCanyon && s < res.Canyons!.Length)
                    {
                        var mask = res.Canyons[s];
                        samples.Add(new
                        {
                            kind = "canyon",
                            label = s < ev.SampleLabels.Length ? ev.SampleLabels[s] : mask.Name,
                            w = mask.Width,
                            h = mask.Height,
                            rows = CanyonRows.Build(ev.SamplePixels[s], mask, roles)
                        });
                    }
                    else
                    {
                        samples.Add(new
                        {
                            kind = "indexed",
                            label = s < ev.SampleLabels.Length ? ev.SampleLabels[s] : $"Sample #{s + 1}",
                            w = ev.SampleWidth,
                            h = ev.SampleHeight,
                            pixels = ev.SamplePixels[s].Select(b => (int)b).ToArray()
                        });
                    }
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
                    bitmap = el.Pixels.Select(b => (int)b).ToArray(),
                    samples
                });
            }
        }

        var payload = new
        {
            name = res.Original.Name,
            profile = res.Profile.Name,
            description = res.Profile.Description,
            bw = res.Original.Width,
            bh = res.Original.Height,
            palette = paletteRgb,
            binsX = res.Profile.BinsX,
            binsY = res.Profile.BinsY,
            axisXLabel = res.Profile.AxisXLabel,
            axisYLabel = res.Profile.AxisYLabel,
            minX = res.Profile.MinX,
            maxX = res.Profile.MaxX,
            minY = res.Profile.MinY,
            maxY = res.Profile.MaxY,
            filled = res.FilledCells,
            totalEvaluated = res.TotalEvaluated,
            elapsedSec = Math.Round(res.Elapsed.TotalSeconds, 2),
            original = res.Original.Pixels.Select(b => (int)b).ToArray(),
            origPatterns = res.OriginalEval.PatternCount,
            origSuccessPct = Math.Round(res.OriginalEval.SuccessRate * 100.0, 1),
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
<title>WFR Archive</title>
<style>
  :root {
    --bg: #0e171b; --panel: #152228; --border: #273e47;
    --text: #dce8ec; --muted: #86a3ad; --gold: #e9c46a; --accent: #4ecdc4;
  }
  * { box-sizing: border-box; }
  body { margin: 0; padding: 20px; background: var(--bg); color: var(--text); font-family: 'Segoe UI', system-ui, sans-serif; }
  header { display: flex; flex-wrap: wrap; justify-content: space-between; align-items: baseline; gap: 12px; border-bottom: 1px solid var(--border); padding-bottom: 12px; margin-bottom: 18px; }
  h1 { margin: 0; font-size: 1.35rem; color: var(--gold); }
  .sub { color: var(--muted); font-size: 0.88rem; margin-top: 3px; }
  .pill { display: flex; gap: 14px; flex-wrap: wrap; background: var(--panel); border: 1px solid var(--border); border-radius: 8px; padding: 8px 14px; font-size: 0.84rem; }
  .pill b { color: var(--accent); }
  .layout { display: grid; grid-template-columns: 420px 1fr; gap: 18px; align-items: start; }
  @media (max-width: 1050px) { .layout { grid-template-columns: 1fr; } }
  .card { background: var(--panel); border: 1px solid var(--border); border-radius: 10px; padding: 14px; }
  .card h2 { margin: 0 0 10px; font-size: 0.98rem; color: var(--accent); display: flex; justify-content: space-between; align-items: center; }
  .grid-wrap { display: grid; grid-template-columns: 26px 1fr; gap: 6px; align-items: center; }
  .y-label { writing-mode: vertical-rl; transform: rotate(180deg); text-align: center; font-size: 0.8rem; color: var(--muted); }
  .x-label { text-align: center; font-size: 0.8rem; color: var(--muted); margin-top: 6px; padding-left: 26px; }
  .heatmap { display: grid; gap: 3px; background: #0a1114; padding: 6px; border-radius: 6px; border: 1px solid var(--border); }
  .cell { aspect-ratio: 1; border-radius: 4px; border: 1px solid #1c2e35; display: flex; align-items: center; justify-content: center; font-size: 0.68rem; font-weight: 700; cursor: pointer; user-select: none; }
  .cell.empty { background: #101b20; cursor: default; color: transparent; }
  .cell.filled:hover { transform: scale(1.08); border-color: #fff; z-index: 2; }
  .cell.selected { border: 2px solid #fff; box-shadow: 0 0 10px rgba(78,205,196,0.7); z-index: 3; }
  .bmp-compare { display: flex; gap: 16px; flex-wrap: wrap; align-items: flex-start; margin-top: 10px; }
  .bmp-box { background: #0a1114; border: 1px solid var(--border); border-radius: 8px; padding: 10px; }
  .bmp-title { font-size: 0.78rem; color: var(--muted); margin-bottom: 6px; }
  canvas { display: block; image-rendering: pixelated; }
  .metrics { display: grid; grid-template-columns: repeat(auto-fill, minmax(130px, 1fr)); gap: 8px; margin-bottom: 12px; }
  .m { background: #0d161a; border: 1px solid var(--border); border-radius: 6px; padding: 7px 9px; }
  .m .k { font-size: 0.68rem; color: var(--muted); text-transform: uppercase; }
  .m .v { font-size: 0.98rem; font-weight: 700; color: var(--gold); margin-top: 2px; }
  .samples { display: flex; flex-direction: column; gap: 12px; margin-top: 14px; }
  .sample-box { background: #0a1114; border: 1px solid var(--border); border-radius: 8px; padding: 10px; }
  .sample-title { font-size: 0.8rem; color: var(--muted); margin-bottom: 6px; }
  button { background: #1e3740; color: var(--text); border: 1px solid var(--border); padding: 6px 12px; border-radius: 6px; cursor: pointer; font-size: 0.82rem; font-weight: 600; }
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
      <h2>MAP-Elites Archive <span style="font-size:0.74rem;color:var(--muted)">Click any cell</span></h2>
      <div class="grid-wrap">
        <div class="y-label" id="yLbl"></div>
        <div class="heatmap" id="heatmap"></div>
      </div>
      <div class="x-label" id="xLbl"></div>
    </div>

    <div class="card" style="margin-top:14px">
      <h2>Original vs. Solved Sample Bitmap</h2>
      <div class="bmp-compare">
        <div class="bmp-box"><div class="bmp-title" id="origTitle">Original</div><canvas id="cOrig"></canvas></div>
        <div class="bmp-box"><div class="bmp-title" id="selTitle">Solved</div><canvas id="cSel"></canvas></div>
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
document.getElementById('title').textContent = `WFR [${D.profile}]: ${D.name} (${D.bw}×${D.bh}, ${D.palette.length} colors)`;
document.getElementById('sub').textContent = D.description;
document.getElementById('xLbl').textContent = `${D.axisXLabel} (${D.minX} → ${D.maxX})`;
document.getElementById('yLbl').textContent = `${D.axisYLabel} (${D.minY} → ${D.maxY})`;
document.getElementById('stats').innerHTML = `
  <span>Evaluated: <b>${D.totalEvaluated}</b></span>
  <span>Archive: <b>${D.filled}/${D.binsX * D.binsY}</b></span>
  <span>Orig Patterns: <b>${D.origPatterns}</b></span>
  <span>Time: <b>${D.elapsedSec}s</b></span>
`;
document.getElementById('origTitle').textContent = `Original (${D.origSuccessPct}% pass)`;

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
  const r = Math.round(30 + t * (233 - 30));
  const g = Math.round(90 + t * (196 - 90));
  const b = Math.round(115 - t * 35);
  return `rgb(${r},${g},${b})`;
}

// Transparent entries draw as a checkerboard in the page's own colors instead of black.
let checkerFill = null;
function checker() {
  if (!checkerFill) {
    const css = getComputedStyle(document.documentElement);
    const c = document.createElement('canvas');
    c.width = c.height = 8;
    const x = c.getContext('2d');
    x.fillStyle = css.getPropertyValue('--bg').trim() || '#0e171b';
    x.fillRect(0, 0, 8, 8);
    x.fillStyle = css.getPropertyValue('--border').trim() || '#273e47';
    x.fillRect(0, 0, 4, 4); x.fillRect(4, 4, 4, 4);
    checkerFill = x.createPattern(c, 'repeat');
  }
  return checkerFill;
}
function rgbStr(idx) {
  const c = D.palette[idx] || [255, 0, 255];
  if (c.length > 3 && c[3] < 128) return checker();
  return `rgb(${c[0]},${c[1]},${c[2]})`;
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
        div.title = `${D.axisXLabel}: ${c.axisX}\n${D.axisYLabel}: ${c.axisY}\nFitness: ${c.fitness} | Patterns: ${c.patterns} | Diffs: ${c.diffs}px`;
        div.onclick = () => { sel = c; renderHeatmap(); renderSelected(); };
      }
      hm.appendChild(div);
    }
  }
}

function drawBitmap(canvas, arr, diffAgainst) {
  const px = Math.max(9, Math.min(16, Math.floor(170 / Math.max(D.bw, D.bh))));
  canvas.width = D.bw * px;
  canvas.height = D.bh * px;
  const ctx = canvas.getContext('2d');
  for (let y = 0; y < D.bh; y++) {
    for (let x = 0; x < D.bw; x++) {
      const i = y * D.bw + x;
      ctx.fillStyle = rgbStr(arr[i]);
      ctx.fillRect(x * px, y * px, px, px);
      ctx.strokeStyle = 'rgba(255,255,255,0.08)';
      ctx.strokeRect(x * px, y * px, px, px);
      if (diffAgainst && arr[i] !== diffAgainst[i]) {
        ctx.strokeStyle = '#ff5722';
        ctx.lineWidth = 2;
        ctx.strokeRect(x * px + 1, y * px + 1, px - 2, px - 2);
        ctx.lineWidth = 1;
      }
    }
  }
}

function drawSample(canvas, s) {
  if (s.kind === 'canyon') {
    const tw = 8, th = 12;
    canvas.width = s.w * tw; canvas.height = s.h * th;
    canvas.style.width = '100%'; canvas.style.height = 'auto';
    const ctx = canvas.getContext('2d');
    for (let y = 0; y < s.h; y++) {
      const r = s.rows[y];
      for (let x = 0; x < s.w; x++) {
        const ch = r[x], px = x * tw, py = y * th;
        if (ch === '#' || ch === 'X') { ctx.fillStyle = '#5e4332'; ctx.fillRect(px, py, tw, th); ctx.fillStyle = '#3d2a1f'; ctx.fillRect(px+1, py+2, tw-2, th-3); }
        else if (ch === '.') { ctx.fillStyle = '#155352'; ctx.fillRect(px, py, tw, th); ctx.fillStyle = '#b1c9c3'; ctx.fillRect(px+3, py+5, 2, 2); }
        else if (ch === '~') { ctx.fillStyle = '#0048bd'; ctx.fillRect(px, py, tw, th); ctx.fillStyle = '#0096ff'; ctx.fillRect(px+1, py+5, tw-2, 2); }
        else if (ch === 'T') { ctx.fillStyle = '#0f3b3a'; ctx.fillRect(px, py, tw, th); ctx.fillStyle = '#00c420'; ctx.fillRect(px+1, py+2, tw-2, th-5); }
        else { ctx.fillStyle = '#0f3b3a'; ctx.fillRect(px, py, tw, th); ctx.fillStyle = '#98875f'; ctx.fillRect(px+3, py+6, 1, 1); }
      }
    }
  } else {
    const px = s.w > 50 ? 10 : 12;
    canvas.width = s.w * px; canvas.height = s.h * px;
    canvas.style.width = '100%'; canvas.style.height = 'auto';
    const ctx = canvas.getContext('2d');
    for (let y = 0; y < s.h; y++) {
      for (let x = 0; x < s.w; x++) {
        ctx.fillStyle = rgbStr(s.pixels[y * s.w + x]);
        ctx.fillRect(x * px, y * px, px, px);
      }
    }
  }
}

const DISPLAY_KEYS = [
  ['success_pct', 'Pass %'], ['fg_coverage_pct', 'Coverage %'], ['playable_cov_pct', 'Playable %'],
  ['clusters_in_range', 'In-Range'], ['connectivity_pct', 'Connect %'], ['motif_fidelity', 'Motif'],
  ['color_balance', 'Palette'], ['edge_traversal_pct', 'Edge Span %'], ['loop_ratio', 'Loops'],
  ['dead_end_pct', 'Dead Ends %'], ['pattern_count', 'Patterns'], ['pixel_diffs', 'Diffs (px)']
];

function renderSelected() {
  if (!sel) return;
  document.getElementById('cellHead').textContent = `Cell (${sel.bx}, ${sel.by}), fitness ${sel.fitness}`;
  document.getElementById('selTitle').textContent = `Solved (${sel.diffs} px changed, ${sel.patterns} patterns)`;
  drawBitmap(document.getElementById('cOrig'), D.original, null);
  drawBitmap(document.getElementById('cSel'), sel.bitmap, D.original);

  document.getElementById('metrics').innerHTML = DISPLAY_KEYS
    .filter(([k]) => sel.metrics[k] !== undefined)
    .map(([k, lbl]) => `<div class="m"><div class="k">${lbl}</div><div class="v">${sel.metrics[k]}</div></div>`)
    .join('');

  const sBox = document.getElementById('samples');
  sBox.innerHTML = '';
  for (const s of sel.samples) {
    const wrap = document.createElement('div');
    wrap.className = 'sample-box';
    wrap.innerHTML = `<div class="sample-title">${s.label}</div>`;
    const c = document.createElement('canvas');
    drawSample(c, s);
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
    const rgb = D.palette[sel.bitmap[i]] || [0, 0, 0];
    img.data[i * 4] = rgb[0]; img.data[i * 4 + 1] = rgb[1]; img.data[i * 4 + 2] = rgb[2]; img.data[i * 4 + 3] = rgb.length > 3 ? rgb[3] : 255;
  }
  ctx.putImageData(img, 0, 0);
  const a = document.createElement('a');
  a.download = `${D.name}_${D.profile}_${sel.bx}_${sel.by}.png`;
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
