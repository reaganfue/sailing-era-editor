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
    // FBPlayerRoleData.Exp 僅用來核對原始值。艦隊共用的可用歷練由貨幣 ID 2 管理。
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

    internal string? MissingSkillPointsIssue(int roleId)
    {
        try
        {
            _ = PlanRoleWrites(roleId, [new(RoleValue.SkillPoints, 20, 1)], out _, out _);
            return null;
        }
        catch (InvalidDataException ex) { return ex.Message; }
    }

    // FBPlayerRoleData 的第 18 欄為技能書清單。僅在空清單緊鄰角色表時將清單移至檔尾，
    // 空出的四個位元組正好是第 19 欄 SkillPoints 的原生位置。舊 vtable 可能與其他角色共用。
    private byte[] AddSkillPointsField(int row, int[] fields, int[] rows, int end, int points,
        SortedDictionary<int, int> writes)
    {
        int empty = row + 40, vt = Vtable(row);
        int[] offsets = [8, fields[1] == 0 ? 0 : 6, 12, 16, 0, 0, 0, 20, 0, 0, 0, 0, 0, 0, 24, 28, 32, 7, 36];
        Require(Size(row) == 40 && (vt + 42 <= row || vt >= row + 44) &&
            fields.Select(p => p == 0 ? 0 : p - row).SequenceEqual(offsets) &&
            row + 48 <= end && Pointer(fields[18]) == empty && Int(empty) == 0,
            "技能點欄位省略，技能書清單非空或角色欄位排列未核對。");
        int languages = Pointer(fields[16]), skills = Pointer(fields[15]);
        int talents = Pointer(fields[14]), owner = Pointer(fields[0]);
        int job = OriginalOfficerJob(fields[7], owner);
        int originalCount = Int(row + 44);
        Require(originalCount is >= 0 and <= 512 && skills == row + 48 + 4 * originalCount &&
            (languages == row + 44 || languages >= ExplorationTail(Table(Pointer(12), 54)) + 4 &&
                Int(languages - 4) == fields[16] && Int(languages) is >= 0 and <= 512 &&
                Int(languages) <= (raw.Length - languages - 4) / 4) &&
            skills < talents && talents < job && job < owner && owner + Size(owner) <= end,
            "角色的語言、技能、特性或屬性區段無法核對。");

        // 本表的各指標都已逐一確認。正向位移只能來自更早的對齊欄位。
        // 數值也可能恰等於位移（例如生命值 112），僅排除已核對的狀態純數值。
        bool IsBarValue(int at) => rows.Any(r => Properties(Table(r, 19, 20)[0], 2)
            .Any(p => p.Id is 8 or 21 && p.Fields.Skip(1).Contains(at)));
        for (int at = 12; at < row; at += 4)
            if (Int(at) == empty - at)
                Require(IsBarValue(at), "技能書清單可能被其他資料共用，無法補建技能點。");
        if (points == 0) return Array.Empty<byte>();

        Require(raw.Length % 8 == 4 && raw.Length <= (32 << 20) - 48, "存檔長度不支援補建技能點。");
        byte[] tail = new byte[48]; // 空向量的長度 0，後接獨立的 vtable
        BinaryPrimitives.WriteUInt16LittleEndian(tail.AsSpan(4), 44);
        BinaryPrimitives.WriteUInt16LittleEndian(tail.AsSpan(6), 44);
        At(vt + 4, 38).CopyTo(tail.AsSpan(8));
        BinaryPrimitives.WriteUInt16LittleEndian(tail.AsSpan(46), 40);
        writes.Add(8, raw.Length + tail.Length - 12);
        writes.Add(row, row - (raw.Length + 4));
        writes.Add(fields[18], raw.Length - fields[18]);
        writes.Add(empty, points);
        return tail;
    }

    private SortedDictionary<int, int> PlanRoleWrites(int roleId, IReadOnlyList<RoleChange> changes,
        out RoleInfo[] expected, out byte[] tail, bool synchronizeLevel = false)
    {
        tail = Array.Empty<byte>();
        expected = ReadRoles();
        var target = expected.SingleOrDefault(r => r.Id == roleId)
            ?? throw new InvalidDataException("此槽沒有指定角色。");
        var pending = new Dictionary<(RoleValue, int), int>();
        foreach (var change in changes)
        {
            Require(change.Kind != RoleValue.Exp, "經驗值由全艦隊共用，請到「航行總覽 → 補給與歷練」修改。");
            Require(change.Value >= 0 && pending.TryAdd((change.Kind, change.Id), change.Value),
                "角色數值不得為負數，同一欄位不得重複指定。");
        }

        var root = Table(Pointer(12), 54);
        var holding = Table(Pointer(root[19]), 7);
        var rows = TableVector(holding[1], 512).ToArray();
        int row = rows.Single(r => Scalar(r, Table(r, 19, 20)[2]) == roleId);
        // 每位角色的屬性位於本表之後，並在下一位角色或根表第 18 欄的區段之前。
        int start = row + Size(row);
        int end = rows.Where(r => r > row).Append(Pointer(root[18])).Min();
        var role = Table(row, 19, 20);
        var writes = new SortedDictionary<int, int>();

        // 等級 17 與技能點 20 來自角色本表，技能等級仍走技能自己的 23。
        void Direct(RoleValue kind, int id, int index, int value)
        {
            int field = index < role.Length ? role[index] : 0;
            Require(field != 0 && row >= Pointer(holding[1]) + 4 + rows.Length * 4 && start <= end &&
                role[2] == row + 12 && role[3] == row + 16 &&
                role.Where((_, i) => i != index).All(p => p == 0 || Math.Abs(field - p) >= 4) &&
                (kind != RoleValue.SkillPoints || role[6] == 0 && field == start - 4),
                "此角色的成長欄位省略或結構尚未核對。");
            _ = Scalar(row, field);
            Require(writes.TryAdd(field, value), $"角色成長欄位 #{id} 重疊。");
        }
        if (pending.Remove((RoleValue.Level, 17), out int newLevel))
        {
            Require(roleId != Hero || synchronizeLevel, "調整主角等級須同步共用存檔索引。");
            Require(roleId != Hero || Level<=99 || newLevel==Level, "原主角等級超出已核對的等級表，保留原值。");
            // Build 12609440 的 RoleLevel 表有 1–99 的連續定義，保留檔內其他既有高值。
            Require(newLevel is >= 1 and <= 99, "請選擇本版等級表已核對的 1 至 99 級。");
            Direct(RoleValue.Level, 17, 3, newLevel);
            int index = Array.IndexOf(expected, target);
            target = target with { Level = newLevel };
            expected[index] = target;
        }
        if (pending.Remove((RoleValue.SkillPoints, 20), out int points))
        {
            if (role.Length == 19)
                tail = AddSkillPointsField(row, role, rows, end, points, writes);
            else Direct(RoleValue.SkillPoints, 20, 19, points);
        }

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

    internal byte[] WithRoleChanges(int roleId, IReadOnlyList<RoleChange> changes, bool synchronizeLevel = false)
    {
        var writes = PlanRoleWrites(roleId, changes, out var expected, out var tail, synchronizeLevel);
        if (writes.All(w => Int(w.Key) == w.Value)) return original;
        byte[] copy = new byte[raw.Length + tail.Length];
        raw.CopyTo(copy, 0);
        tail.CopyTo(copy, raw.Length);
        foreach (var (offset, value) in writes)
            BinaryPrimitives.WriteInt32LittleEndian(copy.AsSpan(offset, 4), value);
        var candidate = Packed.Deflate(copy);
        VerifyRoleWrites(candidate, writes, expected, roleId, changes, tail);
        return candidate;
    }

    internal void VerifyRoleChanges(byte[] candidate, int roleId, IReadOnlyList<RoleChange> changes, bool synchronizeLevel = false)
    {
        var writes = PlanRoleWrites(roleId, changes, out var expected, out var tail, synchronizeLevel);
        VerifyRoleWrites(candidate, writes, expected, roleId, changes, tail);
    }

    private void VerifyRoleWrites(byte[] candidate, SortedDictionary<int, int> writes, RoleInfo[] expected,
        int roleId, IReadOnlyList<RoleChange> changes, byte[] tail)
    {
        var read = new SaveFile(candidate, Slot);
        Require(raw.Length + tail.Length == read.raw.Length && read.raw.AsSpan(raw.Length).SequenceEqual(tail),
            "角色寫入後的資料長度或新增索引不符。");
        int cursor = 0;
        foreach (var (offset, value) in writes)
        {
            Require(raw.AsSpan(cursor, offset - cursor).SequenceEqual(read.raw.AsSpan(cursor, offset - cursor)) &&
                read.Int(offset) == value, "角色數值不符或其他資料有變動。");
            cursor = offset + 4;
        }
        Require(raw.AsSpan(cursor).SequenceEqual(read.raw.AsSpan(cursor, raw.Length - cursor)), "其他存檔資料有變動。");

        // 共用或錯指同一屬性表時，即使位元組差異正確也可能改到另一個人。
        var actual = read.ReadRoles();
        Require(actual.Length == expected.Length, "持有角色人數有變動。");
        var growth = ReadGrowth(roleId);
        foreach (var change in changes)
        {
            if (change.Kind == RoleValue.SkillPoints && (change.Value != 0 || growth.SkillPoints != null))
                growth = growth with { SkillPoints = change.Value };
        }
        Require(read.ReadGrowth(roleId) == growth && read.Hero == Hero && read.Level == expected.Single(r=>r.Id==Hero).Level &&
            read.FleetExperience == FleetExperience, "角色成長、主角索引或艦隊歷練與預期不符。");
        for (int i = 0; i < actual.Length; i++)
        {
            var a = actual[i];
            var e = expected[i];
            Require(a.Id == e.Id && a.Level == e.Level && a.Stats.SequenceEqual(e.Stats) &&
                a.Bars.SequenceEqual(e.Bars) && a.Skills.SequenceEqual(e.Skills), "角色、屬性或技能重讀結果與預覽不符。");
            if (tail.Length != 0 && a.Id != roleId)
                Require(read.ReadGrowth(a.Id) == ReadGrowth(a.Id), "其他角色的成長資料有變動。");
        }
    }
}
