using Obsidian.API.Inventory;
using Obsidian.API.Loot;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using System.IO;
using System.Text.Json;

namespace Obsidian.Progress;

/// <summary>Supported vanilla predicates share loot's item, registry-set and block-state matching.</summary>
internal static class ProgressConditions
{
    public static bool Match(IPlayer player, string trigger, JsonElement conditions, ItemStack? item,
        IEntity? entity, IBlock? block, Vector? position, string? recipe, string? from, string? to, int? levels,
        int? signal = null, string? lootTable = null)
    {
        foreach (var condition in conditions.EnumerateObject())
        {
            var matched = condition.Name switch
            {
                "player" => Entity(player, condition.Value),
                "items" when trigger == "inventory_changed" => Inventory(player, condition.Value),
                "slots" when trigger == "inventory_changed" => Slots(player, condition.Value),
                "item" when trigger is "consume_item" or "enchanted_item" or "filled_bucket" =>
                    Item(item, condition.Value),
                "item" when trigger is "player_sheared_equipment" or "player_interacted_with_entity" =>
                    Item(item, condition.Value),
                "entity" when trigger is "player_sheared_equipment" or "player_interacted_with_entity" =>
                    entity is not null && InteractionEntity(entity, condition.Value),
                "entity" when trigger is "player_killed_entity" or "entity_killed_player"
                    or "kill_mob_near_sculk_catalyst" =>
                    entity is not null && Entity(entity, condition.Value),
                "recipe" when trigger == "recipe_unlocked" =>
                    recipe == AdvancementsRegistry.Qualify(condition.Value.GetString()!),
                "recipe_id" when trigger == "recipe_crafted" =>
                    recipe == AdvancementsRegistry.Qualify(condition.Value.GetString()!),
                "recipes" when trigger is "recipe_unlocked" or "recipe_crafted" => Recipes(recipe, condition.Value),
                "loot_tables" when trigger == "player_generates_container_loot" =>
                    Identifiers(lootTable, condition.Value),
                "from" when trigger == "changed_dimension" =>
                    from == AdvancementsRegistry.Qualify(condition.Value.GetString()!),
                "to" when trigger == "changed_dimension" =>
                    to == AdvancementsRegistry.Qualify(condition.Value.GetString()!),
                "levels" when trigger == "enchanted_item" =>
                    levels is int value && NumberRange(condition.Value)
                        && LootTableJson.MatchesRange(value, condition.Value),
                "signal_strength" when trigger == "target_hit" =>
                    signal is int strength && NumberRange(condition.Value)
                        && LootTableJson.MatchesRange(strength, condition.Value),
                "projectile" when trigger == "target_hit" =>
                    entity is not null && Entity(entity, condition.Value),
                "location" when trigger is "placed_block" or "item_used_on_block" or "default_block_use"
                    or "any_block_use" =>
                    LocationEvent(player, condition.Value, item, block, position),
                _ => false
            };
            if (!matched)
                return false;
        }

        return trigger != "impossible";
    }

    // 26.3's recipe_unlocked and recipe_crafted conditions name their recipes as a holder set (Recipe.LIST_CODEC): one
    // recipe or a list of them, any of which matches. Recipes have no tags, so a tag matches none.
    private static bool Recipes(string? recipe, JsonElement recipes)
    {
        if (recipe is null)
            return false;

        return recipes.ValueKind switch
        {
            JsonValueKind.String => IsRecipe(recipe, recipes.GetString()!),
            JsonValueKind.Array => recipes.EnumerateArray()
                .Any(entry => entry.ValueKind == JsonValueKind.String && IsRecipe(recipe, entry.GetString()!)),
            _ => false
        };
    }

    // A holder set of identifiers without tags (loot tables have none): one identifier or a list of them.
    private static bool Identifiers(string? identifier, JsonElement identifiers)
    {
        if (identifier is null)
            return false;

        return identifiers.ValueKind switch
        {
            JsonValueKind.String => IsRecipe(identifier, identifiers.GetString()!),
            JsonValueKind.Array => identifiers.EnumerateArray()
                .Any(entry => entry.ValueKind == JsonValueKind.String && IsRecipe(identifier, entry.GetString()!)),
            _ => false
        };
    }

    private static bool IsRecipe(string recipe, string identifier) =>
        !identifier.StartsWith('#') && recipe == AdvancementsRegistry.Qualify(identifier);

