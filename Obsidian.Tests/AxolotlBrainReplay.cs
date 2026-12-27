#nullable enable

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Obsidian.API;
using Obsidian.API.AI;
using Obsidian.API.BlockStates.Builders;
using Obsidian.API.ChunkData;
using Obsidian.API.Inventory;
using Obsidian.API.Registries;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.Entities.Factories;
using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.Registries;
using Obsidian.Tests.Fakes;
using Obsidian.WorldData;
using Xunit;
using Xunit.Abstractions;

namespace Obsidian.Tests;

/// <summary>
/// Replays <c>axolotl_ticks.json</c>: whole vanilla axolotls in a glass tank or on sand, run by their brain beside
/// fish, drowned, another axolotl and players, as they swim, dry out, hunt, play dead, follow, breed and are saved and
/// loaded (the WorldMobTicks class in <c>MobAiTickFixtures.java</c>). Each scenario checks its construction and spawn
/// draws, then compares every tick's whole axolotl: its movement, air and effects, its activity, running behaviours and
/// observed memories, the other mobs' and the players' state, the order of the sounds and entity events the first
/// player was sent, and the mob, level, gate and sound random streams. One test runs it all and fails once, naming
/// every differing case, tick and field.
/// </summary>
public sealed class AxolotlBrainReplay(ITestOutputHelper output)
{
    // The memories each row records, in the capture's order.
    private static readonly MemoryKey[] Observed =
    [
        VanillaMemories.WalkTarget,
        VanillaMemories.LookTarget,
        VanillaMemories.Path,
        VanillaMemories.CantReachWalkTargetSince,
        VanillaMemories.IsPanicking,
        VanillaMemories.HurtBy,
        VanillaMemories.HurtByEntity,
        VanillaMemories.TemptingPlayer,
        VanillaMemories.TemptationCooldownTicks,
        VanillaMemories.GazeCooldownTicks,
        VanillaMemories.BreedTarget,
        VanillaMemories.NearestVisibleAdult,
        VanillaMemories.Mobs,
        VanillaMemories.AttackTarget,
        VanillaMemories.AttackCoolingDown,
        VanillaMemories.NearestAttackable,
        VanillaMemories.PlayDeadTicks,
        VanillaMemories.HasHuntingCooldown,
    ];

    // The fields every row records besides its memories, by where they are in it.
    private static readonly string[] RowFields =
    [
        "actionDraws",
        "actors",
        "ai",
        "ambientTime",
        "arrows",
        "bodyYaw",
        "born",
        "brain.activity",
        "brain.memories",
        "brain.running",
        "controller",
        "axolotl.activities",
        "axolotl.actors",
        "axolotl.age",
        "axolotl.air",
        "axolotl.broadcastOrder",
        "axolotl.damageCooldown",
        "axolotl.deathTime",
        "axolotl.effects",
        "axolotl.inLove",
        "axolotl.inWater",
        "axolotl.input",
        "axolotl.players",
        "axolotl.playingDead",
        "axolotl.removed",
        "axolotl.speed",
        "axolotl.swingTicks",
        "axolotl.variant",
        "events",
        "gates",
        "goals",
        "health",
        "jumpRequested",
        "jumping",
        "levelDraws",
        "look.pitchSpeed",
        "look.wanted",
        "look.yawSpeed",
        "meleePathDelay",
        "motion",
        "move.operation",
        "move.speed",
        "move.wanted",
        "navigation.done",
        "navigation.next",
        "navigation.nodes",
        "navigation.reached",
        "navigation.target",
        "nextLevel",
        "nextRandom",
        "onGround",
        "passengers",
        "playerHealth",
        "playerPosition",
        "position",
        "randomDraws",
        "rotation",
        "soundRandomDraws",
        "soundStepDraws",
        "sounds",
        "stillTimeout",
        "target",
        "targetGoals",
        "tick",
    ];

    private static readonly string[] PlayerFields = ["id", "position", "health", "effects"];

    private static readonly string[] ActorFields = ["id", "removed", "position", "pose", "nextRandom"];

    private static readonly string[] ActorStateFields =
        ["id", "alive", "health", "inWater", "yaw", "motion", "target"];

    private static readonly string[] SoundFields = ["id", "volume", "pitch", "seed"];

    // The capture's players: new UUID(0, 1) and new UUID(0, 2).
    private static readonly Guid PlayerUuid = new("00000000-0000-0000-0000-000000000001");
    private static readonly Guid SecondPlayerUuid = new("00000000-0000-0000-0000-000000000002");

    // The effects a scenario gives or an axolotl grants, by Obsidian's effect ids.
    private static readonly Dictionary<string, int> EffectIds = new()
    {
        ["minecraft:mining_fatigue"] = (int)PotionEffect.MiningFatigue - 1,
        ["minecraft:regeneration"] = (int)PotionEffect.Regeneration - 1,
    };

    /// <summary>
    /// Where a mob was before its tick, where its sounds come from, and after it, where its swim sounds do.
    /// </summary>
    private readonly record struct Hearing(VectorD Before, VectorD After);

    /// <summary>A known gap the comparison leaves out, with the entry that describes it.</summary>
    private sealed record Exclusion(string Name, string Gap);

    // Vanilla's Entity.move plays a step sound per block walked, which Obsidian doesn't play. The capture names the
    // sound seed draws made within a step sound, heard or not; the replay drops them and the step sounds the player
    // heard from vanilla's row, and skips the same draws at the same points in Obsidian's sound stream, so the seeds of
    // the sounds around them stay comparable.
    private static readonly Exclusion StepSounds = new("step sounds", "docs/known-gaps/mob-step-sounds.md");

    // Vanilla sends a mob's sound to the players within 16 blocks (more for a louder sound); Obsidian sends it to
    // every player in entity broadcast range. The replay keeps only the sounds of Obsidian's mobs that vanilla's
    // rule would let the player hear, from where each mob was as the tick began.
    private static readonly Exclusion SoundRange = new("mob sound range", "docs/known-gaps/camels.md");

    // A vanilla mob turns to the dying pose as it dies; Obsidian's keeps its pose. The pose of an actor dead in both is
    // left out.
    private static readonly Exclusion DyingPose = new("dying pose", "docs/known-gaps/zoglins.md");

    // Vanilla plays a dying mob's death sound before it sends the death event; Obsidian sends the event first. On the
    // tick of an actor's death the two are compared in Obsidian's order.
    private static readonly Exclusion DeathOrder = new("death event before its sound", "docs/known-gaps/creakings.md");

    // Vanilla's fish and drowned finalize from the level's random as they spawn; Obsidian's draw otherwise, so they
    // spawn from a random of their own here, the replay takes vanilla's draws from the level's, and their own randoms
    // start where vanilla's constructors leave them. Another axolotl's are compared.
    private static readonly Exclusion ActorSpawnDraws =
        new("fish and drowned spawn draws", "docs/known-gaps/axolotls.md");

    // A vanilla drowned in water makes the sounds named for it; Obsidian's makes those it makes on land.
    private static readonly Exclusion DrownedWaterSounds =
        new("drowned water sounds", "docs/known-gaps/axolotls.md");

    // Obsidian's cod and drowned don't run vanilla's AI, so one with AI swims and walks elsewhere from its first tick
    // (its motion and position at tick 1). The replay moves it along vanilla's rows and lets it bite when vanilla's did; the
    // axolotl's part of the scenario, its bites on it included, is compared.
    private static readonly Exclusion LiveActors = new("live cod and drowned", "docs/known-gaps/axolotls.md");

    // Vanilla rolls a mob's loot from the level's random; Obsidian from another. And vanilla plays no death sound for a
    // kill within the hurt cooldown of an earlier hit, which Obsidian does.
    private static readonly Exclusion PlayerKills =
        new("loot draws and death sound of a mob a player kills", "docs/known-gaps/axolotls.md");

