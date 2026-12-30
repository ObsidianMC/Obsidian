using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.Entities.AI;

namespace Obsidian.Entities;

public class ChestedHorse : AbstractHorse
{
    protected const byte ChestedHorseMetadataCount = HorseMetadataCount + 1;

    // Vanilla gives donkey and mule foals a higher attachment before shrinking their dimensions by half.
    private protected VectorD ChestedHorsePassengerSeat(float adultSeatHeight, float adultModelHeight)
    {
        if (!this.IsBaby)
            return new VectorD(0, adultSeatHeight * (double)this.AttributeScale, 0);

        var height = (adultModelHeight + 0.03125f) * 0.5;
        return this.RotatePassengerAttachment(height * this.AttributeScale, -0.15625 * this.AttributeScale);
    }

    public bool HasChest { get; set; }
    internal override ValueTask<bool> InteractAsync(IPlayer player, InteractionHand hand) =>
        InteractWithSecondaryUseAsync(player, hand, player.Sneaking);

    internal override async ValueTask<bool> InteractWithSecondaryUseAsync(
        IPlayer player, InteractionHand hand, bool secondaryAction)
    {
        if (!Alive
            || player.Health <= 0
            || player.Level != Level
            || player.GameMode == GameMode.Spectator
            || !IsInRange(player, 4))
        {
            return false;
        }

        var item = hand == InteractionHand.OffHand ? player.GetOffHandItem() : player.GetHeldItem();
        if (HorseMask.HasFlag(HorseMask.Tamed)
            && !IsBaby
            && !HasChest
            && item is { Count: > 0, Holder.Id: ItemIds.Chest })
        {
            HasChest = true;
            await ConsumeInteractionItemAsync(player, hand);
            SynchronizeMetadata();
            return true;
        }
        return await base.InteractWithSecondaryUseAsync(player, hand, secondaryAction);
    }
    protected override async ValueTask OnDeathAsync(IEntity source)
    {
        await base.OnDeathAsync(source);
        if (HasChest) DropItem(ItemsRegistry.Chest);
        if (!IsBaby) DropItem(ItemsRegistry.Leather, Random.Next(0, 3));
    }
    protected override void WriteAdditionalSave(Obsidian.Nbt.Interfaces.INbtWriter writer) => writer.WriteBool("ChestedHorse", HasChest);
    protected override void ReadAdditionalSave(Obsidian.Nbt.NbtCompound tag) => HasChest = tag.TryGetBool("ChestedHorse", out var chest) && chest;

    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);

        writer.WriteEntityMetadataType(HorseMetadataCount, EntityMetadataType.Boolean);
        writer.WriteBoolean(HasChest);
    }
}

[MinecraftEntity("minecraft:llama")]
public partial class Llama : ChestedHorse
{
    private static readonly string[] carpetColors = ["white", "orange", "magenta", "light_blue", "yellow", "lime", "pink", "gray",
        "light_gray", "cyan", "purple", "blue", "brown", "green", "red", "black"];
    public int Strength { get; set; }
    public Llama() => Type = EntityType.Llama;

    // Llamas and trader llamas have the same rearward attachment, with separate foal dimensions.
    private protected override VectorD PassengerAttachmentPoint(int index, Entity passenger, int passengerCount)
    {
        var height = this.IsBaby ? (1.87f - 0.25f) * 0.5 : 1.37;
        var forward = this.IsBaby ? -0.3f * 0.5 : -0.3;
        var scale = this.AttributeScale;
        return this.RotatePassengerAttachment(height * scale, forward * scale);
    }

