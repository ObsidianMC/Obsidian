#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Obsidian.API;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.API.Entities;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Xunit;
using GamePlayer = Obsidian.Entities.Player;

namespace Obsidian.Tests;

public sealed partial class PiglinBrainReplay
{
    private sealed partial class ScenarioRun
    {
        private readonly Dictionary<Entity, TickRandom> offspringRandoms = new(ReferenceEqualityComparer.Instance);
        private readonly List<Arrow> arrows = [];
        private readonly List<ItemEntity> drops = [];
        private readonly Dictionary<ZombifiedPiglin, Piglin> conversionParents =
            new(ReferenceEqualityComparer.Instance);
        private readonly List<ZombifiedPiglin> pendingConversions = [];
        private int captureEntityCounter;
        private long? nextArrowSeed;
        private long? nextChildSeed;
        private long? nextItemSeed;

        private JsonArray nativeTickOrder = [];
        private JsonArray projectileBirths = [];
        private JsonArray projectileHits = [];
        private JsonArray conversionBirths = [];
        private JsonArray itemBirths = [];

        // The weapon and item captures tick the level's own entity list, newborn entities included.
        private bool TicksNatively => this.WeaponTrace is not null || this.ItemTrace;

        private void PrepareWeaponReplay()
        {
            if (!this.TicksNatively)
                return;

            // The capture allocates IDs for its initial actors and players before assigning their fixture handles.
            this.captureEntityCounter = root.GetProperty("entityCounter").GetInt32()
                + this.order.Count + this.players.Count;

            switch (this.WeaponTrace)
            {
                case null:
                    this.PrepareItemReplay();
                    break;
                case "crossbow":
                    this.nextArrowSeed = input.GetProperty("projectileSeed").GetInt64();
                    break;

                case "conversion":
                    this.nextChildSeed = input.GetProperty("childSeed").GetInt64();
                    this.nextItemSeed = input.GetProperty("itemSeed").GetInt64();
                    break;
                case "spear":
                    break;
                default:
                    throw new InvalidDataException($"Unknown piglin replay weapon trace '{this.WeaponTrace}'");
            }

            // Arrows and drops get their capture seed at their first draw. Converted mobs are reseeded after
            // registration, as in the brute and hoglin replays.
            this.world.CreateEntityRandom = this.CreateBirthRandom;
        }

        // Reload allocates a new entity and then restores the actor's prior handle.
        private void PrepareWeaponReload() => this.captureEntityCounter++;

        private TickRandom CreateBirthRandom(Entity entity)
        {
            var random = entity switch
            {
                Arrow => NextBirthRandom(ref this.nextArrowSeed),
                ItemEntity => NextBirthRandom(ref this.nextItemSeed),
                _ => null,
            };

            return this.Identify(entity, random
                ?? throw new InvalidDataException($"The capture seeds no {entity.Type} in {this.name}"));
        }

        private TickRandom Identify(Entity entity, TickRandom random)
        {
            // Use the declared stream at the birth seam. Observed UUIDs and trajectory never drive the simulation.
            entity.EntityId = ++this.captureEntityCounter;
            entity.Uuid = SeededUuid(random);
            this.offspringRandoms.Add(entity, random);
            return random;
        }

        private void SeedConversion(ZombifiedPiglin child)
        {
            var random = NextBirthRandom(ref this.nextChildSeed);
            Assert.NotNull(random);
            this.Refile(child, random);

            Assert.IsType<MobRandom>(child.Random).UseSource(random);

            // Vanilla's LivingEntity constructor draws where a new mob faces. Its body turns as the old mob's, its head
            // stays.
            child.LookControl.HeadYaw = random.NextFloat() * (float)(2 * Math.PI);
        }

        // The level files entities by ID and UUID, so a registered one is filed again under the captured ones.
        private void Refile(Entity entity, TickRandom random)
        {
            using var transfer = this.world.TransferLock.Enter();
            Assert.True(this.world.RemoveEntity(entity, transferring: true));
            this.Identify(entity, random);
            Assert.True(this.world.TryAddEntity(entity));
        }

        private static TickRandom? NextBirthRandom(ref long? nextSeed)
        {
            if (nextSeed is not long seed)
                return null;

            nextSeed = seed + 1;
            return new TickRandom(seed);
        }

