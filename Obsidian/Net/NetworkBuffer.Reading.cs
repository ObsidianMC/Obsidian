using Obsidian.API.BlockStates;
using Obsidian.API.Inventory;
using Obsidian.API.Inventory.DataComponents;
using Obsidian.Nbt;
using Obsidian.Serialization.Attributes;
using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;

namespace Obsidian.Net;

public partial class NetworkBuffer : INetStreamReader
{
    private const int ByteSize = sizeof(byte);
    private const int ShortSize = sizeof(short);
    private const int IntSize = sizeof(int);
    private const int LongSize = sizeof(long);
    private const int FloatSize = sizeof(float);

    public bool CanRead { get; internal set; }

    public NetworkBuffer Read(int length)
    {
        var data = this.ReadUntil(length);

        return new(data);
    }

    [ReadMethod, VarLength]
    public int ReadVarInt()
    {
        int numRead = 0;
        int result = 0;
        byte read;
        do
        {
            read = this.ReadByte();
            int value = read & 0b01111111;
            result |= value << (7 * numRead);

            numRead++;
            if (numRead > 5)
            {
                throw new InvalidOperationException("VarInt is too big");
            }
        } while ((read & 0b10000000) != 0);

        return result;
    }

    [ReadMethod, VarLength]
    public long ReadVarLong()
    {
        int numRead = 0;
        long result = 0;
        byte read;
        do
        {
            read = this.ReadByte();
            int value = (read & 0b01111111);
            result |= (long)value << (7 * numRead);

            numRead++;
            if (numRead > 10)
            {
                throw new InvalidOperationException("VarLong is too big");
            }
        } while ((read & 0b10000000) != 0);

        return result;
    }

    [ReadMethod]
    public Guid ReadGuid() => GuidHelper.FromLongs(this.ReadLong(), this.ReadLong());

    [ReadMethod]
    public Guid? ReadOptionalGuid() => this.ReadBoolean() ? this.ReadGuid() : null;

    [ReadMethod]
    public Velocity ReadVelocity()
    {
        var firstByte = this.ReadByte();

        if (firstByte == 0)
            return Velocity.Zero;

        var secondByte = this.ReadByte();
        var remainingBytes = this.ReadInt();

        // LpVec3 carries 48 bits: widen the unsigned high word before shifting.
        long packedData = (long)(uint)remainingBytes << 16 | ((long)secondByte << 8) | firstByte;

        long scaleFactor = firstByte & ScaleBits;

        if ((firstByte & ContinuiationBit) != 0)
            scaleFactor |= ((long)(uint)this.ReadVarInt()) << 2;

        var scaleFactorDouble = (double)scaleFactor;

        var xPacked = packedData >> 3;
        var yPacked = packedData >> 18;
        var zPacked = packedData >> 33;

        return new(Unpack(xPacked) * scaleFactorDouble, Unpack(yPacked) * scaleFactorDouble, Unpack(zPacked) * scaleFactorDouble);
    }

    public TValue? ReadOptional<TValue>() where TValue : INetworkSerializable<TValue> =>
        this.ReadBoolean() ? TValue.Read(this) : default;

    public Enchantment ReadEnchantment() => new()
    {
        Id = this.ReadVarInt(),
        Level = this.ReadVarInt(),
    };

    [ReadMethod]
    public ItemStack? ReadItemStack() => this.ReadItemStack(false);

    /// <summary>Reads the creative-slot codec when delimitedComponents is true.</summary>
    public ItemStack? ReadItemStack(bool delimitedComponents) => this.ReadItemStack(delimitedComponents, false);

    public ItemStack ReadItemStackTemplate() => this.ReadItemStack(false, true)!;

    private ItemStack? ReadItemStack(bool delimitedComponents, bool template)
    {
        if (++this.componentDepth > 64)
            throw new InvalidDataException("Item nesting exceeds 64.");

        try
        {
            var templateItem = template ? this.ReadItemId() : -1;
            var count = this.ReadVarInt();
            if (count <= 0)
            {
                if (template)
                    throw new InvalidDataException("Expected a nonempty item template.");
                return null;
            }

            var itemStack = new ItemStack(ItemsRegistry.Get(template ? templateItem : this.ReadItemId()), count);
            var added = this.ReadComponentCount();
            var removed = this.ReadComponentCount();
            for (var i = 0; i < added; i++)
            {
                var type = this.ReadComponentType();
                var end = delimitedComponents ? checked(this.ReadComponentLength() + this.offset) : -1;
                itemStack[type] = this.ReadDataComponent(type);
                if (delimitedComponents && this.offset != end)
                    throw new InvalidDataException("Component length does not match its value.");
            }

            for (var i = 0; i < removed; i++)
            {
                var type = this.ReadComponentType();
                if (!Enum.IsDefined(type))
                    throw new InvalidDataException("Unknown removed component.");

                itemStack.Remove(type);
            }

            return itemStack;
        }
        finally
        {
            this.componentDepth--;
        }
    }

