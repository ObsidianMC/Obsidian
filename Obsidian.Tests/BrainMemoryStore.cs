#nullable enable

using System;
using System.Threading.Tasks;
using Obsidian.API;
using Obsidian.API.AI;
using Obsidian.API.Inventory.DataComponents;
using Obsidian.Entities;
using Obsidian.Entities.AI.Brain;
using Obsidian.Entities.Factories;
using Obsidian.Nbt;
using Obsidian.Tests.Fakes;
using Xunit;

namespace Obsidian.Tests;

/// <summary>
/// What a mob's memory store guarantees that vanilla can't check for us: saving never runs a codec, saved entries
/// it can't load survive until a codec loads them or the key is erased, and the attack-target memory is the mob's
/// target.
/// </summary>
public sealed class BrainMemoryStore
{
    [Fact]
    public void SavingNeverRunsACodec()
    {
        var saving = false;
        var codec = new ComponentCodec<long>(
            value =>
            {
                Assert.False(saving, "A save ran the codec");
                return new NbtTag<long>("", value);
            },
            tag => ((NbtTag<long>)tag).Value);
        var key = MemoryKey.Create("brain-test:fed_at", codec);
        var store = new MobMemories();
        store.Register(key);

        store.Set(key, 5L, 20);
        saving = true;
        var saved = store.Save();
        store.Tick();
        var afterTick = store.Save();

        Assert.Equal(5L, Value(saved, key.Identifier).Value);
        Assert.Equal(20L, Ttl(saved, key.Identifier));
        Assert.Equal(19L, Ttl(afterTick, key.Identifier));
    }

    [Fact]
    public void KeepsSavedEntriesUntilACodecLoadsThem()
    {
        var plain = MemoryKey.Create<long>("brain-test:plain");
        var broken = MemoryKey.Create(
            "brain-test:broken",
            new ComponentCodec<long>(
                value => new NbtTag<long>("", value),
                tag => throw new InvalidOperationException("Can't decode")));
        var store = new MobMemories();
        store.Load(Brain((plain.Identifier, 3L), (broken.Identifier, 4L)));

        store.Register(plain);
        Assert.Throws<InvalidOperationException>(() => store.Register(broken));

        var saved = store.Save();
        Assert.False(store.Has(plain));
        Assert.False(store.Has(broken));
        Assert.Equal(3L, Value(saved, plain.Identifier).Value);
        Assert.Equal(4L, Value(saved, broken.Identifier).Value);

        // Erasing a key drops its kept entry, so a reload can't bring the value back.
        store.Erase(broken);
        Assert.False(((NbtCompound)store.Save()["memories"]).HasTag(broken.Identifier));
    }

    [Fact]
    public async Task AttackTargetMemoryIsTheMobsTarget()
    {
        await using var context = TestServerFactory.CreateServer($"brain-memories-{Guid.NewGuid():N}");
        var mob = Assert.IsAssignableFrom<Mob>(EntitySpawner.CreateMob(context.World, EntityType.Cow));
        var target = Assert.IsAssignableFrom<Mob>(EntitySpawner.CreateMob(context.World, EntityType.Cow));
        var memories = mob.Memories;
        memories.Register(VanillaMemories.AttackTarget);

        Assert.False(memories.Has(VanillaMemories.AttackTarget));
        mob.AttackTarget = target;

        Assert.True(memories.TryGet(VanillaMemories.AttackTarget, out var remembered));
        Assert.Same(target, remembered);
        Assert.Throws<InvalidOperationException>(() => memories.Set(VanillaMemories.AttackTarget, null));
        Assert.Throws<InvalidOperationException>(() => memories.Erase(VanillaMemories.AttackTarget));
        Assert.Same(target, mob.Target);
    }

    private static NbtCompound Brain(params (string Identifier, long Value)[] entries)
    {
        var memories = new NbtCompound("memories");
        foreach (var (identifier, value) in entries)
        {
            var entry = new NbtCompound(identifier);
            entry.Add("value", new NbtTag<long>("value", value));
            memories.Add(identifier, entry);
        }

        var brain = new NbtCompound("Brain");
        brain.Add("memories", memories);
        return brain;
    }

    private static NbtCompound Entry(NbtCompound brain, string identifier) =>
        Assert.IsType<NbtCompound>(((NbtCompound)brain["memories"])[identifier]);

    private static NbtTag<long> Value(NbtCompound brain, string identifier) =>
        Assert.IsType<NbtTag<long>>(Entry(brain, identifier)["value"]);

    private static long Ttl(NbtCompound brain, string identifier) =>
        Assert.IsType<NbtTag<long>>(Entry(brain, identifier)["ttl"]).Value;
}
