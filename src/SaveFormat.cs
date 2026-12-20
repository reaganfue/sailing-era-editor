using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text.Json;

namespace SailingEra;

// 只走訪已確認的 FlatBuffers 欄位。所有位址以解壓後的主檔起點為基準。
internal sealed partial class SaveFile
{
    public const long Maximum = 999_999_999;
    public int Slot { get; }
    public int Hero { get; }
    public int Level { get; }
    public int Port { get; }
    internal int? StoredPort { get; }
    internal int SeaArea
    {
        get
        {
            int sea=Pointer(Table(Pointer(12),54)[21]);
            return Scalar(sea,Table(sea,8)[0]);
        }
    }
    public string Date { get; }
    public long Coins { get; }
    public long Earned { get; }
    internal int CoinOffset { get; }
    private readonly byte[] raw;
    private readonly byte[] original;

    public SaveFile(byte[] data, int slot)
    {
        original = data;
        raw = Packed.Inflate(data, 32 * 1024 * 1024);
        Slot = slot;
        Require(slot is >= 0 and <= 9 && Int(0) == slot, "檔名與存檔內的槽號不同。");
        Require(Int(4) == 1 && Int(8) == raw.Length - 12, "不支援此存檔版本或檔案長度不符。");
        int root = Pointer(12);
        var fields = Table(root, 54);
        Require(fields[0] == 0 && fields[44] == 0 && root is 128 or 132, "未辨識的主表結構。");
        // 此版根表的非空欄位由低位址往高位址連續排列，所指區段順序相反。
        int next = root + 4, upper = raw.Length;
        for (int j = 1; j < fields.Length; j++)
        {
            if (j == 44 || (j == 45 && fields[j] == 0)) continue;
            Require(fields[j] == next, "主表欄位順序不符。");
            upper = Pointer(fields[j], upper);
            Require(upper >= root + Size(root), "主表區段重疊。");
            next += 4;
        }
        Require(next == root + Size(root), "主表長度不符。");

        int port = Pointer(fields[3]);
        var ports = Table(port, 15);
        StoredPort = ports[0] == 0 ? null : Scalar(port, ports[0]);
        Port = StoredPort??0;
        int currency = Pointer(fields[4]);
        int end = Vtable(port);
        var wallet = Table(currency, 1);
        Require(Size(currency) == 8 && wallet[0] == currency + 4 && end == currency + 130,
            "貨幣區段邊界與已驗證的版本不同。");
        int vector = Pointer(wallet[0], end);
        Require(vector == currency + 8 && Int(vector) == 3, "貨幣清單長度不符。");

        // 檢查向量、各表與可共用的 vtable 互不覆蓋，允許 vtable 位於資料之後。
        var ids = new HashSet<int>();
        var tables = new HashSet<int>();
        bool[] occupied = new bool[end - currency];
        void Mark(int start, int length)
        {
            Require(start >= currency && length > 0 && start <= end - length, "貨幣欄位越界。");
            for (int n = start - currency; n < start - currency + length; n++)
            {
                Require(!occupied[n], "貨幣區段重疊。");
                occupied[n] = true;
            }
        }
        Mark(currency, 24);
        for (int j = 0; j < 3; j++)
        {
            int entry = Pointer(vector + 4 + j * 4, end);
            var row = Table(entry, 3);
            Mark(entry, Size(entry));
            if (tables.Add(Vtable(entry))) Mark(Vtable(entry), 10);
            Require(Size(entry) >= 24 && row[0] == entry + 4 && row[1] == entry + 8 && row[2] == entry + 16,
                "貨幣數量欄位缺失或排列不同。");
            int id = Int(row[0]);
            Require(id is 1 or 2 or 4 && ids.Add(id), "貨幣 ID 重複或未辨識。");
            if (id == 1)
            {
                CoinOffset = row[1];
                Coins = Long(row[1]);
                Earned = Long(row[2]);
            }
        }
        Require(CoinOffset != 0, "找不到金錢欄位。");
        var roles = Table(Pointer(fields[19]), 7);
        int heroes = Pointer(roles[1]);
        Require(Int(heroes) is > 0 and <= 512, "主角清單長度異常。");
        int leader = Pointer(heroes + 4);
        var hero = Table(leader, 19, 20);
        Hero = Scalar(leader, hero[2]);
        Level = Scalar(leader, hero[3]);
        Require(Hero > 0 && Level > 0 && Port >= 0, "主角或港口資料不符。");
        int clock = Pointer(fields[25]);
        var world = Table(clock, 4);
        int year = Scalar(clock, world[0]), month = Scalar(clock, world[1]), day = Scalar(clock, world[2]);
        Require(year is > 0 and < 10000 && month is >= 1 and <= 12 && day is >= 1 and <= 31, "遊戲日期異常。");
        Date = $"{year} 年 {month} 月 {day} 日";
    }

