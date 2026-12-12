using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

internal enum RoleValue { Stat, Skill, StaminaCurrent, StaminaBase, Combat, HpCurrent, HpBase, Level, Exp, SkillPoints }
internal sealed record RoleChange(RoleValue Kind, int Id, int Value);
internal sealed record RoleGrowth(int? Exp, int? SkillPoints);

internal sealed partial class SaveFile
{
    // FBPlayerRoleData.Exp 與 SkillPoints。舊的 SkillPoint 欄與角色屬性中的經驗倍率均不混用。
    internal RoleGrowth ReadGrowth(int roleId)
    {
        int[] root = Table(Pointer(12), 54);
        int[] hold = Table(Pointer(root[19]), 7);
        foreach (int row in TableVector(hold[1], 512))
        {
            var fields = Table(row, 19, 20);
            if (Scalar(row, fields[2]) == roleId)
                return new(OptionalInt(row, fields, 4), fields[6] == 0 ? OptionalInt(row, fields, 19) : null);
        }
        throw new InvalidDataException("沒有這位在隊角色的成長紀錄。");
    }

    // 唯讀解析容許省略的零值。寫入只接受所選角色區段內、已有實體空間的欄位。
    private SortedDictionary<int, int> PlanRoleWrites(int roleId, IReadOnlyList<RoleChange> changes,
        out RoleInfo[] expected)
    {
        expected = ReadRoles();
        var target = expected.SingleOrDefault(r => r.Id == roleId)
            ?? throw new InvalidDataException("此槽沒有指定角色。");
        var pending = new Dictionary<(RoleValue, int), int>();
        foreach (var change in changes)
            Require(change.Value >= 0 && pending.TryAdd((change.Kind, change.Id), change.Value),
                "角色數值不得為負數，同一欄位不得重複指定。");

        var root = Table(Pointer(12), 54);
        var holding = Table(Pointer(root[19]), 7);
        var rows = TableVector(holding[1], 512).ToArray();
        int row = rows.Single(r => Scalar(r, Table(r, 19, 20)[2]) == roleId);
        // 每位角色的屬性位於本表之後，並在下一位角色或根表第 18 欄的區段之前。
        int start = row + Size(row);
        int end = rows.Where(r => r > row).Append(Pointer(root[18])).Min();
        var role = Table(row, 19, 20);
        var writes = new SortedDictionary<int, int>();

        // 17、18、20 是 ERolePropertyType 的識別碼。值來自角色本表，技能等級仍走技能自己的 23。
        void Direct(RoleValue kind, int id, int index, int value)
        {
            int field = index < role.Length ? role[index] : 0;
            Require(field != 0 && row >= Pointer(holding[1]) + 4 + rows.Length * 4 && start <= end &&
                role[2] == row + 12 && role[3] == row + 16 &&
                role.Where((_, i) => i != index).All(p => p == 0 || Math.Abs(field - p) >= 4) &&
                (kind != RoleValue.Exp || field == row + 20) &&
                (kind != RoleValue.SkillPoints || role[6] == 0 && field == start - 4),
                "此角色的成長欄位省略或結構尚未核對。");
            _ = Scalar(row, field);
            Require(writes.TryAdd(field, value), $"角色成長欄位 #{id} 重疊。");
        }
        if (pending.Remove((RoleValue.Level, 17), out int newLevel))
        {
            Require(roleId != Hero, "主角等級須與共用存檔索引相符，此處僅供查閱。");
            // Build 12609440 的 RoleLevel 表有 1–99 的連續定義，保留檔內其他既有高值。
            Require(newLevel is >= 1 and <= 99, "請選擇本版等級表已核對的 1 至 99 級。");
            Direct(RoleValue.Level, 17, 3, newLevel);
            int index = Array.IndexOf(expected, target);
            target = target with { Level = newLevel };
            expected[index] = target;
        }
        if (pending.Remove((RoleValue.Exp, 18), out int exp)) Direct(RoleValue.Exp, 18, 4, exp);
        if (pending.Remove((RoleValue.SkillPoints, 20), out int points)) Direct(RoleValue.SkillPoints, 20, 19, points);

        int Set(RoleValue kind, int id, (int Id, int Table, int[] Fields) point, int index, int originalValue)
        {
            if (!pending.Remove((kind, id), out int value)) return originalValue;
            int table = point.Table;
            var fields = point.Fields;
            int next = table + 4;
            foreach (int offset in fields)
            {
                if (offset == 0) continue;
                Require(offset == next, "角色屬性欄位重疊或排列不同。");
                next += 4;
            }
            Require(table >= start && table <= end - Size(table) && fields.Length > index &&
                fields[index] != 0 && next == table + Size(table) &&
                Pointer(fields[0]) == table + Size(table) && Scalar(table, fields[index]) == originalValue,
                "角色欄位省略、位置異常或與已驗證的結構不符。");
            Require(writes.TryAdd(fields[index], value), "角色數值欄位重疊。");
            return value;
        }

        foreach (var point in Properties(role[0], 1))
        {
            if (point.Id > 7) continue;
            int i = point.Id - 1;
            var stat = target.Stats[i];
            var kind = point.Id <= 5 ? RoleValue.Stat : RoleValue.Combat;
            target.Stats[i] = stat with { Value = Set(kind, stat.Id, point, 1, stat.Value) };
        }
        if (pending.ContainsKey((RoleValue.HpCurrent, 8)) || pending.ContainsKey((RoleValue.HpBase, 8)))
        {
            var hp = Properties(role[0], 2).Single(p => p.Id == 8);
            int i = Array.FindIndex(target.Bars, b => b.Id == 8);
            var health = target.Bars[i];
            int current = Set(RoleValue.HpCurrent, 8, hp, 1, health.Current);
            int maximum = Set(RoleValue.HpBase, 8, hp, 2, health.Base);
            Require(current >= 1 && maximum >= current, "生命目前值至少為 1，且不能超過生命基礎值。");
            target.Bars[i] = health with { Current = current, Base = maximum };
        }
        var stamina = Properties(role[0], 2).Single(b => b.Id == 21);
        int barIndex = Array.FindIndex(target.Bars, b => b.Id == 21);
        var bar = target.Bars[barIndex];
        var nextStamina = bar with
        {
            Current = Set(RoleValue.StaminaCurrent, 21, stamina, 1, bar.Current),
            Base = Set(RoleValue.StaminaBase, 21, stamina, 2, bar.Base)
        };
        if (nextStamina != bar)
            Require(nextStamina.Base > 0 && nextStamina.Current >= 0 && nextStamina.Current <= nextStamina.Base,
                "探險體力基礎值至少為 1，目前值須介於 0 與基礎值之間。");
        target.Bars[barIndex] = nextStamina;
        foreach (int item in TableVector(role[15], 512))
        {
            var skill = Table(item, 3, 4);
            int key = Scalar(item, skill[0]);
            if (!pending.ContainsKey((RoleValue.Skill, key))) continue;
            int i = Array.FindIndex(target.Skills, s => s.Id == key);
            var owned = target.Skills[i];
            Require(key is >= 101 and <= 122 and not (107 or 112) && owned.DirectLevel == null,
                $"技能 #{key} 的編號或等級結構尚未驗證，無法修改。");
            var level = Properties(skill[2], 1).Single(p => p.Id == 23);
            target.Skills[i] = owned with { Value = Set(RoleValue.Skill, key, level, 1, owned.Value) };
        }
        Require(pending.Count == 0, "欄位未開放修改，或所選角色沒有指定的技能。");
        return writes;
    }

