# Allocation implementation command record

All commands ran in this worktree on `perf/mob-ai-search-allocations`. Commands below are the
build, measurement, validation and Git operations; source inspection used `Get-Content`, `rg`,
`git status`, `git diff` and `git log`. No tools or packages were installed.

| Command | Exit | Key output |
| --- | ---: | --- |
| `git submodule update --init` | 0 | Submodule initialized before building. |
| `git switch -c perf/mob-ai-search-allocations origin/26.3.x` | 0 | `Switched to a new branch 'perf/mob-ai-search-allocations'` |
| `git merge origin/perf/mob-ai-baseline` | 0 | `Merge made by the 'ort' strategy.`; merged base `691f229f67379b4f3c24cb5049bbd2035178bd06` |
| `dotnet run --project Obsidian.MobAiBench -c Release -- --cpu 30` | 0 | `bytes/tick,797108.7571,0.0136,797108.7520,797108.7880`; seven fingerprints `c89537d451dd1c7f` |
| `git add Obsidian.MobAiBench/results/baseline-691f229f6-cpu30.txt` | 0 | Baseline output staged. |
| `git commit -m 'perf(ai): record current navigation allocation baseline'` | 0 | `[perf/mob-ai-search-allocations 9de0ae3d4] perf(ai): record current navigation allocation baseline` |
| `dotnet run --project Obsidian.MobAiBench -c Release -- --cpu 30` (collision diagnostic) | 0 | `bytes/tick,710842.6200,0.3125,710842.4960,710843.3280`; seven identical fingerprints |
| `git diff --output=.artifacts/collision.patch -- Obsidian/Entities/AI/GroundNodeEvaluator.cs Obsidian/Entities/AI/MobTerrain.cs Obsidian/Entities/AI/PathFinder.cs` | 0 | Saved the candidate while rebuilding the exact preceding source. |
| `git restore --source=HEAD -- Obsidian/Entities/AI/GroundNodeEvaluator.cs Obsidian/Entities/AI/MobTerrain.cs Obsidian/Entities/AI/PathFinder.cs` | 0 | Restored only this candidate's changes. |
| `dotnet build Obsidian.MobAiBench -c Release` | 0 | `144 Warning(s)`; `0 Error(s)` |
| `git apply .artifacts/collision.patch` | 0 | Restored the collision candidate. |
| `dotnet --version` | 0 | `11.0.100` |

`Copy-Item` (exit 0) copied the built Release output into `.artifacts/mob-ai-before` and
`.artifacts/mob-ai-after`. The collision candidate was snapshotted first; the preceding source was
then rebuilt and snapshotted. Later candidates copy the accepted preceding binary into `before`,
build the single candidate, and copy its output into `after`. Snapshot directories are build
artifacts, not source checkouts. `Compare.ps1` always launches before then after, seven times:

```powershell
pwsh -NoProfile -File Obsidian.MobAiBench/Compare.ps1 `
  -Before .artifacts/mob-ai-before/Obsidian.MobAiBench.dll `
  -After .artifacts/mob-ai-after/Obsidian.MobAiBench.dll `
  -OutputPrefix Obsidian.MobAiBench/results/paired-01-collision