    protected override bool UsesAi => true;
    protected override bool CanBreedHorse => true;
    protected override string? SoundName => "llama";
    internal override bool PanicsWhenHurt => false;
    private protected override double LeashFollowSpeed => 2;
    protected override int MaximumTemper => 30;
    protected override bool SupportsSaddle => false;
    protected override bool IsBreedingFood(Item food) => food == ItemsRegistry.HayBlock;
    protected override bool CanEat(ItemStack? item) =>
        item is { Count: > 0, Holder.Id: ItemIds.Wheat or ItemIds.HayBlock };
    protected override void FinalizeSpawn()
    {
        Strength = Random.Next(1, Random.NextSingle() < 0.04f ? 6 : 4);
        Variant = (LlamaVariant)Random.Next(4);
        var health = 15 + Random.Next(8) + Random.Next(9);
        TryUpdateAttribute("minecraft:generic.max_health", health);
        Health = health;
    }
    protected override bool CanEatGrass => false;

    protected internal override bool CanPerformRearing => false;

    // Vanilla's Llama.registerGoals, in its order, in place of the horse's. It has no caravans to follow yet.
    protected override void ConfigureAi(IAiBuilder ai)
    {
        ai.Goals.Add(0, "minecraft:float", new FloatGoal(this));
        ai.Goals.Add(3, "minecraft:llama_spit", new LlamaSpitGoal(this));
        ai.Goals.Add(3, "minecraft:panic", new PanicGoal(this, 1.2));
        ai.Goals.Add(4, "minecraft:breed", new BreedGoal(this));
        ai.Goals.Add(5, "minecraft:tempt", new TemptGoal(this, IsTemptItem, 1.25));
        ai.Goals.Add(6, "minecraft:follow_parent", new FollowParentGoal(this));
        ai.Goals.Add(7, "minecraft:water_avoiding_random_stroll", new WaterAvoidingRandomStrollGoal(this, 0.7));
        ai.Goals.Add(8, "minecraft:look_at_player", new LookAtPlayerGoal(this, 6));
        ai.Goals.Add(9, "minecraft:random_look_around", new RandomLookAroundGoal(this));
        // Vanilla's Llama.registerGoals: LlamaHurtByTargetGoal, alerting no one.
        ai.TargetGoals.Add(1, "minecraft:hurt_by_target", new AI.HurtByTargetGoal(this));
        ai.TargetGoals.Add(
            2,
            "minecraft:nearest_attackable_target",
            new AI.NearestAttackableTargetGoal(
                this,
                target => target is Wolf { Tamed: false } && IsInRange(target, 16)));
    }
    private static bool IsTemptItem(ItemStack? item) =>
        item is { Count: > 0 } && TagsRegistry.Item.LlamaTemptItems.Entries.Contains(item.Holder.Id);

    protected override IEntity CreateOffspring(Animal mate)
    {
        var child = (Llama)base.CreateOffspring(mate);
        child.Strength = Random.Next(1, Math.Max(Strength, ((Llama)mate).Strength) + 1);
        if (Random.NextSingle() < 0.03f) child.Strength = Math.Min(5, child.Strength + 1);
        child.Variant = Random.Next(2) == 0 ? Variant : ((Llama)mate).Variant;
        child.SynchronizeMetadata();
        return child;
    }
    internal override async ValueTask<bool> InteractWithSecondaryUseAsync(
        IPlayer player, InteractionHand hand, bool secondaryAction)
    {
        if (!Alive
            || player.Health <= 0
            || player.Level != Level
            || player.GameMode == GameMode.Spectator
            || !IsInRange(player, 4))
        {
            return false;
        }

        var item = hand == InteractionHand.OffHand ? player.GetOffHandItem() : player.GetHeldItem();
        if (HorseMask.HasFlag(HorseMask.Tamed) && item is { Count: > 0 } && item.Holder.UnlocalizedName.EndsWith("_carpet", StringComparison.Ordinal))
        {
            var color = Array.FindIndex(carpetColors, candidate => item.Holder.UnlocalizedName == $"minecraft:{candidate}_carpet");
            if (color >= 0)
            {
                var old = GetEquipment(Obsidian.API.Inventory.EquipmentSlot.Body);
                if (!old.IsAir) DropItem(old);
                CarpetColor = color;
                await ConsumeInteractionItemAsync(player, hand);
                return true;
            }
        }
        return await base.InteractWithSecondaryUseAsync(player, hand, secondaryAction);
    }
    protected override void WriteAdditionalSave(Obsidian.Nbt.Interfaces.INbtWriter writer)
    {
        base.WriteAdditionalSave(writer);
        writer.WriteInt("Strength", Strength);
        writer.WriteInt("Variant", (int)Variant);
    }
    protected override void ReadAdditionalSave(Obsidian.Nbt.NbtCompound tag)
    {
        base.ReadAdditionalSave(tag);
        Strength = Math.Clamp((tag.TryGetNumber<int>("Strength", out var savedStrength) ? savedStrength : 0), 1, 5);
        Variant = (LlamaVariant)Math.Clamp((tag.TryGetNumber<int>("Variant", out var savedVariant) ? savedVariant : 0), 0, 3);
    }

