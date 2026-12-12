using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

internal sealed partial class SaveFile
{
    // Build 12609440 的 Item、ItemType、Cargo 與繁中表。
    // 僅列圖鑑中可交易、每件占一格的貨品。欄序為物品 ID、分類、初始品質、DLC 編號。
    private sealed record CargoTemplate(string Category, int Quality, int Dlc);
    private static readonly Lazy<Dictionary<int, CargoTemplate>> CargoCatalog = new(() =>
    {
        using var stream = typeof(SaveFile).Assembly.GetManifestResourceStream("CargoCatalog.tsv")
            ?? throw new InvalidDataException("缺少貨品資料表。");
        using var reader = new StreamReader(stream);
        var result = new Dictionary<int, CargoTemplate>();
        while (reader.ReadLine() is string line)
        {
            string[] fields = line.Split('\t');
            Require(fields.Length == 4 && int.TryParse(fields[0], out int id) && id > 0 &&
                fields[1].Length > 0 && int.TryParse(fields[2], out int quality) && quality > 0 &&
                int.TryParse(fields[3], out int dlc) && dlc >= 0 &&
                result.TryAdd(id, new(fields[1], quality, dlc)), "貨品資料表欄位不符或編號重複。");
        }
        return result;
    });

    internal static string CargoCategory(int itemId) =>
        CargoCatalog.Value.GetValueOrDefault(itemId)?.Category ?? "";

    private sealed record CargoEntry(int Table, int Id, long Guid);
    private sealed record CargoHold(int Field, int Slots, long HighestGuid, CargoEntry[] Entries);

    private CargoEntry ReadCargoEntry(int row)
    {
        // FBPlayerItemData 共九個純值欄位。保留買價、品質、特級與狀態等舊資料。
        int length = Short(Vtable(row));
        Require(length is >= 10 and <= 22 && length % 2 == 0, "貨品欄位數不符。");
        var fields = Table(row, (length - 4) / 2);
        int size = Size(row);
        Require(size is >= 20 and <= 48, "貨品資料長度不符。");
        ulong used = 0;
        for (int i = 0; i < fields.Length; i++)
        {
            if (fields[i] == 0) continue;
            int width = i switch { 2 => 8, 6 or 8 => 1, _ => 4 };
            int offset = fields[i] - row;
            ulong mask = ((1UL << width) - 1) << offset;
            Require(offset <= size - width && (fields[i] - 12) % width == 0 && (used & mask) == 0,
                "貨品欄位越界、重疊或未對齊。");
            used |= mask;
        }
        int id = Scalar(row, fields[0]);
        Require(id > 0 && Scalar(row, fields[1]) == 1 && fields[2] != 0 && Long(fields[2]) > 0,
            "貨品編號、單格件數或識別碼不符。");
        return new(row, id, Long(fields[2]));
    }

    private int CargoCapacity(int parent, int id)
    {
        foreach (var p in Properties(parent, 1))
            if (p.Id == id && OptionalInt(p.Table, p.Fields, 1) is int value && value >= 0) return value;
        throw new InvalidDataException("缺少可核對的基礎艙位。");
    }

