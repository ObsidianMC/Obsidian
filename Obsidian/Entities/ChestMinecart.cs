using Obsidian.API.Inventory;
using Obsidian.WorldData;

namespace Obsidian.Entities;

/// <summary>
/// A minecart with a chest, like vanilla's <c>MinecartChest</c>: 27 slots, as world generation leaves them in
/// mineshafts with a loot table that fills them when they're first opened.
/// </summary>
[MinecraftEntity("minecraft:chest_minecart")]
public sealed partial class ChestMinecart : AbstractMinecartContainer
{
    public ChestMinecart() : base(27, "Minecart with Chest") => this.Type = EntityType.ChestMinecart;

    protected override int DefaultDisplayOffset => 8;

    // Vanilla's MinecartChest.interact: unlike a hopper minecart, opening it angers piglins that see it.
    public override async ValueTask<bool> InteractAsync(PlayerBase player, InteractionHand hand)
    {
        var used = await base.InteractAsync(player, hand);
        if (this.Level is AbstractLevel level)
            PiglinAnger.WitnessTheft(level, player, mustSee: true);

        return used;
    }

    protected override Item DropItem => ItemsRegistry.Get(ItemIds.ChestMinecart);
}
