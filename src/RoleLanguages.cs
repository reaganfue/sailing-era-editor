using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

internal sealed record LanguageAddition(int RoleId, int[] Ids);

internal sealed record RoleLanguages(int RoleId, bool InTeam, int[] Known)
{
    // Build 12609440 的 GameConst.CHARACTER_LANGUAGE_MAX_COUNT 與 HeroLanguage.tid → 繁體中文表。
    internal const int Limit = 5;
    private static readonly string[] Names =
    {
        "葡萄牙語", "西班牙語", "義大利語", "希臘語", "英語", "德語", "法語", "荷蘭語",
        "斯堪地納維亞諸語", "日耳曼語", "拉丁語", "斯拉夫語", "凱爾特語", "土耳其語", "阿拉伯語",
        "波斯語", "希伯來語", "古埃及語", "豪薩語", "史瓦希里語", "印第安語", "印尼語", "暹羅語",
        "高棉語", "印度斯坦語", "梵語", "漢語", "日語", "朝鮮語", "玻里尼西亞土語", "盧恩文"
    };
    internal static IEnumerable<int> All => Enumerable.Range(1, Names.Length);
    internal static bool Recognized(int id) => id > 0 && id <= Names.Length;
    internal static string Name(int id) => Recognized(id) ? Names[id-1] : $"語言 #{id}";
    internal int Free => InTeam && Known.All(Recognized) ? Math.Max(0,Limit - Known.Length) : 0;

    internal static int[] Missing(RoleLanguages[] roster) =>
        All.Except(roster.Where(r => r.InTeam).SelectMany(r => r.Known)).ToArray();

    // 只分配固定同行隊員。優先使用空位最多者，空位相同時沿用名冊順序。
    internal static LanguageAddition[] CompleteTeam(RoleLanguages[] roster)
    {
        var missing = Missing(roster);
        if (missing.Length > roster.Sum(r => r.Free))
            throw new InvalidDataException("固定隊員的空位不足，無法一次補齊。請改用單人新增。");
        var plan = roster.Select(r => (Role: r, Pending: new List<int>())).ToArray();
        foreach (int id in missing)
            plan.MaxBy(p => p.Role.Free - p.Pending.Count).Pending.Add(id);
        return plan.Where(p => p.Pending.Count > 0)
            .Select(p => new LanguageAddition(p.Role.RoleId,p.Pending.ToArray())).ToArray();
    }
}

internal sealed partial class SaveFile
{
    // FBPlayerRoleData.HeroLanguage 是獨立整數向量。保留特性、技能、ListSkillBooks 和招募名冊。
    private (RoleLanguages Member, int Field)[] LanguageRows()
    {
        var root = Table(Pointer(12),54);
        int owner = Pointer(root[19]), end = Pointer(root[18]);
        var holding = Table(owner,7);
        int roster = Pointer(holding[1],end);
        var rows = TableVector(holding[1],512).ToArray();
        int lower = roster + 4 + 4 * rows.Length;
        Require(roster >= owner + Size(owner) && lower <= end, "固定隊員名冊超出範圍。");
        var result = new List<(RoleLanguages,int)>();
        var seen = new HashSet<int>();
        int tail = ExplorationTail(root);
        foreach (int row in rows)
        {
            var fields = Table(row,19,20);
            int limit = rows.Where(t => t > row).Append(end).Min();
            int start = row + Size(row), field = fields[16], role = Scalar(row,fields[2]);
            Require(row >= lower && start <= limit && role > 0 && seen.Add(role) &&
                fields[2] == row+12 && field == start - (fields.Length == 19 ? 8 : 12) &&
                fields[15] == field-4 && fields[18] == field+4 &&
                fields.Where((_,j) => j != 16).All(p => p == 0 || Math.Abs(p-field) >= 4),
                "角色語言欄位重疊、名冊重複或格式未核對。");
            int skills = Pointer(fields[15],limit), vector = Pointer(field);
            int count = Int(vector);
            // 原本的語言向量緊鄰個人技能清單。附加的向量須帶有同一角色的來源欄位標記。
            Require(skills >= start && count is >= 0 and <= 512 && count <= (raw.Length-vector-4)/4 &&
                (vector >= start && vector+4+count*4 == skills || vector >= tail+4 && Int(vector-4) == field),
                "語言清單的位置或長度未通過核對。");
            var known = Enumerable.Range(0,count).Select(i => Int(vector+4+4*i)).ToArray();
            Require(known.All(id => id > 0) && known.Distinct().Count() == count, "存檔有無效或重複的語言編號。");
            Require(fields[17] == 0 || fields[17] == row+7 && raw[fields[17]] <= 1,"角色在隊狀態未核對。");
            result.Add((new(role,fields[17] != 0 && raw[fields[17]] == 1,known),field));
        }
        return result.ToArray();
    }

    internal RoleLanguages[] ReadRoleLanguages() => LanguageRows().Select(p => p.Member).ToArray();

    private byte[] BuildRoleLanguages(LanguageAddition[] changes)
    {
        if (changes.Length == 0) return raw;
        var members = LanguageRows().ToDictionary(p => p.Member.RoleId);
        using var writer = new InventoryWriter(raw);
        foreach (var change in changes)
        {
            Require(members.Remove(change.RoleId,out var row),"隊員不存在或重複指定。");
            var before = row.Member.Known;
            Require(change.Ids.Length > 0 && change.Ids.Length <= row.Member.Free &&
                change.Ids.All(RoleLanguages.Recognized) && change.Ids.Except(before).Count() == change.Ids.Length,
                "請選擇尚未學會的語言，每人最多五種。已學語言及原有超額紀錄會保留。");
            writer.Write(row.Field);
            writer.Point(row.Field, writer.Position);
            writer.Write(before.Length + change.Ids.Length);
            foreach (int id in before.Concat(change.Ids)) writer.Write(id);
        }
        return writer.Finish();
    }

    internal byte[] WithRoleLanguages(LanguageAddition[] changes)
    {
        var copy = BuildRoleLanguages(changes);
        if (ReferenceEquals(copy,raw)) return original;
        var bytes = Packed.Deflate(copy);
        VerifyRoleLanguages(bytes,changes);
        return bytes;
    }

    internal void VerifyRoleLanguages(byte[] bytes, LanguageAddition[] changes)
    {
        var read = new SaveFile(bytes,Slot);
        Require(read.raw.AsSpan().SequenceEqual(BuildRoleLanguages(changes)), "角色語言以外的存檔內容有變動。");
        var old = ReadRoleLanguages();
        var current = read.ReadRoleLanguages();
        Require(current.Length == old.Length, "角色名冊人數改變。");
        for (int i = 0; i < old.Length; i++)
        {
            var add = changes.FirstOrDefault(p => p.RoleId == old[i].RoleId);
            Require(current[i].RoleId == old[i].RoleId && current[i].InTeam == old[i].InTeam &&
                current[i].Known.SequenceEqual(old[i].Known.Concat(add?.Ids ?? Array.Empty<int>())),
                "隊員或語言回讀不符。");
        }
    }
}