    // Vanilla's getTarget gives none once the target died, while the memory still holds it; Obsidian's target is the
    // memory. The memory itself is compared.
    private static readonly Exclusion DeadTarget = new("dead target", "docs/known-gaps/axolotls.md");

    private static readonly Exclusion[] Exclusions =
    [
        StepSounds,
        SoundRange,
        DyingPose,
        DeathOrder,
        ActorSpawnDraws,
        DrownedWaterSounds,
        LiveActors,
        PlayerKills,
        DeadTarget,
    ];

    [Fact]
    public async Task ReplaysCapturedVanillaAxolotlTicks()
    {
        using var fixture = ReadFixture();
        var root = fixture.RootElement;
        Assert.Equal("26.3", root.GetProperty("version").GetString());
        Assert.Matches("^[0-9A-Fa-f]{64}$", root.GetProperty("jarSha256").GetString()!);

        var scenarios = root.GetProperty("worldMobScenarios");
        Assert.True(scenarios.GetArrayLength() > 0, "The fixture has no world mob scenarios");

        var differing = new List<string>();
        var index = 0;
        foreach (var scenario in scenarios.EnumerateArray())
        {
            // An entry that isn't a scenario, or has no name, is reported by its place, so the others still run.
            JsonElement label = default;
            var named = scenario.ValueKind == JsonValueKind.Object
                && scenario.TryGetProperty("name", out label)
                && label.ValueKind == JsonValueKind.String;
            var name = named ? label.GetString()! : $"scenario {index}";
            index++;

            var differences = new List<string>();
            if (!named)
                differences.Add("the scenario has no name");

            try
            {
                await ReplayAsync(root, scenario, differences);
            }
            catch (Exception exception)
            {
                // A scenario that can't go on fails with what it found so far, and the others still run.
                differences.Add($"stopped by {exception.GetType().Name}: {exception.Message}");
            }

            if (differences.Count == 0)
            {
                output.WriteLine($"MATCH: {name}");
                continue;
            }

            output.WriteLine($"DIFF: {name}; {differences.Count} differences. First: {differences[0]}");
            foreach (var difference in differences.Take(200))
            {
                output.WriteLine(difference);
            }
            differing.Add($"{name} ({differences.Count}, first {differences[0]})");
        }

        var excluded = Exclusions.Select(exclusion => $"{exclusion.Name} ({exclusion.Gap})");
        output.WriteLine($"Excluded: {string.Join("; ", excluded)}");
        Assert.True(differing.Count == 0, $"Scenarios differing from vanilla: {string.Join("; ", differing)}");
    }

    private static async Task ReplayAsync(JsonElement root, JsonElement input, List<string> differences)
    {
        var ticks = input.GetProperty("ticks").GetInt32();
        Assert.Equal(ticks, input.GetProperty("observations").GetArrayLength());

        await using var context = TestServerFactory.CreateServer($"axolotl-ticks-{Guid.NewGuid():N}");
        var run = new ScenarioRun(context, root, input, differences);
        run.Spawn();
        for (var tick = 1; tick <= ticks; tick++)
        {
            await run.TickAsync(tick);
        }
    }

