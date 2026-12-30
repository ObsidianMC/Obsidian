using Obsidian.Nbt;
using Obsidian.WorldData;

namespace Obsidian.Entities;

public class AgeableMob : PathfinderMob, IAgeable, IAgeLockable
{
    // Base-layout counts keep inherited offsets aligned without a mutable cursor during concurrent writes.
    protected const byte AgeableMetadataCount = MobMetadataCount + 2;

    // Vanilla's BABY_START_AGE: how young a baby starts, in ticks to growing up.
    internal const int BabyStartAge = -24000;

    protected virtual int StartingBabyAge => BabyStartAge;

    private bool legacyBaby;

    /// <summary>
    /// The mob's age in ticks, below 0 while it's a baby. Crossing 0 either way reaches vanilla's age boundary
    /// (<see cref="AgeBoundaryReached"/>), as vanilla's <c>setAge</c> does, whether the mob grows, a load sets its age
    /// or a plugin makes it a baby or an adult.
    /// </summary>
    public int Age
    {
        get => age;
        internal set
        {
            var wasBaby = age < 0;
            age = value;
            if (wasBaby != value < 0)
                AgeBoundaryReached();
        }
    }

    private int age;

    /// <summary>
    /// Vanilla's <c>ageBoundaryReached</c>: the mob's age just crossed 0, so it became a baby or grew up. It runs on the
    /// thread that set the age, under no lock.
    /// </summary>
    private protected virtual void AgeBoundaryReached()
    {
    }

    /// <summary>
    /// Vanilla's <c>forcedAge</c>: the growth feeding forced on a baby, which it keeps as its age once it's grown, and
    /// saves as <c>ForcedAge</c>.
    /// </summary>
    internal int ForcedAge { get; set; }

    private const int GrowthParticleTicks = 40;

    private static readonly ParticleData GrowthParticle =
        new ParticleDefinition((int)ParticleType.HappyVillager, "minecraft:happy_villager");

    // Vanilla's forcedAgeTimer: how long a fed baby still shows that it grew.
    private int growthParticleTicks;

    /// <summary>
    /// Whether a golden dandelion paused the mob's growing up (vanilla's <c>AgeLocked</c>), which clients are told.
    /// </summary>
    public bool AgeLocked { get; set; }

    public virtual bool IsBaby
    {
        get => HasAi ? Age < 0 : legacyBaby;
        set
        {
            legacyBaby = value;
            Age = value ? StartingBabyAge : 0;
        }
    }

    bool IAgeLockable.CanLockAge => IsBaby;

    int IAgeLockable.AgeLockTimer { get; set; }

    protected override float DimensionScale => HasAi && IsBaby ? 0.5f : 1;

    /// <summary>
    /// Vanilla's <c>canAgeUp</c>: a baby grows up unless a golden dandelion locked its age.
    /// </summary>
    internal bool CanAgeUp => IsBaby && !AgeLocked;

    void IAgeLockable.ToggleAgeLock()
    {
        AgeLocked = !AgeLocked;
        Age = StartingBabyAge;
        ((IAgeLockable)this).AgeLockTimer = AgeLocks.ParticleTicks;
        SynchronizeMetadata();
    }

    /// <summary>
    /// Vanilla's <c>ageUp</c> with <c>forced</c>: <paramref name="ticks"/> more growth, short of growing up past 0; the
    /// growth is remembered when forced, and a baby that grew up takes the forced growth as its age.
    /// All growth respects the age lock.
    /// </summary>
    internal void Grow(int ticks, bool forced = false)
    {
        if (!CanAgeUp)
            return;

        var before = Age;
        Age = Math.Min(0, Age + ticks);
        if (forced)
        {
            ForcedAge += Age - before;
            if (this.growthParticleTicks == 0)
                this.growthParticleTicks = GrowthParticleTicks;
        }

        if (Age == 0)
            Age = ForcedAge;
    }

    internal override async ValueTask<bool> InteractAsync(IPlayer player, InteractionHand hand) =>
        await AgeLocks.TryToggleAsync(this, player, hand) || await base.InteractAsync(player, hand);

    // Vanilla's AgeableMob.aiStep, after LivingEntity's (its move and push): a living baby grows unless its age is
    // locked, a living adult's breeding cooldown runs out, and the age lock's particles go on until the mob is removed.
    private protected override async ValueTask AfterTravelAsync()
    {
        await base.AfterTravelAsync();
        this.TickGrowthParticles();
        if (Alive)
        {
            var wasBaby = IsBaby;
            if (CanAgeUp)
                Age++;
            else if (Age > 0)
                Age--;

            if (wasBaby != IsBaby)
                SynchronizeMetadata();
        }

        AgeLocks.Tick(this, this);
    }

    // Every fourth tick a particle shows somewhere around the mob, at a spot drawn from its random as vanilla's
    // getRandomX(1), getRandomY() and getRandomZ(1) do, so that its later draws stay in step.
    private void TickGrowthParticles()
    {
        if (this.growthParticleTicks <= 0)
            return;

        if (this.growthParticleTicks % 4 == 0 && Level is AbstractLevel level)
        {
            var x = Position.X + (Random.NextDouble() * 2 - 1) * Dimension.Width;
            var y = Position.Y + Dimension.Height * Random.NextDouble() + 0.5;
            var z = Position.Z + (Random.NextDouble() * 2 - 1) * Dimension.Width;
            level.SpawnParticles(GrowthParticle, new VectorD(x, y, z), 1, default, 0);
        }

        this.growthParticleTicks--;
    }

    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);

        writer.WriteEntityMetadataType(MobMetadataCount, EntityMetadataType.Boolean);
        writer.WriteBoolean(IsBaby);

        writer.WriteEntityMetadataType(MobMetadataCount + 1, EntityMetadataType.Boolean);
        writer.WriteBoolean(AgeLocked);
    }

    /// <summary>
    /// Vanilla's <c>canBeABaby</c>: whether the mob has a baby form. The age of one without isn't saved or loaded.
    /// </summary>
    internal virtual bool CanBeBaby => true;

    // Vanilla's addAdditionalSaveData for mobs that can be babies: Age, ForcedAge and AgeLocked.
    internal override void WriteNbt(NbtCompound tag)
    {
        base.WriteNbt(tag);
        if (!CanBeBaby)
        {
            // An older save may have had them, and the save starts from the tags the mob was loaded with.
            tag.Remove("Age");
            tag.Remove("ForcedAge");
            tag.Remove("AgeLocked");
            return;
        }

        tag.Set(new NbtTag<int>("Age", HasAi ? Age : this.IsBaby ? StartingBabyAge : 0));
        tag.Set(new NbtTag<int>("ForcedAge", ForcedAge));
        tag.Set(new NbtTag<bool>("AgeLocked", AgeLocked));
    }

    internal override void ReadNbt(NbtCompound tag)
    {
        base.ReadNbt(tag);
        if (!CanBeBaby)
            return;

        if (HasAi)
            Age = tag.TryGetNumber<int>("Age", out var age) ? age : 0;
        else
            this.IsBaby = tag.TryGetNumber<int>("Age", out var legacyAge) && legacyAge < 0;

        ForcedAge = tag.TryGetNumber<int>("ForcedAge", out var forced) ? forced : 0;
        AgeLocked = tag.TryGetBool("AgeLocked", out var locked) && locked;
    }
}
