#nullable enable

using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System;
using Obsidian.API;
using Obsidian.API.Blocks;
using Obsidian.API.ChunkData;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Registries;
using Obsidian.WorldData;
using Xunit;

namespace Obsidian.Tests;

public sealed partial class BreezeBrainReplay
{
    // How far the capture's game event listener hears, in blocks.
    private const int GameEventRange = 24;

    // Vanilla's flags for a quiet change, 818.
    private const BlockUpdateFlags QuietChange = BlockUpdateFlags.Clients | BlockUpdateFlags.KnownShape
        | BlockUpdateFlags.SuppressDrops | BlockUpdateFlags.SkipBlockEntitySideEffects
        | BlockUpdateFlags.SkipOnPlace;

    private sealed partial class ScenarioRun
    {
        // The projectiles the level took in this tick, and what the tick's projectiles hit.
        private readonly JsonArray born = [];
        private readonly JsonArray impacts = [];
        private readonly List<int> tickedIds = [];

        // The projectiles of the tick, those it discarded included.
        private Entity[] lastProjectiles = [];

        // Runs an action and returns the result the capture records for it, if it records one.
        private async Task<JsonObject?> ActAsync(string kind, JsonElement action)
        {
            switch (kind)
            {
                case "place":
                    this.PlayerOf(action).Position = ReadVector(action.GetProperty("position"));
                    return null;
                case "game_mode":
                    this.PlayerOf(action).GameMode = ParseGameMode(action.GetProperty("mode"));
                    return null;
                case "kill_player":
                    // The capture empties the player's health without the death's own effects.
                    this.PlayerOf(action).Health = 0;
                    return null;
                case "difficulty":
                    this.world.LevelData.Difficulty = ParseDifficulty(action.GetProperty("difficulty"));
                    return null;
                case "fill":
                    foreach (var fill in action.GetProperty("fills").EnumerateArray())
                    {
                        var block = BlocksRegistry.Get(fill.GetProperty("block").GetString()!);
                        foreach (var cell in Cells(fill))
                        {
                            this.world.BlockUpdates.SetBlock(cell, block, QuietChange);
                        }
                    }

                    return null;
                case "set_block":
                    this.world.BlockUpdates.SetBlock(
                        ReadBlock(action.GetProperty("position")),
                        BlocksRegistry.Get(action.GetProperty("block").GetString()!),
                        QuietChange);
                    return null;
                case "advance_game_time":
                    var ticks = action.GetProperty("ticks").GetInt32();
                    this.clockAdvance += ticks;
                    this.world.LevelData.GameTime += ticks;
                    return null;
                case "levitation":
                    this.Breeze.AddPotionEffect(
                        (int)PotionEffect.Levitation - 1,
                        action.GetProperty("duration").GetInt32());
                    return null;
                case "breeze_gravity":
                    this.SetBreezeGravity(action.GetProperty("value").GetSingle());
                    return null;
                case "mob_griefing":
                    var griefing = action.GetProperty("value").GetBoolean();
                    this.world.LevelData.GameRules["mob_griefing"] = griefing ? "true" : "false";
                    return null;
                case "wind_charge":
                    this.SpawnWindCharge(action);
                    return null;
                case "arrow":
                    this.SpawnArrow(action);
                    return null;
                case "hurt":
                    return await this.HurtAsync(action);
                default:
                    throw new InvalidDataException($"Unknown captured tick action {kind}");
            }
        }

        private Obsidian.Entities.Player PlayerOf(JsonElement action) =>
            this.players[action.GetProperty("player").GetInt32()].Player;

        private void SpawnArrow(JsonElement action)
        {
            var arrow = new Arrow
            {
                Level = this.world,
                Type = EntityType.Arrow,
                Owner = this.PlayerOf(action),
                Position = ReadVector(action.GetProperty("position"))
            };

            var motion = ReadVector(action.GetProperty("motion"));
            arrow.Shoot(arrow.ReleaseRandom, motion, (float)motion.Magnitude, uncertainty: 0);
            Assert.True(this.world.TrySpawnEntity(arrow));
        }

        // Sets the attribute's base, which a breeze that never had it set doesn't hold yet.
        private void SetBreezeGravity(float value)
        {
            const string Gravity = "minecraft:gravity";
            Assert.True(this.Breeze.TryUpdateAttribute(Gravity, value) || this.Breeze.TryAddAttribute(Gravity, value));
            Assert.Equal(value, this.Breeze.GetAttributeValueDouble(Gravity));
        }

        // Vanilla shoots the charge along the motion, at its length as a float.
        private void SpawnWindCharge(JsonElement action)
        {
            var ownerId = action.GetProperty("owner").GetInt32();
            var owner = (Entity)this.vanillaIds.Single(entry => entry.Value == ownerId).Key;
            var position = ReadVector(action.GetProperty("position"));
            var motion = ReadVector(action.GetProperty("motion"));
            var charge = new BreezeWindCharge(owner, position, motion, (float)motion.Magnitude);
            Assert.True(this.world.TrySpawnEntity(charge));
        }

