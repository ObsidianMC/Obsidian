using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.Entities.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.WorldData;

namespace Obsidian.Entities;

/// <summary>
/// The allay's brain: a core activity that swims, panics, looks, flies and counts its two cooldowns down, and an idle
/// activity that fetches wanted items, delivers them to its note block or player, stays near that target, or strolls.
/// </summary>
internal static class AllayAi
{
    private const int NoteBlockMemoryTicks = 600;
    private const int PickupCooldownTicks = 60;
    private const float DeliverySpeed = 2.25f;
    private const double PlayerRange = 64;
    private const double NoteBlockRange = 1024;

    // Vanilla's THROW_SOUND_PITCHES. A level draw picks one, so the count and order have to match.
    private static readonly float[] ThrowPitches =
        [0.5625f, 0.625f, 0.75f, 0.9375f, 1, 1, 1.125f, 1.25f, 1.5f, 1.875f, 2, 2.25f, 2.5f, 3, 3.75f, 4];

    private static readonly BrainActivity[] Activities = [BrainActivity.Idle];

    public static MobBrain CreateBrain(Allay allay)
    {
        allay.MemoryStore.Register(VanillaMemories.LikedPlayer);
        allay.MemoryStore.Register(VanillaMemories.LikedNoteblock);

        BrainSensor[] sensors =
        [
            new NearestLivingEntitiesSensor(),
            new NearestPlayersSensor(),
            new HurtBySensor(),
            new NearestWantedItemSensor(allay.WantsToPickUp),
        ];
        return new MobBrain(allay, sensors, [Core(), Idle()]);
    }

    public static void UpdateActivity(MobBrain brain) => brain.SetFirstValidActivity(Activities);

    /// <summary>Remembers a note block, or refreshes the one it already likes. Another one changes nothing.</summary>
    public static void HearNoteBlock(Allay allay, GlobalPos position)
    {
        var memories = allay.MemoryStore;
        if (memories.TryGet(VanillaMemories.LikedNoteblock, out var liked)
            && (liked.Dimension != position.Dimension || liked.Pos != position.Pos))
            return;

        memories.Set(VanillaMemories.LikedNoteblock, position);
        memories.Set(VanillaMemories.LikedNoteblockCooldownTicks, NoteBlockMemoryTicks);
    }

    /// <summary>
    /// Where the allay takes its items: above its note block while that is remembered, near and still there, or else
    /// its player. A note block that no longer counts is forgotten.
    /// </summary>
    internal static PositionTarget? DeliveryTarget(Mob mob)
    {
        var allay = (Allay)mob;
        var memories = allay.MemoryStore;
        if (memories.TryGet(VanillaMemories.LikedNoteblock, out var note))
        {
            if (memories.Has(VanillaMemories.LikedNoteblockCooldownTicks) && NoteBlockCounts(allay, note))
                return new PositionTarget.Block(note.Pos + new Vector(0, 1, 0));

            memories.Erase(VanillaMemories.LikedNoteblock);
        }

        return LikedPlayer(allay) is IPlayer player ? new PositionTarget.Entity(player, true) : null;
    }

    private static bool NoteBlockCounts(Allay allay, GlobalPos note) =>
        IsNearRememberedNote(allay, note) && allay.Terrain.GetBlock(note.Pos)?.RegistryId == BlockIds.NoteBlock;

    internal static bool IsNearRememberedNote(Allay allay, GlobalPos note)
    {
        var offset = note.Pos - (Vector)allay.Position.Floor();
        return note.Dimension == allay.Level.DimensionName
            && Math.Abs(offset.X) <= NoteBlockRange
            && Math.Abs(offset.Y) <= NoteBlockRange
            && Math.Abs(offset.Z) <= NoteBlockRange;
    }

    private static IPlayer? LikedPlayer(Allay allay)
    {
        if (!allay.MemoryStore.TryGet(VanillaMemories.LikedPlayer, out var uuid))
            return null;

        return allay.Level.FindEntity(uuid) is IPlayer { GameMode: not GameMode.Spectator } player
            && (player.Position - allay.Position).MagnitudeSquared() < PlayerRange * PlayerRange
                ? player
                : null;
    }

    private static ActivityGraph Core() => new(
        BrainActivity.Core,
        [
            (0, new SwimBehavior(0.8f)),
            (1, new AnimalPanicBehavior(2.5f)),
            (2, new LookAtTargetBehavior(45, 90)),
            (3, new MoveToTargetBehavior()),
            (4, new CountDownCooldownBehavior(VanillaMemories.LikedNoteblockCooldownTicks)),
            (5, new CountDownCooldownBehavior(VanillaMemories.ItemPickupCooldownTicks)),
        ],
        [],
        []);

