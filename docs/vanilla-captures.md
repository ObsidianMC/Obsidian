# Vanilla worldgen captures

The worldgen parity tests replay references recorded from vanilla. Each entry holds a case's inputs (seed, position,
noise...) and the values vanilla produced for them, and each entry is one test case. The current baseline is
Minecraft 26.3, pinned by `MinecraftVersion` in `Obsidian/Obsidian.csproj`.

- `Obsidian.Tests/Assets/vanilla_worldgen_26.3/` holds the 26.3 references, which `VanillaDensityFunctions` replays:
  noise samples (`noises`), the value of every noise router and aquifer function of each dimension's noise settings
  at block positions (`router`), and inline density functions at block positions (`functions`), for what no router
  reaches. 26.3 evaluates noise and density in single precision, so the values are floats and must match bit for bit;
  `functions` records them as `Float.floatToIntBits` in hex too (`bits`), since JSON numbers hold neither NaN nor
  infinities. `terrain` holds chunks at the merged terrain status, `materials` holds small, single-rule boundary
  cases, `aquifers` holds single aquifer positions and `carvers` holds carving masks alone.
  `VanillaTerrainGeneration` and `VanillaMaterialRules` replay those sections; see below. `biomes`, `biome_points`,
  `biome_search` and `spawn_attributes` cover Phase 5 step 4's biome sources and natural spawning.
- The references of the removed 1.21.11 generator (`vanilla_worldgen.json`, replayed by
  `VanillaWorldGeneration` and `VanillaStructureGeneration`) were deleted with it; they're in git history.

## Fixture files

The 26.3 fixture is a folder with one file per section (`noises.json`, `terrain.json`...), except `features`, which
is a folder of files, one per group of cases: `01-vegetation`, `02-ores` and `03-misc-placements` (registered placed
features), `04-review` (components and review regressions), `05-non-tree`, `06-review-additions`, `07-coverage`,
`08-nether-and-end`, `09-trees`, `10-fallen-trees`, `11-huge-mushrooms`, `12-fungi`, `13-ice-spikes`,
`14-tree-rejections`, `15-tree-coverage`, `16-last-feature-types` and `17-icebergs`. Each file holds
`{ "version": ..., "cases": [...] }`, with the Minecraft version it was last recorded with. A section's cases are
its files' cases in ordinal order of their names, which is the order the tests see. Put new cases in the group they
belong to, or start a group with a new file numbered after the last one, so that changes in different groups touch
different files.

Groups 16 and 17 cover the last seven feature types: `end_podium`, `fossil`, `geode`, `iceberg`,
`large_dripstone`, `sculk_patch` and `underwater_magma`. They record placement results, changed states and the
next random value for successes, rejected substrates, blocked or unsupported placements, and composed filters.
Podiums always succeed when invoked, and obstructed icebergs return success without writing blocks; their captures
retain those distinctions. Geodes cover float noise on two world seeds, cracks, waterlogged buds and protected
blocks. Large dripstone covers wind displacement at radii 15 and 16, and sculk covers spread/growth rounds,
waterlogging, composed catalysts/shriekers and post-processing marks.

The review cases also cover magma's directional slab/stair occlusion faces and magma, iceberg and dripstone
origins outside the writable region whose footprints overlap it. Additional cases cover all fossil rotations and
skulls, partial empty-corner limits, fluid corners and bottom-clamped burial; three-point geodes with crack
orientations 0 and 3; snow-disabled icebergs and floating snow cleanup; shrinking dripstone radii, lava roots and
irregular submerged terrain; obstructed podium domes and the build-height edge; and sculk/vein starts and vertical
obstructions.

Feature cases can opt into `captureFluidTicks` to record `fluidTicks` as `[x, y, z, fluid, delay, priority]`,
in chunk z/x order and each chunk's scheduling order. `expectFluidTicks` requires a nonempty list in both vanilla
and the replay. The podium case uses `recordBlockEntities` (described below), which also creates block entities
for edited entity blocks before placement. The replay checks both lists as well as changed block states,
placement results and random consumption.

The recursive feature-data inventory contains 56 feature types, all implemented in the 26.3 registry.
`VanillaFeatureRegistration.EveryVanillaFeatureCanBeCompiled` compiles every shipped feature, including nested
features and their providers/modifiers, so missing implementations and incompatible data shapes fail in CI.
The live generator places them.

## Re-recording

```sh
dotnet build Obsidian.AssetGenerator -t:CaptureVanillaWorldgen
```

This rewrites every captured value of the fixture in place, using the server of the Minecraft version
`Obsidian.csproj` targets (`MinecraftVersion`). Like the asset generator, it needs Java 25, and it needs internet
access the first time a version is downloaded. A full run takes a few minutes. It prints one line per case, either
`unchanged` or `CHANGED` with the old and new values, so `git diff` of the fixture shows everything that moved.