        private void StartWeaponFrame()
        {
            if (!this.TicksNatively)
                return;

            if (this.ItemTrace)
                this.StartItemFrame();

            this.nativeTickOrder = [];
            this.projectileBirths = [];
            this.projectileHits = [];
            this.spearContacts = [];
            this.conversionBirths = [];
            this.itemBirths = [];

            foreach (var arrow in this.arrows)
                this.OffspringRandom(arrow)?.Draws.Clear();

            foreach (var drop in this.drops)
                this.OffspringRandom(drop)?.Draws.Clear();
        }

        private async Task TickNativeEntitiesAsync(JsonArray offsets, JsonArray steps, IReadOnlyList<int> soundCursors)
        {
            var piglin = (Piglin)this.lead.Mob;
            if (this.WeaponTrace is not null)
                steps[0]!["weapon"] = this.ObserveWeapon(piglin);

            // The level uses a fixed snapshot for this pass. Births are visible immediately but only tick next frame.
            var snapshot = this.EntitiesToTick();
            var actorsByMob = this.order.ToDictionary(actor => actor.Mob);
            foreach (var entity in snapshot)
            {
                if (entity is not Entity body || body is GamePlayer
                    || !ReferenceEquals(this.world.FindEntity(body.Uuid), body)
                    || this.TicksWithVehicle(body))
                {
                    continue;
                }

                this.nativeTickOrder.Add(body.EntityId);
                var damageCounts = this.WeaponTrace == "spear" && ReferenceEquals(body, piglin)
                    ? this.players.Select(player => player.Player.AcceptedDamageCount).ToArray()
                    : null;
                body.TickStartPosition = body.Position;
                if (body is Arrow arrow)
                    await this.TickArrowAsync(arrow);
                else if (this.HuntTrace)
                    await this.TickWithRidersAsync(body);
                else if (this.ItemTrace)
                    await this.TickItemCaseEntityAsync(body);
                else
                    await body.TickAsync();

                if (body is not Mob mob || !actorsByMob.TryGetValue(mob, out var actor))
                    continue;

                // A mob vanilla has removed by now takes no more step sounds than the last one it ticked.
                this.soundRandom.TakeStepSounds(soundCursors[Math.Min(steps.Count, soundCursors.Count - 1)]);
                if (this.ItemTrace)
                    this.FindItemBirths("tick", mob);
                else
                    this.FindWeaponBirths(mob);

                offsets.Add(this.levelRandom.Draws.Count);
                var step = this.ObserveStep(actor);
                if (this.WeaponTrace is not null && ReferenceEquals(mob, piglin))
                    step["weapon"] = this.ObserveWeapon(piglin);

                if (damageCounts is not null)
                    this.ObserveSpearContacts(piglin, damageCounts);

                steps.Add(step);
            }

            this.RegisterConversions();
        }

        private void FindWeaponBirths(Mob source)
        {
            foreach (var entity in this.world.SnapshotEntities())
            {
                if (this.WeaponTrace == "crossbow" && entity is Arrow arrow && !this.arrows.Contains(arrow))
                {
                    this.arrows.Add(arrow);
                    this.projectileBirths.Add(this.ObserveArrow(arrow));
                }
                else if (this.WeaponTrace == "conversion" && source is Piglin piglin)
                {
                    this.FindConversionBirth(entity, piglin);
                }
            }
        }

        private void FindConversionBirth(IEntity entity, Piglin source)
        {
            if (entity is ItemEntity item && !this.drops.Contains(item))
            {
                this.drops.Add(item);

                var birth = this.ObserveItem(item);
                birth["source"] = source.EntityId;
                this.itemBirths.Add(birth);
            }
            else if (entity is ZombifiedPiglin child && this.conversionParents.TryAdd(child, source))
            {
                this.SeedConversion(child);
                this.pendingConversions.Add(child);
            }
        }

        private void RegisterConversions()
        {
            foreach (var child in this.pendingConversions)
            {
                var source = this.conversionParents[child];
                var random = this.OffspringRandom(child);
                Assert.NotNull(random);
                var gates = SeedGates(child, input.GetProperty("childGateSeed").GetInt64());
                var actor = new SeededActor(child, random, gates);
                this.actors.Add(actor);
                this.order.Add(actor);

                var birth = ObserveState(child);
                birth["source"] = source.EntityId;
                birth["sourceRemoved"] = source.IsRemoved;
                birth["sourceExposure"] = source.TimeInOverworld;
                birth["brain"] = ObserveBrain(child);
                birth["constructionDraws"] = Draws(random);
                birth["nextRandom"] = random.Peek();
                this.conversionBirths.Add(birth);
            }

            this.pendingConversions.Clear();
        }