    internal byte[] WithRoleChanges(int roleId, IReadOnlyList<RoleChange> changes)
    {
        var writes = PlanRoleWrites(roleId, changes, out var expected);
        if (writes.All(w => Int(w.Key) == w.Value)) return original;
        byte[] copy = (byte[])raw.Clone();
        foreach (var (offset, value) in writes)
            BinaryPrimitives.WriteInt32LittleEndian(copy.AsSpan(offset, 4), value);
        var candidate = Packed.Deflate(copy);
        VerifyRoleWrites(candidate, writes, expected, roleId, changes);
        return candidate;
    }

    internal void VerifyRoleChanges(byte[] candidate, int roleId, IReadOnlyList<RoleChange> changes)
    {
        var writes = PlanRoleWrites(roleId, changes, out var expected);
        VerifyRoleWrites(candidate, writes, expected, roleId, changes);
    }

    private void VerifyRoleWrites(byte[] candidate, SortedDictionary<int, int> writes, RoleInfo[] expected,
        int roleId, IReadOnlyList<RoleChange> changes)
    {
        var read = new SaveFile(candidate, Slot);
        Require(raw.Length == read.raw.Length, "角色寫入後的資料長度不符。");
        int cursor = 0;
        foreach (var (offset, value) in writes)
        {
            Require(raw.AsSpan(cursor, offset - cursor).SequenceEqual(read.raw.AsSpan(cursor, offset - cursor)) &&
                read.Int(offset) == value, "角色數值不符或其他資料有變動。");
            cursor = offset + 4;
        }
        Require(raw.AsSpan(cursor).SequenceEqual(read.raw.AsSpan(cursor)), "其他存檔資料有變動。");

        // 共用或錯指同一屬性表時，即使位元組差異正確也可能改到另一個人。
        var actual = read.ReadRoles();
        Require(actual.Length == expected.Length, "持有角色人數有變動。");
        var growth = ReadGrowth(roleId);
        foreach (var change in changes)
        {
            if (change.Kind == RoleValue.Exp) growth = growth with { Exp = change.Value };
            if (change.Kind == RoleValue.SkillPoints) growth = growth with { SkillPoints = change.Value };
        }
        Require(read.ReadGrowth(roleId) == growth && read.Hero == Hero && read.Level == Level,
            "成長紀錄回讀不符或主角索引相關欄位有變動。");
        for (int i = 0; i < actual.Length; i++)
        {
            var a = actual[i];
            var e = expected[i];
            Require(a.Id == e.Id && a.Level == e.Level && a.Stats.SequenceEqual(e.Stats) &&
                a.Bars.SequenceEqual(e.Bars) && a.Skills.SequenceEqual(e.Skills), "角色、屬性或技能重讀結果與預覽不符。");
        }
    }
}