To record only some cases, select them with `CaptureSections` (sections or files, e.g. `terrain` or
`features/09-trees`) and `CaptureCases` (case names), both `*`/`?` patterns. MSBuild splits `-p` values at commas
and semicolons, so separate several patterns with `+`:

```sh
dotnet build Obsidian.AssetGenerator -t:CaptureVanillaWorldgen -p:CaptureSections=features/02-ores
dotnet build Obsidian.AssetGenerator -t:CaptureVanillaWorldgen -p:CaptureSections=features+terrain
dotnet build Obsidian.AssetGenerator -t:CaptureVanillaWorldgen -p:CaptureCases=tree_oak_*+tree_birch_*
```

A case is selected when its file matches a section pattern and its `name` matches a case pattern (cases without a
`name` are only selected without `CaptureCases`); a pattern that selects nothing is an error. Only the selected cases'
seeds are run, and only the files holding them are rewritten: the other cases of those files and every other file stay
byte for byte as they were. The files are written deterministically (keys in their order, numbers as the probe
spelled them, two-space indentation, LF and a trailing newline), so a full re-record reproduces the committed files
byte for byte when vanilla's values haven't changed. The folder's `.gitattributes` keeps them LF in checkouts too.

To record references with data packs, point `CaptureDataPacks` at a folder of packs (zips or folders) and
`VanillaWorldgenFixture` at a fixture folder of their own: the capture worlds are created with the packs in their
`datapacks` folder, which vanilla enables as it creates the world. Keep such fixtures out of the repository when the
packs are third-party content.

```sh
dotnet build Obsidian.AssetGenerator -t:CaptureVanillaWorldgen -p:CaptureDataPacks=<packs> -p:VanillaWorldgenFixture=<dir>
```

The underlying command is
`Obsidian.AssetGenerator capture-worldgen <minecraft version> <cache directory> <scratch directory> <fixture directory>
[--sections <patterns>] [--cases <patterns>] [--datapacks <directory>]`. It gathers the selected cases into one fixture json by section, which
the probe records (in `<scratch directory>/<version>/captures`), and puts them back in their files once every world
succeeded, so a failed capture leaves the files alone.

To add a case, add an entry with its inputs to its group's file and record it, e.g. with
`-p:CaptureCases=<its name>`. Any placeholder value works for the captured fields, since the capture fills them in.
The test picks the new case up without any code change. A new kind of reference needs a section, a capture in the
harness and a test.

## The vanilla cache

The asset generator and the captures download the vanilla server jars and run their data generators once per
version, into a per-user cache that every checkout and worktree shares: `%LOCALAPPDATA%\Obsidian\vanilla` on
Windows, and `$XDG_CACHE_HOME/obsidian/vanilla` (or `~/.cache/obsidian/vanilla`) elsewhere. Set `VanillaWorkDirectory`
(`-p:VanillaWorkDirectory=<path>` or an environment variable of that name) to use another directory. A version's
directory is written only while it's prepared, under a lock (`datagen.lock`) that other builds wait on, and is complete
once `datagen.complete` exists; delete the version's directory to download it again. Each checkout's runs work in its
own `Obsidian.AssetGenerator/obj/vanilla-scratch` (the dumpers' intermediate files and the capture worlds), so builds
of several worktrees can run at once. Checkouts from before the cache kept their download in
`Obsidian.AssetGenerator/obj/vanilla`, which can be deleted.

## How it captures

`Obsidian.AssetGenerator/Captures/WorldgenCaptures.java` is a Java probe, run from source against the server jar by
vanilla's own names (the jars aren't obfuscated since 26.1). It is not an asset input, so editing it doesn't regenerate
the assets.

For each seed in the fixture, with structures off and then on, `WorldgenCaptures.cs`:

1. Starts a headless vanilla dedicated server in-process, in a new world with that seed and structure setting
   (`server.properties` in a scratch folder under the work directory). It saves the world and exits. Picking the spawn
   generates chunks around it, so
2. it deletes the world's chunks (`region`, `entities` and `poi`), then
3. starts the server again on the saved world and runs that world's cases, each as a task on the server thread.

Nothing is reimplemented:

- **Noises:** `RandomState.create(noises, seed, overworld settings).getOrCreateNoise(noise).get(x, y, z)`.
- **Router values:** `RandomState.create(noises, seed, settings)` for the case's noise settings, then
  `sampleBlockValueUncached(function, x, y, z)` for each function of its `noise_router` and `aquifers`.
- **Functions:** `DensityFunction.CODEC` parses the case's `function` with the server's registries, then
  `sampleBlockValueUncached(function, x, y, z)` samples it with the overworld's `RandomState`. A case with a `sizeY`
  samples a column of that many blocks upwards from its position through the volume path instead
  (`getSampler(function).bind(SamplerContext.EMPTY_UNCACHED).sampleVolume(volume)`) and records `values` and `bits`
  per block: the two paths differ, for example for `mul` and `div` with a zero left side.
