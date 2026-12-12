using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

internal enum RoleValue { Stat, Skill, StaminaCurrent, StaminaBase }
internal sealed record RoleChange(RoleValue Kind, int Id, int Value);

internal sealed partial class SaveFile
{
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
            if (point.Id > 5) continue;
            int i = point.Id - 1;
            var stat = target.Stats[i];
            target.Stats[i] = stat with { Value = Set(RoleValue.Stat, stat.Id, point, 1, stat.Value) };
        }
        var stamina = Properties(role[0], 2).Single(b => b.Id == 21);
        int barIndex = Array.FindIndex(target.Bars, b => b.Id == 21);
        var bar = target.Bars[barIndex];
        target.Bars[barIndex] = bar with
        {
            Current = Set(RoleValue.StaminaCurrent, 21, stamina, 1, bar.Current),
            Base = Set(RoleValue.StaminaBase, 21, stamina, 2, bar.Base)
        };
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
        VerifyRoleWrites(candidate, writes, expected);
        return candidate;
    }

    internal void VerifyRoleChanges(byte[] candidate, int roleId, IReadOnlyList<RoleChange> changes)
    {
        var writes = PlanRoleWrites(roleId, changes, out var expected);
        VerifyRoleWrites(candidate, writes, expected);
    }

    private void VerifyRoleWrites(byte[] candidate, SortedDictionary<int, int> writes, RoleInfo[] expected)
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
        for (int i = 0; i < actual.Length; i++)
        {
            var a = actual[i];
            var e = expected[i];
            Require(a.Id == e.Id && a.Level == e.Level && a.Stats.SequenceEqual(e.Stats) &&
                a.Bars.SequenceEqual(e.Bars) && a.Skills.SequenceEqual(e.Skills), "角色、屬性或技能重讀結果與預覽不符。");
        }
    }
}
