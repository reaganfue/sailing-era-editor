using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;

namespace SailingEra;

internal static class RoleChecks
{
    // 對照走訪，獨立從槽位資料取出測試欄位，不使用檢視工具回報的位置。
    private sealed class Fixture(byte[] bytes)
    {
        internal int Int(int p) => BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(p));
        private int Short(int p) => BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(p));
        private int Follow(int p) => p + Int(p);
        internal int Field(int table, int index)
        {
            int v = table - Int(table);
            if (4 + 2 * index >= Short(v)) throw new Exception("測試欄位缺失。");
            int delta = Short(v + 4 + 2 * index);
            return delta >= 4 ? table + delta : throw new Exception("欄位無實體資料。");
        }
        internal int Child(int table, int index) => Follow(Field(table, index));
        internal int[] List(int table, int index)
        {
            int v = Child(table, index);
            return Enumerable.Range(0, Int(v)).Select(i => Follow(v + 4 + 4 * i)).ToArray();
        }
        internal int[] Roles() => List(Child(Follow(12), 19), 1);
        internal int Property(int parent, int group, int key) =>
            List(parent, group).Single(row => Int(Field(Child(row, 0), 0)) == key);
    }

    private static void Require(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("角色驗收失敗，" + reason);
    }

    private static void CheckRoleChanges(byte[] compressed, byte[] expected, RoleInfo[] before)
    {
        var file = new SaveFile(compressed, 0);
        int id = before[0].Id;
        var changes = Enumerable.Range(1, 5).Select(n => new RoleChange(RoleValue.Stat, n, 9999))
            .Append(new(RoleValue.Skill, 103, 99)).Append(new(RoleValue.StaminaCurrent, 21, 9999))
            .Append(new(RoleValue.StaminaBase, 21, 9999)).ToArray();
        byte[] edited = file.WithRoleChanges(id, changes);
        Require(expected.AsSpan().SequenceEqual(Packed.Inflate(edited, 32 << 20)), "寫入結果與獨立定位的八處欄位不符");
        var unchanged = file.WithRoleChanges(id, [new(RoleValue.Stat, 1, before[0].Stats.Single(s => s.Id == 1).Value)]);
        Require(compressed.AsSpan().SequenceEqual(unchanged), "相同數值不應重新壓縮");

        // 兩人都有掌舵，指定第二人，並確認體力現值與基礎值能分開處理。
        var second = file.WithRoleChanges(before[1].Id, [new(RoleValue.Skill, 103, 1503), new(RoleValue.StaminaCurrent, 21, 0)]);
        var roles = new SaveFile(second, 0).ReadRoles();
        Require(roles[0].Skills.SequenceEqual(before[0].Skills) && roles[0].Bars.SequenceEqual(before[0].Bars) &&
            roles[1].Skills.Single(s => s.Id == 103).Value == 1503 &&
            roles[1].Bars.Single(b => b.Id == 21) == (before[1].Bars.Single(b => b.Id == 21) with { Current = 0 }),
            "非主角的技能高值、體力歸零或對照角色不符");

        static void RejectEdit(Action action, string reason)
        {
            try { action(); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("未攔截角色異常，" + reason);
        }
        RejectEdit(() => file.WithRoleChanges(int.MaxValue, changes), "未知角色");
        RejectEdit(() => file.WithRoleChanges(id, [new(RoleValue.Stat, 6, 10)]), "修改幸運");
        RejectEdit(() => file.WithRoleChanges(id, [new(RoleValue.StaminaBase, 8, 20)]), "修改生命");
        Require(before[0].Bars.Single(b => b.Id == 21) is { Current: 126, Base: 126 }, "探險體力原始樣本");
        RejectEdit(() => file.WithRoleChanges(id, [new(RoleValue.StaminaBase, 21, 1)]), "只降低探險體力基礎值至 1");
        RejectEdit(() => file.WithRoleChanges(id, [new(RoleValue.StaminaBase, 21, 0)]), "探險體力基礎值歸零");
        RejectEdit(() => file.WithRoleChanges(id, [new(RoleValue.StaminaCurrent, 21, 127)]), "探險體力現值超過基礎值");
        RejectEdit(() => file.WithRoleChanges(id, [new(RoleValue.StaminaCurrent, 21, 0),
            new(RoleValue.StaminaBase, 21, 0)]), "探險體力現值與基礎值同為零");
        var minimum = file.WithRoleChanges(id, [new(RoleValue.StaminaBase, 21, 1), new(RoleValue.StaminaCurrent, 21, 0)]);
        Require(new SaveFile(minimum, 0).ReadRoles()[0].Bars.Single(b => b.Id == 21) is { Current: 0, Base: 1 },
            "同時降低體力時應按最終值驗證");
        var high = new SaveFile(edited, 0).WithRoleChanges(id, [new(RoleValue.Skill, 103, 100)]);
        Require(new SaveFile(high, 0).ReadRoles()[0].Bars.Single(b => b.Id == 21) is { Current: 9999, Base: 9999 },
            "單改技能不應截斷既有高體力");
        RejectEdit(() => file.WithRoleChanges(id, [new(RoleValue.Skill, 23, 10)]), "誤用屬性 ID 當技能 ID");
        RejectEdit(() => file.WithRoleChanges(id, [new(RoleValue.Skill, 103, -1)]), "負數");
        RejectEdit(() => file.WithRoleChanges(id, [changes[0], changes[0]]), "重複欄位");
        var tampered = (byte[])expected.Clone();
        tampered[file.CoinOffset] ^= 1;
        RejectEdit(() => file.VerifyRoleChanges(Packed.Deflate(tampered), id, changes), "角色數值正確但金幣也被改動");
        Console.WriteLine("通過角色寫入、跨角色對照、無變更及越權修改攔截。");
    }

    private static void CheckGrowth(string root)
    {
        byte[] bytes = File.ReadAllBytes(Path.Combine(root, "PlayerData", "7"));
        var file = new SaveFile(bytes, 7);
        var roster = file.ReadRoles();
        var person = roster.Skip(1).First(r => file.ReadGrowth(r.Id).SkillPoints.HasValue);
        var growth = file.ReadGrowth(person.Id);
        int nextLevel = person.Level == 45 ? 46 : 45;
        int nextPoints = growth.SkillPoints!.Value + 1;
        RoleChange[] changes = [new(RoleValue.Level, 17, nextLevel), new(RoleValue.SkillPoints, 20, nextPoints),
            new(RoleValue.HpCurrent, 8, 123), new(RoleValue.HpBase, 8, 456),
            new(RoleValue.Combat, 6, 78), new(RoleValue.Combat, 7, 91)];
        var expected = Packed.Inflate(bytes, 32 << 20);
        var data = new Fixture(expected);
        int table = data.Roles().Single(t => data.Int(data.Field(t, 2)) == person.Id);
        int owner = data.Child(table, 0);
        int hp = data.Property(owner, 1, 8);
        int[] fields = [data.Field(table, 3), data.Field(table, 19), data.Field(hp, 1), data.Field(hp, 2),
            data.Field(data.Property(owner, 2, 6), 1), data.Field(data.Property(owner, 2, 7), 1)];
        for (int i = 0; i < fields.Length; i++)
            BinaryPrimitives.WriteInt32LittleEndian(expected.AsSpan(fields[i]), changes[i].Value);
        var modified = file.WithRoleChanges(person.Id, changes);
        Require(Packed.Inflate(modified, 32 << 20).AsSpan().SequenceEqual(expected), "角色成長及戰鬥欄位以外有差異");
        var read = new SaveFile(modified, 7);
        var after = read.ReadRoles().Single(r => r.Id == person.Id);
        Require(after.Level == nextLevel && read.Level == file.Level &&
            read.ReadGrowth(person.Id) == (growth with { SkillPoints = nextPoints }) &&
            after.Bars.Single(b => b.Id == 8) is { Current: 123, Base: 456 } &&
            after.Stats.Single(s => s.Id == 6).Value == 78 && after.Stats.Single(s => s.Id == 7).Value == 91,
            "同伴等級、技能點、生命、幸運、攻擊或主角索引讀回不符");
        _ = SlotIndex.Read(SlotSnapshot.Open(root, 7).History, read);
        Require(read.WithRoleChanges(person.Id, changes).AsSpan().SequenceEqual(modified), "成長數值相同仍寫入");
        void Reject(int id, RoleChange change)
        {
            try { file.WithRoleChanges(id, [change]); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("角色成長欄位未攔截異常，" + change.Kind);
        }
        Reject(file.Hero, new(RoleValue.Level, 17, 44));
        Reject(person.Id, new(RoleValue.Level, 17, 0));
        Reject(person.Id, new(RoleValue.Level, 17, 100));
        Reject(person.Id, new(RoleValue.HpCurrent, 8, 0));
        Reject(person.Id, new(RoleValue.HpCurrent, 8, person.Bars.Single(b => b.Id == 8).Base + 1));
        Reject(person.Id, new(RoleValue.Exp, 18, 44));
        Console.WriteLine("通過同伴等級與技能點、生命、攻擊、幸運、主角索引保護及省略欄位攔截。");
    }

    internal static void Run(string root, string work)
    {
        int count = 0, people = 0, skills = 0;
        foreach (var path in Directory.EnumerateFiles(Path.Combine(root, "PlayerData")))
        {
            string name = Path.GetFileNameWithoutExtension(path);
            if (name.Length != 1 || !char.IsAsciiDigit(name[0]) || Path.GetExtension(path) is not ("" or ".old")) continue;
            var save = new SaveFile(File.ReadAllBytes(path), name[0] - '0');
            var roster = save.ReadRoles();
            Require(roster.All(r => r.Skills.Length == 20 && r.Stats.Length == 7 && r.Bars.Length == 2),
                "角色屬性、狀態或技能筆數");
            Require(save.ReadPortValues().Any(), "港口資料");
            count++;
            people += roster.Length;
            skills += roster.Sum(r => r.Skills.Length);
        }
        Console.WriteLine($"已從 {count} 檔讀出 {people} 筆角色紀錄、{skills} 筆技能。");

        var compressed = File.ReadAllBytes(Path.Combine(root, "PlayerData", "0"));
        var original = Packed.Inflate(compressed, 32 << 20);
        var data = new Fixture(original);
        int[] rows = data.Roles();
        int owner = data.Child(rows[0], 0);
        int[] points = Enumerable.Range(1, 5).Select(id => data.Field(data.Property(owner, 2, id), 1)).ToArray();
        int skill = data.List(rows[0], 15).Single(row => data.Int(data.Field(row, 0)) == 103);
        int skillPoint = data.Property(data.Child(skill, 2), 2, 23);
        int skillValue = data.Field(skillPoint, 1);
        int stamina = data.Property(owner, 1, 21);
        var before = new SaveFile(compressed, 0).ReadRoles();

        // 僅在測試專用的新檔內驗證，不經遊戲槽位的寫回入口。
        var edits = points.Select(p => (At: p, Target: 9999)).Append((skillValue, 99))
            .Append((data.Field(stamina, 1), 9999)).Append((data.Field(stamina, 2), 9999)).ToArray();
        var changed = (byte[])original.Clone();
        foreach (var (p, target) in edits) BinaryPrimitives.WriteInt32LittleEndian(changed.AsSpan(p), target);
        string probe = Path.Combine(work, "角色數值驗收.bin");
        File.WriteAllBytes(probe, Packed.Deflate(changed));
        var reread = File.ReadAllBytes(probe);
        var after = new SaveFile(reread, 0).ReadRoles();
        Require(after[0].Stats.Where(s => s.Id <= 5).All(s => s.Value == 9999), "五維重讀 9999");
        Require(after[0].Bars.Single(s => s.Id == 21) is { Current: 9999, Base: 9999 }, "探險體力重讀");
        Require(after[0].Skills.Single(s => s.Id == 103).Value == 99, "掌舵重讀 99");
        Require(before[0].Stats.Select(s => s.Origin).SequenceEqual(after[0].Stats.Select(s => s.Origin)) &&
            before[0].Level == after[0].Level && before[0].Skills.Where(s => s.Id != 103)
                .SequenceEqual(after[0].Skills.Where(s => s.Id != 103)), "其他技能、原始值或人物等級改變");
        Require(before[1].Stats.SequenceEqual(after[1].Stats) && before[1].Skills.SequenceEqual(after[1].Skills),
            "第二位角色變動");
        var restored = Packed.Inflate(reread, 32 << 20);
        foreach (var (p, _) in edits) original.AsSpan(p, 4).CopyTo(restored.AsSpan(p));
        Require(original.AsSpan().SequenceEqual(restored), "還原目標欄位後仍有資料差異");
        CheckRoleChanges(compressed, changed, before);
        CheckGrowth(root);

        void Reject(int p, int value)
        {
            var bad = (byte[])original.Clone();
            BinaryPrimitives.WriteInt32LittleEndian(bad.AsSpan(p), value);
            try { new SaveFile(Packed.Deflate(bad), 0).ReadRoles(); }
            catch (InvalidDataException) { return; }
            throw new Exception("應拒絕異常角色資料。");
        }
        Reject(data.Field(data.Child(skillPoint, 0), 0), 24); // 缺少技能屬性 23
        Reject(data.Field(rows[1], 2), before[0].Id);         // 重複的角色 ID
        Reject(data.Child(rows[0], 15), int.MaxValue);       // 清單超界
        Console.WriteLine("通過隔離副本五維與探險體力 9999、掌舵 99 的重讀、對照、還原比對與異常資料測試。");
    }
}
