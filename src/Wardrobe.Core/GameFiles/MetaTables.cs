using System.Buffers.Binary;

namespace Wardrobe.Core.GameFiles;

/// <summary>
/// Equipment parameter tables (<c>equipmentparameter.eqp</c>, <c>gimmickparameter.gmp</c>): 64-bit entries in blocks of 160 sets.
/// Entry 0 is the block mask (bit n = block n present); a set in a missing block has entry 0.
/// Layout checked on the game files 2026-12-01 (eqp 23040 bytes = 18 blocks × 160 × 8, gmp 19200 = 15 blocks).
/// </summary>
public sealed class EqpTable
{
    public const int BlockSize = 160;
    private readonly ulong[] entries;
    private readonly ulong mask;

    public EqpTable(ReadOnlySpan<byte> data)
    {
        if (data.Length < 8 || data.Length % 8 != 0)
            throw new InvalidDataException($"Equipment parameter table has an unexpected size ({data.Length} bytes).");
        entries = new ulong[data.Length / 8];
        for (var i = 0; i < entries.Length; i++)
            entries[i] = BinaryPrimitives.ReadUInt64LittleEndian(data[(i * 8)..]);
        mask = entries[0];
        if ((int)ulong.PopCount(mask) * BlockSize != entries.Length)
            throw new InvalidDataException("Equipment parameter table: block mask does not match the file size.");
    }

    /// <summary>The full entry for a set (0 when its block is absent).</summary>
    public ulong Get(int setId)
    {
        if (setId <= 0)
            return 0;
        var block = setId / BlockSize;
        if (block >= 64 || (mask & (1UL << block)) == 0)
            return 0;
        var rank = (int)ulong.PopCount(mask & ((1UL << block) - 1));
        return entries[rank * BlockSize + setId % BlockSize];
    }

    /// <summary>Bits of an EQP entry that belong to a slot (body 2 bytes, legs, hands, feet 1 byte each, head 3 bytes).</summary>
    public static ulong SlotMask(string slot) => slot switch
    {
        "top" => 0x000000000000FFFFUL,
        "dwn" => 0x0000000000FF0000UL,
        "glv" => 0x00000000FF000000UL,
        "sho" => 0x000000FF00000000UL,
        "met" => 0xFFFFFF0000000000UL,
        _ => 0,
    };
}

/// <summary>
/// Per-race model table (<c>chara/xls/charadb/{equipment|accessory}deformerparameter/c####.eqdp</c>):
/// header (u16 id, u16 block size = 64, u16 block count), u16 block offsets (0xFFFF = absent, in entries), then the data;
/// the file is padded at the end.
/// Each u16 entry holds 2 bits per slot (bit 0 = own material, bit 1 = own model), slots in table order.
/// Checked 2026-12-01: the model bit matches the existence of the race's model file for 8094 of 8100 c0201 equipment slots.
/// </summary>
public sealed class EqdpTable
{
    private readonly byte[] data;
    private readonly int dataStart;
    private readonly int blockSize;
    private readonly ushort[] offsets;

    public EqdpTable(byte[] data)
    {
        this.data = data;
        if (data.Length < 6)
            throw new InvalidDataException("Race model table is too small.");
        blockSize = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(2));
        var count = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(4));
        dataStart = 6 + count * 2;
        if (blockSize == 0 || dataStart > data.Length)
            throw new InvalidDataException("Race model table header is not valid.");
        offsets = new ushort[count];
        for (var i = 0; i < count; i++)
            offsets[i] = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(6 + i * 2));
    }

    public ushort Get(int setId)
    {
        var block = setId / blockSize;
        if (setId < 0 || block >= offsets.Length || offsets[block] == 0xFFFF)
            return 0;
        var pos = dataStart + (offsets[block] + setId % blockSize) * 2;
        return pos + 2 <= data.Length ? BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(pos)) : (ushort)0;
    }

    /// <summary>Slot position in the table: head/ears 0, body/neck 1, hands/wrists 2, legs/right ring 3, feet/left ring 4.</summary>
    public static int SlotIndex(string slot) => slot switch
    {
        "met" or "ear" => 0,
        "top" or "nek" => 1,
        "glv" or "wrs" => 2,
        "dwn" or "rir" => 3,
        "sho" or "ril" => 4,
        _ => -1,
    };

    public (bool Material, bool Model) Flags(int setId, string slot)
    {
        var i = SlotIndex(slot);
        if (i < 0)
            return (false, false);
        var bits = Get(setId) >> (i * 2);
        return ((bits & 1) != 0, (bits & 2) != 0);
    }
}

