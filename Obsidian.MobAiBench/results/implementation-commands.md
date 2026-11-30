# Allocation implementation command record

This is the historical pre-review implementation record. The thread-local `LastChunk` and `FluidContact`
candidates recorded here were subsequently reverted. See [review-fix-commands.md](review-fix-commands.md) and
the current performance document for the reviewed final measurements and decisions.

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

`git diff --check`, staging the four evaluator files plus results, and committing exited 0:
`[perf/mob-ai-search-allocations e75fcc0ae] perf(ai): reuse path nodes within each evaluator`.
The production source measured by the final benchmark is `e75fcc0aebf98cf4156260997c23b405ce026f04`.

The final default command `dotnet run --project Obsidian.MobAiBench -c Release -- --cpu 30` exited 0:

```text
ms/tick,1.9973,0.0456,1.9472,2.0930
search_ms/tick,0.6555,0.0098,0.6406,0.6727
bytes/tick,385572.2006,0.3140,385572.0760,385572.9120
search_bytes/tick,21122.7320,0.0000,21122.7320,21122.7320
```

A PowerShell assertion of all seven final rows exited 0: seven fingerprints `c89537d451dd1c7f` and
seven `21.8405` searches/tick. Overall allocation falls 51.63%; navigation allocation falls 90.29%.
The contiguous navigation timing is 9.7% above the early baseline, which triggered an additional alternating
original-baseline/combined-final check rather than dismissing the discrepancy as noise.

For that additional check, `git diff 691f229f6 --output=.artifacts/all-allocation-changes.patch -- <the eight
owned production files>` and `git restore --source=691f229f6 -- <the same files>` exited 0. The original source
was rebuilt into `before`; `git apply .artifacts/all-allocation-changes.patch` restored the exact final source
before any further work. `after` is the preserved accepted node-candidate Release output. No branch or checkout
was created for this check.

The original-baseline build exited 0 (`144 Warning(s)`, `0 Error(s)`). `Compare.ps1` with prefix
`Obsidian.MobAiBench/results/paired-06-combined` exited 0; all fourteen samples retained the recorded
fingerprint and search count. Original → combined means (sample SD):

```text
ms/tick: 1.9763 (0.0707) -> 2.0157 (0.2273)
search_ms/tick: 0.5837 (0.0126) -> 0.6285 (0.0331)
bytes/tick: 797108.7900 (0) -> 385572.1100 (0)
search_bytes/tick: 217519.2800 (0) -> 21122.7300 (0)
```

Whole-tick timing is +2.0%, navigation is +7.7%: below the 16%/8% screens, with navigation close to the
limit. No timing win is claimed. `git diff HEAD --name-only -- Obsidian` then exited 0 with no output,
confirming the production source was restored exactly.


The restored final source was rebuilt with `dotnet build Obsidian.slnx -c Release`, exit 0:
`567 Warning(s)`; `0 Error(s)`; `Time Elapsed 00:00:13.43`. Build output now contains the final code again.
The untracked `.artifacts` directory contains local build/test logs and binary snapshots, not source changes.


## Files changed relative to origin/26.3.x

