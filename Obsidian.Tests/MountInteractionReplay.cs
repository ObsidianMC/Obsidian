#nullable enable
using Obsidian.API;
using Obsidian.API.Inventory;
using Obsidian.API.Registries;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.Net.Packets.Play.Serverbound;
using Obsidian.Registries;
using Obsidian.Tests.Fakes;
using Obsidian.Tests.Utilities;
using Obsidian.WorldData;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;
using ServerPlayer = Obsidian.Entities.Player;

namespace Obsidian.Tests;

[Collection(nameof(PluginTagFiles))]
public sealed class MountInteractionReplay(ITestOutputHelper output)
{
    private static readonly VectorD target = new(8.5, 64, 8.5);
    private static readonly JsonSerializerOptions json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    [Fact]
    public async Task ReplayVanillaMountInteractions()
    {
        using var fixture = ReadFixture();
        var root = fixture.RootElement;
        Assert.Equal(ServerConstants.ProtocolDescription, root.GetProperty("version").GetString());

        await using var context = TestServerFactory.CreateServer($"mount-interactions-{Guid.NewGuid():N}");
        var world = context.World;
        var chunk = WorldBlockEntities.AddEmptyChunk(world);
        var user = TestServerFactory.CreateConnectedPlayer(context.Server, world, "CaptureUser", target);
        world.Players.TryAdd(user.Uuid, user);
        user.LoadedChunks.Add(0);

        var cases = root.GetProperty("cases");
        var entitySeed = root.GetProperty("entitySeed").GetInt64();
        var soundSeed = root.GetProperty("soundSeed").GetInt64();
        await FixtureCases.AssertAllAsync(cases.EnumerateArray(), input => input.GetProperty("name").GetString()!,
            async input =>
            {
                var actual = await ReplayAsync(world, chunk, user, input, entitySeed, soundSeed);
                var expected = input.GetProperty("observed");
                var observed = JsonSerializer.SerializeToElement(actual, json);
                var differences = new List<string>();
                foreach (var property in expected.EnumerateObject())
                {
                    var value = observed.GetProperty(property.Name);
                    if (property.Name == "dashZ" && Math.Abs(property.Value.GetDouble() - value.GetDouble()) < 1e-6)
                        continue;

                    if (!JsonElement.DeepEquals(property.Value, value))
                        differences.Add($"{property.Name}: expected {property.Value.GetRawText()}, got {value.GetRawText()}");
                }

                Assert.True(differences.Count == 0, string.Join("\n", differences));
            });

        output.WriteLine($"Replayed {cases.GetArrayLength()} vanilla mount and interaction cases.");
    }

    private static async Task<object> ReplayAsync(
        WorldData.World world, Chunk chunk, ServerPlayer user, JsonElement input, long entitySeed, long soundSeed)
    {
        var kind = input.GetProperty("kind").GetString();
        var water = Flag(input, "water");
        if (water)
            SetPool(chunk, BlocksRegistry.Water);

        var entity = CreateEntity(world, input, entitySeed);
        Assert.True(world.TryAddEntity(entity));
        if (water && entity is Mob mob)
        {
            // Advance the water state before seeding the action. AI and gravity cannot move the test mount.
            mob.NoGravity = true;
            mob.AiEnabled = false;
            var waterTicks = input.TryGetProperty("waterTicks", out var ticks) ? ticks.GetInt32() : 2;
            for (var tick = 0; tick < waterTicks; tick++)
                await mob.TickAsync();

            ((MobRandom)mob.Random).SetSeed(entitySeed);
        }

        var distance = input.TryGetProperty("distance", out var offset) ? offset.GetDouble() : 2;
        user.Position = target - new VectorD(distance, 0, 0);
        user.Inventory.SetItem(user.CurrentHeldItemSlot, null);
        user.Sneaking = false;

        var random = new LegacyRandomSource(soundSeed);
        world.SoundSeedRandom = random;
        try
        {
            return kind switch
            {
                "equip" or "clear" or "shear" => await SaddleAsync(world, user, (Mob)entity, input, kind, random),
                "charge" => Charge(user, (Camel)entity),
                "stand_take" or "stand_equip" => await StandAsync(world, user, (ArmorStand)entity, input, kind),
                "milk" => await MilkAsync(world, user, (Cow)entity),
                _ => throw new InvalidDataException($"Unknown case kind {kind}")
            };
        }
        finally
        {
            user.LeaveVehicle();
            foreach (var resident in world.GetNonPlayerEntitiesInRange(target, 4).ToArray())
                await world.DestroyEntityAsync(resident);

            if (water)
                SetPool(chunk, BlocksRegistry.Air);
        }
    }