        private void AddWeaponObservations(JsonObject row)
        {
            if (this.WeaponTrace is null)
                return;

            row["weapon"] = this.ObserveWeapon((Piglin)this.lead.Mob);
            row["nativeTickOrder"] = this.nativeTickOrder;

            switch (this.WeaponTrace)
            {
                case "crossbow":
                    row["projectileBirths"] = this.projectileBirths;
                    row["projectiles"] = new JsonArray([.. this.arrows.Select(this.ObserveArrow)]);
                    row["projectileHits"] = this.projectileHits;
                    break;

                case "spear":
                    row["spearContacts"] = this.spearContacts;
                    break;

                case "conversion":
                    row["conversionBirths"] = this.conversionBirths;
                    row["itemBirths"] = this.itemBirths;
                    row["itemEntities"] = new JsonArray([.. this.drops.Select(this.ObserveItem)]);
                    break;
            }
        }

        private TickRandom? OffspringRandom(Entity entity) => this.offspringRandoms.GetValueOrDefault(entity);

        private JsonObject ObserveOffspring(Entity entity, int tickCount, bool removed)
        {
            var random = this.OffspringRandom(entity);

            return new JsonObject
            {
                ["id"] = entity.EntityId,
                ["uuid"] = entity.Uuid.ToString(),
                ["tickCount"] = tickCount,
                ["removed"] = removed,
                ["position"] = Vector(entity.Position),
                ["motion"] = Vector(entity.Motion),
                ["randomDraws"] = random is null ? null : Draws(random),
                ["nextRandom"] = random?.Peek(),
            };
        }

        private JsonObject ObserveItem(ItemEntity item)
        {
            var row = this.ObserveOffspring(item, item.TicksExisted, item.Removed);
            row["stack"] = Stack(item.Item);
            row["pickupDelay"] = item.PickupDelay;
            row["age"] = item.Age;
            return row;
        }

        private JsonObject ObserveArrow(Arrow arrow)
        {
            var removed = !ReferenceEquals(this.world.FindEntity(arrow.Uuid), arrow);
            var row = this.ObserveOffspring(arrow, arrow.TicksExisted, removed);
            row["owner"] = arrow.Owner?.EntityId;
            row["ammunition"] = Stack(arrow.PickupItem);
            row["weapon"] = Stack(arrow.Weapon);
            row["inGround"] = arrow.InGround;
            return row;
        }

        // The capture hooks vanilla's impact. Here the arrow's own state tells it: an arrow that got stuck hit the block
        // its last flight ran into, and one that's gone hit the entity its tick hurt, where it stopped.
        private async Task TickArrowAsync(Arrow arrow)
        {
            var from = arrow.Position;
            var flight = arrow.Motion;
            var wasStuck = arrow.InGround;
            var victims = this.order.Select(actor => (Living)actor.Mob)
                .Concat(this.players.Select(player => (Living)player.Player))
                .Select(victim => (Victim: victim, Hits: victim.AcceptedDamageCount, victim.Health))
                .ToArray();

            await arrow.TickAsync();

            if (!wasStuck && arrow.InGround)
            {
                var hit = ProjectileBlockHits.Find(new MobTerrain(this.world), from, flight);
                Assert.True(hit.HasValue, "A stuck arrow must have hit a block.");
                this.projectileHits.Add(new JsonObject
                {
                    ["id"] = arrow.EntityId,
                    ["kind"] = "BLOCK",
                    ["position"] = Vector(hit.Value.Location),
                    ["block"] = Vector((VectorD)hit.Value.Block),
                    ["face"] = hit.Value.Face.ToString().ToLowerInvariant(),
                });
            }

            foreach (var (victim, hits, health) in victims)
            {
                if (victim.AcceptedDamageCount == hits)
                    continue;

                this.projectileHits.Add(new JsonObject
                {
                    ["id"] = arrow.EntityId,
                    ["kind"] = "ENTITY",
                    ["position"] = Vector(arrow.Position),
                    ["target"] = victim.EntityId,
                    ["healthBefore"] = health,
                });
            }
        }
    }
}
