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

(Task 8.)