    private CargoHold ReadCargoHold()
    {
        // PlayerShipHold → PlayerShipTeam.Parent → CargoBag.Parent.Items，與普通背包、港口倉庫分開。
        var root = Table(Pointer(12), 54);
        var hold = Table(Pointer(root[18]), 11);
        int team = Pointer(Table(Pointer(hold[0]), 1)[0]);
        var data = Table(team, 5, 6);
        int ships = Pointer(data[2]), end = Pointer(root[17]);
        Require(ships < end, "船隊資料超出所屬區段。");
        Require(Scalar(team, data[1]) == Hero && data[0] != 0 && data[0] <= team + Size(team) - 8 &&
            Long(data[0]) > 0, "船隊與主角不符或船隊識別碼無效。");
        long highest = Long(data[0]);
        long total = 0;
        var guids = new HashSet<long> { highest };
        foreach (int ship in TableVector(data[2], 5))
        {
            var fields = Table(ship, 23);
            Require(ship <= end - Size(ship) && fields[18] == 0 && fields[19] == 0 &&
                fields[20] != 0 && raw[fields[20]] == 1 && fields[1] != 0 &&
                fields[1] <= ship + Size(ship) - 8 && Long(fields[1]) > 0 && guids.Add(Long(fields[1])),
                "船隻歸屬或識別碼不符。");
            total += CargoCapacity(fields[0], 14);
            highest = Math.Max(highest, Long(fields[1]));
        }
        int bag = Pointer(data[4]);
        var cargo = Table(bag, 3);
        int parent = Pointer(cargo[0]);
        var items = Table(parent, 3);
        Require(bag >= team + Size(team) && parent == bag + Size(bag) && parent <= ships - Size(parent) &&
            items[1] == parent + 4 && items[2] == parent + 8 && items[0] == 0 && Size(parent) == 12,
            "貨艙物品向量的位置不符。");
        int capacity = CargoCapacity(items[2], 1);
        Require(capacity > 0 && capacity == total, "船隊與各船的基礎艙位不符，請重新核對存檔。");
        float ratio = BitConverter.Int32BitsToSingle(Scalar(bag, cargo[2]));
        Require(ratio is > 0 and <= 1, "貨艙分配比例不符。");
        // GetCargoSlotCountByCapacity 以單精度相乘後取最接近的整數，中點取偶數。
        // LockedCapacity 屬於補給艙。離線只計各船基本艙位，不預借遊戲中額外加成。
        double slots = Math.Round(capacity * ratio, MidpointRounding.ToEven);
        Require(slots <= 4096, "貨艙容量超出已支援的資料範圍。");
        var entries = TableVector(items[1], 4096).Select(ReadCargoEntry).ToArray();
        var gained = ReadGainedItems().ToHashSet();
        foreach (var entry in entries)
        {
            Require(guids.Add(entry.Guid) && gained.Contains(entry.Id), "貨艙內有重複的識別碼或缺少取得紀錄。");
            highest = Math.Max(highest, entry.Guid);
        }
        return new(items[1], (int)slots, highest, entries);
    }

    private static (int Quantity, int Room, string Reason) CargoStatus(CargoHold hold, int itemId)
    {
        int count = hold.Entries.Count(e => e.Id == itemId);
        if (!CargoCatalog.Value.TryGetValue(itemId, out var item)) return (count, 0, "查無可加入的交易貨品。");
        if (item.Dlc != 0) return (count, 0, "無法從存檔核對此貨品所需的 DLC，僅供查閱。");
        int room = hold.Slots - hold.Entries.Length;
        if (room <= 0) return (count, 0, "基本貨艙已滿。遊戲中的額外加成未計入可用艙位。");
        return (count, room, "");
    }

    internal (int Quantity, int Room, string Reason) ReadCargo(int itemId) =>
        CargoStatus(ReadCargoHold(), itemId);

    private InventoryStock CargoQuantity(CargoHold hold,int itemId)
    {
        var current = CargoStatus(hold,itemId);
        if (!CargoCatalog.Value.TryGetValue(itemId,out var item) || item.Dlc!=0)
            return new(current.Quantity,current.Quantity,current.Quantity,current.Reason,Array.Empty<long>(),Array.Empty<int>());
        // 每件貨品有獨立的識別、買價及品質，依原清單由後往前扣除普通貨品。
        // 保留補給、特級、特殊狀態和商會貨品，不把它們當作一般買賣的庫存。
        var removable = new List<long>();
        var prices = new List<int>();
        foreach (var entry in hold.Entries.Reverse().Where(e=>e.Id==itemId))
        {
            int row = entry.Table;
            var fields = Table(row,(Short(Vtable(row))-4)/2);
            int price = OptionalInt(row,fields,3) ?? 0;
            if (price<0 || (OptionalInt(row,fields,4) ?? 0)!=0 || (OptionalInt(row,fields,5) ?? 0)<=0 ||
                fields.Length>6 && fields[6]!=0 && raw[fields[6]]!=0 || (OptionalInt(row,fields,7) ?? 0)!=0 ||
                fields.Length>8 && fields[8]!=0 && raw[fields[8]]!=0) continue;
            removable.Add(entry.Guid);
            prices.Add(price);
        }
        return new(current.Quantity,current.Quantity-removable.Count,current.Quantity+current.Room,
            removable.Count==0 && current.Room==0 ? "基本貨艙已滿，沒有可安全減少的普通貨品。" : "",
            removable.ToArray(),prices.ToArray());
    }

