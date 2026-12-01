#nullable enable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using Obsidian.API.Inventory;
using Obsidian.Entities;
using Xunit;

namespace Obsidian.Tests;

public class AttributePluginCallbacks
{
    private const string MovementSpeed = "minecraft:movement_speed";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PacketReadsAttributesOutsideAttributeLock(bool changedOnly)
    {
        var entity = new CallbackProbe { Level = null! };
        Assert.True(entity.TryAddAttribute(MovementSpeed, 0.25f));
        var readsBeforePacket = entity.AttributeReads;

        var packet = entity.CreateAttributesPacket(changedOnly);

        Assert.NotNull(packet);
        Assert.Equal(0.25, Assert.Single(packet.Attributes).Base);
        Assert.Equal(readsBeforePacket + 1, entity.AttributeReads);
    }

    [Fact]
    public void SaveReadsAttributesOutsideAttributeLock()
    {
        var entity = new CallbackProbe { Level = null! };
        Assert.True(entity.TryAddAttribute(MovementSpeed, 0.25f));
        var readsBeforeSave = entity.AttributeReads;

        var saved = entity.SaveAttributes();

        Assert.Single(saved);
        Assert.Equal(readsBeforeSave + 1, entity.AttributeReads);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReplaceModifiersRunsCallbacksOutsideAttributeLock(bool deferredInputs)
    {
        var entity = new CallbackProbe { Level = null! };
        Assert.True(entity.TryAddAttribute(MovementSpeed, 0.25f));
        var original = new EntityAttributeModifier("test:original", 0.25, AttributeOperation.Add);
        entity.SetModifier(MovementSpeed, original);
        var first = new EntityAttributeModifier("test:first", 0.25, AttributeOperation.Add);
        var second = new EntityAttributeModifier("test:second", 0.25, AttributeOperation.Add);
        var readsBeforeReplacement = entity.AttributeReads;

        (string Attribute, string Id)[] removed = [(MovementSpeed, original.Id)];
        (string Attribute, EntityAttributeModifier Modifier)[] added = [(MovementSpeed, first), (MovementSpeed, second)];
        entity.ReplaceModifiers(
            deferredInputs ? entity.OutsideLock(removed) : removed,
            deferredInputs ? entity.OutsideLock(added) : added);

        Assert.Equal(readsBeforeReplacement + 1, entity.AttributeReads);
        Assert.False(entity.HasModifier(MovementSpeed, original.Id));
        Assert.True(entity.HasModifier(MovementSpeed, first.Id));
        Assert.True(entity.HasModifier(MovementSpeed, second.Id));
    }

    private sealed class CallbackProbe : Entity
    {
        private static readonly FieldInfo attributeLockField =
            typeof(Entity).GetField("attributeLock", BindingFlags.Instance | BindingFlags.NonPublic)!;

        private readonly ConcurrentDictionary<string, double> attributes;

        public CallbackProbe()
        {
            this.attributes = new ConcurrentDictionary<string, double>(new CallbackComparer(this));
        }

        public int AttributeReads { get; private set; }

        protected override ConcurrentDictionary<string, double> Attributes
        {
            get
            {
                this.AssertOutsideAttributeLock();
                this.AttributeReads++;
                return this.attributes;
            }
        }

        protected override void OnAttributeChanged(string name)
        {
            this.AssertOutsideAttributeLock();
            base.OnAttributeChanged(name);
        }

        public IEnumerable<T> OutsideLock<T>(IEnumerable<T> values)
        {
            foreach (var value in values)
            {
                this.AssertOutsideAttributeLock();
                yield return value;
            }
        }

        private void AssertOutsideAttributeLock()
        {
            // Like the effect callback tests, check ownership directly so a regression cannot hang the test.
            var attributeLock = (Lock)attributeLockField.GetValue(this)!;
            Assert.False(attributeLock.IsHeldByCurrentThread, "Held attributeLock during a plugin callback.");
        }

        private sealed class CallbackComparer(CallbackProbe entity) : IEqualityComparer<string>
        {
            public bool Equals(string? left, string? right)
            {
                entity.AssertOutsideAttributeLock();
                return StringComparer.Ordinal.Equals(left, right);
            }

            public int GetHashCode(string key)
            {
                entity.AssertOutsideAttributeLock();
                return StringComparer.Ordinal.GetHashCode(key);
            }
        }
    }
}