```

Exit 0. Both outputs contain seven samples, each `21.8405` searches/tick,
`87.51` reached percent, and fingerprint `c89537d451dd1c7f`.
Whole-tick means: `3.1501` before, `2.5410` after. Navigation means: `0.7702` before,
`0.7034` after. Allocation: `797108.9086` → `710842.5329` bytes/tick,
`217519.2800` → `216210.6100` navigation bytes/tick.

Focused validation uses the requested xUnit/VSTest filter (no test wiring changes):

```powershell
dotnet test Obsidian.Tests --filter "FullyQualifiedName~VanillaNavigationPaths|FullyQualifiedName~VanillaVolumeNavigationPaths|FullyQualifiedName~MobNavigation|FullyQualifiedName~NavigationRobustness|FullyQualifiedName~PathTypePluginBlocks|FullyQualifiedName~PathFind|FullyQualifiedName~MobAi" --artifacts-path C:/Users/LostT/.t3/worktrees/Obsidian/t3-f237e4c6-061d85503d8119da/.artifacts
```

Collision validation exited 0:
`Passed!  - Failed:     0, Passed:    61, Skipped:     0, Total:    61, Duration: 7 s - Obsidian.Tests.dll (net11.0)`.
`git diff --check` exited 0 before staging. `git add` of the three AI files and `Obsidian.MobAiBench`
exited 0; the collision commit exited 0:
`[perf/mob-ai-search-allocations df3e35de5] perf(ai): index collision shapes without enumerator allocation`.

For `LastChunk`, `dotnet build Obsidian.MobAiBench -c Release` exited 0 (`163 Warning(s)`, `0 Error(s)`).
`Compare.ps1` with output prefix `Obsidian.MobAiBench/results/paired-02-last-chunk` exited 0;
all fourteen samples retained the fingerprint and search count. Allocation was
`710842.5300` → `573817.4100` bytes/tick, `216210.6100` → `130552.2300` navigation bytes/tick.
Timing was `1.9668` → `1.9626` ms/tick, `0.5961` → `0.6322` navigation ms/tick.

The same focused test command after `LastChunk` exited 0:
`Passed!  - Failed:     0, Passed:    61, Skipped:     0, Total:    61, Duration: 6 s - Obsidian.Tests.dll (net11.0)`.
`git diff --check`, `git add Obsidian/Entities/AI/MobTerrain.cs Obsidian.MobAiBench/results`, and
`git commit` exited 0; commit output:
`[perf/mob-ai-search-allocations a02760330] perf(ai): keep chunk lookup snapshots on each thread`.

For `RegionLookup`, `dotnet build Obsidian.MobAiBench -c Release` exited 0
(`163 Warning(s)`, `0 Error(s)`). `Compare.ps1` with prefix
`Obsidian.MobAiBench/results/paired-03-region` exited 0; all fourteen samples retained the fingerprint
and search count. Allocation was `573817.4100` → `517561.2700` bytes/tick and
`130552.2300` → `102935.8900` navigation bytes/tick. Timing was `2.8213` → `2.3315` ms/tick,
`0.7991` → `0.6752` navigation ms/tick. Outliers remain in the retained data; no timing win is claimed.

The same focused test command after `RegionLookup` exited 0:
`Passed!  - Failed:     0, Passed:    61, Skipped:     0, Total:    61, Duration: 7 s - Obsidian.Tests.dll (net11.0)`.
`git diff --check`, `git add Obsidian/WorldData/AbstractLevel.cs Obsidian.MobAiBench/results`, and
`git commit` exited 0; commit output:
`[perf/mob-ai-search-allocations d3631b02d] perf(ai): store region lookup cache entries as values`.

For `FluidContact`, `dotnet build Obsidian.MobAiBench -c Release` exited 0
(`164 Warning(s)`, `0 Error(s)`). `Compare.ps1` with prefix
`Obsidian.MobAiBench/results/paired-04-fluid` exited 0; all fourteen samples retained the fingerprint
and search count. Allocation was `517561.2700` → `467385.2700` bytes/tick; navigation allocation
remained `102935.8900` bytes/tick. Braces were added to the two changed multi-line cache guards to
follow the repository's style; this does not change their Release behavior.

Fluid timing was `1.9855` → `1.9457` ms/tick and `0.6224` → `0.6233` navigation ms/tick.
The same focused test command exited 0:
`Passed!  - Failed:     0, Passed:    61, Skipped:     0, Total:    61, Duration: 6 s - Obsidian.Tests.dll (net11.0)`.
`git diff --check`, staging the two changed cache files plus benchmark results, and committing all exited 0:
`[perf/mob-ai-search-allocations 5c8e50c80] perf(ai): cache fluid contact in thread-local value snapshots`.

For pooled nodes, `dotnet build Obsidian.MobAiBench -c Release` exited 0
(`162 Warning(s)`, `0 Error(s)`).

`Compare.ps1` with prefix `Obsidian.MobAiBench/results/paired-05-nodes` exited 0; all fourteen samples
retained the fingerprint and search count. Allocation was `467385.2700` → `385572.1100` bytes/tick,
`102935.8900` → `21122.7300` navigation bytes/tick. Timing was `1.9341` → `1.9070` ms/tick,
`0.6181` → `0.6132` navigation ms/tick.

Final required commands, run sequentially after the node candidate:

| Command | Exit | Copied key output |
| --- | ---: | --- |
| `dotnet build Obsidian.slnx -c Release` | 0 | `423 Warning(s)`; `0 Error(s)`; `Time Elapsed 00:00:08.53` |
| Focused navigation command above, with the worktree `.artifacts` path | 0 | `Passed!  - Failed:     0, Passed:    61, Skipped:     0, Total:    61, Duration: 6 s - Obsidian.Tests.dll (net11.0)` |
| `dotnet test Obsidian.Tests --filter "FullyQualifiedName~MobWanderingReplay"` (default paths) | 0 | `Passed!  - Failed:     0, Passed:     9, Skipped:     0, Total:     9, Duration: 4 s - Obsidian.Tests.dll (net11.0)` |

The required filters include both captured vanilla navigation fixture replays and the navigation concurrency and
robustness tests. No captures or tests were modified.
