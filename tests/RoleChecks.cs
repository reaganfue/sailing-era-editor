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
        Require(after.Level == nextLevel && read.Level == file.Level && read.FleetExperience == file.FleetExperience &&
            read.ReadGrowth(person.Id) == (growth with { SkillPoints = nextPoints }) &&
            after.Bars.Single(b => b.Id == 8) is { Current: 123, Base: 456 } &&
            after.Stats.Single(s => s.Id == 6).Value == 78 && after.Stats.Single(s => s.Id == 7).Value == 91,
            "同伴等級、技能點、生命、幸運、攻擊、艦隊歷練或主角索引讀回不符");
        _ = SlotIndex.Read(SlotSnapshot.Open(root, 7).History, read);
        Require(read.WithRoleChanges(person.Id, changes).AsSpan().SequenceEqual(modified), "成長數值相同仍寫入");
        void Reject(int id, RoleChange change, SaveFile? sample = null)
        {
            try { (sample ?? file).WithRoleChanges(id, [change]); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("角色成長欄位未攔截異常，" + change.Kind);
        }
        Reject(file.Hero, new(RoleValue.Level, 17, 44));
        Reject(person.Id, new(RoleValue.Level, 17, 0));
        Reject(person.Id, new(RoleValue.Level, 17, 100));
        Reject(person.Id, new(RoleValue.HpCurrent, 8, 0));
        Reject(person.Id, new(RoleValue.HpCurrent, 8, person.Bars.Single(b => b.Id == 8).Base + 1));
        Reject(person.Id, new(RoleValue.Exp, 18, 44));
        // 僅在記憶體模擬舊寫入分支接受的第 4 欄，確認即使欄位存在也不能從角色修改歷練。
        var synthetic = Packed.Inflate(bytes, 32 << 20);
        int vt = table - data.Int(table);
        Require(data.Field(table, 7) == table + 20, "角色表測試位置");
        BinaryPrimitives.WriteUInt16LittleEndian(synthetic.AsSpan(vt + 4 + 7 * 2), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(synthetic.AsSpan(vt + 4 + 4 * 2), 20);
        BinaryPrimitives.WriteInt32LittleEndian(synthetic.AsSpan(table + 20), 37);
        var explicitField = new SaveFile(Packed.Deflate(synthetic), 7);
        Require(explicitField.ReadGrowth(person.Id).Exp == 37, "模擬欄位未記錄");
        Reject(person.Id, new(RoleValue.Exp, 18, 44), explicitField);
        var rewritten = new SaveFile(explicitField.WithRoleChanges(person.Id, [changes[0]]), 7);
        Require(rewritten.ReadGrowth(person.Id).Exp == 37 && rewritten.FleetExperience == file.FleetExperience,
            "直接調級須保留原始欄位及艦隊歷練");
        Console.WriteLine("通過同伴等級與技能點、生命、攻擊、幸運、主角索引保護及角色經驗寫入攔截。");
    }

    private static void CheckMissingPoints(string root)
    {
        // 第 3 槽的角色共用同一個 vtable。補建第一人的技能點不得令另一人多出欄位。
        var snapshot = SlotSnapshot.Open(root, 3);
        var original = new SaveFile(snapshot.Data, 3);
        var bytes = Packed.Inflate(snapshot.Data, 32 << 20);
        var data = new Fixture(bytes);
        var rows = data.Roles();
        var roster = original.ReadRoles();
        int id = roster[0].Id, other = roster[1].Id;
        int row = rows[0], book = data.Field(row, 18), empty = data.Child(row, 18);
        int oldHeader = row - data.Int(row);
        Require(rows[1] - data.Int(rows[1]) == oldHeader && data.Int(empty) == 0 &&
            original.ReadGrowth(id).SkillPoints == null, "共用索引與空技能書清單樣本");
        RoleChange[] set = [new(RoleValue.SkillPoints, 20, 7)];
        RoleChange[] zero = [new(RoleValue.SkillPoints, 20, 0)];
        var changed = original.WithRoleChanges(id, set);
        var actual = Packed.Inflate(changed, 32 << 20);
        var next = new Fixture(actual);
        var expected = new byte[bytes.Length + 48];
        bytes.CopyTo(expected, 0);
        void Set(int p, int value) => BinaryPrimitives.WriteInt32LittleEndian(expected.AsSpan(p), value);
        Set(8, expected.Length - 12);
        Set(row, row - bytes.Length - 4);
        Set(book, bytes.Length - book);
        Set(empty, 7);
        bytes.AsSpan(oldHeader + 4, 38).CopyTo(expected.AsSpan(bytes.Length + 8));
        Set(bytes.Length + 4, 44 | (44 << 16));
        BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(expected.Length - 2), 40);
        Require(actual.AsSpan().SequenceEqual(expected) && next.Int(next.Child(row, 18)) == 0 &&
            next.Int(next.Field(row, 19)) == 7, "首次技能點寫入須保留舊索引、技能書及其他區段");
        var read = new SaveFile(changed, 3);
        _ = SlotIndex.Read(snapshot.History, read);
        Require(read.ReadGrowth(id).SkillPoints == 7 && read.ReadGrowth(other).SkillPoints == null &&
            read.ReadRoles()[1].Skills.SequenceEqual(roster[1].Skills), "另一名角色不可受影響");
        Require(original.WithRoleChanges(id, zero).SequenceEqual(snapshot.Data) &&
            read.WithRoleChanges(id, set).SequenceEqual(changed), "未變更不應補欄或重新壓縮");
        var cleared = read.WithRoleChanges(id, zero);
        Require(new SaveFile(cleared, 3).ReadGrowth(id).SkillPoints == 0 &&
            Packed.Inflate(cleared, 32 << 20).Length == actual.Length, "技能點歸零不得再次擴檔");
        // 等級欄與空向量恰好相隔 24 位元組，純數值不能誤判為引用。
        var leveled = new SaveFile(original.WithRoleChanges(other, [new(RoleValue.Level, 17, 24)]), 3);
        Require(leveled.MissingSkillPointsIssue(other) == null, "合法角色等級誤判為共用位移");
        var pair = new SaveFile(read.WithRoleChanges(other,
            [new(RoleValue.SkillPoints, 20, 1), new(RoleValue.Stat, 1, 555)]), 3);
        Require(pair.ReadGrowth(id).SkillPoints == 7 && pair.ReadGrowth(other).SkillPoints == 1 &&
            pair.ReadRoles()[1].Stats[0].Value == 555, "連續補建及混合修改");

        void Reject(Action action, string reason)
        {
            try { action(); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("未拒絕" + reason);
        }
        void Invalid(int p, int value, string reason)
        {
            var bad = (byte[])bytes.Clone();
            BinaryPrimitives.WriteInt32LittleEndian(bad.AsSpan(p), value);
            Reject(() => new SaveFile(Packed.Deflate(bad), 3).WithRoleChanges(id, set), reason);
        }
        Invalid(empty, 1, "非空技能書清單");
        int another = data.Field(rows[1], 18);
        Invalid(another, empty - another, "共用技能書清單");
        Invalid(book, 8, "偏移的技能書清單");
        actual[^1] ^= 1;
        Reject(() => original.VerifyRoleChanges(Packed.Deflate(actual), id, set), "新增的索引遭修改");
        Console.WriteLine("通過初始技能點補建、混合修改、原欄歸零、同伴與索引對照及共用技能書攔截。");
    }

    // 技能點會延長角色表，語言與特性會新增向量或表。逐一驗證六種操作順序。
    private static void CheckLearningOrder(string root)
    {
        if (Game.Build() != Game.Supported)
        {
            Console.WriteLine("未執行語言、特性及技能點交叉驗收，缺少本機同版資料表。");
            return;
        }
        var snapshot = SlotSnapshot.Open(root,0);
        var source = new SaveFile(snapshot.Data,0);
        var other = source.ReadRoleTalents(131);
        foreach (string order in new[] { "LTP", "LPT", "TLP", "TPL", "PLT", "PTL" })
        {
            var current = source;
            foreach (char action in order)
            {
                var candidate = action switch
                {
                    'L' => current.WithRoleLanguages([new(153,[27])]),
                    'T' => current.UnlockRoleTalents(153,[1532]),
                    'P' => current.WithRoleChanges(153,[new(RoleValue.SkillPoints,20,7)]),
                    _ => throw new InvalidOperationException()
                };
                current = new SaveFile(candidate,0);
                SlotIndex.Read(snapshot.History,current);
            }
            var languages = current.ReadRoleLanguages();
            Require(languages.Single(r=>r.RoleId==153).Known is [15,27] &&
                languages.Single(r=>r.RoleId==131).Known is [15] &&
                current.ReadRoleTalents(153).Single(t=>t.Id==1532).Unlocked &&
                current.ReadRoleTalents(131).SequenceEqual(other) &&
                current.ReadGrowth(153).SkillPoints==7 && current.ReadGrowth(131)==source.ReadGrowth(131) &&
                current.Coins==source.Coins, $"順序 {order} 造成跨角色或跨欄位變更");
        }
        Console.WriteLine("通過同一角色依六種順序新增語言、解鎖一般特性及補建技能點，隊友與索引維持原值。");
    }

    internal static void Run(string root, string work)
    {
        CheckMissingPoints(root);
        CheckLearningOrder(root);
        int count = 0, people = 0, skills = 0, omitted = 0;
        foreach (var path in Directory.EnumerateFiles(Path.Combine(root, "PlayerData")))
        {
            string name = Path.GetFileNameWithoutExtension(path);
            if (name.Length != 1 || !char.IsAsciiDigit(name[0]) || Path.GetExtension(path) is not ("" or ".old")) continue;
            var save = new SaveFile(File.ReadAllBytes(path), name[0] - '0');
            var roster = save.ReadRoles();
            Require(roster.All(r => r.Skills.Length == 20 && r.Stats.Length == 7 && r.Bars.Length == 2),
                "角色屬性、狀態或技能筆數");
            Require(save.ReadPortValues().Any(), "港口資料");
            foreach (var role in roster.Where(r => save.ReadGrowth(r.Id).SkillPoints == null))
            {
                Require(save.MissingSkillPointsIssue(role.Id) == null, "省略技能點應可預覽");
                var filled = new SaveFile(save.WithRoleChanges(role.Id, [new(RoleValue.SkillPoints, 20, 3)]), save.Slot);
                Require(filled.ReadGrowth(role.Id).SkillPoints == 3 &&
                    filled.ReadRoles().Single(r => r.Id == role.Id).Skills.SequenceEqual(role.Skills),
                    "補建技能點不得改變個人技能");
                omitted++;
            }
            count++;
            people += roster.Length;
            skills += roster.Sum(r => r.Skills.Length);
        }
        Require(omitted == 18, "省略技能點樣本數不符");
        Console.WriteLine($"已從 {count} 檔讀出 {people} 筆角色紀錄、{skills} 筆技能，逐一驗證 {omitted} 筆省略技能點。");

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