/// <summary>
/// Extra skeleton table (<c>chara/xls/charadb/extra_{met|top|hir|fac}.est</c>): u32 count, count × (u16 set, u16 gender-race),
/// then count × u16 skeleton id. Checked on extra_top (590 entries) and extra_met (7171), 2026-12-01.
/// </summary>
public sealed class EstTable
{
    private readonly Dictionary<(int Set, int GenderRace), ushort> entries = new();

    public EstTable(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4)
            throw new InvalidDataException("Skeleton table is too small.");
        var count = (int)BinaryPrimitives.ReadUInt32LittleEndian(data);
        if (4 + count * 6 != data.Length)
            throw new InvalidDataException("Skeleton table size does not match its entry count.");
        for (var i = 0; i < count; i++)
        {
            var set = BinaryPrimitives.ReadUInt16LittleEndian(data[(4 + i * 4)..]);
            var gr = BinaryPrimitives.ReadUInt16LittleEndian(data[(6 + i * 4)..]);
            entries[(set, gr)] = BinaryPrimitives.ReadUInt16LittleEndian(data[(4 + count * 4 + i * 2)..]);
        }
    }

    public int Count => entries.Count;

    /// <summary>The skeleton id for a set and gender-race (e.g. 201), or 0 when none.</summary>
    public ushort Get(int setId, int genderRace) => entries.GetValueOrDefault((setId, genderRace));
}

public readonly record struct ImcEntry(byte MaterialId, byte DecalId, ushort AttributeMask, byte SoundId, byte VfxId, byte MaterialAnimationId);

/// <summary>
/// Variant table (<c>chara/equipment/e####/e####.imc</c>, accessories likewise): u16 variant count, u16 part mask, then
/// (count + 1) × parts entries of 6 bytes — variant 0 (default) first, variant-major. Entry: material id, decal id,
/// u16 (attribute mask 10 bits + sound id 6 bits), vfx id, material animation id. Checked against Lumina's ImcFile, 2026-12-01.
/// </summary>
public sealed class ImcTable
{
    private readonly ImcEntry[] entries;

    public int VariantCount { get; }
    public int PartCount { get; }
    public ushort PartMask { get; }

    public ImcTable(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4)
            throw new InvalidDataException("Variant table is too small.");
        VariantCount = BinaryPrimitives.ReadUInt16LittleEndian(data);
        PartMask = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
        PartCount = System.Numerics.BitOperations.PopCount(PartMask);
        var total = (VariantCount + 1) * PartCount;
        if (4 + total * 6 > data.Length)
            throw new InvalidDataException("Variant table is shorter than its header says.");
        entries = new ImcEntry[total];
        for (var i = 0; i < total; i++)
        {
            var e = data[(4 + i * 6)..];
            var attr = BinaryPrimitives.ReadUInt16LittleEndian(e[2..]);
            entries[i] = new ImcEntry(e[0], e[1], (ushort)(attr & 0x3FF), (byte)(attr >> 10), e[4], e[5]);
        }
    }

    /// <summary>
    /// Entry for a variant (0 = default) and a slot position (<see cref="EqdpTable.SlotIndex"/>). Parts are stored only for
    /// the bits set in <see cref="PartMask"/>, so the slot position is mapped to its rank among them; null when absent.
    /// </summary>
    public ImcEntry? Get(int variant, int slotIndex)
    {
        if (variant < 0 || variant > VariantCount || slotIndex is < 0 or > 15 || (PartMask & (1 << slotIndex)) == 0)
            return null;
        var rank = System.Numerics.BitOperations.PopCount((uint)(PartMask & ((1 << slotIndex) - 1)));
        return entries[variant * PartCount + rank];
    }
}