    public int CarpetColor
    {
        get => Array.FindIndex(carpetColors, color => GetEquipment(Obsidian.API.Inventory.EquipmentSlot.Body)
            .Holder.UnlocalizedName == $"minecraft:{color}_carpet");
        set
        {
            if (value is < -1 or > 15)
                throw new ArgumentOutOfRangeException(nameof(value));
            SetEquipment(Obsidian.API.Inventory.EquipmentSlot.Body, value == -1 ? Obsidian.API.Inventory.ItemStack.Air :
                ItemsRegistry.GetSingleItem($"minecraft:{carpetColors[value]}_carpet"));
        }
    }

    public LlamaVariant Variant { get; set; }

    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);

        writer.WriteEntityMetadataType(ChestedHorseMetadataCount, EntityMetadataType.VarInt);
        writer.WriteVarInt(Strength);

        writer.WriteEntityMetadataType(ChestedHorseMetadataCount + 1, EntityMetadataType.VarInt);
        writer.WriteVarInt(Variant);
    }
}

public enum LlamaVariant : int
{
    CreamyLlama,

    WhiteLlama,

    BrownLlama,

    GrayLlama
}

[MinecraftEntity("minecraft:donkey")]
public sealed partial class Donkey : ChestedHorse
{
    public Donkey() => Type = EntityType.Donkey;

    private protected override VectorD PassengerAttachmentPoint(int index, Entity passenger, int passengerCount) =>
        this.ChestedHorsePassengerSeat(1.1125f, 1.5f);

    protected override bool UsesAi => true;
    protected override bool CanBreedHorse => true;
    protected override string? SoundName => "donkey";
    protected override void FinalizeSpawn()
    {
        var health = 15 + Random.Next(8) + Random.Next(9);
        TryUpdateAttribute("minecraft:generic.max_health", health);
        TryUpdateAttribute("minecraft:generic.movement_speed", 0.175f);
        TryUpdateAttribute("minecraft:horse.jump_strength", 0.5f);
        Health = health;
    }
}

internal sealed class LlamaSpitGoal(Llama llama) : AI.NavigationGoal(llama, 1.2)
{
    private long nextSpit;
    public override bool TickEveryTick => true;
    public override bool CanStart() => llama.AttackTarget is { Health: > 0 } target && llama.IsValidTarget(target);
    public override async ValueTask TickAsync()
    {
        if (llama.AttackTarget is not IEntity target)
            return;

        llama.LookControl.LookAt(target);
        if (!llama.IsInRange(target, 10) || !llama.CanSee(target))
        {
            MoveTo(target);
        }
        else
        {
            Navigation.Stop();
            if (llama.AiTick >= nextSpit)
            {
                nextSpit = llama.AiTick + 40;
                llama.Level.SpawnEntity(new MobProjectile(llama, EntityType.LlamaSpit, llama.EyePosition, target.Position + new VectorD(0, target.Dimension.Height / 3, 0) - llama.EyePosition));
                llama.PlayMobSound("spit");

                // A llama lets go after one spit, unless it's spitting at a wolf.
                if (target is not Wolf)
                    await llama.ChangeTargetAsync(null, TargetReason.Forgotten);
            }
        }
    }
}