    private static ActivityGraph Idle()
    {
        var wander = new GateBehavior(
            "run_one",
            [],
            [],
            shuffled: true,
            runOne: true,
            [
                (FlyingBehaviors.FlyStroll(1), 2),
                (AnimalBehaviors.WalkToLookTarget(1, 3), 2),
                (new DoNothingBehavior(30, 60), 1),
            ]);

        return new ActivityGraph(
            BrainActivity.Idle,
            [
                (0, ItemCarrierBehaviors.GoToWantedItem(1.75f, 32)),
                (1, new DeliverItemsBehavior(
                    DeliveryTarget,
                    mob => !((Allay)mob).Carried.IsAir,
                    Throw,
                    DeliverySpeed)),
                (2, ItemCarrierBehaviors.StayCloseTo(DeliveryTarget, 4, 16, DeliverySpeed)),
                (3, AnimalBehaviors.LookAtSometimes(6, 30, 60)),
                (4, wander),
            ],
            [],
            []);
    }

    // The spawn can run a plugin's handler, so it's deferred: it runs once this behaviour returns, before the next one
    // in the pass. The item leaves the allay only then, so a pass interrupted before that keeps it. The sound's draws
    // follow the throw as vanilla's do.
    private static void Throw(BrainContext context, VectorD target)
    {
        var allay = (Allay)context.Mob;
        context.Mob.Brain!.Defer(() =>
        {
            if (!allay.CanGoOnIn(context.Level) || !allay.TryThrowCarried(1, target + new VectorD(0, 1, 0)))
                return default;

            if (context.GameTime % 7 == 0 && context.Level.GrowthRandom.NextDouble() < 0.9)
            {
                // Vanilla plays it through the level, so a silent allay's throw is heard too. It's queued like the
                // allay's other sounds, so they reach a client in the order they were made.
                var level = context.Level;
                var pitch = ThrowPitches[context.NextLevelInt(ThrowPitches.Length)];
                level.PacketBroadcaster.QueuePacketToLevelInRange(level, allay.Position, new SoundEntityPacket
                {
                    SoundLocation = "minecraft:entity.allay.item_thrown",
                    EntityId = allay.EntityId,
                    Category = SoundCategory.Neutral,
                    Volume = 1,
                    Pitch = pitch,
                    Seed = level.NextSoundSeed(),
                });
            }

            context.Memories.Set(VanillaMemories.ItemPickupCooldownTicks, PickupCooldownTicks);
            return default;
        });
    }
}

/// <summary>
/// Vanilla's hovering flying control: each request turns the allay to the position and sets its forward and vertical
/// input. Without a request the input is cleared, while the last speed stays.
/// </summary>
internal sealed class AllayMoveControl(Allay allay) : MoveControl(allay)
{
    internal VectorD LastWaypoint { get; private set; }

    internal override void Tick()
    {
        FadeInput();
        if (WantedPosition is VectorD wanted)
        {
            this.LastWaypoint = wanted;
            Wait();
            allay.NoGravity = true;
            this.FlyToward(wanted);
        }
        else
        {
            vertical = 0;
            forward = 0;
        }

        Acceleration = RelativeInput(Speed);
    }

    private void FlyToward(VectorD wanted)
    {
        var offset = wanted - allay.Position;
        if (offset.MagnitudeSquared() < 2.5000003E-7F)
        {
            vertical = 0;
            forward = 0;
            return;
        }

        var wantedYaw = (float)(AI.JavaMath.Atan2(offset.Z, offset.X) * LookControl.DegreesPerRadian) - 90.0F;
        allay.Yaw = TurnTowards(allay.Yaw, wantedYaw, 90.0F);

        var grounded = allay.MovementFlags.HasFlag(MovementFlags.OnGround);
        var attribute = grounded ? "minecraft:generic.movement_speed" : "minecraft:generic.flying_speed";
        var speed = (float)(SpeedModifier * allay.GetAttributeValueDouble(attribute));
        SetSpeed(speed);

        var horizontal = Math.Sqrt(offset.X * offset.X + offset.Z * offset.Z);
        if (Math.Abs(offset.Y) > 1.0E-5F || horizontal > 1.0E-5F)
            vertical = offset.Y > 0 ? speed : -speed;
    }
}
