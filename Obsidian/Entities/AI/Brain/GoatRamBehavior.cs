using Obsidian.API.AI;
using Obsidian.Net.Packets.Play.Clientbound;

namespace Obsidian.Entities.AI.Brain;

internal sealed class GoatRamBehavior() : TimedBehavior(
    "goat_ram",
    [
        (VanillaMemories.RamTarget, MemoryState.Present),
        (VanillaMemories.RamCooldownTicks, MemoryState.Absent),
    ],
    200,
    200)
{
    private VectorD knockbackDirection;
    private bool hitStarted;

    protected override void Start(in BrainContext context)
    {
        this.hitStarted = false;
        if (!context.Memories.TryGet(VanillaMemories.RamTarget, out var destination))
            return;

        var origin = context.Mob.Position.Floor();
        this.knockbackDirection = HorizontalDirection(destination - origin);
        var target = new PositionTarget.Block((Vector)destination.Floor());
        context.Memories.Set(VanillaMemories.WalkTarget, new WalkTarget(target, 3, 0));
    }

    protected override bool CanContinue(in BrainContext context) => context.Memories.Has(VanillaMemories.RamTarget);

    protected override void Tick(in BrainContext context)
    {
        var goat = (Goat)context.Mob;
        if (this.hitStarted)
        {
            FinishRam(context, goat);
            this.hitStarted = false;
            return;
        }

        var bounds = goat.BoundingBox;
        // Include origins outside the impact box whose living hitboxes can still reach into it.
        var victims = context.Level.GetEntitiesInRange(goat.Position, 16,
            entity => entity is Living living && MobTerrain.Overlaps(bounds, living.CurrentBox));
        var victim = victims.Cast<Living>().FirstOrDefault(target => PrepareGoatRamBehavior.CanRam(goat, target));
        if (victim is not null)
        {
            var hitContext = context;
            this.hitStarted = true;
            goat.Brain!.Defer(() => this.HitAsync(hitContext, goat, victim));
            return;
        }

        var probe = (Vector)(goat.Position + HorizontalDirection(goat.Motion)).Floor();
        if (BreaksHorn(goat, probe) || BreaksHorn(goat, probe + new Vector(0, 1, 0)))
        {
            goat.PlaySound(goat.GoatSound("ram_impact"));
            if (goat.TryDropHorn())
                goat.PlaySound("minecraft:entity.goat.horn_break");

            FinishRam(context, goat);
            return;
        }

        if (!context.Memories.TryGet(VanillaMemories.WalkTarget, out var walk)
            || !context.Memories.TryGet(VanillaMemories.RamTarget, out var destination)
            || (AnimalBehaviors.PositionOf(walk.Target) - destination).MagnitudeSquared() < 0.25 * 0.25)
        {
            FinishRam(context, goat);
        }
    }

    // A hit a plugin interrupted leaves its ram unfinished; if the run time is over before the goat goes on, the ram
    // ends here instead of starting again from its target.
    protected override void Finish(in BrainContext context)
    {
        if (this.hitStarted && context.Memories.Has(VanillaMemories.RamTarget))
            FinishRam(context, (Goat)context.Mob);

        this.hitStarted = false;
    }

    private async ValueTask HitAsync(BrainContext context, Goat goat, Living victim)
    {
        var result = new Living.HitResult();
        await victim.DamageCombatAsync(goat, goat.AttackDamage, CombatDamageKind.Melee, result: result);
        if (!goat.CanGoOnIn(context.Level))
            return;

        if (result.Accepted)
        {
            await CombatEffects.PostAttackAsync(goat, victim, null);
            if (!goat.CanGoOnIn(context.Level))
                return;
        }

        if (victim is not (Mob { IsRemoved: true } or ArmorStand { IsRemoved: true })
            && ReferenceEquals(victim.Level, context.Level)
            && ReferenceEquals(context.Level.FindEntity(victim.Uuid), victim))
        {
            this.PushVictim(goat, victim);
        }

        FinishRam(context, goat);
        goat.PlaySound(goat.GoatSound("ram_impact"));
    }

    private void PushVictim(Goat goat, Living victim)
    {
        var boost = 0.25f * (EffectLevel(goat, PotionEffect.Speed) - EffectLevel(goat, PotionEffect.Slowness));
        var speedFactor = Math.Clamp(goat.MoveControl.Speed * 1.65f, 0.2f, 3) + boost;
        var strength = speedFactor * (goat.IsBaby ? 1.0 : 2.5);
        var random = victim is Mob mob ? mob.Random : Random.Shared;
        var push = CombatEffects.KnockbackMotion(victim, this.knockbackDirection, strength, overlapRandom: random);
        if (push is not VectorD motion)
            return;

        victim.Motion = motion;
        victim.PacketBroadcaster.QueuePacketToLevelInRange(victim.Level, victim.Position, new SetEntityMotionPacket
        {
            EntityId = victim.EntityId,
            Velocity = new Velocity(motion.X, motion.Y, motion.Z),
        });
    }

    private static int EffectLevel(Mob mob, PotionEffect effect) =>
        mob.ActivePotionEffects.TryGetValue((int)effect - 1, out var active) ? active.EffectData.Amplifier + 1 : 0;

    private static VectorD HorizontalDirection(VectorD vector)
    {
        var horizontal = new VectorD(vector.X, 0, vector.Z);
        return horizontal.MagnitudeSquared() < 1e-10 ? VectorD.Zero : horizontal.Normalize();
    }

    private static bool BreaksHorn(Goat goat, Vector cell) =>
        goat.Terrain.GetBlock(cell) is IBlock block && TagsRegistry.Block.SnapsGoatHorn.Entries.Contains(block.RegistryId);

    private static void FinishRam(in BrainContext context, Goat goat)
    {
        goat.SendEntityEvent(PrepareGoatRamBehavior.RaiseHead);
        var (min, max) = GoatAi.RamCooldown(goat);
        var cooldown = min + context.NextLevelInt(max - min + 1);
        context.Memories.Set(VanillaMemories.RamCooldownTicks, cooldown);
        context.Memories.Erase(VanillaMemories.RamTarget);
    }
}
