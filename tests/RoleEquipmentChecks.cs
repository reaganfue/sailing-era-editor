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

    private static void Reject(Action change, string reason)
    {
        try { change(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("角色裝備未攔截" + reason);
    }

    private static void CheckWear(string path, string[] samples)
    {
        foreach (string name in samples)
        {
            int slot = name[0] - '0';
            byte[] source = File.ReadAllBytes(Path.Combine(path, name));
            var file = new SaveFile(source, slot);
            // 第 3 槽僅有已穿戴的航海家之戒，先新增匕首，測新增裝備與穿戴的連續操作。
            if (slot == 3)
            {
                source = file.WithEquipment(31000, 1);
                file = new SaveFile(source, slot);
            }
            int id = slot switch { 3 or 7 => 31000, 5 or 6 => 31008, _ => 31005 };
            int owner = slot switch { 4 => 119, 7 => 131, _ => file.Hero };
            var stock = file.ReadRoleEquipment();
            var item = stock.First(g => g.Id == id && g.Owner == 0);
            Require(!stock.Any(g => g.Owner == owner && g.Slot == 3), name + " 原本第 4 欄須空白");
            Require(file.WithRoleEquipment(owner, 3, 0).AsSpan().SequenceEqual(source), "卸下空欄仍寫入");
            var equipped = file.WithRoleEquipment(owner, 3, item.Guid);
            file.VerifyRoleEquipment(equipped, owner, 3, item.Guid);
            var read = new SaveFile(equipped, slot);
            Require(read.ReadRoleEquipment().SequenceEqual(stock.Select(g =>
                g.Guid == item.Guid ? g with { Owner = owner, Slot = 3 } : g)), name + " 穿戴實例或其他裝備變動");
            Require(read.WithRoleEquipment(owner, 3, item.Guid).AsSpan().SequenceEqual(equipped), "相同裝備仍寫入");

            // 獨立定位兩份裝備清單。只允許更新檔頭長度與這兩個指標，原背包、角色、貨幣及其他區段須完整保留。
            var before = Packed.Inflate(source, 32 << 20);
            var after = Packed.Inflate(equipped, 32 << 20);
            int Int(int p) => BinaryPrimitives.ReadInt32LittleEndian(before.AsSpan(p));
            int Follow(int p) => p + Int(p);
            int Field(int t, int n) => t + BinaryPrimitives.ReadUInt16LittleEndian(before.AsSpan(t-Int(t)+4+2*n));
            int gear = Follow(Field(Follow(12), 16));
            foreach (int p in new[] { 8, Field(gear, 0), Field(gear, 1) })
                before.AsSpan(p, 4).CopyTo(after.AsSpan(p));
            Require(after.AsSpan(0, before.Length).SequenceEqual(before), name + " 原有資料出現無關改動");

            var removed = read.WithRoleEquipment(owner, 3, 0);
            read.VerifyRoleEquipment(removed, owner, 3, 0);
            var restored = new SaveFile(removed, slot);
            Require(restored.ReadRoleEquipment().SequenceEqual(stock) &&
                restored.ReadGainedItems().SequenceEqual(file.ReadGainedItems()) &&
                restored.ReadEquipment(id) == file.ReadEquipment(id), name + " 卸下後歸屬、取得紀錄或件數不符");
        }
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
        var samples = Enumerable.Range(0, 8).SelectMany(n => n == 7 ? new[] { "7" } : new[] { $"{n}", $"{n}.old" }).ToArray();
        var inventory = samples.SelectMany(name =>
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

        var copies = gear.Where(g => g.Id == 31005 && g.Owner == 0).ToArray();
        long selected = copies[1].Guid;
        if (!hasLocal || Game.Build() != Game.Supported)
        {
            Reject(() => file.WithRoleEquipment(131, 1, selected), "缺少相符裝備資料表");
            Console.WriteLine("未執行穿戴與卸下，缺少同版遊戲資料表。");
            return;
        }
        CheckWear(path, samples);
        Reject(() => damaged.WithRoleEquipment(131, 1, selected), "兩份穿戴紀錄衝突");
        data = Packed.Inflate(source, 32 << 20);
        IEnumerable<int> Rows(int vector) => Enumerable.Range(0, Int(vector)).Select(i => Follow(vector+4+4*i));
        int roles = Follow(Field(Follow(Field(Follow(12), 19)), 1));
        int companion = Rows(roles).Single(r => Int(Field(r, 2)) == 131);
        int status = Field(companion, 17);
        Require(status == companion + 7 && data[status] == 1, "離隊案例的樣本位置");
        data[status] = 0;
        var away = new SaveFile(Packed.Deflate(data), 4);
        Reject(() => away.WithRoleEquipment(131, 1, selected), "不在隊的角色");
        data[status] = 1;

        // 在記憶體內將未穿戴的 32014 改成唯一裝備，三份物品編號同步，避免只測到資料不一致。
        int bag = Follow(Field(Follow(Field(Follow(Field(Follow(12), 5)), 0)), 1));
        int gained = Follow(Field(Follow(Field(Follow(12), 6)), 1));
        int bagId = Rows(bag).Select(r => Field(r, 0)).Single(p => Int(p) == 32014);
        int listId = Rows(list).Select(r => Field(Follow(Field(r, 1)), 0)).Single(p => Int(p) == 32014);
        int gainedId = Enumerable.Range(0, Int(gained)).Select(i => gained + 4 + i*4).Single(p => Int(p) == 32014);
        foreach (int p in new[] { bagId, listId, gainedId })
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(p), 32016);
        var unique = new SaveFile(Packed.Deflate(data), 4);
        long uniqueGuid = unique.ReadRoleEquipment().Single(g => g.Id == 32016 && g.Owner == 0).Guid;
        Reject(() => unique.WithRoleEquipment(131, 2, uniqueGuid), "唯一裝備");
        Reject(() => file.WithRoleEquipment(131, -1, selected), "負數欄位");
        Reject(() => file.WithRoleEquipment(131, 4, selected), "第 5 欄");
        Reject(() => file.WithRoleEquipment(9999, 1, selected), "不存在的角色");
        Reject(() => file.WithRoleEquipment(131, 1, long.MaxValue), "未持有的實例");
        Reject(() => file.WithRoleEquipment(131, 1, gear.Single(g => g.Owner == 153).Guid), "隊友使用中的裝備");
        Reject(() => file.WithRoleEquipment(131, 2, gear.Single(g => g.Id == 31000).Guid), "自己的其他欄位");
        Reject(() => file.WithRoleEquipment(131, 0, selected), "替換受保護的航海家之戒");
        Reject(() => file.WithRoleEquipment(131, 0, 0), "卸除航海家之戒");
        Reject(() => file.WithRoleEquipment(131, 2, gear.Single(g => g.Id == 32014).Guid), "圖鑑外裝備");
        var replacement = file.WithRoleEquipment(131, 1, selected);
        file.VerifyRoleEquipment(replacement, 131, 1, selected);
        var changed = new SaveFile(replacement, 4);
        var prior = gear.Single(g => g.Id == 31000);
        Require(changed.ReadRoleEquipment().SequenceEqual(gear.Select(g =>
            g.Guid == prior.Guid ? g with { Owner = 0, Slot = 0 } :
            g.Guid == selected ? g with { Owner = 131, Slot = 1 } : g)), "未按指定實例換裝或原件未歸還");
        Reject(() => changed.WithRoleEquipment(131, 2, copies[0].Guid), "同人同款重複穿戴");
        Reject(() => file.VerifyRoleEquipment(replacement, 131, 1, copies[0].Guid), "驗證時同款實例錯置");
        Reject(() => file.VerifyRoleEquipment(changed.WithCoins(changed.Coins == 1 ? 2 : 1), 131, 1, selected),
            "換裝夾帶金額變更");
        Require(new SaveFile(changed.WithRoleEquipment(131, 1, prior.Guid), 4).ReadRoleEquipment().SequenceEqual(gear),
            "換回原裝備後清單不符");

        // 同款限制不應誤傷同分類。第 3 欄再穿戴一件武器，原本的第 4 欄不得移位。
        var filled = new SaveFile(file.WithRoleEquipment(131, 2, selected), 4);
        Require(filled.ReadRoleEquipment().SequenceEqual(gear.Select(g =>
            g.Guid == selected ? g with { Owner = 131, Slot = 2 } : g)), "填入空欄影響其他位置");
        var special = new SaveFile(file.WithEquipment(31023, 1), 4);
        long specialGuid = special.ReadRoleEquipment().Single(g => g.Id == 31023).Guid;
        Reject(() => special.WithRoleEquipment(131, 2, specialGuid), "特殊效果");
        var seventh = new SaveFile(File.ReadAllBytes(Path.Combine(path, "7")), 7);
        var extra = new SaveFile(seventh.WithEquipment(33028, 1), 7);
        long tool = extra.ReadRoleEquipment().Last(g => g.Id == 33028).Guid;
        Reject(() => extra.WithRoleEquipment(130, 0, tool), "本人專屬效果");
        var shared = new SaveFile(extra.WithRoleEquipment(131, 0, tool), 7);
        Require(shared.ReadRoleEquipment().Single(g => g.Guid == tool) is { Owner: 131, Slot: 0 },
            "非專屬角色應可穿戴一般效果");
        Console.WriteLine("通過 15 檔穿戴、卸下、換裝、同款實例、空欄、專屬保護與無關資料比對。");
    }
}
