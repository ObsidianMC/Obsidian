# PR 789 review fix command record

Recorded 2026-11-30 in the existing `perf/mob-ai-search-allocations` worktree. No dependencies, captures,
workload parameters or test sources changed. Only the PR title/body are updated on GitHub; no comments are posted.

## Reverts

| Command | Exit | Copied key output / resolution |
| --- | ---: | --- |
| `git revert --no-edit 5c8e50c80` | 1 | `CONFLICT (content): Merge conflict in Obsidian.MobAiBench/results/implementation-commands.md` |
| `git restore --source=HEAD -- Obsidian.MobAiBench/results/implementation-commands.md Obsidian.MobAiBench/results/paired-04-fluid-before.txt Obsidian.MobAiBench/results/paired-04-fluid-after.txt` | 0 | Preserve historical logs and measurements while reverting the production code. |
| `git add Obsidian.MobAiBench/results/implementation-commands.md Obsidian.MobAiBench/results/paired-04-fluid-before.txt Obsidian.MobAiBench/results/paired-04-fluid-after.txt` | 0 | Resolve the log conflict and retain historical evidence. |
| `git -c core.editor=true revert --continue` | 0 | `[perf/mob-ai-search-allocations da34ea7c2] Revert "perf(ai): cache fluid contact in thread-local value snapshots"` |
| `git revert --no-edit a02760330` | 1 | `CONFLICT (content): Merge conflict in Obsidian.MobAiBench/results/implementation-commands.md` |
| `git restore --source=HEAD -- Obsidian.MobAiBench/results/implementation-commands.md Obsidian.MobAiBench/results/paired-02-last-chunk-before.txt Obsidian.MobAiBench/results/paired-02-last-chunk-after.txt` | 0 | Preserve historical logs and measurements. |
| `git add Obsidian.MobAiBench/results/implementation-commands.md Obsidian.MobAiBench/results/paired-02-last-chunk-before.txt Obsidian.MobAiBench/results/paired-02-last-chunk-after.txt` | 0 | Resolve the log conflict and retain historical evidence. |
| `git -c core.editor=true revert --continue` | 0 | `[perf/mob-ai-search-allocations d80298755] Revert "perf(ai): keep chunk lookup snapshots on each thread"` |
| `git diff 9de0ae3d4 -- Obsidian/Entities/Mob.AI.cs` | 0 | No output: the per-mob cache is restored exactly. |
| `git diff --check` | 0 | No whitespace errors. |

These are additive revert commits; no history was rewritten. The two initial exit-1 results were log merge
conflicts, not build/test failures. The production reversions applied without conflicts. Historical allocation
records remain available, explicitly marked superseded in the current performance document.

## Final default benchmark

```powershell
dotnet run --project Obsidian.MobAiBench -c Release -- --cpu 30
```

Exit 0. Output: `review-final-cpu30.txt`. Production source: `d80298755`.

```text
ms/tick,2.2691,0.1675,2.0886,2.5721
search_ms/tick,0.6565,0.0244,0.6272,0.6981
bytes/tick,572773.2011,0.0136,572773.1960,572773.2320
search_bytes/tick,106781.1120,0.0000,106781.1120,106781.1120
```

A PowerShell assertion of all seven rows exited 0: each fingerprint is `c89537d451dd1c7f`, each search rate is
`21.8405` searches/tick (43,681 searches / 2,000 measured ticks). Every row reports 87.51% reach rate.
The allocation reductions against the recorded baseline are 28.14% overall and 50.91% in navigation requests.

## Counterbalanced paired comparison

`New-Item` and `Copy-Item` exited 0 when creating `.artifacts/review-before` and `.artifacts/review-after`
and preserving the reviewed final Release output. The eight production paths used for baseline restoration are:

```text
Obsidian/Entities/AI/GroundNodeEvaluator.cs
Obsidian/Entities/AI/FlyNodeEvaluator.cs
Obsidian/Entities/AI/SwimNodeEvaluator.cs
Obsidian/Entities/AI/NodeEvaluator.cs
Obsidian/Entities/AI/PathFinder.cs
Obsidian/Entities/AI/MobTerrain.cs
Obsidian/WorldData/AbstractLevel.cs
Obsidian/Entities/Mob.AI.cs
```

`git restore --source=9de0ae3d4 -- <those eight paths>` exited 0.
`git diff --name-only 9de0ae3d4 -- Obsidian` exited 0 with no output, confirming the entire production project
matches that baseline. `dotnet build Obsidian.MobAiBench -c Release` exited 0:
`144 Warning(s)`; `0 Error(s)`; `Time Elapsed 00:00:07.24`.
`Copy-Item` exited 0 when copying that build into `review-before`.
`git restore --source=HEAD -- <the same eight paths>` exited 0, restoring the reviewed final production source.
`git diff HEAD --name-only -- Obsidian` exited 0 with no output after restoration.