    /// <summary>One scenario's level, its mobs and players, and the random streams the rows compare.</summary>
    private sealed class ScenarioRun(
        RealServerContext context,
        JsonElement root,
        JsonElement input,
        List<string> differences)
    {
        private readonly World world = context.World;
        private readonly long start = root.GetProperty("startGameTime").GetInt64();
        private readonly TickRandom random = new(input.GetProperty("seed").GetInt64());
        private readonly TickRandom levelRandom = new(input.GetProperty("levelSeed").GetInt64());
        private readonly SoundRandom soundRandom = new(root.GetProperty("soundSeed").GetInt64());
        private readonly Dictionary<IEntity, int> vanillaIds = new(ReferenceEqualityComparer.Instance);
        private readonly List<Mob> actors = [];
        private readonly List<TickRandom> actorRandoms = [];

        // The fish and drowned with AI (the live actors exclusion).
        private readonly HashSet<IEntity> puppets = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<IEntity> known = new(ReferenceEqualityComparer.Instance);

        // The level's tick list: the order the mobs joined it. A reloaded one leaves it and its replacement joins at
        // the end, as the capture's discard and addFreshEntity move it.
        private readonly List<Mob> order = [];

        // The first player, whose packets the rows record, and the second when the scenario has one.
        private readonly List<Obsidian.Entities.Player> players = [];
        private Axolotl axolotl = null!;
        private List<TickRandom> gates = [];

        private TestClient Client => Assert.IsType<TestClient>(this.players[0].Client);

        // Spawns the axolotl as /summon does, through the level's spawn path, which builds its brain (drawing its
        // sensor delays from the mob's random) and finalizes it from the level's random. Vanilla's constructor also
        // draws the UUID and the starting yaw from the mob's random; Obsidian draws neither from it
        // (docs/known-gaps/mob-brains.md), so the replay takes those draws itself.
        public void Spawn()
        {
            PrepareArena(this.world, input);
            this.world.LevelData.GameTime = this.start;
            this.world.GrowthRandom = this.levelRandom;

            this.axolotl = (Axolotl)Create(
                this.world,
                input,
                root.GetProperty("entityId").GetInt32(),
                this.random);
            Assert.True(this.world.TrySpawnEntity(this.axolotl));
            Compare(input.GetProperty("constructionDraws"), Draws(this.random), "construction draws", differences);
            GiveAge(this.axolotl, input);
            this.gates = SeedGates(this.axolotl, this.GateSeed);
            this.Join(this.axolotl);

            // The other mobs are built and spawned after the axolotl, so their spawn draws follow its own.
            foreach (var spec in input.GetProperty("actors").EnumerateArray())
            {
                this.SpawnActor(spec);
            }

            this.TakeActorSpawnDraws();
            Compare(input.GetProperty("spawnDraws"), Draws(this.levelRandom), "spawn draws", differences);

            var player = AddPlayer(
                context,
                "tick-player",
                PlayerUuid,
                root.GetProperty("playerId").GetInt32(),
                input.GetProperty("playerPosition"));
            this.players.Add(player);
            if (input.TryGetProperty("secondPlayer", out var second))
            {
                var other = AddPlayer(
                    context,
                    "second-player",
                    SecondPlayerUuid,
                    second.GetProperty("id").GetInt32(),
                    second.GetProperty("position"));
                Place(other, second);
                this.players.Add(other);
            }

            this.world.SoundSeedRandom = this.soundRandom;
        }

        private long GateSeed => input.GetProperty("gateSeed").GetInt64();

        private void Join(Mob mob)
        {
            this.known.Add(mob);
            this.order.Add(mob);
        }

        // The actor spawn draws exclusion: puts a fish's or drowned's random where vanilla's construction leaves it,
        // after the UUID and yaw and, for a drowned, the seven draws a zombie's constructor takes.
        private static void RestartRandom(Mob actor, TickRandom random, long seed)
        {
            random.SetSeed(seed);
            TakeUuidAndYawDraws(random);
            for (var draw = 0; actor is Drowned && draw < 7; draw++)
            {
                random.Next(32);
            }
        }

        // The actor spawn draws exclusion: takes the draws vanilla's fish or drowned made as they spawned.
        private void TakeActorSpawnDraws()
        {
            if (this.actors.All(actor => actor is Axolotl))
                return;

            foreach (var draw in input.GetProperty("spawnDraws").EnumerateArray().Skip(this.levelRandom.Draws.Count))
            {
                this.levelRandom.Next(draw[0].GetInt32());
            }
        }

        // A mob without AI loses it after its spawn, as the capture's does.
        private void SpawnActor(JsonElement spec)
        {
            var actorRandom = new TickRandom(spec.GetProperty("seed").GetInt64());
            var actor = Create(this.world, spec, spec.GetProperty("id").GetInt32(), actorRandom);
            this.world.GrowthRandom = actor is Axolotl ? this.levelRandom : new TickRandom(0);
            Assert.True(this.world.TrySpawnEntity(actor));
            this.world.GrowthRandom = this.levelRandom;
            if (actor is not Axolotl)
                RestartRandom(actor, actorRandom, spec.GetProperty("seed").GetInt64());
            if (actor is Drowned drowned)
                drowned.IsBaby = false;
            GiveAge(actor, spec);
            var puppet = !spec.GetProperty("noAi").GetBoolean() && actor is not Axolotl;
            if (puppet)
                this.puppets.Add(actor);
            if (puppet || spec.GetProperty("noAi").GetBoolean())
                actor.AiEnabled = false;

            SeedGates(actor, spec.GetProperty("gateSeed").GetInt64());
            this.actors.Add(actor);
            this.actorRandoms.Add(actorRandom);
            this.Join(actor);
        }

        public async Task TickAsync(int tick)
        {
            var expected = JsonNode.Parse(input.GetProperty("observations")[tick - 1].GetRawText())!.AsObject();

            // Checked before an exclusion reads or drops a field. A row missing one isn't compared, but its tick runs.
            var missing = MissingFields(expected, this.players.Count, this.actors.Count);
            differences.AddRange(missing.Select(field => $"tick {tick}.{field}: the capture doesn't record it"));
            var complete = missing.Count == 0;
            this.StartTick(tick, complete ? DropStepSounds(expected) : []);
            foreach (var action in input.GetProperty("actions").EnumerateArray())
            {
                if (action.GetProperty("tick").GetInt32() != tick)
                    continue;

                if (action.GetProperty("kind").GetString() == "reload")
                    await this.ReloadAsync(expected, $"tick {tick}");
                else
                    await this.ActAsync(action);
            }

            // The draws the actions took, before the level ticks the mob.
            var actionDraws = this.random.Draws.Count;

            // Where each mob and the first player are as the tick begins, which the sound range exclusion hears from.
            var heardFrom = this.order.ToDictionary(
                mob => mob.EntityId,
                mob => new Hearing(mob.Position, mob.Position));
            var listener = this.players[0].Position;
            foreach (var mob in (List<Mob>)[.. this.order])
            {
                if (this.puppets.Contains(mob))
                    await this.TickPuppetAsync(mob, expected, tick);
                else if (!mob.IsRemoved)
                    await mob.TickAsync();
                heardFrom[mob.EntityId] = heardFrom[mob.EntityId] with { After = mob.Position };
            }

            // A step sound vanilla played after Obsidian's last draw of the tick is skipped now.
            this.soundRandom.FinishTick();

            var actual = this.Observe(tick, expected, heardFrom, listener);
            actual["actionDraws"] = actionDraws;
            if (!complete)
                return;

            this.DropDeadActorState(expected);
            this.TakeLootDraws(expected, actual);
            this.DropDrownedState(expected, actual);
            this.DropPuppetState(expected, actual);
            Compare(
                JsonSerializer.SerializeToElement(expected),
                JsonSerializer.SerializeToElement(actual),
                $"tick {tick}",
                differences);
        }

        private void StartTick(int tick, List<int> stepDraws)
        {
            this.random.Draws.Clear();
            this.levelRandom.Draws.Clear();
            this.soundRandom.StartTick(stepDraws);
            foreach (var gate in this.gates)
            {
                gate.Draws.Clear();
            }

            this.Client.ClearPackets();
            this.world.LevelData.GameTime = this.start + tick;
        }

        private async ValueTask ActAsync(JsonElement action)
        {
            var player = this.players[action.TryGetProperty("player", out var chosen) ? chosen.GetInt32() : 0];
            var actor = action.TryGetProperty("actor", out var which) ? this.actors[which.GetInt32()] : null;
            var kind = action.GetProperty("kind").GetString();
            switch (kind)
            {
                case "place":
                    Place(player, action);
                    break;
                case "mob_health":
                    (actor ?? this.axolotl).Health = action.GetProperty("health").GetSingle();
                    break;
                case "mob_air":
                    this.axolotl.Air = action.GetProperty("air").GetInt16();
                    break;
                case "mob_hurt":
                    IEntity? attacker = actor;
                    if (action.TryGetProperty("player", out _))
                        attacker = player;
                    await HurtAsync(this.axolotl, attacker, action.GetProperty("amount").GetSingle());
                    break;
                case "actor_hurt":
                    // The overlapping kill exclusion.
                    actor!.Silent = actor.HurtCooldown > 10;
                    await HurtAsync(actor, player, action.GetProperty("amount").GetSingle());
                    actor.Silent = false;
                    break;
                case "actor_place":
                    actor!.Position = ReadVector(action.GetProperty("position"));
                    break;
                case "player_hold":
                    Hold(player, ItemsRegistry.GetSingleItem(action.GetProperty("item").GetString()!));
                    break;
                case "empty_hand":
                    Hold(player, ItemStack.Air);
                    break;
                case "player_effect":
                    player.AddPotionEffect(
                        EffectIds[action.GetProperty("effect").GetString()!],
                        action.GetProperty("duration").GetInt32(),
                        action.GetProperty("amplifier").GetInt32());
                    break;
                case "love":
                    // Vanilla's setInLove: 600 ticks in love, and the hearts show.
                    foreach (var animal in this.order.OfType<Animal>())
                    {
                        animal.LoveTicks = 600;
                        animal.SendEntityEvent(18);
                    }
                    break;
                default:
                    throw new InvalidDataException($"Unknown captured tick action {kind}");
            }
        }

        // A hit by an entity, or generic damage without one.
        private static async ValueTask HurtAsync(Mob mob, IEntity? attacker, float amount)
        {
            if (attacker is null)
                await mob.DamageCombatAsync(mob, amount, CombatDamageKind.Generic);
            else
                await mob.DamageCombatAsync(attacker, amount, CombatDamageKind.Melee);
        }

        private static void Hold(Obsidian.Entities.Player player, ItemStack item) =>
            player.Inventory.SetItem(player.CurrentHeldItemSlot, item);

        // Moves and turns a player to an action's or a spec's position, yaw and pitch, each kept when it's absent.
        private static void Place(Obsidian.Entities.Player player, JsonElement spec)
        {
            if (spec.TryGetProperty("position", out var position))
                player.Position = ReadVector(position);

            if (spec.TryGetProperty("yaw", out var yaw))
                player.Yaw = yaw.GetSingle();

            if (spec.TryGetProperty("pitch", out var pitch))
                player.Pitch = pitch.GetSingle();
        }

        // A reload as the capture makes one, through the server's entity save and load: the axolotl is saved whole and
        // its Brain compound compared with vanilla's. A new axolotl, given the scenario's random before it loads as the
        // capture gives vanilla's, loads the save, which builds its brain again (drawing the sensor delays) and loads
        // the saved memories; its own save's Brain compound is compared with vanilla's, and it takes the old axolotl's
        // id and place in the level as a chunk load spawns it.
        private async Task ReloadAsync(JsonObject expected, string field)
        {
            var tag = Assert.IsType<NbtCompound>(EntityNbt.Save(this.axolotl));
            this.CompareSaved(expected, "saved", Assert.IsType<NbtCompound>(tag["Brain"]), field);

            var fresh = Assert.IsType<Axolotl>(EntitySpawner.Create(EntityType.Axolotl, this.world));
            fresh.Type = EntityType.Axolotl;
            ((MobRandom)fresh.Random).UseSource(this.random);
            Assert.Same(fresh, EntityNbt.Restore(fresh, tag));
            fresh.EntityId = this.axolotl.EntityId;
            var freshTag = EntityNbt.Save(fresh)!;
            this.CompareSaved(expected, "loaded", Assert.IsType<NbtCompound>(freshTag["Brain"]), field);

            await this.axolotl.RemoveAsync();
            Assert.True(this.world.TrySpawnEntity(fresh));
            this.order.Remove(this.axolotl);
            this.known.Remove(this.axolotl);
            this.Join(fresh);
            this.axolotl = fresh;
            this.gates = SeedGates(fresh, this.GateSeed);
        }

        // A Brain compound saved on a reload, compared with vanilla's in the row as parsed NBT.
        private void CompareSaved(JsonObject expected, string key, NbtCompound saved, string field)
        {
            var vanilla = expected[key]?.GetValue<string>();
            expected.Remove(key);
            if (vanilla is null)
            {
                differences.Add($"{field}.{key}: Obsidian reloaded, vanilla didn't");
                return;
            }

            CompareNbt(ParseSaved(vanilla), saved, $"{field}.{key}", differences);
        }

        // A child bred this tick joins the actors, seeded and with a brain built as the capture builds them; it keeps
        // vanilla's id in the rows.
        private JsonArray AdoptBorn(JsonArray expectedBorn)
        {
            var born = new JsonArray();
            foreach (var entity in this.world.GetEntitiesInRange(VectorD.Zero, 200))
            {
                if (entity is not Axolotl child || this.known.Contains(child))
                    continue;

                var childRandom = new TickRandom(input.GetProperty("childSeed").GetInt64());
                ((MobRandom)child.Random).UseSource(childRandom);
                child.MemoryStore = new MobMemories(child);
                child.Brain = AxolotlAi.CreateBrain(child);
                SeedGates(child, input.GetProperty("childGateSeed").GetInt64());
                this.actors.Add(child);
                this.actorRandoms.Add(childRandom);
                this.Join(child);
                var id = born.Count < expectedBorn.Count ? expectedBorn[born.Count]!.GetValue<int>() : child.EntityId;
                this.vanillaIds[child] = id;
                born.Add(id);
            }
            return born;
        }

        // The live actors exclusion: a puppet's tick runs without AI or sounds of its own, then it bites if vanilla's
        // row shows a hit on the axolotl since the axolotl's turn, and goes where vanilla's row has it. The bite takes
        // what the axolotl's health fell by between vanilla's rows, as nothing else changes it on the captured bite's
        // tick. The sound draws left in vanilla's row are the puppet's own, as it ticks after the axolotl.
        private async Task TickPuppetAsync(Mob puppet, JsonObject expected, int tick)
        {
            if (!puppet.IsRemoved)
            {
                puppet.Silent = true;
                await puppet.TickAsync();
                puppet.Silent = false;
            }

            var row = expected["axolotl"]!;
            var bitten = row["damageCooldown"]!.GetValue<int>() == 20 && this.axolotl.HurtCooldown < 20;
            if (bitten)
            {
                var healthBefore = input.GetProperty("observations")[tick - 2].GetProperty("health").GetSingle();
                await HurtAsync(this.axolotl, puppet, healthBefore - expected["health"]!.GetValue<float>());
            }

            var index = this.actors.IndexOf(puppet);
            puppet.Position = ReadVector(expected["actors"]![index]!["position"]!);
            puppet.Motion = ReadVector(row["actors"]![index]!["motion"]!);
            while (this.soundRandom.Draws.Count < expected["soundRandomDraws"]!.AsArray().Count)
            {
                this.soundRandom.Next(32);
            }
        }

        private void DropPuppetState(JsonObject expected, JsonObject actual)
        {
            foreach (var puppet in this.puppets.Cast<Mob>())
            {
                var index = this.actors.IndexOf(puppet);
                foreach (var row in (JsonObject[])[expected, actual])
                {
                    foreach (var field in (string[])["position", "pose", "nextRandom"])
                    {
                        row["actors"]![index]!.AsObject().Remove(field);
                    }

                    foreach (var field in (string[])["inWater", "yaw", "motion", "target"])
                    {
                        row["axolotl"]!["actors"]![index]!.AsObject().Remove(field);
                    }
                }

                // Its target follows whether it may attack the axolotl, which is the axolotl's own rule.
                if (expected["axolotl"]!["playingDead"]!.GetValue<bool>() && puppet.IsValidTarget(this.axolotl))
                    differences.Add($"tick {expected["tick"]}: a drowned may attack the axolotl as it plays dead");
            }

            if (this.puppets.Count == 0)
                return;

            // A puppet's cry when it's hit is pitched by its own random.
            foreach (var row in (JsonObject[])[expected, actual])
            {
                foreach (var sound in row["sounds"]!.AsArray())
                {
                    if (!sound!["id"]!.GetValue<string>().Contains("entity.axolotl."))
                        sound.AsObject().Remove("pitch");
                }
            }

            RemoveOwnSounds(expected["sounds"]!.AsArray(), sound => sound["id"]!.GetValue<string>());
            RemoveOwnSounds(expected["axolotl"]!["broadcastOrder"]!.AsArray(), sound => sound.GetValue<string>());
        }

        // The sounds a cod or drowned makes by itself.
        private static void RemoveOwnSounds(JsonArray sounds, Func<JsonNode, string> idOf)
        {
            for (var index = sounds.Count - 1; index >= 0; index--)
            {
                var id = idOf(sounds[index]!);
                var own = id.Contains("entity.cod.") || id.Contains("entity.fish.") || id.Contains("entity.drowned.");
                if (own && !id.Contains(".hurt") && !id.Contains(".death"))
                    sounds.RemoveAt(index);
            }
        }

        // The drowned water sounds and actor spawn draws exclusions: vanilla's drowned sounds by Obsidian's names, and
        // no drowned's motion, which its hidden knockback resistance scales.
        private void DropDrownedState(JsonObject expected, JsonObject actual)
        {
            foreach (var sound in expected["sounds"]!.AsArray())
            {
                sound!["id"] = LandSound(sound["id"]!.GetValue<string>());
            }

            var order = expected["axolotl"]!["broadcastOrder"]!.AsArray();
            for (var index = 0; index < order.Count; index++)
            {
                order[index] = LandSound(order[index]!.GetValue<string>());
            }

            for (var index = 0; index < this.actors.Count; index++)
            {
                if (this.actors[index] is not Drowned)
                    continue;

                expected["axolotl"]!["actors"]![index]!.AsObject().Remove("motion");
                actual["axolotl"]!["actors"]![index]!.AsObject().Remove("motion");
            }
        }

        private static string LandSound(string id) =>
            id.Contains("entity.drowned.") && id.EndsWith("_water") ? id[..^"_water".Length] : id;

        // The actor loot draws exclusion: on the tick a player kills a drowned, takes the draws its loot made.
        private void TakeLootDraws(JsonObject expected, JsonObject actual)
        {
            var killed = input.GetProperty("actions").EnumerateArray().Any(action =>
                action.GetProperty("kind").GetString() == "actor_hurt"
                && action.GetProperty("tick").GetInt32() == expected["tick"]!.GetValue<int>()
                && this.actors[action.GetProperty("actor").GetInt32()].Health <= 0);
            if (!killed)
                return;

            foreach (var draw in expected["levelDraws"]!.AsArray().Skip(this.levelRandom.Draws.Count))
            {
                this.levelRandom.Next(draw![0]!.GetValue<int>());
            }

            actual["levelDraws"] = Draws(this.levelRandom);
            actual["nextLevel"] = this.levelRandom.Peek();
        }

        // The dying pose and death order exclusions, for actors dead in both.
        private void DropDeadActorState(JsonObject expected)
        {
            var rows = expected["actors"]!.AsArray();
            for (var index = 0; index < rows.Count && index < this.actors.Count; index++)
            {
                var row = rows[index]!.AsObject();
                var actor = this.actors[index];
                if (row["pose"]!.GetValue<string>() == "DYING" && actor.Health <= 0)
                {
                    row["pose"] = actor.Pose.ToString().ToUpperInvariant();
                    row["nextRandom"] = this.actorRandoms[index].Peek();
                }
            }

            var order = expected["axolotl"]!["broadcastOrder"]!.AsArray();
            for (var index = 1; index < order.Count; index++)
            {
                var sound = order[index - 1]!.GetValue<string>();
                if (order[index]!.GetValue<string>() != "event:3" || !sound.Contains(".death"))
                    continue;

                order[index - 1] = "event:3";
                order[index] = sound;
            }
        }

        private JsonObject Observe(
            int tick,
            JsonObject expected,
            Dictionary<int, Hearing> heardFrom,
            VectorD listener)
        {
            var born = this.AdoptBorn(expected["born"]!.AsArray());
            var player = this.players[0];
            var events = this.Events();
            var actual = ObserveMob(this.axolotl, player, this.vanillaIds);
            actual["axolotl"] = this.ObserveAxolotl(heardFrom, listener);
            actual["actors"] = ObserveActors(this.actors, this.actorRandoms, this.vanillaIds);
            actual["tick"] = tick;
            actual["randomDraws"] = Draws(this.random);
            actual["nextRandom"] = this.random.Peek();
            actual["levelDraws"] = Draws(this.levelRandom);
            actual["nextLevel"] = this.levelRandom.Peek();
            actual["gates"] = new JsonArray([.. this.gates.Select(gate => (JsonNode)new JsonObject
            {
                ["draws"] = Draws(gate),
                ["next"] = gate.Peek()
            })]);
            actual["soundRandomDraws"] = new JsonArray([.. this.soundRandom.Draws
                .Select(draw => (JsonNode)new JsonArray(draw[0], draw[1]))]);
            actual["sounds"] = Sounds(this.Client, heardFrom, listener);
            actual["born"] = born;
            actual["events"] = events;
            actual["playerPosition"] = Vector(player.Position);
            return actual;
        }

        private JsonObject ObserveAxolotl(Dictionary<int, Hearing> heardFrom, VectorD listener) => new()
        {
            ["playingDead"] = this.axolotl.PlayingDead,
            ["air"] = this.axolotl.Air,
            ["inWater"] = this.axolotl.TouchingWater,
            ["variant"] = this.axolotl.Variant,
            ["age"] = this.axolotl.Age,
            ["inLove"] = this.axolotl.LoveTicks,
            ["deathTime"] = this.axolotl.DeathTicks,
            ["removed"] = this.axolotl.IsRemoved,
            ["input"] = Vector(this.axolotl.MoveControl.Input),
            ["speed"] = this.axolotl.MoveControl.Speed,
            ["damageCooldown"] = this.axolotl.HurtCooldown,
            ["swingTicks"] = this.SwingTicks(),
            ["activities"] = new JsonArray([.. ActiveActivities(this.axolotl)]),
            ["effects"] = Effects(this.axolotl),
            ["actors"] = new JsonArray([.. this.actors.Select(actor => (JsonNode)this.ObserveActorState(actor))]),
            ["players"] = new JsonArray([.. this.players.Select(player => (JsonNode)new JsonObject
            {
                ["id"] = player.EntityId,
                ["position"] = Vector(player.Position),
                ["health"] = player.Health,
                ["effects"] = Effects(player)
            })]),
            ["broadcastOrder"] = BroadcastOrder(this.Client, heardFrom, listener)
        };

        private JsonObject ObserveActorState(Mob actor) => new()
        {
            ["id"] = Id(actor, this.vanillaIds),
            ["alive"] = actor.Alive && !actor.IsRemoved,
            ["health"] = actor.Health,
            ["inWater"] = actor is Axolotl other ? other.TouchingWater : actor.InWater,
            ["yaw"] = actor.Yaw,
            ["motion"] = Vector(actor.Motion),
            ["target"] = actor.Target is ILiving target ? Id(target, this.vanillaIds) : null
        };

        // How long the swing has run, or null without one: vanilla ends a swing two ticks past its duration.
        private JsonNode? SwingTicks()
        {
            var swingStart = this.axolotl.SwingStart;
            var elapsed = this.world.LevelData.GameTime - swingStart;
            var swinging = swingStart >= 0 && elapsed <= this.axolotl.SwingDurationTicks + 1;
            return swinging ? JsonValue.Create(elapsed) : null;
        }

        // The entity events the first player received this tick.
        private JsonArray Events() => new([.. this.Client.SentPackets
            .OfType<EntityEventPacket>()
            .Select(packet => (JsonNode)new JsonArray(packet.EntityId, (int)packet.Event))]);
    }

