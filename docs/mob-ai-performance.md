# Mob AI performance

Phase 4b measures the remaining candidates from current `26.3.x` baseline `309f5201d`, after #788 and #789.
The phase 4a comparison below uses baseline `9de0ae3d4` (navigation code at `cdde23257` on `26.3.x`, merged with
the benchmark branch `990801874` at `691f229f67379b4f3c24cb5049bbd2035178bd06`). The older
`96deb5138c9a221858cf27d60ba88c4211f87472` baseline and profile are retained below as historical evidence.
Their allocation ranking guided the candidates; their numbers are not the acceptance baseline for the new code.

## Phase 4b remaining candidates

Recorded 2026-11-30 on the same Windows/.NET 11 workstation, CPU 30, workstation GC, without a profiler.
The workload, seeds, request schedule and 400/2,000 warm-up/measured ticks are unchanged. The fresh
[seven-run baseline](../Obsidian.MobAiBench/results/4b-baseline-309f5201d-cpu30.txt) on `309f5201d` is:

| Metric | Mean | Sample SD |
| --- | ---: | ---: |
| Whole tick, ms | 1.8122 | 0.0426 |
| Navigation requests, ms/tick | 0.5544 | 0.0092 |
| Allocated bytes/tick | 572773.2011 | 0.0136 |
| Navigation-request bytes/tick | 106781.1120 | 0 |

All seven runs still have fingerprint `c89537d451dd1c7f`, 43,681 searches and 87.51% reach rate.
Each candidate is built separately and compared with the preceding retained implementation using
`Compare.ps1 -Cpu 30 -Order Alternating`: seven fresh-process pairs, before/after on odd pairs and
after/before on even pairs. Builds and tests do not run alongside these measurements. All samples,
including outliers, are retained. Acceptance uses the existing 16% whole-tick / 8% navigation timing
screens or an improvement in every pair; deterministic allocation savings can be established separately.

### Phase 4b decisions

Each timing cell is **before mean ± sample SD → after mean ± sample SD**, in ms/tick.
Allocation cells are before → after, in bytes/tick.

| Candidate | Whole tick | Navigation | Total allocation | Navigation allocation | Decision |
| --- | ---: | ---: | ---: | ---: | --- |
| Packed ground cell-cache key | 1.8427 ± 0.0489 → 1.8143 ± 0.0467 | 0.5561 ± 0.0204 → 0.5405 ± 0.0118 | 572773.23 → 572429.24 | 106781.11 → 106437.12 | Revert |
| Direct state/default id in classification | 1.8031 ± 0.0214 → 1.8203 ± 0.0346 | 0.5317 ± 0.0066 → 0.5525 ± 0.0069 | 572429.39 → 572429.24 | 106437.12 → 106437.12 | Revert |
| Reuse follow range inside one search | 1.8034 ± 0.0547 → 2.2486 ± 1.1323 | 0.5352 ± 0.0096 → 0.5740 ± 0.0859 | 572429.24 → 572429.27 | 106437.12 → 106437.12 | Revert |

The ground evaluator's cell-type/cost cache uses a signed 26/12/26-bit key inside that coordinate range,
and an exact `Vector` fallback outside it. Its cache lifetime and evaluation order are unchanged; storage
remains owned by one evaluator serving one search at a time. The observed saving is **343.99 bytes/tick**,
or **0.0601% overall / 0.3221% inside navigation**, in every pair. Whole-tick timing improves in 4/7 pairs
and navigation in 5/7, so the 1.54% / 2.80% mean timing differences do not establish a timing win.
The saving is too small to justify a second, fallback cache for coordinates outside the packed range, so
the orchestrator reverted the candidate before merging. No phase 4b candidate is kept.

Raw packed-key evidence:
[before](../Obsidian.MobAiBench/results/4b-01-integer-key-before.txt),
[after](../Obsidian.MobAiBench/results/4b-01-integer-key-after.txt),
[execution order](../Obsidian.MobAiBench/results/4b-01-integer-key-order.txt).

Direct state-id candidate `30458b605` reads `IBlock.State.Id` or `DefaultId` for built-in terrain,
retaining `GetHashCode()` for custom terrain; no public API addition or generator change is necessary.
Navigation is slower in **7/7 pairs**, by **3.93%** on average; whole-tick mean is 0.96% higher.
Navigation allocation is unchanged. The tiny whole-process allocation difference is one baseline sample's
background allocation, not a saving in classification. A separate revert commit drops this candidate.
The plugin block's existing `State` getter also constructs a wrapper, another reason to retain its direct hash route.
Raw state-id evidence:
[before](../Obsidian.MobAiBench/results/4b-02-state-id-before.txt),
[after](../Obsidian.MobAiBench/results/4b-02-state-id-after.txt),
[execution order](../Obsidian.MobAiBench/results/4b-02-state-id-order.txt).