- **Terrain:** the dimension's chunk source generates a chunk to `ChunkStatus.TERRAIN`, with structures disabled.
  A separate empty protochunk runs vanilla's own fill, material and carver methods, sharing one `NoiseChunk`. The
  probe checks that this isolated run produces the same blocks as the actual terrain status before recording it.
  As in vanilla's terrain step, material rules read the biomes stored in the chunk and its eight neighbors, through
  the zoomed biome manager, while carving's top materials read uncached climate searches. Each of those chunks is
  filled by vanilla's own biome step on a new thread: a climate search starts from its thread's previous result,
  which decides exact ties, so a fresh thread fills a chunk the same way in every capture.
- **Materials:** `MaterialRule.CODEC` parses a rule or reference. Vanilla's material context supplies the captured
  biome, column depths, water height and surface gradients, and the rule evaluates one block. These cases exercise
  depth and height boundaries, gradients, biome conditions, 2D/3D noise thresholds, sequence fallthrough, block
  properties, terracotta bands and the ore rule's acceptance/filler/raw-ore paths. Others, at other positions and
  on a second seed, take both outcomes of `hole` (surface depth 0 and 3) and `above_preliminary_surface` (one block
  below and at the minimum surface), and of `temperature` one block either side of the altitude where taiga and
  windswept hills turn cold, and on and off a warm patch of the frozen-ocean modifier.
- **Aquifers:** a `NoiseChunk` for the chunk containing an overworld position runs its aquifer's `computeSubstance`
  with the case's density, which records the block (or `null` for a barrier) and `shouldScheduleFluidUpdate`. Then
  `computeFluid` records the fluid status of the position as an aquifer center.
- **Carvers:** the terrain capture's carving mask and carver sources alone, for a chunk that needs no blocks.
- **Features:** one placed feature on layered terrain. Every chunk of a features-step region is a protochunk at the
  terrain status holding the case's `layers` and `biome`. Vanilla's own `WorldGenRegion` (given the fields its
  constructor would set, since the chunks have no generation holders), `FeaturePlacer.placeWithBiomeCheck` and
  decoration random place it, and the changed blocks of the writable 3x3 chunks are recorded.

## Structure references

`structures/` captures 26.3 structure starts in a world with structures on (seed 12345): 47 overworld cases (every
village, the pillager outpost, ancient city, trail ruins, trial chambers, all 18 abandoned camps, every scattered and
template structure, mineshafts, the monument, the stronghold and the mansion), four nether cases (fortress, bastion,
nether fossil and nether ruined portal) and the end city. A case names a structure and a search origin
(`searchX`, `searchZ`, `searchRadius` in chunks); vanilla's `findNearestMapStructure` finds the start chunk, which
later captures keep. Each case records `pieceCount` and `pieces`, the SHA-256 of one line per piece in the shape
`VanillaStructurePlacement` describes pieces in (piece types map to Obsidian's class names; a generated fortress start
keeps `BridgeCrossing`'s type, as vanilla's does).

Cases with `blocks` also record blocks: in `chunkList`, the chunks the pieces reach nearest the start chunk (at most
`maxChunks`, 9 by default), and in `bounds`, each piece's generated box joined with where placing moved it. Each
chunk is a fresh 3x3 region at the terrain status, bearded by the world's starts, that keeps the world's starts and
references; only structures are placed in it, step by step with decoration's seeds, as `applyBiomeDecoration` places
them before features. `structureOrder` records each step's structures in registry order. `VanillaStructurePlacement`
replays both through the 26.3 pipeline (`BiomeTerrain` with structures on), placing each chunk into fresh copies of
the terrain like the capture, and fails a case whose bounds hold no captured block that differs from Obsidian's
terrain alone.

Record this section alone with
`dotnet build Obsidian.AssetGenerator -t:CaptureVanillaWorldgen -p:CaptureSections=structures`.

How vanilla saves these starts (`StructureStart.createTag`) is recorded separately, for one start of each structure
type, in `Assets/structure_pieces.json`, by an on-request scenario capture (`CaptureFixtures=structure_pieces`; see
[scenario captures](scenario-captures.md)), so that it doesn't re-run the worldgen captures.

## Decoration references

`decoration/` captures the 26.3 `features` status with structures disabled. The 80 cases cover 66 of 67 biomes (all
except `the_void`), using seed 12345 across all 56 Overworld biomes, all five Nether biomes, and the End's main and
outer islands. A smaller group repeats forests, deserts, warm oceans, warped forests and a decorated outer End island
with seed 987654321. The cases also exercise dungeon chest/spawner NBT, sculk block entities, snow on tree canopies,
and pale moss joining a later tree. `targetBiome` and `searchY` are used only to find initial chunk coordinates;
subsequent captures retain the recorded `chunkX` and `chunkZ`.