    // The active activities' names, the core one included, in order.
    private static IEnumerable<JsonNode> ActiveActivities(Mob mob)
    {
        if (mob.Brain is not MobBrain { Activity: BrainActivity activity } brain)
            return [];

        string[] names = [activity.Name, BrainActivity.Core.Name];
        return names.Order(StringComparer.Ordinal).Select(name => (JsonNode)name);
    }

    // The entity's effects as [id, duration, amplifier], by id.
    private static JsonArray Effects(Living entity)
    {
        var effects = new JsonArray();
        foreach (var (name, id) in EffectIds.OrderBy(effect => effect.Key, StringComparer.Ordinal))
        {
            if (entity.ActivePotionEffects.TryGetValue(id, out var active))
                effects.Add(new JsonArray(name, active.CurrentDuration, active.EffectData.Amplifier));
        }

        return effects;
    }

    // Each actor's position, age, pose and random continuation, as the capture's rows hold them.
    private static JsonArray ObserveActors(
        List<Mob> actors,
        List<TickRandom> randoms,
        Dictionary<IEntity, int> ids)
    {
        var rows = new JsonArray();
        for (var index = 0; index < actors.Count; index++)
        {
            var actor = actors[index];
            var row = new JsonObject
            {
                ["id"] = Id(actor, ids),
                ["removed"] = actor.IsRemoved,
                ["position"] = Vector(actor.Position)
            };

            // Only an ageable actor has an age.
            if (actor is AgeableMob ageable)
                row["age"] = ageable.Age;

            row["pose"] = actor.Pose.ToString().ToUpperInvariant();
            row["nextRandom"] = randoms[index].Peek();
            rows.Add(row);
        }
        return rows;
    }