    private static bool LocationEvent(IPlayer player, JsonElement conditions, ItemStack? item,
        IBlock? block, Vector? position)
    {
        // Shipped 26.3 criteria use codec objects; older fixtures store an implicit conjunction as an array.
        if (conditions.ValueKind == JsonValueKind.Array)
        {
            return conditions.EnumerateArray()
                .All(term => LocationEvent(player, term, item, block, position));
        }

        if (conditions.ValueKind != JsonValueKind.Object)
            return false;

        if (!conditions.TryGetProperty("type", out var discriminator)
            && !conditions.TryGetProperty("condition", out discriminator))
        {
            return false;
        }

        if (discriminator.ValueKind != JsonValueKind.String)
            return false;

        var type = AdvancementsRegistry.Qualify(discriminator.GetString()!);
        if (type is "minecraft:all_of" or "minecraft:any_of")
        {
            if (!conditions.EnumerateObject().All(property => property.Name is "type" or "condition" or "terms")
                || !conditions.TryGetProperty("terms", out var terms))
            {
                return false;
            }

            // Vanilla's terms codec accepts a single condition as well as a list, including recursively.
            if (terms.ValueKind == JsonValueKind.Object)
                return LocationEvent(player, terms, item, block, position);

            if (terms.ValueKind != JsonValueKind.Array)
                return false;

            var entries = terms.EnumerateArray();
            return type == "minecraft:all_of"
                ? entries.All(term => LocationEvent(player, term, item, block, position))
                : entries.Any(term => LocationEvent(player, term, item, block, position));
        }

        return type switch
        {
            "minecraft:match_tool" => conditions.EnumerateObject()
                .All(property => property.Name is "type" or "condition" or "predicate")
                && (!conditions.TryGetProperty("predicate", out var predicate) || Item(item, predicate)),
            "minecraft:match_block" => conditions.EnumerateObject()
                .All(property => property.Name is "type" or "condition" or "blocks" or "state")
                && block is not null && EventBlock(block, conditions),
            "minecraft:block_state_property" => conditions.EnumerateObject()
                .All(property => property.Name is "type" or "condition" or "block" or "properties")
                && block is not null
                && block.UnlocalizedName == AdvancementsRegistry.Qualify(conditions.GetProperty("block").GetString()!)
                && (!conditions.TryGetProperty("properties", out var properties)
                    || LootTableJson.MatchesProperties(block.GetProperties(), properties)),
            "minecraft:location_check" => conditions.EnumerateObject()
                .All(property => property.Name is "type" or "condition" or "predicate"
                    or "offsetX" or "offsetY" or "offsetZ")
                && EventLocation(player, conditions, position),
            _ => false
        };
    }

    private static bool EventBlock(IBlock block, JsonElement condition) =>
        (!condition.TryGetProperty("blocks", out var blocks)
            || LootTableJson.MatchesRegistrySet(blocks, "block", block.UnlocalizedName, block.RegistryId))
        && (!condition.TryGetProperty("state", out var state)
            || LootTableJson.MatchesProperties(block.GetProperties(), state));

    private static bool EventLocation(IPlayer player, JsonElement condition, Vector? position)
    {
        if (!condition.TryGetProperty("predicate", out var predicate))
            return true;

        var origin = position ?? (Vector)player.Position.Floor();
        var x = condition.TryGetProperty("offsetX", out var offsetX) ? offsetX.GetInt32() : 0;
        var y = condition.TryGetProperty("offsetY", out var offsetY) ? offsetY.GetInt32() : 0;
        var z = condition.TryGetProperty("offsetZ", out var offsetZ) ? offsetZ.GetInt32() : 0;
        return Location(player, predicate, origin + new Vector(x, y, z));
    }

    private static bool Inventory(IPlayer player, JsonElement predicates)
    {
        var items = player.Inventory.Skip(9).Take(36).Where(item => item is { Count: > 0 }).ToArray();
        return predicates.EnumerateArray().All(predicate => items.Any(item => Item(item, predicate)));
    }

    private static bool Slots(IPlayer player, JsonElement predicates)
    {
        var slots = player.Inventory.Skip(9).Take(36).ToArray();
        var occupied = slots.Count(item => item is { Count: > 0 });
        var full = slots.Count(item => item is { Count: > 0 } && item.Count >= item.MaxStackSize);
        return predicates.EnumerateObject().All(property => NumberRange(property.Value) && (property.Name switch
        {
            "occupied" => LootTableJson.MatchesRange(occupied, property.Value),
            "empty" => LootTableJson.MatchesRange(slots.Length - occupied, property.Value),
            "full" => LootTableJson.MatchesRange(full, property.Value),
            _ => false
        }));
    }