Follow-range candidate `fa636b44d` reuses the range already read by `PathFinder.Run` when computing a
built-in mob's visit budget; custom bodies still read their getter separately. It retains no value across
searches or ticks. Navigation improves in only **3/7 pairs**, and whole-tick time in **1/7**; navigation
allocation is unchanged. The first candidate sample is an outlier (4.8151 ms/tick, 0.7661 navigation
ms/tick), retained in the means above. These data show no repeatable gain, rather than establishing a
24.69% tick-time regression from that outlier. Revert `5767fb580` drops the candidate.

The ground evaluator already reads step height once in `Prepare`, and the surface finder caches its
maximum rise until `Reset`. Movement speed is outside this search path. Typed handles and caches shared
across searches or ticks remain deferred: they require changes to attribute storage and invalidation
outside this candidate's file ownership. Existing synchronized attribute reads remain in place.
Raw follow-range evidence:
[before](../Obsidian.MobAiBench/results/4b-03-follow-range-before.txt),
[after](../Obsidian.MobAiBench/results/4b-03-follow-range-after.txt),
[execution order](../Obsidian.MobAiBench/results/4b-03-follow-range-order.txt).

All 42 paired samples have fingerprint `c89537d451dd1c7f`, 43,681 searches and 87.51% reach rate.
No candidate remains in production source; `IBlock` is unchanged.

The final Release solution build has 0 errors. The requested focused navigation filter passes **56 tests**
with 0 failures using this worktree's `.artifacts` path; `MobWanderingReplay` passes **13 tests** with
0 failures using the default output path. The [command record](../Obsidian.MobAiBench/results/4b-commands.md)
contains the exact commands, exit codes and copied validation output.

The [final seven-run output](../Obsidian.MobAiBench/results/4b-final-cpu30.txt) was taken on production source
`5767fb580`, which still had the packed key; it keeps the same fingerprint, search count and reach rate in every run.
With the key reverted, production source equals the `309f5201d` baseline above.

| Metric | Final mean | Sample SD |
| --- | ---: | ---: |
| Whole tick, ms | 2.0937 | 0.5197 |
| Navigation requests, ms/tick | 0.5921 | 0.0901 |
| Allocated bytes/tick | 572429.2131 | 0.0136 |
| Navigation-request bytes/tick | 106437.1240 | 0 |
| Gen 0 / Gen 1 / Gen 2 collections/run | 68 / 2 / 0 | 0 / 0 / 0 |

All final samples are retained, including the slower third and fourth runs. Contiguous baseline/final
timing remains variable; the paired comparison supports the small allocation reduction, with no timing claim.

## Current navigation baseline

The existing reflection bindings still resolve after the navigation rewrite. No change to the harness workload,
seeds, mob counts, request schedule, warm-up, measurement boundaries or instrumentation was necessary.
On the same Windows/.NET 11 machine and CPU 30, the default seven-run command produced the following
[baseline output](../Obsidian.MobAiBench/results/baseline-691f229f6-cpu30.txt):

| Metric | Mean | Sample SD |
| --- | ---: | ---: |
| Whole tick, ms | 2.0139 | 0.0681 |
| Timed navigation requests, ms/tick | 0.5973 | 0.0162 |
| Allocated bytes/tick | 797108.7571 | 0.0136 |
| Navigation-request bytes/tick | 217519.2840 | 0 |
| Searches/tick | 21.8405 | 0 |

All seven runs performed 43,681 measured searches, reached 87.51% of requested destinations, and produced
fingerprint **`c89537d451dd1c7f`**. Every later candidate must reproduce this fingerprint and search count.

## Reviewed final seven-run benchmark

After independent review, only collision-shape indexing, the `RegionLookup` value record and evaluator-owned
node pools remain. Separate `git revert` commits restore the original per-terrain `LastChunk` and per-mob
`FluidContact` immutable caches. The reviewed production source is `d80298755`; its unchanged default
seven-run CPU-30 command produced [this output](../Obsidian.MobAiBench/results/review-final-cpu30.txt).

| Metric | Original baseline mean ± SD | Reviewed final mean ± SD |
| --- | ---: | ---: |
| Whole tick, ms | 2.0139 ± 0.0681 | 2.2691 ± 0.1675 |
| Navigation requests, ms/tick | 0.5973 ± 0.0162 | 0.6565 ± 0.0244 |
| Allocated bytes/tick | 797108.7571 ± 0.0136 | 572773.2011 ± 0.0136 |
| Navigation-request bytes/tick | 217519.2840 ± 0 | 106781.1120 ± 0 |
| Searches/tick | 21.8405 ± 0 | 21.8405 ± 0 |
| Gen 0 collections/run | 95 ± 0 | 68 ± 0 |
| Gen 1 collections/run | 91 ± 0 | 2 ± 0 |
| Gen 2 collections/run | 0 ± 0 | 0 ± 0 |