    // The sounds and entity events the first player was sent this tick, in the order they were sent, with the sound
    // range exclusion's rule.
    private static JsonArray BroadcastOrder(
        TestClient client,
        Dictionary<int, Hearing> heardFrom,
        VectorD listener)
    {
        var order = new JsonArray();
        foreach (var packet in client.SentPackets)
        {
            if (packet is EntityEventPacket sent)
                order.Add($"event:{(int)sent.Event}");
            else if (HeardSound(packet, heardFrom, listener) is JsonObject sound)
                order.Add($"sound:{sound["id"]}");
        }
        return order;
    }

    // Builds the axolotl or an actor as the capture does, before it spawns: the seeded random, the constructor's UUID
    // and yaw draws, and the capture's placement.
    private static Mob Create(World world, JsonElement spec, int id, TickRandom random)
    {
        var type = spec.GetProperty("mob").GetString() switch
        {
            "axolotl" => EntityType.Axolotl,
            "tropical_fish" => EntityType.TropicalFish,
            "cod" => EntityType.Cod,
            "drowned" => EntityType.Drowned,
            var other => throw new InvalidDataException($"Unknown captured mob {other}")
        };
        var mob = Assert.IsAssignableFrom<Mob>(EntitySpawner.CreateMob(world, type));
        mob.EntityId = id;
        ((MobRandom)mob.Random).UseSource(random);
        TakeUuidAndYawDraws(random);
        mob.Position = ReadVector(spec.GetProperty("position"));
        mob.Yaw = 0;
        mob.Pitch = 0;
        mob.LookControl.SnapHeadYaw(0);
        mob.MovementFlags |= MovementFlags.OnGround;
        mob.PersistenceRequired = true;
        return mob;
    }

