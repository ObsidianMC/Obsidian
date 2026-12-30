# POI storage

**Status:** open. Row 17 of the [brain plan](../mob-ai-brains-plan.md) adds the point-of-interest (POI) index,
tickets and village distances, and reads and writes 26.3 POI region entries. `VillagerPoiReplay` checks the index
and saved claims against `villager_poi_ticks.json`. `PoiStorageLifecycle` covers ordinary loads, saves and
unloads. See [Villagers](villagers.md) for the brain and its use of claims.

## Saved columns

- **Old data versions.** `PoiColumn.Read` in `PoiColumn.cs` marks old sections invalid so `PoiIndex.Compare` in
  `PoiIndex.cs` checks them against loaded blocks. `PoiSection.ReadRecord` in `PoiSection.cs` drops unknown types,
  including old names that vanilla migrates before decoding. A matching block can rebuild the record, but its old
  ticket count is lost. A clean current-version column stays clean on load. Vanilla marks its loaded sections dirty.
  Start with a legacy entry containing a renamed type and a claimed ticket, and a clean 26.3 entry.
- **Terrain and POI snapshots.** `AbstractLevel.FlushOwnRegionsCoreAsync` in `AbstractLevel.cs` waits for the
  terrain snapshots before `PoiIndex.SaveAsync` takes the POI snapshot. A block change from another thread between
  the snapshots can save old terrain with a valid POI record for the new block. A later terrain save can repair
  the running world's files. A copy taken in between keeps the mismatch because `PoiIndex.Compare` trusts valid
  sections. Start by taking both snapshots under the same block-change synchronization while retaining separate
  dirty marks for ticket changes.
- **Disposal without a flush.** `AbstractLevel.FinalSaveAsync` in `AbstractLevel.cs` starts a final save for
  completed generation work, unplaced travellers or failed unload writes. Unsaved edits to terrain or POIs alone
  leave that save idle. `PoiIndex.CloseAsync` in `PoiIndex.Storage.cs` waits for started writes and drops changes
  that never reached a snapshot. Normal server stop flushes loaded worlds before disposal (`Server.cs`). Start with
  a flush before disposing a level directly when its changes need to persist.

## Reads and writes around the tick

- **A first read under the index lock.** `PoiIndex.UseColumn` in `PoiIndex.cs` calls `ReadColumn` in
  `PoiIndex.Storage.cs` when a column is absent. If its region file exists, the caller holds the index lock while
  it waits for disk. This can happen before read-ahead completes. Other POI operations wait, and a failed read logs
  before the caller releases the lock. Start with a shared pending read per column that callers can await outside
  the lock.
- **Reads restarted by another column's eviction.** `PoiIndex.LoadAsync` in `PoiIndex.Storage.cs` checks a single
  eviction counter after a disk read. Dropping an unrelated column can make it start again if its column is still
  absent. Repeated evictions can cause repeated reads. Start by tracking eviction for the column being read.
- **A player's view while POIs are loading.** `AbstractLevel.GetReadyChunk` in `AbstractLevel.cs` starts the
  POI load without waiting when the chunk has yet to be compared. The chunk can be sent first. A distance query
  can still read 7 for a section the graph has never reached, even if the incoming POIs would put it within reach.
  The lifecycle tests leave out this timing-dependent hook. Start by controlling the read's completion while the
  player's view takes the chunk.
- **POI snapshots on a dirty unload.** `Region.Detach` in `Region.cs` holds the tick lock when it calls
  `AbstractLevel.OnChunkUnloaded`. A dirty departing column makes `PoiIndex.Unload` take snapshots of all dirty
  POI columns in `PoiIndex.Storage.cs`. Disk writes continue off the caller's thread. This contention case needs
  concurrent calls and has no capture. Start by queuing the departing column in `Detach` and taking its snapshot
  after releasing the tick lock.
