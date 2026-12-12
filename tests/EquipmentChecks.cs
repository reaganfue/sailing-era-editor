using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;

namespace SailingEra;

internal static class EquipmentChecks
{
    private static void Require(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("裝備驗收失敗，" + reason);
    }

    private static void Reject(Action action, string reason)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("未攔截裝備異常，" + reason);
    }

    internal static void Run(string root)
    {
        using var catalog = new StreamReader(typeof(EquipmentChecks).Assembly.GetManifestResourceStream("ItemCatalog.tsv")!);
        var items = catalog.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(r => r.Split('\t')).Where(r => r[0] == "裝備").Select(r => int.Parse(r[1])).ToArray();
        Require(items.Length == 156 && items.All(id => SaveFile.EquipmentCategory(id) != "") &&
            SaveFile.EquipmentCategory(34000) == "武器" && SaveFile.EquipmentCategory(34025) == "防具" &&
            SaveFile.EquipmentCategory(33001) == "服飾" && SaveFile.EquipmentCategory(33011) == "工具", "圖鑑分類");

        byte[] source = File.ReadAllBytes(Path.Combine(root, "PlayerData", "0"));
        var file = new SaveFile(source, 0);
        var before = file.ReadEquipment(31000);
        Require(before.Quantity == 0 && before.Room > 2 && before.Reason == "", "初始匕首數與可加入件數");
        byte[] candidate = file.WithEquipment(31000, 2);
        file.VerifyEquipment(candidate, 31000, 2);
        var added = new SaveFile(candidate, 0);
        Require(added.ReadEquipment(31000) == (2, 0, before.Room - 2, "") &&
            added.ReadGainedItems().SequenceEqual(file.ReadGainedItems().Append(31000)), "首次加入匕首及取得紀錄");

        // 從舊檔獨立定位背包、裝備、取得紀錄的指標。除這三處與總長度外，原有檔案不得改動。
        var original = Packed.Inflate(source, 32 << 20);
        int Follow(int p) => p + BinaryPrimitives.ReadInt32LittleEndian(original.AsSpan(p));
        int Field(int t, int n)
        {
            int v = t - BinaryPrimitives.ReadInt32LittleEndian(original.AsSpan(t));
            return t + BinaryPrimitives.ReadUInt16LittleEndian(original.AsSpan(v + 4 + 2 * n));
        }
        int rootTable = Follow(12);
        int bag = Field(Follow(Field(Follow(Field(rootTable, 5)), 0)), 1);
        int gear = Field(Follow(Field(rootTable, 16)), 1);
        int gained = Field(Follow(Field(rootTable, 6)), 1);
        var changed = Packed.Inflate(candidate, 32 << 20);
        changed[file.CoinOffset] ^= 1;
        Reject(() => file.VerifyEquipment(Packed.Deflate(changed), 31000, 2), "同時改動金幣");
        changed[file.CoinOffset] ^= 1;
        foreach (int p in new[] { 8, bag, gear, gained }) original.AsSpan(p, 4).CopyTo(changed.AsSpan(p));
        Require(changed.AsSpan(0, original.Length).SequenceEqual(original), "舊檔出現無關變動");

        int vector = Follow(bag);
        original.AsSpan(Field(Follow(vector + 4), 2), 8).CopyTo(original.AsSpan(Field(Follow(vector + 8), 2)));
        Reject(() => new SaveFile(Packed.Deflate(original), 0).WithEquipment(31000, 1), "重複物品識別碼");
        var worn = new SaveFile(File.ReadAllBytes(Path.Combine(root, "PlayerData", "4")), 4);
        var prior = worn.ReadEquipment(31000);
        var another = new SaveFile(worn.WithEquipment(31000, 1), 4);
        Require(prior.Worn > 0 && another.ReadEquipment(31000) == (prior.Quantity + 1, prior.Worn, prior.Room - 1, "") &&
            another.ReadGainedItems().SequenceEqual(worn.ReadGainedItems()), "已有穿戴者或重複取得");
        Reject(() => file.WithEquipment(32016, 1), "唯一裝備");
        Reject(() => file.WithEquipment(42003, 1), "非裝備");
        Reject(() => file.WithEquipment(31000, 0), "零件數");
        Reject(() => file.WithEquipment(31000, before.Room + 1), "超出背包容量");
        var full = new SaveFile(added.WithEquipment(31000, before.Room - 2), 0);
        Require(full.ReadEquipment(31000) is { Room: 0, Reason.Length: > 0 }, "恰好滿格");
        Reject(() => full.WithEquipment(31000, 1), "滿格後繼續新增");
        Console.WriteLine("通過裝備分類、首次取得、穿戴對照、容量、唯一識別碼與原檔差異驗證。");
    }
}