        private async Task<JsonObject> HurtAsync(JsonElement action)
        {
            var attacker = this.PlayerOf(action);
            var healthBefore = this.Breeze.Health;
            var hit = new Living.HitResult();

            await this.Breeze.DamageCombatAsync(
                attacker,
                action.GetProperty("damage").GetSingle(),
                CombatDamageKind.Melee,
                result: hit);

            return new JsonObject
            {
                ["kind"] = "hurt",
                ["source"] = this.vanillaIds[attacker],
                ["healthBefore"] = healthBefore,
                ["accepted"] = hit.Accepted,
                ["healthAfter"] = this.Breeze.Health
            };
        }

        // The capture hooks vanilla's impact. Here the projectile's flight and its victims tell it: one that hurt
        // something hit it where the projectile stopped, one that's stuck or gone without that hit the block its
        // flight ran into, and one with no block there either hit the immune entity it stopped at.
        private async Task TickProjectileAsync(Entity projectile)
        {
            var from = projectile.Position;
            var flight = projectile.Motion;
            var wasStuck = projectile is Arrow { InGround: true };
            var victims = this.tickOrder.OfType<Living>()
                .Concat(this.players.Select(player => (Living)player.Player))
                .Select(victim => (Victim: victim, Hits: victim.AcceptedDamageCount))
                .ToArray();

            await projectile.TickAsync();

            var id = this.vanillaIds[projectile];
            var hurt = victims.Where(entry => entry.Victim.AcceptedDamageCount != entry.Hits).ToArray();
            foreach (var (victim, _) in hurt)
            {
                this.AddEntityImpact(projectile, victim);
            }

            var stuck = !wasStuck && projectile is Arrow { InGround: true };
            var stopped = stuck || !this.InLevel(projectile);
            if (hurt.Length > 0 || !stopped)
                return;

            if (ProjectileBlockHits.Find(new MobTerrain(this.world), from, flight) is not { } hit)
            {
                var immune = victims
                    .Select(entry => entry.Victim)
                    .FirstOrDefault(victim => StoppedAt(projectile, victim));
                if (immune is not null)
                    this.AddEntityImpact(projectile, immune);

                return;
            }

            this.impacts.Add(new JsonObject
            {
                ["id"] = id,
                ["type"] = "BLOCK",
                ["position"] = Vector(hit.Location),
                ["block"] = Vector((VectorD)hit.Block),
                ["face"] = hit.Face.ToString().ToLowerInvariant()
            });
        }

        private void AddEntityImpact(Entity projectile, Living victim) => this.impacts.Add(new JsonObject
        {
            ["id"] = this.vanillaIds[projectile],
            ["type"] = "ENTITY",
            ["position"] = Vector(projectile.Position),
            ["entity"] = this.vanillaIds[victim]
        });

        // Whether a wind charge ended at the edge of what it reaches the entity from, which grows with its age.
        private static bool StoppedAt(Entity projectile, Living victim)
        {
            if (projectile is not BreezeWindCharge charge)
                return false;

            const double rounding = 1e-6;
            var margin = Math.Clamp((charge.TicksExisted - 2) / 20f, 0, 0.3f) + rounding;
            var box = victim.CurrentBox;
            var stop = projectile.Position;
            return stop.X >= box.Min.X - margin && stop.X <= box.Max.X + margin
                && stop.Y >= box.Min.Y - margin && stop.Y <= box.Max.Y + margin
                && stop.Z >= box.Min.Z - margin && stop.Z <= box.Max.Z + margin;
        }

        // The capture's listener stands at the fixture's event position. Vanilla measures a listener's range between
        // blocks, its edge included.
        private void HearGameEvent(MobVibration vibration)
        {
            var listener = ReadVector(root.GetProperty("eventPosition"));
            var distance = vibration.Position.Floor() - listener;
            if (distance.MagnitudeSquared() > GameEventRange * GameEventRange)
                return;

            this.gameEvents.Add((this.Client.SentPackets.Count(), vibration));
        }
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

                // The capture forces the arena's chunks to tick, whoever is near. A spectator alone wouldn't here.
                world.AddChunkTicket(x, z);
            }
        }

        for (var x = -24; x <= 24; x++)
        {
            for (var z = -24; z <= 24; z++)
            {
                FillColumn(world.GetLoadedChunk(x >> 4, z >> 4)!, x, z);
            }
        }

        if (input.TryGetProperty("fills", out var fills))
        {
            foreach (var fill in fills.EnumerateArray())
            {
                var block = BlocksRegistry.Get(fill.GetProperty("block").GetString()!);
                foreach (var cell in Cells(fill))
                {
                    world.GetLoadedChunk(cell.X >> 4, cell.Z >> 4)!.SetBlock(cell.X, cell.Y, cell.Z, block);
                }
            }
        }

        world.DayTime = 18000;
        world.LevelData.Difficulty = ParseDifficulty(input.GetProperty("difficulty"));
    }

    private static void FillColumn(IChunk chunk, int x, int z)
    {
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

    // The cells of a box between two opposite corners.
    private static IEnumerable<Vector> Cells(JsonElement fill)
    {
        var from = ReadBlock(fill.GetProperty("from"));
        var to = ReadBlock(fill.GetProperty("to"));
        for (var x = from.X; x <= to.X; x++)
        {
            for (var y = from.Y; y <= to.Y; y++)
            {
                for (var z = from.Z; z <= to.Z; z++)
                {
                    yield return new Vector(x, y, z);
                }
            }
        }
    }

    private static Difficulty ParseDifficulty(JsonElement difficulty) =>
        Enum.Parse<Difficulty>(difficulty.GetString()!, ignoreCase: true);
}
