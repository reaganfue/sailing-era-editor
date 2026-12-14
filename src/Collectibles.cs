using System;
using System.Linq;

namespace SailingEra;

internal sealed partial class SaveFile
{
    // Build 12609440 的隔離槽 4、5、7 含這些書籍的原生 FBPlayerItemData。
    private static bool IsWitnessedBook(int id) => id is
        71001 or 71003 or 71006 or 71011 or 71013 or 71016 or 71017 or 71018 or
        71021 or 71022 or 71023 or 71026 or 71028 or 71033 or 71041 or 71042 or
        71043 or 71046 or 71047 or 71048 or 71051 or 71053 or 71056 or 71057 or
        71058 or 71061 or 71063 or 71071 or 71076 or 71077 or 71078 or 71081 or
        71082 or 71083 or 71086 or 71087 or 71088 or 71091 or 71092 or 71096 or
        71098 or 71104 or 71105 or 71106 or 71107 or 71108 or 71109 or 71112 or
        71113 or 71114 or 71115 or 71118 or 71121 or 71122 or 71123 or 71124 or
        71127 or 71128 or 71146 or 71148 or 71149 or 71150 or 71151;

    // TreasureMap.type=3。隔離槽 7 有實際持有的圖，並由同版 TreasureMap 表逐筆對照。
    private static int WitnessedMapClue(int id) => id switch
    {
        60101 => 90101,
        60402 => 90402,
        60601 => 90601,
        _ => 0
    };

    private bool HasCollectibleTreasureProgress(int itemId, int clue)
    {
        var root = Table(Pointer(12), 54);
        int treasure = Pointer(root[31]), bound = Pointer(root[30]);
        var fields = Table(treasure, 10);
        var keys = ExplorationIds(fields[3]);
        int values = Pointer(fields[4], bound), keyStart = Pointer(fields[3], bound);
        Require(values >= treasure + Size(treasure) && keyStart + 4 + 4 * keys.Length <= bound &&
            Int(values) == keys.Length && values + 4 + keys.Length <= keyStart &&
            At(values + 4, keys.Length).IndexOfAnyExcept((byte)0, (byte)1) < 0,
            "藏寶線索鍵值或旗標未核對。");

        // DugTreasures、LookoutTreasures、DamageTreasures、TreasureItemsDicKey、DiscoveryTreasures。
        bool progress = keys.Contains(clue);
        foreach (int index in new[] { 0, 1, 2, 6, 8 })
        {
            if (fields[index] == 0 && index is 0 or 2) continue;
            int start = Pointer(fields[index], bound);
            var ids = ExplorationIds(fields[index]);
            Require(start >= treasure + Size(treasure) && start + 4 + 4 * ids.Length <= bound,
                "藏寶進度清單位置未核對。");
            progress |= ids.Contains(clue);
        }
        var locations = Table(Pointer(root[13]), 2, 3);
        bool mapped = TableVector(locations[0], 4096)
            .Select(row => Scalar(row, Table(row, 3)[0]))
            .Any(id => id == itemId || id == clue);
        bool logged = JournalClues(root).Any(row => row.Entry.Id == clue);
        return progress || mapped || logged;
    }

    private (int Quantity, int Room, string Reason, string Note) CollectibleStock(EquipmentStock stock, int itemId)
    {
        var held = stock.Bag.Where(entry => entry.Id == itemId).ToArray();
        long count = held.Sum(entry => (long)entry.Count);
        Require(count <= int.MaxValue, "收藏品持有件數超出支援範圍。");
        int clue = WitnessedMapClue(itemId);
        string reason = clue == 0 && !IsWitnessedBook(itemId) ? "此物品的原生持有實例或使用條件未核對，僅供查閱。" :
            held.Length != 0 ? "背包已有此物品，保留原有件數。" :
            ReadGainedItems().Contains(itemId) ? "曾取得此物品，可能已使用，僅開放首次加入。" :
            clue != 0 && HasCollectibleTreasureProgress(itemId, clue) ? "已有對應的藏寶線索、地圖標記或尋寶進度，保留目前進度。" :
            stock.Bag.Length == 0 ? "缺少可核對的物品識別碼。" :
            stock.Bag.Length >= stock.Capacity ? "背包已滿。" : "";
        if (reason.Length != 0) return ((int)count, 0, reason, "");
        string note = clue != 0 ? "限首次加入一張，保留尋寶進度。" : "限首次加入一本，閱讀由遊戲處理。";
        return ((int)count, 1, "", note);
    }

    internal (int Quantity, int Room, string Reason, string Note) ReadCollectible(int itemId) =>
        CollectibleStock(EquipmentInventory(), itemId);

    private byte[] BuildCollectible(EquipmentStock stock, int itemId, int amount, out BagEntry added)
    {
        Require(amount == 1, "書籍與藏寶圖每次可加入一件。");
        var status = CollectibleStock(stock, itemId);
        Require(status.Room == 1, status.Reason);
        added = new BagEntry(itemId, 1, NextItemGuid(stock.Bag.Max(item => item.Guid), 1));
        int[] tables = TableVector(stock.BagField, stock.Capacity).ToArray();
        using var writer = new InventoryWriter(raw);
        int cell = writer.Vector(stock.BagField, tables.Length + 1);
        foreach (int table in tables)
        {
            writer.Point(cell, writer.CopyItem(raw, table));
            cell += 4;
        }
        writer.Point(cell, writer.Item(added.Id, added.Count, added.Guid));
        MarkGainedItem(writer, itemId);
        return writer.Finish();
    }

    private void CheckCollectible(byte[] candidate, byte[] expected, EquipmentStock stock, BagEntry added)
    {
        var read = new SaveFile(candidate, Slot);
        Require(expected.AsSpan().SequenceEqual(read.raw), "回讀的書籍、藏寶圖或其他存檔資料與預覽不符。");
        var after = read.EquipmentInventory();
        Require(after.Capacity == stock.Capacity && after.Bag.SequenceEqual(stock.Bag.Append(added)) &&
            after.Items.SequenceEqual(stock.Items) &&
            read.ReadGainedItems().SequenceEqual(ReadGainedItems().Append(added.Id)),
            "背包、裝備或物品取得紀錄回讀不符。");
    }

    internal byte[] WithCollectible(int itemId, int amount)
    {
        var stock = EquipmentInventory();
        byte[] expected = BuildCollectible(stock, itemId, amount, out var added);
        byte[] candidate = Packed.Deflate(expected);
        CheckCollectible(candidate, expected, stock, added);
        return candidate;
    }

    internal void VerifyCollectible(byte[] candidate, int itemId, int amount)
    {
        var stock = EquipmentInventory();
        byte[] expected = BuildCollectible(stock, itemId, amount, out var added);
        CheckCollectible(candidate, expected, stock, added);
    }
}