The retained changes reduce allocation **28.14% overall** and **50.91% inside navigation requests**.
All seven reviewed final runs retain fingerprint `c89537d451dd1c7f`, 43,681 searches and 87.51% reach rate.
The contiguous baseline and this later run were recorded at different times on a shared host; timing assessment
uses the fresh counterbalanced paired comparison below. No timing improvement is claimed from this table.

### Counterbalanced final comparison

The baseline production files were restored from `9de0ae3d4`, built in Release, and copied to a baseline binary
directory. The reviewed final binary was copied before that rebuild; the final source was then restored.
This keeps the benchmark workload identical on both sides. The comparison command was:

```powershell
pwsh -NoProfile -File Obsidian.MobAiBench/Compare.ps1 `
  -Before .artifacts/review-before/Obsidian.MobAiBench.dll `
  -After .artifacts/review-after/Obsidian.MobAiBench.dll `
  -OutputPrefix Obsidian.MobAiBench/results/paired-07-review-final `
  -Cpu 30 -Order Alternating
```

`-Cpu` is now a parameter. `-Order` accepts `BeforeFirst`, `AfterFirst` and `Alternating`, the new default.
For this run, odd pairs run baseline then final; even pairs run final then baseline. Each process still uses
400 warm-up ticks and 2,000 measured ticks. Seven pairs supply seven samples per revision. Raw evidence:
[baseline](../Obsidian.MobAiBench/results/paired-07-review-final-before.txt),
[reviewed final](../Obsidian.MobAiBench/results/paired-07-review-final-after.txt),
[actual execution order](../Obsidian.MobAiBench/results/paired-07-review-final-order.txt).

| Paired metric | Baseline `9de0ae3d4`, mean ± SD | Reviewed final, mean ± SD |
| --- | ---: | ---: |
| Whole tick, ms | 1.9695 ± 0.0978 | 1.8915 ± 0.0873 |
| Navigation requests, ms/tick | 0.5861 ± 0.0227 | 0.5674 ± 0.0184 |
| Allocated bytes/tick | 797108.79 ± 0 | 572773.23 ± 0 |
| Navigation-request bytes/tick | 217519.28 ± 0 | 106781.11 ± 0 |

All fourteen samples retain fingerprint `c89537d451dd1c7f`, 43,681 searches and 87.51% reach rate.
Whole-tick mean is 4.0% lower and navigation mean is 3.2% lower in these adjacent measurements. These smaller
timing differences do not establish a timing win on this shared host; the retained result is the allocation
reduction with the original per-owner cache behavior restored.

The reviewed Release solution build passed with 0 errors. The brief's focused navigation filter passed
61 tests with 0 failures using the worktree `.artifacts` path; `MobWanderingReplay` passed all 9 tests with
default paths. The [review fix command record](../Obsidian.MobAiBench/results/review-fix-commands.md) contains
the revert conflict resolutions, exact commands, exit codes and copied output.

## Candidate measurements before review

Each historical row below compares one candidate with the preceding source accepted at that time, including
the two candidates since dropped. Release output was copied into two local build-artifact directories.
The original version of [Compare.ps1](../Obsidian.MobAiBench/Compare.ps1) ran seven pairs, always before then after,
on CPU 30. Each process ran one complete unchanged scenario
(400 warm-up ticks, 2,000 measured ticks); there are seven samples per revision. Each sample is checked against
the recorded fingerprint and 21.8405 searches/tick. This separates adjacent measurements from the host drift
seen in the initial contiguous seven-run collision diagnostic, which is also retained.

Each cell is **before → after**, with sample SD shown after ±. Navigation allocation is deterministic in every
comparison; whole-process allocation has less than one byte/tick of background variation. Timings of these
fresh-process pairs should be compared within their row, separately from the default seven-scenario process.

| Candidate | Bytes/tick | Navigation bytes/tick | Whole tick ms, mean ± SD | Navigation ms/tick, mean ± SD | Decision |
| --- | ---: | ---: | ---: | ---: | --- |
| Collision-shape indexing | 797108.91 ± 0.31 → 710842.53 ± 0.01 | 217519.28 ± 0 → 216210.61 ± 0 | 3.1501 ± 0.8712 → 2.5410 ± 0.3652 | 0.7702 ± 0.1458 → 0.7034 ± 0.0561 | Keep |
| Thread-local `LastChunk` value | 710842.53 ± 0 → 573817.41 ± 0 | 216210.61 ± 0 → 130552.23 ± 0 | 1.9668 ± 0.1464 → 1.9626 ± 0.0466 | 0.5961 ± 0.0331 → 0.6322 ± 0.0144 | Dropped after review |
| `RegionLookup` value | 573817.41 ± 0 → 517561.27 ± 0 | 130552.23 ± 0 → 102935.89 ± 0 | 2.8213 ± 0.8457 → 2.3315 ± 0.1690 | 0.7991 ± 0.1972 → 0.6752 ± 0.0228 | Keep |
| Thread-local `FluidContact` values | 517561.27 ± 0 → 467385.27 ± 0 | 102935.89 ± 0 → 102935.89 ± 0 | 1.9855 ± 0.0749 → 1.9457 ± 0.0528 | 0.6224 ± 0.0118 → 0.6233 ± 0.0091 | Dropped after review |
| Evaluator-owned node pool | 467385.27 ± 0 → 385572.11 ± 0 | 102935.89 ± 0 → 21122.73 ± 0 | 1.9341 ± 0.0617 → 1.9070 ± 0.0481 | 0.6181 ± 0.0151 → 0.6132 ± 0.0146 | Keep |

