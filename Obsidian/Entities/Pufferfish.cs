namespace Obsidian.Entities;

public sealed partial class Pufferfish
{
    // Vanilla's Pufferfish.getDefaultDimensions scales its eyes along with its box, so what looks or aims at a
    // deflated one looks lower.
    internal override float EyeHeight => base.EyeHeight * this.DimensionScale;
}