    // An item's and a data component type's id, in this process's numbering (see IdMaps).
    private int ReadItemId() => this.IdMaps is RegistryIdMaps maps
        ? maps.Item.ToLocal(this.ReadVarInt())
        : this.ReadVarInt();

    private DataComponentType ReadComponentType() => this.IdMaps is RegistryIdMaps maps
        ? (DataComponentType)maps.DataComponentType.ToLocal(this.ReadVarInt())
        : (DataComponentType)this.ReadVarInt();

    public ItemStack? ReadUntrustedItemStack() => this.ReadItemStack(true);
    public ItemStack ReadRequiredItemStack() => this.ReadItemStack() ?? throw new InvalidDataException("Expected a nonempty item stack.");
    public ItemStack?[] ReadItemStackList() => this.ReadLengthPrefixedArray(this.ReadItemStack);

    public IHashedItemStack? ReadHashedItemStack()
    {
        if (!this.ReadBoolean())
            return null;

        var item = ItemsRegistry.Get(this.ReadItemId());
        var count = this.ReadVarInt();

        var itemStack = new ReceivedHashedStack(item, count, this.ComponentRegistryName);

        var componentsToAdd = this.ReadComponentCount();
        if (componentsToAdd > 256)
            throw new InvalidDataException("Too many hashed components.");

        for (int i = 0; i < componentsToAdd; i++)
        {
            var type = this.ReadComponentType();

            itemStack.HashedComponents.Add(type, this.ReadInt());
        }

        var componentsToRemove = this.ReadComponentCount();
        if (componentsToRemove > 256)
            throw new InvalidDataException("Too many removed hashed components.");

        for (int i = 0; i < componentsToRemove; i++)
            itemStack.ComponentsToRemove.Add(this.ReadComponentType());

        return itemStack;
    }

    [ReadMethod]
    public DateTimeOffset ReadDateTimeOffset() => DateTimeOffset.FromUnixTimeMilliseconds(this.ReadLong());

    [ReadMethod]
    public Vector ReadPosition()
    {
        ulong value = this.ReadUnsignedLong();

        long x = (long)(value >> 38);
        long y = (long)(value & 0xFFF);
        long z = (long)(value << 26 >> 38);

        if (x >= Math.Pow(2, 25))
            x -= (long)Math.Pow(2, 26);

        if (y >= Math.Pow(2, 11))
            y -= (long)Math.Pow(2, 12);

        if (z >= Math.Pow(2, 25))
            z -= (long)Math.Pow(2, 26);

        return new Vector
        {
            X = (int)x,

            Y = (int)y,

            Z = (int)z,
        };
    }

    [ReadMethod]
    public VectorF ReadPositionF()
    {
        ulong value = this.ReadUnsignedLong();

        long x = (long)(value >> 38);
        long y = (long)(value & 0xFFF);
        long z = (long)(value << 26 >> 38);

        if (x >= Math.Pow(2, 25))
            x -= (long)Math.Pow(2, 26);

        if (y >= Math.Pow(2, 11))
            y -= (long)Math.Pow(2, 12);

        if (z >= Math.Pow(2, 25))
            z -= (long)Math.Pow(2, 26);

        return new VectorF
        {
            X = x,

            Y = y,

            Z = z,
        };
    }

    [ReadMethod, DataFormat(typeof(float))]
    public VectorF ReadAbsoluteFloatPositionF()
    {
        return new VectorF
        {
            X = ReadSingle(),
            Y = ReadSingle(),
            Z = ReadSingle()
        };
    }

    [ReadMethod]
    public SoundPosition ReadSoundPosition() => new(this.ReadInt(), this.ReadInt(), this.ReadInt());

    [ReadMethod]
    public Angle ReadAngle() => new(this.ReadByte());