    private byte[] SetCargoCount(CargoHold hold, int itemId, int target, out CargoEntry[] retained)
    {
        var stock = CargoQuantity(hold,itemId);
        stock.Validate(target);
        retained = hold.Entries;
        if (target==stock.Quantity) return raw;
        if (target>stock.Quantity) return BuildCargo(hold,itemId,target-stock.Quantity);
        var remove = stock.Removable.Take(stock.Quantity-target).ToHashSet();
        retained = hold.Entries.Where(e=>!remove.Contains(e.Guid)).ToArray();
        using var writer = new InventoryWriter(raw);
        int pointer = writer.Vector(hold.Field,retained.Length);
        foreach (var entry in retained)
        {
            writer.Point(pointer,writer.CopyItem(raw,entry.Table));
            pointer += 4;
        }
        return writer.Finish();
    }

    private byte[] BuildCargo(CargoHold hold, int itemId, int amount)
    {
        var status = CargoStatus(hold, itemId);
        Require(status.Reason.Length == 0, status.Reason);
        Require(amount > 0 && amount <= status.Room, $"請輸入 1 至 {status.Room} 件，不能超過基本貨艙空位。");
        int quality = CargoCatalog.Value[itemId].Quality;
        long guid = NextItemGuid(hold.HighestGuid, amount);
        using var writer = new InventoryWriter(raw);
        int pointer = writer.Vector(hold.Field, hold.Entries.Length + amount);
        foreach (var entry in hold.Entries)
        {
            writer.Point(pointer, writer.CopyItem(raw, entry.Table));
            pointer += 4;
        }
        for (int i = 0; i < amount; i++, pointer += 4)
            writer.Point(pointer, writer.Item(itemId, 1, guid + i, quality));
        MarkGainedItem(writer, itemId);
        return writer.Finish();
    }

    internal byte[] WithCargo(int itemId, int amount)
    {
        var hold = ReadCargoHold();
        byte[] expected = BuildCargo(hold, itemId, amount);
        byte[] result = Packed.Deflate(expected);
        CheckCargo(result, expected, hold, itemId, amount);
        return result;
    }

    internal void VerifyCargo(byte[] candidate, int itemId, int amount)
    {
        var hold = ReadCargoHold();
        CheckCargo(candidate, BuildCargo(hold, itemId, amount), hold, itemId, amount);
    }

    private void CheckCargo(byte[] candidate, byte[] expected, CargoHold before, int itemId, int amount)
    {
        var read = new SaveFile(candidate, Slot);
        Require(expected.AsSpan().SequenceEqual(read.raw), "貨艙或其他存檔資料與預覽不符。");
        var after = read.ReadCargoHold();
        Require(after.Slots == before.Slots && after.Entries.Length == before.Entries.Length + amount &&
            read.ReadGainedItems().Contains(itemId), "貨艙容量、件數或取得紀錄不符。");
        for (int i = 0; i < before.Entries.Length; i++)
        {
            int old = before.Entries[i].Table, current = after.Entries[i].Table;
            Require(Vtable(old) == read.Vtable(current) &&
                At(old + 4, Size(old) - 4).SequenceEqual(read.At(current + 4, read.Size(current) - 4)),
                "原有貨品的識別碼、成本或其他資料變動。");
        }
        foreach (var entry in after.Entries.Skip(before.Entries.Length))
        {
            var fields = read.Table(entry.Table, 6);
            Require(entry.Id == itemId && fields[3] == 0 && fields[4] == 0 &&
                read.Scalar(entry.Table, fields[5]) == CargoCatalog.Value[itemId].Quality,
                "新增貨品的編號、買價或初始品質不符。");
        }
    }
}