    public byte[] WithCoins(long target)
    {
        Require(Coins is >= 1 and <= Maximum, "目前金額超出已支援的編輯範圍。");
        Require(target is >= 1 and <= Maximum, "請輸入 1 至 999,999,999 的整數。");
        if (target == Coins) return original;
        byte[] copy = (byte[])raw.Clone();
        BinaryPrimitives.WriteInt64LittleEndian(copy.AsSpan(CoinOffset, 8), target);
        byte[] candidate = Packed.Deflate(copy);
        Verify(candidate, target);
        return candidate;
    }

    // 驗證展開後的完整檔案，涵蓋所有未解析的欄位和陌生模組資料。
    public void Verify(byte[] candidate, long target)
    {
        var read = new SaveFile(candidate, Slot);
        Require(read.Coins == target && CoinOffset == read.CoinOffset &&
            raw.AsSpan(0, CoinOffset).SequenceEqual(read.raw.AsSpan(0, CoinOffset)) &&
            raw.AsSpan(CoinOffset + 8).SequenceEqual(read.raw.AsSpan(CoinOffset + 8)),
            "重新讀取後的金額不符，或其他資料有變動。");
    }

    private static void Require(bool ok, string reason)
    {
        if (!ok) throw new InvalidDataException(reason);
    }

    private ReadOnlySpan<byte> At(int at, int size)
    {
        Require(at >= 0 && at <= raw.Length - size, "存檔區段越界或截斷。");
        return raw.AsSpan(at, size);
    }
    private int Short(int p) => BinaryPrimitives.ReadUInt16LittleEndian(At(p, 2));
    private int Int(int p) => BinaryPrimitives.ReadInt32LittleEndian(At(p, 4));
    private int Scalar(int table, int p)
    {
        Require(p >= table + 4 && p <= table + Size(table) - 4 && p % 4 == 0, "缺少必要欄位或資料長度不符。");
        return Int(p);
    }
    private long Long(int p) => BinaryPrimitives.ReadInt64LittleEndian(At(p, 8));
    private int Pointer(int at, int limit = int.MaxValue)
    {
        int n = Int(at);
        Require(at >= 12 && n >= 4 && n <= Math.Min(limit, raw.Length) - at - 4 && n % 4 == 0, "存檔索引超出範圍。");
        return at + n;
    }
    private int Vtable(int p)
    {
        long v = (long)p - Int(p);
        Require(v >= 16 && v <= raw.Length - 4 && v % 2 == 0, "欄位索引無效。");
        return (int)v;
    }
    private int Size(int p) => Short(Vtable(p) + 2);
    private int[] Table(int p, int expected, int alternative = -1)
    {
        int v = Vtable(p), bytes = Short(v), size = Size(p);
        Require(bytes == 4 + expected * 2 || (alternative >= 0 && bytes == 4 + alternative * 2),
            "此版本的資料表欄位數尚未支援。");
        Require(size >= 4 && p <= raw.Length - size && v <= raw.Length - bytes &&
            (v + bytes <= p || p + size <= v), "資料表被截斷或重疊。");
        int[] fields = new int[(bytes - 4) / 2];
        for (int j = 0; j < fields.Length; j++)
        {
            int offset = Short(v + 4 + 2 * j);
            if (offset == 0) continue;
            Require(offset >= 4 && offset < size, "欄位超出資料表範圍。");
            fields[j] = p + offset;
        }
        return fields;
    }
}