```powershell
pwsh -NoProfile -File Obsidian.MobAiBench/Compare.ps1 `
  -Before .artifacts/review-before/Obsidian.MobAiBench.dll `
  -After .artifacts/review-after/Obsidian.MobAiBench.dll `
  -OutputPrefix Obsidian.MobAiBench/results/paired-07-review-final `
  -Cpu 30 -Order Alternating
```

Exit 0. All fourteen rows match the fingerprint and search count. Odd pairs execute baseline/final; even pairs
execute final/baseline. The exact order is retained in `paired-07-review-final-order.txt`.
Parsing `Compare.ps1` with PowerShell's language parser exited 0: `Compare.ps1 parse errors: 0`.

| Metric | Baseline mean ± sample SD | Reviewed final mean ± sample SD |
| --- | ---: | ---: |
| Whole tick ms | 1.9695 ± 0.0978 | 1.8915 ± 0.0873 |
| Navigation ms/tick | 0.5861 ± 0.0227 | 0.5674 ± 0.0184 |
| Bytes/tick | 797108.79 ± 0 | 572773.23 ± 0 |
| Navigation bytes/tick | 217519.28 ± 0 | 106781.11 ± 0 |

No timing win is claimed from the 4.0%/3.2% differences on this shared host.

The execution-order assertion exited 0:
`Execution order verified: 7 alternating pairs, 14 matching samples`.

## Required validation

```powershell
dotnet build Obsidian.slnx -c Release
dotnet test Obsidian.Tests --filter "FullyQualifiedName~VanillaNavigationPaths|FullyQualifiedName~VanillaVolumeNavigationPaths|FullyQualifiedName~MobNavigation|FullyQualifiedName~NavigationRobustness|FullyQualifiedName~PathTypePluginBlocks|FullyQualifiedName~PathFind|FullyQualifiedName~MobAi" --artifacts-path C:/Users/LostT/.t3/worktrees/Obsidian/t3-f237e4c6-061d85503d8119da/.artifacts
dotnet test Obsidian.Tests --filter "FullyQualifiedName~MobWanderingReplay"
```

All ran sequentially and exited 0. Copied key output:

```text
567 Warning(s)
0 Error(s)
Time Elapsed 00:00:38.22
Passed!  - Failed:     0, Passed:    61, Skipped:     0, Total:    61, Duration: 7 s - Obsidian.Tests.dll (net11.0)
Passed!  - Failed:     0, Passed:     9, Skipped:     0, Total:     9, Duration: 4 s - Obsidian.Tests.dll (net11.0)
```

The following source checks exited 0 with no output:

- `git diff df3e35de5 -- Obsidian/Entities/AI/MobTerrain.cs`: only the retained shape indexing remains.
- `git diff 9de0ae3d4 -- Obsidian/Entities/Mob.AI.cs`: original fluid-contact cache restored.
- `git diff e75fcc0ae -- Obsidian/Entities/AI/GroundNodeEvaluator.cs Obsidian/Entities/AI/FlyNodeEvaluator.cs Obsidian/Entities/AI/SwimNodeEvaluator.cs Obsidian/Entities/AI/NodeEvaluator.cs Obsidian/Entities/AI/PathFinder.cs Obsidian/WorldData/AbstractLevel.cs`: all other retained production changes are intact.

`git diff --check` exited 0. Read-only inspection used `Get-Content`, `rg`, `git status`, `git show` and
`git rev-parse`; the relevant commands all exited 0. No build or test remains running.

## Files changed in this fix round

| Path | Change |
| --- | --- |
| `Obsidian/Entities/Mob.AI.cs` | Revert thread-local fluid contacts to the original per-mob immutable records. |
| `Obsidian/Entities/AI/MobTerrain.cs` | Revert thread-local chunk lookup to the original per-terrain immutable record. |
| `Obsidian.MobAiBench/Compare.ps1` | Parameterize CPU and pair order; default to alternating pair order. |
| `Obsidian.MobAiBench/results/review-final-cpu30.txt` | Reviewed final default seven-run output. |
| `Obsidian.MobAiBench/results/paired-07-review-final-before.txt` | Seven fresh baseline samples and statistics. |
| `Obsidian.MobAiBench/results/paired-07-review-final-after.txt` | Seven reviewed final samples and statistics. |
| `Obsidian.MobAiBench/results/paired-07-review-final-order.txt` | Actual chronological execution order for all fourteen samples. |
| `Obsidian.MobAiBench/results/implementation-commands.md` | Mark the earlier record as historical and link this correction. |
| `Obsidian.MobAiBench/results/review-fix-commands.md` | Record this fix round's commands, results and file inventory. |
| `docs/mob-ai-performance.md` | Mark dropped candidates, record final results and explain later snapshot/epoch design problems. |