All five candidates reduced allocation and preserved the benchmark's paired fingerprints and search counts.
Independent review found that the two thread-local caches changed behavior outside this fixed-terrain workload:

- `FluidContact`: another mob on the same thread evicts the single slot, and an async continuation on another
  thread loses it too. A mob can then recompute water/lava contact after a plugin changed the fluid mid-tick,
  while the original per-mob cache would return its cached value. `CanUpdatePath` reads these flags.
- `LastChunk`: the same eviction can make a terrain observe a newly loaded chunk instead of its cached miss,
  or a replacement chunk instead of its cached instance, within the same tick.

Both are dropped through separate revert commits. Race-free storage alone did not preserve cache lifetime.
The old timing screen also missed evidence: `LastChunk` navigation rose 6.1%, with a slowdown in 6/7 pairs;
the old combined result rose 7.7%, with a slowdown in 7/7 pairs. Consistent directional slowdown counts as
evidence even below the old 8% percentage screen. Historical outliers and all raw samples remain available.

Raw before/after evidence:

- Collision: [before](../Obsidian.MobAiBench/results/paired-01-collision-before.txt),
  [after](../Obsidian.MobAiBench/results/paired-01-collision-after.txt),
  [contiguous diagnostic](../Obsidian.MobAiBench/results/candidate-01-collision-cpu30.txt).
- `LastChunk`: [before](../Obsidian.MobAiBench/results/paired-02-last-chunk-before.txt),
  [after](../Obsidian.MobAiBench/results/paired-02-last-chunk-after.txt).
- `RegionLookup`: [before](../Obsidian.MobAiBench/results/paired-03-region-before.txt),
  [after](../Obsidian.MobAiBench/results/paired-03-region-after.txt).
- `FluidContact`: [before](../Obsidian.MobAiBench/results/paired-04-fluid-before.txt),
  [after](../Obsidian.MobAiBench/results/paired-04-fluid-after.txt).
- Nodes: [before](../Obsidian.MobAiBench/results/paired-05-nodes-before.txt),
  [after](../Obsidian.MobAiBench/results/paired-05-nodes-after.txt).

### Superseded pre-review seven-run check and cumulative timing screen

The pre-review production source was `e75fcc0aebf98cf4156260997c23b405ce026f04`. This superseded result
includes the two dropped caches; it is retained as review evidence. The unchanged default seven-run command
produced [this historical output](../Obsidian.MobAiBench/results/final-cpu30.txt):

| Metric | Merged baseline mean ± SD | Final mean ± SD |
| --- | ---: | ---: |
| Whole tick, ms | 2.0139 ± 0.0681 | 1.9973 ± 0.0456 |
| Navigation requests, ms/tick | 0.5973 ± 0.0162 | 0.6555 ± 0.0098 |
| Allocated bytes/tick | 797108.7571 ± 0.0136 | 385572.2006 ± 0.3140 |
| Navigation-request bytes/tick | 217519.2840 ± 0 | 21122.7320 ± 0 |
| Searches/tick | 21.8405 ± 0 | 21.8405 ± 0 |
| Gen 0 collections/run | 95 ± 0 | 46 ± 0 |
| Gen 1 collections/run | 91 ± 0 | 3 ± 0 |
| Gen 2 collections/run | 0 ± 0 | 0 ± 0 |

Pre-review allocation fell **51.63% overall** and **90.29% inside navigation requests**. All seven pre-review runs had the
recorded `c89537d451dd1c7f` fingerprint, 43,681 searches and 87.51% reach rate. No workload or capture changed.

The final contiguous navigation timing was 9.7% above the early contiguous baseline, exceeding the 8% screen.
That triggered an additional seven alternating pairs between the original merged baseline and the combined
final binary, rather than attributing the discrepancy to noise without a check. All samples and the outlier
in the final binary's fifth run are retained:
[original baseline](../Obsidian.MobAiBench/results/paired-06-combined-before.txt),
[combined final](../Obsidian.MobAiBench/results/paired-06-combined-after.txt).

| Cumulative paired metric | Original baseline mean ± SD | Combined final mean ± SD | Change |
| --- | ---: | ---: | ---: |
| Whole tick, ms | 1.9763 ± 0.0707 | 2.0157 ± 0.2273 | +2.0% |
| Navigation requests, ms/tick | 0.5837 ± 0.0126 | 0.6285 ± 0.0331 | +7.7% |
| Allocated bytes/tick | 797108.79 ± 0 | 385572.11 ± 0 | -51.63% |
| Navigation-request bytes/tick | 217519.28 ± 0 | 21122.73 ± 0 | -90.29% |

