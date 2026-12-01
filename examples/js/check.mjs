// Loads a WFR model export with wfr-model.js, solves a few maps and checks every neighboring pair
// against the json's adjacency. Proves the format is usable outside C#.
//   node examples/js/check.mjs <file.wfr.json | folder holding one>
import { readFileSync, readdirSync, statSync } from 'node:fs';
import { join } from 'node:path';
import { loadModel, solve } from './wfr-model.js';

let path = process.argv[2];
if (!path) { console.error('usage: node check.mjs <file.wfr.json | folder>'); process.exit(2); }
if (statSync(path).isDirectory()) {
  const hit = readdirSync(path).find(f => f.endsWith('.wfr.json'));
  if (!hit) { console.error(`no .wfr.json in ${path}`); process.exit(2); }
  path = join(path, hit);
}

const model = loadModel(JSON.parse(readFileSync(path, 'utf8')));
const W = 24, H = 16;
const periodic = model.suggested?.periodic ?? false;
let solved = 0;
for (let seed = 1; seed <= 5; seed++) {
  const map = solve(model, { width: W, height: H, periodic, seed, tries: 20 });
  if (!map) continue;
  solved++;
  for (let y = 0; y < H; y++)
    for (let x = 0; x < W; x++) {
      const p = map.patterns[x + y * W];
      if (map.pixels[x + y * W] !== model.output[p]) throw new Error(`seed ${seed}: cell ${x},${y} outputs the wrong pixel`);
      for (const [d, dx, dy] of [[1, 1, 0], [2, 0, 1]]) {
        let nx = x + dx, ny = y + dy;
        if (periodic) { nx %= W; ny %= H; } else if (nx >= W || ny >= H) continue;
        const q = map.patterns[nx + ny * W];
        if (!model.allowed[p][d].includes(q))
          throw new Error(`seed ${seed}: pattern ${q} at ${nx},${ny} is not allowed next to ${p}`);
      }
    }
}
if (solved === 0) { console.error(`${path}: no seed solved a ${W}x${H} map`); process.exit(1); }
console.log(`ok: ${path}: ${model.P} patterns, N=${model.N}, ${solved}/5 seeds solved ${W}x${H}${periodic ? ' (wrapping)' : ''}, every neighbor pair allowed`);
