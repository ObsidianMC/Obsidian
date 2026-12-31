#nullable enable

using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Obsidian.API;
using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.API.Utilities;
using Obsidian.Entities;
using Obsidian.Entities.AI.Brain;
using Xunit;

namespace Obsidian.Tests;

public sealed partial class PiglinBrainReplay
{
    private static Fixture WeaponFixture => new("piglin_weapon_ticks.json",
    [
        "piglin_crossbow_charge_and_shot",
        "piglin_crossbow_interruption_and_recovery",
        "piglin_golden_spear",
        "piglin_crossbow_reload_while_readying",
        "piglin_zombification",
    ]);

    private static readonly MemoryKey[] SpearMemories =
    [
        VanillaMemories.SpearStatus,
        VanillaMemories.SpearEngageTime,
        VanillaMemories.SpearChargePosition,
        VanillaMemories.SpearFleeingTime,
        VanillaMemories.SpearFleeingPosition,
    ];

    // The charged-projectiles codec omits a count of one. ItemStack.ToNbt writes it explicitly.
    private static void ExpandChargedStackCounts(JsonNode? node)
    {
        if (node is JsonObject obj)
        {
            if (obj["minecraft:charged_projectiles"] is JsonArray charged)
            {
                foreach (var element in charged)
                {
                    if (element is JsonObject stack && !stack.ContainsKey("count"))
                        stack["count"] = 1;
                }
            }

            foreach (var (_, child) in obj)
                ExpandChargedStackCounts(child);
        }
        else if (node is JsonArray array)
        {
            foreach (var child in array)
                ExpandChargedStackCounts(child);
        }
    }

    private sealed partial class ScenarioRun
    {
        private ItemStack? stowedWeapon;
        private JsonArray spearContacts = [];

        private string? WeaponTrace { get; } = input.TryGetProperty("weaponTrace", out var trace)
            ? trace.GetString()
            : null;

        private async Task ApplyWeaponActionAsync(int tick, string? kind, JsonElement action, JsonArray results)
        {
            switch (kind)
            {
                case "piglin_stow_crossbow":
                    this.stowedWeapon = this.lead.Mob.GetEquipment(EquipmentSlot.MainHand);
                    var slot = action.GetProperty("slot").GetString();
                    var equipmentSlot = Assert.Single(Enum.GetValues<EquipmentSlot>(), candidate =>
                        SlotName(candidate) == slot);
                    this.lead.Mob.SetEquipment(equipmentSlot, ReadStack(action));
                    break;

                case "piglin_restore_crossbow":
                    this.lead.Mob.SetEquipment(EquipmentSlot.MainHand, this.stowedWeapon ?? ItemStack.Air);
                    this.stowedWeapon = null;
                    break;

                case "piglin_cannot_hunt":
                    this.ActionPiglin(action).CannotHunt = action.GetProperty("value").GetBoolean();
                    break;
                case "piglin_exposure":
                    this.ActionPiglin(action).TimeInOverworld = action.GetProperty("value").GetInt32();
                    break;
                case "piglin_immunity":
                    this.ActionPiglin(action).IsImmuneToZombification = action.GetProperty("value").GetBoolean();
                    break;

                case "piglin_no_ai":
                    this.Recipient(action).AiEnabled = !action.GetProperty("value").GetBoolean();
                    break;
                case "piglin_can_pick_up_loot":
                    this.Recipient(action).CanPickUpLoot = action.GetProperty("value").GetBoolean();
                    break;

                case "piglin_inventory":
                    var index = action.GetProperty("slot").GetInt32();
                    this.ActionPiglin(action).Inventory[index] = ReadStack(action);
                    break;

                case "piglin_interact":
                    var body = this.Recipient(action);
                    var consumed = await body.InteractAsync(this.RecipientPlayer(action), InteractionHand.MainHand);
                    results.Add(new JsonObject
                    {
                        ["kind"] = "interact",
                        ["actor"] = body.EntityId,
                        ["consumed"] = consumed,
                    });

                    break;
                default:
                    await this.ApplyItemActionAsync(tick, kind, action, results);
                    break;
            }
        }

        private Piglin ActionPiglin(JsonElement action) => Assert.IsType<Piglin>(this.Recipient(action));