    // A baby's age, after its spawn.
    private static void GiveAge(Mob mob, JsonElement spec)
    {
        if (spec.TryGetProperty("baby", out var baby) && baby.GetBoolean())
            ((AgeableMob)mob).IsBaby = true;
    }

    // Each gate's random, in the brain's order (priority, activity, insertion), seeded from seed up.
    private static List<TickRandom> SeedGates(Mob mob, long seed)
    {
        var randoms = new List<TickRandom>();
        if (mob.Brain is null)
            return randoms;

        foreach (var behavior in mob.Brain.Behaviors())
        {
            if (behavior is not GateBehavior gate)
                continue;

            var gateRandom = new TickRandom(seed + randoms.Count);
            gate.Random = gateRandom;
            randoms.Add(gateRandom);
        }
        return randoms;
    }

    // Entity's UUID (Mth.createInsecureUUID: two longs of two 32-bit draws each), then the starting yaw (one float,
    // 24 bits).
    private static void TakeUuidAndYawDraws(TickRandom random)
    {
        for (var draw = 0; draw < 4; draw++)
        {
            random.Next(32);
        }
        random.Next(24);
    }

    // The capture's arena: sandstone below y 60, a sand floor at y 60 and air above, 49 blocks across, and the
    // scenario's fills.
    private static void PrepareArena(World world, JsonElement input)
    {
        for (var x = -2; x <= 2; x++)
        {
            for (var z = -2; z <= 2; z++)
            {
                var chunk = new Chunk(x, z);
                chunk.SetChunkStatus(ChunkGenStage.full);
                world.LoadRegionByChunk(x, z).SetChunk(chunk);
            }
        }

        for (var x = -24; x <= 24; x++)
        {
            for (var z = -24; z <= 24; z++)
            {
                var chunk = world.GetLoadedChunk(x >> 4, z >> 4)!;
                for (var y = 56; y <= 90; y++)
                {
                    var block = BlocksRegistry.Air;
                    if (y < 60)
                        block = BlocksRegistry.Sandstone;
                    else if (y == 60)
                        block = BlocksRegistry.Sand;
                    chunk.SetBlock(x, y, z, block);
                    chunk.SetLightLevel(x, y, z, LightType.Sky, 15);
                }
            }
        }

        if (input.TryGetProperty("fills", out var fills))
        {
            foreach (var fill in fills.EnumerateArray())
            {
                Fill(world, fill);
            }
        }

        world.DayTime = 18000;
        world.LevelData.Difficulty = Difficulty.Easy;
    }

    // A box of one block's default state, between two opposite corners in either order, as the capture tool fills it.
    private static void Fill(World world, JsonElement fill)
    {
        var block = BlocksRegistry.Get(fill.GetProperty("block").GetString()!);
        var from = ReadBlock(fill.GetProperty("from"));
        var to = ReadBlock(fill.GetProperty("to"));
        for (var x = Math.Min(from.X, to.X); x <= Math.Max(from.X, to.X); x++)
        {
            for (var y = Math.Min(from.Y, to.Y); y <= Math.Max(from.Y, to.Y); y++)
            {
                for (var z = Math.Min(from.Z, to.Z); z <= Math.Max(from.Z, to.Z); z++)
                {
                    world.GetLoadedChunk(x >> 4, z >> 4)!.SetBlock(x, y, z, block);
                }
            }
        }
    }

    private static Obsidian.Entities.Player AddPlayer(
        RealServerContext context,
        string name,
        Guid uuid,
        int id,
        JsonElement position)
    {
        var player = TestServerFactory.CreateConnectedPlayer(
            context.Server,
            context.World,
            name,
            ReadVector(position),
            uuid);
        player.EntityId = id;
        player.GameMode = GameMode.Survival;
        player.Health = 20;
        player.Yaw = 0;
        player.Pitch = 0;
        Assert.True(context.Server.AddPlayer(player));
        Assert.True(context.World.TryAddPlayer(player));
        return player;
    }

    private static JsonObject ObserveMob(Mob mob, Obsidian.Entities.Player player, Dictionary<IEntity, int> ids)
    {
        var path = mob.NavigationBackend.CurrentPath;
        var wantedMove = mob.MoveControl.WantedPosition;
        var wantedLook = mob.LookControl.WantedPosition;
        var targetCell = mob.NavigationBackend.TargetCell;
        return new JsonObject
        {
            ["goals"] = Goals(mob.ActionGoals),
            ["targetGoals"] = Goals(mob.TargetGoals),
            // The dead target exclusion: vanilla's getTarget gives no target that died.
            ["target"] = mob.Target is ILiving { Health: > 0 } target ? Id(target, ids) : null,
            ["navigation"] = new JsonObject
            {
                ["nodes"] = path is null
                    ? null
                    : new JsonArray([.. path.Nodes.Select(node => (JsonNode)Vector(node.Floor()))]),
                ["next"] = path is null ? null : mob.NavigationBackend.NextNodeIndex,
                ["reached"] = path?.ReachedTarget,
                ["done"] = !mob.NavigationBackend.IsNavigating,
                ["target"] = targetCell is Vector cell ? Vector((VectorD)cell) : null
            },
            ["move"] = new JsonObject
            {
                ["operation"] = OperationName(mob.MoveControl.CurrentOperation),
                ["wanted"] = wantedMove is VectorD move ? Vector(move) : null,
                ["speed"] = mob.MoveControl.SpeedModifier
            },
            ["look"] = new JsonObject
            {
                ["wanted"] = wantedLook is VectorD look ? Vector(look) : null,
                ["yawSpeed"] = mob.LookControl.YawSpeed,
                ["pitchSpeed"] = mob.LookControl.PitchSpeed
            },
            ["jumpRequested"] = mob.JumpControl.Requested,
            ["jumping"] = mob.JumpControl.Jumping,
            ["position"] = Vector(mob.Position),
            ["motion"] = Vector(mob.Motion),
            ["rotation"] = new JsonArray((double)mob.Yaw, (double)mob.Pitch, (double)mob.LookControl.HeadYaw),
            ["bodyYaw"] = mob.LookControl.BodyYaw,
            ["onGround"] = mob.MovementFlags.HasFlag(MovementFlags.OnGround),
            ["ai"] = mob.AiEnabled,
            ["controller"] = mob.ControllingPassenger?.EntityId,
            ["passengers"] = mob.Passengers.Count,
            ["ambientTime"] = mob.AmbientSoundTime,
            ["health"] = mob.Health,
            ["playerHealth"] = player.Health,
            ["arrows"] = 0,
            ["meleePathDelay"] = null,
            ["stillTimeout"] = null,
            ["brain"] = mob.Brain is MobBrain brain ? ObserveBrain(brain, ids) : null
        };
    }

    private static int Id(IEntity entity, Dictionary<IEntity, int> ids) =>
        ids.TryGetValue(entity, out var id) ? id : entity.EntityId;