- **The POI lock during fluid ticks.** `LevelFluids.Tick` in `LevelFluids.cs` holds the fluid tick lock. A block
  change that alters a POI reaches `PoiIndex.ChangeBlock` through `AbstractLevel.NotifyBlockChange` in
  `AbstractLevel.BlockUpdates.cs` and takes the index lock there. A concurrent cold POI read can delay the fluid
  tick. This lock overlap has no capture. Start at `NotifyBlockChange` and exercise it with a pending cold read.
- **Read-ahead for new chunks.** `AbstractLevel.GenerateQueuedChunkAsync` in `AbstractLevel.cs` loads the POI
  column before loading the terrain chunk. This keeps saved POIs available at terrain publication and adds a POI
  region lookup on a cold load even for a chunk that has never been generated. Start with the queued load's
  distinction between saved terrain and a new chunk.
- **POIs admitted before terrain decodes.** `AbstractLevel.GenerateQueuedChunkAsync` awaits `PoiIndex.LoadAsync`,
  which installs a saved column and registers its village centers. If terrain decoding then fails, the queued load
  fails and the POIs stay in the index. An invalid section waits for the terrain to be published before comparison,
  allowing a distance query to see a stale center in between. Vanilla reads POIs ahead and checks them during
  terrain reconstruction. Start in `AbstractLevel.cs` and `PoiIndex.Storage.cs` by staging the read and admitting
  the column after successful decoding, before publishing the chunk.
- **Eager saves between flushes.** `AbstractLevel.SavePoisEagerly` in `AbstractLevel.EagerSaves.cs` starts a POI
  save pass at most once every 10 seconds per level, subject to the tick budget, write capacity and pending flushes.
  Vanilla considers dirty entries each tick with time left. The lifecycle tests leave out this timing-dependent
  tick hook. Start by controlling the clock and tick budget around `SaveChunksEagerlyAsync`.

## Query order and village distances

- **Calls to the type filter.** `PoiIndex.InChunk` in `PoiIndex.Queries.cs` tests the type once per record in its
  snapshot. Vanilla tests once per type in a section. A stateful predicate can observe the difference. Start by
  grouping the snapshot by section and type and keeping the calls outside the index lock.
- **Record order across bins and reloads.** `PoiSection.Put` in `PoiSection.cs` grows a type's table when it
  fills and when adding a ninth record to one bin with fewer than 64 bins. The index keeps linked-bin order even
  when vanilla can turn a crowded bin into a tree. `PoiSection.Save` writes query order, while vanilla writes the
  position map's order. On reload those lists can give records in the same bin a different order. Start with a
  recording that spans bins, forces growth and checks the order after saving and reopening.
- **Order check with one bin.** `VillagerPoiReplay.CheckQueryOrder` in `VillagerPoiReplay.Poi.cs` checks the
  candidate visits and the closest batch in `job_retry_batch`. The six composters share one bin, so insertion order
  passes the check too. Start with a recording where bin order differs from insertion order, ideally with candidates
  at equal distance.
- **Release with no record.** `PoiIndex.Release` in `PoiIndex.cs` returns `false` at a missing position. Vanilla
  throws. Start with a missing record to check callers that depend on the Boolean result before adding a strict
  release operation.
- **The edge of village reach.** `PoiVillageDistances.Of` in `PoiVillageDistances.cs` returns 7 for a section
  exactly six sections from its nearest center if it has never been within five. A previously reached section
  reads 6 after it falls out of reach. The rule follows the vanilla distance graph and has no fixture row for
  that untouched boundary. Start by sampling a section six away before any center reaches it.
- **Distances after a chunk unload.** `PoiIndex.Unload` in `PoiIndex.Storage.cs` leaves village centers in the
  distance graph, as vanilla's storage does. The replay's explicit `EvictAsync` retracts the centers, whether or
  not the column is still held. The ordinary and explicit paths exercise different cases. Start with `Unload` to
  check the distance after ordinary chunk eviction, and `EvictAsync` for the replay's cold read.