    /// <summary>
    /// Reads a text component as network NBT: a compound, or the plain string or list of components vanilla's
    /// component codec also writes.
    /// </summary>
    [ReadMethod]
    public ChatMessage ReadChat()
    {
        // Check the tag against vanilla's network NBT limits before projecting any nested collections. The projection
        // then reads it again, since it also accepts shapes the NBT model doesn't (see ReadChatNbt).
        NbtReader.ReadNetworkTag(this.AsSpan(this.size - this.offset), out _);

        return ProjectChat(this.ReadChatNbt(this.ReadByte()));
    }

    #region Generic Read Methods
    public byte ReadByte()
    {
        var buffer = this.ReadUntil(ByteSize);

        return buffer[0];
    }

    public sbyte ReadSignedByte() => (sbyte)this.ReadByte();

    [ReadMethod]
    public string ReadString(int maxLength = 32767)
    {
        var length = ReadVarInt();

        // An empty string can end a packet, including on encrypted buffers: there is no payload to read.
        if (length == 0)
            return string.Empty;

        var buffer = this.ReadUntil(length);

        var value = Encoding.UTF8.GetString(buffer);
        if (maxLength > 0 && value.Length > maxLength)
            throw new ArgumentException($"string ({value.Length}) exceeded maximum length ({maxLength})", nameof(maxLength));

        return value;
    }

    [ReadMethod]
    public bool ReadBoolean() => this.ReadByte() == 1;

    public TEnum ReadSignedByte<TEnum>() where TEnum : Enum => (TEnum)Enum.Parse(typeof(TEnum), this.ReadByte().ToString());
    public TEnum ReadUnsignedByte<TEnum>() where TEnum : Enum => (TEnum)Enum.Parse(typeof(TEnum), this.ReadByte().ToString());
    public TEnum ReadInt<TEnum>() where TEnum : Enum => (TEnum)Enum.Parse(typeof(TEnum), this.ReadInt().ToString());
    public TEnum ReadVarInt<TEnum>() where TEnum : Enum => (TEnum)Enum.Parse(typeof(TEnum), this.ReadVarInt().ToString());

    [ReadMethod]
    public ulong ReadUnsignedLong()
    {
        var buffer = this.ReadUntil(LongSize);

        return BinaryPrimitives.ReadUInt64BigEndian(buffer);
    }

    public short ReadShort()
    {
        var buffer = this.ReadUntil(ShortSize);

        return BinaryPrimitives.ReadInt16BigEndian(buffer);
    }

    public int ReadInt()
    {
        var buffer = this.ReadUntil(IntSize);

        return BinaryPrimitives.ReadInt32BigEndian(buffer);
    }

    public long ReadLong()
    {
        var buffer = this.ReadUntil(LongSize);

        return BinaryPrimitives.ReadInt64BigEndian(buffer);
    }

    public double ReadDouble()
    {
        var buffer = this.ReadUntil(LongSize);

        return BinaryPrimitives.ReadDoubleBigEndian(buffer);
    }

    public float ReadSingle()
    {
        var buffer = this.ReadUntil(FloatSize);

        return BinaryPrimitives.ReadSingleBigEndian(buffer);
    }

    public ushort ReadUnsignedShort()
    {
        var buffer = this.ReadUntil(ShortSize);

        return BinaryPrimitives.ReadUInt16BigEndian(buffer);
    }

    // Vanilla's limit on a packet's uncompressed size.
    private const int MaxUncompressedPacketLength = 8 * 1024 * 1024;

    /// <summary>
    /// Reads a packet from a frame (without its length prefix) in the compressed format: the packet's uncompressed
    /// length, or 0 when it's sent uncompressed, then its id and data, zlib-compressed unless the length is 0.
    /// </summary>
    internal static PacketData ReadCompressedPacket(byte[] frame)
    {
        var header = new NetworkBuffer(frame);
        var dataLength = header.ReadVarInt();
        var start = header.Offset;

        byte[] body;
        if (dataLength == 0)
        {
            body = frame[start..];
        }
        else
        {
            if (dataLength is < 0 or > MaxUncompressedPacketLength)
                throw new InvalidDataException($"Invalid uncompressed packet length {dataLength}.");

            // Anything the data inflates to beyond the uncompressed length is ignored, but data that fails zlib's
            // checksum is rejected even when it fills the packet.
            body = new byte[dataLength];
            using var decoder = new ZLibDecoder();
            var status = decoder.Decompress(frame.AsSpan(start), body, out _, out var written);
            if (status == OperationStatus.InvalidData)
                throw new InvalidDataException("A compressed packet is corrupt.");

            if (written != dataLength)
                throw new InvalidDataException($"A compressed packet inflated to {written} of {dataLength} bytes.");
        }

        var packet = new NetworkBuffer(body);
        var id = packet.ReadVarInt();
        return new PacketData { Id = id, NetworkBuffer = new NetworkBuffer(body[packet.Offset..]) };
    }

