using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Obsidian.API;
using Obsidian.Entities;
using Obsidian.Tests.Fakes;
using Xunit;

namespace Obsidian.Tests;

public class EffectPluginCallbacks
{
    [Fact]
    public async Task JumpBoostAttributeCallbackRunsOutsideEntityLocks()
    {
        await using var context = TestServerFactory.CreateServer("jump-boost-plugin-callback");
        var entity = new CallbackProbe { Level = context.World };
        const int jumpBoost = (int)PotionEffect.JumpBoost - 1;

        entity.AddPotionEffect(jumpBoost, 200);
        Assert.Equal(1, entity.AttributeChanges);

        entity.RemovePotionEffect(jumpBoost);
        Assert.Equal(2, entity.AttributeChanges);
    }

    [Fact]
    public async Task InvisibilityAccessorsRunOutsideEntityLocks()
    {
        await using var context = TestServerFactory.CreateServer("invisibility-plugin-callback");
        var entity = new CallbackProbe { Level = context.World };
        const int invisibility = (int)PotionEffect.Invisibility - 1;

        entity.AddPotionEffect(invisibility, 200);
        Assert.Equal(1, entity.InvisibleReads);
        Assert.Equal(1, entity.InvisibleWrites);

        entity.RemovePotionEffect(invisibility);
        Assert.Equal(2, entity.InvisibleReads);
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

        public override bool Invisible
        {
            get
            {
                this.AssertNoEntityLockHeld();
                this.InvisibleReads++;
                return base.Invisible;
            }
            set
            {
                this.AssertNoEntityLockHeld();
                this.InvisibleWrites++;
                base.Invisible = value;
            }
        }

        protected override void OnAttributeChanged(string name)
        {
            this.AssertNoEntityLockHeld();
            this.AttributeChanges++;
            base.OnAttributeChanged(name);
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
