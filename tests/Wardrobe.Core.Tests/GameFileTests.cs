using System.Buffers.Binary;
using System.Text;
using Wardrobe.Core.GameFiles;

namespace Wardrobe.Core.Tests;

public sealed class GameFileTests
{
    [Fact]
    public void Eqp_reads_blocks_through_the_mask()
    {
        // Blocks 0 and 2 present: 2 × 160 entries. Entry 0 is the mask.
        var data = new byte[2 * 160 * 8];
        BinaryPrimitives.WriteUInt64LittleEndian(data, 0b101);
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(5 * 8), 0x1234);
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan((160 + 10) * 8), 0xABCD_0000_0000_0000);
        var t = new EqpTable(data);

        Assert.Equal(0x1234UL, t.Get(5));
        Assert.Equal(0xABCD_0000_0000_0000UL, t.Get(330)); // block 2, index 10
        Assert.Equal(0UL, t.Get(200));                     // block 1 absent
        Assert.Equal(0UL, t.Get(0));
        Assert.Equal(0xABCD_0000_0000_0000UL & EqpTable.SlotMask("met"), t.Get(330) & EqpTable.SlotMask("met"));
        Assert.Throws<InvalidDataException>(() => new EqpTable(new byte[160 * 8 * 3]));
    }

    [Fact]
    public void Eqdp_reads_model_and_material_bits_per_slot()
    {
        const int bs = 64, bc = 3;
        var headerEnd = 6 + bc * 2;
        var data = new byte[headerEnd + 2 * bs * 2 + 100];
        BinaryPrimitives.WriteUInt16LittleEndian(data, 0x0101);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2), bs);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4), bc);
        ushort[] offsets = [0, 0xFFFF, 64];
        for (var i = 0; i < bc; i++)
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(6 + i * 2), offsets[i]);
        // set 3: body model+material (bits 2,3), feet material (bit 8); set 130 (block 2, index 2): head model (bit 1).
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(headerEnd + 3 * 2), 0b01_00_00_11_00);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(headerEnd + (64 + 2) * 2), 0b10);
        var t = new EqdpTable(data);

        Assert.Equal((true, true), t.Flags(3, "top"));
        Assert.Equal((true, false), t.Flags(3, "sho"));
        Assert.Equal((false, false), t.Flags(3, "met"));
        Assert.Equal((false, true), t.Flags(130, "met"));
        Assert.Equal((false, true), t.Flags(130, "ear")); // accessory tables use the same positions
        Assert.Equal(0, t.Get(70));                       // block 1 absent
        Assert.Equal(0, t.Get(5000));                     // beyond the table
    }

    [Fact]
    public void Est_maps_set_and_gender_race_to_skeleton()
    {
        var data = new byte[4 + 2 * 6];
        BinaryPrimitives.WriteUInt32LittleEndian(data, 2);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4), 100);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(6), 201);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(8), 377);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(10), 101);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(12), 7);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(14), 9);
        var t = new EstTable(data);
        Assert.Equal((7, 9, 0), ((int)t.Get(100, 201), (int)t.Get(377, 101), (int)t.Get(100, 101)));
        Assert.Throws<InvalidDataException>(() => new EstTable(data.AsSpan(0, 10)));
    }

    [Fact]
    public void Imc_maps_slots_to_present_parts_and_splits_attribute_and_sound()
    {
        // 1 variant, parts head(0), body(1), feet(4) present.
        const ushort mask = 0b10011;
        var data = new byte[4 + 2 * 3 * 6];
        BinaryPrimitives.WriteUInt16LittleEndian(data, 1);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2), mask);
        void Entry(int i, byte mat, ushort attrSound, byte vfx)
        {
            var e = data.AsSpan(4 + i * 6);
            e[0] = mat;
            BinaryPrimitives.WriteUInt16LittleEndian(e[2..], attrSound);
            e[4] = vfx;
        }

        Entry(0, 1, 0x03FF, 0);           // default head
        Entry(4, 7, 0x07FF, 3);           // variant 1, rank 1 = body: attributes 0x3FF, sound 1, vfx 3
        Entry(5, 9, 0x0001, 0);           // variant 1, rank 2 = feet
        var t = new ImcTable(data);

        Assert.Equal((1, 3, 3), (t.VariantCount, t.PartCount, (int)t.PartMask & 0b11));
        Assert.Equal(new ImcEntry(7, 0, 0x3FF, 1, 3, 0), t.Get(1, 1));
        Assert.Equal(9, t.Get(1, 4)!.Value.MaterialId);
        Assert.Null(t.Get(1, 2)); // hands not in the mask
        Assert.Null(t.Get(2, 1)); // no variant 2
        Assert.Equal(1, t.Get(0, 0)!.Value.MaterialId);
    }

    internal static byte[] Mdl(params string[] strings)
    {
        var block = Encoding.ASCII.GetBytes(string.Join("\0", strings) + "\0");
        var data = new byte[0x44 + 136 + 8 + block.Length + 32];
        BinaryPrimitives.WriteUInt32LittleEndian(data, 0x01000006);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x0C), 1);
        var at = 0x44 + 136;
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at), (uint)strings.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at + 4), (uint)block.Length);
        block.CopyTo(data, at + 8);
        data.AsSpan(data.Length - 32).Fill(0xEE); // stands in for the model data that follows
        return data;
    }

    [Fact]
    public void Model_material_names_are_retargeted_in_place_without_touching_race_or_skin()
    {
        var mdl = Mdl("atr_nek", "j_kosi", "/mt_c0201b0001_bibo.mtrl", "/mt_c0101e0797_top_a.mtrl", "/mt_c0101e0797_top_b.mtrl", "shp_xyz");

        Assert.Equal(["/mt_c0201b0001_bibo.mtrl", "/mt_c0101e0797_top_a.mtrl", "/mt_c0101e0797_top_b.mtrl"], MdlStrings.Materials(mdl).Select(s => s.Text));
        var (copy, edits) = MdlStrings.RetargetMaterials(mdl, 'e', 797, 120);

        Assert.Equal(mdl.Length, copy.Length);
        Assert.Equal(["/mt_c0101e0120_top_a.mtrl", "/mt_c0101e0120_top_b.mtrl"], edits.Select(e => e.After));
        Assert.Equal(["/mt_c0201b0001_bibo.mtrl", "/mt_c0101e0120_top_a.mtrl", "/mt_c0101e0120_top_b.mtrl"], MdlStrings.Materials(copy).Select(s => s.Text));
        Assert.Equal(3 * 2, Enumerable.Range(0, mdl.Length).Count(i => mdl[i] != copy[i])); // "797" → "120" (leading 0 kept), twice
        Assert.Empty(MdlStrings.RetargetMaterials(mdl, 'a', 797, 120).Edits); // accessory kind does not match equipment names
        Assert.Equal(mdl, MdlStrings.RetargetMaterials(mdl, 'e', 1, 2).Data);   // nothing to change: identical copy
    }

    [Fact]
    public void Model_files_with_unknown_versions_or_broken_blocks_are_refused()
    {
        var mdl = Mdl("/mt_c0101e0797_top_a.mtrl");
        var wrongVersion = (byte[])mdl.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(wrongVersion, 0x01000009);
        Assert.Throws<InvalidDataException>(() => MdlStrings.Read(wrongVersion));
        var broken = (byte[])mdl.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(broken.AsSpan(0x44 + 136 + 4), 100_000);
        Assert.Throws<InvalidDataException>(() => MdlStrings.Read(broken));
    }

    internal static byte[] Mtrl(string[] textures, string shader = "characterlegacy.shpk")
    {
        var table = new List<byte>();
        var offsets = new List<int>();
        foreach (var t in textures)
        {
            offsets.Add(table.Count);
            table.AddRange(Encoding.ASCII.GetBytes(t + "\0"));
        }

        var shpk = table.Count;
        table.AddRange(Encoding.ASCII.GetBytes(shader + "\0"));
        while (table.Count % 4 != 0)
            table.Add(0);
        var data = new byte[16 + textures.Length * 4 + table.Count + 64];
        BinaryPrimitives.WriteUInt32LittleEndian(data, 0x01030000);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4), (ushort)data.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(8), (ushort)table.Count);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(10), (ushort)shpk);
        data[12] = (byte)textures.Length;
        for (var i = 0; i < textures.Length; i++)
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(16 + i * 4), (ushort)offsets[i]);
        table.ToArray().CopyTo(data, 16 + textures.Length * 4);
        return data;
    }

    [Fact]
    public void Material_texture_paths_of_the_set_are_retargeted_and_others_are_kept()
    {
        var mtrl = Mtrl([
            "chara/equipment/e0797/texture/v01_c0201e0797_top_n.tex",
            "chara/equipment/e0797/texture/--c0201e0797_top_m.tex",
            "chara/bibo/skin_n.tex",
            "chara/equipment/e0005/texture/v01_c0101e0005_top_d.tex",
        ]);

        var (copy, edits) = MtrlStrings.RetargetTextures(mtrl, 'e', 797, 120);

        Assert.Equal([
            "chara/equipment/e0120/texture/v01_c0201e0120_top_n.tex",
            "chara/equipment/e0120/texture/--c0201e0120_top_m.tex",
            "chara/bibo/skin_n.tex",
            "chara/equipment/e0005/texture/v01_c0101e0005_top_d.tex",
        ], MtrlStrings.Textures(copy).Select(t => t.Text));
        Assert.Equal(2, edits.Count);
        Assert.Equal(mtrl.Length, copy.Length);
        Assert.Equal(mtrl.AsSpan(0, 16 + 4 * 4).ToArray(), copy.AsSpan(0, 16 + 4 * 4).ToArray()); // header and offsets untouched
    }

    [Fact]
    public void Material_files_with_bad_offsets_are_refused()
    {
        var mtrl = Mtrl(["chara/equipment/e0797/texture/v01_c0201e0797_top_n.tex"]);
        BinaryPrimitives.WriteUInt16LittleEndian(mtrl.AsSpan(16), 0xFFF0);
        Assert.Throws<InvalidDataException>(() => MtrlStrings.Textures(mtrl));
        var wrong = Mtrl([]);
        BinaryPrimitives.WriteUInt32LittleEndian(wrong, 0x01020000);
        Assert.Throws<InvalidDataException>(() => MtrlStrings.Textures(wrong));
    }
}