    protected virtual byte[] ReadUntil(int size)
    {
        this.ValidateOffset();

        var span = this.AsSpan(size);

        this.offset += size;
        this.BytesPending -= size;

        return span.ToArray();
    }

    #endregion

    [ReadMethod]
    public byte[] ReadByteArray()
    {
        var length = ReadVarInt();
        // ReadUInt8Array takes a length of 0 to mean one comes next, and ReadUntil throws at the end for no bytes.
        return length == 0 ? [] : ReadUInt8Array(length);
    }

    /// <summary>Reads a VarInt length, then that many bytes; throws when the length is over <paramref name="maxLength"/>.</summary>
    public byte[] ReadByteArray(int maxLength)
    {
        var length = this.ReadVarInt();
        if (length < 0 || length > maxLength)
            throw new InvalidDataException($"Byte array length {length} is outside 0 to {maxLength}.");

        // ReadUntil throws at the end of the buffer even for no bytes, and an empty array can end a packet.
        return length == 0 ? [] : this.ReadUntil(length);
    }

    /// <summary>Reads the rest of the buffer; throws when it's longer than <paramref name="maxLength"/>.</summary>
    public byte[] ReadRemainingBytes(int maxLength)
    {
        var length = (int)(this.size - this.offset);
        if (length > maxLength)
            throw new InvalidDataException($"{length} remaining bytes are more than {maxLength}.");

        return length == 0 ? [] : this.ReadUntil(length);
    }

    /// <summary>Reads a VarInt count, then that many longs.</summary>
    public long[] ReadLongArray()
    {
        var values = new long[this.ReadCount(LongSize)];
        for (var i = 0; i < values.Length; i++)
            values[i] = this.ReadLong();
        return values;
    }

    /// <summary>Reads a VarInt count, then that many VarInts.</summary>
    public int[] ReadVarIntArray()
    {
        var values = new int[this.ReadCount(ByteSize)];
        for (var i = 0; i < values.Length; i++)
            values[i] = this.ReadVarInt();
        return values;
    }

    /// <summary>
    /// Reads a VarInt count of values at least <paramref name="minimumSize"/> bytes each, rejecting counts the rest of
    /// the buffer can't hold before anything is allocated for them.
    /// </summary>
    private int ReadCount(int minimumSize)
    {
        var count = this.ReadVarInt();
        if (count < 0 || count > (this.size - this.offset) / minimumSize)
            throw new InvalidDataException($"Count {count} is more than the rest of the packet holds.");
        return count;
    }

    /// <summary>Reads a bit set as a VarInt count of longs, then the longs (Java's <c>BitSet.toLongArray</c>).</summary>
    public BitSet ReadBitSet() => new(this.ReadLongArray());

    /// <summary>
    /// Reads a bit set of <paramref name="size"/> bits as <c>ceil(size / 8)</c> bytes, lowest bit first (Java's
    /// <c>BitSet.toByteArray</c>, padded to the size).
    /// </summary>
    public BitSet ReadFixedBitSet(int size)
    {
        var bytes = this.ReadUntil((size + 7) / 8);
        var bits = new BitSet();
        for (var i = 0; i < size; i++)
            bits.SetBit(i, (bytes[i / 8] & (1 << (i % 8))) != 0);
        return bits;
    }

    /// <summary>Reads a network NBT compound (no root name); throws when it's an empty (end) tag.</summary>
    public NbtCompound ReadNbtCompound() =>
        this.ReadOptionalNbtCompound() ?? throw new InvalidDataException("Expected an NBT compound, but found an end tag.");

