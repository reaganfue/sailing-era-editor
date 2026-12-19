using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

internal sealed record TavernContact(int Id, int Port, int Favor, int Limit, int ClueYear, int ClueMonth, int CompletedStages);
internal sealed record PortSeaman(int Id, int Port, bool Employed, int Level);

internal sealed partial class SaveFile
{
    // Build 12609440 的 Barmaid.roleId 與 Port.npc 交集。SocialData 中其他身分不得套用。
    private static int TavernPort(int id) => id switch
    {
        301 => 129, 302 => 216, 303 => 237, 304 => 133, 305 => 252, 306 => 145,
        307 => 142, 308 => 146, 309 => 111, 310 => 101, 311 => 110, 312 => 183,
        313 => 126, 314 => 104, 315 => 148, 316 => 227, 318 => 173, 319 => 158,
        320 => 195, 321 => 267, _ => 0
    };

    private sealed record ContactRow(TavernContact Contact, int PointerField, int[] Fields);

    private ContactRow[] ContactRows()
    {
        var root = Table(Pointer(12), 54);
        int owner = Pointer(root[30]), end = Pointer(root[29]);
        int field = Table(owner, 1)[0];
        int vector = Pointer(field, end);
        Require(vector >= owner + Size(owner) && Int(vector) <= (end - vector - 4) / 4,
            "酒館侍女清單超出社交資料範圍。");
        var rows = new List<ContactRow>();
        var seen = new HashSet<int>();
        int entry = vector;
        foreach (int t in TableVector(field, 512))
        {
            entry += 4;
            var r = Table(t, 21, 22);
            int vt = Vtable(t);
            bool appended = t > end && vt >= end + 4 && Int(vt - 4) == entry;
            int limit = appended ? raw.Length : end;
            Require(t >= vector + 4 + 4 * Int(vector) && t <= limit - Size(t) &&
                r[0] == t + (r[18] != 0 || r.Length == 22 ? 8 : 4), "酒館侍女位置異常。");
            int next = r[0];
            for (int i = 0; i <= 20; i++)
            {
                if (i == 18 || r[i] == 0) continue;
                Require(r[i] == next, "酒館侍女欄位順序或範圍不符。");
                _ = Scalar(t, next);
                next += 4;
            }
            Require(next == t + Size(t) && (r[18] == 0 || r[18] < r[0]) &&
                (r.Length == 21 || r[21] == t + 7), "酒館侍女欄位重疊。");
            foreach (int at in new[] { r[19], r[20] })
            {
                int list = Pointer(at, limit);
                Require(list >= next && Int(list) >= 0 && Int(list) <= (limit - list - 4) / 4,
                    "酒館禮物或獎勵紀錄超出範圍。");
            }
            int id = Scalar(t, r[0]);
            Require(id > 0 && seen.Add(id), "社交人物編號無效或重複。");
            int Value(int i) => OptionalInt(t, r, i) ?? 0;
            // FBPlayerSocialData.CompleteTask 記錄侍女已完成的階段數。省略時由遊戲讀成 0。
            rows.Add(new(new(id, TavernPort(id), Value(1), Value(2), Value(5), Value(6), Value(17)), entry, r));
        }
        return rows.ToArray();
    }

    internal TavernContact[] ReadContacts() => ContactRows().Select(x => x.Contact).ToArray();

    internal sealed record SocialState(TavernContact Person, bool HasFavor, bool HasLimit, bool HasStage, bool CanSetFavor);

    private static bool BlankContact(int[] fields) => fields.Length==21 && fields.Skip(3).Take(16).All(p=>p==0);

    // 查詢及比較須區分遊戲省略的欄位與明寫的零，原有編輯器仍用遊戲解讀值。
    internal SocialState[] ReadSocialStates() => ContactRows().Select(row =>
        new SocialState(row.Contact, row.Fields[1] != 0, row.Fields[2] != 0, row.Fields[17] != 0,
            row.Fields[1]!=0 || BlankContact(row.Fields))).ToArray();

    private byte[] PlanFavor(TavernContact expected, int value)
    {
        var target = ContactRows().SingleOrDefault(x => x.Contact == expected)
            ?? throw new InvalidDataException("人物、港口或好感紀錄已變動。");
        Require(expected.Port != 0 && expected.Limit > 0 && expected.Favor >= 0,
            "此人物的酒館身分或好感上限尚未確認。");
        if (value == expected.Favor) return raw;
        Require(value >= 0 && value <= expected.Limit, $"好感請輸入 0 至 {expected.Limit}。");
        int[] f = target.Fields;
        if (f[1] != 0)
        {
            byte[] copy = (byte[])raw.Clone();
            BinaryPrimitives.WriteInt32LittleEndian(copy.AsSpan(f[1]), value);
            return copy;
        }

        // 初次互動前 Favorability 通常省略。只接受已核對的空白列，連同原本兩個向量逐項複製。
        Require(BlankContact(f),
            "此好感欄位已省略，其他互動紀錄尚未核對，停止寫入。");
        using var writer = new InventoryWriter(raw);
        writer.Write(target.PointerField);
        var offsets = new ushort[21];
        offsets[0] = 4;
        offsets[1] = 8;
        offsets[2] = 12;
        offsets[19] = 16;
        offsets[20] = 20;
        int table = writer.BeginTable(24, offsets);
        writer.Point(target.PointerField, table);
        writer.Write(expected.Id);
        writer.Write(value);
        writer.Write(expected.Limit);
        writer.Write(0);
        writer.Write(0);
        foreach (int i in new[] { 19, 20 })
        {
            int list = Pointer(f[i]);
            writer.Point(table + offsets[i], writer.Position);
            writer.Write(raw, list, 4 + 4 * Int(list));
        }
        return writer.Finish();
    }