`05-the-end-and-nether` holds the End's own features, at chunks where vanilla places them: an open and a caged
spike on each seed with their crystals, the main island's obsidian platform at `(100, 49, 0)` (chunk `(6, 0)`), and a
return gateway with its block entity and chorus plants in the highlands on each seed. It also repeats the soul sand
valley, basalt deltas and crimson forest with seed 987654321. Cases with `recordEntities` record `entities`, the
entities decoration added to the nine chunks, by chunk in z, x order and in each chunk in insertion order, as
`[x, y, z, yaw, pitch, type, data]`. `data` keeps only an end crystal's `beam_target`, `Invulnerable` and
`ShowBottom`; the rest of a fresh entity's tag is its random UUID and defaults. The replay compares Obsidian's
generated entities, filling in the values they load by default.

The probe fills fresh biome chunks for the 5x5 chunks around the center (as for terrain above), builds fresh
terrain for the writable 3x3 region, invokes vanilla's
`ChunkGenerator.applyBiomeDecoration`, and records all nine chunks' blocks and six heightmaps, ordered
post-processing marks (including terrain marks), and block entities. Each heightmap is gzip/base64 encoded big-endian
int32 heights in z/x column order, like the existing block-index arrays. Cases with `verifyStatus` also check the
center's blocks against an actual chunk requested at `ChunkStatus.FEATURES`. Fresh isolated regions keep nearby
capture cases independent of each other's decoration writes. These captures stop before chunk post-processing,
fluid ticks, lighting and neighboring chunks' own decoration. Tree edge shape updates within a feature are included.

`possibleBiomes` preserves the source's encounter order. `featureOrder` records vanilla's complete `FeatureSorter`
result for each generation step, including features absent from this particular region.
`VanillaBiomeDecoration.BiomesTerrainAndDecorationMatchVanilla` checks that order and replays biomes, terrain and
decoration, comparing blocks, heightmaps, marks, block-entity NBT and recorded entities. Every case has `Category=Worldgen`. The 26.3
pipeline remains separate from the live generator. Structures place through the per-step hook before placed
features (see "Structure references").

Record this section alone with:

```sh
dotnet build Obsidian.AssetGenerator -t:CaptureVanillaWorldgen -p:CaptureSections=decoration/*
```

## Terrain references

On seed `12345`, the twelve overworld locations cover ocean and flooded caves `(0, 0)`, iron veins and underground
fluids `(-10, 0)`, meadow/deep dark `(30, 40)`, frozen ocean `(100, -100)`, stony peaks `(-44, -16)`, snowy slopes
`(-24, 48)`, eroded badlands `(-304, -280)`, desert/river `(-140, 28)`, sulfur caves `(56, 68)`, swamp
`(-352, 248)`, whose material rules place water that vanilla marks for post-processing, mangrove swamp `(-101, -92)`
and dappled forest `(40, -45)`. Nether cases cover wastes `(0, 0)`, warped forest `(20, -30)`, basalt deltas
`(-16, 16)`, soul-sand valley `(-24, 4)` and crimson forest `(-3, 3)`. End cases cover the central island `(0, 0)` and
outer islands `(80, -60)`. On a second seed, `-3141592653589793238`, they cover the overworld's `(0, 0)` and a swamp
`(-84, 33)`, and a Nether crimson forest `(2, -2)`.

Each case records these independent boundaries:

| Field | Reference |
| --- | --- |
| `densityData`, `density` | Every final-density float bit and its SHA-256, evaluated over the noise settings' whole chunk volume with a neutral beardifier. |
| `base`, `baseHeightmaps` | Block states and both generation heightmaps immediately after density fill and aquifers. |
| `materials` | Block states after material rules, including ore veins, bedrock, deepslate, biome surfaces and surface extensions. |
| `carvingMask` | The union of the source biomes' carvers, generated by vanilla's carvers before changing any blocks. |
| `aquiferFluids` | Aquifer fluid levels and types at specified underground/surface positions, where settings have aquifers. |
| `blocks`, `heightmaps`, `status` | Every block state and both generation heightmaps at the actual terrain status. |
| `postProcessing` | Fluid post-processing positions, including duplicates, in section order and insertion order within each section. |
| `materialBiomes`, `carvingBiomes`, `carverSources` | Captured dependency inputs: the block-level biomes the surface's material rules read (the zoom over stored biomes), those carving's top materials read (the zoom over uncached searches), and the ordered carver lists of the 17-by-17 source chunks. |

`minY` and `height` describe the whole dimension's build range. Blocks include the air above the Nether and End's
noise ranges; density and mask buffers cover the noise settings' generation volume. A block buffer holds a palette
of identifiers with sorted properties, plus gzip/base64-encoded, big-endian 32-bit palette indices in **z, x, y**
order. Density buffers use the same order and store float bits. Masks store 0 or 1 in that format. Biome buffers
include one extra Y at the top because surface building looks up the biome above the highest block. Block hashes
cover the compact palette JSON followed by the uncompressed index bytes. Heightmaps contain first-free Y values in
**z, x** order. A post-processing position is `(y - minY) * 256 + localZ * 16 + localX`.

