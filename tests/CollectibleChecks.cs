using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;

namespace SailingEra;

internal static class CollectibleChecks
{
    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("書籍與藏寶圖驗收失敗，" + reason);
    }

    private static void Reject(Action action, string reason)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("書籍與藏寶圖未攔截異常，" + reason);
    }

    private static int Value(byte[] data, int at) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at));
    private static int Follow(byte[] data, int at) => at + Value(data, at);
    private static void Put(byte[] data, int at, int value) =>
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(at), value);

    private static int Field(byte[] data, int table, int index)
    {
        int vtable = table - Value(data, table);
        int offset = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(vtable + 4 + index * 2));
        Check(offset > 0, $"樣本欄位 {index} 缺失");
        return table + offset;
    }

    private static int Child(byte[] data, int table, int index) => Follow(data, Field(data, table, index));

    private static (int Container, int GainedField) InventoryFields(byte[] data)
    {
        int root = Follow(data, 12);
        return (Child(data, Child(data, root, 5), 0), Field(data, Child(data, root, 6), 1));
    }

    private static void CheckAddition(byte[] original, byte[] candidate, int slot, int id)
    {
        var before = new SaveFile(original, slot);
        var after = new SaveFile(candidate, slot);
        var prior = before.ReadBagTotals();
        var result = after.ReadBagTotals();
        Check(prior.Used + 1 == result.Used && prior.Capacity == result.Capacity &&
            result.Items.Count == prior.Items.Count + 1 && result.Items[id] == new InventoryAmount(1) &&
            prior.Items.All(item => result.Items.TryGetValue(item.Key, out var held) && item.Value == held),
            $"#{id} 恰增加一格，其他背包數量與穿戴不變");
        Check(after.ReadGainedItems().SequenceEqual(before.ReadGainedItems().Append(id)),
            $"#{id} 僅新增自己的取得紀錄");

        byte[] initial = Packed.Inflate(original, 32 << 20);
        byte[] edited = Packed.Inflate(candidate, 32 << 20);
        var (container, gained) = InventoryFields(initial);
        int bag = Field(initial, container, 1);
        Check(edited.Length > initial.Length && Follow(edited, bag) >= initial.Length &&
            Follow(edited, gained) >= initial.Length, "新向量應位於原始資料尾端");
        foreach (int p in new[] { 8, bag, gained })
            initial.AsSpan(p, 4).CopyTo(edited.AsSpan(p, 4));
        Check(initial.AsSpan().SequenceEqual(edited.AsSpan(0, initial.Length)),
            "原存檔僅回填檔頭長度、背包和取得紀錄指標，保留閱讀、線索、挖掘、任務與領獎原始資料");
    }

    internal static void Run(string root)
    {
        const int book = 71001, readBook = 71104, map = 60101, alternateMap = 60402, thirdMap = 60601;
        byte[] Load(int slot) => File.ReadAllBytes(Path.Combine(root, "PlayerData", slot.ToString()));
        byte[] original = Load(0);
        var start = new SaveFile(original, 0);
        using var catalog = new StreamReader(typeof(CollectibleChecks).Assembly.GetManifestResourceStream("ItemCatalog.tsv")!);
        var collectibles = catalog.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(row => row.Split('\t')).Where(row => row[0] is "書籍" or "藏寶圖")
            .Select(row => int.Parse(row[1])).ToArray();
        var witnessed = new[] { 4, 5, 7 }.SelectMany(slot => new SaveFile(Load(slot), slot).ReadBagTotals().Items.Keys)
            .Intersect(collectibles).ToHashSet();
        Check(witnessed.Count == 66 && collectibles.All(id =>
            start.ReadCollectible(id).Room == (witnessed.Contains(id) ? 1 : 0)),
            "圖鑑可加入範圍須與原生背包實例逐一相符");

        Check(start.ReadCollectible(book) is { Quantity: 0, Room: 1, Reason: "" },
            "首次加入有原生實例的技能書");
        byte[] withBook = start.WithCollectible(book, 1);
        start.VerifyCollectible(withBook, book, 1);
        CheckAddition(original, withBook, 0, book);
        var existing = new SaveFile(withBook, 0);
        Check(existing.ReadCollectible(book) is { Quantity: 1, Room: 0 }, "加入後只讀");
        Reject(() => existing.WithCollectible(book, 1), "重複加入");

        var nativeMap = new SaveFile(Load(7), 7);
        foreach (int id in new[] { map, alternateMap, thirdMap })
            Check(nativeMap.ReadCollectible(id) is { Quantity: 1, Room: 0 } &&
                nativeMap.ReadGainedItems().Contains(id), $"原生藏寶圖 #{id} 持有及取得紀錄");
        Check(existing.ReadCollectible(map) is { Quantity: 0, Room: 1, Reason: "" }, "首次加入未使用藏寶圖");
        byte[] withMap = existing.WithCollectible(map, 1);
        existing.VerifyCollectible(withMap, map, 1);
        CheckAddition(withBook, withMap, 0, map);
        Check(new SaveFile(withMap, 0).ReadCollectible(map) is { Quantity: 1, Room: 0 }, "重讀後禁止再次加入地圖");
        Check(new SaveFile(withMap, 0).ReadCollectible(alternateMap) is { Quantity: 0, Room: 1 },
            "只限制相同識別碼的藏寶圖");

        var multiple = new SaveFile(Load(4), 4);
        Check(multiple.ReadCollectible(71026) is { Quantity: 2, Room: 0 }, "舊版自然取得的兩件仍可完整讀取");
        Reject(() => multiple.WithCollectible(71026, 1), "已持有同一本書兩件");
        Check(nativeMap.ReadCollectible(readBook) is { Quantity: 0, Room: 0 } past &&
            past.Reason.Contains("曾取得"), "曾取得但背包已沒有的語言書鎖定");
        Reject(() => nativeMap.WithCollectible(readBook, 1), "可能已讀或使用");
        foreach (int id in new[] { 70023, 71004, 64101, 22340 })
            Reject(() => start.WithCollectible(id, 1), $"學院書、占位模板、沉船圖或 DLC 物品 #{id}");
        foreach (int amount in new[] { -1, 0, 2, int.MaxValue })
            Reject(() => start.WithCollectible(book, amount), "數量邊界");

        byte[] full = Packed.Inflate(original, 32 << 20);
        var (container, _) = InventoryFields(full);
        int points = Child(full, Child(full, container, 2), 2);
        int capacity = Follow(full, points + 4);
        int used = start.ReadBagTotals().Used;
        Put(full, Field(full, capacity, 1), used);
        Put(full, Field(full, capacity, 2), used);
        var filled = new SaveFile(Packed.Deflate(full), 0);
        Check(filled.ReadCollectible(book) is { Quantity: 0, Room: 0, Reason: "背包已滿。" }, "背包無空位");
        Reject(() => filled.WithCollectible(book, 1), "滿包加入");

        // 原生槽的藏寶紀錄保留相同結構，只換成已核對過的測試地圖之線索。
        byte[] journal = Packed.Inflate(Load(4), 32 << 20);
        int treasure = Child(journal, Follow(journal, 12), 31);
        int keyVector = Child(journal, treasure, 3);
        Put(journal, keyVector + 4, 90101);
        var priorClue = new SaveFile(Packed.Deflate(journal), 4);
        Check(priorClue.ReadCollectible(map) is { Quantity: 0, Room: 0 } clue &&
            clue.Reason.Contains("藏寶線索"), "已有同一藏寶圖線索時停止加入");
        Reject(() => priorClue.WithCollectible(map, 1), "有線索但未持有藏寶圖");
        Put(journal, keyVector + 4, 90403);
        int items = Child(journal, treasure, 6);
        Put(journal, items + 4, 90101);
        var priorTreasure = new SaveFile(Packed.Deflate(journal), 4);
        Reject(() => priorTreasure.WithCollectible(map, 1), "對應寶物紀錄存在而線索不存在");
        Put(journal, items + 4, 90403);
        journal[Child(journal, treasure, 4) + 4] = 2;
        var malformedJournal = new SaveFile(Packed.Deflate(journal), 4);
        Reject(() => malformedJournal.WithCollectible(map, 1), "藏寶旗標格式不明");

        Reject(() => start.VerifyCollectible(withBook, alternateMap, 1), "回讀候選寫入不同物品");
        byte[] changed = existing.WithCoins(existing.Coins + 1);
        Reject(() => start.VerifyCollectible(changed, book, 1), "回讀候選夾帶金幣變更");
        Check(Load(0).SequenceEqual(original), "來源槽未被修改");
        Console.WriteLine("通過書籍與藏寶圖首次各一件、原生多件、重複、已取得、藏寶進度、滿包及原始資料保留。");
    }
}