| Path | Change |
| --- | --- |
| `Obsidian.MobAiBench/BenchAccess.cs` | Merged unchanged reflection instrumentation. |
| `Obsidian.MobAiBench/BenchEvents.cs` | Merged unchanged measurement-window events. |
| `Obsidian.MobAiBench/Compare.ps1` | Alternate before/after binaries and validate seven samples per revision. |
| `Obsidian.MobAiBench/Obsidian.MobAiBench.csproj` | Merged unchanged Release benchmark project. |
| `Obsidian.MobAiBench/ProfileReport.ps1` | Merged unchanged historical trace report tool. |
| `Obsidian.MobAiBench/Program.cs` | Merged unchanged workload measurement and summary entry point. |
| `Obsidian.MobAiBench/Scenario.cs` | Merged unchanged fixed terrain, mob workload, schedule and fingerprint. |
| `Obsidian.MobAiBench/TickContext.cs` | Merged unchanged synchronous measurement continuation pump. |
| `Obsidian.MobAiBench/results/baseline-691f229f6-cpu30.txt` | New merged-base seven-run baseline. |
| `Obsidian.MobAiBench/results/baseline-96deb5138-cpu30.txt` | Merged historical baseline/profile evidence, unchanged. |
| `Obsidian.MobAiBench/results/baseline-96deb5138-unpinned.txt` | Merged historical baseline/profile evidence, unchanged. |
| `Obsidian.MobAiBench/results/build-96deb5138.txt` | Merged historical baseline/profile evidence, unchanged. |
| `Obsidian.MobAiBench/results/candidate-01-collision-cpu30.txt` | Retained initial contiguous collision diagnostic. |
| `Obsidian.MobAiBench/results/final-cpu30.txt` | Final default seven-run output with the recorded replay fingerprint. |
| `Obsidian.MobAiBench/results/implementation-commands.md` | Record commands, exits, copied summaries and complete file inventory. |
| `Obsidian.MobAiBench/results/paired-01-collision-after.txt` | Seven after samples and statistics for the named comparison. |
| `Obsidian.MobAiBench/results/paired-01-collision-before.txt` | Seven before samples and statistics for the named comparison. |
| `Obsidian.MobAiBench/results/paired-02-last-chunk-after.txt` | Seven after samples and statistics for the named comparison. |
| `Obsidian.MobAiBench/results/paired-02-last-chunk-before.txt` | Seven before samples and statistics for the named comparison. |
| `Obsidian.MobAiBench/results/paired-03-region-after.txt` | Seven after samples and statistics for the named comparison. |
| `Obsidian.MobAiBench/results/paired-03-region-before.txt` | Seven before samples and statistics for the named comparison. |
| `Obsidian.MobAiBench/results/paired-04-fluid-after.txt` | Seven after samples and statistics for the named comparison. |
| `Obsidian.MobAiBench/results/paired-04-fluid-before.txt` | Seven before samples and statistics for the named comparison. |
| `Obsidian.MobAiBench/results/paired-05-nodes-after.txt` | Seven after samples and statistics for the named comparison. |
| `Obsidian.MobAiBench/results/paired-05-nodes-before.txt` | Seven before samples and statistics for the named comparison. |
| `Obsidian.MobAiBench/results/paired-06-combined-after.txt` | Seven after samples and statistics for the named comparison. |
| `Obsidian.MobAiBench/results/paired-06-combined-before.txt` | Seven before samples and statistics for the named comparison. |
| `Obsidian.MobAiBench/results/profile-96deb5138-unpinned.txt` | Merged historical baseline/profile evidence, unchanged. |
| `Obsidian.MobAiBench/results/profile-runs-96deb5138-unpinned.txt` | Merged historical baseline/profile evidence, unchanged. |
| `Obsidian.slnx` | Merged benchmark project entry. |
| `Obsidian/Entities/AI/FlyNodeEvaluator.cs` | Reuse nodes from an evaluator-owned pool. |
| `Obsidian/Entities/AI/GroundNodeEvaluator.cs` | Reset/reuse path nodes and index floor collision shapes. |
| `Obsidian/Entities/AI/MobTerrain.cs` | Index collision shapes and store owner-keyed chunk snapshots per thread. |
| `Obsidian/Entities/AI/NodeEvaluator.cs` | Bounded node pool shared by evaluator implementations through ownership, not shared instances. |
| `Obsidian/Entities/AI/PathFinder.cs` | Index collision shapes in the legacy surface evaluator. |
| `Obsidian/Entities/AI/SwimNodeEvaluator.cs` | Reuse nodes from an evaluator-owned pool. |
| `Obsidian/Entities/Mob.AI.cs` | Keep owner-keyed water/lava value snapshots per thread. |
| `Obsidian/WorldData/AbstractLevel.cs` | Use a readonly value record in the existing thread-local region cache. |
| `docs/mob-ai-performance.md` | Record current baseline, candidate and cumulative results, concurrency argument and validation. |
