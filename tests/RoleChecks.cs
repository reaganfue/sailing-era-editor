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