    private static JsonObject ObserveBrain(MobBrain brain, Dictionary<IEntity, int> ids)
    {
        var running = new JsonArray();
        foreach (var (priority, activity, index) in brain.RunningSlots())
        {
            running.Add($"{priority}:{activity.Name}:{index}");
        }

        var memories = new JsonObject();
        foreach (var key in Observed)
        {
            memories[key.Identifier] = Memory(brain.Mob.MemoryStore, key, ids);
        }

        return new JsonObject
        {
            ["activity"] = brain.Activity?.Name,
            ["running"] = running,
            ["memories"] = memories
        };
    }

    // Unregistered is null, registered and empty is "absent", and a value comes with its time to live (null when
    // it never expires).
    private static JsonNode? Memory(MobMemories memories, MemoryKey key, Dictionary<IEntity, int> ids)
    {
        if (!memories.IsRegistered(key))
            return null;

        var value = memories.Peek(key);
        if (value is null)
            return JsonValue.Create("absent");

        return new JsonObject
        {
            ["value"] = MemoryValue(value, ids),
            ["ttl"] = memories.GetTimeToLive(key)
        };
    }

    // The capture's value forms: entities by vanilla id, collections as their elements' forms in order, paths as
    // their nodes' blocks, damage by type, positions as coordinates, and a walk target's with its speed and
    // close-enough distance.
    private static JsonNode MemoryValue(object value, Dictionary<IEntity, int> ids) => value switch
    {
        bool flag => JsonValue.Create(flag),
        int number => JsonValue.Create(number),
        long number => JsonValue.Create(number),
        IEntity entity => JsonValue.Create(Id(entity, ids)),
        MemoryPath path => new JsonArray([.. path.Nodes.Select(node => (JsonNode)Vector((VectorD)node))]),
        ICollection collection => new JsonArray([.. collection.Cast<object>().Select(item => MemoryValue(item, ids))]),
        Obsidian.API.Entities.DamageSource source => JsonValue.Create(source.Type),
        WalkTarget walk => WalkTargetValue(walk),
        PositionTarget target => Vector(AnimalBehaviors.PositionOf(target)),
        _ => throw new InvalidDataException($"Unobserved memory value {value}")
    };

    private static JsonArray WalkTargetValue(WalkTarget walk)
    {
        var position = AnimalBehaviors.PositionOf(walk.Target);
        // The speed is vanilla's float, written as one.
        return new JsonArray(position.X, position.Y, position.Z, walk.Speed, walk.CloseEnoughDistance);
    }

    // Vanilla's MoveControl.Operation names for Obsidian's move control operations.
    private static string OperationName(MoveControl.Operation operation) => operation switch
    {
        MoveControl.Operation.Wait => "WAIT",
        MoveControl.Operation.MoveTo => "MOVE_TO",
        MoveControl.Operation.Strafe => "STRAFE",
        MoveControl.Operation.Jumping => "JUMPING",
        _ => throw new InvalidDataException($"Unknown move control operation {operation}")
    };

    private static JsonArray Goals(GoalSelector selector) => new([.. selector.Entries
        .Where(entry => entry.Running)
        .Select(entry => (JsonNode)JsonValue.Create($"{entry.Priority}:{entry.Goal.GetType().Name}")!)]);

    // The sounds the first player received this tick, with the sound range exclusion's rule.
    private static JsonArray Sounds(TestClient client, Dictionary<int, Hearing> heardFrom, VectorD listener) =>
        new([.. client.SentPackets
            .Select(packet => (JsonNode?)HeardSound(packet, heardFrom, listener))
            .Where(sound => sound is not null)]);

    // The sound a packet plays to the player, or null for another packet or a mob's sound vanilla's range
    // wouldn't let the player hear (the sound range exclusion).
    private static JsonObject? HeardSound(
        IClientboundPacket packet,
        Dictionary<int, Hearing> heardFrom,
        VectorD listener)
    {
        if (packet is SoundPacket at)
            return Sound(at.SoundLocation, at.Volume, at.Pitch, at.Seed);

        if (packet is not SoundEntityPacket carried)
            return null;

        var heard = !heardFrom.TryGetValue(carried.EntityId, out var from)
            || InHearingRange(
                carried.SoundLocation.EndsWith(".swim") ? from.After : from.Before,
                listener,
                carried.Volume);
        return heard ? Sound(carried.SoundLocation, carried.Volume, carried.Pitch, carried.Seed) : null;
    }

    // SoundEvent.getRange: 16 blocks, or 16 times a volume above 1; a player strictly within it hears the sound.
    private static bool InHearingRange(VectorD from, VectorD listener, float volume)
    {
        var range = volume > 1 ? 16.0 * volume : 16.0;
        return (listener - from).MagnitudeSquared() < range * range;
    }

    private static JsonObject Sound(string id, float volume, float pitch, long seed) => new()
    {
        ["id"] = id,
        ["volume"] = volume,
        ["pitch"] = pitch,
        ["seed"] = seed
    };

    private static JsonArray Vector(VectorD position) => new(position.X, position.Y, position.Z);

    private static JsonArray Draws(TickRandom random) =>
        new([.. random.Draws.Select(draw => (JsonNode)new JsonArray(draw.Bits, draw.Value))]);

    private static void Compare(JsonElement expected, JsonArray actual, string field, List<string> differences) =>
        Compare(expected, JsonSerializer.SerializeToElement(actual), field, differences);

    private static void Compare(JsonElement expected, JsonElement actual, string field, List<string> differences)
    {
        if (expected.ValueKind != actual.ValueKind)
        {
            differences.Add($"{field}: vanilla={Format(expected)}, Obsidian={Format(actual)}");
            return;
        }

        if (expected.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in expected.EnumerateObject())
            {
                if (!actual.TryGetProperty(property.Name, out var value))
                {
                    differences.Add($"{field}.{property.Name}: Obsidian doesn't observe it");
                    continue;
                }

                Compare(property.Value, value, $"{field}.{property.Name}", differences);
            }

            // A field Obsidian observes and the capture doesn't hold was dropped from the capture.
            foreach (var property in actual.EnumerateObject())
            {
                if (!expected.TryGetProperty(property.Name, out _))
                    differences.Add($"{field}.{property.Name}: the capture doesn't record it");
            }
            return;
        }

        if (expected.ValueKind == JsonValueKind.Array)
        {
            var common = Math.Min(expected.GetArrayLength(), actual.GetArrayLength());
            for (var index = 0; index < common; index++)
            {
                Compare(expected[index], actual[index], $"{field}[{index}]", differences);
            }

            // Whole unequal arrays, so missing draws, nodes and behaviours are all reviewable.
            if (expected.GetArrayLength() != actual.GetArrayLength())
                differences.Add($"{field}: vanilla={Format(expected)}, Obsidian={Format(actual)}");
            return;
        }