    internal byte[] WithFavor(TavernContact contact, int value)
    {
        var plan = PlanFavor(contact, value);
        if (ReferenceEquals(plan, raw)) return original;
        var result = Packed.Deflate(plan);
        VerifyFavor(result, contact, value);
        return result;
    }

    internal void VerifyFavor(byte[] bytes, TavernContact contact, int value)
    {
        var read = new SaveFile(bytes, Slot);
        Require(read.raw.AsSpan().SequenceEqual(PlanFavor(contact, value)) &&
            ReadContacts().Select(c => c == contact ? c with { Favor = value } : c).SequenceEqual(read.ReadContacts()),
            "好感回讀不符或其他人物與事件紀錄有變動。");
    }

    // FBPlayerHoldRole.AllSeamen 以港口分組。已雇用是 FBPlayerRoleData.Employed，
    // 與 Heros 中的固定同伴、每艘船的一般水手人數分開。
    private sealed record SeamanRow(PortSeaman Person, int Table, int End);

    private SeamanRow[] SeamanRows()
    {
        var root = Table(Pointer(12), 54);
        int owner = Pointer(root[19]), end = Pointer(root[18]);
        var hold = Table(owner, 7);
        var seen = TableVector(hold[1], 512).Select(t => Scalar(t, Table(t, 19, 20)[2])).ToHashSet();
        var ports = new HashSet<int>();
        var rows = new List<SeamanRow>();
        var groups = TableVector(hold[4], 512).Order().ToArray();
        for (int p = 0; p < groups.Length; p++)
        {
            int group = groups[p], next = p + 1 < groups.Length ? groups[p + 1] : end;
            int[] portFields = Table(group, 3);
            int port = Scalar(group, portFields[1]);
            int vector = Pointer(portFields[2], next);
            Require(group >= owner + Size(owner) && port > 0 && ports.Add(port) &&
                vector >= group + Size(group) && Int(vector) <= (next - vector - 4) / 4,
                "招募名冊的港口編號重複或清單位置異常。");
            int[] members = TableVector(portFields[2], 512).Order().ToArray();
            for (int i = 0; i < members.Length; i++)
            {
                int t = members[i], limit = i + 1 < members.Length ? members[i + 1] : next;
                int[] r = Table(t, 19, 21);
                int id = Scalar(t, r[2]);
                Require(t >= vector + 4 + 4 * members.Length && t <= limit - Size(t) &&
                    id > 0 && seen.Add(id) && (r.Length == 19 || r[20] != 0 && raw[r[20]] <= 1),
                    "船員編號重複、雇用狀態不符或角色資料重疊。");
                rows.Add(new(new(id, port, r.Length == 21 && raw[r[20]] == 1, Scalar(t, r[3])), t, limit));
            }
        }
        return rows.ToArray();
    }

    internal PortSeaman[] ReadSeamen() => SeamanRows().Select(x => x.Person).ToArray();

