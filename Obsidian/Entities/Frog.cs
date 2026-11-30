using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.Entities.AI;
using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:frog")]
public sealed partial class Frog : FarmAnimal
{
    // Vanilla's Frog.getHeadRotSpeed and getMaxHeadYRot.
    internal override int HeadRotationSpeed => 35;

    internal override int MaxHeadYawOffset => 5;

    // Vanilla's FrogLookControl.resetXRotOnTick: a frog using its tongue keeps its pitch.
    internal override bool ResetsPitchOnTick => Pose != Pose.UsingTongue;

    private int jumpCooldown;
    public Frog()
    {
        Type = EntityType.Frog;
        SetPathfindingMalus(AI.PathType.WATER, 4);
        SetPathfindingMalus(AI.PathType.TRAPDOOR, -1);

        // Vanilla's FrogPathNavigation: amphibious navigation preferring shallow water.
        NavigationBackend.Kind = AI.NavigationKind.Frog;
    }
    public int Variant { get; internal set; } = 1;
    public bool Pregnant { get; internal set; }
    internal override bool SwimmingNavigation => true;
    internal override float MovementSpeed => base.MovementSpeed * 0.2f;
    protected override bool UsesFloatGoal => false;
    protected override bool TakesFallDamage => false;
    protected override float DimensionScale => 1;
    protected override string? SoundName => "frog";

    protected override bool CanEat(ItemStack? item) =>
        !Pregnant && item is { Count: > 0, Holder.Id: ItemIds.SlimeBall };

    protected override void FinalizeSpawn() => SelectVariant();

    internal void SelectVariant()
    {
        var (x, z) = Position.ToChunkCoord();
        if (Level is Obsidian.WorldData.AbstractLevel level && level.GetLoadedChunk(x, z) is { } chunk)
        {
            var biome = chunk.GetBiome((int)Position.X, (int)Position.Y, (int)Position.Z);
            Variant = TagsRegistry.Worldgen.Biome.SpawnsColdVariantFrogs.Entries.Contains(biome.Id) ? 0 :
                TagsRegistry.Worldgen.Biome.SpawnsWarmVariantFrogs.Entries.Contains(biome.Id) ? 2 : 1;
        }
    }

    protected override void ConfigureAi(IAiBuilder ai)
    {
        base.ConfigureAi(ai);
        ai.Goals.Add(1, "minecraft:melee_attack", new MeleeAttackGoal(this, 1.2));
        ai.Goals.Add(5, "minecraft:seek_water", new SeekWaterGoal(this));
        ai.TargetGoals.Add(
            1,
            "minecraft:nearest_attackable_target",
            new NearestAttackableTargetGoal(this, target => target is Slime { Size: 1 }));
    }

    protected override IEntity CreateOffspring(Animal mate)
    {
        Pregnant = true;
        return this;
    }

    protected internal override async ValueTask PerformMeleeAttackAsync(IEntity target)
    {
        if (target is not Slime { Size: 1 } prey)
            return;
        Pose = Pose.UsingTongue;
        SynchronizeMetadata();
        await prey.RemoveAsync();
        if (prey is MagmaCube)
        {
            DropItem(Variant switch
            {
                0 => ItemsRegistry.VerdantFroglight,
                2 => ItemsRegistry.PearlescentFroglight,
                _ => ItemsRegistry.OchreFroglight
            });
        }
        else
        {
            DropItem(ItemsRegistry.SlimeBall);
        }
    }

    protected override VectorD Travel() => VolumeMovement.Travel(this, InWater);

    protected override async ValueTask TickMobAsync()
    {
        await base.TickMobAsync();
        if (MobBitMask.HasFlag(MobBitmask.NoAi))
            return;
        if (Pose == Pose.UsingTongue && AiTick % 10 == 0)
        {
            Pose = Pose.Standing;
            SynchronizeMetadata();
        }
        if (--jumpCooldown <= 0 && !InWater && Navigator is Navigator { IsNavigating: true })
        {
            JumpControl.Jump();
            jumpCooldown = Random.Next(100, 141);
            PlayMobSound("long_jump");
        }
        if (Pregnant && Level is Obsidian.WorldData.AbstractLevel level && AiTick % 20 == 0)
        {
            var origin = (Vector)Position.Floor();
            for (var x = -1; x <= 1; x++)
            {
                for (var z = -1; z <= 1; z++)
                {
                    var water = new Vector(origin.X + x, origin.Y - 1, origin.Z + z);
                    var above = new Vector(water.X, water.Y + 1, water.Z);
                    if (Terrain.GetBlock(water)?.RegistryId != BlockIds.Water || Terrain.GetBlock(above)?.IsAir != true)
                        continue;
                    // Placing it schedules its hatch (FrogspawnBlockBehavior).
                    await level.SetBlockAsync(above, BlocksRegistry.Frogspawn, true);
                    Pregnant = false;
                    PlayMobSound("lay_spawn");
                    return;
                }
            }
        }
    }

    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);
        writer.WriteEntityMetadataType(AgeableMetadataCount, EntityMetadataType.FrogVariant);
        writer.WriteVarInt(Variant);
        writer.WriteEntityMetadataType(AgeableMetadataCount + 1, EntityMetadataType.OptionalUnsignedVarInt);
        writer.WriteVarInt(AttackTarget == null ? 0 : AttackTarget.EntityId + 1);
    }

    protected override void WriteAdditionalSave(INbtWriter writer)
    {
        writer.WriteString("variant", Variant switch { 0 => "minecraft:cold", 2 => "minecraft:warm", _ => "minecraft:temperate" });
        writer.WriteBool("ObsidianPregnant", Pregnant);
    }

    protected override void ReadAdditionalSave(NbtCompound tag)
    {
        Variant = (tag.TryGetTagValue<string>("variant", out var savedvariant) ? savedvariant : null) switch { "minecraft:cold" => 0, "minecraft:warm" => 2, _ => 1 };
        Pregnant = tag.TryGetBool("ObsidianPregnant", out var pregnant) && pregnant;
    }
}