    private static Entity CreateEntity(WorldData.World world, JsonElement input, long entitySeed)
    {
        var random = new MobRandom(entitySeed);
        Entity entity = input.GetProperty("entity").GetString() switch
        {
            "camel" => new Camel { Level = world, Random = random },
            "camel_husk" => new CamelHusk { Level = world, Random = random },
            "strider" => new Strider { Level = world, Random = random },
            "nautilus" => new Nautilus { Level = world, Random = random },
            "zombie_nautilus" => new ZombieNautilus { Level = world, Random = random },
            "cow" => new Cow { Level = world, Random = random },
            "armor_stand" => new ArmorStand { Level = world },
            _ => throw new InvalidDataException("Unknown fixture entity")
        };
        entity.EntityId = Server.GetNextEntityId();
        entity.Position = target;
        entity.Silent = Flag(input, "silent");
        if (entity is Mob mob)
        {
            // The native fixture marks the mob as having ticked and seeds it after its setup.
            mob.InitializeAi(finalizeSpawn: false);
            var tick = typeof(Mob).GetProperty(nameof(Mob.AiTick), BindingFlags.Instance | BindingFlags.NonPublic)!;
            tick.SetValue(mob, 1L);
            random.SetSeed(entitySeed);
        }

        return entity;
    }

    private static async Task<object> SaddleAsync(WorldData.World world, ServerPlayer user, Mob mount,
        JsonElement input, string kind, LegacyRandomSource soundRandom)
    {
        if (kind != "equip")
        {
            mount.SetEquipment(EquipmentSlot.Saddle, new ItemStack(ItemsRegistry.Saddle));
            if (Flag(input, "bodyArmor"))
                mount.SetEquipment(EquipmentSlot.Body, new ItemStack(ItemsRegistry.IronNautilusArmor));

            ((MobRandom)mount.Random).SetSeed(input.GetProperty("resetSeed").GetInt64());
        }

        var client = (TestClient)user.Client;
        client.ClearPackets();
        world.TakeGameEvents();
        switch (kind)
        {
            case "equip":
                mount.SetEquipment(EquipmentSlot.Saddle, new ItemStack(ItemsRegistry.Saddle));
                break;
            case "clear":
                mount.SetEquipment(EquipmentSlot.Saddle, ItemStack.Air);
                break;
            case "shear":
                user.Inventory.SetItem(user.CurrentHeldItemSlot, new ItemStack(ItemsRegistry.Shears));
                await ClickAsync(world, user, mount, 1, Flag(input, "secondaryAction"));
                break;
        }

        var saddle = ItemName(mount.GetEquipment(EquipmentSlot.Saddle));
        var sounds = Sounds(client);
        var nextEntityInt = mount.Random.Next();
        var nextSoundInt = soundRandom.NextInt();
        if (kind != "shear")
            return new { saddle, sounds, nextEntityInt, nextSoundInt };

        var body = ItemName(mount.GetEquipment(EquipmentSlot.Body));
        var toolDamage = user.GetHeldItem()?.Damage ?? 0;
        var dropped = world.GetNonPlayerEntitiesInRange(target, 3).OfType<ItemEntity>()
            .Where(entity => entity.Item.Is(ItemsRegistry.Saddle)).Sum(entity => entity.Item.Count);
        var events = world.TakeGameEvents().Select(gameEvent => gameEvent.Kind.Identifier()).ToArray();
        return new { saddle, body, sounds, nextEntityInt, nextSoundInt, toolDamage, dropped, events };
    }

    private static object Charge(ServerPlayer user, Camel mount)
    {
        user.Yaw = 0;
        user.Pitch = 0;
        mount.HasSaddle = true;
        mount.MovementFlags = MovementFlags.OnGround;
        Assert.True(mount.TryUpdateAttribute("minecraft:movement_speed", 0.1f));
        Assert.True(mount.Mount(user));
        Assert.True(mount.RequestJump(user, 90));

