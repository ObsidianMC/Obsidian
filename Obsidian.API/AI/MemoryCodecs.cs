using Obsidian.API.Inventory.DataComponents;
using Obsidian.Nbt;

namespace Obsidian.API.AI;

/// <summary>
/// The codecs vanilla's saved memories use, writing the NBT vanilla's codecs write (<c>Codec.BOOL</c>,
/// <c>Codec.INT</c>, <c>Codec.LONG</c>, <c>Unit.CODEC</c>, <c>UUIDUtil.CODEC</c>, <c>GlobalPos.CODEC</c>,
/// <c>BlockPos.CODEC</c> and lists of global positions), so a save moves between Obsidian and vanilla.
/// </summary>
internal static class MemoryCodecs
{
    public static readonly ComponentCodec<bool> Bool = new(
        value => new NbtTag<byte>(string.Empty, value ? (byte)1 : (byte)0),
        tag => ReadByte(tag) != 0);

    public static readonly ComponentCodec<int> Int = new(
        value => new NbtTag<int>(string.Empty, value),
        tag => ((NbtTag<int>)tag).Value);

    public static readonly ComponentCodec<long> Long = new(
        value => new NbtTag<long>(string.Empty, value),
        tag => ((NbtTag<long>)tag).Value);

    // Unit.CODEC is a unit map codec: an empty compound.
    public static readonly ComponentCodec<MemoryFlag> Flag = new(
        _ => new NbtCompound(),
        _ => MemoryFlag.Value);

    // UUIDUtil.CODEC: four ints, most significant first.
    public static readonly ComponentCodec<Guid> Uuid = new(
        value => new NbtArray<int>(string.Empty, UuidInts(value)),
        tag => UuidFromInts((NbtArray<int>)tag));

    public static readonly ComponentCodec<Vector> BlockPos = new(
        value => PositionArray(value),
        tag => ReadPosition((NbtArray<int>)tag));

    public static readonly ComponentCodec<GlobalPos> GlobalPos = new(
        WriteGlobalPos,
        ReadGlobalPos);

    public static readonly ComponentCodec<IReadOnlyList<GlobalPos>> GlobalPosList = new(
        WriteGlobalPosList,
        tag => ReadGlobalPosList(tag));

    // Vanilla saves these sets as lists (Sets::newHashSet over a list codec).
    public static readonly ComponentCodec<IReadOnlySet<GlobalPos>> GlobalPosSet = new(
        value => WriteGlobalPosList([.. value]),
        tag => ReadGlobalPosList(tag).ToHashSet());

    private static byte ReadByte(INbtTag tag) => tag switch
    {
        NbtTag<byte> value => value.Value,
        NbtTag<bool> value => value.Value ? (byte)1 : (byte)0,
        _ => throw new InvalidOperationException($"Expected a byte, not {tag.Type}."),
    };

    private static int[] UuidInts(Guid value)
    {
        Span<byte> bytes = stackalloc byte[16];
        value.TryWriteBytes(bytes, bigEndian: true, out _);

        var ints = new int[4];
        for (var index = 0; index < 4; index++)
        {
            ints[index] = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(bytes[(index * 4)..]);
        }
        return ints;
    }

    private static Guid UuidFromInts(NbtArray<int> ints)
    {
        Span<byte> bytes = stackalloc byte[16];
        for (var index = 0; index < 4; index++)
        {
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(bytes[(index * 4)..], ints[index]);
        }
        return new Guid(bytes, bigEndian: true);
    }

    private static NbtArray<int> PositionArray(Vector value) =>
        new(string.Empty, [value.X, value.Y, value.Z]);

    private static Vector ReadPosition(NbtArray<int> values) => new(values[0], values[1], values[2]);

    private static NbtCompound WriteGlobalPos(GlobalPos value)
    {
        var compound = new NbtCompound();
        compound.Add("dimension", new NbtTag<string>("dimension", value.Dimension));

        var position = PositionArray(value.Pos);
        position.Name = "pos";
        compound.Add("pos", position);
        return compound;
    }

    private static GlobalPos ReadGlobalPos(INbtTag tag)
    {
        var compound = (NbtCompound)tag;
        var dimension = ((NbtTag<string>)compound["dimension"]).Value!;
        var position = ReadPosition((NbtArray<int>)compound["pos"]);
        return new GlobalPos { Dimension = dimension, Pos = position };
    }

    private static NbtList WriteGlobalPosList(IReadOnlyList<GlobalPos> values)
    {
        var list = new NbtList(NbtTagType.Compound);
        foreach (var value in values)
        {
            list.Add(WriteGlobalPos(value));
        }
        return list;
    }

    private static List<GlobalPos> ReadGlobalPosList(INbtTag tag)
    {
        var values = new List<GlobalPos>();
        foreach (var entry in (NbtList)tag)
        {
            values.Add(ReadGlobalPos(entry));
        }
        return values;
    }
}
