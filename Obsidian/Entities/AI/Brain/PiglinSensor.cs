using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.WorldData.Features;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// Vanilla's <c>piglin_specific_sensor</c>: the nearest block that repels piglins, and from the last scan of living
/// entities the ones a piglin fears, fights, hunts, envies or counts on.
/// </summary>
internal sealed class PiglinSensor() : VanillaSensor("minecraft:piglin_specific_sensor")
{
    // Vanilla's PiglinSpecificSensor.findNearestRepellent.
    private const int RepellentReach = 8;
    private const int RepellentHeight = 4;

    protected override void Scan(in BrainContext context)
    {
        var mob = context.Mob;
        var memories = context.Memories;
        if (FindRepellent(mob) is Vector repellent)
            memories.Set(VanillaMemories.NearestRepellent, repellent);
        else
            memories.Erase(VanillaMemories.NearestRepellent);

        memories.TryGet(VanillaMemories.VisibleMobs, out var scan);
        memories.TryGet(VanillaMemories.Mobs, out var nearby);

        // Every entity is asked for at once, as in vanilla: whether one is seen is settled the first time it's asked.
        ILiving[] visible = scan is null ? [] : [.. scan.Nearby.Where(scan.Contains)];
        var players = visible.OfType<IPlayer>().ToArray();
        var hoglins = visible.OfType<Hoglin>().ToArray();
        var adultPiglins = visible.Where(IsAdultPiglin).Cast<IMob>().ToList();

        memories.Set(VanillaMemories.NearestVisibleNemesis, visible.FirstOrDefault(IsNemesis) as IMob);
        memories.Set(VanillaMemories.NearestVisibleZombified, visible.FirstOrDefault(IsZombified));
        var huntable = hoglins.FirstOrDefault(hoglin => hoglin.CanBeHunted);
        memories.Set(VanillaMemories.NearestVisibleHuntableHoglin, huntable);
        memories.Set(VanillaMemories.NearestVisibleBabyHoglin, hoglins.FirstOrDefault(hoglin => hoglin.IsBaby));
        memories.Set(
            VanillaMemories.NearestTargetablePlayerNotWearingGold,
            players.FirstOrDefault(player => !WearsSafeArmor(player) && CombatBehaviors.CanAttack(mob, player)));
        memories.Set(VanillaMemories.NearestPlayerHoldingWantedItem, players.FirstOrDefault(HoldsLovedItem));
        memories.Set(
            VanillaMemories.NearbyAdultPiglins,
            (nearby ?? []).Where(IsAdultPiglin).Cast<IMob>().ToList());
        memories.Set(VanillaMemories.NearestVisibleAdultPiglins, adultPiglins);
        memories.Set(VanillaMemories.VisibleAdultPiglinCount, adultPiglins.Count);
        memories.Set(VanillaMemories.VisibleAdultHoglinCount, hoglins.Count(hoglin => !hoglin.IsBaby));
    }

    /// <summary>Vanilla's <c>PiglinAi.isZombified</c>.</summary>
    public static bool IsZombified(ILiving entity) => entity.Type is EntityType.ZombifiedPiglin or EntityType.Zoglin;

    /// <summary>Vanilla's <c>PiglinAi.isPlayerHoldingLovedItem</c>, for either hand.</summary>
    public static bool HoldsLovedItem(ILiving entity) => entity is IPlayer player
        && (IsLoved(player.GetHeldItem()) || IsLoved(player.GetOffHandItem()));

    /// <summary>Vanilla's <c>PiglinAi.isLovedItem</c>: gold things.</summary>
    internal static bool IsLoved(ItemStack? item) =>
        item is { Count: > 0 } && TagsRegistry.Item.PiglinLoved.Entries.Contains(item.Holder.Id);

    private static bool IsNemesis(ILiving entity) => entity.Type is EntityType.WitherSkeleton or EntityType.Wither;

    private static bool IsAdultPiglin(ILiving entity) => entity is PiglinBrute or Piglin { IsBaby: false };

    // Vanilla's PiglinAi.isWearingSafeArmor over the armour slots of a player's inventory.
    private static bool WearsSafeArmor(IPlayer player) => Enumerable.Range(5, 4)
        .Select(slot => player.Inventory.GetItem(slot))
        .Any(armor => armor is { Count: > 0 }
            && TagsRegistry.Item.PiglinSafeArmor.Entries.Contains(armor.Holder.Id));

    // Which of several equally near repellents wins decides where the piglin walks, so the search keeps vanilla's order.
    private static Vector? FindRepellent(Mob mob)
    {
        var feet = (Vector)mob.Position.Floor();
        foreach (var cell in FeatureHelpers.WithinManhattan(feet, RepellentReach, RepellentHeight, RepellentReach))
        {
            if (mob.Terrain.GetBlock(cell) is IBlock block && IsRepellent(block))
                return cell;
        }

        return null;
    }

    // A soul campfire repels only while it's lit.
    private static bool IsRepellent(IBlock block) =>
        TagsRegistry.Block.PiglinRepellents.Entries.Contains(block.RegistryId)
        && (block.RegistryId != BlockIds.SoulCampfire || block.GetProperty("lit") == "true");
}