The 26.3 implementation is `WorldData/Generators/Terrain/TerrainGenerator`. Its single `Generate` entry point fills
density, applies materials, then generates and applies the temporary carving mask. It accepts biome and carver-list
lookups explicitly. `Generators/Biomes/BiomeTerrain` now supplies them from the 26.3 biome source, while these
stage-isolation replays continue supplying vanilla's captured inputs.
`DensityCompiler` accepts a beardifier function; terrain defaults it to its neutral contextual value until structures
are implemented.

Chunk replays have `Category=Worldgen` and stay out of CI. The 79 small material-rule replays run in CI alongside the
density tests. Features, structures, the remaining Nether/End pipeline and performance work remain
for the later Phase 5 steps. The noise-input point-sampling allocations noted in #597 are unchanged.

## Biome and spawn references

The 26.3 biome pipeline lives in `WorldData/Generators/Biomes`. Its overworld and
Nether parameter lists are copied from `reports/biome_parameters/minecraft` to `Assets/worldgen_26_3/biome_parameters`;
they contain 7,594 and 5 entries respectively. The original report order and integer endpoints are retained. The
search tree uses 26.3's branching factor of 19.
Stable sorting and the previous winning leaf on each thread decide equal-distance searches.

- `biome_search` records ordered searches through both complete preset lists and small trees with 1, 6, 19, 20
  and 40 entries. Preset targets visit every entry midpoint, seeded miscellaneous points and repeated earlier
  queries. Results identify the winning entry, even when several entries name the same biome. `targetsData`
  contains six big-endian 32-bit quantized climate coordinates per query; `resultsData` contains one winning
  entry index per query. Both are gzip/base64 buffers. Synthetic lists retain their inline parameter inputs;
  preset lists are obtained from vanilla's registry during capture and from the datagen report during replay.
- `biome_points` records all seven quantized climate coordinates and the selected biome at quart positions.
  It covers both terrain seeds and all three dimensions, negative/distant coordinates, the End's central-island
  boundary and its exact erosion thresholds with adjacent float values. Constant erosion inputs are evaluated
  by vanilla's own End source with a bound sampler.
- `biomes` records sections at actual `ChunkStatus.BIOMES`, at every terrain capture location (including sulfur
  caves and dappled forest), plus more End locations. `palette` and `data` encode every stored quart in ascending
  y, z, x order, with big-endian 32-bit palette indices compressed as above. Selection uses vanilla's climate
  volume path, at quart corners, and searches in section, x, y, z order. Those are distinct from buffer order.
  `spawnBiomes` separately records full-resolution block lookups over the actual stored sections, in z, x, y
  order, clamping Y to storage height like `materialBiomes`.
- `spawn_attributes` records vanilla's resolution of default, dimension and biome maps. It covers ordinary and
  new overworld biomes, the deep dark's empty categories, Nether costs and the End, plus inherited dimension
  spawns, explicit empty categories, overridden costs, an empty override and a probability modifier.

`VanillaBiomes.ParameterSearchMatchesVanilla`, `ClimateAndPointBiomesMatchVanilla` and
`SpawnAttributesMatchVanilla` are small CI replays. `PluginModifiersApplyAfterDimensionAndBiomeAttributes`
compares plugin removal/unload behavior with the captured empty-category and inherited-map results. The
`VanillaBiomeGeneration` section, block-biome, stored spawn-position and complete terrain replays have
`Category=Worldgen`. They select biomes themselves, then compare the material inputs, final blocks and fluid
post-processing with the independent terrain captures.

`BiomeTerrain.Generate` fills BIOMES before terrain and supplies seeded full-resolution material lookups and
source-biome carver lists. Storage still represents the new terrain status with the internal legacy `carvers`
enum value, which serializes as `minecraft:terrain`. The live generator runs this pipeline.

Natural spawning now reads the 26.3 environment attributes at each spawn or charge position, with dimension
defaults and biome overlays before plugin spawn modifiers. Vanilla marks `natural_mob_spawns` for full-resolution
biomes, so it uses the seeded border lookup over loaded sections; population probability uses the quart biome.
Count providers retain their distributions. The old flattened spawn tables remain for the legacy plugin API
during Phase 5, while spawning reads the resolved `BiomeSpawns.At` snapshot.

## Carver references

`carvers` cases record only `carvingMask`, `carverSources`, `minY`, `height` and `settings`, which
`CarvingMaskMatchesVanilla` replays together with the terrain cases. On seed `12345` they cover an overworld chunk
whose caves cross its edges and the region-file border at chunk x -1/0 `(-1, 3)`, one with a carver from the next
region file `(29, 28)`, a distant chunk near the world border `(1874988, -1874991)` and a Nether chunk carved up to
the mask's top Y (120) that also has a source in the next region `(-3, -2)`. On the second seed they cover an overworld
chunk with sources in two other regions `(31, 33)` and another Nether chunk reaching the mask's top `(-36, 30)`.

## Aquifer references