        var equal = expected.ValueKind == JsonValueKind.Number
            ? NumbersEqual(expected, actual)
            : expected.GetRawText() == actual.GetRawText();
        if (!equal)
            differences.Add($"{field}: vanilla={Format(expected)}, Obsidian={Format(actual)}");
    }

    // Integers compare exactly; other numbers as doubles, which every float the rows hold converts to exactly.
    private static bool NumbersEqual(JsonElement expected, JsonElement actual)
    {
        if (expected.TryGetInt64(out var expectedInteger) && actual.TryGetInt64(out var actualInteger))
            return expectedInteger == actualInteger;

        return expected.GetDouble() == actual.GetDouble();
    }

    private static string Format(JsonElement value) => JsonSerializer.Serialize(value);

    // The fields a row should record and doesn't, which the exclusions and the comparison need.
    private static List<string> MissingFields(JsonObject row, int players, int actors)
    {
        var missing = RowFields.Where(field => !Has(row, field.Split('.'))).ToList();
        if (row["brain"] is JsonObject brain && brain["memories"] is JsonObject memories)
        {
            missing.AddRange(Observed
                .Where(key => !memories.ContainsKey(key.Identifier))
                .Select(key => $"brain.memories.{key.Identifier}"));
        }
        else if (Has(row, ["brain", "memories"]))
        {
            // Present but not an object: an exclusion would drop it before the comparison saw it.
            missing.Add("brain.memories (not an object)");
        }

        if (row["axolotl"] is JsonObject axolotl)
        {
            AddMissing(axolotl["players"], PlayerFields, players, "axolotl.players", missing);
            AddMissing(axolotl["actors"], ActorStateFields, actors, "axolotl.actors", missing);
        }

        AddMissing(row["actors"], ActorFields, actors, "actors", missing);

        if (row["gates"] is JsonArray gates)
            AddMissing(gates, ["draws", "next"], "gates", missing);

        if (row["sounds"] is JsonArray sounds)
            AddMissing(sounds, SoundFields, "sounds", missing);

        return missing;
    }

    // As below, for a list that should hold at least count items.
    private static void AddMissing(JsonNode? list, string[] fields, int count, string name, List<string> missing)
    {
        if (list is not JsonArray items)
            return;

        AddMissing(items, fields, name, missing);
        for (var index = items.Count; index < count; index++)
        {
            missing.Add($"{name}[{index}]");
        }
    }

    private static void AddMissing(JsonArray items, string[] fields, string name, List<string> missing)
    {
        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index] as JsonObject;
            missing.AddRange(fields
                .Where(field => item is null || !item.ContainsKey(field))
                .Select(field => $"{name}[{index}].{field}"));
        }
    }

    // Whether the row has the field at the path, null included.
    private static bool Has(JsonObject row, string[] path)
    {
        var parent = row;
        foreach (var name in path[..^1])
        {
            if (parent[name] is not JsonObject child)
                return false;

            parent = child;
        }

        return parent.ContainsKey(path[^1]);
    }

    // The step sounds exclusion: removes the step sounds the player heard from vanilla's row, and the sound seed draws
    // the capture names as a step sound's, and returns where those draws were in the tick's sound stream, in order.
    private static List<int> DropStepSounds(JsonObject expected)
    {
        var sounds = expected["sounds"]!.AsArray();
        for (var index = sounds.Count - 1; index >= 0; index--)
        {
            if (IsStepSound(sounds[index]!["id"]!.GetValue<string>()))
                sounds.RemoveAt(index);
        }

        var draws = expected["soundRandomDraws"]!.AsArray();
        var steps = expected["soundStepDraws"]!.AsArray().Select(index => index!.GetValue<int>()).Order().ToList();
        expected.Remove("soundStepDraws");
        var order = expected["axolotl"]!["broadcastOrder"]!.AsArray();
        for (var index = order.Count - 1; index >= 0; index--)
        {
            if (IsStepSound(order[index]!.GetValue<string>()))
                order.RemoveAt(index);
        }

        for (var index = steps.Count - 1; index >= 0; index--)
        {
            draws.RemoveAt(steps[index]);
        }
        return steps;
    }

    // The capture's NBT: base64 of the unnamed root compound in binary form.
    private static NbtCompound ParseSaved(string base64) =>
        Assert.IsType<NbtCompound>(NbtReader.ReadTag(Convert.FromBase64String(base64), true, out _));

    // Parsed NBT equality: tag types and values, compounds by key in any order, lists in order.
    private static void CompareNbt(
        INbtTag expected,
        INbtTag actual,
        string field,
        List<string> differences)
    {
        if (expected.Type != actual.Type)
        {
            differences.Add($"{field}: vanilla tag {expected.Type}, Obsidian tag {actual.Type}");
            return;
        }

        if (expected is NbtCompound expectedCompound)
        {
            var actualCompound = (NbtCompound)actual;
            var expectedKeys = expectedCompound.Select(entry => entry.Key).ToHashSet();
            var actualKeys = actualCompound.Select(entry => entry.Key).ToHashSet();
            foreach (var key in expectedKeys.Union(actualKeys))
            {
                if (!expectedKeys.Contains(key) || !actualKeys.Contains(key))
                {
                    var holder = expectedKeys.Contains(key) ? "vanilla" : "Obsidian";
                    differences.Add($"{field}.{key}: only {holder} has it");
                    continue;
                }

                CompareNbt(expectedCompound[key], actualCompound[key], $"{field}.{key}", differences);
            }
            return;
        }

        var expectedValue = NbtValue(expected);
        var actualValue = NbtValue(actual);
        if (expectedValue != actualValue)
            differences.Add($"{field}: vanilla={expectedValue}, Obsidian={actualValue}");
    }

    private static string NbtValue(INbtTag tag) => tag switch
    {
        NbtTag<bool> flag => flag.Value ? "1" : "0",
        NbtTag<byte> value => value.Value.ToString(),
        NbtTag<int> value => value.Value.ToString(),
        NbtTag<long> value => value.Value.ToString(),
        NbtTag<string> value => value.Value ?? string.Empty,
        _ => throw new InvalidDataException($"Unexpected tag {tag}")
    };

    private static VectorD ReadVector(JsonNode values) =>
        new(values[0]!.GetValue<double>(), values[1]!.GetValue<double>(), values[2]!.GetValue<double>());

    private static VectorD ReadVector(JsonElement values) =>
        new(values[0].GetDouble(), values[1].GetDouble(), values[2].GetDouble());

    private static Vector ReadBlock(JsonElement values) =>
        new(values[0].GetInt32(), values[1].GetInt32(), values[2].GetInt32());

    private static bool IsStepSound(string id) =>
        id.EndsWith(".step", StringComparison.Ordinal)
        || id.EndsWith(".step_sand", StringComparison.Ordinal);

    private static JsonDocument ReadFixture([CallerFilePath] string source = "") =>
        JsonDocument.Parse(File.ReadAllText(Path.Join(Path.GetDirectoryName(source), "Assets", "axolotl_ticks.json")));

    /// <summary>A Java-compatible random that records each draw's bits and value.</summary>
    private sealed class TickRandom(long seed) : LegacyRandomSource(seed)
    {
        public List<(int Bits, int Value)> Draws { get; } = [];

        public override int Next(int bits)
        {
            var value = base.Next(bits);
            this.Draws.Add((bits, value));
            return value;
        }

        public int Peek() => new LegacyRandomSource(this.State ^ 0x5DEECE66DL).NextInt();
    }

    /// <summary>
    /// The level's sound seed random: records each draw, and skips the draws vanilla's step sounds took, at the points
    /// in the tick's stream where vanilla took them.
    /// </summary>
    private sealed class SoundRandom(long seed) : LegacyRandomSource(seed)
    {
        // Where in vanilla's draws of the tick the draws to skip are, and how many draws this tick has taken, skipped
        // ones included.
        private readonly Queue<int> skips = new();
        private int position;

        public List<int[]> Draws { get; } = [];

        // Starts a tick: clears its draws and sets the draws to skip, by where they were in vanilla's.
        public void StartTick(IEnumerable<int> skipAt)
        {
            this.Draws.Clear();
            this.skips.Clear();
            this.position = 0;
            foreach (var at in skipAt)
            {
                this.skips.Enqueue(at);
            }
        }

        // Skips the draws left at the tick's end, those vanilla drew after Obsidian's last draw.
        public void FinishTick()
        {
            while (this.skips.Count > 0)
            {
                this.Skip();
            }
        }

        public override int Next(int bits)
        {
            while (this.skips.Count > 0 && this.skips.Peek() <= this.position)
            {
                this.Skip();
            }

            var value = base.Next(bits);
            this.position++;
            this.Draws.Add([bits, value]);
            return value;
        }

        private void Skip()
        {
            this.skips.Dequeue();
            base.Next(32);
            this.position++;
        }
    }
}