internal sealed record SlotIndex(bool Automatic, string Saved, int Minutes)
{
    public static SlotIndex Read(byte[]? history, SaveFile file)
    {
        if (history == null) throw new InvalidDataException("缺少 PlayerDataHistory\\0，無法核對存檔索引。");
        var data = Packed.Inflate(history, 4 * 1024 * 1024);
        int offset = 0;
        JsonDocument Next()
        {
            if (data.Length - offset < 4) throw new InvalidDataException("存檔索引不完整。");
            int size = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset));
            offset += 4;
            if (size <= 0 || size > data.Length - offset) throw new InvalidDataException("存檔索引長度異常。");
            var doc = JsonDocument.Parse(data.AsMemory(offset, size));
            offset += size;
            return doc;
        }
        try
        {
            using var slots = Next();
            using var common = Next();
            if (common.RootElement.ValueKind != JsonValueKind.Object || offset != data.Length)
                throw new InvalidDataException("存檔索引含未知區段。");
            SlotIndex? found = null;
            foreach (var e in slots.RootElement.EnumerateArray())
            {
                if (e.GetProperty("storageIndex").GetInt32() != file.Slot) continue;
                if (found != null || e.GetProperty("IsEmptyStorage").GetBoolean() ||
                    e.GetProperty("selectedHeroId").GetInt32() != file.Hero ||
                    e.GetProperty("mainHeroLevel").GetInt32() != file.Level ||
                    e.GetProperty("stayAreaId").GetInt32() != file.SeaArea ||
                    e.GetProperty("stayInPortId").GetInt32() != file.Port)
                    throw new InvalidDataException("主檔與存檔索引不符或槽號重複。");
                string saved = e.GetProperty("timeOfStorage").GetString() ?? "";
                if (DateTime.TryParseExact(saved, "MM/dd/yyyy HH:mm:ss", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out DateTime time)) saved = time.ToString("yyyy/MM/dd HH:mm:ss", CultureInfo.InvariantCulture);
                found = new(e.GetProperty("isAutoSave").GetBoolean(), saved, e.GetProperty("totalGameMinutes").GetInt32());
            }
            return found ?? throw new InvalidDataException("索引缺少所選槽位。");
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new InvalidDataException("無法辨識存檔索引。", ex);
        }
    }
}

internal static class Packed
{
    // 將最後一個位元組單獨提供，避免 DeflateStream 預讀而掩蓋額外尾碼。
    private sealed class Input(byte[] data) : MemoryStream(data, false)
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (Position == Length) throw new InvalidDataException("存檔壓縮資料不完整。");
            return base.Read(buffer, offset, (int)Math.Min(count, Math.Max(1, Length - Position - 1)));
        }
        public override int Read(Span<byte> buffer)
        {
            if (Position == Length) throw new InvalidDataException("存檔壓縮資料不完整。");
            return base.Read(buffer[..(int)Math.Min(buffer.Length, Math.Max(1, Length - Position - 1))]);
        }
    }

    public static byte[] Inflate(byte[] data, int limit)
    {
        using var source = new Input(data);
        using var stream = new DeflateStream(source, CompressionMode.Decompress);
        using var output = new MemoryStream();
        byte[] buffer = new byte[65536];
        int n;
        while ((n = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (output.Length + n > limit) throw new InvalidDataException("解壓後超出支援大小。");
            output.Write(buffer, 0, n);
        }
        if (source.Position != source.Length) throw new InvalidDataException("壓縮資料含未知尾碼。");
        return output.ToArray();
    }

    public static byte[] Deflate(byte[] data)
    {
        using var output = new MemoryStream();
        using (var stream = new DeflateStream(output, CompressionLevel.Optimal, true)) stream.Write(data);
        return output.ToArray();
    }
}