`aquifers` cases name a position, a seed and a density. They cover the aquifer centers whose fluid level depends on
vanilla scaling the spread noise by `10.0f` in float, `(-48572, -31, -7773)` and `(-48572, -19, -7774)` on seed
`12345`, and spread samples just beside a multiple of 3, where the level quantizes. They also cover lava-noise samples
just inside and outside `|0.3|`, lava aquifers, nearest-center ties (which favor the later center in search order) and
the global lava level at `y = -55` and `-54`, on seed `12345` and on a second seed. `AquiferFluidLevelsMatchVanilla`
replays their fluid statuses together with the terrain cases' `aquiferFluids`, and `AquiferSubstanceMatchesVanilla`
replays their blocks and scheduling decisions. They have `Category=Worldgen` too.

The 1.21.11 probe also captured lit/full chunks, structure pieces and blocks, the spawn and a treasure map, which
the removed 1.21.11 generator's replays read; they're in git history.

## Feature references

`features` cases place one 26.3 placed feature without biome selection, so features can be verified while 26.3
biomes are built separately. Each case gives a `seed`, a chunk (`chunkX`, `chunkZ`), the decoration `step` and
`index` that seed its random (vanilla's `setDecorationSeed` and `setFeatureSeed`), a `biome` that lists the feature
(for its biome filter), and `layers`: block ids from the bottom up, each filling from the previous layer's top + 1 to
its own top, with air above. The capture records `placed` (the placement's result), `regionRadius` (vanilla's region
radius for the features step) and `changes`: `[x, y, z, state]` for each block of the writable 3x3 chunks that
differs from the layers, in z, x, y order.

`VanillaFeaturePlacement` replays them with `WorldData/Generators/Features/FeatureRegistry`, the 26.3 feature
machinery, and post-processes with `BiomeTerrain.PostProcess`. It builds the layered chunks two chunks around the decorated one; the
features replayed so far read no further. Cases whose feature types aren't implemented yet are captured and
listed as pending in the test. Complete per-biome decoration is captured separately in `decoration/`, as
described above. The replays have `Category=Worldgen`.

Trees and large features have their own files of named cases (`features/09-trees` to `15-tree-coverage`): each
tree family (oak, birch, fancy oak, spruce and pine, giant spruce and pine, jungle and mega jungle, dark oak,
acacia, cherry, azalea, swamp oak, pale oak with and without moss, poplars, mangroves on mud) with bees and leaf
litter variants, fallen trees, huge mushrooms, crimson and warped fungi (wild and planted) and spikes. Rejections
cover blocked trunks, a blocked cap, wrong substrates, and the checked trees' sapling-survival filters on sand.
Pale oaks with moss pin the region random with `regionRandomSeed` (see the moss carpet cases below), since their
moss patch places carpets. `15-tree-coverage` holds placed cocoa, 3x3 fungus stems, a tall ice spike, waterlogged
leaves and mangrove roots, preserved persistent leaves, a fancy oak clipped by a block and one clipped below its
minimum height, trees at the top of the world, trees whose writes fall outside the writable chunks, and bee nests.

Cases with `recordBlockEntities` record `blockEntities`, the block entities of the writable chunks as
`[x, y, z, type, data]` by Y, Z and X, with the data vanilla saves for them less the id, position, `keepPacked` and
empty `components`. A protochunk keeps only a pending tag for a block entity nothing has read yet, so the capture
reads each one through the region first, which creates it from its block. The replay saves Obsidian's block entities
the same way and compares them as JSON with sorted keys, so the bee nests' occupants (count, entity data and hive
timers) and the creaking heart are checked against vanilla's.

Feature review regressions are in `features/04-review` and `06-review-additions`. A named case may provide an inline
placed feature, an explicit `origin`, a legacy `randomSeed`, and localized `edits` (`[x, y, z, block state]`). Edits
are part of the initial terrain and are excluded from `changes`. Registered-feature cases retain their biome-filter
identity. Every placement records `nextRandom`, including rejected placements.

Component cases use `probe: provider`, `modifier`, `predicate` or `rule`, with the corresponding inline
codec input. They record the optional state, ordered positions, or boolean result and the next random int.
Provider cases with `requiredState: true` instead call the required-state path. Empty `random_block` lists and
tags exercise both paths: optional reads return null, required reads preserve the existing state's properties,
and neither consumes randomness.
`FeatureComponentMatchesVanilla` replays these independently of feature placement. The cases exercise
nested and fixed-direction rotated providers, float noise count boundaries, integer-provider short circuits,
26.x support-sensitive survival, modifier termination and thresholds, rule matching, and height limits.

Moss carpet cases seed the region random independently with `regionRandomSeed` and record its next value
as `nextRegionRandom`; the placement random is checked separately. They cover wall sides, toppers,
unsupported upper sides and blocked toppers. Disk cases with `postProcess` record ordered chunk/section
`marks` and `postChanges` after vanilla's neighbor-shape pass. These cases have no fluid or block-specific
post-processing. Replays run Obsidian's actual chunk post-processing and compare the resulting blocks.