The pre-review acceptance relied on the 16%/8% screens. Independent review rejected that conclusion because
navigation slowed in all seven combined pairs, and the two caches changed behavior. This table does not
describe the reviewed final branch.

The pre-review Release solution build passed with 0 errors. The exact requested navigation filter passed 61 tests with
0 failures using the worktree `.artifacts` path; `MobWanderingReplay` passed all 9 tests with default paths.
The filters include captured vanilla ground/volume paths and concurrency/robustness coverage. A full
[command record](../Obsidian.MobAiBench/results/implementation-commands.md) preserves exit codes and key output.

### Concurrency and retention

Shape indexing keeps a local reference to the same immutable list, reads it in the same order, and adds no
shared state. `LastChunk` and `FluidContact` retain their original per-instance immutable objects, published and
read with `Volatile`. Another terrain or mob cannot evict their entries. `RegionLookup` was already thread-static:
only its record representation changes, with level identity, region key and the volatile region-version check
intact.

Each node pool belongs to one evaluator. `PathFinder`'s existing `searching` guard grants the retained evaluator
to one search; parallel and nested calls get their own evaluator. `Prepare` clears the cell-to-node map and
restarts the pool; taking a reused node resets every search field. Returned `MobPath` data copies positions and
types, so it cannot observe later node resets. At most 1,024 nodes are pooled per evaluator. Larger searches
remain allowed and allocate overflow nodes; retained parent links are cleared at the next `Prepare` so they do
not preserve overflow chains. Existing dictionaries still hold the last search until their next clear.

### Candidates requiring no code change

Ground, flying, swimming and amphibious search neighbours already fill reusable lists after the navigation
rewrite. The remaining legacy ground-neighbour iterator is not used by `PathFinder.Run`; the flying start-cell
iterator is not a neighbour iterator. Neither was changed without evidence from this workload. No entity-range
query occurs in the current search path; entity-range snapshots used by other mob work remain unchanged.
No optional new profile was taken. Integer keys, attribute handles, state-id API work and goal constructor
parameter names remain outside this allocation change. The two thread-local cache candidates were reverted
after independent review.

### Later candidates

A later allocation candidate could retain an immutable per-terrain or per-mob snapshot published with
`Volatile`, reusing it while chunk identity and validity hold. It must preserve the current per-owner cache
lifetime as well as race-free publication. The validity protocol has open problems that need resolution first:

- `AbstractLevel.ReadNeighbourEpoch` takes the fluid lock, which lock-free searches must not casually acquire.
- The unload epoch does not invalidate a cached miss when a chunk arrives in an empty slot.
- Replacement advances the epoch before publishing the replacement chunk. Reading the epoch and chunk
  independently can therefore associate the new epoch with the old chunk; an equal epoch alone cannot validate
  that pair.

These are future design work. The reviewed final branch keeps the existing immutable per-owner caches.

## Run it

From the repository root, after `git submodule update --init`:

```powershell
dotnet run --project Obsidian.MobAiBench -c Release -- --cpu 30
```

This builds Release and runs seven fresh scenarios, each with 400 warm-up ticks and 2,000 measured
ticks. Building, terrain construction, mob construction, warm-up, forced collections, result formatting
and world disposal are outside the measured interval. The process exits nonzero if a mob disappears,
dies, a required instrumentation member changes, or final replay fingerprints differ between runs.
The full solution check is `dotnet build Obsidian.slnx -c Release`; production allocation changes also run the
focused navigation and wandering replay checks recorded with the implementation results.

`--cpu` restricts this benchmark process to one logical processor on Windows/Linux. Processor 30 is
the recorded machine's choice; select an available index on another machine, or omit the option for
normal scheduling. Never compare timings across different affinity settings. Other options are
`--runs N`, `--ticks N` and `--warmup N`. The defaults are 7, 2000 and 400 respectively. A short wiring
check is `--runs 2 --ticks 40 --warmup 20`; its numbers are not a baseline.

## Why a separate harness

`Obsidian.LoadTest` connects real headless players and measures received chunks and bytes, joins,
spawn-area loading and TPS inferred from time packets. It does not spawn a fixed mob workload,
measure AI sections, count searches or measure server allocations. Its roam/spread/shuttle modes
also mix generation, networking and player tracking into the result.

`Obsidian.MobAiBench` references the real server and reuses the existing no-network world fixture's
source, following `Obsidian.WorldgenBench`'s approach. It does not reference the test assembly or add
packages. The world, mobs, goal selector, navigator, pathfinder, attributes, terrain reads, movement,
collision, environment and contact code are the production implementations. Only the route-generating
goals and infrastructure are synthetic. This is a navigation-heavy regression workload, not a claim
about the species distribution or complete vanilla goal mix on a player server.