        var steering = typeof(Camel).GetMethod("TickRidden", BindingFlags.Instance | BindingFlags.NonPublic)!;
        steering.Invoke(mount, null);
        return new { spearSpeed = mount.ChargeSpeedModifier, dashZ = mount.Motion.Z };
    }

    private static async Task<object> StandAsync(WorldData.World world, ServerPlayer user, ArmorStand stand,
        JsonElement input, string kind)
    {
        stand.ShowArms = true;
        Assert.True(stand.TryUpdateAttribute("minecraft:scale", input.GetProperty("scale").GetSingle()));
        if (kind == "stand_take")
        {
            stand.SetEquipment(EquipmentSlot.Helmet, new ItemStack(ItemsRegistry.IronHelmet));
            stand.SetEquipment(EquipmentSlot.Chestplate, new ItemStack(ItemsRegistry.IronChestplate));
        }
        else
        {
            user.Inventory.SetItem(user.CurrentHeldItemSlot, new ItemStack(ItemsRegistry.IronHelmet));
        }

        stand.Random.SetSeed(input.GetProperty("resetSeed").GetInt64());
        var client = (TestClient)user.Client;
        client.ClearPackets();
        await ClickAsync(world, user, stand, input.GetProperty("height").GetSingle());
        return new
        {
            hand = ItemName(user.GetHeldItem()),
            head = ItemName(stand.GetEquipment(EquipmentSlot.Helmet)),
            chest = ItemName(stand.GetEquipment(EquipmentSlot.Chestplate)),
            sounds = Sounds(client),
            nextEntityInt = stand.Random.Next()
        };
    }

    private static async Task<object> MilkAsync(WorldData.World world, ServerPlayer user, Cow cow)
    {
        user.Inventory.SetItem(user.CurrentHeldItemSlot, new ItemStack(ItemsRegistry.Bucket));
        await ClickAsync(world, user, cow, 1);
        return new { hand = ItemName(user.GetHeldItem()) };
    }

    private static async Task ClickAsync(WorldData.World world, ServerPlayer user, Entity entity, float height,
        bool secondaryAction = false)
    {
        var packet = new InteractPacket();
        Set(packet, nameof(InteractPacket.EntityId), entity.EntityId);
        Set(packet, nameof(InteractPacket.Hand), InteractionHand.MainHand);
        Set(packet, nameof(InteractPacket.Location), new VectorF(0, height, 0));
        Set(packet, nameof(InteractPacket.Sneaking), secondaryAction);
        await packet.HandleAsync(user.Server, user);
        await world.RunQueuedEntityActionsAsync();
    }

    private static object[] Sounds(TestClient client) => client.SentPackets.OfType<SoundPacket>().Select(sound =>
        (object)new
        {
            id = sound.SoundLocation,
            source = sound.Category.ToString().ToLowerInvariant(),
            x = sound.SoundPosition.X,
            y = sound.SoundPosition.Y,
            z = sound.SoundPosition.Z,
            volume = sound.Volume,
            pitch = sound.Pitch,
            seed = sound.Seed
        }).ToArray();

    private static void SetPool(Chunk chunk, IBlock block)
    {
        for (var x = 7; x <= 9; x++)
        {
            for (var y = 64; y <= 66; y++)
            {
                for (var z = 7; z <= 9; z++)
                    chunk.SetBlock(x, y, z, block);
            }
        }
    }

    private static string ItemName(ItemStack? stack) =>
        stack is { IsAir: false, Count: > 0 } ? stack.Holder.UnlocalizedName : "minecraft:air";

    private static void Set(object owner, string property, object value) =>
        owner.GetType().GetProperty(property, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
            .SetValue(owner, value);

    private static bool Flag(JsonElement input, string key) =>
        input.TryGetProperty(key, out var value) && value.GetBoolean();

    private static JsonDocument ReadFixture()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null;
            directory = directory.Parent)
        {
            var path = Path.Combine(directory.FullName, "Obsidian.Tests", "Assets", "mount_interactions.json");
            if (File.Exists(path))
                return JsonDocument.Parse(File.ReadAllText(path));
        }

        throw new FileNotFoundException("Could not locate mount_interactions.json.");
    }
}
