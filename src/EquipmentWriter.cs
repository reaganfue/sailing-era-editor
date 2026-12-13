using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

// FlatBuffers 向量的元素只能向前引用。保留原檔的各區段、共用 vtable 和未解析欄位，
// 在尾端另建向量，僅回填該向量的指標與檔頭長度。
internal sealed class InventoryWriter : BinaryWriter
{
    internal InventoryWriter(byte[] source) : base(new MemoryStream(source.Length + 4096)) => Write(source);

    private MemoryStream Buffer => (MemoryStream)BaseStream;
    internal int Position => checked((int)BaseStream.Position);

    private void Align(int width, int remainder)
    {
        while (Position % width != remainder) Write((byte)0);
    }

    private void SetInt(int field, int value) =>
        BinaryPrimitives.WriteInt32LittleEndian(Buffer.GetBuffer().AsSpan(field, 4), value);

    internal void Point(int field, int destination)
    {
        if (field < 12 || field % 4 != 0 || destination % 4 != 0 || destination <= field || destination > Position)
            throw new InvalidDataException("新增物品的欄位或向量位置不符。");
        SetInt(field, destination - field);
    }

    internal int Vector(int field, int count)
    {
        Align(4, 0);
        Point(field, Position);
        Write(count);
        int first = Position;
        Write(new byte[checked(count * 4)]);
        return first;
    }

    internal void WriteIds(int field, int[] ids)
    {
        Align(4, 0);
        Point(field, Position);
        Write(ids.Length);
        foreach (int id in ids) Write(id);
    }

    internal int BeginRow(int size, int guidOffset, params ushort[] offsets)
    {
        Align(2, 0);
        int vtable = Position;
        Write(checked((ushort)(4 + offsets.Length * 2)));
        Write(checked((ushort)size));
        foreach (ushort offset in offsets) Write(offset);
        // 檔頭 12 位元組不計入 FlatBuffers 對齊。
        if (guidOffset == 0) Align(4, 0);
        else Align(8, (12 - guidOffset) & 7);
        int row = Position;
        Write(row - vtable);
        return row;
    }

    internal int BeginTable(int size, params ushort[] offsets) => BeginRow(size, 0, offsets);

    // FBPlayerItemData 僅含純值欄位。複製既有項目時維持對齊，仍指向原本的 vtable。
    internal int CopyItem(byte[] source, int table)
    {
        int vtable = checked(table - BinaryPrimitives.ReadInt32LittleEndian(source.AsSpan(table, 4)));
        int size = BinaryPrimitives.ReadUInt16LittleEndian(source.AsSpan(vtable + 2, 2));
        Align(8, table % 8);
        int row = Position;
        Write(row - vtable);
        Write(source, table + 4, size - 4);
        return row;
    }

    internal int Item(int id, int count, long guid, int quality = 0)
    {
        int row = quality == 0 ? BeginRow(20, 12, 4, 8, 12) : BeginRow(24, 16, 4, 8, 16, 0, 0, 12);
        Write(id);
        Write(count);
        if (quality != 0) Write(quality);
        Write(guid);
        return row;
    }

    internal byte[] Finish()
    {
        Align(8, 4);
        if (Position > 32 << 20) throw new InvalidDataException("加入後超出修改器支援的存檔大小。");
        SetInt(8, Position - 12);
        return Buffer.ToArray();
    }
}

internal sealed partial class SaveFile
{
    private int GainedField()
    {
        var root = Table(Pointer(12), 54);
        int props = Pointer(root[6]);
        var fields = Table(props, 2);
        Require(Size(props) == 12 && props + 12 <= Pointer(root[5]) &&
            fields[0] == props + 4 && fields[1] == props + 8, "取得紀錄與其他欄位重疊或順序不符。");
        return fields[1];
    }

    internal int[] ReadGainedItems()
    {
        int vector = Pointer(GainedField());
        int count = Int(vector);
        Require(count is >= 0 and <= 4096 && count <= (raw.Length - vector - 4) / 4, "物品取得紀錄長度異常。");
        var ids = new int[count];
        var seen = new HashSet<int>();
        for (int i = 0; i < count; ++i)
        {
            ids[i] = Int(vector + 4 + i * 4);
            Require(ids[i] > 0 && seen.Add(ids[i]), "物品取得紀錄有重複或無效的編號。");
        }
        return ids;
    }

    internal void MarkGainedItem(InventoryWriter writer, int itemId)
    {
        int[] ids = ReadGainedItems();
        if (ids.Contains(itemId)) return;
        Require(itemId > 0 && ids.Length < 4096, "無法新增物品取得紀錄。");
        writer.WriteIds(GainedField(), [..ids,itemId]);
    }

    // 同批取得的物品使用連續 Guid。跨容器再核對整個原檔，避免其他物件占用同一段編號。
    internal long NextItemGuid(long highestGuid, int amount)
    {
        Require(highestGuid > 0 && amount > 0, "無法配置物品識別碼。");
        long upper = LastItemGuid(highestGuid);
        for (int at = 12; at <= raw.Length - 8; at += 4)
        {
            long value = BinaryPrimitives.ReadInt64LittleEndian(raw.AsSpan(at, 8));
            if (value > highestGuid && value <= upper) highestGuid = value;
        }
        Require(upper - highestGuid >= amount, "同批物品識別碼不足，已停止加入。");
        return highestGuid + 1;
    }

    private static long LastItemGuid(long guid) => guid | ((1L << 22) - 1);
}