`expectChanges: true` advertises a nonempty placement: the replay fails if either the captured or replayed
changes are empty. Existing rejection captures remain, with added native-feature successes for flowers,
pumpkins, mushrooms on mycelium, berries, water and lava springs with one lateral opening, and kelp.
Selectors, sequences, writable-region crossings, biome rejection and exposed-ore discard chances also have
small deterministic captures. Fixture setup edits never count as successful placement evidence.

The explicit simple-provider capture uses 26.3's `minecraft:simple`. Its `compatibilityProvider` additionally
replays Obsidian's existing `minecraft:simple_state_provider` alias against the same captured state and random
tail. Vanilla rejects that older type name. Random-chance captures use the current `chance` field.

The `non_tree_` cases (`features/05-non-tree`) form a separate group of 26.3 references. They cover scattered ore,
lakes, dripstone and sulfur speleothems and clusters, vegetation patches (including waterlogged interiors), neighbor
spreading, overlays, multiface growth, templates, replacement blobs, deltas, pillars, stepped columns, End islands,
gateways and chorus plants. Additional references cover block piles, freezing, coral branches, root systems and the
unchanged algorithms shared with the built-in configured features. Actual vanilla entries exercise basalt columns and pillars,
glowstone, twisting and weeping vines, sulfur springs, desert wells and warm-ocean coral. These references verify
blocks, placement results and the next placement-random value; multiface and sulfur template cases also verify the
ordered post-processing marks. Multiface cases with `postProcess` additionally verify the resulting neighbor shapes.
Sulfur templates use `captureMarks` to record marks independently of fluid ticks and shape processing; `expectMarks`
requires a nonempty mark list. Direct magma, soul sand and mushroom captures distinguish the position above
bubble-column sources from a mushroom's own position. Templates rely on the region's write-time marks rather than
enqueueing duplicates.

The review captures cover exact template processor states (compact and property-bearing states, including
random exact-state rules), and End platforms whose origins lie just outside the writable region. A platform at
`(32, 0, 0)` overlaps the region in x=30..31; one at x=34 has no writable overlap but still returns true.

The `coverage_` cases (`features/07-coverage`) add a second placement random seed (19) across twelve representative
algorithms, water lakes with observable freezing, air lake barriers, actual bamboo podzol, ceiling-only dripstone
and sulfur clusters, and root systems with water inside and just beyond their allowance. Lake shell predicates,
unsupported multiface growth and occupied cluster origins reject inside the algorithms, without an always-false
placement filter. `expectBlocks` pins the advertised branch outputs in both the capture and replay.

Eleven Nether and End cases (`features/08-nether-and-end`) select a vanilla `dimension` and record its `minY`,
`height` and generator `seaLevel`. The replay uses these values for its chunks and region: both dimensions build
from 0 through 255, with sea levels 32 and 0 respectively. Existing cases without dimension parameters retain their
Overworld defaults. The decoration context separately uses the dimension's noise generator range, including the
Nether's height of 128.

Provider references cover `noise`, its Obsidian compatibility alias `noise_provider`, `dual_noise` and
`random_block`. Large and negative coordinates distinguish float scaling from double scaling. Modifier
references cover `fixed_placement`, `count_on_every_layer`, `cuboid` and `randomly_selected`, including empty
outputs and count resampling. Predicate references add `height_range` and `volume_match` boundaries.

Template features require an explicit 26.3 template resolver. The replay extracts templates from the cached
26.3 server jar; NBT templates are not checked into the repository.
Processor lists are read from the 26.3 worldgen assets, adapting compact block states at the feature compiler
boundary before invoking the shared processor algorithms. These additions are now used by the live generator.

A recursive scan of the 26.3 `feature` assets, including inline child features, finds 56 feature types. The
26.3 registry currently implements 43 of them. The remaining types are `end_podium`, `fallen_tree`, `fossil`,
`geode`, `huge_brown_mushroom`, `huge_fungus`, `huge_red_mushroom`, `iceberg`, `large_dripstone`, `sculk_patch`,
`spike`, `tree` and `underwater_magma`. Trees, fallen trees, spikes, huge mushrooms and huge fungi belong to
the parallel tree work. The other seven remain follow-up work. In particular, the legacy iceberg algorithm
differs from 26.3 captures and is deliberately not registered as a 26.3 implementation. Unsupported types
continue to fail explicitly when compiled.

### Spawn search and initial population

`WorldgenCaptures.java` records `spawn_search.json` through vanilla 26.3's `NoiseSpawnFinder`: two Overworld
seeds, the Nether's empty targets, and custom density-function target ranges. `VanillaGenerationStart` replays
all four through the live `SpawnSearch`. This checks the two radial sweeps, quart-aligned density samples,
quantized target distances and strict tie handling, rather than pinning our interpretation in hand-written cases.