The harness runs `World.DoWorldTickAsync`, which advances clocks and runs the level's real entity
loop in entity-id order. It does not time repeated `FindPath` calls alone. Its temporary world has
121 loaded, hand-built chunks, with a ticking ticket of radius 4. There are no players, sockets,
plugins or generated chunks. Natural spawning, random block ticks, weather changes and eager saves
are disabled. Disposal writes only the unique temporary world and then removes it.

There are 128 pigs, 128 cows and 128 sheep on three repeating terrace heights, with fences and slabs;
32 parrots use flying navigation; 32 cod swim in a bounded pool. Every mob is persistent. Entity ids,
UUIDs and spawn positions are fixed. Production mob random streams are reseeded to `12345 + index`;
the harness route streams use `System.Random(54321 + index)`. The fixture's world seed is the fixed
string `test-seed`; terrain is specified directly, independently of generation. Compare with the same
.NET runtime because the harness's `System.Random` implementation is a runtime dependency.

The normal species goals are replaced through the goal API with a route goal and the server's
`RandomLookAroundGoal`. Pigs choose bounded seeded wander destinations; cows follow the preceding
pig's position; sheep traverse repeating waypoints. Parrots and cod use bounded wander/waypoint
destinations in their movement volume. Requests are staggered across a 20-tick interval. Each accepted
request stops the previous path and invokes `IMobNavigation.MoveTo` once after the production
`CanUpdatePath` check. That forces one synchronous search instead of sometimes reusing a path.
Snapshot following is used, not the legacy adapter's automatic following. The terrain does not change
during measurement. Search rate is therefore a controlled search-workload rate, not a sampled count
inferred from allocations. Changing that schedule or introducing other searching goals requires new
counting instrumentation and a new baseline.

## What the columns mean

- `ms/tick`: elapsed, unpaced, whole-world tick time. There is no artificial 50 ms delay.
- `mob_phase`: the level's existing per-entity timings, summed for all 448 mobs. It includes AI,
  living/species ticks, environment, travel, contacts and portal processing. It is an inclusive
  mob-work share, **not a measurement of pure AI time**.
- `search_ms/tick`: directly timed `MoveTo` work, including search and request bookkeeping. It is
  a measured subset of AI work; target selection and navigation following/controls are outside it.
- `searches/s`: counted requests divided by measured elapsed seconds. At a paced 20 TPS,
  21.8895 searches/tick would mean 437.79 searches/s instead of the unpaced rate below.
- `bytes/tick`: `GC.GetTotalAllocatedBytes(precise: true)` delta for the entire process. This
  includes worker-thread allocation in the level's empty player-tracking pass. Search allocation
  uses `GC.GetAllocatedBytesForCurrentThread` around the synchronous `MoveTo` call.
- `gc0/gc1/gc2`: process-wide collection-count deltas during the 2,000 measured ticks. Forced
  collections before measurement are excluded. These are counts per run, not counts per tick.
- `reached_pct`: requests whose computed path reaches its destination's reach tolerance. It does
  not mean that the mob finished travelling there before the next request.
- `fingerprint`: stable FNV-style mixing of the bit representations of all mob positions and motion.
  It uses no randomized object hash codes. All seven runs must agree.

The empty player-tracking `Parallel.ForEachAsync` can yield. A small harness synchronization context
pumps captured continuations on the measuring thread. This deliberately makes the harness serial;
the real server normally has no synchronization context. Process-wide tick allocation still captures
the tracking worker. No application source is instrumented or copied into the benchmark. Private
setup/timing access is bound once through reflection; renamed members fail at startup.

## Original machine and baseline

Recorded 2026-11-29 on an AMD Ryzen 9 9950X, 16 cores / 32 logical processors, 61.55 GiB visible
physical RAM, Windows build 22631, x64. SDK 11.0.100, MSBuild 18.12.2, .NET runtime 11.0.0.
Workstation GC (`serverGC=False`), normal process priority, logical CPU 30 affinity, no profiler
attached to the primary timing runs. The project uses the console/worldgen benchmark's tiering
setting, `System.Runtime.TieredCompilation.CallCountingDelayMs=0`. This was a shared workstation,
not a reserved performance machine.

Raw primary output: [CPU 30 baseline](../Obsidian.MobAiBench/results/baseline-96deb5138-cpu30.txt).
Spread is sample standard deviation (`n - 1`), with all seven runs retained.

| Metric | Mean | Sample SD | Min | Max |
| --- | ---: | ---: | ---: | ---: |
| Whole tick, ms | 4.0653 | 0.2522 | 3.9089 | 4.5462 |
| Inclusive mob phase, ms/tick | 3.8701 | 0.2292 | 3.7287 | 4.3114 |
| Inclusive mob phase, % of tick | 95.2120 | 0.2702 | 94.8013 | 95.3960 |
| Timed navigation requests, ms/tick | 2.4779 | 0.0659 | 2.4276 | 2.6115 |
| Unpaced path searches/s | 5401.11 | 313.79 | 4814.94 | 5599.94 |
| Searches/tick | 21.8895 | 0 | 21.8895 | 21.8895 |
| Allocated bytes/tick | 1480438.00 | 0.31 | 1480437.88 | 1480438.71 |
| Navigation-request bytes/tick | 852929.94 | 0 | 852929.94 | 852929.94 |
| Gen 0 collections/run | 176.2857 | 0.4880 | 176 | 177 |
| Gen 1 collections/run | 0 | 0 | 0 | 0 |
| Gen 2 collections/run | 0 | 0 | 0 | 0 |

