#nullable enable

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Obsidian.API;
using Obsidian.API.AI;
using Obsidian.API.BlockStates.Builders;
using Obsidian.API.ChunkData;
using Obsidian.API.Registries;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.Entities.Factories;
using Obsidian.Nbt;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.Registries;
using Obsidian.Tests.Fakes;
using Obsidian.WorldData;
using Xunit;
using Xunit.Abstractions;

namespace Obsidian.Tests;

/// <summary>
/// Replays <c>camel_ticks.json</c>: whole vanilla camels and camel husks on a sand floor, run by their brain and
/// ticked with the other camels of the scenario in the order they joined the level (the WorldMobTicks class in
/// <c>MobAiTickFixtures.java</c>). The camels spawn through the level's spawn path, which finalizes them from the
/// level's random. Each scenario checks the construction draws of the observed mob and the spawn draws of every mob,
/// then compares every tick's whole mob, its pose and breeding state, its activity, running behaviours and observed
/// memories, the other camels' positions, ages, poses and random streams, the entity events the player received, and
/// the mob, level, gate and sound random streams. A bred child joins the actors on the tick after its birth, seeded as
/// the capture seeds it; ids in the rows are vanilla's. A reload saves the whole camel through the entity save and
/// loads it into a new camel; the Brain compounds before and after compare as parsed NBT, and each loads into a new
/// mob and saves back equal. One test runs it all and fails once, naming every differing case, tick and field.
/// </summary>
public sealed class CamelBrainReplay(ITestOutputHelper output)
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
    ];

    // The capture's player: new UUID(0, 1).
    private static readonly Guid PlayerUuid = new("00000000-0000-0000-0000-000000000001");

    /// <summary>A known gap the comparison leaves out, with the entry that describes it.</summary>
    private sealed record Exclusion(string Name, string Gap);

    // Vanilla's Entity.move plays a step sound per block walked (the camel's own, step_sand on sand), which Obsidian
    // doesn't play. The capture names the sound seed draws made within a step sound, heard or not; the replay drops
    // them and the step sounds the player heard from vanilla's row, and skips the same draws at the same points in
    // Obsidian's sound stream, so the seeds of the sounds around them stay comparable.
    private static readonly Exclusion StepSounds = new("step sounds", "docs/known-gaps/mob-step-sounds.md");

    // Vanilla sends a mob's sound to the players within 16 blocks (more for a louder sound); Obsidian sends it to
    // every player in entity broadcast range. The replay keeps only the sounds of Obsidian's camels that vanilla's
    // rule would let the player hear, from where the camel was as the tick began.
    private static readonly Exclusion SoundRange = new("mob sound range", "docs/known-gaps/camels.md");

    // Vanilla's server doesn't move a mob a player steers: that player's client does and sends where it went and
    // whether it's on the ground. Obsidian moves a steered mob on the server. On the ticks a player steers the camel in
    // vanilla's row, the replay leaves out its position, motion and ground state, and the rider's seat that follows
    // them, then gives Obsidian's camel vanilla's, as the client's vehicle move would, so the ticks after it compare.
    private static readonly Exclusion SteeredMounts =
        new("player-steered mounts", "docs/known-gaps/player-steered-mounts.md");

    // Vanilla sets a player who gets off a mount down beside it, where there's room (DismountHelper); Obsidian leaves
    // the player where it sat, inside the camel's box, where its push would move the camel. On a dismount, the replay
    // puts Obsidian's player where vanilla's is at the end of the tick, as the capture's harness never moves it after.
    private static readonly Exclusion PlayerDismount = new("player dismount location", "docs/known-gaps/camels.md");

    // Vanilla's load builds a brain with only its own memories, dropping any other saved entry; Obsidian keeps an entry
    // the mob's brain doesn't register and saves it back, so a plugin's key finds its value again. The replay leaves
    // out of Obsidian's saves the kept entries vanilla's lacks.
    private static readonly Exclusion KeptMemories = new("kept memories", "docs/known-gaps/mob-brains.md");

    // A dead horse no one rides on a saddle isn't immobile (AbstractHorse.isImmobile), so vanilla's dying camel keeps
    // its AI step, walking and drawing, until it's removed; vanilla also drops the experience as the mob dies and
    // gives it the dying pose. Obsidian's dead mob only counts its death ticks, and drops the experience when it's
    // removed. From the tick the camel dies, the replay compares its health, the sounds, sound seeds and entity
    // events, and of the mob's random only the draws the killing hit took before the level ticked.
    private static readonly Exclusion DyingHorses = new("dying horses", "docs/known-gaps/camels.md");

    private static readonly string[] SteeredFields = ["position", "motion", "onGround", "playerPosition"];

    private static readonly string[] DyingFields = ["tick", "health", "sounds", "soundRandomDraws", "events"];

    private static readonly Exclusion[] Exclusions =
        [StepSounds, SoundRange, SteeredMounts, PlayerDismount, KeptMemories, DyingHorses];

    [Fact]
    public async Task ReplaysCapturedVanillaCamelTicks()
    {
        using var fixture = ReadFixture();
        var root = fixture.RootElement;
        Assert.Equal("26.3", root.GetProperty("version").GetString());
        Assert.Matches("^[0-9A-Fa-f]{64}$", root.GetProperty("jarSha256").GetString()!);

        var scenarios = root.GetProperty("worldMobScenarios");
        Assert.True(scenarios.GetArrayLength() > 0, "The fixture has no world mob scenarios");

        var differing = new List<string>();
        foreach (var scenario in scenarios.EnumerateArray())
        {
            var name = scenario.GetProperty("name").GetString()!;
            var differences = await ReplayAsync(root, scenario);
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

    private static async Task<List<string>> ReplayAsync(JsonElement root, JsonElement input)
    {
        var ticks = input.GetProperty("ticks").GetInt32();
        Assert.Equal(ticks, input.GetProperty("observations").GetArrayLength());

        await using var context = TestServerFactory.CreateServer($"camel-ticks-{Guid.NewGuid():N}");
        var run = new ScenarioRun(context, root, input);
        run.Spawn();
        for (var tick = 1; tick <= ticks; tick++)
        {
            await run.TickAsync(tick);
        }

        CompareRoundTrips(context.World, input, run.Differences);
        return run.Differences;
    }

    /// <summary>One scenario's level, its camels and player, and the random streams the rows compare.</summary>
    private sealed class ScenarioRun(RealServerContext context, JsonElement root, JsonElement input)
    {
        private readonly World world = context.World;
        private readonly long start = root.GetProperty("startGameTime").GetInt64();
        private readonly TickRandom random = new(input.GetProperty("seed").GetInt64());
        private readonly TickRandom levelRandom = new(input.GetProperty("levelSeed").GetInt64());
        private readonly SoundRandom soundRandom = new(root.GetProperty("soundSeed").GetInt64());

        private readonly List<Camel> actors = [];
        private readonly List<TickRandom> actorRandoms = [];
        private readonly Dictionary<IEntity, int> vanillaIds = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<IEntity> known = new(ReferenceEqualityComparer.Instance);
        private Camel camel = null!;
        private Obsidian.Entities.Player player = null!;
        private List<TickRandom> gates = [];

        // The tick the observed camel died on (the dying horses exclusion).
        private int? diedOn;

        // The level's tick list: the camels in the order they joined it. A reloaded camel leaves it and its
        // replacement joins at the end, as vanilla's discard and addFreshEntity move it.
        private readonly List<Camel> order = [];

        // The memories a reload with extras gave the save that the brain doesn't register, which Obsidian keeps (the
        // kept memories exclusion): each later save must still hold them.
        private readonly HashSet<string> injected = new(StringComparer.Ordinal);

        public List<string> Differences { get; } = [];

        private long GateSeed => input.GetProperty("gateSeed").GetInt64();

        private TestClient Client => Assert.IsType<TestClient>(this.player.Client);

        // The observed camel and the actors, as the capture's actions find them.
        private List<Camel> Mobs => [this.camel, .. this.actors];

        // Spawns the observed camel, then each actor, as /summon does, through the level's spawn path, which builds
        // each brain (drawing its sensor delays from the mob's random) and finalizes it from the level's random.
        // Vanilla's constructor also draws the UUID and the starting yaw from the mob's random; Obsidian draws neither
        // from it (docs/known-gaps/mob-brains.md), so the replay takes those draws itself.
        public void Spawn()
        {
            PrepareArena(this.world, input.TryGetProperty("shallowWater", out var water) && water.GetBoolean());
            this.world.LevelData.GameTime = input.TryGetProperty("spawnGameTime", out var time)
                ? time.GetInt64()
                : this.start;
            this.world.GrowthRandom = this.levelRandom;

            this.camel = Create(this.world, input, root.GetProperty("entityId").GetInt32(), this.random);
            Assert.True(this.world.TrySpawnEntity(this.camel));
            Compare(input.GetProperty("constructionDraws"), Draws(this.random), "construction draws", this.Differences);
            this.gates = SeedGates(this.camel, this.GateSeed);
            this.known.Add(this.camel);
            this.order.Add(this.camel);

            if (input.TryGetProperty("actors", out var actorSpecs))
            {
                foreach (var spec in actorSpecs.EnumerateArray())
                {
                    var actorRandom = new TickRandom(spec.GetProperty("seed").GetInt64());
                    var actor = Create(this.world, spec, spec.GetProperty("id").GetInt32(), actorRandom);
                    Assert.True(this.world.TrySpawnEntity(actor));
                    SeedGates(actor, spec.GetProperty("gateSeed").GetInt64());
                    this.actors.Add(actor);
                    this.actorRandoms.Add(actorRandom);
                    this.known.Add(actor);
                    this.order.Add(actor);
                }
            }

            Compare(input.GetProperty("spawnDraws"), Draws(this.levelRandom), "spawn draws", this.Differences);

            this.player = AddPlayer(context, root, input.GetProperty("playerPosition"));
            this.world.SoundSeedRandom = this.soundRandom;
        }

        public async Task TickAsync(int tick)
        {
            var expected = JsonNode.Parse(input.GetProperty("observations")[tick - 1].GetRawText())!.AsObject();
            Assert.Equal(tick, expected["tick"]!.GetValue<int>());
            this.StartTick(tick, expected);
            await this.ActAsync(tick, expected);

            // The draws the actions took, before the level ticks the mobs: vanilla's count and Obsidian's.
            var vanillaActionDraws = expected["actionDraws"]!.GetValue<int>();
            expected.Remove("actionDraws");
            var actionDraws = this.random.Draws.Count;
            if (this.diedOn is null && !this.camel.Alive)
                this.diedOn = tick;
            this.CompareActionDraws(tick, vanillaActionDraws, actionDraws);

            // Where each camel and the player are as the tick begins, which the sound range exclusion hears from.
            var heardFrom = this.order.ToDictionary(mob => mob.EntityId, mob => mob.Position);
            var listener = this.player.Position;
            foreach (var mob in (List<Camel>)[.. this.order])
            {
                if (!mob.IsRemoved)
                    await mob.TickAsync();
            }

            // A step sound vanilla played after Obsidian's last draw of the tick is skipped now.
            this.soundRandom.FinishTick();

            var born = this.AdoptBorn(expected["born"]!.AsArray());
            var actual = this.Observe(tick, born, heardFrom, listener);
            var steered = DropSteeredMovement(expected, actual, this.player.EntityId);
            if (this.diedOn is int died)
                DropDyingFields(expected, actual, tick == died ? actionDraws : 0);
            Compare(
                JsonSerializer.SerializeToElement(expected),
                JsonSerializer.SerializeToElement(actual),
                $"tick {tick}",
                this.Differences);

            if (steered is SteeredMove move)
                this.ApplySteeredMove(move);
        }

        // The actions' draws match vanilla's in number, but on the tick a killing hit lands: vanilla's dying mob draws
        // its experience reward there, which Obsidian draws when it removes the mob (the dying horses exclusion).
        private void CompareActionDraws(int tick, int vanilla, int obsidian)
        {
            var expected = tick == this.diedOn ? obsidian + 1 : obsidian;
            if (vanilla != expected)
                this.Differences.Add($"tick {tick}.actionDraws: vanilla={vanilla}, Obsidian={obsidian}");
        }

        private void StartTick(int tick, JsonObject expected)
        {
            this.random.Draws.Clear();
            this.levelRandom.Draws.Clear();
            this.soundRandom.StartTick(DropStepSounds(expected));
            foreach (var gate in this.gates)
            {
                gate.Draws.Clear();
            }

            this.Client.ClearPackets();
            this.world.LevelData.GameTime = this.start + tick;
        }

        private async Task ActAsync(int tick, JsonObject expected)
        {
            foreach (var action in Actions(input, tick))
            {
                switch (action)
                {
                    case "reload":
                    case "reload_extras":
                        await this.ReloadAsync(action == "reload_extras", expected, $"tick {tick}");
                        break;
                    case "dismount":
                        // Vanilla sets the player down beside the camel, where it then stays (PlayerDismount).
                        this.player.LeaveVehicle();
                        this.player.Position = ReadVector(expected["playerPosition"]!);
                        break;
                    default:
                        await this.ActAsync(action);
                        break;
                }
            }

            if (expected.Remove("saved"))
                this.Differences.Add($"tick {tick}.saved: vanilla reloaded, Obsidian didn't");
        }

        private async ValueTask ActAsync(string kind)
        {
            switch (kind)
            {
                case "cactus":
                    this.Hold(ItemsRegistry.Cactus);
                    break;
                case "rabbit_foot":
                    this.Hold(ItemsRegistry.RabbitFoot);
                    break;
                case "empty_hand":
                    this.player.Inventory.SetItem(this.player.CurrentHeldItemSlot, null);
                    break;
                case "hit":
                    await this.camel.DamageCombatAsync(this.player, 1, CombatDamageKind.Melee);
                    break;
                case "kill":
                    await this.camel.DamageCombatAsync(this.player, 1000, CombatDamageKind.Melee);
                    break;
                case "absorb":
                    // The capture first raises the camel's max_absorption, which Obsidian doesn't clamp to.
                    this.camel.AbsorptionHealth = 4;
                    break;
                case "love":
                    // Vanilla's setInLove: 600 ticks in love, and the hearts show.
                    foreach (var animal in this.Mobs)
                    {
                        animal.LoveTicks = 600;
                        animal.SendEntityEvent(18);
                    }

                    break;
                case "mount":
                    Assert.True(this.camel.Mount(this.player));
                    break;
                case "saddle":
                    this.camel.HasSaddle = true;
                    break;
                case "unsaddle":
                    this.camel.HasSaddle = false;
                    break;
                case "turn":
                    this.player.Yaw = 90;
                    break;
                case "forward":
                    // Vanilla's zza, which the capture's player, never ticked, keeps.
                    this.player.Input |= PlayerInput.Forward;
                    break;
                case "sleep":
                    // Asleep where it stands, without a bed, as the capture sets its sleeping position and pose.
                    this.player.Sleeping = true;
                    this.player.Pose = Pose.Sleeping;
                    break;
                case "team_never":
                    this.JoinHerd(CollisionRule.Never);
                    break;
                case "team_push_own_team":
                    this.JoinHerd(CollisionRule.PushOwnTeam);
                    break;
                case "team_always":
                    this.JoinHerd(CollisionRule.Always);
                    break;
                case "teams_never":
                    this.SplitTeams(CollisionRule.Never);
                    break;
                case "teams_push_own_team":
                    this.SplitTeams(CollisionRule.PushOwnTeam);
                    break;
                case "teams_push_other_teams":
                    this.SplitTeams(CollisionRule.PushOtherTeams);
                    break;
                case "teams_always":
                    this.SplitTeams(CollisionRule.Always);
                    break;
                case "camel_to_rivals":
                    // Joining a team takes the camel off the one it's on.
                    context.Server.ScoreboardManager.DefaultScoreboard.Teams
                        .Single(team => team.Name == "rivals")
                        .AddEntities(ScoreHolderArgument.NameOf(this.camel));
                    break;
                default:
                    throw new InvalidDataException($"Unknown captured tick action {kind}");
            }
        }

        // Puts the camels on the scoreboard team "herd", made on first use, and sets its collision rule.
        private void JoinHerd(CollisionRule rule)
        {
            var board = context.Server.ScoreboardManager.DefaultScoreboard;
            if (board.Teams.FirstOrDefault(team => team.Name == "herd") is { } herd)
            {
                herd.CollisionRule = rule;
                return;
            }

            board.CreateTeam("herd", ChatMessage.Simple("herd"), NameTagVisibility.Always, rule, TeamColor.White,
                [.. this.Mobs.Select(ScoreHolderArgument.NameOf)]);
        }

        // Puts the camel on the scoreboard team "herd" and the other camels on "rivals", and sets both teams' collision
        // rule. Each team is made empty on first use and its members join it after, through ITeam.AddEntities.
        private void SplitTeams(CollisionRule rule)
        {
            var herd = this.TeamWithRule("herd", rule);
            var rivals = this.TeamWithRule("rivals", rule);

            herd.AddEntities(ScoreHolderArgument.NameOf(this.camel));
            rivals.AddEntities([.. this.actors.Select(ScoreHolderArgument.NameOf)]);
        }

        // The scoreboard team named name, made on first use, given the collision rule.
        private ITeam TeamWithRule(string name, CollisionRule rule)
        {
            var board = context.Server.ScoreboardManager.DefaultScoreboard;
            var team = board.Teams.FirstOrDefault(existing => existing.Name == name)
                ?? board.CreateTeam(name, ChatMessage.Simple(name), NameTagVisibility.Always, rule, TeamColor.White);

            team.CollisionRule = rule;
            team.Update();

            return team;
        }

        private void Hold(Obsidian.API.Inventory.Item item) =>
            this.player.Inventory.SetItem(this.player.CurrentHeldItemSlot, ItemsRegistry.GetSingleItem(item));

        // A reload as the capture makes one, through the server's entity save and load: the camel is saved whole and
        // its Brain compound compared with vanilla's; with extras, the save's brain gets the capture's extra memories.
        // A new camel of its type, given the scenario's random before it loads as the capture gives vanilla's, loads
        // the save, which builds its brain again (drawing the sensor delays) and loads the saved memories; its own
        // save's Brain compound is compared with vanilla's, and it takes the old camel's id and place in the level as
        // a chunk load spawns it.
        private async Task ReloadAsync(bool extras, JsonObject expected, string field)
        {
            var tag = Assert.IsType<NbtCompound>(EntityNbt.Save(this.camel));
            var brain = Assert.IsType<NbtCompound>(tag["Brain"]);
            this.CompareSaved(expected, "saved", brain, this.camel, field);

            if (extras)
            {
                AddExtraMemories(brain);
                this.injected.Add(AdmiringItem);
            }

            var fresh = Assert.IsAssignableFrom<Camel>(EntitySpawner.Create(this.camel.Type!.Value, this.world));
            fresh.Type = this.camel.Type;
            SetRandom(fresh, this.random);
            Assert.Same(fresh, Restore.Invoke(null, [fresh, tag]));
            fresh.EntityId = this.camel.EntityId;
            var loaded = Assert.IsType<NbtCompound>(EntityNbt.Save(fresh)!["Brain"]);
            this.CompareSaved(expected, "loaded", loaded, fresh, field);

            await this.camel.RemoveAsync();
            Assert.True(this.world.TrySpawnEntity(fresh));
            this.known.Remove(this.camel);
            this.order.Remove(this.camel);
            this.camel = fresh;
            this.known.Add(fresh);
            this.order.Add(fresh);
            this.gates = SeedGates(fresh, this.GateSeed);
        }

        // A Brain compound saved on a reload, compared with vanilla's in the row as parsed NBT, but for the entries the
        // mob keeps for keys its brain doesn't register (the kept memories exclusion).
        private void CompareSaved(JsonObject expected, string key, NbtCompound saved, Mob mob, string field)
        {
            var vanilla = expected[key]?.GetValue<string>();
            expected.Remove(key);
            if (vanilla is null)
            {
                this.Differences.Add($"{field}.{key}: Obsidian reloaded, vanilla didn't");
                return;
            }

            // Obsidian keeps each injected memory as it was saved.
            foreach (var identifier in this.injected)
            {
                var value = saved.TryGetTag<NbtCompound>("memories", out var held)
                    && held.TryGetTag<NbtCompound>(identifier, out var entry)
                    && entry.TryGetTag<INbtTag>("value", out var tag)
                        ? NbtValue(tag)
                        : null;
                if (value != "1")
                    this.Differences.Add($"{field}.{key}.memories.{identifier}: Obsidian kept value {value}, not 1");
            }

            var kept = new HashSet<string>(StringComparer.Ordinal);
            if (saved.TryGetTag<NbtCompound>("memories", out var memories))
            {
                foreach (var (identifier, _) in memories)
                {
                    if (!MemoryKey.TryGet(identifier, out var memory) || !mob.MemoryStore.IsRegistered(memory))
                        kept.Add(identifier);
                }
            }

            CompareNbt(ParseSaved(vanilla), saved, $"{field}.{key}", this.Differences, kept);
        }

        // A child bred this tick joins the actors, seeded and with a brain built as the capture builds them; it keeps
        // vanilla's id in the rows.
        private JsonArray AdoptBorn(JsonArray expectedBorn)
        {
            var born = new JsonArray();
            foreach (var entity in this.world.GetEntitiesInRange(VectorD.Zero, 200))
            {
                if (entity is not Camel child || this.known.Contains(child))
                    continue;

                var childRandom = new TickRandom(input.GetProperty("childSeed").GetInt64());
                SetRandom(child, childRandom);
                child.MemoryStore = new MobMemories(child);
                child.Brain = CamelAi.CreateBrain(child);
                SeedGates(child, input.GetProperty("childGateSeed").GetInt64());
                this.known.Add(child);
                this.actors.Add(child);
                this.order.Add(child);
                this.actorRandoms.Add(childRandom);
                var id = born.Count < expectedBorn.Count ? expectedBorn[born.Count]!.GetValue<int>() : child.EntityId;
                this.vanillaIds[child] = id;
                born.Add(id);
            }

            return born;
        }

        private JsonObject Observe(int tick, JsonArray born, Dictionary<int, VectorD> heardFrom, VectorD listener)
        {
            var actual = ObserveMob(this.camel, this.player, this.vanillaIds);
            actual["camel"] = ObserveCamel(this.camel);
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
            actual["events"] = this.Events();
            actual["playerPosition"] = Vector(this.player.Position);
            return actual;
        }

        // The entity events the player received this tick, by vanilla's ids.
        private JsonArray Events()
        {
            var ids = this.vanillaIds.ToDictionary(pair => pair.Key.EntityId, pair => pair.Value);
            return new([.. this.Client.SentPackets
                .OfType<EntityEventPacket>()
                .Select(packet => (JsonNode)new JsonArray(
                    ids.GetValueOrDefault(packet.EntityId, packet.EntityId),
                    (int)packet.Event))]);
        }

        // Where the steering player's client left the camel (the player-steered mounts exclusion).
        private void ApplySteeredMove(SteeredMove move)
        {
            this.camel.Position = move.Position;
            this.camel.Motion = move.Motion;
            this.camel.MovementFlags = move.OnGround
                ? this.camel.MovementFlags | MovementFlags.OnGround
                : this.camel.MovementFlags & ~MovementFlags.OnGround;
            this.player.Position = move.PlayerPosition;
        }
    }

    // EntityNbt's load step after the entity is created, which the replay calls once it has given the new camel the
    // scenario's random.
    private static readonly MethodInfo Restore =
        typeof(EntityNbt).GetMethod("Restore", BindingFlags.NonPublic | BindingFlags.Static)!;

    private const string AdmiringItem = "minecraft:admiring_item";

    // The capture's extras on a reload: a gaze cooldown of 30 with 40 ticks to live, and an admiring_item memory,
    // which the camel's brain doesn't have.
    private static void AddExtraMemories(NbtCompound brain)
    {
        if (!brain.TryGetTag<NbtCompound>("memories", out var memories))
        {
            memories = new NbtCompound("memories");
            brain.Add(memories);
        }

        memories.Remove("minecraft:gaze_cooldown_ticks");
        memories.Add(new NbtCompound("minecraft:gaze_cooldown_ticks")
        {
            new NbtTag<int>("value", 30),
            new NbtTag<long>("ttl", 40)
        });

        memories.Add(new NbtCompound(AdmiringItem) { new NbtTag<bool>("value", true) });
    }

    // Builds a camel as the capture does, before it spawns: the seeded random, the constructor's UUID and yaw draws,
    // and the capture's placement. It is made a baby, or given an age, when the scenario asks (which vanilla does after
    // its finalization, which doesn't read it), so its bounds are where vanilla's are.
    private static Camel Create(World world, JsonElement spec, int id, TickRandom random)
    {
        var type = spec.GetProperty("mob").GetString() switch
        {
            "camel" => EntityType.Camel,
            "camel_husk" => EntityType.CamelHusk,
            var name => throw new InvalidDataException($"Unknown captured mob {name}")
        };

        var camel = Assert.IsAssignableFrom<Camel>(EntitySpawner.CreateMob(world, type));
        camel.EntityId = id;
        SetRandom(camel, random);
        TakeUuidAndYawDraws(random);
        camel.Position = ReadVector(JsonNode.Parse(spec.GetProperty("position").GetRawText())!);
        if (spec.TryGetProperty("baby", out var baby) && baby.GetBoolean())
            camel.IsBaby = true;
        if (spec.TryGetProperty("age", out var age))
            camel.Age = age.GetInt32();
        Place(camel);
        return camel;
    }

    private static void SetRandom(Mob mob, TickRandom random) =>
        Field(typeof(MobRandom), "source").SetValue(Assert.IsType<MobRandom>(mob.Random), random);

    // The capture's placement: facing yaw 0 on the ground, kept from despawning.
    private static void Place(Camel camel)
    {
        camel.Yaw = 0;
        camel.Pitch = 0;
        camel.LookControl.SnapHeadYaw(0);
        camel.MovementFlags |= MovementFlags.OnGround;
        camel.PersistenceRequired = true;
    }

    // Each gate's random, in the brain's order (priority, activity, insertion), seeded from seed up.
    private static List<TickRandom> SeedGates(Camel camel, long seed)
    {
        var randoms = new List<TickRandom>();
        foreach (var behavior in camel.Brain!.Behaviors())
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

    // The capture's arena: sandstone below y 60, a sand floor at y 60 and air above, 49 blocks across. With shallow
    // water, water at level 7 covers the floor within 3 blocks of the centre, walled by sandstone two blocks high.
    private static void PrepareArena(World world, bool shallowWater)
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

        var shallow = BlocksRegistry.Get(new WaterStateBuilder().WithLevel(7).Build().Id);

        for (var x = -24; x <= 24; x++)
        {
            for (var z = -24; z <= 24; z++)
            {
                var chunk = world.GetLoadedChunk(x >> 4, z >> 4)!;
                var ring = Math.Max(Math.Abs(x), Math.Abs(z));
                for (var y = 56; y <= 90; y++)
                {
                    var block = BlocksRegistry.Air;
                    if (y < 60)
                        block = BlocksRegistry.Sandstone;
                    else if (y == 60)
                        block = BlocksRegistry.Sand;
                    else if (shallowWater && ring <= 3 && y == 61)
                        block = shallow;
                    else if (shallowWater && ring == 4 && y is 61 or 62)
                        block = BlocksRegistry.Sandstone;
                    chunk.SetBlock(x, y, z, block);
                    chunk.SetLightLevel(x, y, z, LightType.Sky, 15);
                }
            }
        }

        world.DayTime = 18000;
        world.LevelData.Difficulty = Difficulty.Easy;
    }

    private static Obsidian.Entities.Player AddPlayer(RealServerContext context, JsonElement root, JsonElement position)
    {
        var at = new VectorD(position[0].GetDouble(), position[1].GetDouble(), position[2].GetDouble());
        var player = TestServerFactory.CreateConnectedPlayer(
            context.Server, context.World, "tick-player", at, PlayerUuid);
        player.EntityId = root.GetProperty("playerId").GetInt32();
        player.GameMode = GameMode.Survival;
        player.Health = 20;
        player.Yaw = 0;
        player.Pitch = 0;
        Assert.True(context.Server.AddPlayer(player));
        Assert.True(context.World.TryAddPlayer(player));
        return player;
    }

    private static IEnumerable<string> Actions(JsonElement input, int tick) =>
        input.GetProperty("actions")
            .EnumerateArray()
            .Where(action => action.GetProperty("tick").GetInt32() == tick)
            .Select(action => action.GetProperty("kind").GetString()!);

    private static JsonObject ObserveMob(Camel camel, Obsidian.Entities.Player player, Dictionary<IEntity, int> ids)
    {
        var path = camel.NavigationBackend.CurrentPath;
        var operation = Field(typeof(MoveControl), "operation").GetValue(camel.MoveControl)!.ToString()!;
        var wantedMove = camel.MoveControl.WantedPosition;
        var wantedLook = camel.LookControl.WantedPosition;
        var targetCell = camel.NavigationBackend.TargetCell;

        return new JsonObject
        {
            ["goals"] = Goals(camel.ActionGoals),
            ["targetGoals"] = Goals(camel.TargetGoals),
            ["target"] = camel.Target?.EntityId,
            ["navigation"] = new JsonObject
            {
                ["nodes"] = path is null
                    ? null
                    : new JsonArray([.. path.Nodes.Select(node => (JsonNode)Vector(node.Floor()))]),
                ["next"] = path is null ? null : camel.NavigationBackend.NextNodeIndex,
                ["reached"] = path?.ReachedTarget,
                ["done"] = !camel.NavigationBackend.IsNavigating,
                ["target"] = targetCell is Vector cell ? Vector((VectorD)cell) : null
            },
            ["move"] = new JsonObject
            {
                ["operation"] = OperationName(operation),
                ["wanted"] = wantedMove is VectorD move ? Vector(move) : null,
                ["speed"] = camel.MoveControl.SpeedModifier
            },
            ["look"] = new JsonObject
            {
                ["wanted"] = wantedLook is VectorD look ? Vector(look) : null,
                ["yawSpeed"] = Get<float>(camel.LookControl, "yawSpeed"),
                ["pitchSpeed"] = Get<float>(camel.LookControl, "pitchSpeed")
            },
            ["jumpRequested"] = Get<bool>(camel.JumpControl, "requested"),
            ["jumping"] = camel.JumpControl.Jumping,
            ["position"] = Vector(camel.Position),
            ["motion"] = Vector(camel.Motion),
            ["rotation"] = new JsonArray((double)camel.Yaw, (double)camel.Pitch, (double)camel.LookControl.HeadYaw),
            ["bodyYaw"] = camel.LookControl.BodyYaw,
            ["onGround"] = camel.MovementFlags.HasFlag(MovementFlags.OnGround),
            ["ai"] = camel.AiEnabled,
            ["controller"] = camel.ControllingPassenger?.EntityId,
            ["passengers"] = camel.Passengers.Count,
            ["ambientTime"] = Get<int>(camel, "ambientSoundTime"),
            ["health"] = camel.Health,
            ["playerHealth"] = player.Health,
            ["arrows"] = 0,
            ["meleePathDelay"] = null,
            ["stillTimeout"] = null,
            ["brain"] = ObserveBrain(camel.Brain!, ids)
        };
    }

    // The camel's pose and its breeding state.
    private static JsonObject ObserveCamel(Camel camel) => new()
    {
        ["pose"] = PoseName(camel),
        ["lastPoseTick"] = camel.LastPoseChangeTick,
        ["dashing"] = camel.Dashing,
        ["age"] = camel.Age,
        ["inLove"] = camel.LoveTicks
    };

    private static string PoseName(Camel camel) => camel.Pose switch
    {
        Pose.Sitting => "SITTING",
        Pose.Standing => "STANDING",
        var other => other.ToString()
    };

    private static JsonArray ObserveActors(List<Camel> actors, List<TickRandom> randoms, Dictionary<IEntity, int> ids)
    {
        var rows = new JsonArray();
        for (var index = 0; index < actors.Count; index++)
        {
            var actor = actors[index];
            rows.Add(new JsonObject
            {
                ["id"] = Id(actor, ids),
                ["removed"] = actor.IsRemoved,
                ["position"] = Vector(actor.Position),
                ["age"] = actor.Age,
                ["pose"] = PoseName(actor),
                ["lastPoseTick"] = actor.LastPoseChangeTick,
                ["nextRandom"] = randoms[index].Peek()
            });
        }

        return rows;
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
        return new JsonArray(position.X, position.Y, position.Z, (double)walk.Speed, walk.CloseEnoughDistance);
    }

    // Vanilla's MoveControl.Operation names for Obsidian's move control operations.
    private static string OperationName(string operation) => operation switch
    {
        "Wait" => "WAIT",
        "MoveTo" => "MOVE_TO",
        "Strafe" => "STRAFE",
        "Jumping" => "JUMPING",
        _ => throw new InvalidDataException($"Unknown move control operation {operation}")
    };

    private static JsonArray Goals(GoalSelector selector) => new([.. selector.Entries
        .Where(entry => entry.Running)
        .Select(entry => (JsonNode)JsonValue.Create($"{entry.Priority}:{entry.Goal.GetType().Name}")!)]);

    // The sounds the player received this tick, of those Obsidian sent from a camel only the ones vanilla's range
    // would let the player hear (the sound range exclusion).
    private static JsonArray Sounds(TestClient client, Dictionary<int, VectorD> heardFrom, VectorD listener)
    {
        var sounds = new JsonArray();
        foreach (var packet in client.SentPackets)
        {
            if (packet is Obsidian.Net.Packets.Play.Clientbound.SoundEntityPacket entity)
            {
                var heard = !heardFrom.TryGetValue(entity.EntityId, out var from)
                    || InHearingRange(from, listener, entity.Volume);
                if (heard)
                    sounds.Add(Sound(entity.SoundLocation, entity.Volume, entity.Pitch, entity.Seed));
            }
            else if (packet is Obsidian.Net.Packets.Play.Clientbound.SoundPacket position)
            {
                sounds.Add(Sound(position.SoundLocation, position.Volume, position.Pitch, position.Seed));
            }
        }

        return sounds;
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

    // Each Brain compound vanilla saved on a reload, from the old camel and from the new one after its load, loads
    // into a new mob of the scenario's type through the server's entity load, and saves back equal through its entity
    // save. The camel husk's compound after the extras' load holds a time to live.
    private static void CompareRoundTrips(World world, JsonElement input, List<string> differences)
    {
        var type = input.GetProperty("mob").GetString() == "camel_husk" ? EntityType.CamelHusk : EntityType.Camel;
        foreach (var row in input.GetProperty("observations").EnumerateArray())
        {
            foreach (var key in (string[])["saved", "loaded"])
            {
                if (!row.TryGetProperty(key, out var saved))
                    continue;

                var vanilla = ParseSaved(saved.GetString()!);
                var template = EntitySpawner.CreateMob(world, type)!;
                template.InitializeAi(false);
                var tag = EntityNbt.Save(template)!;
                var brain = new NbtCompound("Brain");
                foreach (var (name, child) in vanilla)
                {
                    brain.Add(name, child);
                }

                tag.Remove("Brain");
                tag.Add(brain);

                var loaded = Assert.IsAssignableFrom<Camel>(EntityNbt.Load(tag, world));
                var field = $"round trip of tick {row.GetProperty("tick").GetInt32()}'s {key}";
                CompareNbt(vanilla, EntityNbt.Save(loaded)!["Brain"], field, differences);
            }
        }
    }

    // The capture's NBT: base64 of the unnamed root compound in binary form.
    private static NbtCompound ParseSaved(string base64) =>
        Assert.IsType<NbtCompound>(NbtReader.ReadTag(Convert.FromBase64String(base64), true, out _));

    // Parsed NBT equality: tag types and values, compounds by key in any order, lists in order.
    private static void CompareNbt(
        INbtTag expected, INbtTag actual, string field, List<string> differences, ISet<string>? kept = null)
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
                var keptOnly = kept is not null && field.EndsWith(".memories") && kept.Contains(key);
                if (!expectedKeys.Contains(key) && keptOnly)
                    continue;

                if (!expectedKeys.Contains(key) || !actualKeys.Contains(key))
                {
                    var holder = expectedKeys.Contains(key) ? "vanilla" : "Obsidian";
                    differences.Add($"{field}.{key}: only {holder} has it");
                    continue;
                }

                CompareNbt(expectedCompound[key], actualCompound[key], $"{field}.{key}", differences, kept);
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

    private static T Get<T>(object target, string name) => (T)Field(target.GetType(), name).GetValue(target)!;

    private static FieldInfo Field(Type type, string name)
    {
        for (Type? current = type; current is not null; current = current.BaseType)
        {
            var flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            var field = current.GetField(name, flags);
            if (field is not null)
                return field;
        }

        throw new MissingFieldException(type.FullName, name);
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
        for (var index = steps.Count - 1; index >= 0; index--)
        {
            draws.RemoveAt(steps[index]);
        }

        return steps;
    }

    // The dying horses exclusion: keeps only the fields it compares, and on the tick of the death the draws Obsidian's
    // killing hit took and as many of vanilla's first (CompareActionDraws checks vanilla's count).
    private static void DropDyingFields(JsonObject expected, JsonObject actual, int hitDraws)
    {
        var expectedDraws = expected["randomDraws"]!.AsArray();
        var actualDraws = actual["randomDraws"]!.AsArray();
        foreach (var row in (JsonObject[])[expected, actual])
        {
            foreach (var name in row.Select(field => field.Key).Where(name => !DyingFields.Contains(name)).ToList())
            {
                row.Remove(name);
            }
        }

        if (hitDraws == 0)
            return;

        expected["randomDraws"] = new JsonArray([.. expectedDraws.Take(hitDraws).Select(draw => draw!.DeepClone())]);
        actual["randomDraws"] = new JsonArray([.. actualDraws.Take(hitDraws).Select(draw => draw!.DeepClone())]);
    }

    // Where the client of the player steering the camel left it: vanilla's position, motion and ground state, and
    // where its rider sat.
    private sealed record SteeredMove(VectorD Position, VectorD Motion, bool OnGround, VectorD PlayerPosition);

    // The player-steered mounts exclusion: on a tick a player steers the camel in vanilla's row, removes the camel's
    // position, motion and ground state from both rows and returns vanilla's.
    private static SteeredMove? DropSteeredMovement(JsonObject expected, JsonObject actual, int playerId)
    {
        if (expected["controller"]?.GetValue<int>() != playerId)
            return null;

        var move = new SteeredMove(
            ReadVector(expected["position"]!),
            ReadVector(expected["motion"]!),
            expected["onGround"]!.GetValue<bool>(),
            ReadVector(expected["playerPosition"]!));
        foreach (var field in SteeredFields)
        {
            expected.Remove(field);
            actual.Remove(field);
        }

        return move;
    }

    private static VectorD ReadVector(JsonNode node)
    {
        var values = node.AsArray();
        return new VectorD(values[0]!.GetValue<double>(), values[1]!.GetValue<double>(), values[2]!.GetValue<double>());
    }

    private static bool IsStepSound(string id) =>
        id.EndsWith(".step", StringComparison.Ordinal)
        || id.EndsWith(".step_sand", StringComparison.Ordinal);

    private static JsonDocument ReadFixture([CallerFilePath] string source = "") =>
        JsonDocument.Parse(File.ReadAllText(Path.Join(Path.GetDirectoryName(source), "Assets", "camel_ticks.json")));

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
