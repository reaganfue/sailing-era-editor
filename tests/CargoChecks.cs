using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;

namespace SailingEra;

internal static class CargoChecks
{
    private static void Require(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("貨艙驗收失敗，" + reason);
    }

    private static void Reject(Action action, string reason)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("未攔截貨艙異常，" + reason);
    }

    internal static void Run(string root)
    {
        using var catalog = new StreamReader(typeof(CargoChecks).Assembly.GetManifestResourceStream("ItemCatalog.tsv")!);
        var ids = catalog.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(r => r.Split('\t')).Where(r => r[0] == "貨物").Select(r => int.Parse(r[1])).ToArray();
        Require(ids.Length == 155 && ids.All(id => SaveFile.CargoCategory(id) != "") &&
            ids.Select(SaveFile.CargoCategory).Distinct().Count() == 10 &&
            SaveFile.CargoCategory(21117) == "食品" && SaveFile.CargoCategory(22340) == "冰島特產", "貨品分類");

        string folder = Path.Combine(root, "PlayerData");
        byte[] original = File.ReadAllBytes(Path.Combine(folder, "0"));
        var file = new SaveFile(original, 0);
        const int cotton = 22101, wheat = 21102, dagger = 31000;
        Require(file.ReadCargo(cotton) == (9, 4, "") && file.ReadCargo(wheat) == (0, 4, ""), "棉花、空位或未持有小麥");
        byte[] candidate = file.WithCargo(wheat, 3);
        file.VerifyCargo(candidate, wheat, 3);
        var added = new SaveFile(candidate, 0);
        Require(added.ReadCargo(wheat) == (3, 1, "") && added.ReadCargo(cotton) == (9, 1, "") &&
            added.ReadGainedItems().SequenceEqual(file.ReadGainedItems().Append(wheat)), "新增小麥與取得紀錄");
        var full = new SaveFile(added.WithCargo(cotton, 1), 0);
        Require(full.ReadCargo(cotton) is { Quantity: 10, Room: 0, Reason.Length: > 0 } &&
            full.ReadGainedItems().SequenceEqual(added.ReadGainedItems()), "已有貨品增量、填滿及去重");
        Reject(() => full.WithCargo(wheat, 1), "貨艙已滿");
        Reject(() => file.WithCargo(wheat, 5), "超出剩餘容量");
        Reject(() => file.WithCargo(wheat, 0), "零件數");
        Reject(() => file.WithCargo(dagger, 1), "非貨品");
        Reject(() => file.WithCargo(22340, 1), "未核對 DLC");
        var empty = new SaveFile(File.ReadAllBytes(Path.Combine(folder, "3")), 3);
        Require(new SaveFile(empty.WithCargo(wheat, 1), 3).ReadCargo(wheat) == (1, 6, ""), "空船隊貨艙首次入庫");
        var crowded = new SaveFile(File.ReadAllBytes(Path.Combine(folder, "7")), 7);
        Require(crowded.ReadCargo(21202) is { Quantity: 9, Room: 0 }, "保留超出基礎艙位的既有貨品");

        // 交易貨品與裝備共用取得清單，依兩種順序入庫均要保留上一筆紀錄及對應容器。
        var gear = new SaveFile(file.WithEquipment(dagger, 1), 0);
        var mixed = new SaveFile(gear.WithCargo(wheat, 3), 0);
        var reversed = new SaveFile(added.WithEquipment(dagger, 1), 0);
        foreach (var both in new[] { mixed, reversed })
            Require(both.ReadEquipment(dagger).Quantity == 1 && both.ReadCargo(wheat) == (3, 1, "") &&
                both.ReadGainedItems().ToHashSet().SetEquals(file.ReadGainedItems().Append(wheat).Append(dagger)),
                "先加裝備或先加貨品時遺失其他物品");

        // 從原檔獨立走訪指標，核對舊區段只有總長度、貨艙向量及取得清單指標可變。
        byte[] source = Packed.Inflate(original, 32 << 20);
        int Read(int p) => BinaryPrimitives.ReadInt32LittleEndian(source.AsSpan(p));
        int Follow(int p) => p + Read(p);
        int Field(int row, int index) =>
            row + BinaryPrimitives.ReadUInt16LittleEndian(source.AsSpan(row - Read(row) + 4 + index * 2));
        int Child(int row, int index) => Follow(Field(row, index));
        int player = Follow(12);
        int team = Child(Child(Child(player, 18), 0), 0);
        int bag = Child(Child(team, 4), 0);
        int field = Field(bag, 1);
        var changed = Packed.Inflate(candidate, 32 << 20);
        changed[file.CoinOffset] ^= 1;
        Reject(() => file.VerifyCargo(Packed.Deflate(changed), wheat, 3), "其他資料遭更改");
        changed[file.CoinOffset] ^= 1;
        foreach (int p in new[] { 8, field, Field(Child(player, 6), 1) })
            source.AsSpan(p, 4).CopyTo(changed.AsSpan(p));
        Require(source.AsSpan().SequenceEqual(changed.AsSpan(0, source.Length)), "原始區段差異");
        void RejectChangedField(int offset, int value, string reason)
        {
            byte[] altered = (byte[])source.Clone();
            BinaryPrimitives.WriteInt32LittleEndian(altered.AsSpan(offset), value);
            Reject(() => new SaveFile(Packed.Deflate(altered), 0).WithCargo(wheat, 1), reason);
        }
        RejectChangedField(Field(team, 1), 131, "船隊擁有者不是主角");
        int points = Child(Child(bag, 2), 2);
        RejectChangedField(Field(Follow(points + 4), 1), 27, "艦隊與各船基礎容量不符");
        RejectChangedField(Field(Child(team, 4), 2), BitConverter.SingleToInt32Bits(float.NaN), "無效艙位比例");
        int vector = Follow(field);
        int guid = Field(Follow(vector + 4), 2);
        source.AsSpan(guid, 8).CopyTo(source.AsSpan(Field(Follow(vector + 8), 2)));
        Reject(() => new SaveFile(Packed.Deflate(source), 0).WithCargo(wheat, 1), "重複貨品識別碼");
        Console.WriteLine("通過貨品分類、首次及重複入艙、容量、原檔差異與裝備交錯加入測試。");
    }
}