Each run performed 43,779 measured searches; the path reach rate was 78.95% and the final fingerprint
was `65dabc6ed0892fd0` in every run. Timed navigation accounts for about 61% of elapsed tick time and
57.6% of allocation; it is a lower bound on all AI work, not the inclusive mob phase's 95.2%.

For transparency, the same seven-run workload without affinity is retained in the
[unpinned output](../Obsidian.MobAiBench/results/baseline-96deb5138-unpinned.txt). It averaged
4.9662 ms/tick, SD 0.3742, range 4.5392–5.5004, with the same fingerprint, search count and search
allocation. Affinity reduced scheduling variation, but did not remove host noise. A shorter initial
400-tick measurement also had about 8% timing SD; it was superseded by the longer workload.

Whole-tick SD remains 6.2%, and its observed full range is 15.7% of the mean. Navigation-section SD
is 2.7%, with a 7.4% full range. A single 1–5% timing win is inconclusive on this machine. For each
candidate, alternate baseline/candidate builds on the same machine/runtime/affinity, retain at least
seven runs per revision, and require an improvement beyond observed variation. Roughly 16% in total
tick time or 8% in the timed navigation section is a conservative screening threshold for these
recordings; smaller timing claims need quieter or more numerous paired runs. Allocation is much
more stable, so small allocation reductions can be established separately. Do not compare short
and long workloads, profiled and unprofiled timings, or different GC/affinity settings.

## Profile

The installed `dotnet-trace` 10.0.745401 supplies sampled managed thread stacks and GC allocation
ticks. No tool or package was installed. To reproduce the seven-run profile of the same workload:

```powershell
dotnet build Obsidian.slnx -c Release
dotnet-trace collect `
  --profile dotnet-sampled-thread-time,gc-verbose `
  --providers Obsidian-MobAiBench `
  --output "$env:TEMP/obsidian-mob-ai-unpinned.nettrace" `
  --show-child-io -- dotnet Obsidian.MobAiBench/bin/Release/net11.0/Obsidian.MobAiBench.dll `
  --runs 7 --ticks 2000 --warmup 400
pwsh -NoProfile -File Obsidian.MobAiBench/ProfileReport.ps1 `
  -Trace "$env:TEMP/obsidian-mob-ai-unpinned.nettrace"
```

`ProfileReport.ps1` uses the TraceEvent assembly bundled with the installed tool. For another tool
location, pass `-TraceEventAssembly <path>`. It writes an `.etlx` beside the trace and filters both
CPU-stack and allocation events to the benchmark's `MeasureStart`/`MeasureStop` windows and measuring
thread. Setup, warm-up, disposal, background thread waiting and JIT/startup work outside the windows
are excluded. The raw trace stays in the temporary directory; the compact report is versioned.

The core-AI sampled share counts stacks containing goal selection, route requests, navigation,
pathfinding or movement/look controls. It excludes `EntityMovement`/`VolumeMovement.Travel` unless
called beneath those AI frames. This is a sampled thread-time estimate, not hardware CPU sampling
or an exact timer around the entire AI step. Inlined methods may be absent. Allocation amounts are
sample-weighted estimates by the type crossing an allocation interval, not exact object counts.

The profile deliberately omits affinity. Pinning the entire process also pins its in-process
sampling thread; a diagnostic seven-run capture sampled almost exclusively the harness's waits
and captured no core-AI stacks. Those CPU samples were rejected, not reported as 0% AI work.
The report warns if no AI stacks are found. The unpinned profile's share is an estimate for its
own execution conditions and must not be substituted for the pinned baseline's exact timed
navigation subset. Use profiles to find candidates and unprofiled runs to accept performance changes.

The [profile report](../Obsidian.MobAiBench/results/profile-96deb5138-unpinned.txt) contains 41,944
measured-thread samples, including 22,333 core-AI samples, and 181,977 allocation samples. The
seven-run core-AI sampled share has mean **53.3668%**, sample SD **2.1696 percentage points**, range
**50.1783–55.6296%**. The sample-weighted aggregate is 53.24%. This is the unpinned profile estimate;
the pinned baseline's directly timed navigation subset is about 61% under different execution
conditions. These are deliberately separate measurements.

Top relevant managed methods in the unpinned profile are below. Inclusive columns overlap and must
not be added; inlining can move work into a caller's frame.

