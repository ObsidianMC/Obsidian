using Obsidian.API;
using Obsidian.API.AI;
using Obsidian.API.Effects;
using Obsidian.API.Inventory;
using Obsidian.API.Utilities.Concurrency;
using Obsidian.API.World;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Obsidian.Tests.Fakes;
public sealed class FakePlayer : IPlayer
{
    public Obsidian.API.Registry.Codecs.Dialogs.DialogElement? CurrentDialog { get; private set; }
    public ValueTask ShowDialogAsync(Obsidian.API.Registry.Codecs.Dialogs.DialogElement dialog)
    {
        dialog.Validate();
        CurrentDialog = dialog;
        return ValueTask.CompletedTask;
    }
    public ValueTask ClearDialogAsync()
    {
        CurrentDialog = null;
        return ValueTask.CompletedTask;
    }

    public byte CurrentContainerId => 0;

    public IClient Client => throw new NotImplementedException();

    public IScoreboard CurrentScoreboard { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
    public PlayerInput Input { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }

    public ConcurrentHashSet<long> LoadedChunks => throw new NotImplementedException();

    public Container Inventory { get; set; } = new(45);

    public Container EnderInventory { get; set; } = new(18);

    public BaseContainer OpenedContainer { get; set; }
    public ItemStack CarriedItem { get; set; }

    public List<short> DraggedSlots { get; } = [];

    public List<SkinProperty> SkinProperties { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
    public ClientInformation ClientInformation { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }

    public string Username => throw new NotImplementedException();

    public Vector? LastDeathLocation { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }

    public string ClientIP => throw new NotImplementedException();

    public GameMode GameMode { get; set; }

    public PlayerAbility Abilities { get; set; }
    public bool IsDragging { get; set; }
    public DraggingState DragStart { get; set; }
    public bool Sleeping { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
    public bool InHorseInventory { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
    public short AttackTime { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
    public short DeathTime { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
    public short HurtTime { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
    public short SleepTimer { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
    public short CurrentHeldItemSlot { get; set; }
    public int TeleportId { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }

    public int Ping => throw new NotImplementedException();

    public int FoodLevel { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
    public int FoodTickTimer { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
    public int XpLevel { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
    public int XpTotal { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
    public float XpP { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
    public bool Respawning => false;
    public IServer Server { get; set; } = null!;
    public Microsoft.Extensions.Logging.ILogger Logger => Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

    public double HeadY { get; set; }

    public float Absorption { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
    public float FallDistance { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
    public float FoodExhaustionLevel { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
    public float FoodSaturationLevel { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
    public LivingBitMask LivingBitMask { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }

    public uint ActiveEffectColor => throw new NotImplementedException();

    public bool AmbientPotionEffect { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }

    public bool Alive => throw new NotImplementedException();

    public int AbsorbedArrows { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
    public int AbsorbtionAmount { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
    public Vector? BedBlockPosition { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }

    public IReadOnlyDictionary<int, EffectWithCurrentDuration> ActivePotionEffects => throw new NotImplementedException();

    public ILevel Level => throw new NotImplementedException();

#pragma warning disable CS0618 // Supports the legacy path-search contract.
    public INavigator Navigator { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
#pragma warning restore CS0618
#pragma warning disable CS0618 // Implements the obsolete IEntity.GoalController.
    public IGoalController GoalController { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
#pragma warning restore CS0618
    public Guid Uuid { get; set; }
    public VectorD LastPosition { get; set; }
    public VectorD Position { get;set; }
    public float Pitch { get; set; }
    public float Yaw { get; set; }

    public int EntityId => 0;

    public Pose Pose { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }

    public EntityType? Type => throw new NotImplementedException();
    public API.Entities.EntityDefinition? Definition => null;

    public BoundingBox BoundingBox => throw new NotImplementedException();

    public EntityDimension Dimension => throw new NotImplementedException();

    public short Air { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
    public float Health { get; set; } = 20;
    public ChatMessage CustomName { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }

    public string TranslationKey => throw new NotImplementedException();

    public bool CustomNameVisible { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }

    public bool Silent => throw new NotImplementedException();

    public bool NoGravity => throw new NotImplementedException();

    public MovementFlags MovementFlags => throw new NotImplementedException();

    public bool Sneaking { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
    public bool Sprinting { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }

    public bool Glowing => throw new NotImplementedException();

    public bool Invisible => throw new NotImplementedException();

    public bool Burning => throw new NotImplementedException();

    public bool Swimming { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
    public bool FlyingWithElytra { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }

    public bool Summonable => throw new NotImplementedException();

    public bool IsFireImmune => throw new NotImplementedException();

    public void AddPotionEffect(int effectId, int duration, int amplifier = 0, EntityEffectFlags effectFlags = EntityEffectFlags.None) =>
        throw new NotImplementedException();
    public void ClearPotionEffects() => throw new NotImplementedException();
    public ValueTask DamageAsync(IEntity source, float amount = 1) => throw new NotImplementedException();
    public bool SendPacket(IClientboundPacket packet) => throw new NotImplementedException();
    public ValueTask QueuePacketAsync(IClientboundPacket packet) => throw new NotImplementedException();
    public ValueTask DisconnectAsync(ChatMessage reason) => throw new NotImplementedException();
    public ValueTask DisplayScoreboardAsync(IScoreboard scoreboard, DisplaySlot position) => throw new NotImplementedException();
    public float GetAttributeValue(string attributeResourceName) => throw new NotImplementedException();
    public IEnumerable<IEntity> GetEntitiesNear(float distance) => throw new NotImplementedException();
    public ItemStack GetHeldItem() => this.Inventory.GetItem(this.CurrentHeldItemSlot) ?? ItemStack.Air;
    public VectorF GetLookDirection() => throw new NotImplementedException();
    public ItemStack GetOffHandItem() => throw new NotImplementedException();
    public Task<bool> GrantPermissionAsync(string permission) => throw new NotImplementedException();
    public bool HasAllPermissions(IEnumerable<string> permissions) => throw new NotImplementedException();
    public bool HasAnyPermission(IEnumerable<string> permissions) => throw new NotImplementedException();
    public bool HasAttribute(string attributeResourceName) => throw new NotImplementedException();
    public bool HasPermission(string permission) => throw new NotImplementedException();
    public bool HasPotionEffect(int effectId) => throw new NotImplementedException();
    public bool IsInRange(IEntity entity, float distance) => throw new NotImplementedException();
    public ValueTask KickAsync(ChatMessage reason) => throw new NotImplementedException();
    public ValueTask KickAsync(string reason) => throw new NotImplementedException();
    public ValueTask KillAsync(IEntity source) => throw new NotImplementedException();
    public ValueTask KillAsync(IEntity source, ChatMessage message) => throw new NotImplementedException();
    public Task LoadAsync(bool loadFromPersistentWorld = true) => throw new NotImplementedException();
    public ValueTask OpenInventoryAsync(BaseContainer container) => throw new NotImplementedException();
    public ValueTask RemoveAsync() => throw new NotImplementedException();
    public void RemovePotionEffect(int effectId) => throw new NotImplementedException();
    public Task RespawnAsync(DataKept dataKept = DataKept.Metadata) => throw new NotImplementedException();

    public Task<bool> TeleportToDimensionAsync(string dimension) => throw new NotImplementedException();
    public Task<bool> RevokePermissionAsync(string permission) => throw new NotImplementedException();
    public Task SaveAsync() => throw new NotImplementedException();
    public ValueTask SendActionBarAsync(string text) => throw new NotImplementedException();
    public ValueTask SendMessageAsync(ChatMessage message) => throw new NotImplementedException();
    public ValueTask SendMessageAsync(ChatMessage message, Guid sender, SecureMessageSignature messageSignature) =>
        throw new NotImplementedException();
    public ValueTask SendPlayerInfoAsync() => throw new NotImplementedException();
    public ValueTask SendSoundAsync(ISoundEffect soundEffect) => throw new NotImplementedException();
    public ValueTask SendSubtitleAsync(ChatMessage subtitle, int fadeIn, int stay, int fadeOut) => throw new NotImplementedException();
    public ValueTask SendTitleAsync(ChatMessage title, int fadeIn, int stay, int fadeOut) => throw new NotImplementedException();
    public ValueTask SendTitleAsync(ChatMessage title, ChatMessage subtitle, int fadeIn, int stay, int fadeOut) =>
        throw new NotImplementedException();
    public ValueTask SetActionBarTextAsync(ChatMessage message) => throw new NotImplementedException();
    public ValueTask SetGamemodeAsync(GameMode gamemode) => throw new NotImplementedException();
    public void SetHeadRotation(float headYaw) => throw new NotImplementedException();
    public void SetRotation(float yaw, float pitch, MovementFlags movementFlags) => throw new NotImplementedException();
    public void SpawnEntity(Velocity? velocity = null, int additionalData = 0) => throw new NotImplementedException();
    public ValueTask SpawnParticleAsync(ParticleData data) => throw new NotImplementedException();
    public ValueTask TeleportAsync(IWorld world) => throw new NotImplementedException();
    public ValueTask TeleportAsync(IEntity to) => throw new NotImplementedException();
    public ValueTask TeleportAsync(VectorD pos) => throw new NotImplementedException();
    public ValueTask TickAsync() => throw new NotImplementedException();
    public bool TryAddAttribute(string attributeResourceName, float value) => throw new NotImplementedException();
    public bool TryUpdateAttribute(string attributeResourceName, float newValue) => throw new NotImplementedException();
    public ValueTask UpdateAsync(VectorD position, MovementFlags movementFlags) => throw new NotImplementedException();
    public ValueTask UpdateAsync(VectorD position, float yaw, float pitch, MovementFlags movementFlags) => throw new NotImplementedException();
    public ValueTask UpdateAsync(float yaw, float pitch, MovementFlags movementFlags) => throw new NotImplementedException();
    public Task<bool> UpdateChunksAsync(bool unloadAll = false, int distance = 0) => throw new NotImplementedException();
    public ValueTask UpdateDisplayNameAsync(string newDisplayName) => throw new NotImplementedException();
    public ValueTask UpdatePlayerInfoAsync() => throw new NotImplementedException();
    public void Write(INetStreamWriter writer) => throw new NotImplementedException();
    public ValueTask<bool> AttackAsync(IEntity target, bool sneaking = false) => throw new NotImplementedException();
    public ValueTask<bool> InteractAsync(IEntity target, InteractionHand hand = InteractionHand.MainHand, bool sneaking = false) =>
        throw new NotImplementedException();
    public ValueTask UseItemAsync(InteractionHand hand = InteractionHand.MainHand) => throw new NotImplementedException();
    public ValueTask ReleaseUsingItemAsync() => throw new NotImplementedException();
    public void StopUsingItem() => throw new NotImplementedException();
    public ValueTask StabAsync() => throw new NotImplementedException();
    public ValueTask GiveExperienceAsync(int points) => throw new NotImplementedException();
    public bool TryStartGliding() => throw new NotImplementedException();
}