`population.json` calls vanilla's `NaturalSpawner.spawnMobsForChunkGeneration` in layered chunk regions. Six
cases cover pig, cow, mooshroom and turtle packs, a rejected stone floor and an empty creature table. The replay checks
entity types, positions, yaw/pitch and the next population-random value. This distinguishes weighted selection,
pack counts, placement retries, jitter and recentering draws. The live stage reads
`creature_world_gen_spawn_probability` and creature tables through the current spawn attributes. Age and appearance
also use region/per-entity randomness; these captures do not establish parity for independently randomized entity
appearance or initialization NBT.

Record only these sections with `CaptureSections=spawn_search` or `CaptureSections=population` on the existing
`CaptureVanillaWorldgen` target. No other captures were re-recorded for the live switch. Shared helpers and plant
growth use current tags.

### Chunk completion

`completion.json` captures two chunks generated to FULL by the pinned 26.3 server: an ocean chunk with water,
magma, bubble columns and aquatic vegetation, and a Nether chunk with marked mushrooms. The probe records the
actual pre-FULL neighboring blocks, ordered marks and scheduled ticks, then the final blocks and scheduled block
and fluid ticks after `LevelChunk.postProcessGeneration`. `VanillaCompletion.FullChunksMatchVanilla` replays native
completion from those inputs, rather than feeding captured final blocks into the heightmap updater. This isolates
completion from neighboring feature execution order. Completion uses a separate one-worker server so its FULL
neighbor writes reproduce without changing older captures. Full light arrays are omitted; raw light at every marked
mushroom is recorded before and after FULL, and the replay checks its survival threshold against those stored values.
Fluid registry identities (including source versus flowing), priorities and every scheduled delay are compared exactly.
The ocean case also seeds an inherited flowing-water tick beside its existing source-water tick at the same position,
so conflating the two registry identities fails the replay.
The current cases have no qualifying non-falling lava level increase that draws a random spread delay. If adding such
a case, allow only its base delay or four times that delay at the specific new tick, while retaining exact inherited
ticks and other deterministic delays. Do not normalize all lava delays.

The new beach population case records successful turtles and the population-random tail. Native completion checks
mushroom survival against the light engine's emission, attenuation and face occlusion at its light-13 threshold,
including nearby lava, and ticks marked source water into bubble columns with their scheduled block checks. The
reconstructed threshold reads changing blocks rather than vanilla's stored pre-FULL light; see the
[completion light timing gap](known-gaps/completion-reads-light-from-changing-blocks.md) for its precise limit.

## Structure block editor and files

`Obsidian.Tests/Assets/structure_blocks.json` is a gameplay capture of the real 26.3 structure editor, block entity
saves, generated template files and redstone triggers. It uses the scenario probe route, independently of worldgen
captures: `dotnet build Obsidian.AssetGenerator -t:CaptureVanillaScenarios -p:CaptureFixtures=structure_blocks`.
`CaptureCases` accepts exact `+`-separated names. The 33 cases cover modes/actions, validation, corner detection,
strict placement, rotation/mirror/integrity, entity and chest round trips, author and file reloads, and redstone.
Review cases also check immediate fluid neighbor reactions, DETECT without file validation, and namespace rules
captured directly from `TemplatePathFactory` without depending on native Windows file IO.
`VanillaStructureBlocks` compares all 95 checkpoints from the start, with the exact generic entity-save and unsupported wire-drop
exceptions described in [structure blocks](known-gaps/structure-blocks.md). See
[scenario captures](scenario-captures.md) for the input/output schema and focused re-recording command.


## Mob randomness and goal captures

The separate `Obsidian.Tests/Assets/mob_wandering.json` fixture records native 26.3 stroll and panic decisions,
walk-target scores, resolved panic tags, monster/raider idleness, and Java random sequences. It pins the **mob's**
seed after entity construction, rather than inferring it from a world seed. The jar SHA-256 is
`A362163EEC5D1612D520772BC16E5B39C09E3B234FDC045F56BF544284EE8AE6`.

`MobRandom` is an internal System.Random adapter over the existing LegacyRandomSource/JavaLcg. This preserves
existing call sites and test injection while replacing default mob draws with Java's signed nextInt, bounded
nextInt, nextFloat, nextDouble, signed nextLong, Java bounded longs/byte fills and cached nextGaussian semantics.
Its process counter/clock seed is intentionally
not a world seed. Only the seed-fixed boundary is portable between Java and .NET. No new plugin random API is added.

The [scenario capture format and command](scenario-captures.md#seeded-mob-goal-decisions) describe the observation
boundary and the limitations of isolated goal decisions. [Remaining gaps](known-gaps/mob-wandering.md) enumerate
all draw sites whose order this change does not establish.


The follow-up wandering captures include guardian open-water and turtle stroll/refusal decisions, with observed
candidate lighting, plus animal/zombie despawn draw ordering. MobRandom serializes complete primitive operations so
merchant clicks can share a villager's stream with level AI. The native Java references now include long and byte
draws; the concurrency test compares complete concurrent draws with the same stream executed sequentially.
