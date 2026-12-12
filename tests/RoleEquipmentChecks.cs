using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace SailingEra;

internal static class RoleEquipmentChecks
{
    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("角色裝備驗收失敗，" + message);
    }

    private static IEnumerable<DependencyObject> Elements(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var element in Elements(child)) yield return element;
    }

    internal static void Run(string root)
    {
        string path = Path.Combine(root, "PlayerData");
        var inventory = Enumerable.Range(0, 8).SelectMany(n => n == 7 ? new[] { "7" } : new[] { $"{n}", $"{n}.old" })
            .SelectMany(name =>
            {
                var save = new SaveFile(File.ReadAllBytes(Path.Combine(path, name)), name[0] - '0');
                var items = save.ReadRoleEquipment();
                Require(items.Select(i => i.Guid).Distinct().Count() == items.Length, "裝備實例重複");
                var worn = items.Where(i => i.Owner != 0);
                Require(worn.Select(i => (i.Owner, i.Slot)).Distinct().Count() == worn.Count(), "角色欄位重複");
                return items;
            }).ToArray();
        Require(inventory.Length == 226 && inventory.Count(g => g.Owner != 0) == 57, "十五檔穿戴與背包件數");

        byte[] source = File.ReadAllBytes(Path.Combine(path, "4"));
        var file = new SaveFile(source, 4);
        var gear = file.ReadRoleEquipment();
        var role = file.ReadRoles().Single(r => r.Id == 131);
        Require(gear.Where(g => g.Owner == role.Id).OrderBy(g => g.Slot).Select(g => (g.Slot, g.Id))
            .SequenceEqual([(0, 10215), (1, 31000), (3, 33028)]), "稀疏欄位和圖鑑外的穿戴者");
        Require(gear.Where(g => g.Id == 31005).Select(g => g.Owner).Order().SequenceEqual([0, 0, 152, 153]),
            "同款裝備的空閒件數和不同穿戴者");
        bool hasLocal = RoleEquipmentDefinition.Find(31000) != null;
        if (hasLocal)
        {
            Require(inventory.All(g => RoleEquipmentDefinition.Find(g.Id) != null) &&
                RoleEquipmentDefinition.Find(31000)!.Normal == "攻擊 +10" &&
                RoleEquipmentDefinition.Find(32000)!.Normal == "生命 +30" &&
                RoleEquipmentDefinition.Find(33028) is { Normal: "格鬥 +1", ExclusiveHero: 130, Exclusive: "格鬥 +1、演奏 +1" } &&
                RoleEquipmentDefinition.Find(10215) is { Name: "航海家之戒" } ring &&
                ring.Special.Split('、').Length == 20 && ring.Special.Split('、').All(s => s.EndsWith(" +1")),
                "一般、生命雙目標、專屬與特殊效果");
        }
        else Console.WriteLine("本機遊戲版本不符或未安裝，未執行角色裝備效果對照。");

        var panel = BridgeWindow.RoleEquipmentPanel(file, role);
        string Content() => string.Join("|", Elements(panel).OfType<TextBlock>().Select(t => t.Text));
        var choice = Elements(panel).OfType<ComboBox>().Single();
        Require(Content().Contains("3　空欄") && Content().Contains("匕首") && !Elements(panel).OfType<Button>().Any(),
            "角色裝備應保留空欄且唯讀");
        choice.SelectedItem = choice.Items.Cast<string>().Single(s => s.Contains("#31005"));
        Require(Content().Contains("未穿戴 2 件") && Content().Contains("安德魯（第 2 欄）") &&
            Content().Contains("阿布杜拉（第 1 欄）") && Content().Contains(hasLocal ? "攻擊 +18" : "效果未確認"),
            "切換同款裝備後的歸屬與效果");
        Require(file.ReadRoleEquipment().SequenceEqual(gear), "查詢不應改變背包");

        // 僅改記憶體副本的 ListEquip 槽位，DicRoleEquips 仍保留第 2 欄。
        byte[] data = Packed.Inflate(source, 32 << 20);
        int Int(int p) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(p));
        int Follow(int p) => p + Int(p);
        int Field(int p, int n) => p + BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(p - Int(p) + 4 + n * 2));
        int list = Follow(Field(Follow(Field(Follow(12), 16)), 1));
        int dagger = Enumerable.Range(0, Int(list)).Select(i => Follow(list + 4 + 4 * i))
            .Single(row => Int(Field(Follow(Field(row, 1)), 0)) == 31000);
        Require(Int(Field(dagger, 0)) == 1, "錯誤案例應定位原有第 2 欄");
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(Field(dagger, 0)), 2);
        var damaged = new SaveFile(Packed.Deflate(data), 4);
        var warning = BridgeWindow.RoleEquipmentPanel(damaged, role);
        Require(Elements(warning).OfType<TextBlock>().Any(t => t.Text.Contains("穿戴紀錄不符")) &&
            !Elements(warning).OfType<ComboBox>().Any(), "兩份穿戴紀錄衝突時不應列出錯誤歸屬");
        Console.WriteLine("通過角色裝備查閱，15 檔共 57 件穿戴、169 件未穿戴，含同款多人與紀錄不符。");
    }
}