    private static bool Item(ItemStack? item, JsonElement predicate)
    {
        try
        {
            if (predicate.TryGetProperty("count", out var count) && !NumberRange(count))
                return false;

            return LootTableJson.MatchesTool(item, predicate);
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    private static bool InteractionEntity(IEntity entity, JsonElement condition)
    {
        if (condition.ValueKind != JsonValueKind.Object || !condition.TryGetProperty("type", out var type)
            || type.GetString() != "minecraft:entity_properties")
        {
            return Entity(entity, condition);
        }

        if (!condition.TryGetProperty("entity", out var subject) || subject.GetString() != "this"
            || !condition.TryGetProperty("predicate", out var predicate) || predicate.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        return predicate.EnumerateObject().All(property => property.Name switch
        {
            "minecraft:entity_type" or "type" => MatchesEntityType(entity, property.Value),
            "location" => Location(entity, property.Value),
            _ => false
        });
    }

    private static bool MatchesEntityType(IEntity entity, JsonElement predicate) =>
        EntityIdentifier(entity) is string identifier && entity is Entities.Entity concrete
        && LootTableJson.MatchesRegistrySet(predicate, "entity_type", identifier, concrete.TypeId);

    private static bool Entity(IEntity entity, JsonElement predicate)
    {
        if (predicate.ValueKind == JsonValueKind.Array)
            return predicate.EnumerateArray().All(condition => LootCondition(entity, condition));

        return predicate.EnumerateObject().All(property => property.Name switch
        {
            "type" => MatchesEntityType(entity, property.Value),
            "location" => Location(entity, property.Value),
            _ => false
        });
    }

    private static bool LootCondition(IEntity entity, JsonElement condition)
    {
        var type = AdvancementsRegistry.Qualify(condition.GetProperty("condition").GetString()!);
        if (type == "minecraft:all_of")
        {
            return condition.EnumerateObject().All(property => property.Name is "condition" or "terms")
                && condition.GetProperty("terms").EnumerateArray().All(term => LootCondition(entity, term));
        }

        if (type == "minecraft:entity_properties"
            && condition.EnumerateObject().All(property => property.Name is "condition" or "entity" or "predicate")
            && condition.GetProperty("entity").GetString() == "this")
        {
            return Entity(entity, condition.GetProperty("predicate"));
        }

        if (type == "minecraft:location_check")
        {
            if (condition.EnumerateObject().Any(property => property.Name is not ("condition" or "predicate")))
                return false;

            return Location(entity, condition.GetProperty("predicate"));
        }

        return false;
    }

    private static bool Location(IEntity entity, JsonElement predicate, Vector? position = null)
    {
        var origin = position is Vector blockPosition ? (VectorD)blockPosition : entity.Position;
        foreach (var property in predicate.EnumerateObject())
        {
            if (property.Name == "dimension")
            {
                if (entity.Level.DimensionName != AdvancementsRegistry.Qualify(property.Value.GetString()!))
                    return false;
            }
            else if (property.Name == "position")
            {
                foreach (var axis in property.Value.EnumerateObject())
                {
                    var coordinate = axis.Name switch
                    {
                        "x" => origin.X,
                        "y" => origin.Y,
                        "z" => origin.Z,
                        _ => double.NaN
                    };
                    if (!Range(coordinate, axis.Value))
                        return false;
                }
            }
            else if (property.Name == "smokey")
            {
                if (entity.Level is not WorldData.AbstractLevel level
                    || WorldData.CampfireSmoke.Reaches(level, (Vector)origin.Floor()) != property.Value.GetBoolean())
                {
                    return false;
                }
            }
            else if (property.Name == "block")
            {
                var block = new MobTerrain(entity.Level).GetBlock((Vector)origin.Floor());
                if (block is null || !Block(block, property.Value))
                    return false;
            }
            else
            {
                return false;
            }
        }

        return true;
    }

    private static bool Block(IBlock block, JsonElement predicate) => predicate.EnumerateObject().All(property =>
        property.Name switch
        {
            "blocks" => LootTableJson.MatchesRegistrySet(property.Value, "block", block.UnlocalizedName, block.RegistryId),
            "state" => LootTableJson.MatchesProperties(block.GetProperties(), property.Value),
            _ => false
        });

    private static bool NumberRange(JsonElement predicate) => predicate.ValueKind == JsonValueKind.Number
        || predicate.ValueKind == JsonValueKind.Object
            && predicate.EnumerateObject().All(property => property.Name is "min" or "max"
                && property.Value.ValueKind == JsonValueKind.Number);

    private static bool Range(double value, JsonElement predicate) => double.IsFinite(value) && NumberRange(predicate)
        && (predicate.ValueKind == JsonValueKind.Number ? value == predicate.GetDouble()
            : (!predicate.TryGetProperty("min", out var min) || value >= min.GetDouble())
                && (!predicate.TryGetProperty("max", out var max) || value <= max.GetDouble()));

    public static string? EntityIdentifier(IEntity entity) => entity is Entities.Entity concrete
        ? concrete.Definition?.Identifier ?? (concrete.Type is EntityType type ? EntityNbt.TypeId(type) : null)
        : null;
}
