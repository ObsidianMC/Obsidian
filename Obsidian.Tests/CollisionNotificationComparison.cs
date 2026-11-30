#nullable enable
using Obsidian.API;
using Obsidian.Tests.Fakes;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace Obsidian.Tests;

public sealed partial class CollisionNotification
{
    [Fact]
    public async Task EqualLargeShapePublicationsUseOnlyLinearReads()
    {
        await using var context = TestServerFactory.CreateServer($"collision-equality-{Guid.NewGuid():N}");
        var boxes = Enumerable.Range(0, 100).Select(index =>
        {
            var start = index / 101.0;
            return new BoundingBox(new VectorD(start), new VectorD(start + 0.005));
        }).ToArray();
        var before = new ReadBudgetCollisionList(boxes, boxes.Length);
        var after = new ReadBudgetCollisionList(boxes.ToArray(), boxes.Length);

        // A grid comparison re-enumerates the inputs beyond this budget and fails immediately. There is no
        // timing assertion, and a regression cannot spend billions of comparisons before the test fails.
        lock (context.World.Fluids.TickLock)
            context.World.QueueNavigationChange(machinePosition, before, after);

        Assert.InRange(before.Reads, 1, boxes.Length);
        Assert.InRange(after.Reads, 1, boxes.Length);

        var sameReference = new ReadBudgetCollisionList(boxes, 0);
        lock (context.World.Fluids.TickLock)
            context.World.QueueNavigationChange(machinePosition, sameReference, sameReference);

        Assert.Equal(0, sameReference.Reads);
    }

    private sealed class ReadBudgetCollisionList(IReadOnlyList<BoundingBox> boxes, int budget)
        : IReadOnlyList<BoundingBox>
    {
        internal int Reads { get; private set; }

        public int Count => boxes.Count;

        public BoundingBox this[int index]
        {
            get
            {
                if (++Reads > budget)
                    throw new InvalidOperationException("Equal collision lists exceeded their linear read budget.");
                return boxes[index];
            }
        }

        public IEnumerator<BoundingBox> GetEnumerator()
        {
            for (var index = 0; index < Count; index++)
                yield return this[index];
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