| Method | Inclusive sampled share | Exclusive sampled share |
| --- | ---: | ---: |
| `Navigator.PrepareMove` / synchronous search request | 52.03% | 4.01% |
| `WalkNodeEvaluator.GetNeighbors` iterator `MoveNext` | 28.13% | 4.44% |
| `PathTypeClassifier.ForNode` | 14.13% | 7.52% |
| `MobTerrain.IsFree` | 11.16% | 9.21% |
| `WalkNodeEvaluator.GetCost` | 10.46% | 0.34% |
| `WalkNodeEvaluator.EvaluateGround` | 7.57% | 2.38% |

Other prominent leaves were `SpanHelpers.ZeroMemoryNative` (11.07%), `Array.Copy` (3.16%),
`PathTypeClassifier.ComputeStatic` (2.72%), `PathTypeClassifier.Static` (2.69%), volume-neighbour
iteration (2.20%) and `BlockCollisionShapes.Get` (2.18%). `Array.Clear` had 10.87% inclusive share.
The largest native/transition leaf bucket was `QueryPerformanceCounter` (40.80%). Thread sampling
and native-transition/safepoint attribution limit the interpretation of that bucket: a separate
warmed million-call clock probe measured about 17.2 ns/call on this machine. Do not infer that
removing clock reads would recover 40.8% of a tick. Keep the profiler's method ranking separate
from the unprofiled stopwatch acceptance measurements.

Allocation ranking, as percentages of sampled allocation weight:

| Type/source | Sampled allocation share |
| --- | ---: |
| `SZGenericArrayEnumerator<BoundingBox>` from collision-shape iteration | 38.53% |
| `MobTerrain.LastChunk` records | 18.29% |
| `AbstractLevel.RegionLookup` records | 6.89% |
| `PathFinder.Node` objects | 6.42% |
| `Entity[]` arrays from entity-range queries | 6.11% |
| `Mob.FluidContact` records | 3.54% |
| Ground-neighbour iterator objects | 3.47% |
| Volume-neighbour iterator objects | 2.53% |

The first Obsidian frame on allocation stacks was `MobTerrain.IsFree` for 25.83% of allocation
weight, `PathTypeClassifier.ComputeStatic` for 13.74%, `Navigator.PrepareMove` for 12.42%, and
`WalkNodeEvaluator.EvaluateGround` for 9.94%. Some allocation sites disappear into inlined callers;
the allocation type and source inspection identify node and iterator objects more reliably than
their immediate caller names. Collision-shape enumeration returns `IReadOnlyList<BoundingBox>`
backed by arrays, explaining the large generic array-enumerator allocation category. Lookup cache
records are replaced as immutable objects, explaining the `LastChunk` and `RegionLookup` categories.

The [profiled run output](../Obsidian.MobAiBench/results/profile-runs-96deb5138-unpinned.txt)
retains all seven fingerprints and request/allocation counters. Profiled whole-process allocation
was about 6.4% lower than the unprofiled baseline, despite identical fingerprints, search counts
and search allocation. That reinforces why sampled allocation shares are diagnostic estimates,
and why performance/allocation acceptance must use the unprofiled command, not the trace's totals.

## Original phase 4 decisions

| Candidate | Evidence and decision for later implementation |
| --- | --- |
| Neighbour search without iterator allocation | Supported: ground neighbours are 28.13% of sampled thread stacks and their iterators are 3.47% of allocation weight. Volume iterators add 2.53%; measure them separately if changed. |
| Struct or pooled path nodes | Supported for allocation: `Node` is 6.42% of sampled allocation. Node allocation plus ground iterators is about 9.9% of allocation weight, so this is measurable, but does not promise the same percentage of CPU savings. |
| Integer ground-cache key | Weak direct evidence: visible tuple-hash frames occupied 0.13% of samples. Hashing/comparison can be inlined. No allocation reduction follows merely from replacing this value-type key. Keep only if a separate comparison clears the measured noise. |
| Typed/cached movement speed, step height and follow range | Not identified as a leading hotspot: visible attribute-read frames occupied 0.05% of samples. Inlining and the narrow synthetic goal mix prevent ruling out a small benefit. Require direct before/after evidence; the profile does not justify expecting a large tick-time win. |
| `IBlock` state id instead of `GetHashCode()` | Visible block-hash frames occupied 0.26% of samples. Classification itself is hot, but that does not establish that obtaining the id is its bottleneck. Deprioritize as a performance change unless measurement proves it. |

The largest allocation category is collision-shape array enumeration, followed by immutable lookup
cache records; both exceed the individual listed node/iterator candidates. These are useful leads
for a separately scoped investigation, not changes made by this benchmark. The workload does not
exercise `MeleeAttackGoal`'s fallback `new PathFinder`, so it cannot assess or rule out that site.

Those were the original baseline's decisions. The measured allocation changes are recorded above.
Constructor parameter renaming remains maintenance only and has no performance claim. The full workload,
profile filtering and measurement boundaries remain unchanged.
