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
    private const string WolfAdvancement = "minecraft:husbandry/remove_wolf_armor";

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
        var observerPosition = target + new VectorD(0, 0, 3);
        var observer = TestServerFactory.CreateConnectedPlayer(context.Server, world, "Observer", observerPosition);
        world.Players.TryAdd(user.Uuid, user);
        world.Players.TryAdd(observer.Uuid, observer);
        user.LoadedChunks.Add(0);
        observer.LoadedChunks.Add(0);

        var cases = root.GetProperty("cases");
        var entitySeed = root.GetProperty("entitySeed").GetInt64();
        var soundSeed = root.GetProperty("soundSeed").GetInt64();
        await FixtureCases.AssertAllAsync(cases.EnumerateArray(), input => input.GetProperty("name").GetString()!,
            async input =>
            {
                var actual = await ReplayAsync(world, chunk, user, observer, input, entitySeed, soundSeed);
                var expected = input.GetProperty("observed");
                var observed = JsonSerializer.SerializeToElement(actual, json);
                var differences = new List<string>();

                foreach (var property in expected.EnumerateObject())
                {
                    var value = observed.GetProperty(property.Name);
                    if (property.Name == "dashZ" && Math.Abs(property.Value.GetDouble() - value.GetDouble()) < 1e-6)
                        continue;

                    if (property.Name == "drops" && DropsMatch(property.Value, value))
                        continue;

                    if (!JsonElement.DeepEquals(property.Value, value))
                    {
                        var expectedText = property.Value.GetRawText();
                        var actualText = value.GetRawText();
                        differences.Add($"{property.Name}: expected {expectedText}, got {actualText}");
                    }
                }

                Assert.True(differences.Count == 0, string.Join("\n", differences));
            });

        output.WriteLine($"Replayed {cases.GetArrayLength()} vanilla mount and interaction cases.");
    }

    private static async Task<object> ReplayAsync(
        WorldData.World world, Chunk chunk, ServerPlayer user, ServerPlayer observer, JsonElement input,
        long entitySeed, long soundSeed)
    {
        var kind = input.GetProperty("kind").GetString();
        var water = Flag(input, "water");
        if (water)
            SetPool(chunk, BlocksRegistry.Water);

        var entity = CreateEntity(world, input, entitySeed);
        Assert.True(world.TryAddEntity(entity));
        if (entity is Wolf wolf)
            wolf.Owner = Flag(input, "owner") ? user.Uuid : observer.Uuid;

        if (entity is Nautilus nautilus && kind == "equip_click")
            typeof(Nautilus).GetProperty(nameof(Nautilus.Owner))!.SetValue(nautilus, user.Uuid);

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
                "equip" or "equip_click" or "clear" or "shear" =>
                    await SaddleAsync(world, user, observer, (Mob)entity, input, kind, random),
                "charge" => Charge(user, (Camel)entity),
                "spear_goal" => await SpearGoalAsync(world, chunk, (Camel)entity, input),
                "stand_take" or "stand_equip" => await StandAsync(world, user, (ArmorStand)entity, input, kind),
                "milk" => await MilkAsync(world, user, (Cow)entity),
                _ => throw new InvalidDataException($"Unknown case kind {kind}")
            };
        }
        finally
        {
            user.LeaveVehicle();
            var cleanupRange = Math.Max(6, LeashDistance(input) + 1);
            foreach (var resident in world.GetNonPlayerEntitiesInRange(target, cleanupRange).ToArray())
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
            "pig" => new Pig { Level = world, Random = random },
            "horse" => new Horse { Level = world, Random = random },
            "llama" => new Llama { Level = world, Random = random },
            "wolf" => new Wolf { Level = world, Random = random },
            "happy_ghast" => new HappyGhast { Level = world, Random = random },
            "nautilus" => new Nautilus { Level = world, Random = random },
            "zombie_nautilus" => new ZombieNautilus { Level = world, Random = random },
            "cow" => new Cow { Level = world, Random = random },
            "armor_stand" => new ArmorStand { Level = world },
            _ => throw new InvalidDataException("Unknown fixture entity")
        };

        entity.EntityId = Server.GetNextEntityId();
        entity.Position = target;
        entity.Silent = Flag(input, "silent");
        if (entity is Camel camel && Flag(input, "sitting"))
            camel.LastPoseChangeTick = -1;

        if (entity is AgeableMob animal && Flag(input, "baby"))
            animal.IsBaby = true;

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

    private static async Task<object> SaddleAsync(WorldData.World world, ServerPlayer user, ServerPlayer observer,
        Mob mount, JsonElement input, string kind, LegacyRandomSource soundRandom)
    {
        if (kind is "shear" or "clear")
        {
            if (mount is not (Wolf or HappyGhast or Llama))
                mount.SetEquipment(EquipmentSlot.Saddle, new ItemStack(ItemsRegistry.Saddle));

            if (Flag(input, "bodyArmor"))
                mount.SetEquipment(EquipmentSlot.Body, new ItemStack(ItemsRegistry.IronNautilusArmor));
            else if (mount is Wolf)
                mount.SetEquipment(EquipmentSlot.Body, new ItemStack(ItemsRegistry.WolfArmor));
            else if (mount is HappyGhast)
                mount.SetEquipment(EquipmentSlot.Body, new ItemStack(ItemsRegistry.WhiteHarness));
            else if (mount is Llama)
                mount.SetEquipment(EquipmentSlot.Body, new ItemStack(ItemsRegistry.WhiteCarpet));

            ((MobRandom)mount.Random).SetSeed(input.GetProperty("resetSeed").GetInt64());
        }

        var leadFollower = PrepareLeash(world, observer, mount, input);
        var original = AdvancementsRegistry.Current.Values.ToArray();
        var id = $"probe:{input.GetProperty("name").GetString()}";
        var observeAdvancements = Flag(input, "successEffects");
        if (observeAdvancements)
        {
            using var definition = JsonDocument.Parse("""
                {"criteria":{"click":{"trigger":"minecraft:player_interacted_with_entity",
                  "conditions":{"item":{"items":"minecraft:shears"}}}}}
                """);
            AdvancementsRegistry.Apply(original.Append(AdvancementsRegistry.Parse(id, definition.RootElement)));
        }

        var client = (TestClient)user.Client;
        var observerClient = (TestClient)observer.Client;

        client.ClearPackets();
        observerClient.ClearPackets();
        world.TakeGameEvents();
        world.LevelData.GameTime += 20;

        try
        {
            switch (kind)
            {
                case "equip":
                    mount.SetEquipment(EquipmentSlot.Saddle, new ItemStack(ItemsRegistry.Saddle));
                    break;
                case "equip_click":
                    user.Inventory.SetItem(user.CurrentHeldItemSlot, new ItemStack(ItemsRegistry.Saddle));
                    await ClickAsync(world, user, mount, 1);
                    break;
                case "clear":
                    mount.SetEquipment(EquipmentSlot.Saddle, ItemStack.Air);
                    break;
                case "shear":
                    await ShearsClickAsync(world, user, mount, input);
                    break;
            }
        }
        finally
        {
            if (observeAdvancements)
                AdvancementsRegistry.Apply(original);
        }

        var saddle = ItemName(mount.GetEquipment(EquipmentSlot.Saddle));
        var sounds = Sounds(client);
        var nextEntityInt = mount.Random.Next();
        var nextSoundInt = soundRandom.NextInt();
        var rider = ReferenceEquals(user.Vehicle, mount);
        if (kind == "equip_click")
            return new { saddle, sounds, nextEntityInt, nextSoundInt, hand = ItemName(user.GetHeldItem()), rider };

        if (kind != "shear")
            return new { saddle, sounds, nextEntityInt, nextSoundInt };

        var body = ItemName(mount.GetEquipment(EquipmentSlot.Body));
        var toolDamage = user.GetHeldItem()?.Damage ?? 0;
        var dropRange = Math.Max(5, LeashDistance(input) + 1);

        var drops = world.GetNonPlayerEntitiesInRange(target, dropRange).OfType<ItemEntity>()
            .OrderBy(entity => ItemName(entity.Item), StringComparer.Ordinal)
            .ThenBy(entity => entity.Position.X).ThenBy(entity => entity.Position.Y).ThenBy(entity => entity.Position.Z)
            .Select(entity => new
            {
                id = ItemName(entity.Item),
                count = entity.Item.Count,
                entity.Position.X,
                entity.Position.Y,
                entity.Position.Z
            }).ToArray();

        var events = world.TakeGameEvents().Select(gameEvent => gameEvent.Kind.Identifier()).ToArray();
        return new
        {
            saddle, body, sounds, nextEntityInt, nextSoundInt, toolDamage, drops, events, rider,
            persistent = mount.PersistenceRequired,
            leashed = mount.LeashHolder is not null || leadFollower?.LeashHolder is not null,
            interacted = user.Advancements.HasCriterion(id, "click"),
            wolfAdvancement = user.Advancements.HasCriterion(WolfAdvancement, "remove_wolf_armor"),
            observerSwing = observerClient.SentPackets.OfType<SwingAnimationPacket>().Any(),
            selfSwing = client.SentPackets.OfType<SwingAnimationPacket>().Any()
        };
    }

    private static Cow? PrepareLeash(WorldData.World world, ServerPlayer observer, Mob mount, JsonElement input)
    {
        if (!input.TryGetProperty("leash", out var leash))
            return null;

        if (leash.GetString() == "incoming")
        {
            mount.LeashTo(observer);
            return null;
        }

        var cow = new Cow
        {
            Level = world,
            EntityId = Server.GetNextEntityId(),
            Position = target + new VectorD(LeashDistance(input), 0, 0)
        };

        Assert.True(world.TryAddEntity(cow));
        cow.LeashTo(mount);
        return cow;
    }

    private static float LeashDistance(JsonElement input) =>
        input.TryGetProperty("leashDistance", out var distance) ? distance.GetSingle() : 1;

    private static async Task ShearsClickAsync(WorldData.World world, ServerPlayer user, Mob mount, JsonElement input)
    {
        var guard = input.TryGetProperty("queueGuard", out var queued) ? queued.GetString() : null;
        var slot = user.CurrentHeldItemSlot;
        user.Inventory.SetItem(slot, new ItemStack(ItemsRegistry.Shears));

        await SendClickAsync(user, mount, 1, Flag(input, "secondaryAction"));

        // Inject changes between the click and the queue, an Obsidian-only boundary.
        user.Sneaking = false;
        if (guard == "changed")
            user.Inventory.SetItem(slot, new ItemStack(ItemsRegistry.Shears));
        if (guard == "removed")
            await world.DestroyEntityAsync(mount);

        if (guard == "busy")
        {
            using (await user.Inventory.LockAsync())
                await world.RunQueuedEntityActionsAsync();
        }
        else
        {
            await world.RunQueuedEntityActionsAsync();
        }
    }

    private static bool DropsMatch(JsonElement expected, JsonElement actual)
    {
        if (expected.GetArrayLength() != actual.GetArrayLength())
            return false;

        for (var index = 0; index < expected.GetArrayLength(); index++)
        {
            var wanted = expected[index];
            var found = actual[index];
            if (wanted.GetProperty("id").GetString() != found.GetProperty("id").GetString()
                || wanted.GetProperty("count").GetInt32() != found.GetProperty("count").GetInt32()
                || Math.Abs(wanted.GetProperty("x").GetDouble() - found.GetProperty("x").GetDouble()) > 1e-6
                || Math.Abs(wanted.GetProperty("y").GetDouble() - found.GetProperty("y").GetDouble()) > 1e-6
                || Math.Abs(wanted.GetProperty("z").GetDouble() - found.GetProperty("z").GetDouble()) > 1e-6)
            {
                return false;
            }
        }

        return true;
    }

    private static async Task<object> SpearGoalAsync(WorldData.World world, Chunk chunk, Camel mount, JsonElement input)
    {
        for (var x = 6; x <= 14; x++)
        {
            for (var z = 6; z <= 10; z++)
                chunk.SetBlock(x, 63, z, BlocksRegistry.Stone);
        }

        var rider = new Husk { Level = world, EntityId = Server.GetNextEntityId(), Position = target };
        var victim = new Cow
        {
            Level = world,
            EntityId = Server.GetNextEntityId(),
            Position = target + new VectorD(4, 0, 0)
        };

        try
        {
            rider.InitializeAi(finalizeSpawn: false);
            rider.MovementFlags = MovementFlags.OnGround;
            mount.MovementFlags = MovementFlags.OnGround;
            Assert.True(rider.Ride(mount, force: true));
            rider.AttackTarget = victim;
            rider.SetEquipment(EquipmentSlot.MainHand, new ItemStack(ItemsRegistry.IronSpear));

            var chargeSpeed = input.GetProperty("chargeSpeed").GetDouble();
            var goal = new SpearUseGoal(rider, chargeSpeed, 1, 6, 2);
            await goal.StartAsync();
            await goal.TickAsync();

            var navigation = Assert.IsType<Navigator>(rider.Navigator);
            Assert.True(navigation.IsNavigating);
            return new { navigationSpeed = navigation.Speed };
        }
        finally
        {
            rider.LeaveVehicle();
            for (var x = 6; x <= 14; x++)
            {
                for (var z = 6; z <= 10; z++)
                    chunk.SetBlock(x, 63, z, BlocksRegistry.Air);
            }
        }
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
        await SendClickAsync(user, entity, height, secondaryAction);
        await world.RunQueuedEntityActionsAsync();
    }

    private static async Task SendClickAsync(ServerPlayer user, Entity entity, float height, bool secondaryAction)
    {
        var packet = new InteractPacket();
        Set(packet, nameof(InteractPacket.EntityId), entity.EntityId);
        Set(packet, nameof(InteractPacket.Hand), InteractionHand.MainHand);
        Set(packet, nameof(InteractPacket.Location), new VectorF(0, height, 0));
        Set(packet, nameof(InteractPacket.Sneaking), secondaryAction);
        await packet.HandleAsync(user.Server, user);
    }

    private static object[] Sounds(TestClient client) => client.SentPackets.OfType<SoundPacket>().Select(sound =>
        (object)new
        {
            id = sound.SoundLocation,
            source = sound.Category == SoundCategory.Players ? "player" : sound.Category.ToString().ToLowerInvariant(),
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
