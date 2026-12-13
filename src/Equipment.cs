using System;
using System.Collections.Generic;
using System.Linq;

namespace SailingEra;

internal sealed partial class SaveFile
{
    // Build 12609440 的 Item.type 31–34，限圖鑑中有 RoleEquipment 定義的項目。
    // 例如 34000 是武器、34025 是防具，不能按物品編號前兩位判定。
    internal static string EquipmentCategory(int itemId) => itemId switch
    {
        >= 31000 and <= 31023 or 34000 or >= 34018 and <= 34024 or 34027 or 34031 or 34032 or 34034 or 34044 => "武器",
        >= 32000 and <= 32013 or 32015 or 32016 or 34025 => "防具",
        33001 or 33002 or >= 33005 and <= 33010 or >= 33013 and <= 33015 or >= 33023 and <= 33027
            or >= 33029 and <= 33033 or 33035 or >= 33043 and <= 33071 or 33074 or 34001 or 34002
            or 34006 or 34007 or >= 34009 and <= 34011 or 34014 or 34026 or 34033 or 34038 or 34039 or 34042 => "服飾",
        33000 or 33003 or 33004 or 33011 or 33012 or >= 33016 and <= 33022 or 33028 or 33034
            or >= 33036 and <= 33042 or 34003 or 34004 or 34005 or 34008 or 34012 or 34015 or 34017
            or 34028 or 34029 or 34030 or >= 34035 and <= 34037 or 34040 or 34041 or 34043 => "工具",
        _ => ""
    };

    private sealed record BagEntry(int Id, int Count, long Guid);
    private sealed record Gear(BagEntry Item, int Slot, int Owner);
    private sealed record Wearer(int Id, long[] Guids);
    private sealed record EquipmentStock(int BagField, int GearField, int Capacity, BagEntry[] Bag, Gear[] Items,
        int WornField, Wearer[] Wearers);

    private BagEntry ReadBagEntry(int table)
    {
        var fields = Table(table, 3);
        Require(fields[0] == table + 4 && fields[1] == table + 8 && fields[2] == table + 12 &&
            fields[2] % 8 == 4 && Size(table) >= 20, "背包物品格式不符。");
        var item = new BagEntry(Int(fields[0]), Int(fields[1]), Long(fields[2]));
        Require(item.Id > 0 && item.Count > 0 && item.Guid > 0, "背包物品資料異常。");
        return item;
    }

    private Gear ReadGear(int table)
    {
        var fields = Table(table, 2, 3);
        int slot = OptionalInt(table, fields, 0) ?? 0;
        int owner = OptionalInt(table, fields, 2) ?? 0;
        var item = ReadBagEntry(Pointer(fields[1]));
        Require(item.Count == 1 && slot is >= 0 and <= 3 && (owner > 0 || (owner == 0 && slot == 0)),
            "裝備件數或穿戴位置異常。");
        return new Gear(item, slot, owner);
    }

    private EquipmentStock EquipmentInventory()
    {
        var root = Table(Pointer(12), 54);
        var playerBag = Table(Pointer(root[5]), 1);
        int container = Pointer(playerBag[0]);
        var bag = Table(container, 3);
        Require(Size(container) == 12 && container + 12 <= Pointer(root[4]) && bag[0] == 0 &&
            bag[1] == container + 4 && bag[2] == container + 8, "背包資料與其他欄位重疊或順序不符。");
        var parent = Table(Pointer(bag[2]), 6);
        var points = Properties(bag[2], 1).ToArray();
        Require(points.Length == 1 && points[0].Id == 1 &&
            new[] { 0, 1, 3, 4, 5 }.All(i => !TableVector(parent[i], 512).Any()), "背包容量含未辨識的修正。");
        var capacity = points[0];
        int limit = OptionalInt(capacity.Table, capacity.Fields, 1) ?? 0;
        Require(limit is > 0 and <= 4096 && limit == OptionalInt(capacity.Table, capacity.Fields, 2),
            "無法核對背包容量。");
        var entries = TableVector(bag[1], limit).Select(ReadBagEntry).ToArray();
        var byGuid = new Dictionary<long, BagEntry>();
        var gained = ReadGainedItems().ToHashSet();
        foreach (var entry in entries)
            Require(byGuid.TryAdd(entry.Guid, entry) && gained.Contains(entry.Id), "背包識別碼重複或缺少取得紀錄。");

        // ListEquip 含所有裝備。已穿戴的項目另存於 DicRoleEquips，必須逐件相符。
        int equipment = Pointer(root[16]);
        var playerEquip = Table(equipment, 2);
        Require(Size(equipment) == 12 && equipment + 12 <= Pointer(root[15]) && playerEquip[0] == equipment + 4 &&
            playerEquip[1] == equipment + 8, "裝備資料與穿戴紀錄重疊或順序不符。");
        var items = TableVector(playerEquip[1], limit).Select(ReadGear).ToArray();
        var unusedRoles = ReadRoles().Select(r => r.Id).ToHashSet();
        var worn = new Dictionary<long, Gear>();
        var wearers = new List<Wearer>();
        foreach (int row in TableVector(playerEquip[0], 512))
        {
            var role = Table(row, 2);
            int id = Scalar(row, role[0]);
            Require(unusedRoles.Remove(id), "穿戴裝備的角色不存在或重複。");
            var slots = new HashSet<int>();
            var equipped = TableVector(role[1], 4).Select(ReadGear).ToArray();
            foreach (var gear in equipped)
                Require(gear.Owner == id && slots.Add(gear.Slot) && worn.TryAdd(gear.Item.Guid, gear),
                    "角色裝備欄重複或穿戴者不符。");
            wearers.Add(new(id, equipped.Select(g => g.Item.Guid).ToArray()));
        }
        foreach (var gear in items)
        {
            Require(byGuid.Remove(gear.Item.Guid, out var entry) && gear.Item == entry, "裝備與背包物品不符。");
            if (gear.Owner != 0)
                Require(worn.Remove(gear.Item.Guid, out var copy) && copy == gear, "裝備的穿戴紀錄不符。");
        }
        Require(worn.Count == 0 && byGuid.Values.All(x => EquipmentCategory(x.Id) == ""), "裝備清單有缺漏。");
        return new EquipmentStock(bag[1], playerEquip[1], limit, entries, items, playerEquip[0], wearers.ToArray());
    }

