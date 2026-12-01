using System;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Obsidian.API;
using Obsidian.Entities;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.Tests.Fakes;
using Xunit;

namespace Obsidian.Tests;

public class EffectPluginCallbacks
{
    private const int InvisibilityId = (int)PotionEffect.Invisibility - 1;
    private const int JumpBoostId = (int)PotionEffect.JumpBoost - 1;

    [Fact]
    public async Task JumpBoostAttributeCallbackRunsOutsideEntityLocks()
    {
        await using var context = TestServerFactory.CreateServer("jump-boost-plugin-callback");
        var entity = new CallbackProbe { Level = context.World };

        entity.AddPotionEffect(JumpBoostId, 200);
        Assert.Equal(1, entity.AttributeChanges);

        entity.RemovePotionEffect(JumpBoostId);
        Assert.Equal(2, entity.AttributeChanges);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task JumpBoostUpdateDoesNotFollowRemovalFromCallback(bool promoteHidden)
    {
        await using var context = TestServerFactory.CreateServer("jump-boost-remove-in-callback");
        WorldBlockEntities.AddEmptyChunk(context.World);
        var position = new VectorD(8, 64, 8);
        var viewer = TestServerFactory.CreateConnectedPlayer(context.Server, context.World, "EffectWatcher", position);
        await TestServerFactory.JoinConnectedPlayerAsync(context.Server, viewer);
        var client = (TestClient)viewer.Client;
        var entity = new CallbackProbe { Level = context.World, EntityId = Server.GetNextEntityId(), Position = position };
        if (promoteHidden)
        {
            entity.AddPotionEffect(JumpBoostId, 200);
            entity.AddPotionEffect(JumpBoostId, 1, amplifier: 1);
        }
        client.ClearPackets();

        entity.AfterAttributeChange = () =>
        {
            entity.AfterAttributeChange = null;
            entity.RemovePotionEffect(JumpBoostId);
        };
        if (promoteHidden)
        {
            await entity.TickAsync();
        }
        else
        {
            entity.AddPotionEffect(JumpBoostId, 200);
        }

        Assert.False(entity.HasPotionEffect(JumpBoostId));
        var packet = Assert.Single(client.SentPackets,
            packet => packet is RemoveMobEffectPacket or UpdateMobEffectPacket);
        var removal = Assert.IsType<RemoveMobEffectPacket>(packet);
        Assert.Equal(entity.EntityId, removal.EntityId);
        Assert.Equal(JumpBoostId, removal.EffectId);
    }

    [Fact]
    public async Task PromotedEffectUpdateKeepsDurationCapturedBeforeCallbacks()
    {
        await using var context = TestServerFactory.CreateServer("effect-promotion-duration");
        WorldBlockEntities.AddEmptyChunk(context.World);
        var position = new VectorD(8, 64, 8);
        var viewer = TestServerFactory.CreateConnectedPlayer(context.Server, context.World, "EffectWatcher", position);
        await TestServerFactory.JoinConnectedPlayerAsync(context.Server, viewer);
        var client = (TestClient)viewer.Client;
        var entity = new CallbackProbe { Level = context.World, EntityId = Server.GetNextEntityId(), Position = position };
        entity.AddPotionEffect(JumpBoostId, 200);
        entity.AddPotionEffect(JumpBoostId, 1, amplifier: 1);
        client.ClearPackets();

        var capturedDuration = 0;
        entity.BeforeInvisibleRead = () =>
        {
            var active = entity.ActivePotionEffects[JumpBoostId];
            capturedDuration = active.CurrentDuration;
            active.CurrentDuration++;
        };

        await entity.TickAsync();

        var update = Assert.Single(client.SentPackets.OfType<UpdateMobEffectPacket>());
        Assert.Equal(entity.EntityId, update.EntityId);
        Assert.Equal(JumpBoostId, update.EffectId);
        Assert.Equal(capturedDuration, update.Duration);
    }

    [Fact]
    public async Task InvisibilityAccessorsRunOutsideEntityLocks()
    {
        await using var context = TestServerFactory.CreateServer("invisibility-plugin-callback");
        var entity = new CallbackProbe { Level = context.World };

        entity.AddPotionEffect(InvisibilityId, 200);
        Assert.Equal(1, entity.InvisibleReads);
        Assert.Equal(1, entity.InvisibleWrites);

        entity.RemovePotionEffect(InvisibilityId);
        Assert.Equal(2, entity.InvisibleReads);
        Assert.Equal(2, entity.InvisibleWrites);
    }

    [Fact]
    public async Task ReentrantInvisibilityVetoStopsAfterOneRetry()
    {
        await using var context = TestServerFactory.CreateServer("invisibility-reentrant-veto");
        var entity = new CallbackProbe { Level = context.World, VetoInvisibility = true };
        entity.AfterInvisibleWrite = _ =>
        {
            // Fail synchronously on an unbounded retry so the regression test cannot hang.
            Assert.InRange(entity.InvisibleWrites, 1, 2);
            entity.RemovePotionEffect(JumpBoostId);
        };

        entity.AddPotionEffect(InvisibilityId, 200);

        Assert.False(entity.Invisible);
        Assert.Equal(2, entity.InvisibleWrites);
    }

    [Fact]
    public async Task BroadcastingRefreshPublishesFlagWrittenByOverlappingSilentRefresh()
    {
        await using var context = TestServerFactory.CreateServer("invisibility-silent-refresh");
        WorldBlockEntities.AddEmptyChunk(context.World);
        var position = new VectorD(8, 64, 8);
        var viewer = TestServerFactory.CreateConnectedPlayer(context.Server, context.World, "RefreshWatcher", position);
        await TestServerFactory.JoinConnectedPlayerAsync(context.Server, viewer);
        viewer.LoadedChunks.Add(0L);
        var entity = new CallbackProbe
        {
            Level = context.World,
            EntityId = Server.GetNextEntityId(),
            Position = position
        };
        Assert.True(context.World.TryAddEntity(entity));
        var client = (TestClient)viewer.Client;
        client.ClearPackets();

        entity.BeforeInvisibleRead = () =>
        {
            entity.BeforeInvisibleRead = null;
            entity.UpdateInvisibilityStatus(broadcast: false);
        };
        entity.AddPotionEffect(InvisibilityId, 200);

        InvisibilityEffects.AssertFlagPacket(client, entity, invisible: true);
    }

    [Fact]
    public async Task ReentrantRemovalDoesNotRepeatInvisibleSetter()
    {
        await using var context = TestServerFactory.CreateServer("invisibility-reentrant-setter");
        var entity = new CallbackProbe { Level = context.World };
        entity.AfterInvisibleWrite = invisible =>
        {
            if (invisible)
            {
                entity.RemovePotionEffect(InvisibilityId);
            }
        };

        entity.AddPotionEffect(InvisibilityId, 200);

        Assert.False(entity.Invisible);
        Assert.Equal(2, entity.InvisibleWrites);
    }

    private sealed class CallbackProbe : Living
    {
        // Check lock ownership inside the callbacks so a regression fails without risking a deadlock.
        private static readonly FieldInfo[] entityLocks = new[] { typeof(Entity), typeof(Living) }
            .SelectMany(type => type.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .Where(field => field.FieldType == typeof(Lock))
            .ToArray();

        public CallbackProbe()
        {
            this.Attributes["minecraft:safe_fall_distance"] = 3;
        }

        public int AttributeChanges { get; private set; }

        public int InvisibleReads { get; private set; }

        public int InvisibleWrites { get; private set; }

        public Action BeforeInvisibleRead { get; set; }

        public Action<bool> AfterInvisibleWrite { get; set; }

        public Action AfterAttributeChange { get; set; }

        public bool VetoInvisibility { get; init; }

        public override bool Invisible
        {
            get
            {
                this.AssertNoEntityLockHeld();
                this.InvisibleReads++;
                this.BeforeInvisibleRead?.Invoke();
                return base.Invisible;
            }
            set
            {
                this.AssertNoEntityLockHeld();
                this.InvisibleWrites++;
                base.Invisible = value;
                this.AfterInvisibleWrite?.Invoke(value);
                if (this.VetoInvisibility)
                {
                    base.Invisible = false;
                }
            }
        }

        protected override void OnAttributeChanged(string name)
        {
            this.AssertNoEntityLockHeld();
            this.AttributeChanges++;
            base.OnAttributeChanged(name);
            this.AfterAttributeChange?.Invoke();
        }

        private void AssertNoEntityLockHeld()
        {
            foreach (var field in entityLocks)
            {
                if (field.GetValue(this) is Lock entityLock)
                {
                    Assert.False(entityLock.IsHeldByCurrentThread, $"Held {field.Name} during a plugin callback.");
                }
            }
        }
    }
}
