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