    private static (int Quantity, int Worn, int Room, string Reason) EquipmentLimits(EquipmentStock stock, int itemId)
    {
        var owned = stock.Items.Where(g => g.Item.Id == itemId).ToArray();
        int room = stock.Capacity - stock.Bag.Length;
        string reason = EquipmentCategory(itemId) == "" ? "尚未核對這件船員裝備。" :
            itemId == 32016 ? "這是唯一裝備，暫不支援加入。" :
            stock.Bag.Length == 0 ? "缺少可核對的物品識別碼。" :
            room == 0 ? "背包已滿。" : "";
        return (owned.Length, owned.Count(g => g.Owner > 0), reason == "" ? room : 0, reason);
    }

    internal (int Quantity, int Worn, int Room, string Reason) ReadEquipment(int itemId) =>
        EquipmentLimits(EquipmentInventory(), itemId);

    private byte[] AddEquipment(int itemId, int amount, out EquipmentStock expected)
    {
        var stock = EquipmentInventory();
        var limits = EquipmentLimits(stock, itemId);
        Require(limits.Reason == "", limits.Reason);
        Require(amount > 0 && amount <= limits.Room, $"請加入 1 至 {limits.Room} 件裝備。");
        long guid = NextItemGuid(stock.Bag.Max(i => i.Guid), amount);
        var added = Enumerable.Range(0, amount).Select(i => new BagEntry(itemId, 1, guid + i)).ToArray();
        expected = stock with
        {
            Bag = stock.Bag.Concat(added).ToArray(),
            Items = stock.Items.Concat(added.Select(i => new Gear(i, 0, 0))).ToArray()
        };

        using var writer = new InventoryWriter(raw);
        MarkGainedItem(writer, itemId);
        int bag = writer.Vector(stock.BagField, expected.Bag.Length);
        foreach (var item in expected.Bag)
        {
            writer.Point(bag, writer.Item(item.Id, item.Count, item.Guid));
            bag += 4;
        }
        WriteGearList(writer, stock.GearField, expected.Items);
        return writer.Finish();
    }

    private static void WriteGearList(InventoryWriter writer, int field, Gear[] items)
    {
        int list = writer.Vector(field, items.Length);
        foreach (var gear in items)
        {
            int row = gear.Owner == 0 ? writer.BeginTable(8, 0, 4) : writer.BeginTable(16, 4, 8, 12);
            writer.Point(list, row);
            if (gear.Owner > 0) writer.Write(gear.Slot);
            int pointer = writer.Position;
            writer.Write(0);
            if (gear.Owner > 0) writer.Write(gear.Owner);
            writer.Point(pointer, writer.Item(gear.Item.Id, 1, gear.Item.Guid));
            list += 4;
        }
    }

    private void CheckEquipment(byte[] candidate, byte[] expectedBytes, EquipmentStock expected)
    {
        var read = new SaveFile(candidate, Slot);
        Require(expectedBytes.AsSpan().SequenceEqual(read.raw), "裝備寫回後存檔資料不符。");
        var stock = read.EquipmentInventory();
        Require(stock.Capacity == expected.Capacity && stock.Bag.SequenceEqual(expected.Bag) &&
            stock.Items.SequenceEqual(expected.Items) && stock.Wearers.Length == expected.Wearers.Length &&
            stock.Wearers.Zip(expected.Wearers).All(p => p.First.Id == p.Second.Id &&
                p.First.Guids.SequenceEqual(p.Second.Guids)), "背包、裝備或穿戴者重讀不符。");
    }

    internal byte[] WithEquipment(int itemId, int amount)
    {
        byte[] bytes = AddEquipment(itemId, amount, out var expected);
        byte[] candidate = Packed.Deflate(bytes);
        CheckEquipment(candidate, bytes, expected);
        return candidate;
    }

    internal void VerifyEquipment(byte[] candidate, int itemId, int amount)
    {
        byte[] bytes = AddEquipment(itemId, amount, out var expected);
        CheckEquipment(candidate, bytes, expected);
    }
}
