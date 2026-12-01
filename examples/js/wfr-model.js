// wfr-model.js: a standalone reader and solver for WFR's model export (<name>.wfr.json, format
// "wfr-overlapping-model" v1). No dependencies; works in browsers, Node and Deno. It is a reference for
// porting to your engine (GDScript, Lua, ...), so it favors plain code over speed.
//
//   import { loadModel, solve } from './wfr-model.js';
//   const model = loadModel(JSON.parse(text));
//   const map = solve(model, { width: 48, height: 32, seed: 7 }); // null if every try contradicted
//   // map.pixels[y * map.width + x] is a color index into model.palette
//
// Cells hold patterns. A cell's pattern may sit next to its neighbor's only when the json's adjacency
// lists it, and a cell outputs pixel (anchor, anchor) of its pattern.

const DX = [0, 1, 0, -1], DY = [-1, 0, 1, 0]; // north, east, south, west; y grows downward
const OPPOSITE = [2, 3, 0, 1];

export function loadModel(json) {
  if (json.format !== 'wfr-overlapping-model' || json.version !== 1)
    throw new Error('not a wfr-overlapping-model v1 file');
  const P = json.patterns.length, N = json.N;
  const { offsets, ids } = json.adjacency;
  if (json.weights.length !== P || offsets.length !== P * 4 + 1) throw new Error('model json: wrong array sizes');
  // allowed[p][d]: patterns that may sit on side d of pattern p
  const allowed = [];
  for (let p = 0; p < P; p++) {
    allowed.push([0, 1, 2, 3].map(d => ids.slice(offsets[p * 4 + d], offsets[p * 4 + d + 1])));
  }
  const output = json.patterns.map(px => px[json.anchor * N + json.anchor]);
  return {
    N, P, anchor: json.anchor, colorCount: json.colorCount, palette: json.palette ?? null,
    patterns: json.patterns, weights: json.weights, allowed, output, suggested: json.output ?? null
  };
}

// Small seeded RNG (mulberry32), so a seed always gives the same map.
function rng(seed) {
  let a = seed >>> 0;
  return () => {
    a = (a + 0x6D2B79F5) >>> 0;
    let t = a;
    t = Math.imul(t ^ (t >>> 15), t | 1);
    t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

export function solve(model, { width, height, periodic = false, seed = 1, tries = 10 } = {}) {
  for (let k = 0; k < tries; k++) {
    const r = solveOnce(model, width, height, periodic, rng(seed + k * 7919));
    if (r) return r;
  }
  return null;
}

function solveOnce(m, W, H, periodic, random) {
  const { P, allowed, weights } = m;
  const cells = W * H;
  const wave = new Uint8Array(cells * P).fill(1);
  const count = new Int32Array(cells).fill(P);
  // support[(i * P + q) * 4 + d]: how many patterns still possible in i's neighbor on side d allow q next to them
  const support = new Int32Array(cells * P * 4);
  const neighbor = (i, d) => {
    let x = (i % W) + DX[d], y = Math.floor(i / W) + DY[d];
    if (periodic) { x = (x + W) % W; y = (y + H) % H; }
    else if (x < 0 || y < 0 || x >= W || y >= H) return -1;
    return x + y * W;
  };
  const stack = [];
  const ban = (i, q) => {
    if (!wave[i * P + q]) return;
    wave[i * P + q] = 0;
    count[i]--;
    stack.push(i, q);
  };

  for (let i = 0; i < cells; i++)
    for (let q = 0; q < P; q++)
      for (let d = 0; d < 4; d++) support[(i * P + q) * 4 + d] = allowed[q][d].length;
  // A pattern with no possible neighbor on a side can't stand where the map has a cell on that side.
  for (let i = 0; i < cells; i++)
    for (let q = 0; q < P; q++)
      for (let d = 0; d < 4; d++)
        if (allowed[q][d].length === 0 && neighbor(i, d) >= 0) { ban(i, q); break; }

  const propagate = () => {
    while (stack.length) {
      const p = stack.pop(), j = stack.pop();
      for (let d = 0; d < 4; d++) {
        const i = neighbor(j, d);
        if (i < 0) continue;
        // p left cell j, so every q that p allowed on side d loses one supporter, seen from i on side OPPOSITE[d]
        for (const q of allowed[p][d]) {
          const s = (i * P + q) * 4 + OPPOSITE[d];
          if (--support[s] === 0) ban(i, q);
        }
      }
    }
    for (let i = 0; i < cells; i++) if (count[i] === 0) return false;
    return true;
  };
  if (!propagate()) return null;

  for (;;) {
    // lowest-entropy undecided cell, with a little noise to break ties
    let best = -1, bestH = Infinity;
    for (let i = 0; i < cells; i++) {
      if (count[i] === 1) continue;
      let sw = 0, swl = 0;
      for (let q = 0; q < P; q++) if (wave[i * P + q]) { const w = weights[q]; sw += w; swl += w * Math.log(w); }
      const h = Math.log(sw) - swl / sw + random() * 1e-6;
      if (h < bestH) { bestH = h; best = i; }
    }
    if (best < 0) break;
    let total = 0;
    for (let q = 0; q < P; q++) if (wave[best * P + q]) total += weights[q];
    let pick = random() * total, chosen = -1;
    for (let q = 0; q < P; q++) {
      if (!wave[best * P + q]) continue;
      chosen = q;
      if ((pick -= weights[q]) <= 0) break;
    }
    for (let q = 0; q < P; q++) if (q !== chosen) ban(best, q);
    if (!propagate()) return null;
  }

  const patternAt = new Int32Array(cells);
  const pixels = new Uint8Array(cells);
  for (let i = 0; i < cells; i++) {
    let q = 0;
    while (!wave[i * P + q]) q++;
    patternAt[i] = q;
    pixels[i] = m.output[q];
  }
  return { width: W, height: H, pixels, patterns: patternAt };
}