        private void CompareKineticComponents(JsonElement spec, Mob mob, string field)
        {
            if (this.WeaponTrace != "spear" || field != "lead")
                return;

            var item = mob.GetEquipment(EquipmentSlot.MainHand);
            this.Report.Compare(0, $"{field}.kineticWeapon", ReadNode(spec, "kineticWeapon"),
                ReadComponent(item, "kinetic_weapon"));
            this.Report.Compare(0, $"{field}.kineticAttackRange", ReadNode(spec, "kineticAttackRange"),
                ReadComponent(item, "attack_range"));
        }

        private static JsonNode? ReadComponent(ItemStack item, string name)
        {
            var component = CombatItems.Component(item, name);
            return component.ValueKind == JsonValueKind.Undefined ? null : JsonNode.Parse(component.GetRawText());
        }

        private JsonObject ObserveWeapon(Piglin piglin)
        {
            var use = piglin.ActiveItemUse;
            var row = new JsonObject
            {
                ["using"] = use is not null,
                ["hand"] = use?.Hand.ToString().ToSnakeCase().ToUpperInvariant(),
                ["useTicks"] = use?.Ticks ?? 0,
                ["remainingUseTicks"] = use?.RemainingTicks ?? 0,
                ["useItem"] = Stack(use?.Item),
                ["mainhand"] = Stack(piglin.GetEquipment(EquipmentSlot.MainHand)),
                ["offhand"] = Stack(piglin.GetEquipment(EquipmentSlot.OffHand)),
            };

            switch (this.WeaponTrace)
            {
                case "crossbow":
                    var behavior = Assert.Single(piglin.Brain!.Behaviors().OfType<PiglinCrossbowBehavior>());
                    row["crossbowRunning"] = behavior.IsRunning;
                    row["crossbowState"] = behavior.Phase.ToString().ToSnakeCase().ToUpperInvariant();
                    row["attackDelay"] = behavior.AttackDelay;
                    row["charging"] = piglin.Charging;

                    row["strafeForwards"] = piglin.MoveControl.StrafeForwards;
                    row["strafeRight"] = piglin.MoveControl.StrafeRight;
                    row["forwardInput"] = (float)piglin.MoveControl.Input.Z;
                    row["sidewaysInput"] = (float)piglin.MoveControl.Input.X;
                    row["stowedWeapon"] = Stack(this.stowedWeapon);
                    break;

                case "spear":
                    var memories = new JsonObject();
                    foreach (var key in SpearMemories)
                        memories[key.Identifier] = ObserveSpearMemory(piglin, key);

                    row["spearMemories"] = memories;
                    break;
                case "conversion":
                    row["inventory"] = new JsonArray([.. piglin.Inventory.Select(Stack)]);
                    break;
                default:
                    throw new InvalidDataException($"Unknown piglin replay weapon trace '{this.WeaponTrace}'");
            }

            return row;
        }

        private static JsonNode? ObserveSpearMemory(Piglin piglin, MemoryKey key)
        {
            var memory = Memory(piglin.MemoryStore, key);
            if (memory is not JsonObject stored)
                return memory;

            switch (piglin.MemoryStore.Peek(key))
            {
                case SpearStatus status:
                    stored["value"] = status.ToString().ToSnakeCase().ToUpperInvariant();
                    break;
                case VectorD position:
                    stored["value"] = Vector(position);
                    break;
            }

            return stored;
        }

        private void ObserveSpearContacts(Piglin piglin, int[] damageCounts)
        {
            if (piglin.ActiveItemUse is not { } use)
                return;

            for (var i = 0; i < this.players.Count; i++)
            {
                var target = this.players[i].Player;
                if (!use.Contacts.TryGetValue(target, out var time) || time != this.world.LevelData.GameTime)
                    continue;

                this.spearContacts.Add(new JsonObject
                {
                    ["source"] = piglin.EntityId,
                    ["target"] = target.EntityId,
                    ["useTicks"] = use.Ticks,
                    ["healthAfter"] = target.Health,
                    ["targetMotionAfter"] = Vector(target.Motion),
                    ["damaged"] = damageCounts[i] != target.AcceptedDamageCount,
                });
            }
        }

        private void AddReloadWeapon(JsonObject reload, JsonObject? before, Piglin fresh)
        {
            if (before is null)
                return;

            reload["weaponBefore"] = before;
            reload["weaponAfter"] = this.ObserveWeapon(fresh);
        }
    }
}
