# Trust scores: baseline and acceptance

Measured with `truthcheck` (default 1200 candidates at 10 rolls, 500 truth rolls per elite).
Gap = reported pass rate minus the 500-roll pass rate, in percentage points, over the final elites.
An overclaim is a gap above 2 points.

## Before

Build: commit `72197bb` (no confirm, no audit). Machine: 4-core cloud container, .NET 10 runtime
running the net9.0 build. Times here are NOT the reference machine and are not the budget check;
the gaps don't depend on the machine because every roll is seeded.

| profile | input | elites | mean gap | max gap | overclaims | search time (cloud) |
|---|---|---|---|---|---|---|
| dungeon | `presets/warren_snippets/cluster_01_20x13.png` | 23 | 0.1pts | 0.8pts | 0/23 | 142.4s |
| network | `inputs/road_web_2color.png` | 67 | 0.0pts | 0.4pts | 0/67 | 163.9s |
| clusters | `inputs/archipelago_4color.png` | 36 | 6.4pts | 30.0pts | 21/36 | 126.0s |
| repair | `inputs/sideview_platformer.png (lock mask, sym 2, ground 1)` | 35 | 7.5pts | 37.0pts | 17/35 | 18.5s |
| warren | `inputs/warren_v3_raw.png` | 13 | 2.6pts | 8.2pts | 8/13 | 109.3s |

```
TRUTH elites=23 mean_abs_gap=0.1pts max_gap=0.8pts overclaims=0/23 in_range=0/0
TRUTH elites=67 mean_abs_gap=0.0pts max_gap=0.4pts overclaims=0/67 in_range=0/0
TRUTH elites=36 mean_abs_gap=6.4pts max_gap=30.0pts overclaims=21/36 in_range=0/0
TRUTH elites=35 mean_abs_gap=7.5pts max_gap=37.0pts overclaims=17/35 in_range=0/0
TRUTH elites=13 mean_abs_gap=2.6pts max_gap=8.2pts overclaims=8/13 in_range=0/0
```

Reading: dungeon and network elites essentially always pass, so screening at 10 rolls
can't overclaim them. clusters, repair and warren are where lucky 10/10 screens win slots:
up to 30–37 points on single elites. The `warren` input loaded as written.

## After

Build: `trust-scores` with defaults (`--confirm 20 --audit 100`). Same cloud machine as "Before".
Fitness overclaim = stored fitness minus fitness on the 500 truth rolls (mean / worst elite).

| profile | elites | mean gap | max gap | overclaims | in range | fitness overclaim | search / whole run (cloud) |
|---|---|---|---|---|---|---|---|
| dungeon | 18 (was 23) | 0.2pts (was 0.1pts) | 1.0pts | 0/18 | 16/18 | +0.08 / +1.88 | 201.3s / 234.0s |
| network | 53 (was 67) | 0.1pts (was 0.0pts) | 2.2pts | 1/53 | 53/53 | +0.01 / +2.52 | 147.7s / 195.3s |
| clusters | 31 (was 36) | 2.6pts (was 6.4pts) | 12.0pts | 8/31 | 29/31 | -0.12 / +4.54 | 154.3s / 200.3s |
| repair | 40 (was 35) | 1.7pts (was 7.5pts) | 8.6pts | 3/40 | 37/40 | -0.29 / +4.83 | 24.0s / 32.1s |
| warren | 3 (was 13) | 1.3pts (was 2.6pts) | 2.0pts | 1/3 | 3/3 | +0.16 / +0.45 | 137.0s / 146.5s |

```
TRUTH elites=18 mean_abs_gap=0.2pts max_gap=1.0pts overclaims=0/18 in_range=16/18
TRUTH elites=53 mean_abs_gap=0.1pts max_gap=2.2pts overclaims=1/53 in_range=53/53
TRUTH elites=31 mean_abs_gap=2.6pts max_gap=12.0pts overclaims=8/31 in_range=29/31
TRUTH elites=40 mean_abs_gap=1.7pts max_gap=8.6pts overclaims=3/40 in_range=37/40
TRUTH elites=3 mean_abs_gap=1.3pts max_gap=2.0pts overclaims=1/3 in_range=3/3
```

## Verdict

- **Ranges hold: pass.** Pooled over the five profiles, 138 of 145 audited elites (95.2%) have the
  500-roll truth inside their reported 95% range. The bar was 90%.
- **Gap shrinks: pass.** On every profile where "Before" was above 2 points, the mean gap is smaller:
  clusters 6.4 → 2.6, repair 7.5 → 1.7, warren 2.6 → 1.3 points.
- **Side effect worth knowing:** confirm leaves fewer filled cells (dungeon 23 → 18, network 67 → 53,
  clusters 36 → 31, warren 13 → 3; repair went up, 35 → 40). Cells that only lucky screens could reach
  now stay empty. That is the intended trade, but warren's grid gets thin.
- **Timing:** see the reference-machine section below.

## Timing on the reference machine

Ryzen 9 7950X3D, pinned to 4 physical cores (`/affinity 55`), one run at a time, .NET 9, build
`4f9f827`, default flags (`--confirm 20 --audit 100`, 1200 candidates). Wall time of the whole
`compile` command (search, previews, audit, size curve, report files).

| profile | total | search ("Finished") | verdict (pass < 150 s, warn 150–300 s) |
|---|---|---|---|
| dungeon | 151.8 s | 126.1 s | **warning**, 1.8 s over |
| network | 122.5 s | 86.9 s | pass |
| clusters | 134.5 s | 100.4 s | pass |
| repair | 22.3 s | 16.3 s | pass |
| warren | 94.3 s | 87.1 s | pass |

Same machine, dungeon with `--confirm 0 --audit 0` (old behaviour): 105.6 s total, 101.2 s search.
So on dungeon the trust work costs about 46 s: about 25 s of confirm rolls inside the search
(15,210 vs 11,120 collapses) and about 21 s of audit and size curve afterwards. The design had
projected 109 s search / 128 s total for dungeon; measured is 126 s / 152 s.

Nothing is over the 5:00 ceiling, nothing was tuned. If dungeon needs to come under 2:30, the
cheapest levers are the ones the design already exposes: `--confirm 12` or `--audit 60`.
