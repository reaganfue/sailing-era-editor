using System;
using System.Collections.Generic;
using System.Linq;

namespace SailingEra;

// 僅保存解析出的值，讓檢視工具不需要接觸存檔位址或存檔寫回流程。
internal sealed record RoleStat(int Id, string Name, int Value, int? Origin);
internal sealed record RoleBar(int Id, string Name, int Current, int Base, int? Origin);
internal sealed record RoleSkill(int Id, string Name, int Value, int? DirectLevel)
{
    internal bool Omitted { get; init; }
}
internal sealed record RoleInfo(int Id, string Name, int Level, RoleStat[] Stats, RoleBar[] Bars, RoleSkill[] Skills);
internal sealed record PortValues(int Id, int Population, int Technology, int Trade);

internal sealed partial class SaveFile
{
    // FlatBuffers 表向量，各項均為相對於該項本身的正向位移。
    private IEnumerable<int> TableVector(int field, int maximum)
    {
        int vector = Pointer(field);
        int count = Int(vector);
        Require(count >= 0 && count <= maximum && count <= (raw.Length - vector - 4) / 4,
            "清單筆數異常或資料不完整。");
        int end = vector + 4 + count * 4;
        for (int i = 0; i < count; ++i)
        {
            int item = Pointer(vector + 4 + i * 4);
            Require(item >= end, "資料表與清單重疊。");
            yield return item;
        }
    }

    private int? OptionalInt(int table, int[] fields, int index) =>
        index >= fields.Length || fields[index] == 0 ? null : Scalar(table, fields[index]);

    // 同一 ID 在角色、技能與港口有不同含義，從各自擁有者開始走訪。
    private IEnumerable<(int Id, int Table, int[] Fields)> Properties(int parentField, int type)
    {
        int owner = Pointer(parentField);
        var lists = Table(owner, 6);
        var ids = new HashSet<int>();
        foreach (int row in TableVector(lists[type == 1 ? 2 : 1], 512))
        {
            int length = Short(Vtable(row));
            Require(length is 6 or 8 or 10 or 12, "屬性欄位數不符。");
            var fields = Table(row, (length - 4) / 2);
            int key = Pointer(fields[0]);
            var pair = Table(key, 2);
            int id = Scalar(key, pair[0]);
            Require(Scalar(key, pair[1]) == type && id > 0 && ids.Add(id), "屬性類型不符或 ID 重複。");
            yield return (id, row, fields);
        }
    }

    internal RoleInfo[] ReadRoles()
    {
        int root = Pointer(12);
        var holding = Table(Pointer(Table(root, 54)[19]), 7);
        var roster = new List<RoleInfo>();
        var ids = new HashSet<int>();
        foreach (int row in TableVector(holding[1], 512))
        {
            var role = Table(row, 19, 20);
            int id = Scalar(row, role[2]);
            Require(id > 0 && ids.Add(id), "持有角色 ID 無效或重複。");
            var stats = new List<RoleStat>();
            foreach (var point in Properties(role[0], 1))
            {
                if (point.Id > 7) continue;
                int? value = OptionalInt(point.Table, point.Fields, 1);
                Require(value.HasValue, "缺少角色基礎屬性。");
                stats.Add(new(point.Id, RoleNames.Stat(point.Id), value.GetValueOrDefault(),
                    OptionalInt(point.Table, point.Fields, 2)));
            }

            var bars = new List<RoleBar>();
            foreach (var bar in Properties(role[0], 2))
            {
                if (bar.Id is not (8 or 21)) continue;
                // FBModifyProperty 的 CurData 為零時可省略，BaseData 與 OriginData 獨立。
                bars.Add(new(bar.Id, bar.Id == 8 ? "生命" : "探險體力",
                    OptionalInt(bar.Table, bar.Fields, 1) ?? 0, OptionalInt(bar.Table, bar.Fields, 2) ?? 0,
                    OptionalInt(bar.Table, bar.Fields, 3)));
            }

            var skills = new List<RoleSkill>();
            var skillIds = new HashSet<int>();
            foreach (int item in TableVector(role[15], 512))
            {
                var skill = Table(item, 3, 4);
                int key = Scalar(item, skill[0]);
                Require(key > 0 && skillIds.Add(key), "技能 ID 無效或重複。");
                // FBRoleSkillData.Level 在現有樣本都省略。技能值來自該技能自身的 SkillLevel。
                int? level = null;
                bool omitted=false;
                foreach (var point in Properties(skill[2], 1))
                    if (point.Id == 23)
                    {
                        int? stored=OptionalInt(point.Table,point.Fields,1);
                        omitted=!stored.HasValue;
                        level=stored??0;
                    }
                Require(level.HasValue, $"技能 #{key} 缺少等級屬性。");
                skills.Add(new(key, RoleNames.Skill(key), level.GetValueOrDefault(), OptionalInt(item, skill, 1)) {Omitted=omitted});
            }
            Require(stats.Count == 7 && bars.Count == 2 && skills.Count > 0, "角色屬性或技能資料不完整。");
            roster.Add(new(id, RoleNames.Hero(id), Scalar(row, role[3]),
                stats.OrderBy(x => x.Id).ToArray(), bars.OrderBy(x => x.Id).ToArray(),
                skills.OrderBy(x => x.Id).ToArray()));
        }
        Require(roster.Count > 0 && roster[0].Id == Hero, "持有角色與主角不符。");
        return roster.ToArray();
    }

    // 用於確認相同數字是否屬於其他系統，與角色讀取分開執行。
    internal IEnumerable<PortValues> ReadPortValues()
    {
        var ports = Table(Pointer(Table(Pointer(12), 54)[29]), 2);
        var ids = new HashSet<int>();
        foreach (int row in TableVector(ports[1], 4096))
        {
            var port = Table(row, 18);
            int id = Scalar(row, port[1]);
            Require(id > 0 && ids.Add(id), "世界港口 ID 無效或重複。");
            var values = Properties(port[0], 2).ToDictionary(p => p.Id, p => OptionalInt(p.Table, p.Fields, 1) ?? 0);
            Require(values.ContainsKey(1) && values.ContainsKey(2) && values.ContainsKey(3), "世界港口缺少人口、技術或貿易資料。");
            yield return new(id, values[1], values[2], values[3]);
        }
    }
}
