# Phase 4b command record

Base: `309f5201db5047327fadf1c7f46cee11d75085cf` (`origin/26.3.x`, #788 after #789).
Branch: `perf/mob-ai-candidates-4b`.

## Setup — exit 0 for each

```powershell
git submodule update --init
git fetch origin
git switch -c perf/mob-ai-candidates-4b origin/26.3.x
```

```text
branch 'perf/mob-ai-candidates-4b' set up to track 'origin/26.3.x'.
Switched to a new branch 'perf/mob-ai-candidates-4b'
```

## Benchmark builds — exit 0 for each

`dotnet build Obsidian.MobAiBench -c Release` ran for the base, packed key, state-id and follow-range
revisions. Each Release output directory was copied, including its dependencies and runtime files,
into `.artifacts/4b-base`, `.artifacts/4b-key`, `.artifacts/4b-state`, and `.artifacts/4b-range` respectively.
The copy commands, run after the corresponding build, were:

```powershell
New-Item -ItemType Directory -Force .artifacts/4b-base | Out-Null
Copy-Item Obsidian.MobAiBench/bin/Release/net11.0/* .artifacts/4b-base -Recurse -Force
New-Item -ItemType Directory -Force .artifacts/4b-key | Out-Null
Copy-Item Obsidian.MobAiBench/bin/Release/net11.0/* .artifacts/4b-key -Recurse -Force
New-Item -ItemType Directory -Force .artifacts/4b-state | Out-Null
Copy-Item Obsidian.MobAiBench/bin/Release/net11.0/* .artifacts/4b-state -Recurse -Force
New-Item -ItemType Directory -Force .artifacts/4b-range | Out-Null
Copy-Item Obsidian.MobAiBench/bin/Release/net11.0/* .artifacts/4b-range -Recurse -Force
```

Copied build summaries, in the same order:

```text
    160 Warning(s)
    0 Error(s)

Time Elapsed 00:02:03.54
    142 Warning(s)
    0 Error(s)

Time Elapsed 00:00:07.21
    160 Warning(s)
    0 Error(s)

Time Elapsed 00:00:27.37
    160 Warning(s)
    0 Error(s)

Time Elapsed 00:00:27.50
```

## Baseline — exit 0

```powershell
dotnet .artifacts/4b-base/Obsidian.MobAiBench.dll --cpu 30 --runs 7
```

Output: `4b-baseline-309f5201d-cpu30.txt`. An initial execution overlapped candidate compilation at its
end; the command was repeated in full after compilation finished. The recorded baseline is that fresh
seven-run execution. Builds and tests did not run alongside any of the paired comparisons or final run.

## Seven alternating pairs per candidate — exit 0 for each

```powershell
pwsh -NoProfile -File Obsidian.MobAiBench/Compare.ps1 -Before .artifacts/4b-base/Obsidian.MobAiBench.dll -After .artifacts/4b-key/Obsidian.MobAiBench.dll -OutputPrefix Obsidian.MobAiBench/results/4b-01-integer-key -Cpu 30 -Order Alternating
pwsh -NoProfile -File Obsidian.MobAiBench/Compare.ps1 -Before .artifacts/4b-key/Obsidian.MobAiBench.dll -After .artifacts/4b-state/Obsidian.MobAiBench.dll -OutputPrefix Obsidian.MobAiBench/results/4b-02-state-id -Cpu 30 -Order Alternating
pwsh -NoProfile -File Obsidian.MobAiBench/Compare.ps1 -Before .artifacts/4b-key/Obsidian.MobAiBench.dll -After .artifacts/4b-range/Obsidian.MobAiBench.dll -OutputPrefix Obsidian.MobAiBench/results/4b-03-follow-range -Cpu 30 -Order Alternating
```

Each command's stdout is retained as its `-order.txt` file. Its `-before.txt` and `-after.txt` files
retain all seven samples and sample-SD summaries. No sample was removed. The script verifies every
fingerprint and the search count before accepting a sample.

## Candidate commits and reverts — exit 0 for each

```powershell
git commit -m 'perf(ai): measure packed ground cell cache keys'
git commit -m 'perf(ai): measure direct state ids during path classification'
git revert --no-edit HEAD
git commit --amend -m 'revert(ai): drop slower state-id classification' -m 'This reverts commit 30458b60527e00165de20fd7b5a400e3abc29e25.'
git commit -m 'perf(ai): measure per-search follow range reuse'
git revert --no-commit HEAD
git commit -m 'revert(ai): drop unproven follow range reuse' -m 'This reverts commit fa636b44d949c6144fbe5325291da7565c4ed162.'
```

The state-id revert's unpublished message was amended to follow Conventional Commits. Retained code:
`c5ae0938f`. State-id experiment/revert: `30458b605` / `95cd111c6`. Follow-range experiment/revert:
`fa636b44d` / `5767fb580`. No public API or dependencies changed.

## Required validation

```powershell
dotnet build Obsidian.slnx -c Release
```

Exit 0; copied summary:

```text
    583 Warning(s)
    0 Error(s)

Time Elapsed 00:00:35.00
```

```powershell
dotnet test Obsidian.Tests --filter "FullyQualifiedName~VanillaNavigationPaths|FullyQualifiedName~VanillaVolumeNavigationPaths|FullyQualifiedName~MobNavigation|FullyQualifiedName~NavigationRobustness|FullyQualifiedName~PathTypePluginBlocks|FullyQualifiedName~PathFind" --artifacts-path C:\Users\LostT\.t3\worktrees\Obsidian\t3-5753a45f-ddef78ec2624bc55\.artifacts
```

Exit 0; copied summary:

```text
Passed!  - Failed:     0, Passed:    56, Skipped:     0, Total:    56, Duration: 6 s - Obsidian.Tests.dll (net11.0)
```

```powershell
dotnet test Obsidian.Tests --filter "FullyQualifiedName~MobWanderingReplay"
```

Exit 0; copied summary:

```text
Passed!  - Failed:     0, Passed:    13, Skipped:     0, Total:    13, Duration: 7 s - Obsidian.Tests.dll (net11.0)
```

```powershell
dotnet Obsidian.MobAiBench/bin/Release/net11.0/Obsidian.MobAiBench.dll --cpu 30 --runs 7
```

Exit 0; full output: `4b-final-cpu30.txt`. Copied summary:

```text
metric,mean,sample_sd,min,max
ms/tick,2.0937,0.5197,1.7837,3.2075
mob_phase_ms/tick,1.8666,0.3757,1.6268,2.6442
mob_phase_pct,89.8098,3.2553,82.4364,91.2123
search_ms/tick,0.5921,0.0901,0.5360,0.7846
searches/s,10853.1772,2002.0645,6809.1359,12244.1798
searches/tick,21.8405,0.0000,21.8405,21.8405
bytes/tick,572429.2131,0.0136,572429.2080,572429.2440
search_bytes/tick,106437.1240,0.0000,106437.1240,106437.1240
gc0/run,68.0000,0.0000,68.0000,68.0000
gc1/run,2.0000,0.0000,2.0000,2.0000
gc2/run,0.0000,0.0000,0.0000,0.0000
```

All eight seven-sample evidence files (baseline, three before/after pairs, final) were checked for seven
rows each, identical fingerprint, searches/tick, and reach rate. Exit 0; copied output:

```text
Validated 56 samples: fingerprint c89537d451dd1c7f, 43681 searches, reached_pct 87.51
```

`git diff --check` and `git diff c5ae0938f HEAD -- Obsidian/Entities/AI/GroundNodeEvaluator.cs Obsidian/Entities/AI/PathTypeClassifier.cs Obsidian/Entities/AI/PathFinder.cs`
exited 0 with no output. At that point the production source contained only the packed-key candidate.

The orchestrator then reverted the packed key as well (see `docs/mob-ai-performance.md`), so
`git diff --stat 309f5201d HEAD -- Obsidian/ Obsidian.API/` lists no production source file.