    /// <summary>Reads a network NBT compound (no root name), or null for an empty (end) tag.</summary>
    /// <exception cref="InvalidDataException">The tag is not a compound, or is invalid or too big.</exception>
    public NbtCompound? ReadOptionalNbtCompound() => this.ReadNetworkTag() switch
    {
        null => null,
        NbtCompound compound => compound,
        INbtTag tag => throw new InvalidDataException($"Expected an NBT compound, but found {tag.Type}.")
    };

    /// <summary>
    /// Reads a network NBT tag in place, as vanilla's FriendlyByteBuf.readNbt does: no root name, and at most its
    /// 2 MiB quota. Returns null for an empty (end) tag.
    /// </summary>
    private INbtTag? ReadNetworkTag()
    {
        var tag = NbtReader.ReadNetworkTag(this.AsSpan(this.size - this.offset), out var bytesRead);

        this.offset += bytesRead;
        this.BytesPending -= bytesRead;
        return tag;
    }

    [ReadMethod]
    public byte[] ReadUInt8Array(int length = 0)
    {
        if (length == 0)
            length = ReadVarInt();

        var result = this.ReadUntil(length);

        return result;
    }

    public int ReadRegistryId(string registry) => this.ToLocalId(registry, this.ReadVarInt());

    public int? ReadRegistryHolder(string registry)
    {
        var id = this.ReadVarInt();
        return id == 0 ? null : this.ToLocalId(registry, id - 1);
    }

    public IdSet ReadIdSet(string registry) => IdSet.Read(this, registry);

    /// <inheritdoc cref="INetStreamReader.ReadIdSet()"/>
    [Obsolete("Name the set's registry with ReadIdSet(string), so its ids are translated across a connection.")]
    public IdSet ReadIdSet() => IdSet.Read(this);

    // The local id of the connection's id of the registry (see IdMaps). An entry this process lacks throws, so a
    // component naming it keeps its bytes (ReadDataComponent).
    private int ToLocalId(string registry, int id)
    {
        if (this.IdMaps is not RegistryIdMaps maps)
            return id;

        var local = maps.Get(registry).ToLocal(id);
        return local >= 0 ? local : throw new MissingRegistryEntryException(registry, id);
    }

    public SoundEvent ReadSoundEvent() => new()
    {
        ResourceLocation = this.ReadString(),
        FixedRange = this.ReadOptionalFloat()
    };

    public TValue[] ReadLengthPrefixedArray<TValue>(Func<TValue> read)
    {
        var count = this.ReadVarInt();
        var list = new TValue[count];

        for (var i = 0; i < count; i++)
            list[i] = read();

        return list;
    }

    public AttributeModifier ReadAttributeModifier() => new()
    {
        Id = this.ReadVarInt(),
        Uuid = this.ReadGuid(),
        Name = this.ReadString(),
        Value = this.ReadDouble(),
        Operation = this.ReadVarInt<AttributeOperation>(),
        Slot = this.ReadVarInt<AttributeSlot>()
    };

    [ReadMethod]
    public SignedMessage ReadSignedMessage() =>
        new() { UserId = this.ReadGuid(), Signature = this.ReadUInt8Array(256) };

    [ReadMethod]
    public ArgumentSignature ReadArgumentSignature() => new()
    {
        ArgumentName = this.ReadString(16),
        Signature = this.ReadUInt8Array(256)
    };

    public PotionEffectData ReadPotionEffectData() => new()
    {
        Id = this.ReadVarInt(),
        Amplifier = this.ReadVarInt(),
        Duration = this.ReadVarInt(),
        Ambient = this.ReadBoolean(),
        ShowIcon = this.ReadBoolean(),
        ShowParticles = this.ReadBoolean(),
        HiddenEffect = this.ReadBoolean() ? this.ReadPotionEffectData() : null
    };

    [ReadMethod, DataFormat(typeof(float))]
    public Angle ReadFloatAngle() => ReadSingle();

    public int? ReadOptionalInt() => this.ReadBoolean() ? this.ReadInt() : null;
    public float? ReadOptionalFloat() => this.ReadBoolean() ? this.ReadSingle() : null;
    public bool? ReadOptionalBoolean() => this.ReadBoolean() ? this.ReadBoolean() : null;
    public string? ReadOptionalString() => this.ReadBoolean() ? this.ReadString() : null;

    protected void ValidateOffset()
    {
        if (this.offset >= this.data.Length)
            throw new IndexOutOfRangeException("Reached end of buffer");
    }
}