    private Dictionary<(RoleValue Kind, int Id), int> SeamanFields(SeamanRow member, bool includeCombat)
    {
        int start = member.Table + Size(member.Table), end = member.End;
        var fields = Table(member.Table, 19, 21);
        var result = new Dictionary<(RoleValue, int), int>();
        var ranges = new List<(int Start, int End)>();
        void Collect(int field, int type, int skill = 0)
        {
            bool life = type == 2;
            int parent = Pointer(field, end);
            int list = Table(parent, 6)[life ? 1 : 2];
            int vector = Pointer(list, end);
            Require(parent >= start && vector >= parent + Size(parent) && Int(vector) <= (end - vector - 4) / 4,
                "船員屬性超出所選人物。");
            foreach (var (id, t, f) in Properties(field, type))
            {
                if (skill != 0 ? id != 23 : life ? id != 8 : id > 5 && !(includeCombat && id == 7))
                    continue;
                int size = skill != 0 ? 12 : life ? 20 : 16;
                int key = Pointer(f[0], end);
                var pair = Table(key, 2);
                Require(t >= vector + 4 + Int(vector) * 4 && t <= end - size &&
                    Size(t) == size && f.Length == size / 4 - 1 &&
                    f[0] == t + 4 && f[1] == t + 8 && (skill != 0 || f[2] == t + 12) &&
                    (!life || f[3] == t + 16) &&
                    key == t + size && key <= end - 12 && Size(key) == 12 &&
                    pair[0] == key + 4 && pair[1] == key + 8, "船員屬性欄位缺失或重疊。");
                ranges.Add((t, key + 12));
                // 攻擊與生命的最後一欄保留遊戲寫入的原始值。
                var kind = skill != 0 ? RoleValue.Skill : life ? RoleValue.HpCurrent :
                    id == 7 ? RoleValue.Combat : RoleValue.Stat;
                Require(result.TryAdd((kind, skill == 0 ? id : skill), f[1]) &&
                    (!life || result.TryAdd((RoleValue.HpBase, id), f[2])), "船員屬性重複。");
            }
        }
        Collect(fields[0], 1);
        if (includeCombat) Collect(fields[0], 2);
        int skills = Pointer(fields[15], end);
        Require(skills >= start && Int(skills) <= (end - skills - 4) / 4, "船員技能清單越界。");
        foreach (int t in TableVector(fields[15], 512))
        {
            var skill = Table(t, 3, 4);
            Require(t >= skills + 4 + Int(skills) * 4 && t <= end - Size(t), "船員技能超出所選人物。");
            int id = Scalar(t, skill[0]);
            if (id is >= 101 and <= 122 and not (107 or 112) && skill[1] == 0) Collect(skill[2], 1, id);
        }
        Require(result.Count == (includeCombat ? 28 : 25), "船員可編輯欄位不完整。");
        int lastEnd = start;
        foreach (var range in ranges.OrderBy(r => r.Start))
        {
            Require(range.Start >= lastEnd, "船員屬性資料重疊。");
            lastEnd = range.End;
        }
        return result;
    }

    private SeamanRow FindSeaman(PortSeaman person) => SeamanRows().SingleOrDefault(x => x.Person == person)
        ?? throw new InvalidDataException("船員、所屬港口或雇用狀態已變動。");

    private RoleChange[] ReadSeamanValues(PortSeaman person, bool includeCombat) => SeamanFields(FindSeaman(person), includeCombat)
        .OrderBy(x => x.Key.Id).ThenBy(x => x.Key.Kind)
        .Select(x => new RoleChange(x.Key.Kind, x.Key.Id, Int(x.Value))).ToArray();

    private RoleChange[] ReadAllSeamanValues(PortSeaman person) => ReadSeamanValues(person, true);

    internal RoleChange[] ReadSeamanValues(PortSeaman person) => ReadSeamanValues(person, person.Employed);

    private byte[] PlanSeaman(PortSeaman person, IReadOnlyList<RoleChange> changes)
    {
        Require(person.Id is >= 6001 and <= 6314, "此船員身分尚未核對。");
        var fields = SeamanFields(FindSeaman(person), person.Employed);
        var seen = new HashSet<int>();
        byte[]? copy = null;
        bool validateLife = false;
        foreach (var change in changes)
        {
            Require(fields.TryGetValue((change.Kind, change.Id), out int offset) && seen.Add(offset) && change.Value >= 0,
                "船員欄位重複、未開放或數值無效。");
            validateLife |= change.Kind is RoleValue.HpCurrent or RoleValue.HpBase;
            if (Int(offset) == change.Value) continue;
            copy ??= (byte[])raw.Clone();
            BinaryPrimitives.WriteInt32LittleEndian(copy.AsSpan(offset, 4), change.Value);
        }
        if (validateLife)
        {
            var result = copy ?? raw;
            int life = BinaryPrimitives.ReadInt32LittleEndian(result.AsSpan(fields[(RoleValue.HpCurrent, 8)], 4));
            int maximum = BinaryPrimitives.ReadInt32LittleEndian(result.AsSpan(fields[(RoleValue.HpBase, 8)], 4));
            Require(life >= 1 && life <= maximum, "生命目前值至少為 1，且不能超過生命基礎值。");
        }
        return copy ?? raw;
    }

    internal byte[] WithSeamanChanges(PortSeaman person, IReadOnlyList<RoleChange> changes)
    {
        var plan = PlanSeaman(person, changes);
        if (ReferenceEquals(plan, raw)) return original;
        var result = Packed.Deflate(plan);
        VerifySeamanChanges(result, person, changes);
        return result;
    }

    internal void VerifySeamanChanges(byte[] bytes, PortSeaman person, IReadOnlyList<RoleChange> changes)
    {
        var read = new SaveFile(bytes, Slot);
        Require(read.raw.AsSpan().SequenceEqual(PlanSeaman(person, changes)) && ReadSeamen().SequenceEqual(read.ReadSeamen()),
            "船員名冊或其他存檔資料有變動。");
        var values = read.ReadSeamanValues(person);
        Require(changes.All(values.Contains), "船員數值回讀不符。");
    }
}
